using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Core.Models;

public sealed record DataSourceHeader(
    DataAvailabilityState State,
    string StatusLabel,
    string ProviderName,
    string Message,
    bool IsDesignPreview = false,
    string? LastRefreshLabel = null,
    string? SamplingLabel = null);

public sealed record MetricSnapshot(
    string Id,
    string Title,
    string Subtitle,
    string IconGlyph,
    string PrimaryValue,
    string Unit,
    string SecondaryLine,
    string FooterLine,
    string StatusText,
    DataAvailabilityState State,
    IReadOnlyList<double> SparklinePoints,
    double? UtilizationPercent = null);

public sealed record ChartSeriesSnapshot(
    string Title,
    string PrimaryLabel,
    string SecondaryLabel,
    string UnitSuffix,
    IReadOnlyList<double> PrimaryPoints,
    IReadOnlyList<double> SecondaryPoints,
    string EmptyMessage);

public sealed record ActivityEventSnapshot(
    string Title,
    string Detail,
    string TimestampLabel,
    DiagnosticSeverity Severity);

public sealed record OverviewSnapshot(
    DataSourceHeader Header,
    string BannerTitle,
    string BannerDescription,
    string BannerChipText,
    IReadOnlyList<MetricSnapshot> KpiMetrics,
    ChartSeriesSnapshot UtilizationChart,
    ChartSeriesSnapshot ThermalChart,
    string? ActiveGameTitle,
    string? ActiveGameProfile,
    string? ActiveGameDuration,
    IReadOnlyList<SensorReadingSnapshot> HealthRows,
    IReadOnlyList<ActivityEventSnapshot> RecentActivity);

public sealed record SensorReadingSnapshot(
    string SensorId,
    string DeviceName,
    string Label,
    string ValueDisplay,
    string Unit,
    string Source,
    DataAvailabilityState State,
    string IconGlyph = "\uE9CA",
    string? DetailNote = null);

public sealed record HardwareComponentCard(
    HardwareCategory Category,
    string CategoryLabel,
    string DeviceName,
    string SummaryLine,
    string DetailLine,
    string StatusText,
    DataAvailabilityState State,
    string IconGlyph);

public sealed record CoreLoadPoint(int CoreIndex, string Label, double? LoadPercent);

public sealed record HardwareCompatibilitySummary(
    int AvailableCount,
    int UnavailableCount,
    int UnsupportedCount,
    int ErrorOrStaleCount,
    int TotalDevicesDiscovered,
    string ProviderCapabilitiesNote);

public sealed record HardwareSnapshot(
    DataSourceHeader Header,
    IReadOnlyList<HardwareComponentCard> InventoryCards,
    string CpuName,
    IReadOnlyList<MetricSnapshot> CpuKpis,
    IReadOnlyList<CoreLoadPoint> CpuCoreLoads,
    ChartSeriesSnapshot CpuLoadChart,
    ChartSeriesSnapshot CpuTempChart,
    IReadOnlyList<SensorReadingSnapshot> CpuSensors,
    string GpuName,
    IReadOnlyList<MetricSnapshot> GpuKpis,
    ChartSeriesSnapshot GpuLoadVramChart,
    ChartSeriesSnapshot GpuTempChart,
    IReadOnlyList<SensorReadingSnapshot> GpuSensors,
    IReadOnlyList<SensorReadingSnapshot> MemorySensors,
    IReadOnlyList<SensorReadingSnapshot> StorageDrives,
    IReadOnlyList<SensorReadingSnapshot> MotherboardSensors,
    IReadOnlyList<SensorReadingSnapshot> CompatibilityEntries,
    string? MemoryDeviceName = null,
    string? StorageSummaryName = null,
    string? MotherboardDeviceName = null,
    HardwareCompatibilitySummary? CompatibilitySummary = null);

public sealed record FanChannelSnapshot(
    string Id,
    string Name,
    string RpmDisplay,
    string DutyDisplay,
    string SourceSensor,
    string ControlMode,
    bool SupportsDirectControl,
    DataAvailabilityState State);

public sealed record FanCurvePoint(double TemperatureCelsius, double DutyPercent);

public sealed record CoolingSnapshot(
    DataSourceHeader Header,
    string ActivePreset,
    bool DirectControlSupported,
    string ControlCapabilityMessage,
    string FailSafeDescription,
    IReadOnlyList<FanChannelSnapshot> Fans,
    IReadOnlyList<FanCurvePoint> CurvePoints,
    string MinSpeedDisplay,
    string TargetTempDisplay,
    string MaxSpeedDisplay,
    string HysteresisDisplay,
    string ResponseTimeDisplay);

public sealed record RgbDeviceSnapshot(
    string Id,
    string Name,
    string GroupCategory,
    string ModeDisplay,
    string DetailLine,
    ProviderConnectionState ConnectionState,
    string StatusLabel);

public sealed record RgbProfileSnapshot(
    string Id,
    string Name,
    string Description,
    bool IsActive);

public sealed record RgbSnapshot(
    DataSourceHeader Header,
    bool ProviderConnected,
    bool MasterEnabled,
    int MasterBrightnessPercent,
    string ActiveEffect,
    string SelectedHexColor,
    string? ConflictWarning,
    IReadOnlyList<RgbDeviceSnapshot> Devices,
    IReadOnlyList<RgbProfileSnapshot> Profiles);

