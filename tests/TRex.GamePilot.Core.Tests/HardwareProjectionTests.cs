using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Hardware;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class HardwareProjectionTests
{
    private sealed class FakeClock(DateTimeOffset startUtc) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = startUtc;
    }

    private sealed class StubStorageVolumeProvider(IReadOnlyList<StorageVolumeInfo> volumes) : IStorageVolumeProvider
    {
        public IReadOnlyList<StorageVolumeInfo> GetFixedVolumes() => volumes;
    }

    [Fact]
    public async Task SinglePollingService_FeedsOverviewHardwareAndCoolingConsistentlyWithBoundedCharts()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
        await using var provider = new SimulatedHardwareProvider(clock);
        await using var polling = new SensorPollingService(provider, clock, NullLogger<SensorPollingService>.Instance, historyCapacity: 30);

        var storage = new StubStorageVolumeProvider(
        [
            new StorageVolumeInfo("C:\\", "System", "NTFS", 1_000L * 1024 * 1024 * 1024, 420L * 1024 * 1024 * 1024),
        ]);
        var projection = new HardwareProjectionService(storage);

        // Poll 3 times so charts accumulate 3 bounded history samples.
        for (var i = 0; i < 3; i++)
        {
            clock.UtcNow = clock.UtcNow.AddSeconds(2);
            await polling.PollOnceAsync();
        }

        var snapshot = polling.LatestSnapshot;
        var overview = projection.ProjectOverview(snapshot, polling.GetSensorHistory, MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), isPollingRunning: true);
        var hardware = projection.ProjectHardware(snapshot, polling.GetSensorHistory, MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), isPollingRunning: true);
        var cooling = projection.ProjectCooling(snapshot, isPollingRunning: true);

        Assert.Equal(DataAvailabilityState.Normal, overview.Header.State);
        Assert.Equal(DataAvailabilityState.Normal, hardware.Header.State);
        Assert.Equal(4, overview.KpiMetrics.Count);
        Assert.Equal(7, hardware.InventoryCards.Count);

        // CPU & GPU KPIs match across Overview and Hardware (single source of truth).
        var overviewCpu = overview.KpiMetrics.Single(m => m.Id == "cpu");
        var hardwareCpu = hardware.CpuKpis.Single(m => m.Id == "cpu-util");
        Assert.Equal(overviewCpu.PrimaryValue, hardwareCpu.PrimaryValue);
        Assert.Equal("%", overviewCpu.Unit);
        Assert.NotEqual("—", overviewCpu.PrimaryValue);

        // Live history charts have 3 real bounded points (never > historyCapacity).
        Assert.Equal(3, overview.UtilizationChart.PrimaryPoints.Count);
        Assert.Equal(3, overview.UtilizationChart.SecondaryPoints.Count);
        Assert.Equal(3, hardware.CpuLoadChart.PrimaryPoints.Count);
        Assert.Equal(3, hardware.CpuTempChart.PrimaryPoints.Count);

        // Storage KPI uses standard-user OS DriveInfo accurately.
        var storageKpi = overview.KpiMetrics.Single(m => m.Id == "storage");
        Assert.Equal(DataAvailabilityState.Normal, storageKpi.State);
        Assert.Contains("free", storageKpi.FooterLine, StringComparison.OrdinalIgnoreCase);

        // Cooling remains strictly read-only even when fan sensors exist.
        Assert.False(cooling.DirectControlSupported);
        Assert.NotEmpty(cooling.Fans);
        Assert.All(cooling.Fans, f => Assert.False(f.SupportsDirectControl));
    }

    [Fact]
    public void PartialStandardUserTelemetry_NeverSubstitutesZeroAndCategorizesCompatibility()
    {
        var now = new DateTimeOffset(2026, 12, 22, 11, 0, 0, TimeSpan.Zero);
        var devices = new List<HardwareDeviceInfo>
        {
            new("lhm:/intelcpu/0", null, "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "LibreHardwareMonitor", true, now),
            new("lhm:/gpu-intel/0", null, "Intel(R) Iris(R) Xe Graphics", HardwareCategory.Graphics, "LibreHardwareMonitor", true, now),
            new("lhm:/ram", null, "Total Memory", HardwareCategory.Memory, "LibreHardwareMonitor", true, now),
            new("lhm:/mainboard", null, "Dell 054CCV", HardwareCategory.Motherboard, "LibreHardwareMonitor", true, now),
        };

        var readings = new List<HardwareSensorReading>
        {
            new("cpu-load", "lhm:/intelcpu/0", "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, 24.0, "%", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("cpu-c1t1", "lhm:/intelcpu/0", "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "CPU Core #1 Thread #1", HardwareSensorType.Load, 19.0, "%", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("cpu-max", "lhm:/intelcpu/0", "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "CPU Core Max", HardwareSensorType.Load, 45.0, "%", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("cpu-temp", "lhm:/intelcpu/0", "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "CPU Package", HardwareSensorType.Temperature, null, "°C", now, "LibreHardwareMonitor", SensorQuality.Unavailable, "MSR requires elevation"),
            new("cpu-clk", "lhm:/intelcpu/0", "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "CPU Core #1", HardwareSensorType.Clock, null, "MHz", now, "LibreHardwareMonitor", SensorQuality.Unavailable),
            new("gpu-load", "lhm:/gpu-intel/0", "Intel(R) Iris(R) Xe Graphics", HardwareCategory.Graphics, "D3D 3D", HardwareSensorType.Load, 12.0, "%", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("gpu-mem", "lhm:/gpu-intel/0", "Intel(R) Iris(R) Xe Graphics", HardwareCategory.Graphics, "D3D Shared Memory Used", HardwareSensorType.SmallData, 1536.0, "MB", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("gpu-bad", "lhm:/gpu-intel/0", "Intel(R) Iris(R) Xe Graphics", HardwareCategory.Graphics, "Bad Sensor", HardwareSensorType.Temperature, null, "°C", now, "LibreHardwareMonitor", SensorQuality.InvalidReading, "Out of range"),
            new("ram-used", "lhm:/ram", "Total Memory", HardwareCategory.Memory, "Memory Used", HardwareSensorType.Data, 12.4, "GB", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("ram-avail", "lhm:/ram", "Total Memory", HardwareCategory.Memory, "Memory Available", HardwareSensorType.Data, 19.6, "GB", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("ram-load", "lhm:/ram", "Total Memory", HardwareCategory.Memory, "Memory", HardwareSensorType.Load, 38.7, "%", now, "LibreHardwareMonitor", SensorQuality.Valid),
        };

        var snapshot = new HardwarePollSnapshot(now, "LibreHardwareMonitor", ProviderConnectionState.Connected, devices, readings);
        var storage = new StubStorageVolumeProvider(
        [
            new StorageVolumeInfo("C:\\", "OS", "NTFS", 512L * 1024 * 1024 * 1024, 210L * 1024 * 1024 * 1024),
        ]);
        var projection = new HardwareProjectionService(storage);

        var overview = projection.ProjectOverview(snapshot, _ => [], MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), isPollingRunning: true);
        var hardware = projection.ProjectHardware(snapshot, _ => [], MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), isPollingRunning: true);

        // Unavailable CPU temp & clock must show "—", NEVER "0".
        var cpuTempKpi = hardware.CpuKpis.Single(k => k.Id == "cpu-temp");
        Assert.Equal("—", cpuTempKpi.PrimaryValue);
        Assert.Equal(DataAvailabilityState.Unavailable, cpuTempKpi.State);

        var cpuClockKpi = hardware.CpuKpis.Single(k => k.Id == "cpu-clock");
        Assert.Equal("—", cpuClockKpi.PrimaryValue);
        Assert.Equal(DataAvailabilityState.Unavailable, cpuClockKpi.State);

        // Thermal chart must be empty with honest message (never fake 0°C points).
        Assert.Empty(overview.ThermalChart.PrimaryPoints);
        Assert.Contains("No supported sensor data found", overview.ThermalChart.EmptyMessage, StringComparison.Ordinal);

        // Core strip excludes "CPU Core Max" and formats "C1·T1".
        Assert.Single(hardware.CpuCoreLoads);
        Assert.Equal("C1·T1", hardware.CpuCoreLoads[0].Label);

        // Integrated GPU SmallData MB >= 1024 formats cleanly to GB.
        var gpuVramKpi = hardware.GpuKpis.Single(k => k.Id == "gpu-vram");
        Assert.Equal("1.50", gpuVramKpi.PrimaryValue);
        Assert.Equal("GB", gpuVramKpi.Unit);

        // Motherboard identity appears even with 0 exposed EC sensors.
        Assert.Equal("Dell 054CCV", hardware.MotherboardDeviceName);
        Assert.Contains(hardware.MotherboardSensors, s => s.ValueDisplay == "Dell 054CCV");
        Assert.Contains(hardware.MotherboardSensors, s => s.State == DataAvailabilityState.Unavailable);

        // Compatibility summary accurately buckets Available, Unavailable, Unsupported, and Errors.
        Assert.NotNull(hardware.CompatibilitySummary);
        Assert.True(hardware.CompatibilitySummary!.AvailableCount >= 7);
        Assert.True(hardware.CompatibilitySummary.UnavailableCount >= 3); // 2 CPU unavailable + Dell 054CCV 0-sensor device
        Assert.True(hardware.CompatibilitySummary.UnsupportedCount >= 1); // Fan control unsupported
        Assert.Equal(1, hardware.CompatibilitySummary.ErrorOrStaleCount); // gpu-bad InvalidReading
    }

    [Fact]
    public void StaleSnapshot_PropagatesStaleStateWhileRetainingLastValidReading()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var devices = new List<HardwareDeviceInfo>
        {
            new("cpu0", null, "Test CPU", HardwareCategory.Processor, "TestProvider", true, now),
        };
        var readings = new List<HardwareSensorReading>
        {
            new("cpu-load", "cpu0", "Test CPU", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, 41.0, "%", now, "TestProvider", SensorQuality.Stale, "Stale reading (timeout)"),
        };

        var snapshot = new HardwarePollSnapshot(now, "TestProvider", ProviderConnectionState.Error, devices, readings, IsStale: true, ErrorMessage: "Poll timeout");
        var projection = new HardwareProjectionService(new StubStorageVolumeProvider([]));

        var overview = projection.ProjectOverview(snapshot, _ => [], MonitoringPreset.Balanced, TimeSpan.FromSeconds(1), isPollingRunning: true);
        var hardware = projection.ProjectHardware(snapshot, _ => [], MonitoringPreset.Balanced, TimeSpan.FromSeconds(1), isPollingRunning: true);

        Assert.Equal(DataAvailabilityState.Stale, overview.Header.State);
        Assert.Equal(DataAvailabilityState.Stale, hardware.Header.State);
        Assert.Contains("STALE", overview.BannerChipText, StringComparison.OrdinalIgnoreCase);

        var cpuTile = overview.KpiMetrics.Single(k => k.Id == "cpu");
        Assert.Equal("41", cpuTile.PrimaryValue);
        Assert.Equal(DataAvailabilityState.Stale, cpuTile.State);
        Assert.Equal("Stale", cpuTile.StatusText);
    }

    [Fact]
    public void ZeroSupportedSensors_DisplaysNoSupportedSensorDataFoundState()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 5, 0, TimeSpan.Zero);
        var snapshot = new HardwarePollSnapshot(now, "UnavailableProvider", ProviderConnectionState.Connected, [], []);
        var projection = new HardwareProjectionService(new StubStorageVolumeProvider([]));

        var hardware = projection.ProjectHardware(snapshot, _ => [], MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), isPollingRunning: true);
        var cooling = projection.ProjectCooling(snapshot, isPollingRunning: true);

        Assert.Equal(DataAvailabilityState.Unavailable, hardware.Header.State);
        Assert.Contains("No supported sensor data found", hardware.Header.Message, StringComparison.Ordinal);
        Assert.All(hardware.CpuKpis.Where(k => k.Id != "cpu-threads"), k => Assert.Equal("—", k.PrimaryValue));
        Assert.Empty(cooling.Fans);
        Assert.Contains("No supported sensor data found", cooling.ControlCapabilityMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void NetworkInventoryCard_FiltersOutWindowsFilterPseudoAdapters()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 10, 0, TimeSpan.Zero);
        var devices = new List<HardwareDeviceInfo>
        {
            new("net-wfp", null, "Intel Wi-Fi 6 AX201-WFP 802.3 MAC Layer LightWeight Filter-0000", HardwareCategory.Network, "LibreHardwareMonitor", true, now),
            new("net-qos", null, "Intel Wi-Fi 6 AX201-QoS Packet Scheduler-0000", HardwareCategory.Network, "LibreHardwareMonitor", true, now),
            new("net-real", null, "Wi-Fi", HardwareCategory.Network, "LibreHardwareMonitor", true, now),
        };
        var readings = new List<HardwareSensorReading>
        {
            new("r-wfp", "net-wfp", devices[0].Name, HardwareCategory.Network, "Download Speed", HardwareSensorType.Throughput, 99.0, "MB/s", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("r-real", "net-real", "Wi-Fi", HardwareCategory.Network, "Download Speed", HardwareSensorType.Throughput, 4.25, "MB/s", now, "LibreHardwareMonitor", SensorQuality.Valid),
        };

        var snapshot = new HardwarePollSnapshot(now, "LibreHardwareMonitor", ProviderConnectionState.Connected, devices, readings);
        var projection = new HardwareProjectionService(new StubStorageVolumeProvider([]));

        var hardware = projection.ProjectHardware(snapshot, _ => [], MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), isPollingRunning: true);

        var netCard = hardware.InventoryCards.Single(c => c.Category == HardwareCategory.Network);
        Assert.Equal("Wi-Fi", netCard.DeviceName);
        Assert.Contains("4.25 MB/s", netCard.SummaryLine, StringComparison.Ordinal);
        Assert.DoesNotContain(hardware.CompatibilityEntries, e => e.DeviceName.Contains("WFP ", StringComparison.OrdinalIgnoreCase));
    }
}
