using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Coordinated read-only hardware telemetry provider combining:
/// 1) LibreHardwareMonitorProvider (CPU/GPU/RAM/Storage/Motherboard, with LHM network disabled),
/// 2) WindowsNetworkTelemetryProvider (zero-WMI physical NIC download/upload/utilization),
/// 3) WindowsPdhTelemetryProvider (zero-WMI live CPU effective clock, per-drive Read/Write MB/s &amp; Active %, and optional ACPI thermal zones), and
/// 4) Optional passive HwInfoSharedMemoryReader (automatically merges live HWiNFO64 Global\HWiNFO_SENS_SM2 readings
///    to unlock full CPU/GPU/Fan/SMART sensors in standard-user mode whenever the user runs HWiNFO64).
/// </summary>
public sealed class CompositeHardwareTelemetryProvider : IHardwareTelemetryProvider, IDisposable
{
    private readonly IHardwareTelemetryProvider _primary;
    private readonly WindowsNetworkTelemetryProvider _networkProvider;
    private readonly HwInfoSharedMemoryReader _hwInfoReader;
    private readonly ISystemClock _clock;
    private readonly WindowsPdhTelemetryProvider? _pdhProvider;
    private readonly IStorageVolumeProvider? _storageVolumeProvider;
    private readonly ISystemHardwareInfoProvider? _systemInfoProvider;
    private readonly Func<DateTimeOffset, HwInfoSharedMemorySnapshot>? _customHwInfoProbe;

    private bool _hwInfoActive;

    public CompositeHardwareTelemetryProvider(
        LibreHardwareMonitorProvider primary,
        WindowsNetworkTelemetryProvider networkProvider,
        HwInfoSharedMemoryReader hwInfoReader,
        ISystemClock clock,
        WindowsPdhTelemetryProvider? pdhProvider = null,
        IStorageVolumeProvider? storageVolumeProvider = null,
        ISystemHardwareInfoProvider? systemInfoProvider = null)
        : this(
            (IHardwareTelemetryProvider)primary,
            networkProvider,
            hwInfoReader,
            clock,
            customHwInfoProbe: null,
            pdhProvider: pdhProvider,
            storageVolumeProvider: storageVolumeProvider,
            systemInfoProvider: systemInfoProvider)
    {
    }

    internal CompositeHardwareTelemetryProvider(
        IHardwareTelemetryProvider primary,
        WindowsNetworkTelemetryProvider networkProvider,
        HwInfoSharedMemoryReader hwInfoReader,
        ISystemClock clock,
        Func<DateTimeOffset, HwInfoSharedMemorySnapshot>? customHwInfoProbe = null,
        WindowsPdhTelemetryProvider? pdhProvider = null,
        IStorageVolumeProvider? storageVolumeProvider = null,
        ISystemHardwareInfoProvider? systemInfoProvider = null)
    {
        _primary = primary ?? throw new ArgumentNullException(nameof(primary));
        _networkProvider = networkProvider ?? throw new ArgumentNullException(nameof(networkProvider));
        _hwInfoReader = hwInfoReader ?? throw new ArgumentNullException(nameof(hwInfoReader));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _customHwInfoProbe = customHwInfoProbe;
        _pdhProvider = pdhProvider;
        _storageVolumeProvider = storageVolumeProvider;
        _systemInfoProvider = systemInfoProvider;
    }

    public bool IsHwInfoSupplementActive => _hwInfoActive;

    public HardwareProviderCapabilities Capabilities => new(
        ProviderName: _hwInfoActive
            ? $"{_primary.Capabilities.ProviderName} + HWiNFO64 (SM2)"
            : _primary.Capabilities.ProviderName,
        ProviderVersion: _primary.Capabilities.ProviderVersion,
        SupportsReadOnlyMonitoring: true,
        SupportsDirectControl: false,
        RequiresElevationForFullCoverage: !_hwInfoActive && _primary.Capabilities.RequiresElevationForFullCoverage,
        LicenseIdentifier: _primary.Capabilities.LicenseIdentifier);

    public ProviderConnectionState State => _primary.State;

