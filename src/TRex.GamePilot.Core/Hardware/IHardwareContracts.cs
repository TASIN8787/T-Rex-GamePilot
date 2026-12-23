using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Core.Hardware;

/// <summary>
/// Provider-neutral read-only hardware telemetry contract.
/// Provider-specific SDK types must never leak past this boundary.
/// </summary>
public interface IHardwareTelemetryProvider : IAsyncDisposable
{
    HardwareProviderCapabilities Capabilities { get; }

    ProviderConnectionState State { get; }

    Task<OperationResult<bool>> InitializeAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> DiscoverDevicesAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<IReadOnlyList<HardwareSensorReading>>> ReadSensorsAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> RefreshHardwareAsync(CancellationToken cancellationToken = default);
}

public interface ISensorPollingService : IAsyncDisposable
{
    bool IsRunning { get; }

    MonitoringPreset ActivePreset { get; }

    TimeSpan PollingInterval { get; }

    HardwarePollSnapshot LatestSnapshot { get; }

    event EventHandler<HardwarePollSnapshot>? SnapshotUpdated;

    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    Task<HardwarePollSnapshot> PollOnceAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> RefreshDevicesAsync(CancellationToken cancellationToken = default);

    void SetPreset(MonitoringPreset preset, int? customIntervalMs = null);

    IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId);
}

public sealed record StorageVolumeInfo(
    string RootPath,
    string VolumeLabel,
    string DriveFormat,
    long TotalBytes,
    long AvailableFreeBytes);

/// <summary>
/// Read-only OS storage volume capacity provider (standard-user DriveInfo).
/// Complements hardware S.M.A.R.T. sensors without requiring elevated disk IOCTL.
/// </summary>
public interface IStorageVolumeProvider
{
    IReadOnlyList<StorageVolumeInfo> GetFixedVolumes();
}

/// <summary>
/// Shared projection service transforming provider-neutral hardware snapshots into
/// Overview, Hardware, Cooling, and Shell status views without duplicate polling.
/// </summary>
public interface IHardwareProjectionService
{
    Models.OverviewSnapshot ProjectOverview(
        HardwarePollSnapshot snapshot,
        Func<string, IReadOnlyList<SensorHistoryPoint>> historyLookup,
        MonitoringPreset activePreset,
        TimeSpan pollingInterval,
        bool isPollingRunning);

    Models.HardwareSnapshot ProjectHardware(
        HardwarePollSnapshot snapshot,
        Func<string, IReadOnlyList<SensorHistoryPoint>> historyLookup,
        MonitoringPreset activePreset,
        TimeSpan pollingInterval,
        bool isPollingRunning);

    Models.CoolingSnapshot ProjectCooling(
        HardwarePollSnapshot snapshot,
        bool isPollingRunning);
}
