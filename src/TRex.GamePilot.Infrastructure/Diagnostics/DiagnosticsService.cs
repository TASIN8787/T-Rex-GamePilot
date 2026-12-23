using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Diagnostics;

internal static partial class DiagnosticsLog
{
    [LoggerMessage(EventId = 10001, Level = LogLevel.Information, Message = "Diagnostic {ScanType} scan {ReportId} completed (partial={IsPartial}, findings={Count}, highestSeverity={Severity}).")]
    public static partial void ScanCompleted(ILogger logger, DiagnosticScanType scanType, string reportId, bool isPartial, int count, DiagnosticSeverity severity);

    [LoggerMessage(EventId = 10002, Level = LogLevel.Warning, Message = "Diagnostic scan stage '{Stage}' degraded: {Error}")]
    public static partial void StageDegraded(ILogger logger, string stage, string error);
}

/// <summary>
/// Orchestrates Quick and Full local diagnostic scans across 5 stages with live progress,
/// cancellation & partial-result preservation, personal path redaction, SQLite persistence,
/// safe local JSON export, and deletion. Never uploads reports.
/// </summary>
public sealed class DiagnosticsService : IDiagnosticsService
{
    private static readonly int[] RelevantApplicationEventIds = [1000, 1002];
    private static readonly int[] RelevantSystemEventIds = [4101, 41, 6008, 7, 51, 153];
    private static readonly int[] QuickSystemEventIds = [4101, 41, 6008];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IDiagnosticRuleEngine _ruleEngine;
    private readonly IWindowsEventLogReader _eventLogReader;
    private readonly IPathRedactor _redactor;
    private readonly IDiagnosticReportRepository _reportRepository;
    private readonly IGamingSessionRepository _sessionRepository;
    private readonly IGameRepository _gameRepository;
    private readonly IProfileActionJournalRepository _journalRepository;
    private readonly IIntegrationPreferenceRepository _integrationRepository;
    private readonly ILocalDatabaseService _databaseService;
    private readonly ISettingsStore _settingsStore;
    private readonly IPerformanceSessionService _performanceService;
    private readonly IAppPaths _paths;
    private readonly ISystemClock _clock;
    private readonly ILogger<DiagnosticsService> _logger;
    private readonly ISensorPollingService? _pollingService;
    private readonly IStorageVolumeProvider? _storageVolumeProvider;
    private readonly IGameProcessMonitorService? _processMonitor;

    private int _scanActiveFlag;

    public DiagnosticsService(
        IDiagnosticRuleEngine ruleEngine,
        IWindowsEventLogReader eventLogReader,
        IPathRedactor redactor,
        IDiagnosticReportRepository reportRepository,
        IGamingSessionRepository sessionRepository,
        IGameRepository gameRepository,
        IProfileActionJournalRepository journalRepository,
        IIntegrationPreferenceRepository integrationRepository,
        ILocalDatabaseService databaseService,
        ISettingsStore settingsStore,
        IPerformanceSessionService performanceService,
        IAppPaths paths,
        ISystemClock clock,
        ILogger<DiagnosticsService> logger,
        ISensorPollingService? pollingService = null,
        IStorageVolumeProvider? storageVolumeProvider = null,
        IGameProcessMonitorService? processMonitor = null)
    {
        _ruleEngine = ruleEngine ?? throw new ArgumentNullException(nameof(ruleEngine));
        _eventLogReader = eventLogReader ?? throw new ArgumentNullException(nameof(eventLogReader));
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        _reportRepository = reportRepository ?? throw new ArgumentNullException(nameof(reportRepository));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _gameRepository = gameRepository ?? throw new ArgumentNullException(nameof(gameRepository));
        _journalRepository = journalRepository ?? throw new ArgumentNullException(nameof(journalRepository));
        _integrationRepository = integrationRepository ?? throw new ArgumentNullException(nameof(integrationRepository));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _performanceService = performanceService ?? throw new ArgumentNullException(nameof(performanceService));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _pollingService = pollingService;
        _storageVolumeProvider = storageVolumeProvider;
        _processMonitor = processMonitor;
    }

    public bool IsScanRunning => Volatile.Read(ref _scanActiveFlag) != 0;

    public event EventHandler? ReportsChanged;

