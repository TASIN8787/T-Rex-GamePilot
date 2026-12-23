using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Core.Performance;

/// <summary>
/// Optional, verified frame-rate and frame-time telemetry provider (e.g., Intel PresentMon MIT API2).
/// Must never fabricate FPS metrics when absent or disconnected.
/// </summary>
public interface IFrameRateProvider
{
    FrameRateProviderStatus InspectStatus();

    FrameRateSample? TryReadSample(int targetProcessId);
}

/// <summary>
/// Exports recorded gaming sessions to CSV with schema metadata, explicit units,
/// UTC timestamps, and explicit UNAVAILABLE markers for missing readings.
/// </summary>
public interface ITelemetryCsvExporter
{
    string BuildSessionCsv(
        PersistedGamingSessionRecord session,
        IReadOnlyList<PersistedPerformanceSnapshotRecord> snapshots);

    Task<OperationResult<SessionExportResult>> ExportSessionAsync(
        PersistedGamingSessionRecord session,
        IReadOnlyList<PersistedPerformanceSnapshotRecord> snapshots,
        string? destinationFilePath = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Provider-neutral live telemetry ring-buffer and gaming session recording coordinator.
/// Persists only bounded interval snapshots in batches to SQLite WAL.
/// </summary>
public interface IPerformanceSessionService : IDisposable, IAsyncDisposable
{
    int LiveBufferCapacity { get; }

    TelemetrySamplePoint? LatestSample { get; }

    ActiveRecordingSessionState? ActiveSession { get; }

    FrameRateProviderStatus FrameRateStatus { get; }

    event EventHandler<ActiveRecordingSessionState?>? ActiveSessionChanged;

    event EventHandler? SessionsChanged;

    event EventHandler<TelemetrySamplePoint>? LiveSampleRecorded;

    void RecordLiveSnapshot(Hardware.HardwarePollSnapshot pollSnapshot);

    IReadOnlyList<TelemetrySamplePoint> GetLiveWindowSamples(PerformanceTimeWindow window);

    Task<int> CloseOrphanedSessionsOnStartupAsync(CancellationToken cancellationToken = default);

    Task HandleActiveGameChangedAsync(
        ActiveGameSessionState? gameSession,
        CancellationToken cancellationToken = default);

    Task<OperationResult<ActiveRecordingSessionState>> StartManualSessionAsync(
        string? sessionLabel = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGamingSessionRecord?>> StopActiveSessionAsync(
        string exitReason = "ManualStop",
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PersistedGamingSessionRecord>> GetRecentSessionsAsync(
        int limit = 100,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PersistedPerformanceSnapshotRecord>> GetSessionSnapshotsAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DeleteSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    Task<OperationResult<int>> ClearCompletedSessionsAsync(
        CancellationToken cancellationToken = default);

    Task<OperationResult<SessionComparisonReport>> CompareSessionsAsync(
        string sessionIdA,
        string sessionIdB,
        CancellationToken cancellationToken = default);

    Task<OperationResult<SessionExportResult>> ExportSessionCsvAsync(
        string sessionId,
        string? destinationFilePath = null,
        CancellationToken cancellationToken = default);
}
