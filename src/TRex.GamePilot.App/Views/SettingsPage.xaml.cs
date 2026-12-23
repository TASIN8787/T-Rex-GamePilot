using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Notifications;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.App.Views;

public sealed partial class SettingsPage : UserControl
{
    private static readonly NavigationRoute[] StartupRoutes =
    [
        NavigationRoute.Overview,
        NavigationRoute.Hardware,
        NavigationRoute.GameLibrary,
        NavigationRoute.Performance,
        NavigationRoute.Diagnostics,
        NavigationRoute.Settings,
    ];

    private static readonly int[] RetentionDayChoices = [7, 14, 30, 90, 365];
    private static readonly int[] DatabaseCapChoices = [100, 250, 500, 1000, 2000];
    private static readonly int[] SnapshotIntervalChoices = [2, 5, 10, 15, 30];
    private static readonly int[] CooldownMinuteChoices = [1, 5, 10, 15, 30];
    private static readonly int[] NotificationRetentionChoices = [1, 3, 7, 14, 30];
    private static readonly int[] ThermalThresholdChoices = [75, 80, 85, 88, 90, 95];
    private static readonly int[] MemoryThresholdChoices = [80, 85, 90, 95];

    private readonly IReadOnlyList<SettingsCategoryDescriptor> _categories;
    private readonly ISettingsStore _settingsStore;
    private readonly ILocalDatabaseService _databaseService;
    private readonly IConfigurationTransferService _configTransfer;
    private readonly ISensorPollingService _pollingService;
    private readonly IGameLibraryService _gameLibraryService;
    private readonly IGameProcessMonitorService _gameProcessMonitor;
    private readonly IPerformanceSessionService _performanceSessionService;
    private readonly IIntegrationHubService _integrationHubService;
    private readonly ICoolingControlService _coolingControlService;
    private readonly IRgbLightingService _rgbLightingService;
    private readonly INotificationCenterService _notificationCenter;
    private readonly IStartupRegistrationService _startupRegistration;
    private readonly IAppDialogService _dialogService;
    private readonly IToastService _toastService;
    private readonly IAppPaths _appPaths;
    private readonly IAppInfoProvider _appInfo;

    private AppOptions _options = new();
    private DatabaseHealthSnapshot _dbHealth;
    private SettingsCategoryDescriptor _selectedCategory;
    private bool _suppressEvents;

    public SettingsPage(
        IWorkspacePageDataProvider dataProvider,
        ISettingsStore settingsStore,
        ILocalDatabaseService databaseService,
        IConfigurationTransferService configTransfer,
        ISensorPollingService pollingService,
        IGameLibraryService gameLibraryService,
        IGameProcessMonitorService gameProcessMonitor,
        IPerformanceSessionService performanceSessionService,
        IIntegrationHubService integrationHubService,
        ICoolingControlService coolingControlService,
        IRgbLightingService rgbLightingService,
        INotificationCenterService notificationCenter,
        IStartupRegistrationService startupRegistration,
        IAppDialogService dialogService,
        IToastService toastService,
        IAppPaths appPaths,
        IAppInfoProvider appInfo)
    {
        ArgumentNullException.ThrowIfNull(dataProvider);
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _configTransfer = configTransfer ?? throw new ArgumentNullException(nameof(configTransfer));
        _pollingService = pollingService ?? throw new ArgumentNullException(nameof(pollingService));
        _gameLibraryService = gameLibraryService ?? throw new ArgumentNullException(nameof(gameLibraryService));
        _gameProcessMonitor = gameProcessMonitor ?? throw new ArgumentNullException(nameof(gameProcessMonitor));
        _performanceSessionService = performanceSessionService ?? throw new ArgumentNullException(nameof(performanceSessionService));
        _integrationHubService = integrationHubService ?? throw new ArgumentNullException(nameof(integrationHubService));
        _coolingControlService = coolingControlService ?? throw new ArgumentNullException(nameof(coolingControlService));
        _rgbLightingService = rgbLightingService ?? throw new ArgumentNullException(nameof(rgbLightingService));
        _notificationCenter = notificationCenter ?? throw new ArgumentNullException(nameof(notificationCenter));
        _startupRegistration = startupRegistration ?? throw new ArgumentNullException(nameof(startupRegistration));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _appPaths = appPaths ?? throw new ArgumentNullException(nameof(appPaths));
        _appInfo = appInfo ?? throw new ArgumentNullException(nameof(appInfo));

        _categories = dataProvider.GetSettingsCategories();
        _selectedCategory = _categories[0];
        _dbHealth = _databaseService.CurrentHealth;

        InitializeComponent();
        RenderCategoryList(string.Empty);
        UpdateDatabaseBanner();
        RenderCategoryContent(_selectedCategory);

        Loaded += OnSettingsLoaded;
    }

