using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Single coordinated async hardware polling service.
/// Prevents overlapping poll cycles, caches device enumeration, maintains bounded per-sensor history buffers,
/// detects stale readings, and disposes deterministically.
/// </summary>
public sealed class SensorPollingService : ISensorPollingService, IDisposable
{
    private readonly IHardwareTelemetryProvider _provider;
    private readonly ISystemClock _clock;
    private readonly ILogger<SensorPollingService> _logger;
    private readonly int _historyCapacity;
    private readonly int _minIntervalMs;
    private readonly TimeSpan _deviceRefreshInterval;
    private readonly TimeSpan _staleThreshold;

    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly ConcurrentDictionary<string, BoundedRingBuffer<SensorHistoryPoint>> _history = new(StringComparer.Ordinal);

    private IReadOnlyList<HardwareDeviceInfo> _cachedDevices = [];
    private IReadOnlyList<HardwareSensorReading> _lastReadings = [];
    private DateTimeOffset _lastDeviceDiscoveryUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSuccessfulPollUtc = DateTimeOffset.MinValue;
    private int _consecutiveFailures;
    private bool _providerInitialized;

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private long _intervalTicks;
    private MonitoringPreset _activePreset = MonitoringPreset.LowResource;
    private HardwarePollSnapshot _latestSnapshot;
    private bool _disposed;

    public SensorPollingService(
        IHardwareTelemetryProvider provider,
        ISystemClock clock,
        ILogger<SensorPollingService> logger,
        int historyCapacity = 60,
        TimeSpan? deviceRefreshInterval = null,
        TimeSpan? staleThreshold = null,
        int minIntervalMs = AppOptions.MinPollingIntervalMs)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _historyCapacity = Math.Clamp(historyCapacity, AppOptions.MinHistoryCapacity, AppOptions.MaxHistoryCapacity);
        _minIntervalMs = Math.Clamp(minIntervalMs, 10, AppOptions.MaxPollingIntervalMs);
        _deviceRefreshInterval = deviceRefreshInterval ?? TimeSpan.FromHours(1);
        _staleThreshold = staleThreshold ?? TimeSpan.FromSeconds(10);

