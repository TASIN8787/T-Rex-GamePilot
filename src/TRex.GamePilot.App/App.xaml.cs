using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.App.ViewModels;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Notifications;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Core.Profiles;
using TRex.GamePilot.Hardware;
using TRex.GamePilot.Infrastructure;
using TRex.GamePilot.Infrastructure.Lifecycle;
using TRex.GamePilot.Infrastructure.Storage;

namespace TRex.GamePilot.App;

internal static partial class AppLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Information, Message = "Starting {Product} {Version} (local data root: {RootDirectory})")]
    public static partial void AppStarting(ILogger logger, string product, string version, string rootDirectory);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Information, Message = "Shutting down T-Rex GamePilot cleanly.")]
    public static partial void AppShuttingDown(ILogger logger);

    [LoggerMessage(EventId = 1999, Level = LogLevel.Critical, Message = "Unhandled UI exception occurred.")]
    public static partial void UnhandledUiException(ILogger logger, Exception exception);
}

public sealed partial class App : Application, IDisposable
{
    private ServiceProvider? _serviceProvider;
    private MainWindow? _mainWindow;
    private WindowsTrayIconService? _trayIconService;
    private EventHandler<ActiveGameSessionState?>? _activeGameLifecycleHandler;
    private EventHandler<HardwarePollSnapshot>? _telemetrySnapshotHandler;
    private readonly CancellationTokenSource _shutdownCts = new();
    private int _isShuttingDown;
    private int _shutdownCompleted;
    private bool _closePromptInFlight;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    public IServiceProvider Services =>
        _serviceProvider ?? throw new InvalidOperationException("Application services are not initialized.");

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLineArgs = Environment.GetCommandLineArgs();
        _serviceProvider = BuildServiceProvider(commandLineArgs);

        var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
        var appInfo = _serviceProvider.GetRequiredService<IAppInfoProvider>();
        var paths = _serviceProvider.GetRequiredService<IAppPaths>();
        paths.EnsureDirectoriesExist();

        AppLog.AppStarting(logger, appInfo.ProductName, appInfo.VersionDisplay, paths.RootDirectory);

        _mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        var (cliRoute, startMinimizedArg) = ApplySafeCommandLineOverrides(_mainWindow, commandLineArgs);
        _mainWindow.AppWindow.Closing += OnAppWindowClosing;
        _mainWindow.Closed += OnMainWindowClosed;

        InitializeSystemTray(_serviceProvider);

        if (startMinimizedArg && cliRoute is null)
        {
            _mainWindow.HideToTray();
        }
        else
        {
            _mainWindow.Activate();
        }