    public async Task<OperationResult<DiagnosticReportDocument>> RunScanAsync(
        DiagnosticScanType scanType,
        IProgress<DiagnosticScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _scanActiveFlag, 1, 0) != 0)
        {
            return OperationResult.Failure<DiagnosticReportDocument>(
                "DIAG_SCAN_IN_PROGRESS",
                "A local diagnostic scan is already running. Wait for completion or cancel it first.");
        }

        var stages = new List<DiagnosticStageStatus>
        {
            new("hardware", "Hardware Telemetry", "Read-only sensors, live buffer & fixed OS volumes", DiagnosticStageState.Pending, "Queued"),
            new("thermal", "Cooling & Thermal", "Sustained thermal trend & fan tachometer checks", DiagnosticStageState.Pending, "Queued"),
            new("windows", "Windows Environment", scanType == DiagnosticScanType.Full ? "Permitted System + Application logs & app logs" : "Permitted recent System events & app log tail", DiagnosticStageState.Pending, "Queued"),
            new("games", "Game Processes", "Indexed games, sessions & restoration journal", DiagnosticStageState.Pending, "Queued"),
            new("integrations", "Integrations & Storage", "PresentMon probe, SQLite health & rule engine", DiagnosticStageState.Pending, "Queued"),
        };

        var logLines = new List<string>(24);
        var collectedSources = new List<string>(8);
        var partialReasons = new List<string>(4);
        var cancelled = false;

        HardwarePollSnapshot? hwSnapshot = null;
        IReadOnlyList<TelemetrySamplePoint> liveWindow = [];
        IReadOnlyList<StorageVolumeInfo> storageVolumes = [];
        IReadOnlyList<WindowsEventLogQueryResult> eventLogResults = [];
        List<AppLogSnippet> appLogIssues = [];
        IReadOnlyList<PersistedGamingSessionRecord> recentSessions = [];
        IReadOnlyList<PersistedGameRecord> games = [];
        IReadOnlyList<PersistedProfileActionJournalRecord> unfinishedJournal = [];
        IReadOnlyList<PersistedIntegrationPreferenceRecord> integrationPrefs = [];
        DatabaseHealthSnapshot? dbHealth = null;
        FrameRateProviderStatus? fpsStatus = null;
        var monitoringEnabled = true;

        void EmitProgress(int pct, string stageTitle, bool completed = false, bool isCancelled = false)
        {
            progress?.Report(new DiagnosticScanProgress(
                scanType,
                Math.Clamp(pct, 0, 100),
                stageTitle,
                [.. stages],
                [.. logLines],
                completed,
                isCancelled));
        }

        void Log(string msg)
        {
            var stamp = _clock.UtcNow.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            logLines.Add($"[{stamp}] {_redactor.RedactPersonalPaths(msg)}");
        }

        try
        {
            Log($"Starting {scanType} local diagnostic scan (read-only, zero telemetry upload).");
            EmitProgress(5, "Initializing local diagnostic scan...");

            // Stage 1: Hardware Telemetry & Storage Volumes
            stages[0] = stages[0] with { State = DiagnosticStageState.Running, Detail = "Collecting sensor snapshot & volume space" };
            EmitProgress(12, "Stage 1/5: Inspecting Hardware Telemetry & Storage...");
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var opts = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
                monitoringEnabled = opts.MonitoringEnabled;

                if (_pollingService is not null)
                {
                    hwSnapshot = _pollingService.LatestSnapshot;
                    if (monitoringEnabled && (hwSnapshot.Readings.Count == 0 || scanType == DiagnosticScanType.Full))
                    {
                        hwSnapshot = await _pollingService.PollOnceAsync(cancellationToken).ConfigureAwait(false);
                    }

                    collectedSources.Add($"Hardware Provider ({hwSnapshot.ProviderName})");
                }

                liveWindow = _performanceService.GetLiveWindowSamples(
                    scanType == DiagnosticScanType.Full ? PerformanceTimeWindow.Minutes15 : PerformanceTimeWindow.Minutes5);
                collectedSources.Add($"Live Telemetry Ring Buffer ({liveWindow.Count} samples)");

                if (_storageVolumeProvider is not null)
                {
                    _storageVolumeProvider.InvalidateCache();
                    storageVolumes = _storageVolumeProvider.GetFixedVolumes();
                    collectedSources.Add($"OS DriveInfo ({storageVolumes.Count} fixed volume(s))");
                }

                stages[0] = stages[0] with
                {
                    State = DiagnosticStageState.Completed,
                    Detail = $"{hwSnapshot?.Readings.Count ?? 0} sensors, {liveWindow.Count} live samples, {storageVolumes.Count} volume(s)",
                };
                Log($"Stage 1 complete: {stages[0].Detail}.");
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                stages[0] = stages[0] with { State = DiagnosticStageState.Cancelled, Detail = "Cancelled by user" };
            }

            // Stage 2: Cooling & Thermal Context
            if (!cancelled)
            {
                stages[1] = stages[1] with { State = DiagnosticStageState.Running, Detail = "Checking thermal trends & fan availability" };
                EmitProgress(32, "Stage 2/5: Evaluating Cooling & Thermal Trends...");
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var tempSamples = liveWindow.Count(s => s.CpuTempCelsius.HasValue || s.GpuTempCelsius.HasValue);
                    var fanSamples = liveWindow.Count(s => s.FanRpm.HasValue);

                    stages[1] = stages[1] with
                    {
                        State = tempSamples > 0 || fanSamples > 0 ? DiagnosticStageState.Completed : DiagnosticStageState.Partial,
                        Detail = tempSamples > 0 || fanSamples > 0
                            ? $"{tempSamples} thermal, {fanSamples} fan sample(s)"
                            : "Thermal/fan sensors unavailable in standard-user mode",
                    };
                    if (tempSamples == 0)
                    {
                        partialReasons.Add("CPU/GPU thermal sensors unavailable in standard-user mode");
                    }

                    Log($"Stage 2 complete: {stages[1].Detail}.");
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    stages[1] = stages[1] with { State = DiagnosticStageState.Cancelled, Detail = "Cancelled by user" };
                }
            }

            // Stage 3: Permitted Windows Event Logs & Local App Logs
            if (!cancelled)
            {
                stages[2] = stages[2] with { State = DiagnosticStageState.Running, Detail = "Querying permitted Event Log entries & local logs" };
                EmitProgress(52, "Stage 3/5: Reading Permitted Windows Event Logs & Local App Logs...");
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var evtList = new List<WindowsEventLogQueryResult>(2);
                    var lookback = scanType == DiagnosticScanType.Full ? TimeSpan.FromDays(7) : TimeSpan.FromDays(1);
                    var sysIds = scanType == DiagnosticScanType.Full ? RelevantSystemEventIds : QuickSystemEventIds;
                    var maxPerChannel = scanType == DiagnosticScanType.Full ? 25 : 10;

                    var sysRes = await _eventLogReader.QueryRelevantEventsAsync("System", sysIds, lookback, maxPerChannel, cancellationToken).ConfigureAwait(false);
                    evtList.Add(sysRes);
                    collectedSources.Add($"Windows Event Log (System: {(sysRes.AccessPermitted ? sysRes.Entries.Count + " matching" : "Restricted")})");

                    if (scanType == DiagnosticScanType.Full)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var appRes = await _eventLogReader.QueryRelevantEventsAsync("Application", RelevantApplicationEventIds, lookback, maxPerChannel, cancellationToken).ConfigureAwait(false);
                        evtList.Add(appRes);
                        collectedSources.Add($"Windows Event Log (Application: {(appRes.AccessPermitted ? appRes.Entries.Count + " matching" : "Restricted")})");
                    }

                    eventLogResults = evtList;
                    appLogIssues = ReadRecentLocalAppLogIssues(scanType == DiagnosticScanType.Full ? 40 : 15);
                    collectedSources.Add($"Local GamePilot Logs ({appLogIssues.Count} warning/error line(s))");

                    var anyRestricted = evtList.Any(e => !e.AccessPermitted);
                    var totalMatched = evtList.Sum(e => e.Entries.Count);
                    stages[2] = stages[2] with
                    {
                        State = anyRestricted ? DiagnosticStageState.Restricted : DiagnosticStageState.Completed,
                        Detail = anyRestricted
                            ? $"Partial access ({totalMatched} events, {appLogIssues.Count} app log issues)"
                            : $"{totalMatched} relevant event(s), {appLogIssues.Count} app log notice(s)",
                    };
                    if (anyRestricted)
                    {
                        partialReasons.Add("One or more Windows Event Log channels were restricted under standard-user policy");
                    }

                    Log($"Stage 3 complete: {stages[2].Detail}.");
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    stages[2] = stages[2] with { State = DiagnosticStageState.Cancelled, Detail = "Cancelled by user" };
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.StageDegraded(_logger, "Windows Environment", ex.Message);
                    stages[2] = stages[2] with { State = DiagnosticStageState.Partial, Detail = "Skipped after read error" };
                    partialReasons.Add("Windows Event Log collector encountered an unexpected read error");
                    Log($"Stage 3 degraded cleanly: {ex.Message}");
                }
            }

            // Stage 4: Game Processes, Library, Sessions & Restoration Journal
            if (!cancelled)
            {
                stages[3] = stages[3] with { State = DiagnosticStageState.Running, Detail = "Inspecting game library, sessions & profile journal" };
                EmitProgress(74, "Stage 4/5: Inspecting Game Sessions & Restoration Journal...");
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    games = await _gameRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
                    recentSessions = await _sessionRepository.GetRecentAsync(scanType == DiagnosticScanType.Full ? 50 : 15, cancellationToken).ConfigureAwait(false);
                    unfinishedJournal = await _journalRepository.GetUnfinishedAsync(cancellationToken).ConfigureAwait(false);

                    collectedSources.Add($"Local SQLite Games ({games.Count}), Sessions ({recentSessions.Count}), Journal ({unfinishedJournal.Count} unfinished)");
                    stages[3] = stages[3] with
                    {
                        State = DiagnosticStageState.Completed,
                        Detail = $"{games.Count} games, {recentSessions.Count} sessions, {unfinishedJournal.Count} pending journal",
                    };
                    Log($"Stage 4 complete: {stages[3].Detail}.");
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    stages[3] = stages[3] with { State = DiagnosticStageState.Cancelled, Detail = "Cancelled by user" };
                }
            }

            // Stage 5: Integrations, Storage Health & Deterministic Rule Evaluation
            if (!cancelled)
            {
                stages[4] = stages[4] with { State = DiagnosticStageState.Running, Detail = "Checking providers, SQLite health & evaluating rules" };
                EmitProgress(90, "Stage 5/5: Evaluating Deterministic Diagnostic Rules...");
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    fpsStatus = _performanceService.FrameRateStatus;
                    integrationPrefs = await _integrationRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
                    var healthRes = await _databaseService.GetHealthAsync(cancellationToken).ConfigureAwait(false);
                    dbHealth = healthRes.IsSuccess ? healthRes.Value : _databaseService.CurrentHealth;

                    collectedSources.Add($"FPS Provider ({fpsStatus.ProviderName}: {fpsStatus.State})");
                    collectedSources.Add($"SQLite Storage (Schema v{dbHealth?.SchemaVersion ?? 0}, {dbHealth?.State})");

                    stages[4] = stages[4] with
                    {
                        State = DiagnosticStageState.Completed,
                        Detail = $"PresentMon={fpsStatus.State}, DB={dbHealth?.State}",
                    };
                    Log($"Stage 5 complete: {stages[4].Detail}.");
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    stages[4] = stages[4] with { State = DiagnosticStageState.Cancelled, Detail = "Cancelled by user" };
                }
            }

            if (cancelled)
            {
                for (var i = 0; i < stages.Count; i++)
                {
                    if (stages[i].State is DiagnosticStageState.Pending or DiagnosticStageState.Running)
                    {
                        stages[i] = stages[i] with { State = DiagnosticStageState.Cancelled, Detail = "Skipped after user cancellation" };
                    }
                }

                partialReasons.Add("Scan cancelled by user — partial evidence from completed stages preserved");
                Log("Scan cancelled by user; evaluating collected partial evidence.");
            }

            var isActiveWorkload = _processMonitor?.ActiveGame is { IsAmbiguous: false } ||
                _performanceService.ActiveSession is not null;

            var bundle = new DiagnosticEvidenceBundle(
                CapturedUtc: _clock.UtcNow,
                ScanType: scanType,
                HardwareSnapshot: hwSnapshot,
                LiveTelemetryWindow: liveWindow,
                StorageVolumes: storageVolumes,
                RecentSessions: recentSessions,
                Games: games,
                UnfinishedJournalEntries: unfinishedJournal,
                FrameRateStatus: fpsStatus,
                IntegrationPreferences: integrationPrefs,
                EventLogResults: eventLogResults,
                AppLogIssues: appLogIssues,
                DatabaseHealth: dbHealth,
                MonitoringEnabled: monitoringEnabled,
                IsActiveWorkloadObserved: isActiveWorkload);

            var findings = _ruleEngine.Evaluate(bundle);
            var highestSeverity = ResolveHighestSeverity(findings);
            var isPartial = cancelled || partialReasons.Count > 0;
            var reportId = $"diag-{_clock.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

            var warnCount = findings.Count(f => f.Severity == DiagnosticSeverity.Warning);
            var critCount = findings.Count(f => f.Severity == DiagnosticSeverity.Critical);
            var summary = BuildReportSummary(scanType, findings.Count, warnCount, critCount, isPartial, cancelled);

            Log($"Rule evaluation complete: {findings.Count} finding(s) ({critCount} critical, {warnCount} warning). Saving redacted report locally.");

            var document = new DiagnosticReportDocument
            {
                SchemaVersion = DiagnosticReportDocument.CurrentSchemaVersion,
                Product = "T-Rex GamePilot",
                ReportId = reportId,
                ScanType = scanType,
                GeneratedUtc = _clock.UtcNow,
                IsPartial = isPartial,
                PartialReason = partialReasons.Count > 0 ? string.Join("; ", partialReasons) : null,
                HighestSeverity = highestSeverity,
                Summary = summary,
                PersonalPathsRedacted = true,
                Stages = stages,
                Findings = findings,
                CollectedSources = collectedSources,
                ScanLogLines = logLines,
            };

            var redactedJson = _redactor.RedactPersonalPaths(JsonSerializer.Serialize(document, JsonOptions));
            var persisted = new PersistedDiagnosticReportRecord(
                Id: reportId,
                ScanType: scanType.ToString(),
                GeneratedUtc: document.GeneratedUtc,
                HighestSeverity: highestSeverity,
                FindingsCount: findings.Count,
                Summary: summary,
                RedactedPayloadJson: redactedJson);

            // Persist even when user cancelled mid-scan so partial results remain inspectable & deletable.
            var saveRes = await _reportRepository.SaveAsync(persisted, CancellationToken.None).ConfigureAwait(false);
            if (saveRes.IsSuccess)
            {
                ReportsChanged?.Invoke(this, EventArgs.Empty);
            }

            DiagnosticsLog.ScanCompleted(_logger, scanType, reportId, isPartial, findings.Count, highestSeverity);
            EmitProgress(100, cancelled ? "Scan cancelled — partial report saved locally." : "Diagnostic scan complete.", completed: true, isCancelled: cancelled);

            return OperationResult.Success(document);
        }
        finally
        {
            Interlocked.Exchange(ref _scanActiveFlag, 0);
        }
    }

    public Task<IReadOnlyList<PersistedDiagnosticReportRecord>> GetRecentReportsAsync(
        int limit = 50,
        CancellationToken cancellationToken = default) =>
        _reportRepository.GetRecentAsync(limit, cancellationToken);

    public OperationResult<DiagnosticReportDocument> DeserializeReport(PersistedDiagnosticReportRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            var doc = JsonSerializer.Deserialize<DiagnosticReportDocument>(record.RedactedPayloadJson, JsonOptions);
            if (doc is null)
            {
                return OperationResult.Failure<DiagnosticReportDocument>("REPORT_DESERIALIZE_NULL", "Stored diagnostic report payload was empty.");
            }

            return OperationResult.Success(doc);
        }
        catch (JsonException ex)
        {
            return OperationResult.Failure<DiagnosticReportDocument>("REPORT_DESERIALIZE_FAILED", "Stored diagnostic report JSON could not be parsed.", ex.Message);
        }
    }

    public async Task<OperationResult<DiagnosticExportResult>> ExportReportAsync(
        DiagnosticReportDocument report,
        string? destinationFilePath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        cancellationToken.ThrowIfCancellationRequested();

        _paths.EnsureDirectoriesExist();
        var pathRes = ResolveJsonDestinationPath(
            $"gamepilot-diagnostics-{report.ScanType.ToString().ToLowerInvariant()}-{report.GeneratedUtc:yyyyMMdd-HHmmss}.json",
            destinationFilePath);

        if (pathRes.IsFailure || string.IsNullOrWhiteSpace(pathRes.Value))
        {
            return OperationResult.Failure<DiagnosticExportResult>(
                pathRes.Error?.Code ?? "DIAG_EXPORT_PATH_INVALID",
                pathRes.Error?.Message ?? "Invalid diagnostic report export path.",
                pathRes.Error?.Detail);
        }

        var targetPath = pathRes.Value;
        var parent = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var json = _redactor.RedactPersonalPaths(JsonSerializer.Serialize(report, JsonOptions));
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
            return OperationResult.Success(new DiagnosticExportResult(targetPath, bytes.LongLength, report.Findings.Count));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteQuietly(tempPath);
            return OperationResult.Failure<DiagnosticExportResult>(
                "DIAG_EXPORT_WRITE_FAILED",
                $"Could not write local diagnostic report to '{targetPath}'.",
                ex.Message);
        }
    }

    public async Task<OperationResult<bool>> DeleteReportAsync(string reportId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reportId))
        {
            return OperationResult.Failure<bool>("REPORT_ID_REQUIRED", "Diagnostic report identifier is required.");
        }

        var result = await _reportRepository.DeleteAsync(reportId, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess && result.Value)
        {
            ReportsChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    private List<AppLogSnippet> ReadRecentLocalAppLogIssues(int maxLines)
    {
        var list = new List<AppLogSnippet>(Math.Min(maxLines, 20));
        if (!Directory.Exists(_paths.LogsDirectory))
        {
            return list;
        }

        try
        {
            var latestFiles = new DirectoryInfo(_paths.LogsDirectory)
                .EnumerateFiles("*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(2)
                .ToList();

            foreach (var file in latestFiles)
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);

                var matching = new Queue<AppLogSnippet>(maxLines);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    var isError = line.Contains("[Error]", StringComparison.OrdinalIgnoreCase) ||
                                  line.Contains("[Critical]", StringComparison.OrdinalIgnoreCase);
                    var isWarn = line.Contains("[Warning]", StringComparison.OrdinalIgnoreCase);
                    if (!isError && !isWarn)
                    {
                        continue;
                    }

                    if (matching.Count >= maxLines)
                    {
                        matching.Dequeue();
                    }

                    var trimmed = line.Length > 260 ? line[..260] + "..." : line;
                    matching.Enqueue(new AppLogSnippet(
                        file.Name,
                        isError ? "Error" : "Warning",
                        _redactor.RedactPersonalPaths(trimmed)));
                }

                list.AddRange(matching);
                if (list.Count >= maxLines)
                {
                    break;
                }
            }
        }
        catch (IOException)
        {
            // Ignore transient log rotation contention.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore restricted file access cleanly.
        }

        return list.Count > maxLines ? list.GetRange(list.Count - maxLines, maxLines) : list;
    }

    private OperationResult<string> ResolveJsonDestinationPath(string defaultFileName, string? destinationFilePath)
    {
        if (string.IsNullOrWhiteSpace(destinationFilePath))
        {
            return _paths.ResolveSafeSubPath(_paths.ExportsDirectory, defaultFileName);
        }

        var trimmed = destinationFilePath.Trim();
        if (!trimmed.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Failure<string>("DIAG_EXPORT_EXTENSION_REQUIRED", "Diagnostic report export must use a '.json' file extension.");
        }

        if (!Path.IsPathRooted(trimmed))
        {
            return _paths.ResolveSafeSubPath(_paths.ExportsDirectory, trimmed);
        }

        if (trimmed.Contains("..", StringComparison.Ordinal))
        {
            return OperationResult.Failure<string>("PATH_TRAVERSAL_BLOCKED", "Destination path cannot contain parent directory traversal segments.");
        }

        try
        {
            return OperationResult.Success(Path.GetFullPath(trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return OperationResult.Failure<string>("DIAG_EXPORT_PATH_INVALID", "Destination file path is invalid.", ex.Message);
        }
    }

    private static DiagnosticSeverity ResolveHighestSeverity(IReadOnlyList<DiagnosticFinding> findings)
    {
        var highest = DiagnosticSeverity.Information;
        for (var i = 0; i < findings.Count; i++)
        {
            var sev = findings[i].Severity;
            if (sev == DiagnosticSeverity.Critical)
            {
                return DiagnosticSeverity.Critical;
            }

            if (sev == DiagnosticSeverity.Warning)
            {
                highest = DiagnosticSeverity.Warning;
            }
            else if (sev == DiagnosticSeverity.Healthy && highest == DiagnosticSeverity.Information)
            {
                highest = DiagnosticSeverity.Healthy;
            }
        }

        return highest;
    }

    private static string BuildReportSummary(
        DiagnosticScanType scanType,
        int totalFindings,
        int warnings,
        int criticals,
        bool isPartial,
        bool cancelled)
    {
        var prefix = cancelled
            ? $"{scanType} scan cancelled (partial): "
            : isPartial
                ? $"{scanType} scan completed (partial coverage): "
                : $"{scanType} scan completed: ";

        if (criticals > 0)
        {
            return $"{prefix}{criticals} critical, {warnings} warning(s) across {totalFindings} evidence-backed finding(s).";
        }

        if (warnings > 0)
        {
            return $"{prefix}{warnings} warning(s) to investigate across {totalFindings} evidence-backed finding(s).";
        }

        return $"{prefix}0 warnings across {totalFindings} local observation(s).";
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
