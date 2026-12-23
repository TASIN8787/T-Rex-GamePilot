using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Diagnostics;

/// <summary>
/// Provides the 13-topic troubleshooting playbook library and live evidence-backed 5-step guided wizard.
/// Separates verified observations from possible/suspected causes, forbids destructive one-click repairs,
/// requires explicit approval before any proposed system change, and exports redacted local-only summaries.
/// </summary>
public sealed class TroubleshootingService : ITroubleshootingService
{
    private const string UniversalSafetyNotice =
        "Non-destructive policy: T-Rex GamePilot never modifies the Windows kernel, applies registry cleaner tweaks, " +
        "overclocks hardware, disables Defender/anti-cheat, or runs unapproved automatic repairs.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly IReadOnlyList<TroubleshootingTopicDefinition> CanonicalTopics =
    [
        new("thermal", "Overheating & Thermal Throttling", "Inspect sustained CPU/GPU package temperatures against thermal limits and airflow.", "\uE9CA", "Compare idle vs sustained under-load temperatures before attributing throttling.", DiagnosticCategory.Thermal,
            ["Does the high temperature occur only during sustained 3D gaming or also at idle?", "Is the PC a laptop on a soft surface or a desktop with restricted intake airflow?"]),
        new("high-cpu", "High CPU Usage", "Identify sustained background CPU load competing with active games.", "\uE950", "Check Task Manager for updaters, indexers, or shader compilers without terminating Windows system services.", DiagnosticCategory.CpuAndGpuUsage,
            ["Is high CPU usage happening while a game is running or at desktop idle?", "Did a recent Windows update or launcher download just begin?"]),
        new("high-gpu", "High GPU Usage", "Distinguish expected 3D gaming load from stuck background GPU consumers.", "\uE7F4", "Confirm active resolution, frame-rate cap, recording software, and driver state.", DiagnosticCategory.CpuAndGpuUsage,
            ["Is a game, video playback, or screen-recording encoder currently running?", "Is GPU usage staying high after closing all 3D applications?"]),
        new("low-memory", "Low Memory / Stuttering", "Evaluate physical RAM pressure, paging spikes, and heavy background apps.", "\uE964", "Inspect physical memory utilization trends before launching large games.", DiagnosticCategory.Memory,
            ["Are browsers with many tabs or creative apps open alongside your game?", "Does stuttering worsen after 20–30 minutes of gameplay?"]),
        new("low-storage", "Low Storage Space", "Check free capacity on OS and game library volumes affecting shader caches and patches.", "\uEDA2", "Maintain at least 10–15% free space on SSD volumes.", DiagnosticCategory.Storage,
            ["Is the OS drive (C:) or the game library drive running below 15% free space?", "Have shader compilation or patch downloads recently stalled?"]),
        new("fan-cooling", "Fan & Cooling Problems", "Verify fan RPM sensor availability, semi-passive fan modes, and FanControl hand-off status.", "\uE9CA", "Separate unavailable RPM sensors from genuine cooling airflow issues.", DiagnosticCategory.CoolingAndFans,
            ["Are fans audibly spinning under load even if RPM sensors show unavailable?", "Are you using a laptop OEM controller or a discrete desktop fan hub?"]),
        new("game-crashes", "Game Crashes & Exit Codes", "Review interrupted sessions, unfinished profile journals, and permitted Windows Event Log crash records.", "\uE7FC", "Collect exact timestamps, faulting module names, and Event ID 1000/4101 before changing settings.", DiagnosticCategory.GameCrashes,
            ["Does the crash happen in one specific title or across multiple games?", "Does the screen briefly turn black before returning to desktop (Display TDR)?"]),
        new("stutter", "Frametime Jitter & Micro-Stutter", "Investigate frame-time spikes alongside RAM pressure, CPU spikes, and PresentMon availability.", "\uE9D9", "Verify a compatible FPS/frame-time provider (PresentMon) before measuring micro-stutter.", DiagnosticCategory.PerformanceAndFps,
            ["Does stutter happen during shader compilation / entering new areas or continuously?", "Is physical memory above 85% or storage nearly full during gameplay?"]),
        new("low-fps", "Low or Unstable FPS & Provider Availability", "Verify PresentMon connection, power plan, thermal state, and GPU utilization.", "\uE9D9", "Never trust fabricated FPS values; check verified PresentMon provider availability first.", DiagnosticCategory.PerformanceAndFps,
            ["Are you playing on laptop battery power or AC adapter?", "Is Intel PresentMon (MIT) installed to capture verified FPS/1% Low readings?"]),
        new("rgb-sync", "RGB Devices Not Syncing", "Diagnose optional OpenRGB SDK endpoint status, unsupported controllers, or vendor app conflicts.", "\uE781", "Check whether iCUE, Armoury Crate, Synapse, or L-Connect holds exclusive USB/SMBus access.", DiagnosticCategory.Integrations,
            ["Is another vendor RGB utility running in the background?", "Is the optional OpenRGB SDK server running on localhost:6742?"]),
        new("missing-sensors", "Missing Hardware Sensors", "Understand why laptops, integrated GPUs, or locked EC controllers omit sensors in standard-user mode.", "\uE95E", "Review Hardware > Sensor Compatibility to distinguish Unavailable vs Unsupported vs Errors.", DiagnosticCategory.SensorsAndHardware,
            ["Which specific sensor is missing (CPU temp, fan RPM, SMART temp, or GPU clock)?", "Are you running on a laptop with integrated graphics or standard-user permissions?"]),
        new("integration-errors", "Integration & Provider Errors", "Troubleshoot optional third-party provider isolation, connection failures, and local database health.", "\uE946", "Verify optional integration endpoints and local app log notices without altering startup safety.", DiagnosticCategory.Integrations,
            ["Which optional integration reported disconnected or unavailable (PresentMon, OpenRGB, FanControl, HWiNFO)?", "Did the companion application recently update or change its local port/service state?"]),
        new("game-detection", "Game Detection & Launch Issues", "Resolve custom Steam/Epic/GOG folders, multi-executable mappings, and ambiguous process matches.", "\uE7FC", "Add custom library folders or manual executable mappings in Game Library.", DiagnosticCategory.GameDetection,
            ["Is the game installed in a non-default drive/folder or outside Steam/Epic/GOG?", "Does the game use a separate launcher stub before starting its main 3D executable?"]),
    ];

