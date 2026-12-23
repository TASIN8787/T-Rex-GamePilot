using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

internal static partial class HardwareLog
{
    [LoggerMessage(EventId = 3001, Level = LogLevel.Information, Message = "Initialized read-only hardware provider {Provider} ({Devices} devices discovered).")]
    public static partial void ProviderInitialized(ILogger logger, string provider, int devices);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Warning, Message = "Hardware node {HardwareName} failed during read-only update: {Reason}")]
    public static partial void HardwareNodeUpdateFailed(ILogger logger, string hardwareName, string reason);

    [LoggerMessage(EventId = 3003, Level = LogLevel.Error, Message = "Hardware provider {Provider} failed during {Operation}.")]
    public static partial void ProviderError(ILogger logger, string provider, string operation, Exception exception);

    [LoggerMessage(EventId = 3004, Level = LogLevel.Warning, Message = "Sensor polling cycle failed ({ConsecutiveFailures} consecutive failure(s)): {Reason}")]
    public static partial void PollFailed(ILogger logger, int consecutiveFailures, string reason);

    [LoggerMessage(EventId = 3005, Level = LogLevel.Information, Message = "Sensor polling recovered after {PriorFailures} failure(s).")]
    public static partial void PollRecovered(ILogger logger, int priorFailures);
}

/// <summary>
/// Isolated read-only adapter for LibreHardwareMonitorLib (v0.9.6, MPL-2.0).
/// Serializes all Computer/IHardware calls, never writes to ISensor.Control, and never requests elevation.
/// </summary>
public sealed class LibreHardwareMonitorProvider : IHardwareTelemetryProvider, IDisposable
{
    private const string ProviderDisplayName = "LibreHardwareMonitor";
    private const string ProviderVersionString = "0.9.6";

    private readonly ISystemClock _clock;
    private readonly ILogger<LibreHardwareMonitorProvider> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Computer? _computer;
    private bool _disposed;

    public LibreHardwareMonitorProvider(
        ISystemClock clock,
        ILogger<LibreHardwareMonitorProvider> logger)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public HardwareProviderCapabilities Capabilities { get; } = new(
        ProviderDisplayName,
        ProviderVersionString,
        SupportsReadOnlyMonitoring: true,
        SupportsDirectControl: false,
        RequiresElevationForFullCoverage: true,
        LicenseIdentifier: "MPL-2.0");

    public ProviderConnectionState State { get; private set; } = ProviderConnectionState.Disconnected;

