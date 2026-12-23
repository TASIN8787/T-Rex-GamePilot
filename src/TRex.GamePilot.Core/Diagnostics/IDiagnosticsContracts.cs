using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Core.Diagnostics;

/// <summary>
/// Redacts unnecessary personal filesystem paths (e.g. C:\Users\<name>\...) before
/// storing or exporting diagnostic findings and logs locally.
/// </summary>
public interface IPathRedactor
{
    string RedactPersonalPaths(string? text);
}

/// <summary>
/// Read-only Windows Event Log evidence collector for selected relevant event IDs.
/// Degrades gracefully when access is restricted under standard-user policy.
/// </summary>
public interface IWindowsEventLogReader
{
    Task<WindowsEventLogQueryResult> QueryRelevantEventsAsync(
        string channelName,
        IReadOnlyCollection<int> eventIds,
        TimeSpan lookback,
        int maxEntries,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Deterministic, unit-tested diagnostic rules engine.
/// Evaluates only verified local evidence and produces traceable rule-ID findings.
/// </summary>
public interface IDiagnosticRuleEngine
{
    IReadOnlyList<DiagnosticFinding> Evaluate(DiagnosticEvidenceBundle evidence);
}

/// <summary>
/// Coordinates Quick and Full local diagnostic scans with progress, cancellation,
/// partial-result preservation, redacted SQLite persistence, local export, and deletion.
/// </summary>
public interface IDiagnosticsService
{
    bool IsScanRunning { get; }

    event EventHandler? ReportsChanged;

    Task<OperationResult<DiagnosticReportDocument>> RunScanAsync(
        DiagnosticScanType scanType,
        IProgress<DiagnosticScanProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PersistedDiagnosticReportRecord>> GetRecentReportsAsync(
        int limit = 50,
        CancellationToken cancellationToken = default);

    OperationResult<DiagnosticReportDocument> DeserializeReport(PersistedDiagnosticReportRecord record);

    Task<OperationResult<DiagnosticExportResult>> ExportReportAsync(
        DiagnosticReportDocument report,
        string? destinationFilePath = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DeleteReportAsync(
        string reportId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Provides the 13-topic troubleshooting library and interactive 5-step guided wizard
/// backed by real local evidence, explicit safety guardrails, and local-only summary export.
/// </summary>
public interface ITroubleshootingService
{
    IReadOnlyList<TroubleshootingTopicDefinition> GetTopics();

    Task<TroubleshootingSessionPlan> BuildGuidedSessionAsync(
        string topicId,
        IReadOnlyDictionary<string, string>? userAnswers = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<DiagnosticExportResult>> ExportTroubleshootingSummaryAsync(
        TroubleshootingSessionPlan plan,
        string? destinationFilePath = null,
        CancellationToken cancellationToken = default);
}