        _ = Task.Run(() => InitializeLocalPersistenceAsync(_serviceProvider, cliRoute, startMinimizedArg, _shutdownCts.Token));
    }

    private void InitializeSystemTray(ServiceProvider provider)
    {
        _trayIconService = provider.GetRequiredService<WindowsTrayIconService>();
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "TRexAppIcon.ico");
        _trayIconService.Initialize(iconPath);
        _trayIconService.ActionInvoked += OnTrayActionInvoked;
    }

    private void OnTrayActionInvoked(object? sender, TrayMenuAction action)
    {
        var window = _mainWindow;
        var provider = _serviceProvider;
        if (window is null || provider is null)
        {
            return;
        }

        window.DispatcherQueue.TryEnqueue(() => _ = HandleTrayActionAsync(action, window, provider));
    }

    private async Task HandleTrayActionAsync(TrayMenuAction action, MainWindow window, ServiceProvider provider)
    {
        try
        {
            var nav = provider.GetRequiredService<INavigationService>();
            var polling = provider.GetRequiredService<ISensorPollingService>();
            var settingsStore = provider.GetRequiredService<ISettingsStore>();
            var toast = provider.GetRequiredService<IToastService>();
            var shellVm = provider.GetRequiredService<MainShellViewModel>();

            switch (action)
            {
                case TrayMenuAction.Open:
                    window.ShowAndActivateFromTray();
                    break;
                case TrayMenuAction.Overview:
                    nav.NavigateTo(NavigationRoute.Overview);
                    window.ShowAndActivateFromTray();
                    break;
                case TrayMenuAction.HardwareMonitor:
                    nav.NavigateTo(NavigationRoute.Hardware);
                    window.ShowAndActivateFromTray();
                    break;
                case TrayMenuAction.ToggleMonitoring:
                    if (polling.IsRunning)
                    {
                        await polling.StopAsync();
                        var cur = await settingsStore.LoadAsync();
                        await settingsStore.SaveAsync(cur with { MonitoringEnabled = false });
                        toast.Show("Monitoring Paused", "Hardware sensor polling paused from system tray.", DiagnosticSeverity.Information);
                    }
                    else
                    {
                        var cur = await settingsStore.LoadAsync();
                        await settingsStore.SaveAsync(cur with { MonitoringEnabled = true });
                        await polling.StartAsync();
                        toast.Show("Monitoring Resumed", "Hardware sensor polling resumed from system tray.", DiagnosticSeverity.Healthy);
                    }

                    shellVm.RefreshHardwareStatus();
                    UpdateTrayStatus(provider);
                    break;
                case TrayMenuAction.QuickDiagnostics:
                    nav.NavigateTo(NavigationRoute.Diagnostics);
                    window.ShowAndActivateFromTray();
                    var diagService = provider.GetRequiredService<IDiagnosticsService>();
                    _ = diagService.RunScanAsync(DiagnosticScanType.Quick);
                    toast.Show("Quick Diagnostics Started", "Running evidence-based local Quick Scan.", DiagnosticSeverity.Information);
                    break;
                case TrayMenuAction.Settings:
                    nav.NavigateTo(NavigationRoute.Settings);
                    window.ShowAndActivateFromTray();
                    break;
                case TrayMenuAction.Exit:
                    await HandleCloseRequestAsync(explicitExit: true);
                    break;
            }
        }
        catch (Exception ex)
        {
            var logger = provider.GetService<ILogger<App>>();
            if (logger is not null)
            {
                AppLog.UnhandledUiException(logger, ex);
            }
        }
    }

    private void UpdateTrayStatus(ServiceProvider provider)
    {
        var tray = _trayIconService;
        if (tray is null || !tray.IsActive)
        {
            return;
        }

        var polling = provider.GetService<ISensorPollingService>();
        var processMonitor = provider.GetService<IGameProcessMonitorService>();
        var isRunning = polling?.IsRunning ?? false;
        var intervalSec = polling?.PollingInterval.TotalSeconds ?? 2.0;
        var label = isRunning ? $"Active ({intervalSec:0.0}s)" : "Paused";
        var activeGame = processMonitor?.ActiveGame is { IsAmbiguous: false } g
            ? g.GameTitle ?? g.ProcessName
            : null;

        tray.UpdateStatus(isRunning, label, activeGame);
    }

    private async Task InitializeLocalPersistenceAsync(ServiceProvider provider, NavigationRoute? cliRoute, bool startMinimizedArg, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var db = provider.GetRequiredService<ILocalDatabaseService>();
            var settingsStore = provider.GetRequiredService<ISettingsStore>();
            var pollingService = provider.GetRequiredService<ISensorPollingService>();
            var processMonitor = provider.GetRequiredService<IGameProcessMonitorService>();
            var profileEngine = provider.GetRequiredService<IProfileEngineService>();
            var performanceService = provider.GetRequiredService<IPerformanceSessionService>();
            var notificationCenter = provider.GetRequiredService<INotificationCenterService>();
            var dataProvider = provider.GetRequiredService<IWorkspacePageDataProvider>();
            var shellViewModel = provider.GetRequiredService<MainShellViewModel>();
            var toast = provider.GetRequiredService<IToastService>();
            var nav = provider.GetRequiredService<INavigationService>();
            var dialogService = provider.GetRequiredService<IAppDialogService>();

            var initResult = await db.InitializeAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var health = db.CurrentHealth;

            if (initResult.IsFailure || health.State is DatabaseState.RecoveredFromCorruption or DatabaseState.SchemaTooNew or DatabaseState.Locked or DatabaseState.Error)
            {
                var severity = health.State == DatabaseState.RecoveredFromCorruption
                    ? DiagnosticSeverity.Warning
                    : DiagnosticSeverity.Critical;
                var title = health.State switch
                {
                    DatabaseState.RecoveredFromCorruption => "Local Database Recovered",
                    DatabaseState.SchemaTooNew => "Newer Database Schema Detected",
                    DatabaseState.Locked => "Local Database Temporarily Locked",
                    _ => "Local Storage Fallback Mode",
                };

                _mainWindow?.DispatcherQueue.TryEnqueue(() =>
                    toast.Show(title, health.Message, severity));
            }

            var savedOptions = initResult.IsSuccess
                ? await settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false)
                : new AppOptions();

            _mainWindow?.DispatcherQueue.TryEnqueue(() => _mainWindow?.SetReducedMotion(savedOptions.ReducedMotion));

            if (initResult.IsSuccess)
            {
                await notificationCenter.InitializeAsync(cancellationToken).ConfigureAwait(false);
            }

            var isStartingHiddenInTray = (startMinimizedArg && cliRoute is null)
                || (!startMinimizedArg && cliRoute is null && savedOptions.StartMinimizedToTray && _trayIconService?.IsActive == true);

            // Honour user's StartMinimizedToTray preference when launched normally without an explicit CLI route override.
            if (!startMinimizedArg && cliRoute is null && savedOptions.StartMinimizedToTray && _trayIconService?.IsActive == true)
            {
                _mainWindow?.DispatcherQueue.TryEnqueue(() => _mainWindow?.HideToTray());
            }

            if (initResult.IsSuccess && cliRoute is null && savedOptions.StartupRoute != nav.CurrentRoute)
            {
                _mainWindow?.DispatcherQueue.TryEnqueue(() => nav.NavigateTo(savedOptions.StartupRoute));
            }

            // Detect unfinished profile restoration journal entries and orphaned recording sessions from an interrupted run.
            if (initResult.IsSuccess && !dataProvider.IsDesignPreviewMode)
            {
                var recoveredSessions = await performanceService.CloseOrphanedSessionsOnStartupAsync(cancellationToken).ConfigureAwait(false);
                if (recoveredSessions > 0)
                {
                    await notificationCenter.PublishAsync(new NotificationPublishRequest(
                        Category: NotificationCategory.Session,
                        Severity: DiagnosticSeverity.Information,
                        Title: "Previous Session Finalized",
                        Message: $"Closed {recoveredSessions} interrupted gaming session(s) cleanly from the previous run.",
                        DeduplicationKey: "startup:orphaned-sessions",
                        ActionRoute: NavigationRoute.Performance,
                        ActionLabel: "View Sessions",
                        BypassCooldown: true), cancellationToken).ConfigureAwait(false);

                    _mainWindow?.DispatcherQueue.TryEnqueue(() =>
                        toast.Show(
                            "Previous Session Finalized",
                            $"Closed {recoveredSessions} interrupted gaming session(s) cleanly from the previous run.",
                            DiagnosticSeverity.Information));
                }

                var pendingRecovery = await profileEngine.InspectUnfinishedJournalAsync(cancellationToken).ConfigureAwait(false);
                if (pendingRecovery.Count > 0)
                {
                    await notificationCenter.PublishAsync(new NotificationPublishRequest(
                        Category: NotificationCategory.Profile,
                        Severity: DiagnosticSeverity.Warning,
                        Title: "Startup Profile Recovery Available",
                        Message: $"Detected {pendingRecovery.Count} unfinished profile journal entry(ies) from an interrupted run. Restoration after unexpected shutdown or power loss is verified safely before applying.",
                        DeduplicationKey: "startup:profile-recovery",
                        ActionRoute: NavigationRoute.Profiles,
                        ActionLabel: "Open Profiles",
                        BypassCooldown: true), cancellationToken).ConfigureAwait(false);

                    if (!isStartingHiddenInTray)
                    {
                        _mainWindow?.DispatcherQueue.TryEnqueue(() =>
                            _ = OfferStartupJournalRecoveryAsync(pendingRecovery, profileEngine, notificationCenter, dialogService, nav, toast));
                    }
                }

                // Feed the single coordinated hardware polling loop into performance ring buffer & sustained alert rules.
                _telemetrySnapshotHandler = (_, snapshot) =>
                {
                    try
                    {
                        performanceService.RecordLiveSnapshot(snapshot);
                        UpdateTrayStatus(provider);
                        _ = EvaluateNotificationsSafeAsync(notificationCenter, snapshot, processMonitor.ActiveGame, profileEngine.ActiveProfile?.ProfileId, provider);
                    }
                    catch (Exception ex)
                    {
                        var log = provider.GetService<ILogger<App>>();
                        if (log is not null)
                        {
                            AppLog.UnhandledUiException(log, ex);
                        }
                    }
                };
                pollingService.SnapshotUpdated += _telemetrySnapshotHandler;

                // Wire verified game lifecycle events to automatic per-game profile activation & session recording.
                _activeGameLifecycleHandler = (_, session) =>
                {
                    UpdateTrayStatus(provider);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await profileEngine.HandleActiveGameChangedAsync(session);
                            await performanceService.HandleActiveGameChangedAsync(session);
                        }
                        catch (Exception ex)
                        {
                            var log = provider.GetService<ILogger<App>>();
                            if (log is not null)
                            {
                                AppLog.UnhandledUiException(log, ex);
                            }
                        }
                    });
                };
                processMonitor.ActiveGameChanged += _activeGameLifecycleHandler;
            }

            // Configure and start coordinated read-only monitors only when enabled (0 background loops when disabled).
            pollingService.SetPreset(savedOptions.MonitoringPreset, savedOptions.PollingIntervalMs);
            if (!dataProvider.IsDesignPreviewMode)
            {
                var startTasks = new List<Task>(2);
                if (savedOptions.EnableProcessDetection)
                {
                    startTasks.Add(processMonitor.StartAsync(cancellationToken));
                }

                if (savedOptions.MonitoringEnabled)
                {
                    startTasks.Add(pollingService.StartAsync(cancellationToken));
                }

                if (startTasks.Count > 0)
                {
                    await Task.WhenAll(startTasks).ConfigureAwait(false);
                }

                // Only refresh the optional integration hub eagerly if the user launched directly into an integration-backed route.
                if (cliRoute is NavigationRoute.Integrations or NavigationRoute.Cooling or NavigationRoute.RgbLighting)
                {
                    var integrationHub = provider.GetService<IIntegrationHubService>();
                    if (integrationHub is not null)
                    {
                        await integrationHub.RefreshAllStatusesAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            UpdateTrayStatus(provider);
            _mainWindow?.DispatcherQueue.TryEnqueue(shellViewModel.RefreshHardwareStatus);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown during startup initialization.
        }
        catch (Exception ex)
        {
            var logger = provider.GetService<ILogger<App>>();
            if (logger is not null)
            {
                AppLog.UnhandledUiException(logger, ex);
            }
        }
    }

    private static async Task EvaluateNotificationsSafeAsync(
        INotificationCenterService notificationCenter,
        HardwarePollSnapshot snapshot,
        ActiveGameSessionState? activeGame,
        string? activeProfileId,
        ServiceProvider provider)
    {
        try
        {
            await notificationCenter.EvaluateTelemetryTickAsync(snapshot, activeGame, activeProfileId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var logger = provider.GetService<ILogger<App>>();
            if (logger is not null)
            {
                AppLog.UnhandledUiException(logger, ex);
            }
        }
    }

    private static async Task OfferStartupJournalRecoveryAsync(
        IReadOnlyList<UnfinishedJournalInspectionItem> pendingEntries,
        IProfileEngineService profileEngine,
        INotificationCenterService notificationCenter,
        IAppDialogService dialogService,
        INavigationService nav,
        IToastService toast)
    {
        var summaryLines = string.Join("\n", pendingEntries.Take(4).Select(e =>
            $"• {e.ActionType}: {e.TargetKey} (original: {e.OriginalValue})"));
        var moreNote = pendingEntries.Count > 4 ? $"\n… and {pendingEntries.Count - 4} more entry(ies)." : string.Empty;

        var restoreNow = await dialogService.ShowConfirmationAsync(
            "Startup Profile Recovery Detected",
            $"The previous run exited while {pendingEntries.Count} reversible profile action(s) were active:\n\n{summaryLines}{moreNote}\n\n" +
            "Restoration cannot be guaranteed after unexpected power loss, but GamePilot can safely inspect and restore supported entries now.",
            "Restore Now",
            "Review in Profiles");

        if (restoreNow)
        {
            var result = await profileEngine.RecoverUnfinishedJournalAsync();
            if (result.IsSuccess && result.Value is not null)
            {
                var report = result.Value;
                var msg = $"Restored {report.RestoredCount} entry(ies), skipped {report.SkippedConflictCount} due to external change, {report.FailedCount} failed.";
                toast.Show("Startup Recovery Complete", msg, report.FailedCount > 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Healthy);
                await notificationCenter.PublishAsync(new NotificationPublishRequest(
                    Category: NotificationCategory.Profile,
                    Severity: report.FailedCount > 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Healthy,
                    Title: "Startup Profile Recovery Finished",
                    Message: msg,
                    DeduplicationKey: "startup:profile-recovery-complete",
                    ActionRoute: NavigationRoute.Profiles,
                    ActionLabel: "View Restoration History",
                    BypassCooldown: true));
            }
            else if (result.IsFailure)
            {
                toast.Show("Startup Recovery Notice", result.Error?.Message ?? "Could not complete startup profile recovery.", DiagnosticSeverity.Warning);
            }
        }
        else
        {
            nav.NavigateTo(NavigationRoute.Profiles);
        }
    }

    private static ServiceProvider BuildServiceProvider(string[] commandLineArgs)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Information));
        services.AddSingleton<IUriLaunchHandler, WinUiUriLaunchHandler>();
        services.AddSingleton<IFilePickerService, WinUiFilePickerService>();
        var customDataRoot = TryResolveValidatedDataDirectoryOverride(commandLineArgs);
        services.AddGamePilotCoreAndInfrastructure(customDataRoot);
        services.AddGamePilotHardwareMonitoring();

        // Replace default headless notification sender with real Windows App SDK AppNotificationManager wrapper.
        services.AddSingleton<IWindowsDesktopNotificationSender, WinUiAppNotificationSender>();
        services.AddSingleton<WindowsTrayIconService>();

