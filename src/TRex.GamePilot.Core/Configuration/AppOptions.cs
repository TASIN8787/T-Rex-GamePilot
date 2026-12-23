using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Navigation;

namespace TRex.GamePilot.Core.Configuration;

public sealed record AppOptions
{
    public const int MinPollingIntervalMs = 500;
    public const int MaxPollingIntervalMs = 10_000;
    public const int MinHistoryCapacity = 30;
    public const int MaxHistoryCapacity = 3_600;
    public const int MinRetentionDays = 1;
    public const int MaxRetentionDays = 365;
    public const int MinDatabaseCapMb = 50;
    public const int MaxDatabaseCapMb = 5_000;
    public const int MinSessionSnapshotIntervalSeconds = 2;
    public const int MaxSessionSnapshotIntervalSeconds = 60;
    public const int MinAlertCooldownMinutes = 1;
    public const int MaxAlertCooldownMinutes = 60;
    public const int MinNotificationRetentionDays = 1;
    public const int MaxNotificationRetentionDays = 30;
    public const int MinThermalAlertCelsius = 65;
    public const int MaxThermalAlertCelsius = 100;
    public const int MinMemoryAlertPercent = 75;
    public const int MaxMemoryAlertPercent = 98;

    public MonitoringPreset MonitoringPreset { get; init; } = MonitoringPreset.LowResource;

    public int PollingIntervalMs { get; init; } = 2_000;

    public bool MonitoringEnabled { get; init; } = true;

    public int LiveHistoryCapacity { get; init; } = 60;

    public int DataRetentionDays { get; init; } = 30;

    public int DatabaseCapMb { get; init; } = 500;

    public AppThemeMode ThemeMode { get; init; } = AppThemeMode.Dark;

    public NavigationRoute StartupRoute { get; init; } = NavigationRoute.Overview;

    public bool RestorePreviousPageOnStartup { get; init; }

    public bool CompactDashboardCards { get; init; } = true;

    public bool ReducedMotion { get; init; }

    public bool StartWithWindows { get; init; }

    public bool StartMinimizedToTray { get; init; }

    public bool MinimizeToTrayOnClose { get; init; }

    public bool ConfirmDestructiveActions { get; init; } = true;

    public bool LocalOnlyMode { get; init; } = true;

    public bool EnableTelemetryUpload { get; init; }

    public bool EnableSteamDiscovery { get; init; } = true;

    public bool EnableEpicDiscovery { get; init; } = true;

    public bool EnableGogDiscovery { get; init; } = true;

    public bool EnableProcessDetection { get; init; } = true;

    public bool AutoRecordGamingSessions { get; init; }

    public int SessionSnapshotIntervalSeconds { get; init; } = 5;

    public IReadOnlyList<string> CustomSteamFolders { get; init; } = [];

    public IReadOnlyList<string> CustomEpicManifestFolders { get; init; } = [];

    public IReadOnlyList<string> CustomGogFolders { get; init; } = [];

    // Phase 12: Notification Centre, cooldowns, quiet hours & alert thresholds
    public bool EnableWindowsDesktopNotifications { get; init; }

    public bool EnableThermalAlerts { get; init; } = true;

    public bool EnableMemoryAlerts { get; init; } = true;

    public bool EnableProfileAlerts { get; init; } = true;

    public bool EnableSessionAlerts { get; init; } = true;

    public bool EnableIntegrationAlerts { get; init; } = true;

    public int AlertCooldownMinutes { get; init; } = 5;

    public bool QuietHoursEnabled { get; init; }

    public int QuietHoursStartHour { get; init; } = 22;

    public int QuietHoursEndHour { get; init; } = 7;

    public bool SuppressNonCriticalDuringGame { get; init; }

    public int NotificationRetentionDays { get; init; } = 7;

    public int CpuTempAlertThresholdCelsius { get; init; } = 88;

    public int GpuTempAlertThresholdCelsius { get; init; } = 85;

    public int MemoryUsageAlertThresholdPercent { get; init; } = 90;