    public void SelectCategory(string categoryId)
    {
        if (string.IsNullOrWhiteSpace(categoryId))
        {
            return;
        }

        var match = _categories.FirstOrDefault(c => string.Equals(c.Id, categoryId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            _selectedCategory = match;
            RenderCategoryList(SettingsSearchBox.Text);
            RenderCategoryContent(match);
        }
    }

    private async void OnSettingsLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await RefreshStateAsync();
        }
        catch (Exception ex)
        {
            _toastService.Show("Settings Load Notice", ex.Message, DiagnosticSeverity.Warning);
        }
    }

    private async Task RefreshStateAsync()
    {
        if (_databaseService.CurrentHealth.State == DatabaseState.Uninitialized)
        {
            await _databaseService.InitializeAsync();
        }

        var healthResult = await _databaseService.GetHealthAsync();
        if (healthResult.IsSuccess && healthResult.Value is not null)
        {
            _dbHealth = healthResult.Value;
        }
        else
        {
            _dbHealth = _databaseService.CurrentHealth;
        }

        _options = await _settingsStore.LoadAsync();
        UpdateDatabaseBanner();
        RenderCategoryContent(_selectedCategory);
    }

    private void UpdateDatabaseBanner()
    {
        if (_dbHealth.State == DatabaseState.Ready)
        {
            DatabaseHealthBanner.Visibility = Visibility.Collapsed;
            return;
        }

        DatabaseHealthBanner.Visibility = Visibility.Visible;
        DatabaseHealthBanner.Tone = _dbHealth.State switch
        {
            DatabaseState.RecoveredFromCorruption => StatusChipTone.Warning,
            DatabaseState.Locked or DatabaseState.SchemaTooNew or DatabaseState.Error => StatusChipTone.Critical,
            _ => StatusChipTone.Info,
        };

        DatabaseHealthBanner.Title = _dbHealth.State switch
        {
            DatabaseState.RecoveredFromCorruption => "Database recovered from corruption",
            DatabaseState.SchemaTooNew => "Newer database version detected",
            DatabaseState.Locked => "Database temporarily locked",
            DatabaseState.Error => "Local storage error",
            _ => "Initializing local storage...",
        };

        DatabaseHealthBanner.Message = _dbHealth.Message;
    }

    private async Task SaveOptionsAsync(AppOptions updated, string successMessage)
    {
        var result = await _settingsStore.SaveAsync(updated);
        if (result.IsSuccess && result.Value is not null)
        {
            _options = result.Value;
            _toastService.Show("Settings Saved Locally", successMessage, DiagnosticSeverity.Healthy);
            var health = await _databaseService.GetHealthAsync();
            if (health.IsSuccess && health.Value is not null)
            {
                _dbHealth = health.Value;
                UpdateDatabaseBanner();
            }
        }
        else
        {
            _toastService.Show("Could Not Save Settings", result.Error?.Message ?? "Validation failed.", DiagnosticSeverity.Warning);
            RenderCategoryContent(_selectedCategory);
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        RenderCategoryList(SettingsSearchBox.Text);
    }

    private void RenderCategoryList(string filter)
    {
        CategoryListHost.Children.Clear();
        var trimmed = filter.Trim();
        var filtered = string.IsNullOrEmpty(trimmed)
            ? _categories
            : _categories.Where(c =>
                c.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                c.Subtitle.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();

        var resources = Application.Current.Resources;
        var activeBg = resources["NavSelectedBgBrush"] as Brush;
        var activeBorder = resources["NavSelectedBorderBrush"] as Brush;
        var primaryText = resources["TextPrimaryBrush"] as Brush;
        var secondaryText = resources["TextSecondaryBrush"] as Brush;
        var iconFont = resources["AppIconFontFamily"] as FontFamily;

        foreach (var cat in filtered)
        {
            var isSelected = string.Equals(cat.Id, _selectedCategory.Id, StringComparison.Ordinal);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            row.Children.Add(new FontIcon
            {
                FontFamily = iconFont,
                FontSize = 13,
                Glyph = cat.IconGlyph,
                Foreground = isSelected ? primaryText : secondaryText,
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(new TextBlock
            {
                Text = cat.Title,
                FontSize = 12.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = isSelected ? primaryText : secondaryText,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var btn = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 7, 10, 7),
                MinHeight = 32,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Background = isSelected ? activeBg : new SolidColorBrush(Colors.Transparent),
                BorderBrush = isSelected ? activeBorder : new SolidColorBrush(Colors.Transparent),
                UseSystemFocusVisuals = true,
            };

            AutomationProperties.SetName(btn, $"Settings: {cat.Title}");
            AutomationProperties.SetAutomationId(btn, $"SettingsCat_{cat.Id}");
            var captured = cat;
            btn.Click += (_, _) =>
            {
                _selectedCategory = captured;
                RenderCategoryList(SettingsSearchBox.Text);
                RenderCategoryContent(captured);
            };

            CategoryListHost.Children.Add(btn);
        }
    }

    private void RenderCategoryContent(SettingsCategoryDescriptor cat)
    {
        _suppressEvents = true;
        try
        {
            CategoryDetailCard.Title = cat.Title;
            CategoryDetailCard.Subtitle = cat.Subtitle;
            CategoryDetailCard.IconGlyph = cat.IconGlyph;
            CategoryDetailCard.HeaderRight = null;

            CategoryContentHost.Children.Clear();
            switch (cat.Id)
            {
                case "general":
                    BuildGeneralSection();
                    break;
                case "appearance":
                    BuildAppearanceSection();
                    break;
                case "startup-tray":
                    BuildStartupAndTraySection();
                    break;
                case "hardware-monitoring":
                    BuildHardwareMonitoringSection();
                    break;
                case "performance-recording":
                    BuildPerformanceRecordingSection();
                    break;
                case "notifications":
                    BuildNotificationsSection();
                    break;
                case "game-detection":
                    BuildGameDetectionSection();
                    break;
                case "profiles-automation":
                    AddRow("Stored Profiles in SQLite", _dbHealth.ProfilesCount.ToString(CultureInfo.InvariantCulture), "Includes protected Global Default Profile (manage in Profiles)");
                    AddRow("Restoration Journal Entries", _dbHealth.JournalEntriesCount.ToString(CultureInfo.InvariantCulture), "Durable SQLite WAL rollback log with startup crash recovery active");
                    AddCallout(StatusChipTone.Warning, "Safety Boundary", "Registry optimisation packs, overclocking, voltage tweaks and terminating security/anti-cheat processes are permanently excluded.");
                    break;
                case "cooling":
                    var coolingCap = _coolingControlService.CurrentCapability;
                    AddRow("Fan Monitoring Mode", "Read-Only (LibreHardwareMonitor)", "Direct fan curve control stays disabled unless a verified provider confirms external write support");
                    AddRow("FanControl Hand-Off", coolingCap.CompanionHandoffAvailable ? "Installed (Hand-Off Ready)" : "Not Installed", coolingCap.StatusMessage);
                    AddRow("Fail-Safe Policy", "Motherboard BIOS / VBIOS Fallback", coolingCap.FailSafePolicy);
                    break;
                case "rgb":
                    var rgbState = _rgbLightingService.CurrentState;
                    AddRow("OpenRGB SDK Endpoint", $"{rgbState.Endpoint} ({rgbState.ConnectionState})", rgbState.StatusMessage);
                    AddRow("Conflicting Vendor RGB Apps", $"{rgbState.DetectedConflicts.Count} detected", rgbState.DetectedConflicts.Count > 0 ? string.Join(", ", rgbState.DetectedConflicts.Select(c => c.VendorSuiteName)) : "No known conflicting vendor RGB services detected");
                    break;
                case "integrations":
                    var catalog = _integrationHubService.GetCatalog();
                    var connectedCount = catalog.Count(c => _integrationHubService.GetStatus(c.Id)?.State == ProviderConnectionState.Connected);
                    AddRow("Optional Providers", $"{connectedCount} of {catalog.Count} connected", "Preferences persisted locally in SQLite integration_preferences; all errors isolated from startup");
                    AddCallout(StatusChipTone.Healthy, "Strict Startup Isolation", "All optional integrations remain isolated so GamePilot launches cleanly even when 0 companion tools are installed.");
                    break;
                case "privacy-data":
                    BuildPrivacyAndDataSection();
                    break;
                case "storage-history":
                    BuildStorageHistorySection();
                    break;
                case "logs-diagnostics":
                    AddRow("Local Logs Folder", _appPaths.LogsDirectory, "Daily bounded local log files (7-day retention active)");
                    AddRow("Exports Folder", _appPaths.ExportsDirectory, "Path-traversal validated via WindowsAppPaths");
                    AddRow("Stored Diagnostic Reports", _dbHealth.DiagnosticReportsCount.ToString(CultureInfo.InvariantCulture), "Stored locally in SQLite diagnostic_reports table");
                    break;
                case "updates":
                    AddRow("Installed Version", $"{_appInfo.VersionDisplay} ({_appInfo.BuildChannel})", "Compiled version from assembly metadata");
                    AddRow("Update Policy", "Manual Verification Only", "No silent background checks, scripts, or installs");
                    AddRow("Distribution Format", "Self-Contained WinUI 3 (win-x64)", "Standard-user per-user install with rollback");
                    AddRow("Integrity & Upgrade", "SHA256SUMS.txt + Install Script", "Verify checksum before upgrading; SQLite data preserved");
                    AddCallout(StatusChipTone.Info, "Manual Release Verification", "To upgrade safely, download a new release archive, confirm its SHA-256 checksum, close GamePilot, and run Install-TRexGamePilot.ps1. Your %LOCALAPPDATA%\\TRexGamePilot database, profiles, and backups remain untouched.");
                    break;
                case "shortcuts":
                    AddRow("Open Overview / Hardware / Games", "Ctrl + Shift + O / H / G", "Active now");
                    AddRow("Open Performance / Diagnostics / Settings", "Ctrl + Shift + P / D / S", "Active now");
                    AddRow("Toggle Sidebar / Focus Search", "Ctrl + B  /  Ctrl + K", "Active now");
                    break;
                case "about":
                    AddRow("Application", $"{_appInfo.ProductName} {_appInfo.VersionDisplay} ({_appInfo.BuildChannel})", "Free, open-source, local-first Windows 11 desktop control centre");
                    AddRow("Runtime Stack", ".NET 10 + Native WinUI 3 (Windows App SDK 2.7.2) + SQLite WAL v5", "Standard-user x64 (asInvoker) with zero kernel drivers and zero background services");
                    AddRow("Install Location", AppContext.BaseDirectory, "Read-only application directory");
                    AddRow("Local Data Directory", _appPaths.RootDirectory, "SQLite database, logs, exports, and backups");
                    AddRow("License & Third-Party Notices", "MIT License — see LICENSE, THIRD_PARTY_NOTICES.md, and licenses\\", "All redistributed binaries audited; optional companion apps (OpenRGB, FanControl, HWiNFO, PresentMon) are never bundled");
                    break;
            }
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void BuildGeneralSection()
    {
        AddRow("Display Language", "English (United States)", "Follows Windows system locale");

        var startupCombo = new ComboBox
        {
            Header = "Startup Page",
            Width = 280,
            ItemsSource = StartupRoutes.Select(r => r.ToString()).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(StartupRoutes, _options.StartupRoute)),
        };
        startupCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || startupCombo.SelectedIndex < 0)
            {
                return;
            }

            var nextRoute = StartupRoutes[startupCombo.SelectedIndex];
            await SaveOptionsAsync(_options with { StartupRoute = nextRoute }, $"Startup page set to {nextRoute}.");
        };
        CategoryContentHost.Children.Add(startupCombo);

        AddSettingToggle(
            "Restore last visited page",
            "Reopen the page you were viewing when you last closed GamePilot.",
            "\uE81C",
            _options.RestorePreviousPageOnStartup,
            async val => await SaveOptionsAsync(_options with { RestorePreviousPageOnStartup = val }, "Startup restore preference saved."));

        AddSettingToggle(
            "Confirm destructive actions",
            "Ask before clearing history, resetting defaults, or deleting local data.",
            "\uE7BA",
            _options.ConfirmDestructiveActions,
            async val => await SaveOptionsAsync(_options with { ConfirmDestructiveActions = val }, "Confirmation preference saved."));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        var exportBtn = new Button { Content = "Export Configuration (JSON)", Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"] };
        exportBtn.Click += async (_, _) => await ExportConfigAsync();

        var importBtn = new Button { Content = "Import Latest Export", Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"] };
        importBtn.Click += async (_, _) => await ImportLatestConfigAsync();

        var resetBtn = new Button { Content = "Reset to Low-Resource Defaults", Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"] };
        resetBtn.Click += async (_, _) => await ResetSettingsAsync();

        actions.Children.Add(exportBtn);
        actions.Children.Add(importBtn);
        actions.Children.Add(resetBtn);
        CategoryContentHost.Children.Add(actions);
    }

    private void BuildAppearanceSection()
    {
        AddRow("Theme Mode", "Dark Theme (Windows 11 MicaAlt)", "Deep slate palette with WCAG AA contrast");
        AddSettingToggle(
            "Reduced motion",
            "Disable page entrance transitions and non-essential UI motion.",
            "\uE8B7",
            _options.ReducedMotion,
            async val => await SaveOptionsAsync(_options with { ReducedMotion = val }, val ? "Reduced motion enabled." : "Standard Fluent transitions enabled."));
        AddSettingToggle(
            "Compact dashboard cards",
            "Tighter spacing for high-density desktop monitoring.",
            "\uE80A",
            _options.CompactDashboardCards,
            async val => await SaveOptionsAsync(_options with { CompactDashboardCards = val }, "Card density preference saved."));
    }

    private void BuildHardwareMonitoringSection()
    {
        AddSettingToggle(
            "Live hardware monitoring",
            "Continuously read supported CPU, GPU, memory, storage, and fan sensors.",
            "\uE950",
            _options.MonitoringEnabled,
            async enabled =>
            {
                await SaveOptionsAsync(
                    _options with { MonitoringEnabled = enabled },
                    enabled ? "Hardware monitoring enabled." : "Hardware monitoring paused.");

                if (enabled)
                {
                    _pollingService.SetPreset(_options.MonitoringPreset, _options.PollingIntervalMs);
                    await _pollingService.StartAsync();
                }
                else
                {
                    await _pollingService.StopAsync();
                }

                RenderCategoryContent(_selectedCategory);
            });

        var presetCombo = new ComboBox
        {
            Header = "Sampling Rate",
            Width = 320,
            ItemsSource = new[]
            {
                "Low Resource (2.0s — Recommended)",
                "Balanced (1.0s)",
                "Detailed (0.5s)",
            },
            SelectedIndex = (int)_options.MonitoringPreset,
        };
        presetCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || presetCombo.SelectedIndex < 0)
            {
                return;
            }

            var preset = (MonitoringPreset)presetCombo.SelectedIndex;
            var interval = AppOptions.GetRecommendedIntervalMs(preset);
            _pollingService.SetPreset(preset, interval);
            await SaveOptionsAsync(
                _options with { MonitoringPreset = preset, PollingIntervalMs = interval },
                $"Sampling rate set to {preset} ({interval} ms).");
            RenderCategoryContent(_selectedCategory);
        };
        CategoryContentHost.Children.Add(presetCombo);

        var latest = _pollingService.LatestSnapshot;
        var validCount = latest.Readings.Count(r => r.Quality == SensorQuality.Valid);
        AddRow("Active Sensor Provider", latest.ProviderName, "Feeds Overview, Hardware, Cooling, and Performance");
        AddRow("Monitor State", _pollingService.IsRunning ? $"Running ({validCount} sensors)" : "Paused", $"Interval: {_options.PollingIntervalMs} ms");

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        var pollNowBtn = new Button { Content = "Refresh Sensors Now", Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"] };
        pollNowBtn.Click += async (_, _) =>
        {
            await _pollingService.PollOnceAsync();
            _toastService.Show("Sensors Refreshed", $"Updated from {_pollingService.LatestSnapshot.ProviderName}.", DiagnosticSeverity.Healthy);
            RenderCategoryContent(_selectedCategory);
        };
        actions.Children.Add(pollNowBtn);
        CategoryContentHost.Children.Add(actions);
    }

    private void BuildPerformanceRecordingSection()
    {
        AddSettingToggle(
            "Auto-record gaming sessions",
            "Automatically start recording telemetry when a library game launches.",
            "\uE9D9",
            _options.AutoRecordGamingSessions,
            async enabled =>
                await SaveOptionsAsync(
                    _options with { AutoRecordGamingSessions = enabled },
                    enabled ? "Automatic session recording enabled." : "Automatic session recording disabled."));

        var intervalCombo = new ComboBox
        {
            Header = "Session Save Interval",
            Width = 300,
            ItemsSource = SnapshotIntervalChoices.Select(sec => $"Every {sec} seconds").ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(SnapshotIntervalChoices, _options.SessionSnapshotIntervalSeconds)),
        };
        AutomationProperties.SetName(intervalCombo, "Session Snapshot Persistence Interval");
        intervalCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || intervalCombo.SelectedIndex < 0)
            {
                return;
            }

            var seconds = SnapshotIntervalChoices[intervalCombo.SelectedIndex];
            await SaveOptionsAsync(
                _options with { SessionSnapshotIntervalSeconds = seconds },
                $"Session snapshot persistence interval saved: every {seconds}s.");
        };
        CategoryContentHost.Children.Add(intervalCombo);

        var active = _performanceSessionService.ActiveSession;
        var fpsStatus = _performanceSessionService.FrameRateStatus;

        AddRow("Live Ring Buffer Capacity", $"{_performanceSessionService.LiveBufferCapacity} samples", "Fixed-capacity circular buffer (~15 min at 2.0s) prevents unbounded RAM growth");
        AddRow("Persistence Strategy", "Batched Interval Snapshots Only", "Flushes to SQLite WAL in batches; never writes on every hardware poll tick");
        AddRow("Active Recording Session", active is not null ? active.GameTitle : "Idle (Not Recording)", active is not null ? $"Persisted: {active.PersistedSnapshotCount} • Buffered: {active.BufferedSnapshotCount}" : "Start manually on Performance page or launch a configured game");
        AddRow("FPS Telemetry Provider", fpsStatus.IsAvailable ? fpsStatus.ProviderName : "Unavailable (Never Fabricated)", fpsStatus.StatusMessage);
        AddCallout(StatusChipTone.Info, "Honest Performance Telemetry", "FPS, 1% Low, and frame-time values remain unavailable unless a verified provider (such as Intel PresentMon, MIT) is installed and connected.");
    }

    private void BuildGameDetectionSection()
    {
        AddSettingToggle("Steam library", "Detect installed Steam games from local manifest files.", "\uE7FC", _options.EnableSteamDiscovery, async val =>
            await SaveOptionsAsync(_options with { EnableSteamDiscovery = val }, "Steam detection saved."));
        AddSettingToggle("Epic Games library", "Detect installed Epic Games titles locally.", "\uE7FC", _options.EnableEpicDiscovery, async val =>
            await SaveOptionsAsync(_options with { EnableEpicDiscovery = val }, "Epic Games detection saved."));
        AddSettingToggle("GOG library", "Detect installed GOG games locally.", "\uE7FC", _options.EnableGogDiscovery, async val =>
            await SaveOptionsAsync(_options with { EnableGogDiscovery = val }, "GOG detection saved."));
        AddSettingToggle("Running game detection", "Detect when an indexed game starts or exits.", "\uE768", _options.EnableProcessDetection, async val =>
        {
            await SaveOptionsAsync(_options with { EnableProcessDetection = val }, val ? "Game detection enabled." : "Game detection paused.");
            if (val)
            {
                await _gameProcessMonitor.StartAsync();
            }
            else
            {
                await _gameProcessMonitor.StopAsync();
            }

            RenderCategoryContent(_selectedCategory);
        });

        var customCount = _options.CustomSteamFolders.Count + _options.CustomEpicManifestFolders.Count + _options.CustomGogFolders.Count;
        AddRow("Indexed Games in SQLite", _dbHealth.GamesCount.ToString(CultureInfo.InvariantCulture), $"Custom library folders configured: {customCount} (manage in Game Library > Library Folders)");
        AddRow("Process Monitor Status", _gameProcessMonitor.IsRunning ? "Running (2.5s cadence)" : "Paused", "Uses CreateToolhelp32Snapshot + QueryFullProcessImageNameW (no memory reads or injection)");

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        var scanBtn = new Button { Content = "Scan Local Launchers Now", Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"] };
        scanBtn.Click += async (_, _) =>
        {
            var report = await _gameLibraryService.RefreshLibraryAsync();
            await RefreshStateAsync();
            _toastService.Show("Game Library Scanned", $"Added {report.AddedCount}, updated {report.UpdatedCount}, merged {report.DuplicatesResolvedCount} duplicate(s).", DiagnosticSeverity.Healthy);
        };
        actions.Children.Add(scanBtn);
        CategoryContentHost.Children.Add(actions);

        AddCallout(StatusChipTone.Healthy, "Anti-Cheat & Privacy Safe", "Discovery reads local manifest files only. Zero credentials, DRM bypass, process injection, or protected memory access.");
    }

    private void BuildPrivacyAndDataSection()
    {
        AddCallout(StatusChipTone.Healthy, "Strict Local-First Privacy", "Zero mandatory accounts, zero ads, zero default cloud sync or telemetry uploads. Enforced by AppOptions.Validate().");
        AddRow("Local-Only Enforcement", _options.LocalOnlyMode ? "Enabled (Locked)" : "Disabled", "Telemetry uploads are permanently disabled");

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        var exportBtn = new Button { Content = "Export Configuration", Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"] };
        exportBtn.Click += async (_, _) => await ExportConfigAsync();

        var pruneBtn = new Button { Content = $"Prune Older Than {_options.DataRetentionDays}d", Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"] };
        pruneBtn.Click += async (_, _) => await PruneRetentionAsync();

        var deleteBtn = new Button { Content = "Delete All Local Data", Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"] };
        deleteBtn.Click += async (_, _) => await DeleteAllLocalDataAsync();

        actions.Children.Add(exportBtn);
        actions.Children.Add(pruneBtn);
        actions.Children.Add(deleteBtn);
        CategoryContentHost.Children.Add(actions);
    }

    private void BuildStorageHistorySection()
    {
        AddRow("Database Path", _dbHealth.DatabasePath, $"SQLite WAL  •  Schema v{_dbHealth.SchemaVersion}  •  State: {_dbHealth.State}");
        AddRow(
            "Stored Records",
            $"{_dbHealth.GamesCount} games • {_dbHealth.ProfilesCount} profiles • {_dbHealth.SessionsCount} sessions",
            $"{_dbHealth.SnapshotsCount} snapshots • {_dbHealth.DiagnosticReportsCount} reports • {_dbHealth.JournalEntriesCount} journal rows");

        if (!string.IsNullOrWhiteSpace(_dbHealth.QuarantinedBackupPath))
        {
            AddCallout(StatusChipTone.Warning, "Quarantined Corrupt Database", $"Previous corrupt file preserved at: {_dbHealth.QuarantinedBackupPath}");
        }

        var retentionCombo = new ComboBox
        {
            Header = "Data Retention Window (Days)",
            Width = 260,
            ItemsSource = RetentionDayChoices.Select(d => $"{d} days").ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(RetentionDayChoices, _options.DataRetentionDays)),
        };
        retentionCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || retentionCombo.SelectedIndex < 0)
            {
                return;
            }

            var days = RetentionDayChoices[retentionCombo.SelectedIndex];
            await SaveOptionsAsync(_options with { DataRetentionDays = days }, $"Retention policy saved: {days} days.");
        };
        CategoryContentHost.Children.Add(retentionCombo);

        var capCombo = new ComboBox
        {
            Header = "Database Storage Cap",
            Width = 260,
            ItemsSource = DatabaseCapChoices.Select(mb => $"{mb} MB").ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(DatabaseCapChoices, _options.DatabaseCapMb)),
        };
        capCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || capCombo.SelectedIndex < 0)
            {
                return;
            }

            var capMb = DatabaseCapChoices[capCombo.SelectedIndex];
            await SaveOptionsAsync(_options with { DatabaseCapMb = capMb }, $"Database storage cap saved: {capMb} MB.");
        };
        CategoryContentHost.Children.Add(capCombo);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        var backupBtn = new Button { Content = "Create Backup", Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"] };
        backupBtn.Click += async (_, _) => await CreateBackupAsync();

        var restoreBtn = new Button { Content = "Restore Latest Backup", Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"] };
        restoreBtn.Click += async (_, _) => await RestoreLatestBackupAsync();

        var refreshBtn = new Button { Content = "Check Integrity", Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"] };
        refreshBtn.Click += async (_, _) => await RefreshStateAsync();

        actions.Children.Add(backupBtn);
        actions.Children.Add(restoreBtn);
        actions.Children.Add(refreshBtn);
        CategoryContentHost.Children.Add(actions);
    }

    private async Task ExportConfigAsync()
    {
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var result = await _configTransfer.ExportToFileAsync($"gamepilot-config-{stamp}.json");
        if (result.IsSuccess)
        {
            _toastService.Show("Configuration Exported", $"Saved schema-v1 JSON to {result.Value}", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Export Failed", result.Error?.Message ?? "Unable to export configuration.", DiagnosticSeverity.Warning);
        }
    }

    private async Task ImportLatestConfigAsync()
    {
        _appPaths.EnsureDirectoriesExist();
        var latest = new DirectoryInfo(_appPaths.ExportsDirectory)
            .EnumerateFiles("gamepilot-config-*.json")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();

        if (latest is null)
        {
            _toastService.Show("No Exported Config Found", $"Export a configuration file into {_appPaths.ExportsDirectory} first.", DiagnosticSeverity.Information);
            return;
        }

        var result = await _configTransfer.ImportFromFileAsync(latest.FullName);
        if (result.IsSuccess && result.Value is not null)
        {
            _options = result.Value;
            RenderCategoryContent(_selectedCategory);
            _toastService.Show("Configuration Imported", $"Validated and applied {latest.Name}.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Import Rejected", result.Error?.Message ?? "Configuration validation failed.", DiagnosticSeverity.Warning);
        }
    }

    private async Task ResetSettingsAsync()
    {
        if (_options.ConfirmDestructiveActions)
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                "Reset Application Settings?",
                "This resets all T-Rex GamePilot preferences to low-resource local-first defaults.",
                "Reset Settings");
            if (!confirmed)
            {
                return;
            }
        }

        await SaveOptionsAsync(new AppOptions(), "Application settings reset to low-resource defaults.");
        RenderCategoryContent(_selectedCategory);
    }

    private async Task CreateBackupAsync()
    {
        var result = await _databaseService.CreateBackupAsync();
        if (result.IsSuccess)
        {
            _toastService.Show("Backup Created", $"Saved database backup to {result.Value}", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Backup Failed", result.Error?.Message ?? "Could not back up database.", DiagnosticSeverity.Warning);
        }
    }

    private async Task RestoreLatestBackupAsync()
    {
        _appPaths.EnsureDirectoriesExist();
        var latest = new DirectoryInfo(_appPaths.ExportsDirectory)
            .EnumerateFiles("gamepilot-backup-*.db")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();

        if (latest is null)
        {
            _toastService.Show("No Backup Found", "Create a backup first before restoring.", DiagnosticSeverity.Information);
            return;
        }

        if (_options.ConfirmDestructiveActions)
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                "Restore Latest Database Backup?",
                $"Restore '{latest.Name}'? A safety copy of your current database will be saved first.",
                "Restore Backup");
            if (!confirmed)
            {
                return;
            }
        }

        var res = await _databaseService.RestoreFromBackupAsync(latest.FullName);
        if (res.IsSuccess)
        {
            await RefreshStateAsync();
            _toastService.Show("Database Restored", $"Restored backup '{latest.Name}' cleanly.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Restore Failed", res.Error?.Message ?? "Could not restore backup.", DiagnosticSeverity.Warning);
        }
    }

    private async Task PruneRetentionAsync()
    {
        var result = await _databaseService.PruneExpiredDataAsync(_options.DataRetentionDays);
        if (result.IsSuccess && result.Value is not null)
        {
            var p = result.Value;
            await RefreshStateAsync();
            _toastService.Show(
                "Retention Cleanup Complete",
                $"Removed {p.PrunedSessions} sessions, {p.PrunedSnapshots} snapshots, {p.PrunedReports} reports, and {p.PrunedJournalEntries} journal rows older than {_options.DataRetentionDays} days.",
                DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Cleanup Failed", result.Error?.Message ?? "Retention cleanup could not complete.", DiagnosticSeverity.Warning);
        }
    }

    private async Task DeleteAllLocalDataAsync()
    {
        if (_options.ConfirmDestructiveActions)
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                "Delete All Local Data?",
                "This permanently deletes local settings, indexed games, custom profiles, sessions, snapshots, diagnostic reports and journal history from SQLite.",
                "Delete Local Data");
            if (!confirmed)
            {
                return;
            }
        }

        var result = await _databaseService.DeleteAllLocalDataAsync();
        if (result.IsSuccess)
        {
            await RefreshStateAsync();
            _toastService.Show("Local Data Cleared", "All local user tables cleared and settings restored to defaults.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Deletion Failed", result.Error?.Message ?? "Unable to delete local data.", DiagnosticSeverity.Warning);
        }
    }

    private void AddRow(string label, string value, string source)
    {
        CategoryContentHost.Children.Add(new SensorRow
        {
            IconGlyph = "\uE713",
            Label = label,
            SourceLabel = source,
            ValueDisplay = value,
        });
    }

    private void AddInteractiveCheck(string label, bool isChecked, Func<bool, Task> onToggle)
    {
        AddSettingToggle(label, null, "\uE713", isChecked, onToggle);
    }

    private void AddSettingToggle(string title, string? description, string iconGlyph, bool isOn, Func<bool, Task> onToggle)
    {
        var resources = Application.Current.Resources;
        var card = new Border
        {
            Background = resources["SurfaceCardBrush"] as Brush,
            BorderBrush = resources["BorderMutedBrush"] as Brush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 14, 10),
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            FontFamily = resources["AppIconFontFamily"] as FontFamily,
            FontSize = 15,
            Glyph = iconGlyph,
            Foreground = resources["TextSecondaryBrush"] as Brush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(icon, 0);

        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)resources["CardTitleTextStyle"],
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(description))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = description,
                Style = (Style)resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
        }

        Grid.SetColumn(textStack, 1);

        var toggle = new ToggleSwitch
        {
            IsOn = isOn,
            OnContent = string.Empty,
            OffContent = string.Empty,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(toggle, title);
        if (!string.IsNullOrWhiteSpace(description))
        {
            AutomationProperties.SetHelpText(toggle, description);
        }
        toggle.Toggled += async (_, _) =>
        {
            if (!_suppressEvents)
            {
                await onToggle(toggle.IsOn);
            }
        };
        Grid.SetColumn(toggle, 2);

        grid.Children.Add(icon);
        grid.Children.Add(textStack);
        grid.Children.Add(toggle);
        card.Child = grid;
        CategoryContentHost.Children.Add(card);
    }

    private void BuildStartupAndTraySection()
    {
        var regStatus = _startupRegistration.InspectStatus();

        AddSettingToggle(
            "Launch when Windows starts",
            "Automatically start GamePilot when you sign in to your account.",
            "\uE7E8",
            _options.StartWithWindows && regStatus.IsEnabled,
            async enabled =>
            {
                if (enabled)
                {
                    var approved = await _dialogService.ShowConfirmationAsync(
                        "Enable Run at Windows Startup?",
                        $"T-Rex GamePilot will add a standard-user entry under {regStatus.RegistryKeyPath}. No administrator privileges or Windows service will be used, and you can disable this at any time.",
                        "Enable Startup");
                    if (!approved)
                    {
                        RenderCategoryContent(_selectedCategory);
                        return;
                    }
                }

                var apply = _startupRegistration.SetStartupEnabled(enabled, _options.StartMinimizedToTray);
                if (apply.IsFailure)
                {
                    _toastService.Show("Startup Registration Failed", apply.Error?.Message ?? "Could not update startup entry.", DiagnosticSeverity.Warning);
                    RenderCategoryContent(_selectedCategory);
                    return;
                }

                await SaveOptionsAsync(
                    _options with { StartWithWindows = enabled },
                    enabled ? "Windows startup enabled." : "Windows startup disabled.");
                RenderCategoryContent(_selectedCategory);
            });

        AddSettingToggle(
            "Start minimized to system tray",
            "Keep the main window hidden on launch and run quietly in the notification area.",
            "\uE921",
            _options.StartMinimizedToTray,
            async val =>
            {
                if (_options.StartWithWindows)
                {
                    _ = _startupRegistration.SetStartupEnabled(true, val);
                }

                await SaveOptionsAsync(
                    _options with { StartMinimizedToTray = val },
                    val ? "App will launch minimized to the system tray." : "App will open the main window on launch.");
                RenderCategoryContent(_selectedCategory);
            });

        AddSettingToggle(
            "Minimize to tray on close",
            "Hide to the system tray instead of exiting when clicking the close button. Active recording sessions always prompt.",
            "\uE8BB",
            _options.MinimizeToTrayOnClose,
            async val => await SaveOptionsAsync(
                _options with { MinimizeToTrayOnClose = val },
                val ? "Close button now minimizes to the system tray." : "Close button now exits GamePilot."));

        AddRow(
            "Startup Registration",
            regStatus.IsEnabled ? "Enabled" : "Disabled",
            regStatus.RegistryKeyPath);
    }

    private void BuildNotificationsSection()
    {
        var winCap = _notificationCenter.WindowsCapability;

        AddSettingToggle(
            "Windows desktop notifications",
            winCap.IsSupported && winCap.IsPermissionGranted
                ? "Show native Windows toast alerts for important events."
                : winCap.StatusMessage,
            "\uEA8F",
            _options.EnableWindowsDesktopNotifications,
            async val => await SaveOptionsAsync(
                _options with { EnableWindowsDesktopNotifications = val },
                val ? "Windows desktop notifications enabled." : "Notifications kept in-app only."));

        AddSettingToggle(
            "High temperature alerts",
            "Warn when CPU or GPU stays above your thermal threshold.",
            "\uE9CA",
            _options.EnableThermalAlerts,
            async val => await SaveOptionsAsync(_options with { EnableThermalAlerts = val }, "Thermal alert preference saved."));

        AddSettingToggle(
            "High memory usage alerts",
            "Warn when RAM stays above your memory threshold.",
            "\uE964",
            _options.EnableMemoryAlerts,
            async val => await SaveOptionsAsync(_options with { EnableMemoryAlerts = val }, "Memory alert preference saved."));

        AddSettingToggle(
            "Profile activity notices",
            "Notify when game profiles activate, restore, or recover.",
            "\uE77B",
            _options.EnableProfileAlerts,
            async val => await SaveOptionsAsync(_options with { EnableProfileAlerts = val }, "Profile alert preference saved."));

        AddSettingToggle(
            "Gaming session notices",
            "Notify when performance recording starts or completes.",
            "\uE9D9",
            _options.EnableSessionAlerts,
            async val => await SaveOptionsAsync(_options with { EnableSessionAlerts = val }, "Session alert preference saved."));

        AddSettingToggle(
            "Integration alerts",
            "Notify when an optional companion tool disconnects or conflicts.",
            "\uEA86",
            _options.EnableIntegrationAlerts,
            async val => await SaveOptionsAsync(_options with { EnableIntegrationAlerts = val }, "Integration alert preference saved."));

        AddSettingToggle(
            "Mute non-critical alerts while gaming",
            "Keep desktop popups quiet during active full-screen sessions.",
            "\uE7FC",
            _options.SuppressNonCriticalDuringGame,
            async val => await SaveOptionsAsync(_options with { SuppressNonCriticalDuringGame = val }, "In-game alert suppression saved."));

        // Cooldown & retention dropdowns
        var cooldownRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 6, 0, 0) };
        var cooldownCombo = new ComboBox { Header = "Deduplication Cooldown", Width = 190 };
        foreach (var min in CooldownMinuteChoices)
        {
            cooldownCombo.Items.Add($"{min} minute{(min == 1 ? string.Empty : "s")}");
        }

        cooldownCombo.SelectedIndex = Math.Max(0, Array.IndexOf(CooldownMinuteChoices, _options.AlertCooldownMinutes));
        cooldownCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || cooldownCombo.SelectedIndex < 0)
            {
                return;
            }

            var mins = CooldownMinuteChoices[cooldownCombo.SelectedIndex];
            await SaveOptionsAsync(_options with { AlertCooldownMinutes = mins }, $"Notification cooldown set to {mins} min.");
        };

        var retCombo = new ComboBox { Header = "Auto-Prune Notifications After", Width = 200 };
        foreach (var days in NotificationRetentionChoices)
        {
            retCombo.Items.Add($"{days} day{(days == 1 ? string.Empty : "s")}");
        }

        retCombo.SelectedIndex = Math.Max(0, Array.IndexOf(NotificationRetentionChoices, _options.NotificationRetentionDays));
        retCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || retCombo.SelectedIndex < 0)
            {
                return;
            }

            var days = NotificationRetentionChoices[retCombo.SelectedIndex];
            await SaveOptionsAsync(_options with { NotificationRetentionDays = days }, $"Notification retention set to {days} day(s).");
        };

        cooldownRow.Children.Add(cooldownCombo);
        cooldownRow.Children.Add(retCombo);
        CategoryContentHost.Children.Add(cooldownRow);

        // Quiet hours controls
        AddSettingToggle(
            "Quiet hours",
            "Mute non-critical alerts and desktop popups during scheduled hours.",
            "\uE708",
            _options.QuietHoursEnabled,
            async val =>
            {
                await SaveOptionsAsync(_options with { QuietHoursEnabled = val }, val ? "Quiet hours enabled." : "Quiet hours disabled.");
                RenderCategoryContent(_selectedCategory);
            });

        var quietRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        var startHourCombo = new ComboBox { Header = "Quiet Hours Start", Width = 160, IsEnabled = _options.QuietHoursEnabled };
        var endHourCombo = new ComboBox { Header = "Quiet Hours End", Width = 160, IsEnabled = _options.QuietHoursEnabled };
        for (var h = 0; h < 24; h++)
        {
            var label = $"{h:D2}:00";
            startHourCombo.Items.Add(label);
            endHourCombo.Items.Add(label);
        }

        startHourCombo.SelectedIndex = Math.Clamp(_options.QuietHoursStartHour, 0, 23);
        endHourCombo.SelectedIndex = Math.Clamp(_options.QuietHoursEndHour, 0, 23);

        startHourCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || startHourCombo.SelectedIndex < 0)
            {
                return;
            }

            await SaveOptionsAsync(_options with { QuietHoursStartHour = startHourCombo.SelectedIndex }, $"Quiet Hours start set to {startHourCombo.SelectedIndex:D2}:00.");
        };

        endHourCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || endHourCombo.SelectedIndex < 0)
            {
                return;
            }

            await SaveOptionsAsync(_options with { QuietHoursEndHour = endHourCombo.SelectedIndex }, $"Quiet Hours end set to {endHourCombo.SelectedIndex:D2}:00.");
        };

        quietRow.Children.Add(startHourCombo);
        quietRow.Children.Add(endHourCombo);
        CategoryContentHost.Children.Add(quietRow);

        // Thresholds row
        var thresholdRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 6, 0, 0) };
        var cpuCombo = new ComboBox { Header = "CPU Alert Temp", Width = 140 };
        var gpuCombo = new ComboBox { Header = "GPU Alert Temp", Width = 140 };
        foreach (var c in ThermalThresholdChoices)
        {
            cpuCombo.Items.Add($"{c} °C");
            gpuCombo.Items.Add($"{c} °C");
        }

        cpuCombo.SelectedIndex = Math.Max(0, Array.IndexOf(ThermalThresholdChoices, _options.CpuTempAlertThresholdCelsius));
        gpuCombo.SelectedIndex = Math.Max(0, Array.IndexOf(ThermalThresholdChoices, _options.GpuTempAlertThresholdCelsius));

        cpuCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || cpuCombo.SelectedIndex < 0)
            {
                return;
            }

            var val = ThermalThresholdChoices[cpuCombo.SelectedIndex];
            await SaveOptionsAsync(_options with { CpuTempAlertThresholdCelsius = val }, $"CPU thermal alert threshold set to {val}°C.");
        };

        gpuCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || gpuCombo.SelectedIndex < 0)
            {
                return;
            }

            var val = ThermalThresholdChoices[gpuCombo.SelectedIndex];
            await SaveOptionsAsync(_options with { GpuTempAlertThresholdCelsius = val }, $"GPU thermal alert threshold set to {val}°C.");
        };

        var memCombo = new ComboBox { Header = "RAM Pressure Alert", Width = 150 };
        foreach (var p in MemoryThresholdChoices)
        {
            memCombo.Items.Add($"{p}%");
        }

        memCombo.SelectedIndex = Math.Max(0, Array.IndexOf(MemoryThresholdChoices, _options.MemoryUsageAlertThresholdPercent));
        memCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || memCombo.SelectedIndex < 0)
            {
                return;
            }

            var val = MemoryThresholdChoices[memCombo.SelectedIndex];
            await SaveOptionsAsync(_options with { MemoryUsageAlertThresholdPercent = val }, $"RAM pressure alert threshold set to {val}%.");
        };

        thresholdRow.Children.Add(cpuCombo);
        thresholdRow.Children.Add(gpuCombo);
        thresholdRow.Children.Add(memCombo);
        CategoryContentHost.Children.Add(thresholdRow);

        var testBtn = new Button
        {
            Content = "Send Test Notification",
            Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0),
        };
        testBtn.Click += async (_, _) =>
        {
            var res = await _notificationCenter.PublishAsync(new NotificationPublishRequest(
                Category: NotificationCategory.System,
                Severity: DiagnosticSeverity.Information,
                Title: "Notification Test Confirmed",
                Message: "Local Notification Centre is active. Deduplication, quiet hours, and retention rules are operating normally.",
                DeduplicationKey: $"system:test:{DateTimeOffset.UtcNow.Ticks}",
                ActionRoute: NavigationRoute.Notifications,
                ActionLabel: "View Notifications",
                BypassCooldown: true));

            _toastService.Show(
                "Test Notification Sent",
                res.DeliveredToWindows
                    ? "Delivered to both Notification Centre and Windows desktop."
                    : $"Saved to local Notification Centre ({res.Status}).",
                DiagnosticSeverity.Healthy);
        };
        CategoryContentHost.Children.Add(testBtn);
    }

    private void AddCallout(StatusChipTone tone, string title, string message)
    {
        CategoryContentHost.Children.Add(new InfoCalloutBanner
        {
            Tone = tone,
            Title = title,
            Message = message,
        });
    }
}