#if DEBUG
        var enableDesignPreview = commandLineArgs.Any(arg =>
            string.Equals(arg, "--design-preview", StringComparison.OrdinalIgnoreCase));
        if (enableDesignPreview)
        {
            services.AddSingleton<IWorkspacePageDataProvider, DesignTimeDataProvider>();
        }
#else
        _ = commandLineArgs;
#endif

        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<IAppDialogService, WinUiDialogService>();
        services.AddSingleton<IPageFactory, WinUiPageFactory>();
        services.AddSingleton<MainShellViewModel>();
        services.AddSingleton<OverviewViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    private static string? TryResolveValidatedDataDirectoryOverride(string[] commandLineArgs)
    {
        for (var i = 1; i < commandLineArgs.Length; i++)
        {
            var arg = commandLineArgs[i];
            string? candidate = null;
            if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                candidate = arg["--data-dir=".Length..].Trim().Trim('"');
            }
            else if (string.Equals(arg, "--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < commandLineArgs.Length)
            {
                candidate = commandLineArgs[i + 1].Trim().Trim('"');
            }

            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            if (LocalFileSecurityHelper.IsSafeLocalFilePath(
                    candidate,
                    requireFixedDrive: true,
                    rejectProtectedSystemPaths: true))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private static (NavigationRoute? Route, bool StartMinimized) ApplySafeCommandLineOverrides(MainWindow window, string[] commandLineArgs)
    {
        int? width = null;
        int? height = null;
        NavigationRoute? initialRoute = null;
        string? initialSubTab = null;
        var collapseSidebar = false;
        var startMinimized = false;

        for (var i = 1; i < commandLineArgs.Length; i++)
        {
            var arg = commandLineArgs[i];
            if (arg.StartsWith("--window-size=", StringComparison.OrdinalIgnoreCase))
            {
                var raw = arg["--window-size=".Length..];
                var parts = raw.Split('x', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length == 2 &&
                    int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedW) &&
                    int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedH))
                {
                    width = parsedW;
                    height = parsedH;
                }
            }
            else if (arg.StartsWith("--route=", StringComparison.OrdinalIgnoreCase))
            {
                var rawRoute = arg["--route=".Length..];
                if (Enum.TryParse<NavigationRoute>(rawRoute, ignoreCase: true, out var parsedRoute))
                {
                    initialRoute = parsedRoute;
                }
            }
            else if (arg.StartsWith("--subtab=", StringComparison.OrdinalIgnoreCase))
            {
                initialSubTab = arg["--subtab=".Length..].Trim().ToLowerInvariant();
            }
            else if (string.Equals(arg, "--sidebar=collapsed", StringComparison.OrdinalIgnoreCase))
            {
                collapseSidebar = true;
            }
            else if (string.Equals(arg, WindowsStartupRegistrationService.MinimizedArgument, StringComparison.OrdinalIgnoreCase))
            {
                startMinimized = true;
            }
        }

        if (width is not null || height is not null || initialRoute is not null || !string.IsNullOrWhiteSpace(initialSubTab) || collapseSidebar)
        {
            window.ApplyLaunchOverrides(width, height, initialRoute, collapseSidebar, initialSubTab);
        }

        return (initialRoute, startMinimized);
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (Volatile.Read(ref _shutdownCompleted) == 1)
        {
            return;
        }

        args.Cancel = true;

        if (Volatile.Read(ref _isShuttingDown) == 1 || _closePromptInFlight)
        {
            return;
        }

        _ = HandleCloseRequestAsync(explicitExit: false);
    }

    private async Task HandleCloseRequestAsync(bool explicitExit)
    {
        if (Volatile.Read(ref _isShuttingDown) == 1 || Volatile.Read(ref _shutdownCompleted) == 1 || _closePromptInFlight)
        {
            return;
        }

        _closePromptInFlight = true;
        try
        {
            var provider = _serviceProvider;
            var window = _mainWindow;
            if (provider is null || window is null)
            {
                await ShutdownGracefullyAsync();
                return;
            }

            var perfService = provider.GetService<IPerformanceSessionService>();
            var activeSession = perfService?.ActiveSession;

            // Phase 12 exact close policy: if a session is actively recording, always prompt 3-way decision.
            if (activeSession is not null)
            {
                window.ShowAndActivateFromTray();
                var dialogService = provider.GetRequiredService<IAppDialogService>();
                var decision = await dialogService.ShowActiveSessionClosePromptAsync(activeSession.GameTitle);
                if (decision == CloseBehaviorDecision.Cancel)
                {
                    return;
                }

                if (decision == CloseBehaviorDecision.MinimizeToTray && _trayIconService?.IsActive == true)
                {
                    window.HideToTray();
                    return;
                }

                await ShutdownGracefullyAsync();
                return;
            }

            // If user clicked the window close button (not Tray > Exit) and MinimizeToTrayOnClose is enabled, hide cleanly.
            if (!explicitExit && _trayIconService?.IsActive == true)
            {
                var settingsStore = provider.GetService<ISettingsStore>();
                var options = settingsStore is not null ? await settingsStore.LoadAsync() : new AppOptions();
                if (options.MinimizeToTrayOnClose)
                {
                    window.HideToTray();
                    return;
                }
            }

            await ShutdownGracefullyAsync();
        }
        finally
        {
            _closePromptInFlight = false;
        }
    }

    private async Task ShutdownGracefullyAsync()
    {
        if (Interlocked.Exchange(ref _isShuttingDown, 1) != 0)
        {
            return;
        }

        try
        {
            await _shutdownCts.CancelAsync().ConfigureAwait(false);
        }
        catch
        {
            // Ignore cancellation errors during teardown.
        }

        var window = _mainWindow;
        window?.DispatcherQueue.TryEnqueue(() => window.DetachActivePage());

        if (_trayIconService is not null)
        {
            _trayIconService.ActionInvoked -= OnTrayActionInvoked;
            _trayIconService.Dispose();
            _trayIconService = null;
        }

        var provider = _serviceProvider;
        _serviceProvider = null;

        if (provider is not null)
        {
            var logger = provider.GetService<ILogger<App>>();
            if (logger is not null)
            {
                AppLog.AppShuttingDown(logger);
            }

            if (_telemetrySnapshotHandler is not null)
            {
                var pollingService = provider.GetService<ISensorPollingService>();
                if (pollingService is not null)
                {
                    pollingService.SnapshotUpdated -= _telemetrySnapshotHandler;
                }

                _telemetrySnapshotHandler = null;
            }

            if (_activeGameLifecycleHandler is not null)
            {
                var processMonitor = provider.GetService<IGameProcessMonitorService>();
                if (processMonitor is not null)
                {
                    processMonitor.ActiveGameChanged -= _activeGameLifecycleHandler;
                }

                _activeGameLifecycleHandler = null;
            }

            using var teardownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                var lifecycle = provider.GetService<IAppLifecycleCoordinator>();
                if (lifecycle is not null)
                {
                    await lifecycle.ExecuteCleanShutdownAsync(teardownTimeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                if (logger is not null)
                {
                    AppLog.UnhandledUiException(logger, ex);
                }
            }

            try
            {
                var disposeTask = provider.DisposeAsync().AsTask();
                _ = await Task.WhenAny(disposeTask, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (logger is not null)
                {
                    AppLog.UnhandledUiException(logger, ex);
                }
            }
        }

        _shutdownCts.Dispose();
        Volatile.Write(ref _shutdownCompleted, 1);
        if (window is not null)
        {
            window.DispatcherQueue.TryEnqueue(() => window.Close());
        }
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (_mainWindow is not null)
        {
            _mainWindow.AppWindow.Closing -= OnAppWindowClosing;
            _mainWindow.Closed -= OnMainWindowClosed;
        }

        if (Volatile.Read(ref _shutdownCompleted) == 0 && Volatile.Read(ref _isShuttingDown) == 0)
        {
            _ = ShutdownGracefullyAsync();
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            var logger = _serviceProvider?.GetService<ILogger<App>>();
            if (logger is not null && e.Exception is not null)
            {
                AppLog.UnhandledUiException(logger, e.Exception);
            }
        }
        catch
        {
            // Never throw inside unhandled exception handler.
        }
    }

    public void Dispose()
    {
        _shutdownCts.Dispose();
    }
}
