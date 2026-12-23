using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Performance;

internal static partial class PerfSessionLog
{
    [LoggerMessage(EventId = 9001, Level = LogLevel.Information, Message = "Started performance session {SessionId} for '{GameTitle}' (manual={IsManual}, pid={Pid}, interval={IntervalSec}s).")]
    public static partial void SessionStarted(ILogger logger, string sessionId, string gameTitle, bool isManual, int pid, int intervalSec);

    [LoggerMessage(EventId = 9002, Level = LogLevel.Information, Message = "Stopped performance session {SessionId} for '{GameTitle}' (reason={ExitReason}, snapshots={SnapshotCount}).")]
    public static partial void SessionStopped(ILogger logger, string sessionId, string gameTitle, string exitReason, int snapshotCount);

    [LoggerMessage(EventId = 9003, Level = LogLevel.Information, Message = "Recovered {Count} orphaned gaming session(s) from a previous interrupted run.")]
    public static partial void OrphanedSessionsRecovered(ILogger logger, int count);

    [LoggerMessage(EventId = 9004, Level = LogLevel.Information, Message = "Session {SessionId} process handoff: PID {OldPid} -> {NewPid} for '{GameTitle}'.")]
    public static partial void SessionProcessHandoff(ILogger logger, string sessionId, int oldPid, int newPid, string gameTitle);

    [LoggerMessage(EventId = 9005, Level = LogLevel.Warning, Message = "Batched snapshot flush failed for session {SessionId}: {Error}")]
    public static partial void SnapshotBatchFlushFailed(ILogger logger, string sessionId, string error);
}

/// <summary>
/// Provider-neutral live telemetry ring buffer and gaming session recording coordinator.
/// Keeps live telemetry strictly bounded in memory and persists only interval snapshots in batches to SQLite WAL.
/// Never fabricates FPS or claims causal performance improvements.
/// </summary>
public sealed class PerformanceSessionService : IPerformanceSessionService, IAsyncDisposable
{
    public const int DefaultLiveBufferCapacity = 450;
    public const int DefaultBatchFlushThreshold = 12;
    public const string DefaultCorrelationDisclaimer =
        "Comparison reports recorded metrics under each session's observed conditions only. " +
        "Differences are correlational and do not prove a causal FPS or thermal improvement from any profile or setting change.";

    private readonly IGamingSessionRepository _sessionRepository;
    private readonly IGameRepository _gameRepository;
    private readonly IProfileRepository _profileRepository;
    private readonly ISettingsStore _settingsStore;
    private readonly IFrameRateProvider _frameRateProvider;
    private readonly ITelemetryCsvExporter _csvExporter;
    private readonly ISystemClock _clock;
    private readonly ILogger<PerformanceSessionService> _logger;
    private readonly BoundedTelemetryRingBuffer _liveBuffer;
    private readonly int _batchFlushThreshold;

    private readonly object _recordingSync = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private RecordingContext? _activeContext;
    private Task? _flushTask;
    private bool _flushScheduled;
    private bool _disposed;
    private int _snapshotIntervalSeconds = 5;

