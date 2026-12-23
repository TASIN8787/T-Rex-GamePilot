using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Deterministic simulated hardware provider strictly for automated tests.
/// Located in Core.Tests so zero simulated hardware code ever ships in Release binaries.
/// </summary>
public sealed class SimulatedHardwareProvider : IHardwareTelemetryProvider, IDisposable
{
    private readonly ISystemClock _clock;
    private readonly Lock _gate = new();
    private List<HardwareDeviceInfo> _devices;
    private Func<int, DateTimeOffset, IReadOnlyList<HardwareSensorReading>> _sensorFactory;
    private int _pollCount;
    private int _discoverCount;
    private int _refreshCount;
    private int _activePolls;
    private int _maxObservedConcurrentPolls;
    private bool _disposed;

    public SimulatedHardwareProvider(ISystemClock clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        var now = _clock.UtcNow;
        _devices =
        [
            new("sim:cpu/0", null, "Simulated Desktop CPU", HardwareCategory.Processor, "SimulatedProvider", true, now, "/simcpu/0"),
            new("sim:gpu/0", null, "Simulated Graphics Adapter", HardwareCategory.Graphics, "SimulatedProvider", true, now, "/simgpu/0"),
            new("sim:ram/0", null, "Simulated System Memory", HardwareCategory.Memory, "SimulatedProvider", true, now, "/simram/0"),
        ];

        _sensorFactory = (tick, ts) =>
        [
            SensorReadingNormalizer.Normalize("sim:cpu/load", "sim:cpu/0", "Simulated Desktop CPU", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, 20.0 + (tick % 10), ts, "SimulatedProvider"),
            SensorReadingNormalizer.Normalize("sim:cpu/temp", "sim:cpu/0", "Simulated Desktop CPU", HardwareCategory.Processor, "CPU Package", HardwareSensorType.Temperature, 45.0 + (tick % 5), ts, "SimulatedProvider"),
            SensorReadingNormalizer.Normalize("sim:gpu/load", "sim:gpu/0", "Simulated Graphics Adapter", HardwareCategory.Graphics, "GPU Core", HardwareSensorType.Load, 35.0 + (tick % 8), ts, "SimulatedProvider"),
            SensorReadingNormalizer.Normalize("sim:gpu/fan", "sim:gpu/0", "Simulated Graphics Adapter", HardwareCategory.Graphics, "GPU Fan", HardwareSensorType.Fan, null, ts, "SimulatedProvider"),
            SensorReadingNormalizer.Normalize("sim:ram/used", "sim:ram/0", "Simulated System Memory", HardwareCategory.Memory, "Memory Used", HardwareSensorType.Data, 12.4, ts, "SimulatedProvider"),
        ];
    }

    public HardwareProviderCapabilities Capabilities { get; } = new(
        ProviderName: "SimulatedProvider",
        ProviderVersion: "1.0.0-test",
        SupportsReadOnlyMonitoring: true,
        SupportsDirectControl: false,
        RequiresElevationForFullCoverage: false,
        LicenseIdentifier: "MIT");

    public ProviderConnectionState State { get; private set; } = ProviderConnectionState.Disconnected;

    public bool FailNextInitialize { get; set; }

    public bool FailReads { get; set; }

    public bool ThrowOnRead { get; set; }

    public TimeSpan SimulatedReadDelay { get; set; } = TimeSpan.Zero;

    public int PollCount => Volatile.Read(ref _pollCount);

    public int DiscoverCount => Volatile.Read(ref _discoverCount);

    public int RefreshCount => Volatile.Read(ref _refreshCount);

    public int MaxObservedConcurrentPolls => Volatile.Read(ref _maxObservedConcurrentPolls);

    public bool IsDisposed => _disposed;

    public void SetDevices(IEnumerable<HardwareDeviceInfo> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        lock (_gate)
        {
            _devices = [.. devices];
        }
    }

    public void SetSensorFactory(Func<int, DateTimeOffset, IReadOnlyList<HardwareSensorReading>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (_gate)
        {
            _sensorFactory = factory;
        }
    }

    public Task<OperationResult<bool>> InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (FailNextInitialize)
        {
            State = ProviderConnectionState.Error;
            return Task.FromResult(OperationResult.Failure<bool>("SIM_INIT_FAILED", "Simulated initialization failure."));
        }

        State = ProviderConnectionState.Connected;
        return Task.FromResult(OperationResult.Success(true));
    }

    public Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> DiscoverDevicesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _discoverCount);

        lock (_gate)
        {
            return Task.FromResult(OperationResult.Success<IReadOnlyList<HardwareDeviceInfo>>([.. _devices]));
        }
    }

    public async Task<OperationResult<IReadOnlyList<HardwareSensorReading>>> ReadSensorsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var concurrent = Interlocked.Increment(ref _activePolls);
        UpdateMaxConcurrent(concurrent);
        try
        {
            if (SimulatedReadDelay > TimeSpan.Zero)
            {
                await Task.Delay(SimulatedReadDelay, cancellationToken).ConfigureAwait(false);
            }

            var tick = Interlocked.Increment(ref _pollCount);
            if (ThrowOnRead)
            {
                State = ProviderConnectionState.Error;
                throw new InvalidOperationException("Simulated unexpected provider crash.");
            }

            if (FailReads)
            {
                State = ProviderConnectionState.Error;
                return OperationResult.Failure<IReadOnlyList<HardwareSensorReading>>("SIM_READ_FAILED", "Simulated sensor read failure.");
            }

            State = ProviderConnectionState.Connected;
            Func<int, DateTimeOffset, IReadOnlyList<HardwareSensorReading>> factory;
            lock (_gate)
            {
                factory = _sensorFactory;
            }

            var readings = factory(tick, _clock.UtcNow);
            return OperationResult.Success(readings);
        }
        finally
        {
            Interlocked.Decrement(ref _activePolls);
        }
    }

    public Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> RefreshHardwareAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _refreshCount);

        lock (_gate)
        {
            return Task.FromResult(OperationResult.Success<IReadOnlyList<HardwareDeviceInfo>>([.. _devices]));
        }
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        State = ProviderConnectionState.Disconnected;
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        _disposed = true;
        State = ProviderConnectionState.Disconnected;
    }

    private void UpdateMaxConcurrent(int observed)
    {
        int current;
        while (observed > (current = Volatile.Read(ref _maxObservedConcurrentPolls)))
        {
            Interlocked.CompareExchange(ref _maxObservedConcurrentPolls, observed, current);
        }
    }
}
