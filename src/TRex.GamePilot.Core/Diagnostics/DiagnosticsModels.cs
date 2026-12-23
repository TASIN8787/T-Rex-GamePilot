using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Core.Diagnostics;

public enum DiagnosticScanType
{
    Quick = 0,
    Full = 1,
}

public enum DiagnosticCategory
{
    Thermal = 0,
    CpuAndGpuUsage = 1,
    Memory = 2,
    Storage = 3,
    CoolingAndFans = 4,
    GameCrashes = 5,
    PerformanceAndFps = 6,
    SensorsAndHardware = 7,
    Integrations = 8,
    GameDetection = 9,
    WindowsEnvironment = 10,
    ApplicationLogs = 11,
}

/// <summary>
/// Explicit epistemic boundary separating direct measurements from hypotheses.
/// Never diagnoses hardware failure from temperature or utilization alone.
/// </summary>
public enum DiagnosticClassification
{
    Observation = 0,
    PossibleIssue = 1,
    SuspectedCause = 2,
    ConfirmedIssue = 3,
}

public enum DiagnosticConfidence
{
    Low = 0,
    Medium = 1,
    High = 2,
}

public enum DiagnosticStageState
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    Partial = 3,
    Restricted = 4,
    Cancelled = 5,
    Failed = 6,
}

/// <summary>
/// Optional safe, reversible action suggestion attached to a diagnostic finding or wizard step.
/// Never executed automatically — always shows exact change, evidence, risk, and requires explicit approval.
/// </summary>
public sealed record DiagnosticProposedAction(
    string ActionId,
    string Title,
    string ExactChangeDescription,
    string EvidenceReference,
    string RiskAssessment,
    bool IsReversible,
    bool RequiresExplicitUserApproval = true);

/// <summary>
/// Evidence-backed diagnostic finding traceable to a deterministic rule ID and version.
/// </summary>
public sealed record DiagnosticFinding(
    string Id,
    DiagnosticCategory Category,
    DiagnosticSeverity Severity,
    DateTimeOffset TimestampUtc,
    string Title,
    string Evidence,
    string DataSource,
    string RuleId,
    string RuleVersion,
    DiagnosticClassification Classification,
    DiagnosticConfidence Confidence,
    string? RelatedHardware,
    string? RelatedGameOrSession,
    string RecommendedNextInvestigation,
    DiagnosticProposedAction? ProposedAction = null);

public sealed record DiagnosticStageStatus(
    string StageKey,
    string DisplayName,
    string ChecksSummary,
    DiagnosticStageState State,
    string Detail);

public sealed record DiagnosticScanProgress(
    DiagnosticScanType ScanType,
    int PercentComplete,
    string CurrentStageTitle,
    IReadOnlyList<DiagnosticStageStatus> Stages,
    IReadOnlyList<string> LogLines,
    bool IsCompleted,
    bool IsCancelled);

public sealed record DiagnosticReportDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public string Product { get; init; } = "T-Rex GamePilot";

    public string ReportId { get; init; } = string.Empty;

    public DiagnosticScanType ScanType { get; init; } = DiagnosticScanType.Quick;

    public DateTimeOffset GeneratedUtc { get; init; }

    public bool IsPartial { get; init; }

    public string? PartialReason { get; init; }

    public DiagnosticSeverity HighestSeverity { get; init; } = DiagnosticSeverity.Information;

    public string Summary { get; init; } = string.Empty;

    public bool PersonalPathsRedacted { get; init; } = true;

    public string ReasoningDisclaimer { get; init; } =
        "Findings separate verified local observations from possible or suspected causes. " +
        "GamePilot never infers hardware failure from temperature or utilization alone and never uploads reports.";

    public IReadOnlyList<DiagnosticStageStatus> Stages { get; init; } = [];

    public IReadOnlyList<DiagnosticFinding> Findings { get; init; } = [];

    public IReadOnlyList<string> CollectedSources { get; init; } = [];

    public IReadOnlyList<string> ScanLogLines { get; init; } = [];
}

public sealed record DiagnosticExportResult(
    string FilePath,
    long SizeBytes,
    int FindingsCount);

public sealed record WindowsEventLogEntry(
    string Channel,
    int EventId,
    string ProviderName,
    string LevelDisplay,
    DateTimeOffset TimeCreatedUtc,
    string MessageSummary);

public sealed record WindowsEventLogQueryResult(
    string Channel,
    bool AccessPermitted,
    IReadOnlyList<WindowsEventLogEntry> Entries,
    string StatusNote);

public sealed record AppLogSnippet(
    string FileName,
    string Level,
    string RedactedMessage);

/// <summary>
/// Pure input bundle for deterministic diagnostic rule evaluation.
/// Enables repeatable synthetic boundary and false-positive testing without live OS state.
/// </summary>
public sealed record DiagnosticEvidenceBundle(
    DateTimeOffset CapturedUtc,
    DiagnosticScanType ScanType,
    HardwarePollSnapshot? HardwareSnapshot,
    IReadOnlyList<TelemetrySamplePoint> LiveTelemetryWindow,
    IReadOnlyList<StorageVolumeInfo> StorageVolumes,
    IReadOnlyList<PersistedGamingSessionRecord> RecentSessions,
    IReadOnlyList<PersistedGameRecord> Games,
    IReadOnlyList<PersistedProfileActionJournalRecord> UnfinishedJournalEntries,
    FrameRateProviderStatus? FrameRateStatus,
    IReadOnlyList<PersistedIntegrationPreferenceRecord> IntegrationPreferences,
    IReadOnlyList<WindowsEventLogQueryResult> EventLogResults,
    IReadOnlyList<AppLogSnippet> AppLogIssues,
    DatabaseHealthSnapshot? DatabaseHealth,
    bool MonitoringEnabled,
    bool IsActiveWorkloadObserved = false);

public sealed record TroubleshootingTopicDefinition(
    string TopicId,
    string Title,
    string Summary,
    string IconGlyph,
    string FirstCheckGuidance,
    DiagnosticCategory PrimaryCategory,
    IReadOnlyList<string> GuidedQuestions);

public sealed record TroubleshootingWizardStepData(
    int StepNumber,
    string Title,
    string Instruction,
    IReadOnlyList<string> VerifiedObservations,
    IReadOnlyList<string> PossibleOrSuspectedCauses,
    IReadOnlyList<string> SafeRecommendations,
    IReadOnlyList<DiagnosticProposedAction> OptionalProposedActions,
    string SafetyNotice);

public sealed record TroubleshootingSessionPlan(
    TroubleshootingTopicDefinition Topic,
    DateTimeOffset GeneratedUtc,
    IReadOnlyList<TroubleshootingWizardStepData> Steps,
    IReadOnlyList<DiagnosticFinding> RelatedFindings,
    string LocalSummaryJson,
    bool PersonalPathsRedacted = true);
