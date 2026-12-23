using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Core.Persistence;

public enum DatabaseState
{
    Uninitialized = 0,
    Ready = 1,
    RecoveredFromCorruption = 2,
    SchemaTooNew = 3,
    Locked = 4,
    Error = 5,
}

public sealed record DatabaseHealthSnapshot(
    DatabaseState State,
    int SchemaVersion,
    string DatabasePath,
    long SizeBytes,
    string Message,
    string? QuarantinedBackupPath = null,
    int GamesCount = 0,
    int ProfilesCount = 0,
    int SessionsCount = 0,
    int SnapshotsCount = 0,
    int DiagnosticReportsCount = 0,
    int JournalEntriesCount = 0);

public sealed record RetentionPruneSummary(
    int PrunedSessions,
    int PrunedSnapshots,
    int PrunedReports,
    int PrunedJournalEntries);

public sealed record PersistedGameRecord(
    string Id,
    string Title,
    string Launcher,
    string ExecutablePath,
    string InstallDirectory,
    string DetectionSource,
    string DetectionConfidence,
    string? AssignedProfileId,
    bool IsIgnored,
    DateTimeOffset? LastPlayedUtc,
    int TotalPlaytimeMinutes,
    DateTimeOffset UpdatedUtc,
    string? ExternalAppId = null,
    string? LaunchUri = null,
    string ExecutableMappingsJson = "[]",
    string? DiscoveryNotes = null,
    bool IsUserCustomized = false);

public sealed record PersistedProfileRecord(
    string Id,
    string Name,
    string Summary,
    MonitoringPreset SamplingPreset,
    bool IsDefault,
    bool AutoRecordSession,
    string? TargetPowerPlanGuid,
    bool PowerPlanApproved,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    bool IsEnabled = true,
    string TrackedMetricsJson = "[\"CPU\",\"GPU\",\"Memory\",\"Storage\",\"Temperatures\"]",
    string NotificationsJson = "{\"thermalAlerts\":true,\"memoryPressureAlerts\":true,\"suppressNonCriticalDuringGame\":false}",
    string CompanionAppsJson = "[]",
    string BackgroundRulesJson = "[]");

public sealed record PersistedProfileActionJournalRecord(
    string Id,
    string ProfileId,
    string ActionType,
    string TargetKey,
    string OriginalValue,
    string AppliedValue,
    string RecoveryMethod,
    string State,
    DateTimeOffset AppliedUtc,
    DateTimeOffset? RestoredUtc,
    string? ErrorMessage);

public sealed record PersistedGamingSessionRecord(
    string Id,
    string? GameId,
    string GameTitle,
    string? ProfileId,
    DateTimeOffset StartedUtc,
    DateTimeOffset? EndedUtc,
    string ExitReason,
    double? AvgCpuPercent,
    double? AvgGpuPercent,
    double? MaxTempCelsius,
    double? AvgFps,
    double? OnePercentLowFps,
    string? MetricsProvider);

public sealed record PersistedPerformanceSnapshotRecord(
    long Id,
    string SessionId,
    DateTimeOffset TimestampUtc,
    double? CpuPercent,
    double? GpuPercent,
    double? MemoryUsedGb,
    double? CpuTempCelsius,
    double? GpuTempCelsius,
    double? Fps);

public sealed record PersistedDiagnosticReportRecord(
    string Id,
    string ScanType,
    DateTimeOffset GeneratedUtc,
    DiagnosticSeverity HighestSeverity,
    int FindingsCount,
    string Summary,
    string RedactedPayloadJson);

public sealed record PersistedIntegrationPreferenceRecord(
    string IntegrationId,
    bool IsEnabled,
    string? EndpointAddress,
    bool AutoConnect,
    DateTimeOffset UpdatedUtc);

public sealed record ConfigurationExportEnvelope
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public string Product { get; init; } = "T-Rex GamePilot";

    public DateTimeOffset ExportedUtc { get; init; }

    public AppOptions Options { get; init; } = new();
}