    public PerformanceSessionService(
        IGamingSessionRepository sessionRepository,
        IGameRepository gameRepository,
        IProfileRepository profileRepository,
        ISettingsStore settingsStore,
        IFrameRateProvider frameRateProvider,
        ITelemetryCsvExporter csvExporter,
        ISystemClock clock,
        ILogger<PerformanceSessionService> logger,
        int liveBufferCapacity = DefaultLiveBufferCapacity,
        int batchFlushThreshold = DefaultBatchFlushThreshold)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _gameRepository = gameRepository ?? throw new ArgumentNullException(nameof(gameRepository));
        _profileRepository = profileRepository ?? throw new ArgumentNullException(nameof(profileRepository));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _frameRateProvider = frameRateProvider ?? throw new ArgumentNullException(nameof(frameRateProvider));
        _csvExporter = csvExporter ?? throw new ArgumentNullException(nameof(csvExporter));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _liveBuffer = new BoundedTelemetryRingBuffer(liveBufferCapacity);
        _batchFlushThreshold = Math.Clamp(batchFlushThreshold, 1, 120);
        FrameRateStatus = _frameRateProvider.InspectStatus();
    }

    public int LiveBufferCapacity => _liveBuffer.Capacity;

    public TelemetrySamplePoint? LatestSample => _liveBuffer.Latest;

    public ActiveRecordingSessionState? ActiveSession
    {
        get
        {
            lock (_recordingSync)
            {
                return _activeContext?.ToImmutableState();
            }
        }
    }

    public FrameRateProviderStatus FrameRateStatus { get; private set; }

    public event EventHandler<ActiveRecordingSessionState?>? ActiveSessionChanged;

    public event EventHandler? SessionsChanged;

    public event EventHandler<TelemetrySamplePoint>? LiveSampleRecorded;

    public void RecordLiveSnapshot(HardwarePollSnapshot pollSnapshot)
    {
        ArgumentNullException.ThrowIfNull(pollSnapshot);
        if (_disposed)
        {
            return;
        }

        int targetPid;
        lock (_recordingSync)
        {
            targetPid = _activeContext?.TargetProcessId ?? 0;
        }

        FrameRateSample? fpsSample = null;
        if (targetPid > 0 || FrameRateStatus.IsAvailable)
        {
            fpsSample = _frameRateProvider.TryReadSample(targetPid);
            if (fpsSample is not null &&
                fpsSample.AverageFps is { } avg &&
                (!double.IsFinite(avg) || avg <= 0))
            {
                fpsSample = null;
            }
        }

        var sample = ExtractTelemetrySample(pollSnapshot, fpsSample);
        _liveBuffer.Add(sample);

        var shouldTriggerFlush = false;
        ActiveRecordingSessionState? updatedState = null;

        lock (_recordingSync)
        {
            if (_activeContext is not null)
            {
                var ctx = _activeContext;

                // Track full-resolution running averages, peak temperature, and O(1)-memory FPS percentiles
                // on every live tick while persisting only interval snapshots in batches to SQLite.
                ctx.Accumulate(sample, fpsSample);
                if (fpsSample is not null && !string.IsNullOrWhiteSpace(fpsSample.ProviderName))
                {
                    ctx.MetricsProvider = fpsSample.ProviderName;
                }

                if (ctx.LastSnapshotUtc is null ||
                    (sample.TimestampUtc - ctx.LastSnapshotUtc.Value).TotalSeconds >= ctx.SnapshotIntervalSeconds)
                {
                    ctx.LastSnapshotUtc = sample.TimestampUtc;
                    ctx.PendingSnapshots.Add(new PersistedPerformanceSnapshotRecord(
                        Id: 0,
                        SessionId: ctx.SessionId,
                        TimestampUtc: sample.TimestampUtc,
                        CpuPercent: sample.CpuLoadPercent,
                        GpuPercent: sample.GpuLoadPercent,
                        MemoryUsedGb: sample.MemoryUsedGb,
                        CpuTempCelsius: sample.CpuTempCelsius,
                        GpuTempCelsius: sample.GpuTempCelsius,
                        Fps: sample.Fps));

                    if (ctx.PendingSnapshots.Count >= _batchFlushThreshold && !_flushScheduled)
                    {
                        _flushScheduled = true;
                        shouldTriggerFlush = true;
                    }

                    updatedState = ctx.ToImmutableState();
                }
            }
        }

        LiveSampleRecorded?.Invoke(this, sample);

        if (updatedState is not null)
        {
            ActiveSessionChanged?.Invoke(this, updatedState);
        }

        if (shouldTriggerFlush)
        {
            var flushTask = Task.Run(FlushPendingLoopAsync);
            lock (_recordingSync)
            {
                _flushTask = flushTask;
            }
        }
    }

    public IReadOnlyList<TelemetrySamplePoint> GetLiveWindowSamples(PerformanceTimeWindow window)
    {
        var latest = _liveBuffer.Latest;
        if (latest is null)
        {
            return [];
        }

        var referenceNow = latest.Value.TimestampUtc;

        if (window == PerformanceTimeWindow.CurrentSession)
        {
            DateTimeOffset? startedUtc;
            lock (_recordingSync)
            {
                startedUtc = _activeContext?.StartedUtc;
            }

            return startedUtc.HasValue
                ? _liveBuffer.GetWindow(startedUtc.Value)
                : _liveBuffer.GetSnapshot();
        }

        var span = window switch
        {
            PerformanceTimeWindow.Seconds30 => TimeSpan.FromSeconds(30),
            PerformanceTimeWindow.Minute1 => TimeSpan.FromMinutes(1),
            PerformanceTimeWindow.Minutes5 => TimeSpan.FromMinutes(5),
            PerformanceTimeWindow.Minutes15 => TimeSpan.FromMinutes(15),
            _ => TimeSpan.FromMinutes(5),
        };

        return _liveBuffer.GetWindow(referenceNow - span);
    }

    public async Task<int> CloseOrphanedSessionsOnStartupAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            FrameRateStatus = _frameRateProvider.InspectStatus();
            var options = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            _snapshotIntervalSeconds = Math.Clamp(options.SessionSnapshotIntervalSeconds, 2, 60);

            var openSessions = await _sessionRepository.GetOpenSessionsAsync(cancellationToken).ConfigureAwait(false);
            var recovered = 0;

            foreach (var session in openSessions)
            {
                if (session.EndedUtc.HasValue)
                {
                    continue;
                }

                var snapshots = await _sessionRepository.GetSnapshotsForSessionAsync(session.Id, cancellationToken).ConfigureAwait(false);
                var endedUtc = snapshots.Count > 0 ? snapshots[^1].TimestampUtc : session.StartedUtc;
                var summary = ComputeSummaryFromPersistedSnapshots(snapshots);

                var closed = session with
                {
                    EndedUtc = endedUtc,
                    ExitReason = "InterruptedByAppRestart",
                    AvgCpuPercent = session.AvgCpuPercent ?? summary.AvgCpu,
                    AvgGpuPercent = session.AvgGpuPercent ?? summary.AvgGpu,
                    MaxTempCelsius = session.MaxTempCelsius ?? summary.MaxTemp,
                    AvgFps = session.AvgFps ?? summary.AvgFps,
                    OnePercentLowFps = session.OnePercentLowFps ?? summary.OnePercentLowFps,
                };

                var upsert = await _sessionRepository.UpsertSessionAsync(closed, cancellationToken).ConfigureAwait(false);
                if (upsert.IsSuccess)
                {
                    recovered++;
                }
            }

            if (recovered > 0)
            {
                PerfSessionLog.OrphanedSessionsRecovered(_logger, recovered);
                SessionsChanged?.Invoke(this, EventArgs.Empty);
            }

            return recovered;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task HandleActiveGameChangedAsync(
        ActiveGameSessionState? gameSession,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (gameSession is { IsAmbiguous: true })
        {
            return;
        }

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var options = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            _snapshotIntervalSeconds = Math.Clamp(options.SessionSnapshotIntervalSeconds, 2, 60);

            if (gameSession is null)
            {
                bool shouldStopAuto;
                lock (_recordingSync)
                {
                    shouldStopAuto = _activeContext is { IsManualSession: false };
                }

                if (shouldStopAuto)
                {
                    await StopActiveSessionCoreAsync("GameExited", cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            // Same game already recording: detect duplicate event vs launcher-to-game process handoff.
            ActiveRecordingSessionState? handoffState = null;
            var alreadyRecordingSameGame = false;
            var hasDifferentActive = false;

            lock (_recordingSync)
            {
                if (_activeContext is not null)
                {
                    if (!_activeContext.IsManualSession &&
                        string.Equals(_activeContext.GameId, gameSession.GameId, StringComparison.OrdinalIgnoreCase))
                    {
                        alreadyRecordingSameGame = true;
                        if (_activeContext.TargetProcessId != gameSession.ProcessId)
                        {
                            var oldPid = _activeContext.TargetProcessId;
                            _activeContext.TargetProcessId = gameSession.ProcessId;
                            handoffState = _activeContext.ToImmutableState();
                            PerfSessionLog.SessionProcessHandoff(_logger, _activeContext.SessionId, oldPid, gameSession.ProcessId, _activeContext.GameTitle);
                        }
                    }
                    else
                    {
                        hasDifferentActive = true;
                    }
                }
            }

            if (alreadyRecordingSameGame)
            {
                if (handoffState is not null)
                {
                    ActiveSessionChanged?.Invoke(this, handoffState);
                }

                return;
            }

            if (string.IsNullOrWhiteSpace(gameSession.GameId))
            {
                return;
            }

            var game = await _gameRepository.GetByIdAsync(gameSession.GameId, cancellationToken).ConfigureAwait(false);
            var assignedProfile = !string.IsNullOrWhiteSpace(game?.AssignedProfileId)
                ? await _profileRepository.GetByIdAsync(game.AssignedProfileId, cancellationToken).ConfigureAwait(false)
                : null;

            var shouldAutoRecord = options.AutoRecordGamingSessions || assignedProfile?.AutoRecordSession == true;
            if (!shouldAutoRecord)
            {
                return;
            }

            if (hasDifferentActive)
            {
                await StopActiveSessionCoreAsync("SupersededByGameLaunch", cancellationToken).ConfigureAwait(false);
            }

            await StartSessionCoreAsync(
                gameId: gameSession.GameId,
                gameTitle: game?.Title ?? gameSession.GameTitle ?? "Unknown Game",
                profileId: assignedProfile?.Id,
                profileName: assignedProfile?.Name ?? "Global Default",
                targetProcessId: gameSession.ProcessId,
                isManualSession: false,
                snapshotIntervalSeconds: _snapshotIntervalSeconds,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<OperationResult<ActiveRecordingSessionState>> StartManualSessionAsync(
        string? sessionLabel = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var options = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            _snapshotIntervalSeconds = Math.Clamp(options.SessionSnapshotIntervalSeconds, 2, 60);

            bool hasActive;
            lock (_recordingSync)
            {
                hasActive = _activeContext is not null;
            }

            if (hasActive)
            {
                return OperationResult.Failure<ActiveRecordingSessionState>(
                    "SESSION_ALREADY_ACTIVE",
                    "A performance session is already recording. Stop the active session before starting a new one.");
            }

            var title = string.IsNullOrWhiteSpace(sessionLabel)
                ? "Manual Telemetry Session"
                : sessionLabel.Trim();

            return await StartSessionCoreAsync(
                gameId: null,
                gameTitle: title,
                profileId: null,
                profileName: "Manual Capture",
                targetProcessId: 0,
                isManualSession: true,
                snapshotIntervalSeconds: _snapshotIntervalSeconds,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<OperationResult<PersistedGamingSessionRecord?>> StopActiveSessionAsync(
        string exitReason = "ManualStop",
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await StopActiveSessionCoreAsync(
                string.IsNullOrWhiteSpace(exitReason) ? "ManualStop" : exitReason.Trim(),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public Task<IReadOnlyList<PersistedGamingSessionRecord>> GetRecentSessionsAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _sessionRepository.GetRecentAsync(limit, cancellationToken);
    }

    public Task<IReadOnlyList<PersistedPerformanceSnapshotRecord>> GetSessionSnapshotsAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _sessionRepository.GetSnapshotsForSessionAsync(sessionId, cancellationToken);
    }

    public async Task<OperationResult<bool>> DeleteSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return OperationResult.Failure<bool>("SESSION_ID_REQUIRED", "Session identifier is required.");
        }

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_recordingSync)
            {
                if (_activeContext is not null &&
                    string.Equals(_activeContext.SessionId, sessionId, StringComparison.OrdinalIgnoreCase))
                {
                    return OperationResult.Failure<bool>(
                        "SESSION_ACTIVE_DELETE_BLOCKED",
                        "Cannot delete a session while it is actively recording. Stop recording first.");
                }
            }

            var result = await _sessionRepository.DeleteSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess && result.Value)
            {
                SessionsChanged?.Invoke(this, EventArgs.Empty);
            }

            return result;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<OperationResult<int>> ClearCompletedSessionsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? activeId;
            lock (_recordingSync)
            {
                activeId = _activeContext?.SessionId;
            }

            var recent = await _sessionRepository.GetRecentAsync(500, cancellationToken).ConfigureAwait(false);
            var deleted = 0;
            foreach (var session in recent)
            {
                if (!string.IsNullOrWhiteSpace(activeId) &&
                    string.Equals(session.Id, activeId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var del = await _sessionRepository.DeleteSessionAsync(session.Id, cancellationToken).ConfigureAwait(false);
                if (del.IsSuccess && del.Value)
                {
                    deleted++;
                }
            }

            if (deleted > 0)
            {
                SessionsChanged?.Invoke(this, EventArgs.Empty);
            }

            return OperationResult.Success(deleted);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<OperationResult<SessionComparisonReport>> CompareSessionsAsync(
        string sessionIdA,
        string sessionIdB,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(sessionIdA) || string.IsNullOrWhiteSpace(sessionIdB))
        {
            return OperationResult.Failure<SessionComparisonReport>("COMPARE_IDS_REQUIRED", "Select two recorded sessions to compare.");
        }

        if (string.Equals(sessionIdA, sessionIdB, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Failure<SessionComparisonReport>("COMPARE_SAME_SESSION", "Select two distinct sessions to compare.");
        }

        var sessionA = await _sessionRepository.GetByIdAsync(sessionIdA, cancellationToken).ConfigureAwait(false);
        var sessionB = await _sessionRepository.GetByIdAsync(sessionIdB, cancellationToken).ConfigureAwait(false);

        if (sessionA is null || sessionB is null)
        {
            return OperationResult.Failure<SessionComparisonReport>("COMPARE_SESSION_NOT_FOUND", "One or both selected sessions no longer exist in local storage.");
        }

        var now = _clock.UtcNow;
        var durA = MaxZero((sessionA.EndedUtc ?? now) - sessionA.StartedUtc);
        var durB = MaxZero((sessionB.EndedUtc ?? now) - sessionB.StartedUtc);

        var report = new SessionComparisonReport(
            SessionA: sessionA,
            SessionB: sessionB,
            DurationA: durA,
            DurationB: durB,
            CpuAvgDelta: ComputeNullableDelta(sessionA.AvgCpuPercent, sessionB.AvgCpuPercent),
            GpuAvgDelta: ComputeNullableDelta(sessionA.AvgGpuPercent, sessionB.AvgGpuPercent),
            MaxTempDelta: ComputeNullableDelta(sessionA.MaxTempCelsius, sessionB.MaxTempCelsius),
            AvgFpsDelta: ComputeNullableDelta(sessionA.AvgFps, sessionB.AvgFps),
            OnePercentLowDelta: ComputeNullableDelta(sessionA.OnePercentLowFps, sessionB.OnePercentLowFps),
            CorrelationDisclaimer: DefaultCorrelationDisclaimer);

        return OperationResult.Success(report);
    }

    public async Task<OperationResult<SessionExportResult>> ExportSessionCsvAsync(
        string sessionId,
        string? destinationFilePath = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return OperationResult.Failure<SessionExportResult>("EXPORT_SESSION_ID_REQUIRED", "Session identifier is required.");
        }

        var target = await _sessionRepository.GetByIdAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            return OperationResult.Failure<SessionExportResult>("EXPORT_SESSION_NOT_FOUND", "Selected session could not be found in local storage.");
        }

        var snapshots = await _sessionRepository.GetSnapshotsForSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
        return await _csvExporter.ExportSessionAsync(target, snapshots, destinationFilePath, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        Task? inFlightFlush;
        lock (_recordingSync)
        {
            inFlightFlush = _flushTask;
            _flushTask = null;
        }

        if (inFlightFlush is not null)
        {
            try
            {
                await inFlightFlush.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch
            {
                // Bounded shutdown wait; ignore flush failures on exit.
            }
        }

        _lifecycleGate.Dispose();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private async Task<OperationResult<ActiveRecordingSessionState>> StartSessionCoreAsync(
        string? gameId,
        string gameTitle,
        string? profileId,
        string profileName,
        int targetProcessId,
        bool isManualSession,
        int snapshotIntervalSeconds,
        CancellationToken cancellationToken)
    {
        FrameRateStatus = _frameRateProvider.InspectStatus();

        var sessionId = Guid.NewGuid().ToString("N");
        var startedUtc = _clock.UtcNow;
        var initialProvider = FrameRateStatus.IsAvailable ? FrameRateStatus.ProviderName : null;

        var initialRecord = new PersistedGamingSessionRecord(
            Id: sessionId,
            GameId: gameId,
            GameTitle: gameTitle,
            ProfileId: profileId,
            StartedUtc: startedUtc,
            EndedUtc: null,
            ExitReason: "Recording",
            AvgCpuPercent: null,
            AvgGpuPercent: null,
            MaxTempCelsius: null,
            AvgFps: null,
            OnePercentLowFps: null,
            MetricsProvider: initialProvider);

        var upsert = await _sessionRepository.UpsertSessionAsync(initialRecord, cancellationToken).ConfigureAwait(false);
        if (upsert.IsFailure)
        {
            return OperationResult.Failure<ActiveRecordingSessionState>(
                upsert.Error?.Code ?? "SESSION_START_FAILED",
                upsert.Error?.Message ?? "Failed to persist new gaming session.",
                upsert.Error?.Detail);
        }

        var ctx = new RecordingContext(
            sessionId,
            gameId,
            gameTitle,
            profileId,
            profileName,
            startedUtc,
            targetProcessId,
            isManualSession,
            snapshotIntervalSeconds,
            initialProvider);

        ActiveRecordingSessionState state;
        lock (_recordingSync)
        {
            _activeContext = ctx;
            state = ctx.ToImmutableState();
        }

        PerfSessionLog.SessionStarted(_logger, sessionId, gameTitle, isManualSession, targetProcessId, snapshotIntervalSeconds);
        ActiveSessionChanged?.Invoke(this, state);
        SessionsChanged?.Invoke(this, EventArgs.Empty);

        return OperationResult.Success(state);
    }

    private async Task<OperationResult<PersistedGamingSessionRecord?>> StopActiveSessionCoreAsync(
        string exitReason,
        CancellationToken cancellationToken)
    {
        RecordingContext? ctx;
        List<PersistedPerformanceSnapshotRecord> remaining;

        lock (_recordingSync)
        {
            ctx = _activeContext;
            if (ctx is null)
            {
                return OperationResult.Success<PersistedGamingSessionRecord?>(null);
            }

            remaining = ctx.DrainPendingSnapshots();
            _activeContext = null;
        }

        if (remaining.Count > 0)
        {
            await PersistChunkedSnapshotsAsync(ctx.SessionId, remaining, cancellationToken).ConfigureAwait(false);
            ctx.PersistedSnapshotCount += remaining.Count;
        }

        var endedUtc = _clock.UtcNow;
        if (ctx.LastSnapshotUtc.HasValue && ctx.LastSnapshotUtc.Value > endedUtc)
        {
            endedUtc = ctx.LastSnapshotUtc.Value;
        }

        var finalRecord = new PersistedGamingSessionRecord(
            Id: ctx.SessionId,
            GameId: ctx.GameId,
            GameTitle: ctx.GameTitle,
            ProfileId: ctx.ProfileId,
            StartedUtc: ctx.StartedUtc,
            EndedUtc: endedUtc,
            ExitReason: exitReason,
            AvgCpuPercent: ctx.ComputeAvgCpu(),
            AvgGpuPercent: ctx.ComputeAvgGpu(),
            MaxTempCelsius: ctx.MaxTempCelsius,
            AvgFps: ctx.ComputeAvgFps(),
            OnePercentLowFps: ctx.ComputeOnePercentLowFps(),
            MetricsProvider: ctx.MetricsProvider);

        var upsert = await _sessionRepository.UpsertSessionAsync(finalRecord, cancellationToken).ConfigureAwait(false);
        if (upsert.IsFailure)
        {
            return OperationResult.Failure<PersistedGamingSessionRecord?>(
                upsert.Error?.Code ?? "SESSION_STOP_FAILED",
                upsert.Error?.Message ?? "Failed to finalize gaming session record.",
                upsert.Error?.Detail);
        }

        // Update total playtime on the associated game record when applicable.
        if (!string.IsNullOrWhiteSpace(ctx.GameId))
        {
            var game = await _gameRepository.GetByIdAsync(ctx.GameId, cancellationToken).ConfigureAwait(false);
            if (game is not null)
            {
                var minutes = Math.Max(0, (int)Math.Round(MaxZero(endedUtc - ctx.StartedUtc).TotalMinutes));
                var updatedGame = game with
                {
                    LastPlayedUtc = endedUtc,
                    TotalPlaytimeMinutes = game.TotalPlaytimeMinutes + minutes,
                    UpdatedUtc = endedUtc,
                };
                await _gameRepository.UpsertAsync(updatedGame, cancellationToken).ConfigureAwait(false);
            }
        }

        PerfSessionLog.SessionStopped(_logger, ctx.SessionId, ctx.GameTitle, exitReason, ctx.PersistedSnapshotCount);
        ActiveSessionChanged?.Invoke(this, null);
        SessionsChanged?.Invoke(this, EventArgs.Empty);

        return OperationResult.Success<PersistedGamingSessionRecord?>(finalRecord);
    }

    private async Task FlushPendingLoopAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _lifecycleGate.WaitAsync().ConfigureAwait(false);
            try
            {
                while (!_disposed)
                {
                    string? sessionId;
                    List<PersistedPerformanceSnapshotRecord> batch;

                    lock (_recordingSync)
                    {
                        if (_activeContext is null || _activeContext.PendingSnapshots.Count == 0)
                        {
                            _flushScheduled = false;
                            return;
                        }

                        sessionId = _activeContext.SessionId;
                        batch = _activeContext.DrainPendingSnapshots(maxBatch: 60);
                    }

                    var append = await _sessionRepository.AppendSnapshotsBatchAsync(sessionId, batch).ConfigureAwait(false);
                    if (append.IsSuccess)
                    {
                        ActiveRecordingSessionState? state = null;
                        lock (_recordingSync)
                        {
                            if (_activeContext is not null &&
                                string.Equals(_activeContext.SessionId, sessionId, StringComparison.Ordinal))
                            {
                                _activeContext.PersistedSnapshotCount += append.Value;
                                state = _activeContext.ToImmutableState();
                            }
                        }

                        if (state is not null)
                        {
                            ActiveSessionChanged?.Invoke(this, state);
                        }
                    }
                    else
                    {
                        PerfSessionLog.SnapshotBatchFlushFailed(_logger, sessionId, append.Error?.Message ?? "Unknown SQLite error.");
                        lock (_recordingSync)
                        {
                            // Re-prepend failed batch up to a strict bounded cap so transient SQLite locks never silently drop telemetry.
                            if (_activeContext is not null &&
                                string.Equals(_activeContext.SessionId, sessionId, StringComparison.Ordinal))
                            {
                                const int MaxRetainedPending = 180;
                                var available = Math.Max(0, MaxRetainedPending - _activeContext.PendingSnapshots.Count);
                                if (available > 0)
                                {
                                    var toRestore = batch.Count <= available ? batch : batch.GetRange(batch.Count - available, available);
                                    _activeContext.PendingSnapshots.InsertRange(0, toRestore);
                                }
                            }

                            _flushScheduled = false;
                        }

                        return;
                    }
                }
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            // Service disposed during shutdown.
        }
        catch (Exception ex)
        {
            lock (_recordingSync)
            {
                _flushScheduled = false;
            }

            PerfSessionLog.SnapshotBatchFlushFailed(_logger, "active", ex.Message);
        }
    }

    private async Task PersistChunkedSnapshotsAsync(
        string sessionId,
        List<PersistedPerformanceSnapshotRecord> snapshots,
        CancellationToken cancellationToken)
    {
        const int chunkSize = 200;
        for (var offset = 0; offset < snapshots.Count; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, snapshots.Count - offset);
            var slice = snapshots.GetRange(offset, count);
            var res = await _sessionRepository.AppendSnapshotsBatchAsync(sessionId, slice, cancellationToken).ConfigureAwait(false);
            if (res.IsFailure)
            {
                PerfSessionLog.SnapshotBatchFlushFailed(_logger, sessionId, res.Error?.Message ?? "Batch flush failed.");
            }
        }
    }

    public static TelemetrySamplePoint ExtractTelemetrySample(
        HardwarePollSnapshot pollSnapshot,
        FrameRateSample? fpsSample = null)
    {
        ArgumentNullException.ThrowIfNull(pollSnapshot);

        var readings = pollSnapshot.Readings;
        var cpuLoad = FindCpuTotalLoad(readings);
        var gpuLoad = FindGpuPrimaryLoad(readings);
        var (memUsedGb, memLoadPct) = ExtractPhysicalMemory(pollSnapshot.Devices, readings);
        var gpuVramMb = FindGpuVramUsedMb(readings);
        var cpuTemp = FindPrimaryTemp(readings, HardwareCategory.Processor, "Package", "Tctl", "Tdie", "Core Average", "Core Max");
        var gpuTemp = FindPrimaryTemp(readings, HardwareCategory.Graphics, "GPU Core", "Core", "Hot Spot");
        var fanRpm = FindPrimaryFanRpm(readings);
        var netDownloadMbps = FindPhysicalNetworkDownloadMbps(pollSnapshot.Devices, readings);

        double? fps = fpsSample?.AverageFps is { } f && double.IsFinite(f) && f > 0 ? f : null;
        double? frameTimeMs = fpsSample?.AverageFrameTimeMs is { } ft && double.IsFinite(ft) && ft > 0
            ? ft
            : (fps.HasValue ? 1000.0 / fps.Value : null);

        return new TelemetrySamplePoint(
            TimestampUtc: pollSnapshot.CapturedUtc,
            CpuLoadPercent: cpuLoad,
            GpuLoadPercent: gpuLoad,
            MemoryUsedGb: memUsedGb,
            MemoryLoadPercent: memLoadPct,
            GpuVramUsedMb: gpuVramMb,
            CpuTempCelsius: cpuTemp,
            GpuTempCelsius: gpuTemp,
            FanRpm: fanRpm,
            NetworkDownloadMbps: netDownloadMbps,
            Fps: fps,
            FrameTimeMs: frameTimeMs,
            IsStale: pollSnapshot.IsStale);
    }

    private static double? FindCpuTotalLoad(IReadOnlyList<HardwareSensorReading> readings)
    {
        double? fallback = null;
        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            if (r.Category != HardwareCategory.Processor || r.SensorType != HardwareSensorType.Load || !HasUsableValue(r))
            {
                continue;
            }

            if (r.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
            {
                return r.Value;
            }

            fallback ??= r.Value;
        }

        return fallback;
    }

    private static double? FindGpuPrimaryLoad(IReadOnlyList<HardwareSensorReading> readings)
    {
        double? d3d3d = null;
        double? maxLoad = null;

        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            if (r.Category != HardwareCategory.Graphics || r.SensorType != HardwareSensorType.Load || !HasUsableValue(r))
            {
                continue;
            }

            if (r.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase))
            {
                return r.Value;
            }

            if (r.Name.Contains("D3D 3D", StringComparison.OrdinalIgnoreCase))
            {
                d3d3d ??= r.Value;
            }

            if (maxLoad is null || r.Value!.Value > maxLoad.Value)
            {
                maxLoad = r.Value;
            }
        }

        return d3d3d ?? maxLoad;
    }

    private static (double? UsedGb, double? LoadPct) ExtractPhysicalMemory(
        IReadOnlyList<HardwareDeviceInfo> devices,
        IReadOnlyList<HardwareSensorReading> readings)
    {
        string? physicalMemId = null;
        for (var i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            if (d.Category == HardwareCategory.Memory &&
                !d.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
            {
                physicalMemId = d.DeviceId;
                break;
            }
        }

        double? usedGb = null;
        double? loadPct = null;

        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            if (r.Category != HardwareCategory.Memory || !HasUsableValue(r))
            {
                continue;
            }

            if (physicalMemId is not null)
            {
                if (!string.Equals(r.DeviceId, physicalMemId, StringComparison.Ordinal))
                {
                    continue;
                }
            }
            else if (r.DeviceName.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (r.SensorType == HardwareSensorType.Data && r.Name.Contains("Used", StringComparison.OrdinalIgnoreCase))
            {
                usedGb ??= r.Value;
            }
            else if (r.SensorType == HardwareSensorType.Load)
            {
                loadPct ??= r.Value;
            }
        }

        return (usedGb, loadPct);
    }

    private static double? FindGpuVramUsedMb(IReadOnlyList<HardwareSensorReading> readings)
    {
        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            if (r.Category != HardwareCategory.Graphics || !HasUsableValue(r))
            {
                continue;
            }

            if (r.SensorType == HardwareSensorType.SmallData && r.Name.Contains("Used", StringComparison.OrdinalIgnoreCase))
            {
                return string.Equals(r.Unit, "GB", StringComparison.OrdinalIgnoreCase)
                    ? r.Value!.Value * 1024.0
                    : r.Value;
            }

            if (r.SensorType == HardwareSensorType.Data && r.Name.Contains("Used", StringComparison.OrdinalIgnoreCase))
            {
                return string.Equals(r.Unit, "MB", StringComparison.OrdinalIgnoreCase)
                    ? r.Value
                    : r.Value!.Value * 1024.0;
            }
        }

        return null;
    }

    private static double? FindPrimaryTemp(
        IReadOnlyList<HardwareSensorReading> readings,
        HardwareCategory category,
        params string[] keywords)
    {
        for (var k = 0; k < keywords.Length; k++)
        {
            var key = keywords[k];
            for (var i = 0; i < readings.Count; i++)
            {
                var r = readings[i];
                if (r.Category == category &&
                    r.SensorType == HardwareSensorType.Temperature &&
                    HasUsableValue(r) &&
                    r.Name.Contains(key, StringComparison.OrdinalIgnoreCase))
                {
                    return r.Value;
                }
            }
        }

        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            if (r.Category == category &&
                r.SensorType == HardwareSensorType.Temperature &&
                HasUsableValue(r))
            {
                return r.Value;
            }
        }

        return null;
    }

    private static double? FindPrimaryFanRpm(IReadOnlyList<HardwareSensorReading> readings)
    {
        double? best = null;
        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            if (r.SensorType == HardwareSensorType.Fan && HasUsableValue(r))
            {
                if (best is null || r.Value!.Value > best.Value)
                {
                    best = r.Value;
                }
            }
        }

        return best;
    }

    private static double? FindPhysicalNetworkDownloadMbps(
        IReadOnlyList<HardwareDeviceInfo> devices,
        IReadOnlyList<HardwareSensorReading> readings)
    {
        var preferredDeviceIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            if (d.Category == HardwareCategory.Network && !IsPseudoOrBluetoothAdapter(d.Name))
            {
                preferredDeviceIds.Add(d.DeviceId);
            }
        }

        double? bestMbps = null;
        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            if (r.Category != HardwareCategory.Network ||
                r.SensorType != HardwareSensorType.Throughput ||
                !HasUsableValue(r) ||
                !r.Name.Contains("Download", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (preferredDeviceIds.Count > 0 && !preferredDeviceIds.Contains(r.DeviceId))
            {
                continue;
            }

            var mbps = ConvertThroughputToMbps(r.Value!.Value, r.Unit);
            if (bestMbps is null || mbps > bestMbps.Value)
            {
                bestMbps = mbps;
            }
        }

        return bestMbps;
    }

    private static bool IsPseudoOrBluetoothAdapter(string name) =>
        HardwareSensorHelper.IsPseudoNetworkAdapter(name);

    private static double ConvertThroughputToMbps(double value, string unit) =>
        HardwareSensorHelper.ConvertThroughputToMbps(value, unit);

    private static bool HasUsableValue(HardwareSensorReading reading) =>
        reading is { Quality: SensorQuality.Valid or SensorQuality.Stale, Value: { } val } &&
        double.IsFinite(val);

    private static double? ComputeNullableDelta(double? a, double? b) =>
        a.HasValue && b.HasValue ? Math.Round(b.Value - a.Value, 2) : null;

    private static TimeSpan MaxZero(TimeSpan span) => span < TimeSpan.Zero ? TimeSpan.Zero : span;

    private static (double? AvgCpu, double? AvgGpu, double? MaxTemp, double? AvgFps, double? OnePercentLowFps)
        ComputeSummaryFromPersistedSnapshots(IReadOnlyList<PersistedPerformanceSnapshotRecord> snapshots)
    {
        double cpuSum = 0;
        var cpuCount = 0;
        double gpuSum = 0;
        var gpuCount = 0;
        double? maxTemp = null;
        double fpsSum = 0;
        var fpsCount = 0;
        var histogram = new int[2001];

        for (var i = 0; i < snapshots.Count; i++)
        {
            var s = snapshots[i];
            if (s.CpuPercent is { } c && double.IsFinite(c))
            {
                cpuSum += c;
                cpuCount++;
            }

            if (s.GpuPercent is { } g && double.IsFinite(g))
            {
                gpuSum += g;
                gpuCount++;
            }

            if (s.CpuTempCelsius is { } ct && double.IsFinite(ct))
            {
                maxTemp = maxTemp.HasValue ? Math.Max(maxTemp.Value, ct) : ct;
            }

            if (s.GpuTempCelsius is { } gt && double.IsFinite(gt))
            {
                maxTemp = maxTemp.HasValue ? Math.Max(maxTemp.Value, gt) : gt;
            }

            if (s.Fps is { } fps && double.IsFinite(fps) && fps > 0)
            {
                fpsSum += fps;
                fpsCount++;
                var bin = Math.Clamp((int)Math.Round(fps * 2.0), 0, histogram.Length - 1);
                histogram[bin]++;
            }
        }

        double? onePercentLow = fpsCount > 0 ? ComputeHistogramPercentile(histogram, fpsCount, 0.01) : null;

        return (
            cpuCount > 0 ? Math.Round(cpuSum / cpuCount, 2) : null,
            gpuCount > 0 ? Math.Round(gpuSum / gpuCount, 2) : null,
            maxTemp.HasValue ? Math.Round(maxTemp.Value, 2) : null,
            fpsCount > 0 ? Math.Round(fpsSum / fpsCount, 2) : null,
            onePercentLow);
    }

    private static double ComputeHistogramPercentile(int[] histogram, int totalCount, double percentile)
    {
        var targetRank = Math.Max(1, (int)Math.Ceiling(totalCount * percentile));
        var cumulative = 0;
        for (var i = 0; i < histogram.Length; i++)
        {
            cumulative += histogram[i];
            if (cumulative >= targetRank)
            {
                return Math.Round(i / 2.0, 2);
            }
        }

        return 0.0;
    }

    private sealed class RecordingContext(
        string sessionId,
        string? gameId,
        string gameTitle,
        string? profileId,
        string profileName,
        DateTimeOffset startedUtc,
        int targetProcessId,
        bool isManualSession,
        int snapshotIntervalSeconds,
        string? metricsProvider)
    {
        // Fixed 8 KB histogram (0.0..1000.0 FPS in 0.5 FPS steps) gives O(1) memory 1% Low over 24+ hours.
        private readonly int[] _fpsHistogram = new int[2001];

        private double _cpuSum;
        private int _cpuCount;
        private double _gpuSum;
        private int _gpuCount;
        private double _fpsSum;
        private int _fpsCount;
        private double _providerLowSum;
        private int _providerLowCount;

        public string SessionId { get; } = sessionId;

        public string? GameId { get; } = gameId;

        public string GameTitle { get; } = gameTitle;

        public string? ProfileId { get; } = profileId;

        public string ProfileName { get; } = profileName;

        public DateTimeOffset StartedUtc { get; } = startedUtc;

        public int TargetProcessId { get; set; } = targetProcessId;

        public bool IsManualSession { get; } = isManualSession;

        public int SnapshotIntervalSeconds { get; } = snapshotIntervalSeconds;

        public string? MetricsProvider { get; set; } = metricsProvider;

        public DateTimeOffset? LastSnapshotUtc { get; set; }

        public int PersistedSnapshotCount { get; set; }

        public int MissingTelemetryIntervals { get; private set; }

        public double? MaxTempCelsius { get; private set; }

        public List<PersistedPerformanceSnapshotRecord> PendingSnapshots { get; } = [];

        public void Accumulate(TelemetrySamplePoint sample, FrameRateSample? fpsSample)
        {
            var hasAnyMetric = false;

            if (sample.CpuLoadPercent is { } c && double.IsFinite(c))
            {
                _cpuSum += c;
                _cpuCount++;
                hasAnyMetric = true;
            }

            if (sample.GpuLoadPercent is { } g && double.IsFinite(g))
            {
                _gpuSum += g;
                _gpuCount++;
                hasAnyMetric = true;
            }

            if (sample.CpuTempCelsius is { } ct && double.IsFinite(ct))
            {
                MaxTempCelsius = MaxTempCelsius.HasValue ? Math.Max(MaxTempCelsius.Value, ct) : ct;
                hasAnyMetric = true;
            }

            if (sample.GpuTempCelsius is { } gt && double.IsFinite(gt))
            {
                MaxTempCelsius = MaxTempCelsius.HasValue ? Math.Max(MaxTempCelsius.Value, gt) : gt;
                hasAnyMetric = true;
            }

            if (sample.Fps is { } fps && double.IsFinite(fps) && fps > 0)
            {
                _fpsSum += fps;
                _fpsCount++;
                var bin = Math.Clamp((int)Math.Round(fps * 2.0), 0, _fpsHistogram.Length - 1);
                _fpsHistogram[bin]++;
                hasAnyMetric = true;
            }

            if (fpsSample?.OnePercentLowFps is { } low && double.IsFinite(low) && low > 0)
            {
                _providerLowSum += low;
                _providerLowCount++;
            }

            if (!hasAnyMetric)
            {
                MissingTelemetryIntervals++;
            }
        }

        public double? ComputeAvgCpu() => _cpuCount > 0 ? Math.Round(_cpuSum / _cpuCount, 2) : null;

        public double? ComputeAvgGpu() => _gpuCount > 0 ? Math.Round(_gpuSum / _gpuCount, 2) : null;

        public double? ComputeAvgFps() => _fpsCount > 0 ? Math.Round(_fpsSum / _fpsCount, 2) : null;

        public double? ComputeOnePercentLowFps()
        {
            if (_providerLowCount > 0)
            {
                return Math.Round(_providerLowSum / _providerLowCount, 2);
            }

            return _fpsCount > 0 ? ComputeHistogramPercentile(_fpsHistogram, _fpsCount, 0.01) : null;
        }

        public List<PersistedPerformanceSnapshotRecord> DrainPendingSnapshots(int? maxBatch = null)
        {
            if (PendingSnapshots.Count == 0)
            {
                return [];
            }

            if (!maxBatch.HasValue || PendingSnapshots.Count <= maxBatch.Value)
            {
                var all = new List<PersistedPerformanceSnapshotRecord>(PendingSnapshots);
                PendingSnapshots.Clear();
                return all;
            }

            var slice = PendingSnapshots.GetRange(0, maxBatch.Value);
            PendingSnapshots.RemoveRange(0, maxBatch.Value);
            return slice;
        }

        public ActiveRecordingSessionState ToImmutableState() => new(
            SessionId: SessionId,
            GameId: GameId,
            GameTitle: GameTitle,
            ProfileId: ProfileId,
            ProfileName: ProfileName,
            StartedUtc: StartedUtc,
            TargetProcessId: TargetProcessId,
            IsManualSession: IsManualSession,
            PersistedSnapshotCount: PersistedSnapshotCount,
            BufferedSnapshotCount: PendingSnapshots.Count,
            MissingTelemetryIntervals: MissingTelemetryIntervals,
            MetricsProvider: MetricsProvider);
    }
}
