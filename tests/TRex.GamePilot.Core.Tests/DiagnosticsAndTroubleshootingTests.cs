using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Infrastructure.Diagnostics;
using TRex.GamePilot.Infrastructure.Performance;
using TRex.GamePilot.Infrastructure.Persistence;
using TRex.GamePilot.Infrastructure.Storage;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class DiagnosticsAndTroubleshootingTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "TRexGamePilotPhase10Tests",
        Guid.NewGuid().ToString("N"));

    private sealed class FakeClock(DateTimeOffset now) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private sealed class FakeEventLogReader : IWindowsEventLogReader
    {
        public Func<string, CancellationToken, Task<WindowsEventLogQueryResult>>? Handler { get; set; }

        public Task<WindowsEventLogQueryResult> QueryRelevantEventsAsync(
            string channelName,
            IReadOnlyCollection<int> eventIds,
            TimeSpan lookback,
            int maxEntries,
            CancellationToken cancellationToken = default)
        {
            if (Handler is not null)
            {
                return Handler(channelName, cancellationToken);
            }

            return Task.FromResult(new WindowsEventLogQueryResult(channelName, true, [], "Fake OK"));
        }
    }

    private sealed class FakeStorageProvider(IReadOnlyList<StorageVolumeInfo> volumes) : IStorageVolumeProvider
    {
        public IReadOnlyList<StorageVolumeInfo> GetFixedVolumes() => volumes;
    }

    [Fact]
    public void RuleEngine_ThermalBoundaries_PreventsSingleSpikeFalsePositives_AndNeverDiagnosesHardwareFailure()
    {
        var redactor = new PersonalPathRedactor(@"C:\Users\Tester");
        var engine = new DeterministicDiagnosticRuleEngine(redactor);
        var t0 = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        // False-positive guard: 2 transient spikes >= 90°C (< MinSustainedTrendSamples=3) must NOT trigger warning.
        var transientBundle = CreateBundle(t0, liveWindow:
        [
            Sample(t0, cpuTemp: 95.0),
            Sample(t0.AddSeconds(2), cpuTemp: 72.0),
            Sample(t0.AddSeconds(4), cpuTemp: 93.0),
            Sample(t0.AddSeconds(6), cpuTemp: 70.0),
        ]);
        var transientFindings = engine.Evaluate(transientBundle);
        Assert.DoesNotContain(transientFindings, f => f.RuleId == "DIAG-THERM-001");
        Assert.Contains(transientFindings, f => f.RuleId == "DIAG-THERM-000" && f.Severity == DiagnosticSeverity.Healthy);

        // Boundary guard: 3 samples at 89.9°C (< 90.0°C) must NOT trigger DIAG-THERM-001.
        var justBelowBundle = CreateBundle(t0, liveWindow:
        [
            Sample(t0, cpuTemp: 89.9),
            Sample(t0.AddSeconds(2), cpuTemp: 89.9),
            Sample(t0.AddSeconds(4), cpuTemp: 89.9),
        ]);
        Assert.DoesNotContain(engine.Evaluate(justBelowBundle), f => f.RuleId == "DIAG-THERM-001");

        // Sustained threshold (>= 3 samples at >= 90.0°C): triggers PossibleIssue/SuspectedCause, NOT ConfirmedIssue,
        // and explicitly states heat alone does not confirm hardware failure.
        var sustainedBundle = CreateBundle(t0, liveWindow:
        [
            Sample(t0, cpuTemp: 90.0),
            Sample(t0.AddSeconds(2), cpuTemp: 92.5),
            Sample(t0.AddSeconds(4), cpuTemp: 94.0),
        ], isActiveWorkload: true);
        var sustainedFindings = engine.Evaluate(sustainedBundle);
        var thermFinding = Assert.Single(sustainedFindings, f => f.RuleId == "DIAG-THERM-001");
        Assert.Equal(DiagnosticSeverity.Warning, thermFinding.Severity);
        Assert.Equal(DiagnosticClassification.PossibleIssue, thermFinding.Classification);
        Assert.Contains("does not confirm hardware failure", thermFinding.RecommendedNextInvestigation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RuleEngine_WorkloadAwareLoad_DoesNotFalsePositiveDuringActiveGame_FlagsSustainedIdleLoad()
    {
        var engine = new DeterministicDiagnosticRuleEngine(new PersonalPathRedactor());
        var t0 = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        var highSamples = new List<TelemetrySamplePoint>
        {
            Sample(t0, cpuLoad: 95.0, gpuLoad: 99.0),
            Sample(t0.AddSeconds(2), cpuLoad: 92.0, gpuLoad: 98.0),
            Sample(t0.AddSeconds(4), cpuLoad: 96.0, gpuLoad: 97.0),
        };

        // Active game running: high CPU/GPU usage is expected -> Observation, zero Warning.
        var activeFindings = engine.Evaluate(CreateBundle(t0, liveWindow: highSamples, isActiveWorkload: true));
        Assert.DoesNotContain(activeFindings, f => f.RuleId is "DIAG-LOAD-001" or "DIAG-LOAD-002");
        Assert.Contains(activeFindings, f => f.RuleId == "DIAG-LOAD-000" && f.Severity == DiagnosticSeverity.Information);

        // No active game: sustained >=85% CPU / >=80% GPU triggers PossibleIssue warnings.
        var idleFindings = engine.Evaluate(CreateBundle(t0, liveWindow: highSamples, isActiveWorkload: false));
        Assert.Contains(idleFindings, f => f.RuleId == "DIAG-LOAD-001" && f.Severity == DiagnosticSeverity.Warning && f.Classification == DiagnosticClassification.PossibleIssue);
        Assert.Contains(idleFindings, f => f.RuleId == "DIAG-LOAD-002" && f.Severity == DiagnosticSeverity.Warning && f.Classification == DiagnosticClassification.PossibleIssue);
    }

    [Fact]
    public void RuleEngine_StorageMemoryAndFanBoundaries_RespectExactThresholdsAndMissingSensors()
    {
        var engine = new DeterministicDiagnosticRuleEngine(new PersonalPathRedactor());
        var t0 = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        const long gb = 1024L * 1024L * 1024L;

        // Exact 15.0% free -> Healthy. 14.9% -> Warning. 4.0% & 4 GB -> Critical ConfirmedIssue.
        var healthyDisk = engine.Evaluate(CreateBundle(t0, volumes: [new StorageVolumeInfo(@"C:\", "OS", "NTFS", 100 * gb, 15 * gb)]));
        Assert.Contains(healthyDisk, f => f.RuleId == "DIAG-STOR-000" && f.Severity == DiagnosticSeverity.Healthy);

        var lowDisk = engine.Evaluate(CreateBundle(t0, volumes: [new StorageVolumeInfo(@"C:\", "OS", "NTFS", 100 * gb, (long)(14.9 * gb))]));
        Assert.Contains(lowDisk, f => f.RuleId == "DIAG-STOR-002" && f.Severity == DiagnosticSeverity.Warning);

        var criticalDisk = engine.Evaluate(CreateBundle(t0, volumes: [new StorageVolumeInfo(@"C:\", "OS", "NTFS", 100 * gb, 4 * gb)]));
        Assert.Contains(criticalDisk, f => f.RuleId == "DIAG-STOR-001" && f.Severity == DiagnosticSeverity.Critical && f.Classification == DiagnosticClassification.ConfirmedIssue);

        // Missing fan sensor must NOT report fan failure.
        var missingFan = engine.Evaluate(CreateBundle(t0, liveWindow: [Sample(t0, cpuTemp: 60.0, fanRpm: null)]));
        var fanObs = Assert.Single(missingFan, f => f.RuleId == "DIAG-FAN-001");
        Assert.Equal(DiagnosticSeverity.Information, fanObs.Severity);
        Assert.Equal(DiagnosticClassification.Observation, fanObs.Classification);

        // 0 RPM fan while hot (>= 80°C) triggers PossibleIssue warning (not confirmed hardware failure).
        var zeroFanHot = engine.Evaluate(CreateBundle(t0, liveWindow: [Sample(t0, cpuTemp: 84.0, fanRpm: 0.0)]));
        Assert.Contains(zeroFanHot, f => f.RuleId == "DIAG-FAN-002" && f.Severity == DiagnosticSeverity.Warning && f.Classification == DiagnosticClassification.PossibleIssue);

        // Memory pressure boundaries: 92% sustained -> Warning; 85% -> Information; 70% -> Healthy.
        var memHigh = engine.Evaluate(CreateBundle(t0, liveWindow: [Sample(t0, memLoad: 92.0), Sample(t0.AddSeconds(2), memLoad: 93.0)]));
        Assert.Contains(memHigh, f => f.RuleId == "DIAG-MEM-001" && f.Severity == DiagnosticSeverity.Warning);

        var memElev = engine.Evaluate(CreateBundle(t0, liveWindow: [Sample(t0, memLoad: 86.0)]));
        Assert.Contains(memElev, f => f.RuleId == "DIAG-MEM-002" && f.Severity == DiagnosticSeverity.Information);
    }

    [Fact]
    public void RuleEngine_WindowsEventLogs_SeparatesSuspectedCausesObservationsAndRestrictedAccess()
    {
        var engine = new DeterministicDiagnosticRuleEngine(new PersonalPathRedactor(@"C:\Users\SecretPlayer"));
        var t0 = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        var events = new List<WindowsEventLogQueryResult>
        {
            new("System", true,
            [
                new("System", 4101, "Display", "Warning", t0.AddHours(-1), "Display driver igfxn stopped responding"),
                new("System", 41, "Microsoft-Windows-Kernel-Power", "Critical", t0.AddHours(-2), "Unexpected power loss"),
                new("System", 153, "stornvme", "Warning", t0.AddHours(-3), "IO operation retried"),
            ], "OK"),
            new("Application", false, [], "Access denied under standard-user policy"),
        };

        var findings = engine.Evaluate(CreateBundle(t0, eventLogs: events));
        Assert.Contains(findings, f => f.RuleId == "DIAG-EVT-001" && f.Classification == DiagnosticClassification.SuspectedCause);
        Assert.Contains(findings, f => f.RuleId == "DIAG-EVT-002" && f.Classification == DiagnosticClassification.Observation);
        Assert.Contains(findings, f => f.RuleId == "DIAG-EVT-003" && f.Classification == DiagnosticClassification.PossibleIssue);
        Assert.Contains(findings, f => f.RuleId == "DIAG-EVT-000" && f.Severity == DiagnosticSeverity.Information);
    }

    [Fact]
    public void PathRedactor_RedactsPersonalUserProfilePaths_AndPreservesNeutralSystemPaths()
    {
        var redactor = new PersonalPathRedactor(@"C:\Users\AliceSmith");

        var raw = @"Crash in C:\Users\AliceSmith\AppData\Local\Game\dump.dmp and D:/Users/Bob/Documents/notes.txt using C:\Program Files\Intel\PresentMon\SDK\PresentMonAPI2.dll";
        var redacted = redactor.RedactPersonalPaths(raw);

        Assert.DoesNotContain("AliceSmith", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bob", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[USER_PROFILE]\\AppData\\Local\\Game\\dump.dmp", redacted, StringComparison.Ordinal);
        Assert.Contains("[USER_PROFILE]/Documents/notes.txt", redacted, StringComparison.Ordinal);
        Assert.Contains(@"C:\Program Files\Intel\PresentMon\SDK\PresentMonAPI2.dll", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiagnosticsService_FullScan_CancellationPartialResults_RedactionExportAndDelete()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 23, 15, 0, 0, TimeSpan.Zero));
        var (db, paths, reportRepo, sessionRepo, gameRepo, journalRepo, integrationRepo, settingsStore, perfService) =
            await CreateServiceHarnessAsync(clock);

        using var perfScope = perfService;
        var redactor = new PersonalPathRedactor(@"C:\Users\PrivateUser");
        var ruleEngine = new DeterministicDiagnosticRuleEngine(redactor);

        // Seed a local app log warning containing a personal path to verify log ingestion + redaction.
        Directory.CreateDirectory(paths.LogsDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(paths.LogsDirectory, "gamepilot-20261223.log"),
            "[2026-12-23T14:55:00Z] [Warning] Failed to read C:\\Users\\PrivateUser\\AppData\\Local\\temp.dat\n");

        var eventReader = new FakeEventLogReader
        {
            Handler = (channel, _) => Task.FromResult(new WindowsEventLogQueryResult(
                channel,
                AccessPermitted: true,
                Entries: channel == "System"
                    ? [new("System", 4101, "Display", "Warning", clock.UtcNow.AddMinutes(-10), @"Driver crash near C:\Users\PrivateUser\Games\test.exe")]
                    : [],
                StatusNote: "OK")),
        };

        const long gb = 1024L * 1024L * 1024L;
        var service = new DiagnosticsService(
            ruleEngine,
            eventReader,
            redactor,
            reportRepo,
            sessionRepo,
            gameRepo,
            journalRepo,
            integrationRepo,
            db,
            settingsStore,
            perfService,
            paths,
            clock,
            NullLogger<DiagnosticsService>.Instance,
            storageVolumeProvider: new FakeStorageProvider([new StorageVolumeInfo(@"C:\", "Windows", "NTFS", 500 * gb, 250 * gb)]));

        var progressUpdates = new List<DiagnosticScanProgress>();
        var progress = new Progress<DiagnosticScanProgress>(p => progressUpdates.Add(p));

        var fullScan = await service.RunScanAsync(DiagnosticScanType.Full, progress);
        Assert.True(fullScan.IsSuccess);
        var doc = fullScan.Value!;
        Assert.NotEmpty(doc.Findings);
        Assert.All(doc.Findings, f =>
        {
            Assert.False(string.IsNullOrWhiteSpace(f.RuleId));
            Assert.False(string.IsNullOrWhiteSpace(f.RuleVersion));
            Assert.False(string.IsNullOrWhiteSpace(f.DataSource));
            Assert.False(string.IsNullOrWhiteSpace(f.Evidence));
            Assert.False(string.IsNullOrWhiteSpace(f.RecommendedNextInvestigation));
        });

        // Verify persisted payload redacted personal username.
        var savedReports = await service.GetRecentReportsAsync();
        var persisted = Assert.Single(savedReports);
        Assert.DoesNotContain("PrivateUser", persisted.RedactedPayloadJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[USER_PROFILE]", persisted.RedactedPayloadJson, StringComparison.Ordinal);

        // Verify local JSON export & security guards.
        var traversal = await service.ExportReportAsync(doc, @"..\evil.json");
        Assert.True(traversal.IsFailure);
        Assert.Equal("PATH_TRAVERSAL_BLOCKED", traversal.Error?.Code);

        var badExt = await service.ExportReportAsync(doc, "bad.exe");
        Assert.True(badExt.IsFailure);
        Assert.Equal("DIAG_EXPORT_EXTENSION_REQUIRED", badExt.Error?.Code);

        var exported = await service.ExportReportAsync(doc);
        Assert.True(exported.IsSuccess);
        Assert.True(File.Exists(exported.Value!.FilePath));
        var exportedText = await File.ReadAllTextAsync(exported.Value.FilePath);
        Assert.DoesNotContain("PrivateUser", exportedText, StringComparison.OrdinalIgnoreCase);

        // Verify mid-scan cancellation preserves partial results cleanly!
        using var cts = new CancellationTokenSource();
        eventReader.Handler = (_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new WindowsEventLogQueryResult("System", true, [], "Cancelled"));
        };

        var partialScan = await service.RunScanAsync(DiagnosticScanType.Full, cancellationToken: cts.Token);
        Assert.True(partialScan.IsSuccess);
        Assert.True(partialScan.Value!.IsPartial);
        Assert.Contains(partialScan.Value.Stages, s => s.State == DiagnosticStageState.Cancelled);
        Assert.Equal(2, (await service.GetRecentReportsAsync()).Count);

        // Verify deletion removes report cleanly.
        var del = await service.DeleteReportAsync(doc.ReportId);
        Assert.True(del.IsSuccess && del.Value);
        Assert.Single(await service.GetRecentReportsAsync());
    }

    [Fact]
    public async Task TroubleshootingService_CoversAll13RequiredTopics_SeparatesEvidenceAndExportsRedactedSummary()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 23, 16, 0, 0, TimeSpan.Zero));
        var (db, paths, _, sessionRepo, gameRepo, journalRepo, integrationRepo, settingsStore, perfService) =
            await CreateServiceHarnessAsync(clock);
        using var perfScope = perfService;

        var redactor = new PersonalPathRedactor(@"C:\Users\HiddenName");
        var ruleEngine = new DeterministicDiagnosticRuleEngine(redactor);
        var service = new TroubleshootingService(
            ruleEngine,
            new FakeEventLogReader(),
            redactor,
            sessionRepo,
            gameRepo,
            journalRepo,
            integrationRepo,
            db,
            settingsStore,
            perfService,
            paths,
            clock);

        var topics = service.GetTopics();
        Assert.Equal(13, topics.Count);

        string[] requiredIds =
        [
            "thermal", "high-cpu", "high-gpu", "low-memory", "low-storage",
            "fan-cooling", "game-crashes", "stutter", "low-fps", "rgb-sync",
            "missing-sensors", "integration-errors", "game-detection",
        ];
        foreach (var id in requiredIds)
        {
            Assert.Contains(topics, t => string.Equals(t.TopicId, id, StringComparison.Ordinal));
        }

        var plan = await service.BuildGuidedSessionAsync(
            "game-crashes",
            new Dictionary<string, string> { ["Q1"] = @"Crashed reading C:\Users\HiddenName\Documents\save.dat" });

        Assert.Equal(5, plan.Steps.Count);
        Assert.True(plan.PersonalPathsRedacted);
        Assert.DoesNotContain("HiddenName", plan.LocalSummaryJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[USER_PROFILE]", plan.LocalSummaryJson, StringComparison.Ordinal);
        Assert.Contains("\"systemModificationsApplied\": 0", plan.LocalSummaryJson, StringComparison.Ordinal);

        var export = await service.ExportTroubleshootingSummaryAsync(plan);
        Assert.True(export.IsSuccess);
        Assert.True(File.Exists(export.Value!.FilePath));

        var badPath = await service.ExportTroubleshootingSummaryAsync(plan, @"..\escape.json");
        Assert.True(badPath.IsFailure);
    }

    [Fact]
    public async Task WindowsEventLogReader_BlocksDisallowedChannels_AndBuildsSafeNumericXPathQuery()
    {
        var reader = new WindowsEventLogReader(new PersonalPathRedactor());
        var denied = await reader.QueryRelevantEventsAsync("Security", [4624], TimeSpan.FromDays(1), 5);
        Assert.False(denied.AccessPermitted);
        Assert.Empty(denied.Entries);

        var xpath = WindowsEventLogReader.BuildSafeXPathQuery([4101, 41, 6008], 604800000);
        Assert.Equal("*[System[(EventID=4101 or EventID=41 or EventID=6008) and TimeCreated[timediff(@SystemTime) <= 604800000]]]", xpath);
    }

    private async Task<(
        SqliteDatabaseService Db,
        WindowsAppPaths Paths,
        SqliteDiagnosticReportRepository ReportRepo,
        SqliteGamingSessionRepository SessionRepo,
        SqliteGameRepository GameRepo,
        SqliteProfileActionJournalRepository JournalRepo,
        SqliteIntegrationPreferenceRepository IntegrationRepo,
        SqliteSettingsStore SettingsStore,
        PerformanceSessionService PerfService)> CreateServiceHarnessAsync(ISystemClock clock)
    {
        var paths = new WindowsAppPaths(_tempRoot);
        var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        Assert.True((await db.InitializeAsync()).IsSuccess);

        var reportRepo = new SqliteDiagnosticReportRepository(db);
        var sessionRepo = new SqliteGamingSessionRepository(db);
        var gameRepo = new SqliteGameRepository(db);
        var profileRepo = new SqliteProfileRepository(db);
        var journalRepo = new SqliteProfileActionJournalRepository(db);
        var integrationRepo = new SqliteIntegrationPreferenceRepository(db);
        var settingsStore = new SqliteSettingsStore(db, clock, NullLogger<SqliteSettingsStore>.Instance);
        var perfService = new PerformanceSessionService(
            sessionRepo,
            gameRepo,
            profileRepo,
            settingsStore,
            new PresentMonFrameRateProvider([], _ => false, () => false),
            new TelemetryCsvExporter(paths),
            clock,
            NullLogger<PerformanceSessionService>.Instance);

        return (db, paths, reportRepo, sessionRepo, gameRepo, journalRepo, integrationRepo, settingsStore, perfService);
    }

    private static DiagnosticEvidenceBundle CreateBundle(
        DateTimeOffset ts,
        IReadOnlyList<TelemetrySamplePoint>? liveWindow = null,
        IReadOnlyList<StorageVolumeInfo>? volumes = null,
        IReadOnlyList<WindowsEventLogQueryResult>? eventLogs = null,
        bool monitoringEnabled = true,
        bool isActiveWorkload = false) => new(
            CapturedUtc: ts,
            ScanType: DiagnosticScanType.Full,
            HardwareSnapshot: new HardwarePollSnapshot(
                ts,
                "TestProvider",
                ProviderConnectionState.Connected,
                [new("cpu0", null, "Test CPU", HardwareCategory.Processor, "TestProvider", true, ts)],
                [new("cpu-load", "cpu0", "Test CPU", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, 25.0, "%", ts, "TestProvider", SensorQuality.Valid)]),
            LiveTelemetryWindow: liveWindow ?? [],
            StorageVolumes: volumes ?? [],
            RecentSessions: [],
            Games: [],
            UnfinishedJournalEntries: [],
            FrameRateStatus: null,
            IntegrationPreferences: [],
            EventLogResults: eventLogs ?? [],
            AppLogIssues: [],
            DatabaseHealth: new DatabaseHealthSnapshot(DatabaseState.Ready, 4, "gamepilot.db", 136_000, "Ready"),
            MonitoringEnabled: monitoringEnabled,
            IsActiveWorkloadObserved: isActiveWorkload);

    private static TelemetrySamplePoint Sample(
        DateTimeOffset ts,
        double? cpuLoad = 20.0,
        double? gpuLoad = 15.0,
        double? memLoad = 45.0,
        double? cpuTemp = null,
        double? gpuTemp = null,
        double? fanRpm = null) => new(
            TimestampUtc: ts,
            CpuLoadPercent: cpuLoad,
            GpuLoadPercent: gpuLoad,
            MemoryUsedGb: 12.0,
            MemoryLoadPercent: memLoad,
            GpuVramUsedMb: 512.0,
            CpuTempCelsius: cpuTemp,
            GpuTempCelsius: gpuTemp,
            FanRpm: fanRpm,
            NetworkDownloadMbps: 0.5,
            Fps: null,
            FrameTimeMs: null);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
