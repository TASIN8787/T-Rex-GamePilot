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

public sealed record CpuTopologyInfo(
    int PhysicalCores,
    int LogicalProcessors,
    int? BaseClockMhz = null,
    int? MaxBoostClockMhz = null,
    int? L2CacheKb = null,
    int? L3CacheKb = null);

public sealed record MemoryModuleInfo(
    string SlotLabel,
    long CapacityBytes,
    string MemoryType,
    int? RatedSpeedMtPerSec,
    int? ConfiguredSpeedMtPerSec,
    int? DataWidthBits,
    int? TotalWidthBits,
    string FormFactor,
    string Manufacturer,
    string PartNumber);

public sealed record SystemMemoryInfo(
    int TotalSlots,
    int PopulatedSlots,
    long TotalInstalledBytes,
    string PrimaryMemoryType,
    int? EffectiveSpeedMtPerSec,
    int? PerModuleBusWidthBits,
    int? AggregateBusWidthBits,
    string ChannelSummary,
    IReadOnlyList<MemoryModuleInfo> Modules);

public sealed record PhysicalDiskInfo(
    int DiskIndex,
    string Model,
    string BusType);

public sealed record SystemHardwareSpecs(
    CpuTopologyInfo Cpu,
    SystemMemoryInfo Memory,
    IReadOnlyList<PhysicalDiskInfo> Disks);

/// <summary>
/// Zero-WMI standard-user static hardware topology &amp; SMBIOS provider
/// (CPU physical core/thread/cache topology, DDR4/DDR5 RAM frequency/bus width/slots, physical disk models).
/// </summary>
public interface ISystemHardwareInfoProvider
{
    SystemHardwareSpecs GetSystemSpecs();

    void InvalidateCache()
    {
    }
}

/// <summary>
/// Read-only OS storage volume capacity provider (standard-user DriveInfo).
/// Complements hardware S.M.A.R.T. sensors without requiring elevated disk IOCTL.
/// </summary>
public interface IStorageVolumeProvider
{
    IReadOnlyList<StorageVolumeInfo> GetFixedVolumes();

    void InvalidateCache()
    {
    }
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