    private readonly IDiagnosticRuleEngine _ruleEngine;
    private readonly IWindowsEventLogReader _eventLogReader;
    private readonly IPathRedactor _redactor;
    private readonly IGamingSessionRepository _sessionRepository;
    private readonly IGameRepository _gameRepository;
    private readonly IProfileActionJournalRepository _journalRepository;
    private readonly IIntegrationPreferenceRepository _integrationRepository;
    private readonly ILocalDatabaseService _databaseService;
    private readonly ISettingsStore _settingsStore;
    private readonly IPerformanceSessionService _performanceService;
    private readonly IAppPaths _paths;
    private readonly ISystemClock _clock;
    private readonly ISensorPollingService? _pollingService;
    private readonly IStorageVolumeProvider? _storageVolumeProvider;
    private readonly IGameProcessMonitorService? _processMonitor;

    public TroubleshootingService(
        IDiagnosticRuleEngine ruleEngine,
        IWindowsEventLogReader eventLogReader,
        IPathRedactor redactor,
        IGamingSessionRepository sessionRepository,
        IGameRepository gameRepository,
        IProfileActionJournalRepository journalRepository,
        IIntegrationPreferenceRepository integrationRepository,
        ILocalDatabaseService databaseService,
        ISettingsStore settingsStore,
        IPerformanceSessionService performanceService,
        IAppPaths paths,
        ISystemClock clock,
        ISensorPollingService? pollingService = null,
        IStorageVolumeProvider? storageVolumeProvider = null,
        IGameProcessMonitorService? processMonitor = null)
    {
        _ruleEngine = ruleEngine ?? throw new ArgumentNullException(nameof(ruleEngine));
        _eventLogReader = eventLogReader ?? throw new ArgumentNullException(nameof(eventLogReader));
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _gameRepository = gameRepository ?? throw new ArgumentNullException(nameof(gameRepository));
        _journalRepository = journalRepository ?? throw new ArgumentNullException(nameof(journalRepository));
        _integrationRepository = integrationRepository ?? throw new ArgumentNullException(nameof(integrationRepository));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _performanceService = performanceService ?? throw new ArgumentNullException(nameof(performanceService));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _pollingService = pollingService;
        _storageVolumeProvider = storageVolumeProvider;
        _processMonitor = processMonitor;
    }

