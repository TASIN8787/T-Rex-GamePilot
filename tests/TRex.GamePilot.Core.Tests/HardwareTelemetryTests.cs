using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Hardware;
using TRex.GamePilot.Infrastructure;
using Xunit;

using Xunit.Abstractions;

namespace TRex.GamePilot.Core.Tests;

public sealed class HardwareTelemetryTests(ITestOutputHelper output)
{
    private sealed class AdjustableClock(DateTimeOffset startUtc) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = startUtc;
    }

    [Fact]
    public void Normalizer_HandlesNullNaNInfinityOutOfRangeAndValidValues()
    {
        var ts = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

        var missing = SensorReadingNormalizer.Normalize("s1", "d1", "CPU", HardwareCategory.Processor, "Temp", HardwareSensorType.Temperature, null, ts, "Test");
        Assert.Equal(SensorQuality.Unavailable, missing.Quality);
        Assert.Null(missing.Value);
        Assert.Equal("°C", missing.Unit);

        var nan = SensorReadingNormalizer.Normalize("s2", "d1", "CPU", HardwareCategory.Processor, "Temp", HardwareSensorType.Temperature, double.NaN, ts, "Test");
        Assert.Equal(SensorQuality.InvalidReading, nan.Quality);
        Assert.Null(nan.Value);

        var inf = SensorReadingNormalizer.Normalize("s3", "d1", "CPU", HardwareCategory.Processor, "Power", HardwareSensorType.Power, double.PositiveInfinity, ts, "Test");
        Assert.Equal(SensorQuality.InvalidReading, inf.Quality);
        Assert.Null(inf.Value);

        var impossibleTemp = SensorReadingNormalizer.Normalize("s4", "d1", "CPU", HardwareCategory.Processor, "Temp", HardwareSensorType.Temperature, 250.0, ts, "Test");
        Assert.Equal(SensorQuality.InvalidReading, impossibleTemp.Quality);
        Assert.Null(impossibleTemp.Value);

        var negativeFan = SensorReadingNormalizer.Normalize("s5", "d1", "Fan", HardwareCategory.Cooling, "RPM", HardwareSensorType.Fan, -50.0, ts, "Test");
        Assert.Equal(SensorQuality.InvalidReading, negativeFan.Quality);
        Assert.Null(negativeFan.Value);

        var overLoad = SensorReadingNormalizer.Normalize("s6", "d1", "CPU", HardwareCategory.Processor, "Load", HardwareSensorType.Load, 140.0, ts, "Test");
        Assert.Equal(SensorQuality.InvalidReading, overLoad.Quality);
        Assert.Null(overLoad.Value);

        var valid = SensorReadingNormalizer.Normalize("s7", "d1", "CPU", HardwareCategory.Processor, "Package", HardwareSensorType.Temperature, 54.5, ts, "Test");
        Assert.Equal(SensorQuality.Valid, valid.Quality);
        Assert.Equal(54.5, valid.Value);
        Assert.Equal("°C", valid.Unit);
        Assert.Equal("Test", valid.ProviderName);
    }

    [Fact]
    public void BoundedRingBuffer_EnforcesFixedCapacityAndChronologicalOrder()
    {
        var buffer = new BoundedRingBuffer<int>(4);
        for (var i = 1; i <= 7; i++)
        {
            buffer.Add(i);
        }

        Assert.Equal(4, buffer.Count);
        Assert.Equal([4, 5, 6, 7], buffer.Snapshot());

        buffer.Clear();
        Assert.Equal(0, buffer.Count);
        Assert.Empty(buffer.Snapshot());
    }

    [Fact]
    public async Task PollingService_CachesEnumerationEnforcesBoundedHistoryAndSwitchesPresets()
    {
        var clock = new AdjustableClock(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
        await using var provider = new SimulatedHardwareProvider(clock);
        await using var polling = new SensorPollingService(
            provider,
            clock,
            NullLogger<SensorPollingService>.Instance,
            historyCapacity: 30,
            deviceRefreshInterval: TimeSpan.FromMinutes(5));

        for (var i = 0; i < 40; i++)
        {
            clock.UtcNow = clock.UtcNow.AddSeconds(2);
            var snap = await polling.PollOnceAsync();
            Assert.Equal(ProviderConnectionState.Connected, snap.ProviderState);
            Assert.False(snap.IsStale);
            Assert.Equal(3, snap.Devices.Count);
            Assert.Equal(5, snap.Readings.Count);
        }

        // Only 1 initial discovery within the 5-minute window (40 polls * 2s = 80s < 5m)
        Assert.Equal(1, provider.DiscoverCount);
        Assert.Equal(0, provider.RefreshCount);

        // Explicit refresh updates cached devices
        var refreshed = await polling.RefreshDevicesAsync();
        Assert.True(refreshed.IsSuccess);
        Assert.Equal(1, provider.RefreshCount);

        // Bounded ring buffer keeps exactly 30 entries after 40 polls
        var history = polling.GetSensorHistory("sim:cpu/load");
        Assert.Equal(30, history.Count);

        // Null GPU fan reading stays Unavailable (never 0)
        var fanReading = polling.LatestSnapshot.Readings.Single(r => r.SensorId == "sim:gpu/fan");
        Assert.Equal(SensorQuality.Unavailable, fanReading.Quality);
        Assert.Null(fanReading.Value);

        // Preset switches update polling interval
        polling.SetPreset(MonitoringPreset.Balanced);
        Assert.Equal(TimeSpan.FromMilliseconds(1_000), polling.PollingInterval);
        polling.SetPreset(MonitoringPreset.Detailed);
        Assert.Equal(TimeSpan.FromMilliseconds(500), polling.PollingInterval);
        polling.SetPreset(MonitoringPreset.LowResource);
        Assert.Equal(TimeSpan.FromMilliseconds(2_000), polling.PollingInterval);
    }

    [Fact]
    public async Task PollingService_PreventsOverlappingCyclesAndStopsCleanly()
    {
        var clock = new AdjustableClock(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
        await using var provider = new SimulatedHardwareProvider(clock)
        {
            SimulatedReadDelay = TimeSpan.FromMilliseconds(60),
        };
        await using var polling = new SensorPollingService(
            provider,
            clock,
            NullLogger<SensorPollingService>.Instance,
            minIntervalMs: 20);

        polling.SetPreset(MonitoringPreset.Detailed, customIntervalMs: 20);

        await polling.StartAsync();
        Assert.True(polling.IsRunning);

        // Fire concurrent manual polls while timer is running
        var concurrentCalls = Enumerable.Range(0, 4).Select(_ => polling.PollOnceAsync()).ToArray();
        await Task.WhenAll(concurrentCalls);

        await Task.Delay(120);
        await polling.StopAsync();

        Assert.False(polling.IsRunning);
        Assert.Equal(1, provider.MaxObservedConcurrentPolls);
        Assert.True(provider.PollCount >= 2);
    }

    [Fact]
    public async Task PollingService_MarksStaleOnFailuresHandlesExceptionsAndDetectsDeviceDisappearance()
    {
        var clock = new AdjustableClock(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
        await using var provider = new SimulatedHardwareProvider(clock);
        await using var polling = new SensorPollingService(
            provider,
            clock,
            NullLogger<SensorPollingService>.Instance,
            staleThreshold: TimeSpan.FromSeconds(5));

        var initial = await polling.PollOnceAsync();
        Assert.False(initial.IsStale);
        Assert.All(initial.Devices, d => Assert.True(d.IsAvailable));

        // Simulate provider failure + elapsed stale threshold
        provider.FailReads = true;
        clock.UtcNow = clock.UtcNow.AddSeconds(6);
        var failed = await polling.PollOnceAsync();
        Assert.True(failed.IsStale);
        Assert.Equal(ProviderConnectionState.Error, failed.ProviderState);
        Assert.All(failed.Readings, r => Assert.Equal(SensorQuality.Stale, r.Quality));

        // Simulate unhandled provider crash exception — must not throw out of PollOnceAsync
        provider.FailReads = false;
        provider.ThrowOnRead = true;
        clock.UtcNow = clock.UtcNow.AddSeconds(2);
        var crashed = await polling.PollOnceAsync();
        Assert.True(crashed.IsStale);
        Assert.Contains("Simulated unexpected provider crash", crashed.ErrorMessage, StringComparison.Ordinal);

        // Recover with GPU readings missing (device disappeared)
        provider.ThrowOnRead = false;
        provider.SetSensorFactory((_, ts) =>
        [
            SensorReadingNormalizer.Normalize("sim:cpu/load", "sim:cpu/0", "Simulated Desktop CPU", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, 31.0, ts, "SimulatedProvider"),
        ]);
        clock.UtcNow = clock.UtcNow.AddSeconds(2);
        var recovered = await polling.PollOnceAsync();
        Assert.False(recovered.IsStale);
        Assert.Equal(ProviderConnectionState.Connected, recovered.ProviderState);
        Assert.True(recovered.Devices.Single(d => d.DeviceId == "sim:cpu/0").IsAvailable);
        Assert.False(recovered.Devices.Single(d => d.DeviceId == "sim:gpu/0").IsAvailable);
    }

    [Fact]
    public async Task PollingService_DisposeAsync_DisposesUnderlyingProviderCleanly()
    {
        var clock = new AdjustableClock(DateTimeOffset.UtcNow);
        var provider = new SimulatedHardwareProvider(clock);
        var polling = new SensorPollingService(provider, clock, NullLogger<SensorPollingService>.Instance, minIntervalMs: 25);
        polling.SetPreset(MonitoringPreset.Detailed, customIntervalMs: 25);

        await polling.StartAsync();
        await polling.DisposeAsync();

        Assert.False(polling.IsRunning);
        Assert.True(provider.IsDisposed);
    }

    [Fact]
    public async Task UnavailableProvider_NeverFabricatesReadings()
    {
        await using var provider = new UnavailableHardwareProvider();
        Assert.False(provider.Capabilities.SupportsReadOnlyMonitoring);
        Assert.False(provider.Capabilities.SupportsDirectControl);
        Assert.Equal(ProviderConnectionState.Unsupported, provider.State);
        Assert.True((await provider.InitializeAsync()).IsFailure);
        Assert.True((await provider.ReadSensorsAsync()).IsFailure);
        Assert.Empty((await provider.DiscoverDevicesAsync()).Value!);
    }

    [Fact]
    public void ProductionDi_RegistersRealLibreHardwareMonitorProviderNotSimulator()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddGamePilotCoreAndInfrastructure(Path.Combine(Path.GetTempPath(), "TRexDiTest", Guid.NewGuid().ToString("N")));
        services.AddGamePilotHardwareMonitoring();

        using var provider = services.BuildServiceProvider();
        var hwProvider = provider.GetRequiredService<IHardwareTelemetryProvider>();
        var polling = provider.GetRequiredService<ISensorPollingService>();

        Assert.IsType<CompositeHardwareTelemetryProvider>(hwProvider);
        Assert.NotNull(provider.GetRequiredService<LibreHardwareMonitorProvider>());
        Assert.IsType<SensorPollingService>(polling);
        Assert.False(hwProvider.Capabilities.SupportsDirectControl);
    }

    [Fact]
    public async Task LibreHardwareMonitorProvider_ReadsRealReadOnlySensorsWithoutElevation()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var provider = new LibreHardwareMonitorProvider(
            new TRex.GamePilot.Infrastructure.Time.SystemClock(),
            NullLogger<LibreHardwareMonitorProvider>.Instance);

        Assert.True(provider.Capabilities.SupportsReadOnlyMonitoring);
        Assert.False(provider.Capabilities.SupportsDirectControl);
        Assert.Equal("MPL-2.0", provider.Capabilities.LicenseIdentifier);

        var init = await provider.InitializeAsync();
        Assert.True(init.IsSuccess);

        var devices = await provider.DiscoverDevicesAsync();
        Assert.True(devices.IsSuccess);
        Assert.NotNull(devices.Value);
        Assert.NotEmpty(devices.Value);

        var sensors = await provider.ReadSensorsAsync();
        Assert.True(sensors.IsSuccess);
        Assert.NotNull(sensors.Value);
        output.WriteLine($"Discovered {devices.Value.Count} hardware devices and {sensors.Value.Count} sensor readings ({sensors.Value.Count(s => s.Quality == SensorQuality.Valid)} valid).");
        foreach (var d in devices.Value)
        {
            var devSensors = sensors.Value.Where(s => s.DeviceId == d.DeviceId).ToList();
            var validCount = devSensors.Count(s => s.Quality == SensorQuality.Valid);
            var types = string.Join(", ", devSensors.Where(s => s.Quality == SensorQuality.Valid).GroupBy(s => s.SensorType).Select(g => $"{g.Key}:{g.Count()}"));
            output.WriteLine($"  [{d.Category}] {d.Name} -> {validCount}/{devSensors.Count} valid ({types})");
        }

        Assert.All(sensors.Value, s =>
        {
            Assert.Equal("LibreHardwareMonitor", s.ProviderName);
            Assert.False(string.IsNullOrWhiteSpace(s.SensorId));
            Assert.False(string.IsNullOrWhiteSpace(s.DeviceId));
            if (s.Quality != SensorQuality.Valid)
            {
                Assert.Null(s.Value);
            }
        });
    }
}
