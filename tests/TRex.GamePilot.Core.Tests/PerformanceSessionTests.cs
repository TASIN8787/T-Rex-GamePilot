using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Infrastructure.Performance;
using TRex.GamePilot.Infrastructure.Persistence;
using TRex.GamePilot.Infrastructure.Storage;
using Xunit;
using Xunit.Abstractions;

namespace TRex.GamePilot.Core.Tests;

public sealed class PerformanceSessionTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "TRexGamePilotPhase09Tests",
        Guid.NewGuid().ToString("N"));

    private sealed class FakeClock(DateTimeOffset now) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private sealed class FakeConnectedFrameRateProvider : IFrameRateProvider
    {
        public Func<int, FrameRateSample?>? SampleFactory { get; set; }

        public FrameRateProviderStatus InspectStatus() => new(
            ProviderName: "Verified Test PresentMon",
            LicenseIdentifier: "MIT",
            State: ProviderConnectionState.Connected,
            IsAvailable: true,
            DetectedPath: @"C:\Program Files\Intel\PresentMon\SDK\PresentMonAPI2Loader.dll",
            StatusMessage: "Test FPS provider connected.");

        public FrameRateSample? TryReadSample(int targetProcessId) => SampleFactory?.Invoke(targetProcessId);
    }

    private sealed class CountingSessionRepository(IGamingSessionRepository inner) : IGamingSessionRepository
    {
        public int AppendBatchCallCount { get; private set; }

        public Task<IReadOnlyList<PersistedGamingSessionRecord>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default) =>
            inner.GetRecentAsync(limit, cancellationToken);

        public Task<PersistedGamingSessionRecord?> GetByIdAsync(string sessionId, CancellationToken cancellationToken = default) =>
            inner.GetByIdAsync(sessionId, cancellationToken);

        public Task<IReadOnlyList<PersistedGamingSessionRecord>> GetOpenSessionsAsync(CancellationToken cancellationToken = default) =>
            inner.GetOpenSessionsAsync(cancellationToken);

        public Task<OperationResult<PersistedGamingSessionRecord>> UpsertSessionAsync(PersistedGamingSessionRecord session, CancellationToken cancellationToken = default) =>
            inner.UpsertSessionAsync(session, cancellationToken);

        public Task<OperationResult<int>> AppendSnapshotsBatchAsync(string sessionId, IReadOnlyList<PersistedPerformanceSnapshotRecord> snapshots, CancellationToken cancellationToken = default)
        {
            AppendBatchCallCount++;
            return inner.AppendSnapshotsBatchAsync(sessionId, snapshots, cancellationToken);
        }

        public Task<IReadOnlyList<PersistedPerformanceSnapshotRecord>> GetSnapshotsForSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
            inner.GetSnapshotsForSessionAsync(sessionId, cancellationToken);

        public Task<OperationResult<bool>> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
            inner.DeleteSessionAsync(sessionId, cancellationToken);
    }

    [Fact]
    public async Task TwoHourSimulatedSession_ProvesBoundedMemoryAndReasonableSqliteGrowth()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 18, 0, 0, TimeSpan.Zero));
        var (db, paths, sessionsRepo, gamesRepo, profilesRepo, settingsStore) = await CreateTestHarnessAsync(clock);
        var countingRepo = new CountingSessionRepository(sessionsRepo);

        var fpsIndex = 0;
        var fpsProvider = new FakeConnectedFrameRateProvider
        {
            SampleFactory = pid =>
            {
                // 98% of frames ~120 FPS, 2% dip to 80 FPS so 1% low is clearly ~80 FPS.
                var fps = (fpsIndex++ % 50 == 0) ? 80.0 : 120.0;
                return new FrameRateSample(clock.UtcNow, pid, fps, null, 1000.0 / fps, "Verified Test PresentMon");
            },
        };

        var exporter = new TelemetryCsvExporter(paths);
        using var service = new PerformanceSessionService(
            countingRepo,
            gamesRepo,
            profilesRepo,
            settingsStore,
            fpsProvider,
            exporter,
            clock,
            NullLogger<PerformanceSessionService>.Instance,
            liveBufferCapacity: 450,
            batchFlushThreshold: 25);

        await settingsStore.SaveAsync(new AppOptions { SessionSnapshotIntervalSeconds = 5 });

        var start = await service.StartManualSessionAsync("Two-Hour Endurance Run");
        Assert.True(start.IsSuccess);
        var sessionId = start.Value!.SessionId;

        // Simulate 2 full hours (7,200 seconds) at 2.0s hardware polling cadence = 3,600 live ticks.
        var startTime = clock.UtcNow;
        for (var tick = 0; tick < 3600; tick++)
        {
            clock.UtcNow = startTime.AddSeconds(tick * 2);
            var cpu = 40.0 + (tick % 20); // 40..59%
            var gpu = 70.0 + (tick % 15); // 70..84%
            var temp = 60.0 + (tick % 18); // max 77°C
            service.RecordLiveSnapshot(CreateHardwarePollSnapshot(clock.UtcNow, cpu, gpu, memUsedGb: 14.2, cpuTemp: temp, gpuTemp: temp - 2.0));
        }

        // Verify live ring buffer stayed strictly bounded at 450 samples despite 3,600 live ticks.
        var fullWindow = service.GetLiveWindowSamples(PerformanceTimeWindow.CurrentSession);
        Assert.Equal(450, fullWindow.Count);
        Assert.Equal(450, service.LiveBufferCapacity);

        var window30s = service.GetLiveWindowSamples(PerformanceTimeWindow.Seconds30);
        Assert.InRange(window30s.Count, 15, 16);

        clock.UtcNow = startTime.AddHours(2);
        var stopped = await service.StopActiveSessionAsync("ManualStop");
        Assert.True(stopped.IsSuccess);
        Assert.NotNull(stopped.Value);

        var persistedSession = stopped.Value!;
        var persistedSnapshots = await service.GetSessionSnapshotsAsync(sessionId);

        // At 2.0s poll ticks with >=5s interval, snapshots record every 6.0s -> 1,200 rows (NOT 3,600 per-tick writes).
        Assert.Equal(1200, persistedSnapshots.Count);
        Assert.True(countingRepo.AppendBatchCallCount < 150, $"Expected batched writes (<150 transactions), got {countingRepo.AppendBatchCallCount}.");

        // Verify summary accuracy over the 2-hour run.
        Assert.NotNull(persistedSession.AvgCpuPercent);
        Assert.InRange(persistedSession.AvgCpuPercent!.Value, 48.0, 51.0);
        Assert.NotNull(persistedSession.AvgGpuPercent);
        Assert.InRange(persistedSession.AvgGpuPercent!.Value, 76.0, 78.5);
        Assert.Equal(77.0, persistedSession.MaxTempCelsius);
        Assert.NotNull(persistedSession.AvgFps);
        Assert.InRange(persistedSession.AvgFps!.Value, 118.0, 120.5);
        Assert.NotNull(persistedSession.OnePercentLowFps);
        Assert.InRange(persistedSession.OnePercentLowFps!.Value, 79.0, 81.0);

        // Verify SQLite storage growth stays very reasonable (< 512 KB for a full 2-hour session).
        var health = await db.GetHealthAsync();
        Assert.True(health.IsSuccess);
        output.WriteLine($"Two-hour simulated session result: liveTicks=3600, ringBuffer={fullWindow.Count}/{service.LiveBufferCapacity}, persistedSnapshots={persistedSnapshots.Count}, batchTransactions={countingRepo.AppendBatchCallCount}, compactedSqliteBytes={health.Value!.SizeBytes}");
        Assert.True(health.Value.SizeBytes < 512 * 1024, $"Expected SQLite DB < 512 KB after 2-hour session, got {health.Value.SizeBytes} bytes.");
    }

    [Fact]
    public void BoundedRingBuffer_EnforcesFixedCapacityAndChronologicalOrdering()
    {
        var buffer = new BoundedTelemetryRingBuffer(capacity: 50);
        var t0 = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        for (var i = 0; i < 120; i++)
        {
            buffer.Add(new TelemetrySamplePoint(
                t0.AddSeconds(i * 2),
                CpuLoadPercent: i,
                GpuLoadPercent: null,
                MemoryUsedGb: null,
                MemoryLoadPercent: null,
                GpuVramUsedMb: null,
                CpuTempCelsius: null,
                GpuTempCelsius: null,
                FanRpm: null,
                NetworkDownloadMbps: null,
                Fps: null,
                FrameTimeMs: null));
        }

        Assert.Equal(50, buffer.Count);
        var snap = buffer.GetSnapshot();
        Assert.Equal(50, snap.Count);
        Assert.Equal(70.0, snap[0].CpuLoadPercent);
        Assert.Equal(119.0, snap[^1].CpuLoadPercent);

        var recent = buffer.GetWindow(t0.AddSeconds(110 * 2));
        Assert.Equal(10, recent.Count);
        Assert.Equal(110.0, recent[0].CpuLoadPercent);
    }

    [Fact]
    public async Task PresentMonProvider_NeverFabricatesFpsWhenAbsentOrDisconnected()
    {
        var notInstalled = new PresentMonFrameRateProvider(
            [@"C:\NonExistent\PresentMonAPI2Loader.dll"],
            _ => false,
            () => false);
        var s1 = notInstalled.InspectStatus();
        Assert.Equal(ProviderConnectionState.NotInstalled, s1.State);
        Assert.False(s1.IsAvailable);
        Assert.Equal("MIT", s1.LicenseIdentifier);
        Assert.Null(notInstalled.TryReadSample(1234));

        var dllOnly = new PresentMonFrameRateProvider(
            [@"C:\Program Files\Intel\PresentMon\SDK\PresentMonAPI2Loader.dll"],
            _ => true,
            () => false);
        var s2 = dllOnly.InspectStatus();
        Assert.Equal(ProviderConnectionState.Disconnected, s2.State);
        Assert.False(s2.IsAvailable);
        Assert.NotNull(s2.DetectedPath);
        Assert.Null(dllOnly.TryReadSample(1234));

        // Verify a session recorded with PresentMon unavailable records null FPS/1% low (never 0).
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 14, 0, 0, TimeSpan.Zero));
        var (_, paths, sessionsRepo, gamesRepo, profilesRepo, settingsStore) = await CreateTestHarnessAsync(clock);
        var exporter = new TelemetryCsvExporter(paths);

        using var service = new PerformanceSessionService(
            sessionsRepo,
            gamesRepo,
            profilesRepo,
            settingsStore,
            notInstalled,
            exporter,
            clock,
            NullLogger<PerformanceSessionService>.Instance);

        var started = await service.StartManualSessionAsync("No FPS Provider Session");
        Assert.True(started.IsSuccess);

        service.RecordLiveSnapshot(CreateHardwarePollSnapshot(clock.UtcNow, cpu: 33.5, gpu: 44.0, memUsedGb: 10.5, cpuTemp: null, gpuTemp: null));
        clock.UtcNow = clock.UtcNow.AddSeconds(10);
        service.RecordLiveSnapshot(CreateHardwarePollSnapshot(clock.UtcNow, cpu: 37.5, gpu: 48.0, memUsedGb: 10.8, cpuTemp: null, gpuTemp: null));

        var stopped = await service.StopActiveSessionAsync("ManualStop");
        Assert.True(stopped.IsSuccess);
        Assert.Null(stopped.Value!.AvgFps);
        Assert.Null(stopped.Value.OnePercentLowFps);
        Assert.Null(stopped.Value.MaxTempCelsius);
        Assert.Null(stopped.Value.MetricsProvider);
        Assert.Equal(35.5, stopped.Value.AvgCpuPercent);
    }

    [Fact]
    public async Task GameLifecycle_HandlesAutoStart_DuplicateEvents_ProcessHandoff_AmbiguousMatch_AndExit()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 20, 0, 0, TimeSpan.Zero));
        var (_, paths, sessionsRepo, gamesRepo, profilesRepo, settingsStore) = await CreateTestHarnessAsync(clock);

        var profile = new PersistedProfileRecord(
            Id: "prof-auto",
            Name: "Auto Record Profile",
            Summary: "Auto records verified launches",
            SamplingPreset: MonitoringPreset.LowResource,
            IsDefault: false,
            AutoRecordSession: true,
            TargetPowerPlanGuid: null,
            PowerPlanApproved: false,
            CreatedUtc: clock.UtcNow,
            UpdatedUtc: clock.UtcNow);
        await profilesRepo.UpsertAsync(profile);

        var game = new PersistedGameRecord(
            Id: "game-cyber",
            Title: "Test Space RPG",
            Launcher: "Steam",
            ExecutablePath: @"C:\Games\SpaceRPG\Launcher.exe",
            InstallDirectory: @"C:\Games\SpaceRPG",
            DetectionSource: "Steam",
            DetectionConfidence: "High",
            AssignedProfileId: profile.Id,
            IsIgnored: false,
            LastPlayedUtc: null,
            TotalPlaytimeMinutes: 10,
            UpdatedUtc: clock.UtcNow);
        await gamesRepo.UpsertAsync(game);

        var absentFps = new PresentMonFrameRateProvider([], _ => false, () => false);
        using var service = new PerformanceSessionService(
            sessionsRepo,
            gamesRepo,
            profilesRepo,
            settingsStore,
            absentFps,
            new TelemetryCsvExporter(paths),
            clock,
            NullLogger<PerformanceSessionService>.Instance);

        // Ambiguous process event must be ignored.
        await service.HandleActiveGameChangedAsync(new ActiveGameSessionState(
            game.Id, game.Title, 999, "Launcher.exe", game.ExecutablePath,
            GameDetectionConfidence.Low, IsAmbiguous: true, [game.Id, "other-game"], clock.UtcNow));
        Assert.Null(service.ActiveSession);

        // Verified launcher process starts session automatically via assigned profile opt-in.
        await service.HandleActiveGameChangedAsync(new ActiveGameSessionState(
            game.Id, game.Title, 1001, "Launcher.exe", game.ExecutablePath,
            GameDetectionConfidence.High, IsAmbiguous: false, [game.Id], clock.UtcNow));
        Assert.NotNull(service.ActiveSession);
        var originalSessionId = service.ActiveSession!.SessionId;
        Assert.Equal(1001, service.ActiveSession.TargetProcessId);

        // Duplicate event for same PID is idempotent.
        await service.HandleActiveGameChangedAsync(new ActiveGameSessionState(
            game.Id, game.Title, 1001, "Launcher.exe", game.ExecutablePath,
            GameDetectionConfidence.High, IsAmbiguous: false, [game.Id], clock.UtcNow));
        Assert.Equal(originalSessionId, service.ActiveSession!.SessionId);

        // Multi-executable launcher -> game engine handoff (PID 1001 -> PID 2002) continues SAME session!
        clock.UtcNow = clock.UtcNow.AddMinutes(5);
        await service.HandleActiveGameChangedAsync(new ActiveGameSessionState(
            game.Id, game.Title, 2002, "SpaceRPG-Win64.exe", @"C:\Games\SpaceRPG\Binaries\SpaceRPG-Win64.exe",
            GameDetectionConfidence.High, IsAmbiguous: false, [game.Id], clock.UtcNow));
        Assert.Equal(originalSessionId, service.ActiveSession!.SessionId);
        Assert.Equal(2002, service.ActiveSession.TargetProcessId);

        service.RecordLiveSnapshot(CreateHardwarePollSnapshot(clock.UtcNow, cpu: 55.0, gpu: 88.0, memUsedGb: 16.0, cpuTemp: 72.0, gpuTemp: 68.0));

        // Game exit/crash (null) flushes and finalizes the session & updates playtime.
        clock.UtcNow = clock.UtcNow.AddMinutes(25);
        await service.HandleActiveGameChangedAsync(null);

        Assert.Null(service.ActiveSession);
        var allSessions = await service.GetRecentSessionsAsync();
        Assert.Single(allSessions);
        Assert.Equal("GameExited", allSessions[0].ExitReason);
        Assert.NotNull(allSessions[0].EndedUtc);

        var updatedGame = await gamesRepo.GetByIdAsync(game.Id);
        Assert.NotNull(updatedGame);
        Assert.Equal(40, updatedGame!.TotalPlaytimeMinutes); // 10 initial + 30 session minutes
    }

    [Fact]
    public async Task AppRestart_RecoversOrphanedSessionAndPreservesManualSessionAcrossNullProcessEvents()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 21, 0, 0, TimeSpan.Zero));
        var (_, paths, sessionsRepo, gamesRepo, profilesRepo, settingsStore) = await CreateTestHarnessAsync(clock);
        var absentFps = new PresentMonFrameRateProvider([], _ => false, () => false);

        // Seed an orphaned session left behind by an abrupt crash/power loss (EndedUtc == null).
        var orphan = new PersistedGamingSessionRecord(
            Id: "orphan-session-1",
            GameId: null,
            GameTitle: "Interrupted Game",
            ProfileId: null,
            StartedUtc: clock.UtcNow.AddMinutes(-20),
            EndedUtc: null,
            ExitReason: "Recording",
            AvgCpuPercent: null,
            AvgGpuPercent: null,
            MaxTempCelsius: null,
            AvgFps: null,
            OnePercentLowFps: null,
            MetricsProvider: null);
        await sessionsRepo.UpsertSessionAsync(orphan);
        await sessionsRepo.AppendSnapshotsBatchAsync(orphan.Id,
        [
            new(0, orphan.Id, clock.UtcNow.AddMinutes(-15), 40.0, 60.0, 12.0, 65.0, 62.0, null),
            new(0, orphan.Id, clock.UtcNow.AddMinutes(-10), 50.0, 70.0, 12.5, 71.0, 66.0, null),
        ]);

        using var service = new PerformanceSessionService(
            sessionsRepo,
            gamesRepo,
            profilesRepo,
            settingsStore,
            absentFps,
            new TelemetryCsvExporter(paths),
            clock,
            NullLogger<PerformanceSessionService>.Instance);

        var recoveredCount = await service.CloseOrphanedSessionsOnStartupAsync();
        Assert.Equal(1, recoveredCount);

        var recent = await service.GetRecentSessionsAsync();
        var recovered = Assert.Single(recent);
        Assert.Equal("InterruptedByAppRestart", recovered.ExitReason);
        Assert.Equal(clock.UtcNow.AddMinutes(-10), recovered.EndedUtc);
        Assert.Equal(45.0, recovered.AvgCpuPercent);
        Assert.Equal(65.0, recovered.AvgGpuPercent);
        Assert.Equal(71.0, recovered.MaxTempCelsius);

        // Manual session must NOT be terminated by unrelated process-monitor null events.
        var manual = await service.StartManualSessionAsync("Manual Benchmark");
        Assert.True(manual.IsSuccess);
        await service.HandleActiveGameChangedAsync(null);
        Assert.NotNull(service.ActiveSession);

        // Deleting an actively recording session must be blocked cleanly.
        var blockedDelete = await service.DeleteSessionAsync(manual.Value!.SessionId);
        Assert.True(blockedDelete.IsFailure);
        Assert.Equal("SESSION_ACTIVE_DELETE_BLOCKED", blockedDelete.Error?.Code);

        await service.StopActiveSessionAsync("ManualStop");
        Assert.Null(service.ActiveSession);
    }

    [Fact]
    public async Task CsvExport_IncludesSchemaMetadataUnitsTimestampsUnavailableTokensAndSecurityGuards()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 22, 0, 0, TimeSpan.Zero));
        var (_, paths, _, _, _, _) = await CreateTestHarnessAsync(clock);
        var exporter = new TelemetryCsvExporter(paths);

        var session = new PersistedGamingSessionRecord(
            Id: "sess-csv-1",
            GameId: null,
            GameTitle: "=SUM(1,2) Malicious Title",
            ProfileId: null,
            StartedUtc: clock.UtcNow,
            EndedUtc: clock.UtcNow.AddSeconds(30),
            ExitReason: "ManualStop",
            AvgCpuPercent: 42.5,
            AvgGpuPercent: 61.25,
            MaxTempCelsius: null,
            AvgFps: null,
            OnePercentLowFps: null,
            MetricsProvider: null);

        var snapshots = new List<PersistedPerformanceSnapshotRecord>
        {
            new(1, session.Id, clock.UtcNow, 40.0, 60.0, 11.4, null, null, null),
            new(2, session.Id, clock.UtcNow.AddSeconds(15), 45.0, 62.5, 11.8, null, null, null),
        };

        var csv = exporter.BuildSessionCsv(session, snapshots);

        Assert.Contains("# schema_version=1", csv, StringComparison.Ordinal);
        Assert.Contains("# missing_value_token=UNAVAILABLE", csv, StringComparison.Ordinal);
        Assert.Contains("# game_title='=SUM(1,2) Malicious Title", csv, StringComparison.Ordinal);
        Assert.Contains("timestamp_utc,elapsed_seconds,cpu_load_percent,gpu_load_percent,memory_used_gb,cpu_temp_celsius,gpu_temp_celsius,fps", csv, StringComparison.Ordinal);
        Assert.Contains("2026-06-01T22:00:00.0000000+00:00,0.0,40,60,11.4,UNAVAILABLE,UNAVAILABLE,UNAVAILABLE", csv, StringComparison.Ordinal);
        Assert.Contains("2026-06-01T22:00:15.0000000+00:00,15.0,45,62.5,11.8,UNAVAILABLE,UNAVAILABLE,UNAVAILABLE", csv, StringComparison.Ordinal);

        // Verify path traversal and non-.csv extension are rejected.
        var traversalResult = await exporter.ExportSessionAsync(session, snapshots, @"..\escape.csv");
        Assert.True(traversalResult.IsFailure);
        Assert.Equal("PATH_TRAVERSAL_BLOCKED", traversalResult.Error?.Code);

        var badExtResult = await exporter.ExportSessionAsync(session, snapshots, "bad-export.exe");
        Assert.True(badExtResult.IsFailure);
        Assert.Equal("CSV_EXTENSION_REQUIRED", badExtResult.Error?.Code);

        // Verify managed export writes cleanly into ExportsDirectory.
        var okExport = await exporter.ExportSessionAsync(session, snapshots, destinationFilePath: null);
        Assert.True(okExport.IsSuccess);
        Assert.True(File.Exists(okExport.Value!.FilePath));
        Assert.Equal(2, okExport.Value.RowCount);
        Assert.True(okExport.Value.SizeBytes > 100);
    }

    [Fact]
    public async Task CompareSessions_ComputesHonestNullableDeltasAndNonCausationDisclaimer()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 23, 0, 0, TimeSpan.Zero));
        var (_, paths, sessionsRepo, gamesRepo, profilesRepo, settingsStore) = await CreateTestHarnessAsync(clock);

        var sessionA = new PersistedGamingSessionRecord(
            "sess-a", null, "Arena Shooter", null,
            clock.UtcNow.AddHours(-2), clock.UtcNow.AddHours(-1), "GameExited",
            AvgCpuPercent: 50.0, AvgGpuPercent: 80.0, MaxTempCelsius: 74.0, AvgFps: null, OnePercentLowFps: null, MetricsProvider: null);

        var sessionB = new PersistedGamingSessionRecord(
            "sess-b", null, "Arena Shooter", null,
            clock.UtcNow.AddMinutes(-45), clock.UtcNow.AddMinutes(-15), "GameExited",
            AvgCpuPercent: 56.5, AvgGpuPercent: 75.0, MaxTempCelsius: null, AvgFps: 118.0, OnePercentLowFps: 88.0, MetricsProvider: "PresentMon");

        Assert.True((await sessionsRepo.UpsertSessionAsync(sessionA)).IsSuccess);
        Assert.True((await sessionsRepo.UpsertSessionAsync(sessionB)).IsSuccess);

        var absentFps = new PresentMonFrameRateProvider([], _ => false, () => false);
        using var service = new PerformanceSessionService(
            sessionsRepo,
            gamesRepo,
            profilesRepo,
            settingsStore,
            absentFps,
            new TelemetryCsvExporter(paths),
            clock,
            NullLogger<PerformanceSessionService>.Instance);

        var sameFail = await service.CompareSessionsAsync("sess-a", "sess-a");
        Assert.True(sameFail.IsFailure);

        var reportRes = await service.CompareSessionsAsync("sess-a", "sess-b");
        Assert.True(reportRes.IsSuccess);
        var report = reportRes.Value!;
        Assert.Equal(6.5, report.CpuAvgDelta);
        Assert.Equal(-5.0, report.GpuAvgDelta);
        Assert.Null(report.MaxTempDelta); // Unavailable on session B -> never fabricated!
        Assert.Null(report.AvgFpsDelta);  // Unavailable on session A -> never fabricated!
        Assert.Contains("correlational", report.CorrelationDisclaimer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppOptionsValidation_EnforcesSessionSnapshotIntervalBounds()
    {
        var valid = new AppOptions { SessionSnapshotIntervalSeconds = 10 }.Validate();
        Assert.True(valid.IsSuccess);

        var tooFast = new AppOptions { SessionSnapshotIntervalSeconds = 1 }.Validate();
        Assert.True(tooFast.IsFailure);
        Assert.Equal("CONFIG_INVALID_SESSION_INTERVAL", tooFast.Error?.Code);

        var tooSlow = new AppOptions { SessionSnapshotIntervalSeconds = 120 }.Validate();
        Assert.True(tooSlow.IsFailure);
        Assert.Equal("CONFIG_INVALID_SESSION_INTERVAL", tooSlow.Error?.Code);
    }

    private async Task<(
        SqliteDatabaseService Db,
        WindowsAppPaths Paths,
        SqliteGamingSessionRepository SessionsRepo,
        SqliteGameRepository GamesRepo,
        SqliteProfileRepository ProfilesRepo,
        SqliteSettingsStore SettingsStore)> CreateTestHarnessAsync(ISystemClock clock)
    {
        var paths = new WindowsAppPaths(_tempRoot);
        var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        var init = await db.InitializeAsync();
        Assert.True(init.IsSuccess);

        return (
            db,
            paths,
            new SqliteGamingSessionRepository(db),
            new SqliteGameRepository(db),
            new SqliteProfileRepository(db),
            new SqliteSettingsStore(db, clock, NullLogger<SqliteSettingsStore>.Instance));
    }

    private static HardwarePollSnapshot CreateHardwarePollSnapshot(
        DateTimeOffset ts,
        double? cpu,
        double? gpu,
        double? memUsedGb,
        double? cpuTemp,
        double? gpuTemp)
    {
        var devices = new List<HardwareDeviceInfo>
        {
            new("cpu0", null, "Test CPU", HardwareCategory.Processor, "TestProvider", true, ts),
            new("gpu0", null, "Test GPU", HardwareCategory.Graphics, "TestProvider", true, ts),
            new("mem0", null, "Physical Memory", HardwareCategory.Memory, "TestProvider", true, ts),
        };

        var readings = new List<HardwareSensorReading>();
        if (cpu.HasValue)
        {
            readings.Add(new("cpu-load", "cpu0", "Test CPU", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, cpu, "%", ts, "TestProvider", SensorQuality.Valid));
        }

        if (gpu.HasValue)
        {
            readings.Add(new("gpu-load", "gpu0", "Test GPU", HardwareCategory.Graphics, "GPU Core", HardwareSensorType.Load, gpu, "%", ts, "TestProvider", SensorQuality.Valid));
        }

        if (memUsedGb.HasValue)
        {
            readings.Add(new("mem-used", "mem0", "Physical Memory", HardwareCategory.Memory, "Memory Used", HardwareSensorType.Data, memUsedGb, "GB", ts, "TestProvider", SensorQuality.Valid));
        }

        if (cpuTemp.HasValue)
        {
            readings.Add(new("cpu-temp", "cpu0", "Test CPU", HardwareCategory.Processor, "CPU Package", HardwareSensorType.Temperature, cpuTemp, "°C", ts, "TestProvider", SensorQuality.Valid));
        }

        if (gpuTemp.HasValue)
        {
            readings.Add(new("gpu-temp", "gpu0", "Test GPU", HardwareCategory.Graphics, "GPU Core", HardwareSensorType.Temperature, gpuTemp, "°C", ts, "TestProvider", SensorQuality.Valid));
        }

        return new HardwarePollSnapshot(ts, "TestProvider", ProviderConnectionState.Connected, devices, readings);
    }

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
            // Best-effort cleanup of temp test directory.
        }
    }
}