    public IReadOnlyList<TroubleshootingTopicDefinition> GetTopics() => CanonicalTopics;

    public async Task<TroubleshootingSessionPlan> BuildGuidedSessionAsync(
        string topicId,
        IReadOnlyDictionary<string, string>? userAnswers = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var topic = CanonicalTopics.FirstOrDefault(t => string.Equals(t.TopicId, topicId, StringComparison.OrdinalIgnoreCase))
            ?? CanonicalTopics[0];

        var options = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var hwSnapshot = _pollingService?.LatestSnapshot;
        var liveWindow = _performanceService.GetLiveWindowSamples(PerformanceTimeWindow.Minutes5);
        var volumes = _storageVolumeProvider?.GetFixedVolumes() ?? [];
        var sessions = await _sessionRepository.GetRecentAsync(10, cancellationToken).ConfigureAwait(false);
        var games = await _gameRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var journal = await _journalRepository.GetUnfinishedAsync(cancellationToken).ConfigureAwait(false);
        var integrations = await _integrationRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var dbHealthRes = await _databaseService.GetHealthAsync(cancellationToken).ConfigureAwait(false);
        var dbHealth = dbHealthRes.IsSuccess ? dbHealthRes.Value : _databaseService.CurrentHealth;

        var eventResults = new List<WindowsEventLogQueryResult>(2);
        if (topic.TopicId is "game-crashes" or "stutter" or "low-storage" or "thermal")
        {
            var sysEvents = await _eventLogReader.QueryRelevantEventsAsync(
                "System", [4101, 41, 6008, 7, 51, 153], TimeSpan.FromDays(7), 10, cancellationToken).ConfigureAwait(false);
            eventResults.Add(sysEvents);

            if (topic.TopicId == "game-crashes")
            {
                var appEvents = await _eventLogReader.QueryRelevantEventsAsync(
                    "Application", [1000, 1002], TimeSpan.FromDays(7), 10, cancellationToken).ConfigureAwait(false);
                eventResults.Add(appEvents);
            }
        }

        var isActiveWorkload = _processMonitor?.ActiveGame is { IsAmbiguous: false } ||
            _performanceService.ActiveSession is not null;

        var bundle = new DiagnosticEvidenceBundle(
            CapturedUtc: _clock.UtcNow,
            ScanType: DiagnosticScanType.Quick,
            HardwareSnapshot: hwSnapshot,
            LiveTelemetryWindow: liveWindow,
            StorageVolumes: volumes,
            RecentSessions: sessions,
            Games: games,
            UnfinishedJournalEntries: journal,
            FrameRateStatus: _performanceService.FrameRateStatus,
            IntegrationPreferences: integrations,
            EventLogResults: eventResults,
            AppLogIssues: [],
            DatabaseHealth: dbHealth,
            MonitoringEnabled: options.MonitoringEnabled,
            IsActiveWorkloadObserved: isActiveWorkload);

        var allFindings = _ruleEngine.Evaluate(bundle);
        var relatedFindings = FilterFindingsForTopic(topic, allFindings);

        var observations = new List<string>();
        var suspectedCauses = new List<string>();
        var recommendations = new List<string>();
        var proposedActions = new List<DiagnosticProposedAction>();

        foreach (var f in relatedFindings)
        {
            if (f.Classification == DiagnosticClassification.Observation)
            {
                observations.Add($"[{f.RuleId}] {f.Title}: {f.Evidence}");
            }
            else
            {
                suspectedCauses.Add($"[{f.RuleId} • {f.Classification} • {f.Confidence} confidence] {f.Title}: {f.Evidence}");
            }

            recommendations.Add($"[{f.RuleId}] {f.RecommendedNextInvestigation}");
            if (f.ProposedAction is not null)
            {
                proposedActions.Add(f.ProposedAction);
            }
        }

        if (observations.Count == 0)
        {
            observations.Add($"Verified local check completed for '{topic.Title}' with 0 anomalies detected from available sources.");
        }

        if (suspectedCauses.Count == 0)
        {
            suspectedCauses.Add("No confirmed fault or threshold breach was observed from current local evidence. Follow the non-destructive checklist below if symptoms persist under load.");
        }

        recommendations.AddRange(BuildTopicGuidanceChecklist(topic.TopicId));

        var answerNotes = new List<string>();
        if (userAnswers is not null)
        {
            foreach (var kv in userAnswers)
            {
                if (!string.IsNullOrWhiteSpace(kv.Value))
                {
                    answerNotes.Add($"User context ({kv.Key}): {_redactor.RedactPersonalPaths(kv.Value.Trim())}");
                }
            }
        }

        var liveCheckSources = new List<string>
        {
            $"Hardware Provider: {hwSnapshot?.ProviderName ?? "Not attached"} ({hwSnapshot?.Readings.Count(r => r.Quality == SensorQuality.Valid) ?? 0} valid sensors)",
            $"Bounded Live Telemetry Window: {liveWindow.Count} sample(s)",
            $"OS Fixed Storage Volumes: {volumes.Count} volume(s) inspected",
            $"FPS Provider: {_performanceService.FrameRateStatus.ProviderName} ({_performanceService.FrameRateStatus.State})",
            eventResults.Count > 0
                ? $"Windows Event Log: {string.Join(", ", eventResults.Select(r => $"{r.Channel} ({(r.AccessPermitted ? r.Entries.Count + " matching" : "Restricted")})"))}"
                : "Windows Event Log: Not required for this topic (minimal-evidence scope)",
        };

        var steps = new List<TroubleshootingWizardStepData>
        {
            new(
                StepNumber: 1,
                Title: "Symptom & Context",
                Instruction: $"Confirm the symptom scope for '{topic.Title}'. No system files, drivers, or settings are modified during this wizard.",
                VerifiedObservations: [$"Topic selected: {topic.Title}", $"First check: {topic.FirstCheckGuidance}", .. answerNotes],
                PossibleOrSuspectedCauses: [$"Primary diagnostic focus: {topic.PrimaryCategory}"],
                SafeRecommendations: [.. topic.GuidedQuestions.Select(q => $"Context question: {q}")],
                OptionalProposedActions: [],
                SafetyNotice: UniversalSafetyNotice),
            new(
                StepNumber: 2,
                Title: "Live Evidence Check",
                Instruction: "GamePilot collected only supported read-only local evidence relevant to this topic.",
                VerifiedObservations: liveCheckSources,
                PossibleOrSuspectedCauses: [$"{relatedFindings.Count} deterministic rule finding(s) matched this topic."],
                SafeRecommendations: ["Proceed to Step 3 to inspect verified observations separately from possible or suspected causes."],
                OptionalProposedActions: [],
                SafetyNotice: UniversalSafetyNotice),
            new(
                StepNumber: 3,
                Title: "Observations vs Causes",
                Instruction: "Review direct local measurements separately from possible or suspected causes. GamePilot never diagnoses hardware failure from temperature or utilization alone.",
                VerifiedObservations: observations,
                PossibleOrSuspectedCauses: suspectedCauses,
                SafeRecommendations: ["Proceed to Step 4 to review safe, non-destructive next steps and any optional reversible actions."],
                OptionalProposedActions: [],
                SafetyNotice: UniversalSafetyNotice),
            new(
                StepNumber: 4,
                Title: "Safe Recommendations",
                Instruction: "Follow the evidence-backed checks below. Any optional system change lists exact scope, evidence, and risk and requires your explicit approval.",
                VerifiedObservations: [$"Confirmed modifications made so far: 0 (read-only guided session)"],
                PossibleOrSuspectedCauses: proposedActions.Count > 0
                    ? [$"{proposedActions.Count} optional reversible action(s) available for explicit review."]
                    : ["No system configuration changes are required; follow the safe investigation steps below."],
                SafeRecommendations: recommendations,
                OptionalProposedActions: proposedActions,
                SafetyNotice: UniversalSafetyNotice),
            new(
                StepNumber: 5,
                Title: "Local Summary",
                Instruction: "Your guided troubleshooting summary is ready. Reports stay strictly local with personal file paths redacted unless you export them yourself.",
                VerifiedObservations:
                [
                    $"Topic: {topic.Title}",
                    $"Related deterministic findings: {relatedFindings.Count}",
                    "System modifications applied automatically: 0",
                    "External data uploads: Disabled (strict local-first mode)",
                ],
                PossibleOrSuspectedCauses: suspectedCauses,
                SafeRecommendations: ["Export this redacted JSON summary locally if you want to keep a record or share it manually with support."],
                OptionalProposedActions: [],
                SafetyNotice: UniversalSafetyNotice),
        };

        var summaryObj = new
        {
            schemaVersion = 1,
            product = "T-Rex GamePilot",
            generatedUtc = _clock.UtcNow,
            personalPathsRedacted = true,
            topic = topic.Title,
            topicId = topic.TopicId,
            userContext = answerNotes,
            verifiedObservations = observations,
            possibleOrSuspectedCauses = suspectedCauses,
            safeRecommendations = recommendations,
            relatedFindings,
            systemModificationsApplied = 0,
            safetyNotice = UniversalSafetyNotice,
        };

        var summaryJson = _redactor.RedactPersonalPaths(JsonSerializer.Serialize(summaryObj, JsonOptions));

        return new TroubleshootingSessionPlan(
            Topic: topic,
            GeneratedUtc: _clock.UtcNow,
            Steps: steps,
            RelatedFindings: relatedFindings,
            LocalSummaryJson: summaryJson,
            PersonalPathsRedacted: true);
    }