    public Task<OperationResult<bool>> InitializeAsync(CancellationToken cancellationToken = default) =>
        _primary.InitializeAsync(cancellationToken);

    public async Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> DiscoverDevicesAsync(CancellationToken cancellationToken = default)
    {
        var primaryResult = await _primary.DiscoverDevicesAsync(cancellationToken).ConfigureAwait(false);
        if (primaryResult.IsFailure || primaryResult.Value is null)
        {
            return primaryResult;
        }

        var now = _clock.UtcNow;
        var merged = new List<HardwareDeviceInfo>(primaryResult.Value.Count + 12);
        merged.AddRange(primaryResult.Value);

        var (netDevices, _) = _networkProvider.Collect(now);
        merged.AddRange(netDevices);

        if (_pdhProvider is not null)
        {
            var (pdhDevices, _) = _pdhProvider.Collect(now);
            MergeStorageDevices(merged, pdhDevices);
        }

        var hwInfo = ReadHwInfo(now);
        _hwInfoActive = hwInfo.IsMapped && hwInfo.Readings.Count > 0;
        if (_hwInfoActive)
        {
            merged.AddRange(hwInfo.Devices);
        }

        return OperationResult.Success<IReadOnlyList<HardwareDeviceInfo>>(merged);
    }

    public async Task<OperationResult<IReadOnlyList<HardwareSensorReading>>> ReadSensorsAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var primaryResult = await _primary.ReadSensorsAsync(cancellationToken).ConfigureAwait(false);
        var merged = new List<HardwareSensorReading>(
            (primaryResult.IsSuccess && primaryResult.Value is not null ? primaryResult.Value.Count : 0) + 24);

        if (primaryResult.IsSuccess && primaryResult.Value is not null)
        {
            merged.AddRange(primaryResult.Value);
        }

        var (_, netReadings) = _networkProvider.Collect(now);
        merged.AddRange(netReadings);

        var hwInfo = ReadHwInfo(now);
        _hwInfoActive = hwInfo.IsMapped && hwInfo.Readings.Count > 0;
        if (_hwInfoActive)
        {
            MergeHwInfoReadings(merged, hwInfo.Readings);
        }

        if (_pdhProvider is not null)
        {
            var (_, pdhReadings) = _pdhProvider.Collect(now);
            MergePdhReadings(merged, pdhReadings);
        }

        if (primaryResult.IsFailure && merged.Count == 0)
        {
            return primaryResult;
        }

