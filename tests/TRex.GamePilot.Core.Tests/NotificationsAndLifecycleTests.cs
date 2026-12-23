using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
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
using TRex.GamePilot.Infrastructure.Games;
using TRex.GamePilot.Infrastructure.Integrations;
using TRex.GamePilot.Infrastructure.Lifecycle;
using TRex.GamePilot.Infrastructure.Notifications;
using TRex.GamePilot.Infrastructure.Performance;
using TRex.GamePilot.Infrastructure.Persistence;
using TRex.GamePilot.Infrastructure.Profiles;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class NotificationsAndLifecycleTests
{
    private sealed class FakeClock(DateTimeOffset now) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private sealed class TempAppPaths : IAppPaths, IDisposable
    {
        public TempAppPaths()
        {
            RootDirectory = Path.Combine(Path.GetTempPath(), "TRexGamePilotPhase12Tests", Guid.NewGuid().ToString("N"));
            EnsureDirectoriesExist();
        }

        public string RootDirectory { get; }
        public string DataDirectory => Path.Combine(RootDirectory, "data");
        public string LogsDirectory => Path.Combine(RootDirectory, "logs");
        public string ExportsDirectory => Path.Combine(RootDirectory, "exports");
        public string CacheDirectory => Path.Combine(RootDirectory, "cache");
        public string DatabaseFilePath => Path.Combine(DataDirectory, "gamepilot.db");

        public void EnsureDirectoriesExist()
        {
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(LogsDirectory);
            Directory.CreateDirectory(ExportsDirectory);
            Directory.CreateDirectory(CacheDirectory);
        }

        public OperationResult<string> ResolveSafeSubPath(string baseDirectory, string relativePath) =>
            OperationResult.Success(Path.GetFullPath(Path.Combine(baseDirectory, relativePath)));

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootDirectory))
                {
                    Directory.Delete(RootDirectory, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    private sealed class FakeDesktopSender : IWindowsDesktopNotificationSender
    {
        public bool Supported { get; set; } = true;
        public bool PermissionGranted { get; set; } = true;
        public bool FailSend { get; set; }
        public List<NotificationRecord> Sent { get; } = [];

        public WindowsNotificationCapability GetCapability() => new(
            Supported,
            PermissionGranted,
            Supported && PermissionGranted ? "Enabled" : "Unavailable");

        public OperationResult<bool> TrySend(NotificationRecord record)
        {
            if (FailSend)
            {
                return OperationResult.Failure<bool>("TOAST_FAILED", "Simulated Windows toast error.");
            }

            Sent.Add(record);
            return OperationResult.Success(true);
        }
    }

    private sealed class InMemoryStartupRegistryStore : IStartupRunRegistryStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public bool IsSupported { get; set; } = true;

        public string? ReadValue(string valueName) =>
            _values.TryGetValue(valueName, out var val) ? val : null;

        public OperationResult<bool> WriteValue(string valueName, string commandLine)
        {
            _values[valueName] = commandLine;
            return OperationResult.Success(true);
        }

        public OperationResult<bool> DeleteValue(string valueName)
        {
            _values.Remove(valueName);
            return OperationResult.Success(true);
        }
    }

    private sealed class FakePowerPlanProvider : IPowerPlanProvider
    {
        public Guid ActiveGuid { get; set; } = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");

        public PowerPlanCapabilityStatus InspectCapability()
        {
            var plans = new List<WindowsPowerPlanInfo>
            {
                new(Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e"), "Balanced", ActiveGuid == Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e")),
                new(Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), "High Performance", ActiveGuid == Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")),
            };
            return new PowerPlanCapabilityStatus(true, true, plans.First(p => p.IsActive), plans, "Supported");
        }

        public OperationResult<Guid> GetActivePlanGuid() => OperationResult.Success(ActiveGuid);

        public OperationResult<bool> SetActivePlan(Guid schemeGuid)
        {
            ActiveGuid = schemeGuid;
            return OperationResult.Success(true);
        }
    }

    private sealed class FakeProcessActionHandler : IProfileProcessActionHandler
    {
        public OperationResult<int> LaunchExecutable(string executablePath, string? arguments = null) =>
            OperationResult.Success(9001);

        public bool IsProcessRunning(int processId, string expectedProcessName) => false;

        public IReadOnlyList<(int ProcessId, string ProcessName, string? ImagePath)> FindRunningByProcessName(string processName) => [];

        public OperationResult<bool> RequestGracefulClose(int processId, string expectedProcessName) =>
            OperationResult.Success(true);
    }

    private sealed class FakeIntegrationAdapter(string id, bool throwOnDisconnect = false) : IIntegrationAdapter
    {
        public int DisconnectCalls { get; private set; }

        public IntegrationDescriptor Descriptor { get; } = new(
            id, id, "Optional Test", "Test", "MIT", "MIT", "https://example.com", "127.0.0.1:6742",
            false, true, IntegrationCapabilities.ReadTelemetry, ["Test"]);

        public IntegrationStatusReport CurrentStatus { get; private set; } = new(
            id, id, "Optional Test", "1.0", true, ProviderConnectionState.Connected, "CONNECTED",
            IntegrationCapabilities.ReadTelemetry, "Note", "Connected", null, "127.0.0.1:6742", "https://example.com", DateTimeOffset.UtcNow);

        public Task<IntegrationStatusReport> InspectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(CurrentStatus);

        public Task<OperationResult<IntegrationStatusReport>> ConnectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Success(CurrentStatus));

        public Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(CancellationToken cancellationToken = default)
        {
            DisconnectCalls++;
            if (throwOnDisconnect)
            {
                throw new InvalidOperationException("Simulated adapter disconnect crash.");
            }

            CurrentStatus = CurrentStatus with { State = ProviderConnectionState.Disconnected, StatusLabel = "DISCONNECTED" };
            return Task.FromResult(OperationResult.Success(CurrentStatus));
        }

        public Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Failure<bool>("NA", "NA"));
    }

    [Fact]
    public async Task NotificationCenter_PersistsUnreadReadDismissClear_AndRespectsCategoryToggles()
    {
        using var paths = new TempAppPaths();
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
        using var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        Assert.True((await db.InitializeAsync()).IsSuccess);

        var settings = new SqliteSettingsStore(db, clock, NullLogger<SqliteSettingsStore>.Instance);
        var repo = new SqliteNotificationRepository(db);
        var sender = new FakeDesktopSender();
        using var service = new NotificationCenterService(repo, settings, sender, clock, NullLogger<NotificationCenterService>.Instance);
        await service.InitializeAsync();

        var r1 = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Profile, DiagnosticSeverity.Information, "Profile Restored", "Power plan restored cleanly.", "profile:restored"));
        var r2 = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Thermal, DiagnosticSeverity.Warning, "CPU Warm", "CPU sustained at 89°C.", "thermal:cpu"));

        Assert.Equal(NotificationPublishStatus.Published, r1.Status);
        Assert.Equal(NotificationPublishStatus.Published, r2.Status);
        Assert.Equal(2, service.UnreadCount);

        Assert.True((await service.MarkReadAsync(r1.Record!.Id)).Value);
        Assert.Equal(1, service.UnreadCount);

        Assert.True((await service.DismissAsync(r2.Record!.Id)).Value);
        Assert.Equal(0, service.UnreadCount);
        Assert.Single(await service.GetNotificationsAsync());

        // Disable thermal alerts and verify suppression
        var cur = await settings.LoadAsync();
        await settings.SaveAsync(cur with { EnableThermalAlerts = false });
        var suppressed = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Thermal, DiagnosticSeverity.Warning, "CPU Hot", "Still hot", "thermal:cpu-2", BypassCooldown: true));
        Assert.Equal(NotificationPublishStatus.SuppressedByCategory, suppressed.Status);

        // ClearAllAsync permanently deletes both visible and previously dismissed rows (2 total).
        Assert.Equal(2, (await service.ClearAllAsync()).Value);
        Assert.Empty(await service.GetNotificationsAsync());
    }

    [Fact]
    public async Task NotificationCenter_EnforcesCooldownDeduplication_AndPrunesRetention()
    {
        using var paths = new TempAppPaths();
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
        using var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        await db.InitializeAsync();

        var settings = new SqliteSettingsStore(db, clock, NullLogger<SqliteSettingsStore>.Instance);
        var cur = await settings.LoadAsync();
        await settings.SaveAsync(cur with { AlertCooldownMinutes = 5, NotificationRetentionDays = 7 });

        using var service = new NotificationCenterService(
            new SqliteNotificationRepository(db), settings, new FakeDesktopSender(), clock, NullLogger<NotificationCenterService>.Instance);

        var first = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Memory, DiagnosticSeverity.Warning, "High RAM", "91% RAM used", "memory:high"));
        Assert.Equal(NotificationPublishStatus.Published, first.Status);

        // 2 minutes later: deduplicated by 5-minute cooldown
        clock.UtcNow = clock.UtcNow.AddMinutes(2);
        var dup = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Memory, DiagnosticSeverity.Warning, "High RAM", "92% RAM used", "memory:high"));
        Assert.Equal(NotificationPublishStatus.SuppressedByCooldown, dup.Status);

        // 6 minutes after first: allowed again
        clock.UtcNow = clock.UtcNow.AddMinutes(4);
        var second = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Memory, DiagnosticSeverity.Warning, "High RAM", "93% RAM used", "memory:high"));
        Assert.Equal(NotificationPublishStatus.Published, second.Status);
        Assert.Equal(2, (await service.GetNotificationsAsync()).Count);

        // Advance 10 days -> auto-prune removes both expired notifications
        clock.UtcNow = clock.UtcNow.AddDays(10);
        var pruned = await service.PruneExpiredAsync();
        Assert.True(pruned.IsSuccess);
        Assert.Equal(2, pruned.Value);
        Assert.Empty(await service.GetNotificationsAsync());
    }

    [Fact]
    public async Task NotificationCenter_QuietHoursAndActiveGameSuppression_WorkCorrectly()
    {
        using var paths = new TempAppPaths();
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
        using var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        await db.InitializeAsync();

        var settings = new SqliteSettingsStore(db, clock, NullLogger<SqliteSettingsStore>.Instance);
        var cur = await settings.LoadAsync();
        await settings.SaveAsync(cur with
        {
            QuietHoursEnabled = true,
            QuietHoursStartHour = 22,
            QuietHoursEndHour = 7,
            EnableWindowsDesktopNotifications = true,
            SuppressNonCriticalDuringGame = true,
        });

        var localTime = new TimeSpan(23, 30, 0); // inside 22:00 -> 07:00 overnight quiet hours
        ActiveGameSessionState? activeGame = null;
        var sender = new FakeDesktopSender();

        using var service = new NotificationCenterService(
            new SqliteNotificationRepository(db),
            settings,
            sender,
            clock,
            NullLogger<NotificationCenterService>.Instance,
            localTimeProvider: () => localTime,
            activeGameProvider: () => activeGame);

        Assert.True(service.IsWithinQuietHours(new TimeSpan(23, 30, 0), 22, 7));
        Assert.True(service.IsWithinQuietHours(new TimeSpan(3, 15, 0), 22, 7));
        Assert.False(service.IsWithinQuietHours(new TimeSpan(14, 0, 0), 22, 7));
        Assert.True(service.IsWithinQuietHours(new TimeSpan(14, 0, 0), 13, 17));

        // Non-critical suppressed during quiet hours
        var warnInQuiet = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Thermal, DiagnosticSeverity.Warning, "Warm CPU", "88°C", "q:warn"));
        Assert.Equal(NotificationPublishStatus.SuppressedByQuietHours, warnInQuiet.Status);

        // Critical persists in-app during quiet hours, but suppresses Windows desktop toast popup!
        var critInQuiet = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Thermal, DiagnosticSeverity.Critical, "Critical CPU Temp", "98°C", "q:crit"));
        Assert.Equal(NotificationPublishStatus.Published, critInQuiet.Status);
        Assert.False(critInQuiet.DeliveredToWindows);
        Assert.Empty(sender.Sent);

        // Daytime with active game -> non-critical suppressed by active-game rule
        localTime = new TimeSpan(14, 0, 0);
        activeGame = new ActiveGameSessionState("g1", "Cyberpunk 2077", 4444, "Cyberpunk2077.exe", @"C:\Games\cp.exe", GameDetectionConfidence.High, false, ["g1"], clock.UtcNow, null);
        var suppressedInGame = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Session, DiagnosticSeverity.Information, "Session Note", "Info", "g:info"));
        Assert.Equal(NotificationPublishStatus.SuppressedByActiveGame, suppressedInGame.Status);

        // Daytime without active game -> delivered to both in-app & Windows desktop toast
        activeGame = null;
        var delivered = await service.PublishAsync(new NotificationPublishRequest(
            NotificationCategory.Session, DiagnosticSeverity.Information, "Session Complete", "Saved cleanly", "g:done"));
        Assert.Equal(NotificationPublishStatus.Published, delivered.Status);
        Assert.True(delivered.DeliveredToWindows);
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task NotificationCenter_SustainedTelemetryThreshold_RequiresThreeSamples_AndDesktopFailureDegradesGracefully()
    {
        using var paths = new TempAppPaths();
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        using var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        await db.InitializeAsync();

        var settings = new SqliteSettingsStore(db, clock, NullLogger<SqliteSettingsStore>.Instance);
        var cur = await settings.LoadAsync();
        await settings.SaveAsync(cur with
        {
            EnableWindowsDesktopNotifications = true,
            CpuTempAlertThresholdCelsius = 88,
            AlertCooldownMinutes = 10,
        });

        // Simulate Windows toast failure -> must gracefully fall back to in-app feed
        var failingSender = new FakeDesktopSender { FailSend = true };
        using var service = new NotificationCenterService(
            new SqliteNotificationRepository(db), settings, failingSender, clock, NullLogger<NotificationCenterService>.Instance);

        HardwarePollSnapshot BuildHotSnap(double cpuTemp) => new(
            clock.UtcNow, "LHM", ProviderConnectionState.Connected, [],
            [SensorReadingNormalizer.Normalize("cpu/temp", "cpu/0", "CPU", HardwareCategory.Processor, "CPU Package", HardwareSensorType.Temperature, cpuTemp, clock.UtcNow, "LHM")],
            false, null);

        // 2 ticks above threshold -> no alert yet (anti-spike guard)
        await service.EvaluateTelemetryTickAsync(BuildHotSnap(90.0), null, null);
        await service.EvaluateTelemetryTickAsync(BuildHotSnap(91.0), null, null);
        Assert.Empty(await service.GetNotificationsAsync());

        // 3rd consecutive tick -> triggers alert locally even when Windows desktop toast fails
        await service.EvaluateTelemetryTickAsync(BuildHotSnap(92.0), null, null);
        var active = await service.GetNotificationsAsync();
        var alert = Assert.Single(active);
        Assert.Equal(NotificationCategory.Thermal, alert.Category);
        Assert.False(alert.DeliveredToWindows);

        // 4th tick immediately after -> deduplicated by cooldown (still only 1 alert)
        await service.EvaluateTelemetryTickAsync(BuildHotSnap(93.0), null, null);
        Assert.Single(await service.GetNotificationsAsync());
    }

    [Fact]
    public void StartupRegistrationService_RegistersRemovesAndUpdatesMinimizedFlagSafely()
    {
        var store = new InMemoryStartupRegistryStore();
        var svc = new WindowsStartupRegistrationService(store, () => @"C:\Program Files\TRexGamePilot\TRex.GamePilot.App.exe");

        var initial = svc.InspectStatus();
        Assert.True(initial.IsSupported);
        Assert.False(initial.IsEnabled);

        var enableNormal = svc.SetStartupEnabled(enabled: true, startMinimizedToTray: false);
        Assert.True(enableNormal.IsSuccess);
        Assert.True(enableNormal.Value!.IsEnabled);
        Assert.False(enableNormal.Value.StartsMinimizedToTray);
        Assert.Equal("\"C:\\Program Files\\TRexGamePilot\\TRex.GamePilot.App.exe\"", enableNormal.Value.RegisteredCommandLine);

        var enableMin = svc.SetStartupEnabled(enabled: true, startMinimizedToTray: true);
        Assert.True(enableMin.IsSuccess);
        Assert.True(enableMin.Value!.StartsMinimizedToTray);
        Assert.Contains(WindowsStartupRegistrationService.MinimizedArgument, enableMin.Value.RegisteredCommandLine, StringComparison.Ordinal);

        var disabled = svc.SetStartupEnabled(enabled: false, startMinimizedToTray: false);
        Assert.True(disabled.IsSuccess);
        Assert.False(disabled.Value!.IsEnabled);
        Assert.Null(disabled.Value.RegisteredCommandLine);

        // Rejects non-.exe paths safely
        var invalidPathSvc = new WindowsStartupRegistrationService(store, () => @"C:\Temp\not-an-exe.txt");
        Assert.True(invalidPathSvc.SetStartupEnabled(true, false).IsFailure);
    }

    [Fact]
    public async Task AppLifecycleCoordinator_CleanShutdown_StopsSessionRestoresProfileStopsWorkersAndIsolatesErrors()
    {
        using var paths = new TempAppPaths();
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero));
        using var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        await db.InitializeAsync();

        var settings = new SqliteSettingsStore(db, clock, NullLogger<SqliteSettingsStore>.Instance);
        var gamesRepo = new SqliteGameRepository(db);
        var profilesRepo = new SqliteProfileRepository(db);
        var journalRepo = new SqliteProfileActionJournalRepository(db);
        var sessionsRepo = new SqliteGamingSessionRepository(db);
        var prefsRepo = new SqliteIntegrationPreferenceRepository(db);

        var powerProvider = new FakePowerPlanProvider();
        var balancedGuid = powerProvider.ActiveGuid;
        var highPerfGuid = Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

        await using var simHw = new SimulatedHardwareProvider(clock);
        await using var polling = new SensorPollingService(simHw, clock, NullLogger<SensorPollingService>.Instance, minIntervalMs: 50);
        polling.SetPreset(MonitoringPreset.LowResource, 200);
        await polling.StartAsync();

        var library = new GameLibraryService(gamesRepo, settings, [], clock, NullLogger<GameLibraryService>.Instance);
        await using var procMonitor = new GameProcessMonitorService(
            new EmptyProcessEnumerator(), library, clock, NullLogger<GameProcessMonitorService>.Instance, TimeSpan.FromMilliseconds(200));
        await procMonitor.StartAsync();

        using var profileEngine = new ProfileEngineService(
            profilesRepo, journalRepo, gamesRepo, powerProvider, new FakeProcessActionHandler(), clock, NullLogger<ProfileEngineService>.Instance, polling);

        var customProfile = new PersistedProfileRecord(
            "prof-high", "Gaming High Perf", "Test profile", MonitoringPreset.Balanced, false, false,
            highPerfGuid.ToString(), true, clock.UtcNow, clock.UtcNow, true, "[\"CPU\"]", "{}", "[]", "[]");
        Assert.True((await profilesRepo.UpsertAsync(customProfile)).IsSuccess);
        Assert.True((await profileEngine.ActivateProfileAsync("prof-high", ProfileActivationTrigger.Manual)).IsSuccess);
        Assert.Equal(highPerfGuid, powerProvider.ActiveGuid);

        await using var perfService = new PerformanceSessionService(
            sessionsRepo, gamesRepo, profilesRepo, settings, new PresentMonFrameRateProvider(), new TelemetryCsvExporter(paths), clock, NullLogger<PerformanceSessionService>.Instance);
        Assert.True((await perfService.StartManualSessionAsync("Shutdown Test Session")).IsSuccess);

        var goodAdapter = new FakeIntegrationAdapter("openrgb");
        var throwingAdapter = new FakeIntegrationAdapter("broken-ext", throwOnDisconnect: true);
        var hub = new IntegrationHubService([goodAdapter, throwingAdapter], prefsRepo, clock, NullLogger<IntegrationHubService>.Instance);

        var coordinator = new AppLifecycleCoordinator(
            perfService, profileEngine, procMonitor, NullLogger<AppLifecycleCoordinator>.Instance, polling, hub);

        Assert.True(coordinator.HasActiveRecordingSession);

        var summary = await coordinator.ExecuteCleanShutdownAsync();

        Assert.True(summary.ActiveSessionStopped);
        Assert.True(summary.ActiveProfileRestored);
        Assert.True(summary.PollingStopped);
        Assert.True(summary.ProcessMonitorStopped);
        Assert.Equal(1, summary.IntegrationsDisconnected); // goodAdapter disconnected; throwingAdapter isolated!
        Assert.Equal(1, goodAdapter.DisconnectCalls);
        Assert.Equal(1, throwingAdapter.DisconnectCalls);
        Assert.False(coordinator.HasActiveRecordingSession);
        Assert.False(polling.IsRunning);
        Assert.False(procMonitor.IsRunning);
        Assert.Equal(balancedGuid, powerProvider.ActiveGuid); // Windows power plan restored cleanly!
        Assert.Empty(await journalRepo.GetUnfinishedAsync()); // Durable journal cleanly marked Restored!
    }

    private sealed class EmptyProcessEnumerator : IProcessEnumerator
    {
        public IReadOnlyList<RunningProcessSnapshot> EnumerateProcesses() => [];
    }
}