    public async Task<OperationResult<DiagnosticExportResult>> ExportTroubleshootingSummaryAsync(
        TroubleshootingSessionPlan plan,
        string? destinationFilePath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        _paths.EnsureDirectoriesExist();
        var defaultName = $"gamepilot-troubleshooting-{plan.Topic.TopicId}-{plan.GeneratedUtc:yyyyMMdd-HHmmss}.json";
        var pathRes = ResolveJsonDestinationPath(defaultName, destinationFilePath);
        if (pathRes.IsFailure || string.IsNullOrWhiteSpace(pathRes.Value))
        {
            return OperationResult.Failure<DiagnosticExportResult>(
                pathRes.Error?.Code ?? "TROUBLESHOOT_EXPORT_PATH_INVALID",
                pathRes.Error?.Message ?? "Invalid export path.",
                pathRes.Error?.Detail);
        }

        var targetPath = pathRes.Value;
        var parent = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(plan.LocalSummaryJson);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
            return OperationResult.Success(new DiagnosticExportResult(targetPath, bytes.LongLength, plan.RelatedFindings.Count));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }

            return OperationResult.Failure<DiagnosticExportResult>(
                "TROUBLESHOOT_EXPORT_WRITE_FAILED",
                $"Could not write troubleshooting summary to '{targetPath}'.",
                ex.Message);
        }
    }

    private static List<DiagnosticFinding> FilterFindingsForTopic(
        TroubleshootingTopicDefinition topic,
        IReadOnlyList<DiagnosticFinding> allFindings)
    {
        var secondaryCategories = topic.TopicId switch
        {
            "thermal" => new[] { DiagnosticCategory.CoolingAndFans, DiagnosticCategory.SensorsAndHardware },
            "stutter" => new[] { DiagnosticCategory.Memory, DiagnosticCategory.Storage, DiagnosticCategory.CpuAndGpuUsage },
            "low-fps" => new[] { DiagnosticCategory.Thermal, DiagnosticCategory.CpuAndGpuUsage },
            "game-crashes" => new[] { DiagnosticCategory.WindowsEnvironment, DiagnosticCategory.ApplicationLogs },
            "integration-errors" => new[] { DiagnosticCategory.PerformanceAndFps, DiagnosticCategory.ApplicationLogs },
            _ => Array.Empty<DiagnosticCategory>(),
        };

        var matched = new List<DiagnosticFinding>();
        for (var i = 0; i < allFindings.Count; i++)
        {
            var f = allFindings[i];
            if (f.Category == topic.PrimaryCategory || secondaryCategories.Contains(f.Category))
            {
                matched.Add(f);
            }
        }

        return matched;
    }

    private static IReadOnlyList<string> BuildTopicGuidanceChecklist(string topicId) => topicId switch
    {
        "thermal" =>
        [
            "Verify intake/exhaust vents are unobstructed and dust filters are clean.",
            "Compare temperatures under sustained load vs idle before suspecting thermal paste degradation.",
            "Confirm Windows power mode and OEM BIOS fan profile match your cooling environment.",
        ],
        "high-cpu" or "high-gpu" =>
        [
            "Inspect Task Manager (CPU / GPU engine columns) to identify active updaters, browsers, or encoders.",
            "Verify official GPU drivers from Intel, NVIDIA, or AMD rather than third-party driver updater tools.",
        ],
        "low-memory" =>
        [
            "Close unused browser tabs and background Electron apps before launching memory-intensive titles.",
            "Check Windows Task Manager > Performance > Memory for committed memory and pagefile pressure.",
        ],
        "low-storage" =>
        [
            "Use Windows Settings > System > Storage (Storage Sense) to safely remove temporary files.",
            "Preserve at least 10–15% free space on SSDs used for Windows and shader caches.",
        ],
        "fan-cooling" =>
        [
            "Distinguish unavailable tachometer sensors in standard-user mode from a physically stalled fan.",
            "Check UEFI/BIOS hardware monitor or vendor fan utility if direct fan-curve tuning is required.",
        ],
        "game-crashes" =>
        [
            "Verify game files through the official Steam, Epic Games, or GOG launcher.",
            "Disable third-party GPU/CPU overclocks and confirm official WHQL GPU drivers.",
        ],
        "stutter" or "low-fps" =>
        [
            "Confirm AC power is connected on laptops and inspect active Windows power plan.",
            "Install Intel PresentMon (MIT) separately if you want verified frame-time and 1% Low telemetry.",
        ],
        "rgb-sync" =>
        [
            "Close conflicting vendor lighting services (iCUE, Armoury Crate, Synapse) if they lock device access.",
            "Verify OpenRGB SDK server status in Integrations (Phase 11).",
        ],
        "missing-sensors" =>
        [
            "Inspect Hardware > Sensor Compatibility to see exact Available, Unavailable, and Unsupported reasons.",
            "Standard-user mode intentionally avoids silent elevation or installing unapproved kernel drivers.",
        ],
        "integration-errors" =>
        [
            "Confirm the optional companion app is installed and running locally before retrying connection.",
            "All optional integrations remain isolated so core GamePilot stability is unaffected.",
        ],
        "game-detection" =>
        [
            "Add custom library directories under Game Library > Library Folders or add the game executable manually.",
            "For launcher-stub titles, add the main 3D game executable under Additional Executables for reliable tracking.",
        ],
        _ => ["Review collected local observations and re-run a Full Diagnostic Scan if needed."],
    };

    private OperationResult<string> ResolveJsonDestinationPath(string defaultFileName, string? destinationFilePath)
    {
        if (string.IsNullOrWhiteSpace(destinationFilePath))
        {
            return _paths.ResolveSafeSubPath(_paths.ExportsDirectory, defaultFileName);
        }

        var trimmed = destinationFilePath.Trim();
        if (!trimmed.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Failure<string>("TROUBLESHOOT_EXTENSION_REQUIRED", "Troubleshooting export must use a '.json' file extension.");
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
            return OperationResult.Failure<string>("TROUBLESHOOT_EXPORT_PATH_INVALID", "Destination file path is invalid.", ex.Message);
        }
    }
}