        return OperationResult.Success<IReadOnlyList<HardwareSensorReading>>(merged);
    }

    public async Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> RefreshHardwareAsync(CancellationToken cancellationToken = default)
    {
        _storageVolumeProvider?.InvalidateCache();
        _systemInfoProvider?.InvalidateCache();

        var primaryResult = await _primary.RefreshHardwareAsync(cancellationToken).ConfigureAwait(false);
        if (primaryResult.IsFailure || primaryResult.Value is null)
        {
            return primaryResult;
        }

        var now = _clock.UtcNow;
        var merged = new List<HardwareDeviceInfo>(primaryResult.Value.Count + 12);
        merged.AddRange(primaryResult.Value);

        var (netDevices, _) = _networkProvider.Collect(now);
        merged.AddRange(netDevices);

        if (_pdhProvider is not null)
        {
            var (pdhDevices, _) = _pdhProvider.Collect(now);
            MergeStorageDevices(merged, pdhDevices);
        }

        var hwInfo = ReadHwInfo(now);
        _hwInfoActive = hwInfo.IsMapped && hwInfo.Readings.Count > 0;
        if (_hwInfoActive)
        {
            merged.AddRange(hwInfo.Devices);
        }

        return OperationResult.Success<IReadOnlyList<HardwareDeviceInfo>>(merged);
    }

    public async ValueTask DisposeAsync()
    {
        _pdhProvider?.Dispose();
        await _primary.DisposeAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        _pdhProvider?.Dispose();
        _primary.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private HwInfoSharedMemorySnapshot ReadHwInfo(DateTimeOffset capturedUtc) =>
        _customHwInfoProbe is not null
            ? _customHwInfoProbe(capturedUtc)
            : _hwInfoReader.TryReadSnapshot(capturedUtc);

    private static void MergeStorageDevices(
        List<HardwareDeviceInfo> destination,
        IReadOnlyList<HardwareDeviceInfo> pdhDevices)
    {
        var existingIds = destination.Select(d => d.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < pdhDevices.Count; i++)
        {
            if (existingIds.Add(pdhDevices[i].DeviceId))
            {
                destination.Add(pdhDevices[i]);
            }
        }
    }

    private static void MergePdhReadings(
        List<HardwareSensorReading> destination,
        IReadOnlyList<HardwareSensorReading> pdhReadings)
    {
        if (pdhReadings.Count == 0)
        {
            return;
        }

        var hasValidCpuClock = destination.Any(r =>
            r.Category == HardwareCategory.Processor &&
            r.SensorType == HardwareSensorType.Clock &&
            r.Quality == SensorQuality.Valid &&
            r.Value is > 0);

        var hasValidCpuTemp = destination.Any(r =>
            r.Category == HardwareCategory.Processor &&
            r.SensorType == HardwareSensorType.Temperature &&
            r.Quality == SensorQuality.Valid &&
            r.Value.HasValue);

        for (var i = 0; i < pdhReadings.Count; i++)
        {
            var r = pdhReadings[i];
            if (r.Quality != SensorQuality.Valid || !r.Value.HasValue)
            {
                continue;
            }

            if (r.Category == HardwareCategory.Processor && r.SensorType == HardwareSensorType.Clock)
            {
                if (!hasValidCpuClock)
                {
                    destination.Add(r);
                }

                continue;
            }

            if (r.Category == HardwareCategory.Processor && r.SensorType == HardwareSensorType.Temperature)
            {
                if (!hasValidCpuTemp)
                {
                    destination.Add(r);
                }

                continue;
            }

            // Always include live Windows PDH per-drive Storage Read/Write/Active readings.
            if (r.Category == HardwareCategory.Storage)
            {
                destination.Add(r);
            }
        }
    }

    /// <summary>
    /// Appends valid HWiNFO readings for sensor categories/types that are missing or unavailable
    /// from LibreHardwareMonitor in standard-user mode (e.g., CPU/GPU temperatures, Fan RPMs, Voltages, Clocks, Power, SMART),
    /// while avoiding duplicating already-valid core metrics.
    /// </summary>
    private static void MergeHwInfoReadings(
        List<HardwareSensorReading> destination,
        IReadOnlyList<HardwareSensorReading> hwInfoReadings)
    {
        var primaryValidCoverage = new HashSet<(HardwareCategory Category, HardwareSensorType SensorType)>();
        var existingNamedKeys = new HashSet<(HardwareCategory Category, HardwareSensorType SensorType, string Name)>();
        for (var i = 0; i < destination.Count; i++)
        {
            var r = destination[i];
            if (r.Quality == SensorQuality.Valid && r.Value.HasValue)
            {
                primaryValidCoverage.Add((r.Category, r.SensorType));
                existingNamedKeys.Add((r.Category, r.SensorType, r.Name.Trim().ToUpperInvariant()));
            }
        }

        for (var i = 0; i < hwInfoReadings.Count; i++)
        {
            var reading = hwInfoReadings[i];
            if (reading.Quality != SensorQuality.Valid || !reading.Value.HasValue)
            {
                continue;
            }

            // Never duplicate Windows NetworkInterface throughput or an identically named valid primary sensor.
            if (reading.Category == HardwareCategory.Network)
            {
                continue;
            }

            var nameKey = (reading.Category, reading.SensorType, reading.Name.Trim().ToUpperInvariant());
            if (existingNamedKeys.Contains(nameKey))
            {
                continue;
            }

            if (!primaryValidCoverage.Contains((reading.Category, reading.SensorType)) ||
                reading.SensorType is HardwareSensorType.Temperature or HardwareSensorType.Fan)
            {
                existingNamedKeys.Add(nameKey);
                destination.Add(reading);
            }
        }
    }
}