    public OperationResult<AppOptions> Validate()
    {
        if (PollingIntervalMs is < MinPollingIntervalMs or > MaxPollingIntervalMs)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_POLLING_INTERVAL",
                $"Polling interval must be between {MinPollingIntervalMs} ms and {MaxPollingIntervalMs} ms.");
        }

        if (LiveHistoryCapacity is < MinHistoryCapacity or > MaxHistoryCapacity)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_HISTORY_CAPACITY",
                $"Live history capacity must be between {MinHistoryCapacity} and {MaxHistoryCapacity} samples.");
        }

        if (DataRetentionDays is < MinRetentionDays or > MaxRetentionDays)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_RETENTION_DAYS",
                $"Data retention must be between {MinRetentionDays} and {MaxRetentionDays} days.");
        }

        if (DatabaseCapMb is < MinDatabaseCapMb or > MaxDatabaseCapMb)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_DATABASE_CAP",
                $"Database storage cap must be between {MinDatabaseCapMb} MB and {MaxDatabaseCapMb} MB.");
        }

        if (SessionSnapshotIntervalSeconds is < MinSessionSnapshotIntervalSeconds or > MaxSessionSnapshotIntervalSeconds)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_SESSION_INTERVAL",
                $"Session snapshot persistence interval must be between {MinSessionSnapshotIntervalSeconds} and {MaxSessionSnapshotIntervalSeconds} seconds.");
        }

        if (!LocalOnlyMode || EnableTelemetryUpload)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_PRIVACY_POLICY_VIOLATION",
                "T-Rex GamePilot operates strictly local-first with zero telemetry upload.");
        }

        if (!AreFoldersValid(CustomSteamFolders) ||
            !AreFoldersValid(CustomEpicManifestFolders) ||
            !AreFoldersValid(CustomGogFolders))
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_LIBRARY_FOLDERS",
                "Configured game library folders exceed limits or contain invalid characters.");
        }

        if (AlertCooldownMinutes is < MinAlertCooldownMinutes or > MaxAlertCooldownMinutes)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_ALERT_COOLDOWN",
                $"Alert cooldown must be between {MinAlertCooldownMinutes} and {MaxAlertCooldownMinutes} minutes.");
        }

        if (QuietHoursStartHour is < 0 or > 23 || QuietHoursEndHour is < 0 or > 23)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_QUIET_HOURS",
                "Quiet hours start and end hours must be between 0 and 23.");
        }

        if (NotificationRetentionDays is < MinNotificationRetentionDays or > MaxNotificationRetentionDays)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_NOTIFICATION_RETENTION",
                $"Notification retention must be between {MinNotificationRetentionDays} and {MaxNotificationRetentionDays} days.");
        }

        if (CpuTempAlertThresholdCelsius is < MinThermalAlertCelsius or > MaxThermalAlertCelsius ||
            GpuTempAlertThresholdCelsius is < MinThermalAlertCelsius or > MaxThermalAlertCelsius)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_THERMAL_THRESHOLD",
                $"Thermal alert thresholds must be between {MinThermalAlertCelsius}°C and {MaxThermalAlertCelsius}°C.");
        }

        if (MemoryUsageAlertThresholdPercent is < MinMemoryAlertPercent or > MaxMemoryAlertPercent)
        {
            return OperationResult.Failure<AppOptions>(
                "CONFIG_INVALID_MEMORY_THRESHOLD",
                $"Memory alert threshold must be between {MinMemoryAlertPercent}% and {MaxMemoryAlertPercent}%.");
        }

        return OperationResult.Success(this);
    }

    private static bool AreFoldersValid(IReadOnlyList<string>? folders)
    {
        if (folders is null)
        {
            return true;
        }

        if (folders.Count > 64)
        {
            return false;
        }

        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || folder.Length > 512 || folder.Contains('\0', StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static int GetRecommendedIntervalMs(MonitoringPreset preset) => preset switch
    {
        MonitoringPreset.LowResource => 2_000,
        MonitoringPreset.Balanced => 1_000,
        MonitoringPreset.Detailed => 500,
        _ => 2_000,
    };
}