public sealed record GameEntrySnapshot(
    string Id,
    string Title,
    string Publisher,
    string Launcher,
    string InstallStatus,
    string ExecutableName,
    string InstallLocation,
    string LastPlayedLabel,
    string TotalPlaytimeLabel,
    string AssignedProfile,
    string DetectionConfidence,
    string LastSessionSummary);

public sealed record GameLibrarySnapshot(
    DataSourceHeader Header,
    IReadOnlyList<GameEntrySnapshot> Games);

public sealed record GameProfileSnapshot(
    string Id,
    string Name,
    string Summary,
    string SamplingPreset,
    string LinkedGamesLabel,
    bool IsDefault,
    bool IsActive,
    string PowerPlanName,
    string CompanionAppsSummary,
    string BackgroundRulesSummary);

public sealed record RestorationRecordSnapshot(
    string SettingName,
    string AppliedValue,
    string RestoredValue,
    string StatusLabel,
    string TimestampLabel,
    DiagnosticSeverity Severity);

public sealed record ProfilesSnapshot(
    DataSourceHeader Header,
    string? ActiveProfileBanner,
    IReadOnlyList<GameProfileSnapshot> Profiles,
    IReadOnlyList<RestorationRecordSnapshot> RestorationHistory);

public sealed record GamingSessionSnapshot(
    string Id,
    string GameTitle,
    string DateLabel,
    string DurationLabel,
    string ProfileName,
    string AvgFpsDisplay,
    string OnePercentLowDisplay,
    string AvgFrameTimeDisplay,
    string CpuAvgDisplay,
    string GpuAvgDisplay,
    string MaxTempDisplay,
    string RamUsageDisplay,
    string WarningsLabel,
    IReadOnlyList<ActivityEventSnapshot> Events);

public sealed record PerformanceSnapshot(
    DataSourceHeader Header,
    string ActiveTimeWindow,
    IReadOnlyList<MetricSnapshot> LiveMetrics,
    ChartSeriesSnapshot UtilizationChart,
    ChartSeriesSnapshot ThermalChart,
    bool PresentMonConnected,
    string FpsDisplay,
    string OnePercentLowDisplay,
    string FrameTimeDisplay,
    string PresentMonStatusMessage,
    IReadOnlyList<GamingSessionSnapshot> Sessions,
    string DatabaseSizeDisplay,
    string DatabaseCapDisplay,
    int RecordedSessionCount,
    string RetentionPolicyLabel);

public sealed record DiagnosticFindingSnapshot(
    string Id,
    string Title,
    string Component,
    string Classification,
    DiagnosticSeverity Severity,
    string TimestampLabel,
    string Evidence,
    string DetectionRule,
    string ConfidenceLevel,
    string Recommendation);

public sealed record DiagnosticScanCategorySnapshot(
    string Name,
    string ChecksSummary,
    string StatusLabel,
    DataAvailabilityState State);

public sealed record DiagnosticReportSummarySnapshot(
    string ReportId,
    string ScanType,
    string TimestampLabel,
    string StatusLabel,
    DiagnosticSeverity Severity);

public sealed record DiagnosticsSnapshot(
    DataSourceHeader Header,
    string OverallHealthSummary,
    string LastScanLabel,
    IReadOnlyList<HardwareComponentCard> HealthCards,
    int ConfirmedObservationsCount,
    int PotentialIssuesCount,
    int WarningsCount,
    int CriticalErrorsCount,
    IReadOnlyList<DiagnosticReportSummarySnapshot> RecentReports,
    int ScanProgressPercent,
    string ScanStageLabel,
    IReadOnlyList<DiagnosticScanCategorySnapshot> ScanMatrix,
    IReadOnlyList<string> ScanLogLines,
    IReadOnlyList<DiagnosticFindingSnapshot> Findings);

public sealed record TroubleshootingCategorySnapshot(
    string Id,
    string Title,
    string Summary,
    string IconGlyph,
    string FirstCheckGuidance);

public sealed record TroubleshootingWizardStep(
    int StepNumber,
    string Title,
    string Instruction,
    IReadOnlyList<string> EvidenceItems,
    string SuspectedCauseNote,
    string SafeRecommendation);

public sealed record TroubleshootingSnapshot(
    DataSourceHeader Header,
    IReadOnlyList<TroubleshootingCategorySnapshot> Categories,
    IReadOnlyList<TroubleshootingWizardStep> WizardSteps);

public sealed record IntegrationEntrySnapshot(
    string Id,
    string Name,
    string Category,
    string VersionLabel,
    ProviderConnectionState State,
    string StatusLabel,
    string Description,
    string EndpointLabel,
    string LicenseNote,
    IReadOnlyList<string> Capabilities);

public sealed record IntegrationsSnapshot(
    DataSourceHeader Header,
    IReadOnlyList<IntegrationEntrySnapshot> Integrations);

public sealed record NotificationEntrySnapshot(
    string Id,
    string Title,
    string Message,
    string TimestampLabel,
    DiagnosticSeverity Severity,
    bool IsUnread);

public sealed record NotificationsSnapshot(
    DataSourceHeader Header,
    IReadOnlyList<NotificationEntrySnapshot> Items);

public sealed record SettingsCategoryDescriptor(
    string Id,
    string Title,
    string Subtitle,
    string IconGlyph,
    string TargetPhaseNote);
