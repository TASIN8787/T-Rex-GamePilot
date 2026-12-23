using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Coordinated read-only hardware telemetry provider combining:
/// 1) LibreHardwareMonitorProvider (CPU/GPU/RAM/Storage/Motherboard, with LHM network disabled to drop ~125 pseudo-sensors),
/// 2) WindowsNetworkTelemetryProvider (zero-WMI physical NIC download/upload/utilization), and
/// 3) Optional passive HwInfoSharedMemoryReader (automatically merges live HWiNFO64 Global\HWiNFO_SENS_SM2 readings
///    to unlock full CPU/GPU/Fan/SMART sensors in standard-user mode whenever the user runs HWiNFO64).
/// </summary>
public sealed class CompositeHardwareTelemetryProvider : IHardwareTelemetryProvider, IDisposable
{
    private readonly IHardwareTelemetryProvider _primary;
    private readonly WindowsNetworkTelemetryProvider _networkProvider;
    private readonly HwInfoSharedMemoryReader _hwInfoReader;
    private readonly ISystemClock _clock;
    private readonly Func<DateTimeOffset, HwInfoSharedMemorySnapshot>? _customHwInfoProbe;

    private bool _hwInfoActive;

    public CompositeHardwareTelemetryProvider(
        LibreHardwareMonitorProvider primary,
        WindowsNetworkTelemetryProvider networkProvider,
        HwInfoSharedMemoryReader hwInfoReader,
        ISystemClock clock)
        : this((IHardwareTelemetryProvider)primary, networkProvider, hwInfoReader, clock, customHwInfoProbe: null)
    {
    }

    internal CompositeHardwareTelemetryProvider(
        IHardwareTelemetryProvider primary,
        WindowsNetworkTelemetryProvider networkProvider,
        HwInfoSharedMemoryReader hwInfoReader,
        ISystemClock clock,
        Func<DateTimeOffset, HwInfoSharedMemorySnapshot>? customHwInfoProbe = null)
    {
        _primary = primary ?? throw new ArgumentNullException(nameof(primary));
        _networkProvider = networkProvider ?? throw new ArgumentNullException(nameof(networkProvider));
        _hwInfoReader = hwInfoReader ?? throw new ArgumentNullException(nameof(hwInfoReader));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _customHwInfoProbe = customHwInfoProbe;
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
        var merged = new List<HardwareDeviceInfo>(primaryResult.Value.Count + 8);
        merged.AddRange(primaryResult.Value);

        var (netDevices, _) = _networkProvider.Collect(now);
        merged.AddRange(netDevices);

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
            (primaryResult.IsSuccess && primaryResult.Value is not null ? primaryResult.Value.Count : 0) + 16);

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

        if (primaryResult.IsFailure && merged.Count == 0)
        {
            return primaryResult;
        }

        return OperationResult.Success<IReadOnlyList<HardwareSensorReading>>(merged);
    }

    public async Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> RefreshHardwareAsync(CancellationToken cancellationToken = default)
    {
        var primaryResult = await _primary.RefreshHardwareAsync(cancellationToken).ConfigureAwait(false);
        if (primaryResult.IsFailure || primaryResult.Value is null)
        {
            return primaryResult;
        }

        var now = _clock.UtcNow;
        var merged = new List<HardwareDeviceInfo>(primaryResult.Value.Count + 8);
        merged.AddRange(primaryResult.Value);

        var (netDevices, _) = _networkProvider.Collect(now);
        merged.AddRange(netDevices);

        var hwInfo = ReadHwInfo(now);
        _hwInfoActive = hwInfo.IsMapped && hwInfo.Readings.Count > 0;
        if (_hwInfoActive)
        {
            merged.AddRange(hwInfo.Devices);
        }

        return OperationResult.Success<IReadOnlyList<HardwareDeviceInfo>>(merged);
    }

    public ValueTask DisposeAsync() => _primary.DisposeAsync();

    public void Dispose()
    {
        _primary.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private HwInfoSharedMemorySnapshot ReadHwInfo(DateTimeOffset capturedUtc) =>
        _customHwInfoProbe is not null
            ? _customHwInfoProbe(capturedUtc)
            : _hwInfoReader.TryReadSnapshot(capturedUtc);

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