        _intervalTicks = TimeSpan.FromMilliseconds(AppOptions.GetRecommendedIntervalMs(_activePreset)).Ticks;
        _latestSnapshot = new HardwarePollSnapshot(
            _clock.UtcNow,
            _provider.Capabilities.ProviderName,
            ProviderConnectionState.Disconnected,
            [],
            [],
            IsStale: false,
            ErrorMessage: "Hardware polling has not started yet.");
    }

    public bool IsRunning => _loopTask is { IsCompleted: false };

    public MonitoringPreset ActivePreset => _activePreset;

    public TimeSpan PollingInterval => TimeSpan.FromTicks(Interlocked.Read(ref _intervalTicks));

    public HardwarePollSnapshot LatestSnapshot => Volatile.Read(ref _latestSnapshot);

    public event EventHandler<HardwarePollSnapshot>? SnapshotUpdated;

    public void SetPreset(MonitoringPreset preset, int? customIntervalMs = null)
    {
        var rawMs = customIntervalMs ?? AppOptions.GetRecommendedIntervalMs(preset);
        var clampedMs = Math.Clamp(rawMs, _minIntervalMs, AppOptions.MaxPollingIntervalMs);
        _activePreset = preset;
        Interlocked.Exchange(ref _intervalTicks, TimeSpan.FromMilliseconds(clampedMs).Ticks);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning)
            {
                return;
            }

            _loopCts = new CancellationTokenSource();
            var loopToken = _loopCts.Token;

            // Execute first poll immediately so subscribers get timely initial state.
            await PollOnceAsync(cancellationToken).ConfigureAwait(false);
            _loopTask = Task.Run(() => RunPollingLoopAsync(loopToken), CancellationToken.None);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopLoopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> RefreshDevicesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _pollGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_providerInitialized)
            {
                var init = await EnsureInitializedCoreAsync(cancellationToken).ConfigureAwait(false);
                if (init.IsFailure)
                {
                    return OperationResult.Failure<IReadOnlyList<HardwareDeviceInfo>>(init.Error!);
                }
            }

            OperationResult<IReadOnlyList<HardwareDeviceInfo>> refreshed;
            try
            {
                refreshed = await _provider.RefreshHardwareAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                HardwareLog.ProviderError(_logger, _provider.Capabilities.ProviderName, "RefreshDevices", ex);
                return OperationResult.Failure<IReadOnlyList<HardwareDeviceInfo>>("PROVIDER_REFRESH_ERROR", ex.Message);
            }

            if (refreshed.IsSuccess && refreshed.Value is not null)
            {
                _cachedDevices = refreshed.Value;
                _lastDeviceDiscoveryUtc = _clock.UtcNow;
            }

            return refreshed;
        }
        finally
        {
            _pollGate.Release();
        }
    }

    public async Task<HardwarePollSnapshot> PollOnceAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        HardwarePollSnapshot? publishedSnapshot = null;

        await _pollGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _clock.UtcNow;

            if (!_providerInitialized)
            {
                var initResult = await EnsureInitializedCoreAsync(cancellationToken).ConfigureAwait(false);
                if (initResult.IsFailure)
                {
                    publishedSnapshot = BuildFailureSnapshot(now, initResult.Error?.Message ?? "Hardware provider unavailable.");
                    return publishedSnapshot;
                }
            }

            if (_lastDeviceDiscoveryUtc == DateTimeOffset.MinValue || (now - _lastDeviceDiscoveryUtc) >= _deviceRefreshInterval)
            {
                try
                {
                    var discovery = _lastDeviceDiscoveryUtc == DateTimeOffset.MinValue
                        ? await _provider.DiscoverDevicesAsync(cancellationToken).ConfigureAwait(false)
                        : await _provider.RefreshHardwareAsync(cancellationToken).ConfigureAwait(false);

                    if (discovery.IsSuccess && discovery.Value is not null)
                    {
                        _cachedDevices = discovery.Value;
                        _lastDeviceDiscoveryUtc = now;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    HardwareLog.ProviderError(_logger, _provider.Capabilities.ProviderName, "DiscoverOrRefresh", ex);
                    publishedSnapshot = BuildFailureSnapshot(now, ex.Message);
                    return publishedSnapshot;
                }
            }

            OperationResult<IReadOnlyList<HardwareSensorReading>> readResult;
            try
            {
                readResult = await _provider.ReadSensorsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                HardwareLog.ProviderError(_logger, _provider.Capabilities.ProviderName, "PollOnce", ex);
                publishedSnapshot = BuildFailureSnapshot(now, ex.Message);
                return publishedSnapshot;
            }

            if (readResult.IsFailure || readResult.Value is null)
            {
                publishedSnapshot = BuildFailureSnapshot(now, readResult.Error?.Message ?? "Sensor read failed.");
                return publishedSnapshot;
            }

            if (_consecutiveFailures > 0)
            {
                HardwareLog.PollRecovered(_logger, _consecutiveFailures);
                _consecutiveFailures = 0;
            }

            var readings = readResult.Value;
            var hadPriorReadings = _lastReadings.Count > 0;
            var priorDeviceIds = hadPriorReadings
                ? _lastReadings.Select(r => r.DeviceId).ToHashSet(StringComparer.Ordinal)
                : null;

            _lastReadings = readings;
            _lastSuccessfulPollUtc = now;

            RecordHistorySamples(readings);

            // Detect devices that vanished from active readings without flipping genuinely sensor-less boards (e.g. locked OEM EC).
            var activeDeviceIds = readings.Select(r => r.DeviceId).ToHashSet(StringComparer.Ordinal);
            var devicesWithAvailability = _cachedDevices
                .Select(d =>
                {
                    if (activeDeviceIds.Contains(d.DeviceId))
                    {
                        return d with { IsAvailable = true };
                    }

                    var previouslyReported = priorDeviceIds?.Contains(d.DeviceId) == true;
                    return previouslyReported || (readings.Count == 0 && hadPriorReadings)
                        ? d with { IsAvailable = false }
                        : d;
                })
                .ToList();

            publishedSnapshot = new HardwarePollSnapshot(
                now,
                _provider.Capabilities.ProviderName,
                _provider.State,
                devicesWithAvailability,
                readings,
                IsStale: false,
                ErrorMessage: null);

            Volatile.Write(ref _latestSnapshot, publishedSnapshot);
            return publishedSnapshot;
        }
        finally
        {
            _pollGate.Release();
            if (publishedSnapshot is not null)
            {
                SnapshotUpdated?.Invoke(this, publishedSnapshot);
            }
        }
    }

    public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            return [];
        }

        return _history.TryGetValue(sensorId, out var buffer) ? buffer.Snapshot() : [];
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await StopLoopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }

        await _provider.DisposeAsync().ConfigureAwait(false);
        _pollGate.Dispose();
        _lifecycleGate.Dispose();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private async Task<OperationResult<bool>> EnsureInitializedCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _provider.InitializeAsync(cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                _providerInitialized = true;
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            HardwareLog.ProviderError(_logger, _provider.Capabilities.ProviderName, "Initialize", ex);
            return OperationResult.Failure<bool>("HW_INIT_EXCEPTION", ex.Message);
        }
    }

    private async Task RunPollingLoopAsync(CancellationToken cancellationToken)
    {
        var activePeriod = PollingInterval;
        using var timer = new PeriodicTimer(activePeriod);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var desiredPeriod = PollingInterval;
                if (desiredPeriod != activePeriod)
                {
                    activePeriod = desiredPeriod;
                    timer.Period = activePeriod;
                }

                await PollOnceAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown or stop cancellation.
        }
    }

    private async Task StopLoopCoreAsync()
    {
        if (_loopCts is not null)
        {
            await _loopCts.CancelAsync().ConfigureAwait(false);
            if (_loopTask is not null)
            {
                try
                {
                    await _loopTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected on shutdown.
                }
            }

            _loopCts.Dispose();
            _loopCts = null;
            _loopTask = null;
        }
    }

    private void RecordHistorySamples(IReadOnlyList<HardwareSensorReading> readings)
    {
        HashSet<string>? activeIds = _history.Count > readings.Count ? new HashSet<string>(readings.Count, StringComparer.Ordinal) : null;

        for (var i = 0; i < readings.Count; i++)
        {
            var reading = readings[i];
            activeIds?.Add(reading.SensorId);
            var buffer = _history.GetOrAdd(reading.SensorId, _ => new BoundedRingBuffer<SensorHistoryPoint>(_historyCapacity));
            buffer.Add(new SensorHistoryPoint(reading.TimestampUtc, reading.Value, reading.Quality));
        }

        // Prune vanished sensor keys so per-sensor ring buffers stay strictly bounded to active devices.
        if (activeIds is not null)
        {
            foreach (var key in _history.Keys)
            {
                if (!activeIds.Contains(key))
                {
                    _history.TryRemove(key, out _);
                }
            }
        }
    }

    private HardwarePollSnapshot BuildFailureSnapshot(DateTimeOffset now, string errorMessage)
    {
        _consecutiveFailures++;
        if (_consecutiveFailures == 1 || _consecutiveFailures % 10 == 0)
        {
            HardwareLog.PollFailed(_logger, _consecutiveFailures, errorMessage);
        }

        var hasPriorData = _lastSuccessfulPollUtc != DateTimeOffset.MinValue && _lastReadings.Count > 0;
        var elapsed = hasPriorData ? now - _lastSuccessfulPollUtc : TimeSpan.MaxValue;
        var isStale = hasPriorData && (elapsed >= _staleThreshold || _consecutiveFailures >= 2);

        IReadOnlyList<HardwareSensorReading> projectedReadings = hasPriorData
            ? _lastReadings.Select(r => isStale
                ? r with { Quality = SensorQuality.Stale, DiagnosticNote = $"Stale reading ({errorMessage})" }
                : r).ToList()
            : [];

        var snapshot = new HardwarePollSnapshot(
            now,
            _provider.Capabilities.ProviderName,
            _provider.State == ProviderConnectionState.Connected ? ProviderConnectionState.Error : _provider.State,
            _cachedDevices,
            projectedReadings,
            IsStale: isStale,
            ErrorMessage: errorMessage);

        Volatile.Write(ref _latestSnapshot, snapshot);
        return snapshot;
    }
}
