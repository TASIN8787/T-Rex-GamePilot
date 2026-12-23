using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Core.Performance;

public enum PerformanceTimeWindow
{
    Seconds30 = 0,
    Minute1 = 1,
    Minutes5 = 2,
    Minutes15 = 3,
    CurrentSession = 4,
}

/// <summary>
/// Provider-neutral live telemetry sample stored inside a fixed-capacity ring buffer.
/// Nullable numeric fields ensure unavailable sensors are never fabricated as 0.
/// </summary>
public readonly record struct TelemetrySamplePoint(
    DateTimeOffset TimestampUtc,
    double? CpuLoadPercent,
    double? GpuLoadPercent,
    double? MemoryUsedGb,
    double? MemoryLoadPercent,
    double? GpuVramUsedMb,
    double? CpuTempCelsius,
    double? GpuTempCelsius,
    double? FanRpm,
    double? NetworkDownloadMbps,
    double? Fps,
    double? FrameTimeMs,
    bool IsStale = false);

public sealed record FrameRateSample(
    DateTimeOffset TimestampUtc,
    int ProcessId,
    double? AverageFps,
    double? OnePercentLowFps,
    double? AverageFrameTimeMs,
    string ProviderName);

public sealed record FrameRateProviderStatus(
    string ProviderName,
    string LicenseIdentifier,
    ProviderConnectionState State,
    bool IsAvailable,
    string? DetectedPath,
    string StatusMessage);

public sealed record ActiveRecordingSessionState(
    string SessionId,
    string? GameId,
    string GameTitle,
    string? ProfileId,
    string ProfileName,
    DateTimeOffset StartedUtc,
    int TargetProcessId,
    bool IsManualSession,
    int PersistedSnapshotCount,
    int BufferedSnapshotCount,
    int MissingTelemetryIntervals,
    string? MetricsProvider);

public sealed record SessionComparisonReport(
    PersistedGamingSessionRecord SessionA,
    PersistedGamingSessionRecord SessionB,
    TimeSpan DurationA,
    TimeSpan DurationB,
    double? CpuAvgDelta,
    double? GpuAvgDelta,
    double? MaxTempDelta,
    double? AvgFpsDelta,
    double? OnePercentLowDelta,
    string CorrelationDisclaimer);

public sealed record SessionExportResult(
    string FilePath,
    int RowCount,
    long SizeBytes);