    public async Task<OperationResult<bool>> InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_computer is not null && State == ProviderConnectionState.Connected)
            {
                return OperationResult.Success(true);
            }

            State = ProviderConnectionState.Connecting;
            var computer = CreateConfiguredComputer();

            await Task.Run(computer.Open, cancellationToken).ConfigureAwait(false);
            _computer = computer;
            State = ProviderConnectionState.Connected;

            HardwareLog.ProviderInitialized(_logger, ProviderDisplayName, computer.Hardware.Count);
            return OperationResult.Success(true);
        }
        catch (OperationCanceledException)
        {
            State = ProviderConnectionState.Disconnected;
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            State = ProviderConnectionState.PermissionRequired;
            HardwareLog.ProviderError(_logger, ProviderDisplayName, "Initialize", ex);
            return OperationResult.Failure<bool>(
                "HW_PERMISSION_REQUIRED",
                "Standard-user permission prevented opening the hardware telemetry provider.",
                ex.Message);
        }
        catch (Exception ex)
        {
            State = ProviderConnectionState.Error;
            HardwareLog.ProviderError(_logger, ProviderDisplayName, "Initialize", ex);
            return OperationResult.Failure<bool>(
                "HW_INIT_FAILED",
                "Unable to initialize LibreHardwareMonitor in read-only mode.",
                ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> DiscoverDevicesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_computer is null)
            {
                return OperationResult.Failure<IReadOnlyList<HardwareDeviceInfo>>(
                    "HW_NOT_INITIALIZED",
                    "Hardware provider is not initialized.");
            }

            var now = _clock.UtcNow;
            var devices = await Task.Run(() => CollectDevices(_computer, now), cancellationToken).ConfigureAwait(false);
            return OperationResult.Success<IReadOnlyList<HardwareDeviceInfo>>(devices);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            HardwareLog.ProviderError(_logger, ProviderDisplayName, "DiscoverDevices", ex);
            return OperationResult.Failure<IReadOnlyList<HardwareDeviceInfo>>(
                "HW_DISCOVERY_FAILED",
                "Failed to enumerate hardware devices.",
                ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OperationResult<IReadOnlyList<HardwareSensorReading>>> ReadSensorsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_computer is null)
            {
                return OperationResult.Failure<IReadOnlyList<HardwareSensorReading>>(
                    "HW_NOT_INITIALIZED",
                    "Hardware provider is not initialized.");
            }

            var now = _clock.UtcNow;
            var readings = await Task.Run(() => CollectSensors(_computer, now, cancellationToken), cancellationToken).ConfigureAwait(false);
            State = ProviderConnectionState.Connected;
            return OperationResult.Success<IReadOnlyList<HardwareSensorReading>>(readings);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            State = ProviderConnectionState.Error;
            HardwareLog.ProviderError(_logger, ProviderDisplayName, "ReadSensors", ex);
            return OperationResult.Failure<IReadOnlyList<HardwareSensorReading>>(
                "HW_READ_FAILED",
                "Failed to read hardware sensors.",
                ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> RefreshHardwareAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_computer is null)
            {
                return OperationResult.Failure<IReadOnlyList<HardwareDeviceInfo>>(
                    "HW_NOT_INITIALIZED",
                    "Hardware provider is not initialized.");
            }

            var now = _clock.UtcNow;
            var devices = await Task.Run(() =>
            {
                _computer.Reset();
                return CollectDevices(_computer, now);
            }, cancellationToken).ConfigureAwait(false);

            return OperationResult.Success<IReadOnlyList<HardwareDeviceInfo>>(devices);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            HardwareLog.ProviderError(_logger, ProviderDisplayName, "RefreshHardware", ex);
            return OperationResult.Failure<IReadOnlyList<HardwareDeviceInfo>>(
                "HW_REFRESH_FAILED",
                "Failed to refresh hardware inventory.",
                ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_computer is not null)
            {
                try
                {
                    _computer.Close();
                }
                catch (Exception ex)
                {
                    HardwareLog.ProviderError(_logger, ProviderDisplayName, "Dispose", ex);
                }

                _computer = null;
            }

            State = ProviderConnectionState.Disconnected;
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static Computer CreateConfiguredComputer() => new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMemoryEnabled = true,
        IsMotherboardEnabled = true,
        IsStorageEnabled = true,
        // Physical NIC throughput is collected by WindowsNetworkTelemetryProvider (zero WMI / zero pseudo-adapters).
        IsNetworkEnabled = false,
        IsControllerEnabled = false,
        IsBatteryEnabled = false,
        IsPsuEnabled = false,
    };

    private static List<HardwareDeviceInfo> CollectDevices(Computer computer, DateTimeOffset discoveredUtc)
    {
        var results = new List<HardwareDeviceInfo>();
        foreach (var hw in computer.Hardware)
        {
            AppendDeviceTree(hw, parentId: null, discoveredUtc, results);
        }

        return results;
    }

    private static void AppendDeviceTree(
        IHardware hardware,
        string? parentId,
        DateTimeOffset discoveredUtc,
        List<HardwareDeviceInfo> destination)
    {
        var rawId = hardware.Identifier.ToString();
        var deviceId = $"lhm:{rawId}";
        destination.Add(new HardwareDeviceInfo(
            deviceId,
            parentId,
            hardware.Name,
            MapHardwareCategory(hardware.HardwareType),
            ProviderDisplayName,
            IsAvailable: true,
            discoveredUtc,
            rawId));

        foreach (var sub in hardware.SubHardware)
        {
            AppendDeviceTree(sub, deviceId, discoveredUtc, destination);
        }
    }

    private List<HardwareSensorReading> CollectSensors(
        Computer computer,
        DateTimeOffset capturedUtc,
        CancellationToken cancellationToken)
    {
        var readings = new List<HardwareSensorReading>();
        foreach (var hw in computer.Hardware)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadHardwareNodeSafe(hw, capturedUtc, readings, cancellationToken);
        }

        return readings;
    }

    private void ReadHardwareNodeSafe(
        IHardware hardware,
        DateTimeOffset capturedUtc,
        List<HardwareSensorReading> destination,
        CancellationToken cancellationToken)
    {
        if (hardware.Sensors.Length == 0 && hardware.SubHardware.Length == 0)
        {
            return;
        }

        try
        {
            hardware.Update();
        }
        catch (Exception ex)
        {
            HardwareLog.HardwareNodeUpdateFailed(_logger, hardware.Name, ex.Message);
            return;
        }

        var deviceId = $"lhm:{hardware.Identifier}";
        var category = MapHardwareCategory(hardware.HardwareType);

        foreach (var sensor in hardware.Sensors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mappedType = MapSensorType(sensor.SensorType);
            double? rawValue = sensor.Value.HasValue ? sensor.Value.Value : null;

            // Convert raw throughput bytes/sec from LibreHardwareMonitor to decimal MB/s (1 MB = 1,000,000 B)
            // so MB/s * 8.0 == exact Mbps with zero binary MiB drift.
            if (mappedType == HardwareSensorType.Throughput && rawValue.HasValue)
            {
                rawValue = rawValue.Value / 1_000_000.0;
            }

            // On standard-user Windows sessions where Intel/AMD RAPL MSRs cannot be read,
            // LibreHardwareMonitor can report 0.0 W for CPU power sensors. A running CPU cannot draw 0.0 W;
            // report honestly as Unavailable rather than displaying a misleading 0.0 W reading.
            if (category == HardwareCategory.Processor &&
                mappedType == HardwareSensorType.Power &&
                rawValue.HasValue &&
                rawValue.Value <= 0.0)
            {
                destination.Add(new HardwareSensorReading(
                    SensorId: $"lhm:{sensor.Identifier}",
                    DeviceId: deviceId,
                    DeviceName: hardware.Name,
                    Category: category,
                    Name: sensor.Name,
                    SensorType: mappedType,
                    Value: null,
                    Unit: "W",
                    TimestampUtc: capturedUtc,
                    ProviderName: ProviderDisplayName,
                    Quality: SensorQuality.Unavailable,
                    DiagnosticNote: "CPU RAPL power MSRs require HWiNFO64 Shared Memory or elevated access (0.0 W suppressed)."));
                continue;
            }

            destination.Add(SensorReadingNormalizer.Normalize(
                sensorId: $"lhm:{sensor.Identifier}",
                deviceId: deviceId,
                deviceName: hardware.Name,
                category: category,
                sensorName: sensor.Name,
                sensorType: mappedType,
                rawValue: rawValue,
                timestampUtc: capturedUtc,
                providerName: ProviderDisplayName));
        }

        foreach (var sub in hardware.SubHardware)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadHardwareNodeSafe(sub, capturedUtc, destination, cancellationToken);
        }
    }

    internal static HardwareCategory MapHardwareCategory(HardwareType type) => type switch
    {
        HardwareType.Cpu => HardwareCategory.Processor,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => HardwareCategory.Graphics,
        HardwareType.Memory => HardwareCategory.Memory,
        HardwareType.Storage => HardwareCategory.Storage,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => HardwareCategory.Motherboard,
        HardwareType.Cooler => HardwareCategory.Cooling,
        HardwareType.Network => HardwareCategory.Network,
        _ => HardwareCategory.Motherboard,
    };

    internal static HardwareSensorType MapSensorType(LibreHardwareMonitor.Hardware.SensorType type) => type switch
    {
        LibreHardwareMonitor.Hardware.SensorType.Temperature => HardwareSensorType.Temperature,
        LibreHardwareMonitor.Hardware.SensorType.Load => HardwareSensorType.Load,
        LibreHardwareMonitor.Hardware.SensorType.Clock => HardwareSensorType.Clock,
        LibreHardwareMonitor.Hardware.SensorType.Voltage => HardwareSensorType.Voltage,
        LibreHardwareMonitor.Hardware.SensorType.Power => HardwareSensorType.Power,
        LibreHardwareMonitor.Hardware.SensorType.Fan => HardwareSensorType.Fan,
        LibreHardwareMonitor.Hardware.SensorType.Flow => HardwareSensorType.Flow,
        LibreHardwareMonitor.Hardware.SensorType.Control => HardwareSensorType.Control,
        LibreHardwareMonitor.Hardware.SensorType.Level => HardwareSensorType.Level,
        LibreHardwareMonitor.Hardware.SensorType.Data => HardwareSensorType.Data,
        LibreHardwareMonitor.Hardware.SensorType.SmallData => HardwareSensorType.SmallData,
        LibreHardwareMonitor.Hardware.SensorType.Throughput => HardwareSensorType.Throughput,
        LibreHardwareMonitor.Hardware.SensorType.Frequency => HardwareSensorType.Frequency,
        _ => HardwareSensorType.Unknown,
    };
}
