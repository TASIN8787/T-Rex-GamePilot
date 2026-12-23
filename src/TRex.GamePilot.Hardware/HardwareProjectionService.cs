using System.Globalization;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Models;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Pure provider-neutral projection layer that transforms a single HardwarePollSnapshot
/// into Overview, Hardware (7 tabs + Compatibility), and Cooling snapshots.
/// Never duplicates polling and never substitutes 0 for missing/unavailable readings.
/// </summary>
public sealed class HardwareProjectionService : IHardwareProjectionService
{
    private const double BytesPerGiB = 1024.0 * 1024.0 * 1024.0;
    private const double BytesPerTiB = BytesPerGiB * 1024.0;
    private const string NoSupportedDataMessage = "No supported sensor data found";

    private readonly IStorageVolumeProvider _storageVolumeProvider;
    private readonly ISystemHardwareInfoProvider? _systemInfoProvider;

    public HardwareProjectionService(
        IStorageVolumeProvider storageVolumeProvider,
        ISystemHardwareInfoProvider? systemInfoProvider = null)
    {
        _storageVolumeProvider = storageVolumeProvider ?? throw new ArgumentNullException(nameof(storageVolumeProvider));
        _systemInfoProvider = systemInfoProvider;
    }

    public OverviewSnapshot ProjectOverview(
        HardwarePollSnapshot snapshot,
        Func<string, IReadOnlyList<SensorHistoryPoint>> historyLookup,
        MonitoringPreset activePreset,
        TimeSpan pollingInterval,
        bool isPollingRunning)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(historyLookup);

        var header = BuildHeader(snapshot, activePreset, pollingInterval, isPollingRunning);
        var volumes = _storageVolumeProvider.GetFixedVolumes();
        var specs = _systemInfoProvider?.GetSystemSpecs();

        var cpuDevice = FindPrimaryDevice(snapshot.Devices, HardwareCategory.Processor);
        var gpuDevice = FindPrimaryGpuDevice(snapshot.Devices);
        var memDevice = FindPrimaryPhysicalMemoryDevice(snapshot.Devices);

        var cpuReadings = FilterByCategory(snapshot.Readings, HardwareCategory.Processor);
        var gpuReadings = FilterPrimaryGpuReadings(snapshot.Readings, gpuDevice);
        var memReadings = FilterPhysicalMemoryReadings(snapshot.Readings, memDevice);
        var storageReadings = FilterByCategory(snapshot.Readings, HardwareCategory.Storage);
        var fanReadings = snapshot.Readings.Where(r => r.SensorType == HardwareSensorType.Fan).ToList();

        var cpuLoad = FindCpuTotalLoad(cpuReadings);
        var cpuTemp = FindPrimaryTemperature(cpuReadings, "Package", "Tctl", "Tdie", "Core Average", "Core Max");
        var cpuClock = FindPrimaryClock(cpuReadings);
        var cpuPower = FindPrimaryPower(cpuReadings, "Package", "Total");

        var gpuLoad = FindGpuPrimaryLoad(gpuReadings);
        var gpuTemp = FindPrimaryTemperature(gpuReadings, "GPU Core", "Core", "Hot Spot");
        var gpuClock = FindPrimaryClock(gpuReadings);
        var gpuVramSummary = FormatGpuVramSummary(gpuReadings);

        var (ramUsedGb, ramAvailGb, ramLoadPct, ramUsedReading) = ExtractMemoryMetrics(memReadings);
        var ramTotalGb = (ramUsedGb.HasValue && ramAvailGb.HasValue) ? ramUsedGb.Value + ramAvailGb.Value : (double?)null;

        var cpuLoadHistory = ExtractNumericHistory(cpuLoad, historyLookup);
        var gpuLoadHistory = ExtractNumericHistory(gpuLoad, historyLookup);
        var cpuTempHistory = ExtractNumericHistory(cpuTemp, historyLookup);
        var gpuTempHistory = ExtractNumericHistory(gpuTemp, historyLookup);
        var ramHistory = ExtractNumericHistory(ramUsedReading, historyLookup);

        var cpuTile = BuildCpuOverviewTile(cpuDevice, specs?.Cpu, cpuLoad, cpuTemp, cpuClock, cpuPower, snapshot.IsStale, isPollingRunning, cpuLoadHistory);
        var gpuTile = BuildGpuOverviewTile(gpuDevice, gpuLoad, gpuTemp, gpuClock, gpuVramSummary, snapshot.IsStale, isPollingRunning, gpuLoadHistory);
        var ramTile = BuildMemoryOverviewTile(memDevice, specs?.Memory, ramUsedGb, ramTotalGb, ramLoadPct, ramUsedReading, snapshot.IsStale, isPollingRunning, ramHistory);
        var storageTile = BuildStorageOverviewTile(snapshot.Devices, specs?.Disks, storageReadings, volumes, snapshot.IsStale);

        var windowSeconds = Math.Max(30, (int)Math.Round(pollingInterval.TotalSeconds * 60));
        var utilChart = new ChartSeriesSnapshot(
            $"CPU & GPU Utilization (Last {windowSeconds}s)",
            $"CPU: {FormatCompactValue(cpuLoad)}",
            $"GPU: {FormatCompactValue(gpuLoad)}",
            "%",
            cpuLoadHistory,
            gpuLoadHistory,
            BuildChartEmptyMessage(cpuLoad, gpuLoad, isPollingRunning, "CPU or GPU utilization"));

        var thermalChart = new ChartSeriesSnapshot(
            $"System Temperatures (Last {windowSeconds}s)",
            $"CPU: {FormatCompactValue(cpuTemp)}",
            $"GPU: {FormatCompactValue(gpuTemp)}",
            "°C",
            cpuTempHistory,
            gpuTempHistory,
            BuildChartEmptyMessage(cpuTemp, gpuTemp, isPollingRunning, "CPU or GPU thermal"));

        var (validCount, unavailableCount) = CountPhysicalReadings(snapshot.Readings);

        var (bannerTitle, bannerDescription, bannerChip) = BuildOverviewBanner(snapshot, validCount, unavailableCount, isPollingRunning, header.LastRefreshLabel);

        var healthRows = BuildOverviewHealthRows(cpuTemp, gpuTemp, ramLoadPct, volumes, storageReadings, fanReadings, snapshot);
        var recentActivity = BuildOverviewActivity(snapshot, validCount, unavailableCount, activePreset, pollingInterval, isPollingRunning, header.LastRefreshLabel);

        return new OverviewSnapshot(
            Header: header,
            BannerTitle: bannerTitle,
            BannerDescription: bannerDescription,
            BannerChipText: bannerChip,
            KpiMetrics: [cpuTile, gpuTile, ramTile, storageTile],
            UtilizationChart: utilChart,
            ThermalChart: thermalChart,
            ActiveGameTitle: null,
            ActiveGameProfile: null,
            ActiveGameDuration: null,
            HealthRows: healthRows,
            RecentActivity: recentActivity);
    }

    public HardwareSnapshot ProjectHardware(
        HardwarePollSnapshot snapshot,
        Func<string, IReadOnlyList<SensorHistoryPoint>> historyLookup,
        MonitoringPreset activePreset,
        TimeSpan pollingInterval,
        bool isPollingRunning)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(historyLookup);

        var header = BuildHeader(snapshot, activePreset, pollingInterval, isPollingRunning);
        var refreshStamp = FormatLocalTime(snapshot.CapturedUtc, snapshot.Readings.Count > 0 || snapshot.Devices.Count > 0);
        var volumes = _storageVolumeProvider.GetFixedVolumes();
        var specs = _systemInfoProvider?.GetSystemSpecs();

        var cpuDevice = FindPrimaryDevice(snapshot.Devices, HardwareCategory.Processor);
        var gpuDevice = FindPrimaryGpuDevice(snapshot.Devices);
        var memDevice = FindPrimaryPhysicalMemoryDevice(snapshot.Devices);
        var mbDevice = FindPrimaryDevice(snapshot.Devices, HardwareCategory.Motherboard);
        var storageDevices = snapshot.Devices.Where(d => d.Category == HardwareCategory.Storage).ToList();
        var networkDevices = FilterPhysicalNetworkDevices(snapshot.Devices);

        var cpuReadings = FilterByCategory(snapshot.Readings, HardwareCategory.Processor);
        var gpuReadings = FilterPrimaryGpuReadings(snapshot.Readings, gpuDevice);
        var memReadings = FilterByCategory(snapshot.Readings, HardwareCategory.Memory);
        var physicalMemReadings = FilterPhysicalMemoryReadings(snapshot.Readings, memDevice);
        var storageReadings = FilterByCategory(snapshot.Readings, HardwareCategory.Storage);
        var mbReadings = FilterByCategory(snapshot.Readings, HardwareCategory.Motherboard);
        var fanReadings = snapshot.Readings.Where(r => r.SensorType == HardwareSensorType.Fan).ToList();
        var netReadings = FilterPhysicalNetworkReadings(snapshot.Readings, networkDevices);

        var inventoryCards = BuildInventoryCards(
            cpuDevice, specs?.Cpu, cpuReadings,
            gpuDevice, gpuReadings,
            memDevice, specs?.Memory, physicalMemReadings,
            storageDevices, specs?.Disks, storageReadings, volumes,
            mbDevice, mbReadings,
            fanReadings,
            networkDevices, netReadings,
            snapshot.IsStale, isPollingRunning);

        // CPU Detail Section
        var cpuLoad = FindCpuTotalLoad(cpuReadings);
        var cpuTemp = FindPrimaryTemperature(cpuReadings, "Package", "Tctl", "Tdie", "Core Average", "Core Max");
        var cpuClock = FindPrimaryClock(cpuReadings);
        var cpuPower = FindPrimaryPower(cpuReadings, "Package", "Total");
        var cpuCoreLoads = BuildCpuCoreLoads(cpuReadings);

        var cpuLoadHistory = ExtractNumericHistory(cpuLoad, historyLookup);
        var cpuTempHistory = ExtractNumericHistory(cpuTemp, historyLookup);
        var cpuClockHistory = ExtractNumericHistory(cpuClock, historyLookup);
        var cpuPowerHistory = ExtractNumericHistory(cpuPower, historyLookup);

        var physicalCores = specs?.Cpu is { PhysicalCores: > 0 } ? specs.Cpu.PhysicalCores : (int?)null;
        var logicalThreads = specs?.Cpu is { LogicalProcessors: > 0 } ? specs.Cpu.LogicalProcessors : Environment.ProcessorCount;
        var cpuCacheSuffix = BuildCpuSpecExtraLabel(specs?.Cpu);

        var cpuKpis = new List<MetricSnapshot>
        {
            BuildSingleSensorKpi("cpu-util", "Utilization", cpuDevice?.Name ?? "CPU Package", "\uE950", cpuLoad, "%", snapshot.IsStale, cpuLoadHistory),
            BuildSingleSensorKpi("cpu-temp", "Temperature", "Package / Die sensor", "\uE9CA", cpuTemp, "°C", snapshot.IsStale, cpuTempHistory,
                unavailableHint: "OEM/OS locked (HWiNFO64 optional)"),
            BuildClockKpi("cpu-clock", "Clock Speed", "Effective core clock", cpuClock, snapshot.IsStale, cpuClockHistory),
            BuildSingleSensorKpi("cpu-power", "Package Power", "RAPL / Power sensor", "\uE945", cpuPower, "W", snapshot.IsStale, cpuPowerHistory,
                unavailableHint: "RAPL MSR locked (HWiNFO64 optional)"),
            new(
                "cpu-cores",
                "Physical Cores",
                cpuDevice?.Name ?? "Topology",
                "\uE950",
                physicalCores.HasValue
                    ? physicalCores.Value.ToString(CultureInfo.InvariantCulture)
                    : cpuCoreLoads.Count > 0 ? cpuCoreLoads.Count.ToString(CultureInfo.InvariantCulture) : "—",
                physicalCores.HasValue ? "cores" : (cpuCoreLoads.Count > 0 ? "sensors" : ""),
                physicalCores.HasValue ? $"{physicalCores.Value} physical cores" : (cpuCoreLoads.Count > 0 ? "Per-core load sensors active" : "No per-core sensors exposed"),
                string.IsNullOrEmpty(cpuCacheSuffix) ? $"Source: {snapshot.ProviderName}" : cpuCacheSuffix,
                (physicalCores.HasValue || cpuCoreLoads.Count > 0) ? "LIVE" : "UNAVAILABLE",
                (physicalCores.HasValue || cpuCoreLoads.Count > 0) ? DataAvailabilityState.Normal : DataAvailabilityState.Unavailable,
                []),
            new(
                "cpu-threads",
                "Logical Processors",
                "Windows OS Topology",
                "\uE950",
                logicalThreads.ToString(CultureInfo.InvariantCulture),
                "threads",
                "Reported by Windows OS",
                "Standard-user read-only",
                "AVAILABLE",
                DataAvailabilityState.Normal,
                []),
        };

        var windowSeconds = Math.Max(30, (int)Math.Round(pollingInterval.TotalSeconds * 60));

        var cpuLoadChart = new ChartSeriesSnapshot(
            $"CPU Load History (Last {windowSeconds}s)",
            $"Package Load: {FormatCompactValue(cpuLoad)}",
            string.Empty,
            "%",
            cpuLoadHistory,
            [],
            BuildChartEmptyMessage(cpuLoad, null, isPollingRunning, "CPU load"));

        var cpuTempChart = new ChartSeriesSnapshot(
            $"CPU Temperature History (Last {windowSeconds}s)",
            $"Package Temp: {FormatCompactValue(cpuTemp)}",
            string.Empty,
            "°C",
            cpuTempHistory,
            [],
            BuildChartEmptyMessage(cpuTemp, null, isPollingRunning, "CPU temperature"));

        // GPU Detail Section
        var gpuLoad = FindGpuPrimaryLoad(gpuReadings);
        var gpuTemp = FindPrimaryTemperature(gpuReadings, "GPU Core", "Core", "Hot Spot");
        var gpuClock = FindPrimaryClock(gpuReadings);
        var gpuPower = FindPrimaryPower(gpuReadings, "GPU Package", "GPU Power", "Package", "Core");
        var gpuFan = gpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Fan && r.Quality == SensorQuality.Valid)
            ?? gpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Fan);
        var gpuVramLoad = FindGpuVramLoadOrSmallData(gpuReadings);

        var gpuLoadHistory = ExtractNumericHistory(gpuLoad, historyLookup);
        var gpuVramPercentReading = gpuReadings.FirstOrDefault(r =>
            r.SensorType == HardwareSensorType.Load &&
            r.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase) &&
            r.Quality == SensorQuality.Valid);
        var gpuVramHistory = ExtractNumericHistory(gpuVramPercentReading, historyLookup);
        var gpuTempHistory = ExtractNumericHistory(gpuTemp, historyLookup);
        var gpuVramKpiHistory = ExtractNumericHistory(gpuVramLoad, historyLookup);
        var gpuClockHistory = ExtractNumericHistory(gpuClock, historyLookup);
        var gpuPowerHistory = ExtractNumericHistory(gpuPower, historyLookup);
        var gpuFanHistory = ExtractNumericHistory(gpuFan, historyLookup);

        var gpuKpis = new List<MetricSnapshot>
        {
            BuildSingleSensorKpi("gpu-load", "GPU Load", gpuDevice?.Name ?? "3D Engine", "\uE7F4", gpuLoad, "%", snapshot.IsStale, gpuLoadHistory),
            BuildSingleSensorKpi("gpu-temp", "Core Temperature", "Die / Thermal sensor", "\uE9CA", gpuTemp, "°C", snapshot.IsStale, gpuTempHistory),
            BuildGpuMemoryKpi(gpuVramLoad, gpuReadings, snapshot.IsStale, gpuVramKpiHistory),
            BuildClockKpi("gpu-clock", "GPU Clock", "Core frequency", gpuClock, snapshot.IsStale, gpuClockHistory),
            BuildSingleSensorKpi("gpu-power", "GPU Power", "Board / Package draw", "\uE945", gpuPower, "W", snapshot.IsStale, gpuPowerHistory),
            BuildSingleSensorKpi("gpu-fan", "GPU Fan", "Integrated GPUs may omit fans", "\uE9CA", gpuFan, "RPM", snapshot.IsStale, gpuFanHistory),
        };

        var gpuLoadChart = new ChartSeriesSnapshot(
            $"GPU Load History (Last {windowSeconds}s)",
            $"GPU Load: {FormatCompactValue(gpuLoad)}",
            gpuVramPercentReading is not null ? $"VRAM: {FormatCompactValue(gpuVramPercentReading)}" : string.Empty,
            "%",
            gpuLoadHistory,
            gpuVramHistory,
            BuildChartEmptyMessage(gpuLoad, gpuVramPercentReading, isPollingRunning, "GPU utilization"));

        var gpuTempChart = new ChartSeriesSnapshot(
            $"GPU Temperature History (Last {windowSeconds}s)",
            $"Core Temp: {FormatCompactValue(gpuTemp)}",
            string.Empty,
            "°C",
            gpuTempHistory,
            [],
            BuildChartEmptyMessage(gpuTemp, null, isPollingRunning, "GPU temperature"));

        // Detailed sensor lists (only actually supported / reported readings + honest notes)
        var cpuSensorRows = ToSensorSnapshots(cpuReadings, refreshStamp, "\uE950");
        var gpuSensorRows = ToSensorSnapshots(gpuReadings, refreshStamp, "\uE7F4");
        var memSensorRows = BuildMemoryDetailRows(specs?.Memory, memReadings, refreshStamp);
        var storageRows = BuildStorageDetailRows(storageDevices, specs?.Disks, storageReadings, volumes, refreshStamp);
        var mbRows = BuildMotherboardDetailRows(mbDevice, mbReadings, refreshStamp);
        var (compatSummary, compatEntries) = BuildCompatibilityReport(snapshot, volumes, refreshStamp);

        var memoryHeaderName = FormatMemoryHeaderName(specs?.Memory, memDevice?.Name);
        var storageHeaderName = FormatStorageHeaderName(specs?.Disks, storageDevices, volumes);

        return new HardwareSnapshot(
            Header: header,
            InventoryCards: inventoryCards,
            CpuName: cpuDevice?.Name ?? "Processor (No device discovered)",
            CpuKpis: cpuKpis,
            CpuCoreLoads: cpuCoreLoads,
            CpuLoadChart: cpuLoadChart,
            CpuTempChart: cpuTempChart,
            CpuSensors: cpuSensorRows,
            GpuName: gpuDevice?.Name ?? "Graphics Adapter (No device discovered)",
            GpuKpis: gpuKpis,
            GpuLoadVramChart: gpuLoadChart,
            GpuTempChart: gpuTempChart,
            GpuSensors: gpuSensorRows,
            MemorySensors: memSensorRows,
            StorageDrives: storageRows,
            MotherboardSensors: mbRows,
            CompatibilityEntries: compatEntries,
            MemoryDeviceName: memoryHeaderName,
            StorageSummaryName: storageHeaderName,
            MotherboardDeviceName: mbDevice?.Name ?? "Motherboard (Identity Unavailable)",
            CompatibilitySummary: compatSummary);
    }

    public CoolingSnapshot ProjectCooling(HardwarePollSnapshot snapshot, bool isPollingRunning)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var fanReadings = snapshot.Readings
            .Where(r => r.SensorType == HardwareSensorType.Fan)
            .OrderByDescending(r => r.Quality == SensorQuality.Valid)
            .ThenBy(r => r.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var controlReadings = snapshot.Readings
            .Where(r => r.SensorType == HardwareSensorType.Control)
            .ToList();

        var validFans = fanReadings.Count(r => r.Quality == SensorQuality.Valid);
        var refreshStamp = FormatLocalTime(snapshot.CapturedUtc, snapshot.Readings.Count > 0);

        var fans = fanReadings.Select(f =>
        {
            var matchingDuty = controlReadings.FirstOrDefault(c =>
                string.Equals(c.DeviceId, f.DeviceId, StringComparison.Ordinal) &&
                string.Equals(c.Name, f.Name, StringComparison.OrdinalIgnoreCase));

            var rpmDisplay = f.Quality == SensorQuality.Valid && f.Value.HasValue
                ? $"{f.Value.Value.ToString("0", CultureInfo.InvariantCulture)} RPM"
                : "Unavailable";

            var dutyDisplay = matchingDuty is { Quality: SensorQuality.Valid, Value: not null }
                ? $"{matchingDuty.Value.Value.ToString("0", CultureInfo.InvariantCulture)}%"
                : "—";

            return new FanChannelSnapshot(
                f.SensorId,
                $"{f.DeviceName} — {f.Name}",
                rpmDisplay,
                dutyDisplay,
                $"{f.ProviderName} • {refreshStamp}",
                "Read-Only Monitoring",
                SupportsDirectControl: false,
                MapQualityToAvailability(f.Quality));
        }).ToList();

        var state = validFans > 0
            ? (snapshot.IsStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal)
            : DataAvailabilityState.Unavailable;

        var fanWord = validFans == 1 ? "fan channel" : "fan channels";
        var statusLabel = validFans > 0
            ? (snapshot.IsStale ? $"Stale • {validFans} {fanWord}" : $"{validFans} {fanWord} active")
            : "No fan RPM sensors";

        var message = validFans > 0
            ? $"Monitoring {validFans} {fanWord} via {snapshot.ProviderName}. Connect FanControl in Integrations for custom fan curves."
            : isPollingRunning
                ? $"{NoSupportedDataMessage} for fan RPM on this PC. Many laptops and OEM boards manage fans exclusively in firmware (BIOS/EC)."
                : "Hardware monitoring is paused. Resume monitoring to read fan speeds.";

        return new CoolingSnapshot(
            Header: new DataSourceHeader(
                state,
                statusLabel,
                snapshot.ProviderName,
                message,
                IsDesignPreview: false,
                LastRefreshLabel: refreshStamp),
            ActivePreset: "BIOS / VBIOS Default (Read-Only)",
            DirectControlSupported: false,
            ControlCapabilityMessage: message,
            FailSafeDescription: "Hardware remains safely managed by motherboard BIOS / VBIOS thermal curves. T-Rex GamePilot never writes fan registers without verified controller support.",
            Fans: fans,
            CurvePoints: [],
            MinSpeedDisplay: "—",
            TargetTempDisplay: "—",
            MaxSpeedDisplay: "—",
            HysteresisDisplay: "—",
            ResponseTimeDisplay: "—");
    }

    public static bool IsPseudoNetworkAdapter(string deviceName) =>
        HardwareSensorHelper.IsPseudoNetworkAdapter(deviceName);

    public static (int ValidCount, int UnavailableCount) CountPhysicalReadings(IReadOnlyList<HardwareSensorReading> readings)
    {
        var valid = 0;
        var unavailable = 0;
        foreach (var r in readings)
        {
            if (r.Category == HardwareCategory.Network && IsPseudoNetworkAdapter(r.DeviceName))
            {
                continue;
            }

            if (r.Quality == SensorQuality.Valid)
            {
                valid++;
            }
            else if (r.Quality is SensorQuality.Unavailable or SensorQuality.PermissionRestricted)
            {
                unavailable++;
            }
        }

        return (valid, unavailable);
    }

    public static int CountTotalPhysicalReadings(IReadOnlyList<HardwareSensorReading> readings)
    {
        var total = 0;
        foreach (var r in readings)
        {
            if (r.Category == HardwareCategory.Network && IsPseudoNetworkAdapter(r.DeviceName))
            {
                continue;
            }

            total++;
        }

        return total;
    }

    private static DataSourceHeader BuildHeader(
        HardwarePollSnapshot snapshot,
        MonitoringPreset activePreset,
        TimeSpan pollingInterval,
        bool isPollingRunning)
    {
        var (validCount, _) = CountPhysicalReadings(snapshot.Readings);
        var totalCount = CountTotalPhysicalReadings(snapshot.Readings);
        var hasData = totalCount > 0 || snapshot.Devices.Count > 0;
        var refreshStamp = FormatLocalTime(snapshot.CapturedUtc, hasData);
        var samplingLabel = $"{FormatPresetName(activePreset)} ({pollingInterval.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)}s)";

        if (!isPollingRunning && !hasData)
        {
            return new DataSourceHeader(
                DataAvailabilityState.Unavailable,
                "Paused",
                snapshot.ProviderName,
                "Hardware monitoring is paused. Click Refresh Sensors or enable live monitoring in Settings.",
                IsDesignPreview: false,
                LastRefreshLabel: "Paused",
                SamplingLabel: $"{samplingLabel} • Paused");
        }

        if (snapshot.ProviderState == ProviderConnectionState.Connecting)
        {
            return new DataSourceHeader(
                DataAvailabilityState.Loading,
                "Connecting...",
                snapshot.ProviderName,
                "Discovering available hardware sensors...",
                IsDesignPreview: false,
                LastRefreshLabel: "Connecting...",
                SamplingLabel: samplingLabel);
        }

        if (snapshot.ProviderState == ProviderConnectionState.PermissionRequired)
        {
            return new DataSourceHeader(
                DataAvailabilityState.PermissionRequired,
                "Restricted",
                snapshot.ProviderName,
                snapshot.ErrorMessage ?? "Windows permissions restricted sensor access.",
                IsDesignPreview: false,
                LastRefreshLabel: refreshStamp,
                SamplingLabel: samplingLabel);
        }

        if (snapshot.IsStale)
        {
            return new DataSourceHeader(
                DataAvailabilityState.Stale,
                $"Stale • {refreshStamp}",
                snapshot.ProviderName,
                snapshot.ErrorMessage ?? "Latest sensor poll timed out; showing the last valid values until recovery.",
                IsDesignPreview: false,
                LastRefreshLabel: $"Stale ({refreshStamp})",
                SamplingLabel: samplingLabel);
        }

        if (snapshot.ProviderState == ProviderConnectionState.Error && validCount == 0)
        {
            return new DataSourceHeader(
                DataAvailabilityState.Error,
                "Sensor error",
                snapshot.ProviderName,
                snapshot.ErrorMessage ?? "Could not read hardware sensors. Try Refresh Sensors or check Sensor Compatibility.",
                IsDesignPreview: false,
                LastRefreshLabel: refreshStamp,
                SamplingLabel: samplingLabel);
        }

        if (validCount == 0)
        {
            return new DataSourceHeader(
                DataAvailabilityState.Unavailable,
                "No sensors",
                snapshot.ProviderName,
                $"{NoSupportedDataMessage} from {snapshot.ProviderName}. Check Sensor Compatibility for details.",
                IsDesignPreview: false,
                LastRefreshLabel: refreshStamp,
                SamplingLabel: samplingLabel);
        }

        var sensorWord = validCount == 1 ? "sensor" : "sensors";
        return new DataSourceHeader(
            DataAvailabilityState.Normal,
            isPollingRunning ? $"{validCount} {sensorWord} • {samplingLabel}" : $"Paused • {validCount} {sensorWord}",
            snapshot.ProviderName,
            $"{validCount} of {totalCount} sensors active via {snapshot.ProviderName} • Updated {refreshStamp}.",
            IsDesignPreview: false,
            LastRefreshLabel: refreshStamp,
            SamplingLabel: isPollingRunning ? samplingLabel : $"{samplingLabel} • Paused");
    }

    private static (string Title, string Description, string ChipText) BuildOverviewBanner(
        HardwarePollSnapshot snapshot,
        int validCount,
        int unavailableCount,
        bool isPollingRunning,
        string? lastRefreshLabel)
    {
        if (snapshot.IsStale)
        {
            return (
                "Telemetry readings are stale",
                snapshot.ErrorMessage ?? "The latest poll failed; retrying automatically while holding the last valid values.",
                "Stale");
        }

        if (snapshot.ProviderState == ProviderConnectionState.Error && validCount == 0)
        {
            return (
                "Unable to read hardware sensors",
                snapshot.ErrorMessage ?? "Click Refresh or open Sensor Compatibility to inspect provider status.",
                "Error");
        }

        if (validCount > 0)
        {
            var sensorWord = validCount == 1 ? "sensor" : "sensors";
            var title = isPollingRunning
                ? "System healthy"
                : "Monitoring paused";
            var unavailableNote = unavailableCount > 0
                ? $"  •  {unavailableCount} unavailable"
                : string.Empty;

            return (
                title,
                $"{validCount} {sensorWord} active via {snapshot.ProviderName}{unavailableNote}  •  Updated {lastRefreshLabel ?? "just now"}",
                isPollingRunning ? string.Empty : "Paused");
        }

        return (
            isPollingRunning ? "Connecting to hardware sensors..." : "Hardware monitoring paused",
            isPollingRunning
                ? "Scanning supported CPU, GPU, memory, and drive sensors."
                : "Enable monitoring in Settings or click Refresh to sample on demand.",
            isPollingRunning ? "Connecting" : "Paused");
    }

    private static MetricSnapshot BuildCpuOverviewTile(
        HardwareDeviceInfo? device,
        CpuTopologyInfo? cpuTopology,
        HardwareSensorReading? load,
        HardwareSensorReading? temp,
        HardwareSensorReading? clock,
        HardwareSensorReading? power,
        bool isStale,
        bool isPollingRunning,
        IReadOnlyList<double> sparklinePoints)
    {
        var state = ResolveMetricState(load, isStale, isPollingRunning);
        var isDisplayable = HasDisplayableNumericValue(load);
        var primary = FormatNumericOnly(load, "0");
        var subtitle = device?.Name ?? "Processor";

        var secondary = temp is { Quality: SensorQuality.Valid }
            ? $"Temp {FormatCompactValue(temp)}"
            : clock is { Quality: SensorQuality.Valid }
                ? FormatClockCompact(clock)
                : load is { Quality: SensorQuality.Valid }
                    ? "Package load"
                    : FormatUnavailableReason(load, isPollingRunning);

        var footerParts = new List<string>(3);
        if (cpuTopology is { PhysicalCores: > 0 })
        {
            footerParts.Add($"{cpuTopology.PhysicalCores}C/{cpuTopology.LogicalProcessors}T");
        }

        if (clock is { Quality: SensorQuality.Valid })
        {
            footerParts.Add(FormatClockCompact(clock));
        }

        if (temp is { Quality: SensorQuality.Valid })
        {
            footerParts.Add(FormatCompactValue(temp));
        }

        if (power is { Quality: SensorQuality.Valid, Value: > 0 })
        {
            footerParts.Add(FormatCompactValue(power));
        }

        var footer = footerParts.Count > 0
            ? string.Join("  •  ", footerParts)
            : "Temp & clock unavailable";

        return new MetricSnapshot(
            "cpu",
            "CPU",
            subtitle,
            "\uE950",
            primary,
            isDisplayable ? "%" : "",
            secondary,
            footer,
            FormatChipState(state),
            state,
            sparklinePoints);
    }

    private static MetricSnapshot BuildGpuOverviewTile(
        HardwareDeviceInfo? device,
        HardwareSensorReading? load,
        HardwareSensorReading? temp,
        HardwareSensorReading? clock,
        string vramSummary,
        bool isStale,
        bool isPollingRunning,
        IReadOnlyList<double> sparklinePoints)
    {
        var state = ResolveMetricState(load, isStale, isPollingRunning);
        var isDisplayable = HasDisplayableNumericValue(load);
        var primary = FormatNumericOnly(load, "0");
        var subtitle = device?.Name ?? "Graphics";

        var secondary = !string.IsNullOrWhiteSpace(vramSummary) && vramSummary != "—"
            ? $"VRAM {vramSummary}"
            : load is { Quality: SensorQuality.Valid }
                ? "3D engine load"
                : FormatUnavailableReason(load, isPollingRunning);

        var footerParts = new List<string>(3);
        if (temp is { Quality: SensorQuality.Valid })
        {
            footerParts.Add(FormatCompactValue(temp));
        }

        if (clock is { Quality: SensorQuality.Valid })
        {
            footerParts.Add(FormatClockCompact(clock));
        }

        if (!string.IsNullOrWhiteSpace(vramSummary) && vramSummary != "—")
        {
            footerParts.Add($"VRAM {vramSummary}");
        }

        var footer = footerParts.Count > 0
            ? string.Join("  •  ", footerParts)
            : "Graphics sensor active";

        return new MetricSnapshot(
            "gpu",
            "GPU",
            subtitle,
            "\uE7F4",
            primary,
            isDisplayable ? "%" : "",
            secondary,
            footer,
            FormatChipState(state),
            state,
            sparklinePoints);
    }

    private static MetricSnapshot BuildMemoryOverviewTile(
        HardwareDeviceInfo? device,
        SystemMemoryInfo? memInfo,
        double? usedGb,
        double? totalGb,
        double? loadPct,
        HardwareSensorReading? usedReading,
        bool isStale,
        bool isPollingRunning,
        IReadOnlyList<double> sparklinePoints)
    {
        var hasValid = usedGb.HasValue && totalGb.HasValue && totalGb.Value > 0;
        var state = hasValid
            ? (isStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal)
            : ResolveMetricState(usedReading, isStale, isPollingRunning);

        var primary = usedGb.HasValue ? usedGb.Value.ToString("0.0", CultureInfo.InvariantCulture) : "—";
        var unit = usedGb.HasValue ? "GB" : "";
        var totalLabel = totalGb.HasValue ? $"{totalGb.Value.ToString("0.0", CultureInfo.InvariantCulture)} GB" : "—";
        var pctLabel = loadPct.HasValue ? $"{loadPct.Value.ToString("0", CultureInfo.InvariantCulture)}% used" : "—";

        var secondary = hasValid
            ? $"{pctLabel} of {totalLabel}"
            : FormatUnavailableReason(usedReading, isPollingRunning);

        var subtitle = FormatMemoryCompactSpec(memInfo) ?? device?.Name ?? "System Memory";

        var availGb = (usedGb.HasValue && totalGb.HasValue) ? Math.Max(0, totalGb.Value - usedGb.Value) : (double?)null;
        var busPart = !string.IsNullOrWhiteSpace(memInfo?.ChannelSummary)
            ? memInfo.ChannelSummary
            : $"{totalLabel} total";
        var footer = availGb.HasValue
            ? $"{availGb.Value.ToString("0.0", CultureInfo.InvariantCulture)} GB free  •  {busPart}"
            : "Physical memory unavailable";

        var effectivePct = loadPct ?? (hasValid ? (usedGb!.Value / totalGb!.Value) * 100.0 : (double?)null);

        return new MetricSnapshot(
            "ram",
            "Memory",
            subtitle,
            "\uE964",
            primary,
            unit,
            secondary,
            footer,
            FormatChipState(state),
            state,
            sparklinePoints,
            effectivePct);
    }

    private static MetricSnapshot BuildStorageOverviewTile(
        IReadOnlyList<HardwareDeviceInfo> devices,
        IReadOnlyList<PhysicalDiskInfo>? disks,
        IReadOnlyList<HardwareSensorReading> storageReadings,
        IReadOnlyList<StorageVolumeInfo> volumes,
        bool isStale)
    {
        var smartTemp = FindPrimaryTemperature(storageReadings, "Temperature", "Drive");
        var diskActivity = ExtractBusiestDiskActivity(storageReadings);

        if (volumes.Count > 0)
        {
            var totalBytes = volumes.Sum(v => v.TotalBytes);
            var freeBytes = volumes.Sum(v => v.AvailableFreeBytes);
            var usedBytes = Math.Max(0, totalBytes - freeBytes);
            var usedPct = totalBytes > 0 ? (usedBytes * 100.0) / totalBytes : 0.0;

            var useTbTotal = totalBytes >= BytesPerTiB;
            var useTbFree = freeBytes >= BytesPerTiB;
            var primaryFree = useTbFree
                ? (freeBytes / BytesPerTiB).ToString("0.00", CultureInfo.InvariantCulture)
                : (freeBytes / BytesPerGiB).ToString("0.0", CultureInfo.InvariantCulture);
            var freeUnit = useTbFree ? "TB free" : "GB free";

            var usedDisplay = usedBytes >= BytesPerTiB
                ? $"{(usedBytes / BytesPerTiB).ToString("0.00", CultureInfo.InvariantCulture)} TB"
                : $"{(usedBytes / BytesPerGiB).ToString("0.0", CultureInfo.InvariantCulture)} GB";
            var totalDisplay = useTbTotal
                ? $"{(totalBytes / BytesPerTiB).ToString("0.00", CultureInfo.InvariantCulture)} TB"
                : $"{(totalBytes / BytesPerGiB).ToString("0.0", CultureInfo.InvariantCulture)} GB";
            var freeDisplay = useTbFree
                ? $"{(freeBytes / BytesPerTiB).ToString("0.00", CultureInfo.InvariantCulture)} TB free"
                : $"{(freeBytes / BytesPerGiB).ToString("0.0", CultureInfo.InvariantCulture)} GB free";

            var primaryVolume = volumes[0];
            var primaryModel = disks is { Count: > 0 } ? disks[0].Model : null;
            var subtitle = volumes.Count == 1
                ? (!string.IsNullOrWhiteSpace(primaryModel)
                    ? $"{primaryVolume.RootPath.TrimEnd('\\')} {primaryModel}"
                    : $"{primaryVolume.RootPath.TrimEnd('\\')} {primaryVolume.VolumeLabel} ({primaryVolume.DriveFormat})")
                : $"{volumes.Count} Fixed Drives ({primaryVolume.RootPath.TrimEnd('\\')} + {volumes.Count - 1})";

            var speedNote = diskActivity is not null
                ? $"R {FormatThroughputCompact(diskActivity.Value.ReadMbPerSec)} / W {FormatThroughputCompact(diskActivity.Value.WriteMbPerSec)}"
                : smartTemp is { Quality: SensorQuality.Valid }
                    ? FormatCompactValue(smartTemp)
                    : string.Empty;

            var footer = string.IsNullOrEmpty(speedNote)
                ? freeDisplay
                : $"{freeDisplay}  •  {speedNote}";

            return new MetricSnapshot(
                "storage",
                "Storage",
                subtitle,
                "\uEDA2",
                primaryFree,
                freeUnit,
                $"{usedDisplay} used of {totalDisplay} ({usedPct.ToString("0", CultureInfo.InvariantCulture)}%)",
                footer,
                string.Empty,
                DataAvailabilityState.Normal,
                [],
                usedPct);
        }

        var storageDevice = devices.FirstOrDefault(d => d.Category == HardwareCategory.Storage);
        var state = smartTemp is { Quality: SensorQuality.Valid }
            ? (isStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal)
            : DataAvailabilityState.Unavailable;

        return new MetricSnapshot(
            "storage",
            "Storage",
            storageDevice?.Name ?? "Storage Drives",
            "\uEDA2",
            "—",
            "",
            NoSupportedDataMessage,
            $"S.M.A.R.T. Temp: {FormatCompactValue(smartTemp)}",
            FormatChipState(state),
            state,
            []);
    }

    private static List<SensorReadingSnapshot> BuildOverviewHealthRows(
        HardwareSensorReading? cpuTemp,
        HardwareSensorReading? gpuTemp,
        double? ramLoadPct,
        IReadOnlyList<StorageVolumeInfo> volumes,
        IReadOnlyList<HardwareSensorReading> storageReadings,
        IReadOnlyList<HardwareSensorReading> fanReadings,
        HardwarePollSnapshot snapshot)
    {
        var tempDisplay = (cpuTemp?.Quality == SensorQuality.Valid, gpuTemp?.Quality == SensorQuality.Valid) switch
        {
            (true, true) => $"{FormatCompactValue(cpuTemp)} / {FormatCompactValue(gpuTemp)}",
            (true, false) => $"CPU {FormatCompactValue(cpuTemp)}",
            (false, true) => $"GPU {FormatCompactValue(gpuTemp)}",
            _ => "Unavailable",
        };
        var tempState = (cpuTemp?.Quality == SensorQuality.Valid || gpuTemp?.Quality == SensorQuality.Valid)
            ? (snapshot.IsStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal)
            : DataAvailabilityState.Unavailable;

        var ramDisplay = ramLoadPct.HasValue ? $"{ramLoadPct.Value.ToString("0", CultureInfo.InvariantCulture)}%" : "Unavailable";
        var ramSource = ramLoadPct.HasValue
            ? (ramLoadPct.Value >= 85 ? "High memory usage" : "Healthy headroom")
            : "Memory sensor unavailable";

        var minFreePct = volumes.Count > 0
            ? volumes.Min(v => v.TotalBytes > 0 ? (v.AvailableFreeBytes * 100.0) / v.TotalBytes : 0.0)
            : (double?)null;
        var smartTempCount = storageReadings.Count(r => r.SensorType == HardwareSensorType.Temperature && r.Quality == SensorQuality.Valid);
        var hasLiveDiskIo = storageReadings.Any(r => r.SensorType == HardwareSensorType.Throughput && r.Quality == SensorQuality.Valid);
        var diskDisplay = minFreePct.HasValue ? $"{minFreePct.Value.ToString("0", CultureInfo.InvariantCulture)}% free" : "Unavailable";
        var diskSource = minFreePct.HasValue
            ? (smartTempCount > 0
                ? $"{smartTempCount} drive temp sensor(s) active"
                : hasLiveDiskIo ? "Capacity & live I/O active" : "Drive capacity active")
            : "No storage sensors available";

        var validFans = fanReadings.Count(r => r.Quality == SensorQuality.Valid);
        var fanDisplay = validFans > 0 ? $"{validFans} active" : "Unavailable";

        return
        [
            new("health-temp", "System", "Temperatures", tempDisplay, "",
                tempState == DataAvailabilityState.Normal ? snapshot.ProviderName : "Not exposed by hardware",
                tempState, "\uE9CA"),
            new("health-ram", "System", "Memory Pressure", ramDisplay, "", ramSource,
                ramLoadPct.HasValue ? DataAvailabilityState.Normal : DataAvailabilityState.Unavailable, "\uE964"),
            new("health-disk", "System", "Storage Headroom", diskDisplay, "", diskSource,
                minFreePct.HasValue ? DataAvailabilityState.Normal : DataAvailabilityState.Unavailable, "\uEDA2"),
            new("health-fans", "System", "Fan Telemetry", fanDisplay, "",
                validFans > 0 ? "Fan speed monitoring active" : "No fan RPM sensors detected",
                validFans > 0 ? DataAvailabilityState.Normal : DataAvailabilityState.Unavailable, "\uE9CA"),
        ];
    }

    private static List<ActivityEventSnapshot> BuildOverviewActivity(
        HardwarePollSnapshot snapshot,
        int validCount,
        int unavailableCount,
        MonitoringPreset preset,
        TimeSpan interval,
        bool isPollingRunning,
        string? lastRefreshLabel)
    {
        var sensorWord = validCount == 1 ? "sensor" : "sensors";
        var items = new List<ActivityEventSnapshot>
        {
            new(
                isPollingRunning ? "Hardware monitoring active" : "Hardware monitoring paused",
                $"{validCount} {sensorWord} via {snapshot.ProviderName} • {FormatPresetName(preset)} ({interval.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)}s).",
                lastRefreshLabel ?? "Idle",
                snapshot.IsStale ? DiagnosticSeverity.Warning : validCount > 0 ? DiagnosticSeverity.Healthy : DiagnosticSeverity.Information),
        };

        if (!string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
        {
            items.Add(new ActivityEventSnapshot(
                "Hardware provider notice",
                snapshot.ErrorMessage,
                lastRefreshLabel ?? "Now",
                DiagnosticSeverity.Warning));
        }

        items.Add(new ActivityEventSnapshot(
            "Local data storage ready",
            "Profiles, preferences, and session history are stored locally on this PC.",
            "Local",
            DiagnosticSeverity.Information));

        return items;
    }

    private static List<HardwareComponentCard> BuildInventoryCards(
        HardwareDeviceInfo? cpuDevice,
        CpuTopologyInfo? cpuTopology,
        List<HardwareSensorReading> cpuReadings,
        HardwareDeviceInfo? gpuDevice,
        List<HardwareSensorReading> gpuReadings,
        HardwareDeviceInfo? memDevice,
        SystemMemoryInfo? memInfo,
        List<HardwareSensorReading> physicalMemReadings,
        List<HardwareDeviceInfo> storageDevices,
        IReadOnlyList<PhysicalDiskInfo>? disks,
        List<HardwareSensorReading> storageReadings,
        IReadOnlyList<StorageVolumeInfo> volumes,
        HardwareDeviceInfo? mbDevice,
        List<HardwareSensorReading> mbReadings,
        List<HardwareSensorReading> fanReadings,
        List<HardwareDeviceInfo> networkDevices,
        List<HardwareSensorReading> netReadings,
        bool isStale,
        bool isPollingRunning)
    {
        var cpuLoad = FindCpuTotalLoad(cpuReadings);
        var cpuClock = FindPrimaryClock(cpuReadings);
        var cpuTemp = FindPrimaryTemperature(cpuReadings, "Package", "Tctl", "Tdie", "Core Average");
        var cpuPower = FindPrimaryPower(cpuReadings, "Package", "Total");
        var cpuValid = cpuReadings.Count(r => r.Quality == SensorQuality.Valid);
        var cpuState = ResolveCategoryState(cpuValid, cpuDevice is not null, isStale, isPollingRunning);

        var gpuLoad = FindGpuPrimaryLoad(gpuReadings);
        var gpuTemp = FindPrimaryTemperature(gpuReadings, "GPU Core", "Core", "Hot Spot");
        var gpuValid = gpuReadings.Count(r => r.Quality == SensorQuality.Valid);
        var gpuState = ResolveCategoryState(gpuValid, gpuDevice is not null, isStale, isPollingRunning);

        var (ramUsed, ramAvail, ramPct, _) = ExtractMemoryMetrics(physicalMemReadings);
        var ramTotal = (ramUsed.HasValue && ramAvail.HasValue) ? ramUsed.Value + ramAvail.Value : (double?)null;
        var memValid = physicalMemReadings.Count(r => r.Quality == SensorQuality.Valid);
        var memState = ResolveCategoryState(memValid, memDevice is not null, isStale, isPollingRunning);

        var storageValid = storageReadings.Count(r => r.Quality == SensorQuality.Valid);
        var diskActivity = ExtractBusiestDiskActivity(storageReadings);
        var storageState = volumes.Count > 0 || storageValid > 0
            ? (isStale && volumes.Count == 0 ? DataAvailabilityState.Stale : DataAvailabilityState.Normal)
            : DataAvailabilityState.Unavailable;
        var freeGbSum = volumes.Count > 0 ? volumes.Sum(v => v.AvailableFreeBytes) / BytesPerGiB : 0.0;
        var totalGbSum = volumes.Count > 0 ? volumes.Sum(v => v.TotalBytes) / BytesPerGiB : 0.0;
        var storageSummary = volumes.Count > 0
            ? diskActivity is not null
                ? $"Free: {freeGbSum.ToString("0.0", CultureInfo.InvariantCulture)} / {totalGbSum.ToString("0.0", CultureInfo.InvariantCulture)} GB  •  R {FormatThroughputCompact(diskActivity.Value.ReadMbPerSec)} / W {FormatThroughputCompact(diskActivity.Value.WriteMbPerSec)}"
                : $"Free: {freeGbSum.ToString("0.0", CultureInfo.InvariantCulture)} / {totalGbSum.ToString("0.0", CultureInfo.InvariantCulture)} GB ({volumes.Count} fixed volume(s))"
            : $"Storage Sensors: {storageValid}";

        var mbValid = mbReadings.Count(r => r.Quality == SensorQuality.Valid);
        var mbState = mbValid > 0
            ? (isStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal)
            : DataAvailabilityState.Unavailable;

        var fanValid = fanReadings.Count(r => r.Quality == SensorQuality.Valid);
        var coolingState = fanValid > 0
            ? (isStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal)
            : DataAvailabilityState.Unavailable;
        var firstFan = fanReadings.FirstOrDefault(r => r.Quality == SensorQuality.Valid);

        var netValid = netReadings.Count(r => r.Quality == SensorQuality.Valid);
        var netState = netValid > 0
            ? (isStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal)
            : DataAvailabilityState.Unavailable;
        var netDown = netReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Throughput && r.Name.Contains("Download", StringComparison.OrdinalIgnoreCase) && r.Quality == SensorQuality.Valid);
        var netUp = netReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Throughput && r.Name.Contains("Upload", StringComparison.OrdinalIgnoreCase) && r.Quality == SensorQuality.Valid);

        var cpuTopoText = cpuTopology is { PhysicalCores: > 0 }
            ? $"{cpuTopology.PhysicalCores} cores / {cpuTopology.LogicalProcessors} threads"
            : $"{Environment.ProcessorCount} logical threads";

        var cpuSummaryLine = cpuPower is { Quality: SensorQuality.Valid, Value: > 0 }
            ? $"Load: {FormatCompactValue(cpuLoad)}  •  Clock: {FormatClockCompact(cpuClock)}  •  Temp: {FormatCompactValue(cpuTemp)}  •  Power: {FormatCompactValue(cpuPower)}"
            : $"Load: {FormatCompactValue(cpuLoad)}  •  Clock: {FormatClockCompact(cpuClock)}  •  Temp: {FormatCompactValue(cpuTemp)}";

        var memCardName = FormatMemoryCompactSpec(memInfo) ?? memDevice?.Name ?? "System Memory";
        var memDetailLine = memInfo is { PopulatedSlots: > 0 }
            ? $"{memInfo.ChannelSummary}  •  {memInfo.PopulatedSlots}/{memInfo.TotalSlots} slots  •  {memValid} live sensors"
            : $"{memValid} physical memory sensor(s) active";

        var primaryStorageName = storageDevices.Count > 0
            ? storageDevices[0].Name
            : disks is { Count: > 0 }
                ? disks[0].Model
                : volumes.Count > 0 ? $"{volumes[0].RootPath.TrimEnd('\\')} ({volumes[0].VolumeLabel})" : "Storage Drives";

        var storageDetailLine = diskActivity is not null
            ? $"Active {diskActivity.Value.ActivePercent.ToString("0", CultureInfo.InvariantCulture)}% ({diskActivity.Value.DriveName}) • {volumes.Count} volume(s)"
            : storageValid > 0
                ? $"{storageValid} storage sensor(s) active + OS DriveInfo"
                : "OS volume capacity active • S.M.A.R.T. unavailable as standard user";

        return
        [
            new(
                HardwareCategory.Processor,
                "CPU",
                cpuDevice?.Name ?? "No processor discovered",
                cpuSummaryLine,
                $"{cpuTopoText}  •  {cpuValid} of {cpuReadings.Count} sensors valid",
                FormatChipState(cpuState),
                cpuState,
                "\uE950"),
            new(
                HardwareCategory.Graphics,
                "GPU",
                gpuDevice?.Name ?? "No graphics adapter discovered",
                $"Load: {FormatCompactValue(gpuLoad)}  •  Temp: {FormatCompactValue(gpuTemp)}  •  VRAM: {FormatGpuVramSummary(gpuReadings)}",
                $"{gpuValid} of {gpuReadings.Count} sensors valid  •  Read-only telemetry",
                FormatChipState(gpuState),
                gpuState,
                "\uE7F4"),
            new(
                HardwareCategory.Memory,
                "Memory",
                memCardName,
                ramUsed.HasValue && ramTotal.HasValue
                    ? $"Used: {ramUsed.Value.ToString("0.0", CultureInfo.InvariantCulture)} / {ramTotal.Value.ToString("0.0", CultureInfo.InvariantCulture)} GB  •  Load: {(ramPct.HasValue ? $"{ramPct.Value.ToString("0", CultureInfo.InvariantCulture)}%" : "—")}"
                    : "Used: — / —  •  Load: —",
                memDetailLine,
                FormatChipState(memState),
                memState,
                "\uE964"),
            new(
                HardwareCategory.Storage,
                "Storage",
                primaryStorageName,
                storageSummary,
                storageDetailLine,
                FormatChipState(storageState),
                storageState,
                "\uEDA2"),
            new(
                HardwareCategory.Motherboard,
                "Motherboard",
                mbDevice?.Name ?? "Motherboard (Identity Unavailable)",
                mbValid > 0 ? $"{mbValid} chipset / voltage sensor(s) reporting" : "OEM EC / SuperIO sensors unavailable in standard-user mode",
                mbDevice is not null ? $"Board detected • {mbValid} of {mbReadings.Count} sensors valid" : "No board sensors exposed",
                FormatChipState(mbState),
                mbState,
                "\uE964"),
            new(
                HardwareCategory.Cooling,
                "Cooling",
                fanValid > 0 ? $"{fanValid} Fan Channel(s)" : "Cooling Sensors (Read-Only)",
                firstFan is not null ? $"{firstFan.Name}: {FormatCompactValue(firstFan)}" : "No fan RPM sensors exposed by hardware/EC",
                "Read-only monitoring • Direct fan control disabled",
                FormatChipState(coolingState),
                coolingState,
                "\uE9CA"),
            new(
                HardwareCategory.Network,
                "Network",
                networkDevices.Count > 0 ? networkDevices[0].Name : "Network Adapters",
                $"Down: {FormatCompactValue(netDown)}  •  Up: {FormatCompactValue(netUp)}",
                networkDevices.Count > 0
                    ? $"{networkDevices.Count} physical adapter(s) • {netValid} active sensors"
                    : "No physical network sensors active",
                FormatChipState(netState),
                netState,
                "\uE701"),
        ];
    }

    private static List<CoreLoadPoint> BuildCpuCoreLoads(IReadOnlyList<HardwareSensorReading> cpuReadings)
    {
        var coreSensors = cpuReadings
            .Where(r => r.SensorType == HardwareSensorType.Load
                && !r.Name.Contains("Total", StringComparison.OrdinalIgnoreCase)
                && !r.Name.Contains("Max", StringComparison.OrdinalIgnoreCase)
                && !r.Name.Contains("Average", StringComparison.OrdinalIgnoreCase)
                && (r.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) || r.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase)))
            .Take(16)
            .ToList();

        var points = new List<CoreLoadPoint>(coreSensors.Count);
        for (var i = 0; i < coreSensors.Count; i++)
        {
            var sensor = coreSensors[i];
            var shortLabel = sensor.Name
                .Replace("CPU Core #", "C", StringComparison.OrdinalIgnoreCase)
                .Replace("Core #", "C", StringComparison.OrdinalIgnoreCase)
                .Replace(" Thread #", "·T", StringComparison.OrdinalIgnoreCase)
                .Replace("Thread #", "T", StringComparison.OrdinalIgnoreCase)
                .Trim();

            if (shortLabel.Length > 7)
            {
                shortLabel = $"C{i + 1}";
            }

            points.Add(new CoreLoadPoint(
                i + 1,
                shortLabel,
                HasDisplayableNumericValue(sensor) ? sensor.Value : null));
        }

        return points;
    }

    private static List<SensorReadingSnapshot> BuildMemoryDetailRows(
        SystemMemoryInfo? memInfo,
        List<HardwareSensorReading> memReadings,
        string refreshStamp)
    {
        var rows = new List<SensorReadingSnapshot>(memReadings.Count + 6);

        if (memInfo is { PopulatedSlots: > 0 })
        {
            var installedGb = memInfo.TotalInstalledBytes / BytesPerGiB;
            var speedLabel = memInfo.EffectiveSpeedMtPerSec.HasValue
                ? $"{memInfo.EffectiveSpeedMtPerSec.Value.ToString(CultureInfo.InvariantCulture)} MT/s"
                : "Speed unavailable";
            var widthLabel = memInfo.PerModuleBusWidthBits.HasValue
                ? $"{memInfo.PerModuleBusWidthBits.Value}-bit per DIMM"
                : "Width unavailable";

            rows.Add(new SensorReadingSnapshot(
                "smbios:mem/summary",
                "System Memory (SMBIOS)",
                "Memory Generation, Speed & Bus Width",
                $"{installedGb.ToString("0", CultureInfo.InvariantCulture)} GB {memInfo.PrimaryMemoryType}",
                speedLabel,
                $"SMBIOS Type 16/17 • {memInfo.ChannelSummary} • {widthLabel} • {memInfo.PopulatedSlots} of {memInfo.TotalSlots} slots used",
                DataAvailabilityState.Normal,
                "\uE964"));

            foreach (var mod in memInfo.Modules)
            {
                var modGb = mod.CapacityBytes / BytesPerGiB;
                var modSpeed = (mod.ConfiguredSpeedMtPerSec ?? mod.RatedSpeedMtPerSec) is { } s
                    ? $"{s.ToString(CultureInfo.InvariantCulture)} MT/s"
                    : "—";
                var widthDetail = mod.DataWidthBits.HasValue
                    ? (mod.TotalWidthBits.HasValue && mod.TotalWidthBits.Value != mod.DataWidthBits.Value
                        ? $"{mod.DataWidthBits.Value}-bit data / {mod.TotalWidthBits.Value}-bit total (ECC)"
                        : $"{mod.DataWidthBits.Value}-bit bus")
                    : "Width unavailable";

                rows.Add(new SensorReadingSnapshot(
                    $"smbios:dimm/{mod.SlotLabel}",
                    "SMBIOS Memory Device",
                    $"{mod.SlotLabel} — {modGb.ToString("0", CultureInfo.InvariantCulture)} GB {mod.Manufacturer} {mod.MemoryType} ({mod.FormFactor})",
                    modSpeed,
                    string.Empty,
                    $"{widthDetail} • Part: {mod.PartNumber}",
                    DataAvailabilityState.Normal,
                    "\uE964"));
            }
        }

        // Disambiguate Physical RAM vs Virtual Memory (Commit) sensors cleanly so no two rows share an identical label.
        foreach (var r in memReadings
            .OrderBy(r => r.DeviceName.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(r => QualitySortRank(r.Quality))
            .ThenBy(r => r.SensorType)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            var isVirtual = r.DeviceName.Contains("Virtual", StringComparison.OrdinalIgnoreCase);
            var scopePrefix = isVirtual ? "Virtual Memory (Commit)" : "Physical RAM";
            var state = MapQualityToAvailability(r.Quality);
            var valueText = r.Quality == SensorQuality.Valid && r.Value.HasValue
                ? FormatNumericOnly(r, FormatPatternForType(r.SensorType))
                : FormatQualityLabel(r.Quality);

            rows.Add(new SensorReadingSnapshot(
                r.SensorId,
                r.DeviceName,
                $"{scopePrefix} — {r.Name}",
                valueText,
                r.Quality == SensorQuality.Valid ? r.Unit : string.Empty,
                $"{r.ProviderName} • {r.SensorType} • {refreshStamp}",
                state,
                "\uE964",
                r.DiagnosticNote));
        }

        return rows;
    }

    private static List<SensorReadingSnapshot> BuildStorageDetailRows(
        List<HardwareDeviceInfo> storageDevices,
        IReadOnlyList<PhysicalDiskInfo>? disks,
        List<HardwareSensorReading> storageReadings,
        IReadOnlyList<StorageVolumeInfo> volumes,
        string refreshStamp)
    {
        var rows = new List<SensorReadingSnapshot>();

        foreach (var vol in volumes)
        {
            var totalGb = vol.TotalBytes / BytesPerGiB;
            var freeGb = vol.AvailableFreeBytes / BytesPerGiB;
            var usedGb = Math.Max(0, totalGb - freeGb);
            var freePct = totalGb > 0 ? (freeGb * 100.0) / totalGb : 0.0;
            var usedPct = totalGb > 0 ? (usedGb * 100.0) / totalGb : 0.0;

            rows.Add(new SensorReadingSnapshot(
                $"os-vol:{vol.RootPath}",
                $"{vol.RootPath.TrimEnd('\\')} ({vol.VolumeLabel})",
                $"{vol.RootPath.TrimEnd('\\')} {vol.VolumeLabel} ({vol.DriveFormat}) — Free Capacity",
                $"{freeGb.ToString("0.0", CultureInfo.InvariantCulture)} GB free",
                string.Empty,
                $"Windows OS (DriveInfo) • {freePct.ToString("0.0", CultureInfo.InvariantCulture)}% free • {usedGb.ToString("0.0", CultureInfo.InvariantCulture)} GB used of {totalGb.ToString("0.0", CultureInfo.InvariantCulture)} GB total ({usedPct.ToString("0", CultureInfo.InvariantCulture)}%)",
                DataAvailabilityState.Normal,
                "\uEDA2"));
        }

        // Per-physical-drive live speed & active utilization rows (clearly showing which drive is active at what speed).
        var driveGroups = storageReadings
            .Where(r => r.SensorType is HardwareSensorType.Throughput or HardwareSensorType.Load)
            .GroupBy(r => r.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var group in driveGroups)
        {
            var driveName = group.First().DeviceName;
            var read = group.FirstOrDefault(r => r.SensorType == HardwareSensorType.Throughput && r.Name.Contains("Read", StringComparison.OrdinalIgnoreCase));
            var write = group.FirstOrDefault(r => r.SensorType == HardwareSensorType.Throughput && r.Name.Contains("Write", StringComparison.OrdinalIgnoreCase));
            var active = group.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load && r.Name.Contains("Active", StringComparison.OrdinalIgnoreCase));

            var readVal = read is { Quality: SensorQuality.Valid, Value: { } rv } ? rv : 0.0;
            var writeVal = write is { Quality: SensorQuality.Valid, Value: { } wv } ? wv : 0.0;
            var activeVal = active is { Quality: SensorQuality.Valid, Value: { } av } ? av : 0.0;
            var isBusy = activeVal >= 1.0 || (readVal + writeVal) >= 0.05;
            var activityBadge = activeVal >= 1.0
                ? $"Active {activeVal.ToString("0", CultureInfo.InvariantCulture)}%"
                : isBusy
                    ? "Active <1%"
                    : "Idle";

            rows.Add(new SensorReadingSnapshot(
                $"disk-io:{group.Key}",
                driveName,
                $"{driveName} — Live Speed ({activityBadge})",
                $"R {FormatThroughputCompact(readVal)}  /  W {FormatThroughputCompact(writeVal)}",
                string.Empty,
                $"Windows PDH • {refreshStamp} • {(isBusy ? "Drive actively transferring data" : "No heavy disk I/O right now")}",
                DataAvailabilityState.Normal,
                "\uEDA2"));
        }

        // Include any S.M.A.R.T. temperature/wear/other storage sensors cleanly (without duplicating the summarized PDH rows).
        var nonSummarySensors = storageReadings
            .Where(r => !r.SensorId.StartsWith("winpdh:disk/", StringComparison.OrdinalIgnoreCase))
            .ToList();
        rows.AddRange(ToSensorSnapshots(nonSummarySensors, refreshStamp, "\uEDA2"));

        if (nonSummarySensors.Count == 0)
        {
            var primaryDiskName = disks is { Count: > 0 } ? $"{disks[0].Model} ({disks[0].BusType})" : "S.M.A.R.T. Hardware Sensors";
            rows.Add(new SensorReadingSnapshot(
                "storage-smart-unavailable",
                primaryDiskName,
                "Drive Temperature & Wear Level (S.M.A.R.T.)",
                "Unavailable",
                "",
                "Standard-user mode cannot access NVMe/SATA S.M.A.R.T. IOCTLs",
                DataAvailabilityState.Unavailable,
                "\uEDA2",
                "Enable HWiNFO64 Shared Memory for S.M.A.R.T. temps."));
        }

        return rows;
    }

    private static List<SensorReadingSnapshot> BuildMotherboardDetailRows(
        HardwareDeviceInfo? mbDevice,
        List<HardwareSensorReading> mbReadings,
        string refreshStamp)
    {
        var rows = new List<SensorReadingSnapshot>();

        if (mbDevice is not null)
        {
            rows.Add(new SensorReadingSnapshot(
                mbDevice.DeviceId,
                mbDevice.Name,
                "Motherboard Identity",
                mbDevice.Name,
                "",
                $"{mbDevice.ProviderName} • Discovered {refreshStamp}",
                DataAvailabilityState.Normal,
                "\uE964"));
        }

        rows.AddRange(ToSensorSnapshots(mbReadings, refreshStamp, "\uE964"));

        if (mbReadings.Count == 0)
        {
            rows.Add(new SensorReadingSnapshot(
                "mb-ec-unavailable",
                mbDevice?.Name ?? "Motherboard",
                "SuperIO / Embedded Controller Sensors (Voltages, VRM, Fan Headers)",
                "Unavailable",
                "",
                "Standard-user mode • No OEM EC or SuperIO sensors exposed without kernel driver",
                DataAvailabilityState.Unavailable,
                "\uE964",
                "T-Rex GamePilot runs without kernel drivers by design and never fabricates motherboard voltages or temperatures."));
        }

        return rows;
    }

    private static (HardwareCompatibilitySummary Summary, List<SensorReadingSnapshot> Entries) BuildCompatibilityReport(
        HardwarePollSnapshot snapshot,
        IReadOnlyList<StorageVolumeInfo> volumes,
        string refreshStamp)
    {
        // Filter out noisy Windows WFP/QoS virtual filter pseudo-adapters from compatibility rows so real hardware is clear.
        var filteredReadings = snapshot.Readings
            .Where(r => r.Category != HardwareCategory.Network || !IsPseudoNetworkAdapter(r.DeviceName))
            .ToList();

        var available = filteredReadings.Count(r => r.Quality == SensorQuality.Valid);
        var unavailable = filteredReadings.Count(r => r.Quality is SensorQuality.Unavailable or SensorQuality.PermissionRestricted);
        var unsupported = filteredReadings.Count(r => r.Quality == SensorQuality.Unsupported);
        var errorOrStale = filteredReadings.Count(r => r.Quality is SensorQuality.InvalidReading or SensorQuality.ReadError or SensorQuality.Stale);

        var entries = new List<SensorReadingSnapshot>(filteredReadings.Count + 4);

        // Include explicit category rows for discovered devices that have 0 exposed sensors (e.g., locked Dell EC or S.M.A.R.T.)
        var devicesWithReadings = filteredReadings.Select(r => r.DeviceId).ToHashSet(StringComparer.Ordinal);
        foreach (var device in snapshot.Devices)
        {
            if (device.Category == HardwareCategory.Network && IsPseudoNetworkAdapter(device.Name))
            {
                continue;
            }

            if (!devicesWithReadings.Contains(device.DeviceId))
            {
                unavailable++;
                entries.Add(new SensorReadingSnapshot(
                    $"compat-dev:{device.DeviceId}",
                    device.Name,
                    $"{device.Category}: {device.Name} (0 exposed sensors)",
                    "Unavailable",
                    "",
                    $"{device.ProviderName} • {refreshStamp}",
                    DataAvailabilityState.Unavailable,
                    CategoryGlyph(device.Category),
                    "Device discovered, but firmware/OS did not expose read-only sensors in standard-user mode."));
            }
        }

        // Include Windows OS DriveInfo volumes as available compatibility entries
        foreach (var vol in volumes)
        {
            available++;
            entries.Add(new SensorReadingSnapshot(
                $"compat-vol:{vol.RootPath}",
                $"{vol.RootPath.TrimEnd('\\')} ({vol.VolumeLabel})",
                $"Storage Volume {vol.RootPath.TrimEnd('\\')} Capacity",
                "Available",
                "",
                $"Windows OS (DriveInfo) • {refreshStamp}",
                DataAvailabilityState.Normal,
                "\uEDA2",
                $"{vol.DriveFormat} fixed drive capacity & free space available in standard-user mode."));
        }

        if (!snapshot.Readings.Any(r => r.SensorType == HardwareSensorType.Fan))
        {
            unsupported++;
            entries.Add(new SensorReadingSnapshot(
                "compat-fans-unsupported",
                "Cooling",
                "Direct Fan RPM & Curve Control",
                "Unsupported",
                "",
                $"{snapshot.ProviderName} • Read-Only Policy",
                DataAvailabilityState.Unsupported,
                "\uE9CA",
                "No fan RPM channels reported; connect FanControl in Integrations for fan curves."));
        }

        foreach (var reading in filteredReadings
            .OrderBy(r => QualitySortRank(r.Quality))
            .ThenBy(r => r.Category)
            .ThenBy(r => r.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            var state = MapQualityToAvailability(reading.Quality);
            var valueText = reading.Quality == SensorQuality.Valid && reading.Value.HasValue
                ? FormatNumericOnly(reading, FormatPatternForType(reading.SensorType))
                : FormatQualityLabel(reading.Quality);

            entries.Add(new SensorReadingSnapshot(
                reading.SensorId,
                reading.DeviceName,
                $"{reading.DeviceName} — {reading.Name}",
                valueText,
                reading.Quality == SensorQuality.Valid ? reading.Unit : string.Empty,
                $"{reading.ProviderName} • {reading.SensorType} • {refreshStamp}",
                state,
                CategoryGlyph(reading.Category),
                reading.DiagnosticNote ?? DefaultCompatibilityNote(reading.Quality)));
        }

        var physicalDeviceCount = snapshot.Devices.Count(d => d.Category != HardwareCategory.Network || !IsPseudoNetworkAdapter(d.Name));
        var summary = new HardwareCompatibilitySummary(
            AvailableCount: available,
            UnavailableCount: unavailable,
            UnsupportedCount: unsupported,
            ErrorOrStaleCount: errorOrStale,
            TotalDevicesDiscovered: physicalDeviceCount,
            ProviderCapabilitiesNote: $"{snapshot.ProviderName} • Read-only standard-user mode (direct hardware writes disabled).");

        return (summary, entries);
    }

    private static List<SensorReadingSnapshot> ToSensorSnapshots(
        IReadOnlyList<HardwareSensorReading> readings,
        string refreshStamp,
        string defaultGlyph)
    {
        return readings
            .OrderBy(r => QualitySortRank(r.Quality))
            .ThenBy(r => r.SensorType)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r =>
            {
                var state = MapQualityToAvailability(r.Quality);
                var valueText = r.Quality == SensorQuality.Valid && r.Value.HasValue
                    ? FormatNumericOnly(r, FormatPatternForType(r.SensorType))
                    : FormatQualityLabel(r.Quality);

                return new SensorReadingSnapshot(
                    r.SensorId,
                    r.DeviceName,
                    r.Name,
                    valueText,
                    r.Quality == SensorQuality.Valid ? r.Unit : string.Empty,
                    $"{r.ProviderName} • {r.SensorType} • {refreshStamp}",
                    state,
                    defaultGlyph,
                    r.DiagnosticNote);
            })
            .ToList();
    }

    private static MetricSnapshot BuildSingleSensorKpi(
        string id,
        string title,
        string subtitle,
        string glyph,
        HardwareSensorReading? reading,
        string fallbackUnit,
        bool isStale,
        IReadOnlyList<double>? sparklinePoints = null,
        string? unavailableHint = null)
    {
        var state = reading is null
            ? DataAvailabilityState.Unavailable
            : isStale && reading.Quality == SensorQuality.Valid
                ? DataAvailabilityState.Stale
                : MapQualityToAvailability(reading.Quality);

        var isDisplayable = HasDisplayableNumericValue(reading);
        var value = isDisplayable ? FormatNumericOnly(reading, FormatPatternForType(reading!.SensorType)) : "—";
        var unit = isDisplayable ? (string.IsNullOrEmpty(reading!.Unit) ? fallbackUnit : reading.Unit) : string.Empty;

        var secondaryText = reading is { Quality: SensorQuality.Valid }
            ? $"Sensor: {reading.Name}"
            : (!string.IsNullOrWhiteSpace(unavailableHint)
                ? unavailableHint
                : (reading?.DiagnosticNote ?? NoSupportedDataMessage));

        return new MetricSnapshot(
            id,
            title,
            subtitle,
            glyph,
            value,
            unit,
            secondaryText,
            reading is not null ? $"Source: {reading.ProviderName}" : "Not exposed in standard-user mode",
            FormatChipState(state),
            state,
            sparklinePoints ?? []);
    }

    private static MetricSnapshot BuildClockKpi(
        string id,
        string title,
        string subtitle,
        HardwareSensorReading? clockReading,
        bool isStale,
        IReadOnlyList<double>? sparklinePoints = null)
    {
        if (clockReading is not { Quality: SensorQuality.Valid, Value: not null })
        {
            return BuildSingleSensorKpi(id, title, subtitle, "\uE916", clockReading, "MHz", isStale, sparklinePoints);
        }

        var state = isStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal;
        var mhz = clockReading.Value.Value;
        var displayVal = mhz >= 1000.0
            ? (mhz / 1000.0).ToString("0.00", CultureInfo.InvariantCulture)
            : mhz.ToString("0", CultureInfo.InvariantCulture);
        var displayUnit = mhz >= 1000.0 ? "GHz" : "MHz";

        return new MetricSnapshot(
            id,
            title,
            subtitle,
            "\uE916",
            displayVal,
            displayUnit,
            $"Sensor: {clockReading.Name}",
            $"Source: {clockReading.ProviderName}",
            FormatChipState(state),
            state,
            sparklinePoints ?? []);
    }

    private static MetricSnapshot BuildGpuMemoryKpi(
        HardwareSensorReading? vramReading,
        IReadOnlyList<HardwareSensorReading> gpuReadings,
        bool isStale,
        IReadOnlyList<double>? sparklinePoints = null)
    {
        if (vramReading is { Quality: SensorQuality.Valid, Value: not null })
        {
            var state = isStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal;
            var val = vramReading.Value.Value;
            string valueStr;
            string unit;

            if (string.Equals(vramReading.Unit, "MB", StringComparison.OrdinalIgnoreCase) && val >= 1024.0)
            {
                valueStr = (val / 1024.0).ToString("0.00", CultureInfo.InvariantCulture);
                unit = "GB";
            }
            else
            {
                valueStr = val.ToString(val >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture);
                unit = vramReading.Unit;
            }

            return new MetricSnapshot(
                "gpu-vram",
                "GPU Memory",
                vramReading.Name,
                "\uE964",
                valueStr,
                unit,
                FormatGpuVramSummary(gpuReadings),
                $"Source: {vramReading.ProviderName}",
                FormatChipState(state),
                state,
                sparklinePoints ?? []);
        }

        return BuildSingleSensorKpi("gpu-vram", "GPU Memory", "VRAM / Shared Memory", "\uE964", vramReading, "MB", isStale, sparklinePoints);
    }

    private static List<double> ExtractNumericHistory(
        HardwareSensorReading? sensor,
        Func<string, IReadOnlyList<SensorHistoryPoint>> historyLookup)
    {
        if (sensor is null)
        {
            return [];
        }

        var rawHistory = historyLookup(sensor.SensorId);
        if (rawHistory.Count == 0)
        {
            return [];
        }

        var points = new List<double>(rawHistory.Count);
        foreach (var pt in rawHistory)
        {
            if (pt.Quality == SensorQuality.Valid && pt.Value is { } val && double.IsFinite(val))
            {
                points.Add(val);
            }
        }

        return points;
    }

    private static string BuildChartEmptyMessage(
        HardwareSensorReading? primary,
        HardwareSensorReading? secondary,
        bool isPollingRunning,
        string metricDescription)
    {
        var anyValid = primary?.Quality == SensorQuality.Valid || secondary?.Quality == SensorQuality.Valid;
        if (anyValid)
        {
            return isPollingRunning
                ? $"Collecting live {metricDescription} samples (2+ points needed to plot)..."
                : $"Only 1 sample captured — resume polling or click Refresh to plot {metricDescription}.";
        }

        return $"{NoSupportedDataMessage} — {metricDescription} sensors are not exposed on this PC.";
    }

    private static HardwareDeviceInfo? FindPrimaryDevice(IReadOnlyList<HardwareDeviceInfo> devices, HardwareCategory category) =>
        devices.FirstOrDefault(d => d.Category == category && d.ParentDeviceId is null)
        ?? devices.FirstOrDefault(d => d.Category == category);

    /// <summary>
    /// Selects the primary GPU cleanly on multi-GPU systems (preferring an active discrete NVIDIA/AMD/Arc adapter
    /// over integrated graphics when multiple GPUs are present so KPI readings never mix across adapters).
    /// </summary>
    private static HardwareDeviceInfo? FindPrimaryGpuDevice(IReadOnlyList<HardwareDeviceInfo> devices)
    {
        var gpus = devices.Where(d => d.Category == HardwareCategory.Graphics && d.ParentDeviceId is null).ToList();
        if (gpus.Count == 0)
        {
            return devices.FirstOrDefault(d => d.Category == HardwareCategory.Graphics);
        }

        if (gpus.Count == 1)
        {
            return gpus[0];
        }

        // Prefer available discrete GPUs (NVIDIA GeForce/RTX/GTX, AMD Radeon RX, Intel Arc) over iGPUs.
        var discrete = gpus.FirstOrDefault(d =>
            d.IsAvailable &&
            (d.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
             d.Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
             d.Name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) ||
             d.Name.Contains("Intel Arc", StringComparison.OrdinalIgnoreCase)));

        return discrete ?? gpus.FirstOrDefault(d => d.IsAvailable) ?? gpus[0];
    }

    private static List<HardwareSensorReading> FilterPrimaryGpuReadings(
        IReadOnlyList<HardwareSensorReading> readings,
        HardwareDeviceInfo? primaryGpu)
    {
        var allGpu = FilterByCategory(readings, HardwareCategory.Graphics);
        if (primaryGpu is null || allGpu.Count == 0)
        {
            return allGpu;
        }

        var matched = allGpu.Where(r => string.Equals(r.DeviceId, primaryGpu.DeviceId, StringComparison.Ordinal)).ToList();
        return matched.Count > 0 ? matched : allGpu;
    }

    private static HardwareDeviceInfo? FindPrimaryPhysicalMemoryDevice(IReadOnlyList<HardwareDeviceInfo> devices) =>
        devices.FirstOrDefault(d => d.Category == HardwareCategory.Memory && !d.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
        ?? FindPrimaryDevice(devices, HardwareCategory.Memory);

    private static List<HardwareDeviceInfo> FilterPhysicalNetworkDevices(IReadOnlyList<HardwareDeviceInfo> devices) =>
        devices
            .Where(d => d.Category == HardwareCategory.Network && !IsPseudoNetworkAdapter(d.Name))
            .OrderBy(d => d.Name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ? 2
                : d.Name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Ethernet", StringComparison.OrdinalIgnoreCase) ? 0
                : 1)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static List<HardwareSensorReading> FilterPhysicalNetworkReadings(
        IReadOnlyList<HardwareSensorReading> readings,
        IReadOnlyList<HardwareDeviceInfo> physicalNetDevices)
    {
        var ids = physicalNetDevices.Select(d => d.DeviceId).ToHashSet(StringComparer.Ordinal);
        return readings.Where(r => r.Category == HardwareCategory.Network && ids.Contains(r.DeviceId)).ToList();
    }

    private static List<HardwareSensorReading> FilterByCategory(IReadOnlyList<HardwareSensorReading> readings, HardwareCategory category) =>
        readings.Where(r => r.Category == category).ToList();

    private static List<HardwareSensorReading> FilterPhysicalMemoryReadings(
        IReadOnlyList<HardwareSensorReading> readings,
        HardwareDeviceInfo? physicalMemDevice)
    {
        if (physicalMemDevice is not null)
        {
            var matched = readings.Where(r => string.Equals(r.DeviceId, physicalMemDevice.DeviceId, StringComparison.Ordinal)).ToList();
            if (matched.Count > 0)
            {
                return matched;
            }
        }

        return readings
            .Where(r => r.Category == HardwareCategory.Memory && !r.DeviceName.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static HardwareSensorReading? FindCpuTotalLoad(IReadOnlyList<HardwareSensorReading> cpuReadings) =>
        cpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load && r.Name.Contains("Total", StringComparison.OrdinalIgnoreCase) && r.Quality == SensorQuality.Valid)
        ?? cpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load && r.Quality == SensorQuality.Valid)
        ?? cpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load);

    private static HardwareSensorReading? FindGpuPrimaryLoad(IReadOnlyList<HardwareSensorReading> gpuReadings) =>
        gpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load && r.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) && r.Quality == SensorQuality.Valid)
        ?? gpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load && r.Name.Contains("D3D 3D", StringComparison.OrdinalIgnoreCase) && r.Quality == SensorQuality.Valid)
        ?? gpuReadings.Where(r => r.SensorType == HardwareSensorType.Load && r.Quality == SensorQuality.Valid && r.Value.HasValue)
            .OrderByDescending(r => r.Value!.Value)
            .FirstOrDefault()
        ?? gpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load);

    private static HardwareSensorReading? FindGpuVramLoadOrSmallData(IReadOnlyList<HardwareSensorReading> gpuReadings) =>
        gpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.SmallData && r.Name.Contains("Used", StringComparison.OrdinalIgnoreCase) && r.Quality == SensorQuality.Valid)
        ?? gpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Data && r.Name.Contains("Used", StringComparison.OrdinalIgnoreCase) && r.Quality == SensorQuality.Valid)
        ?? gpuReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load && r.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase) && r.Quality == SensorQuality.Valid);

    private static string FormatGpuVramSummary(IReadOnlyList<HardwareSensorReading> gpuReadings)
    {
        var used = FindGpuVramLoadOrSmallData(gpuReadings);
        if (used is not { Quality: SensorQuality.Valid, Value: not null })
        {
            return "—";
        }

        if (string.Equals(used.Unit, "MB", StringComparison.OrdinalIgnoreCase) && used.Value.Value >= 1024.0)
        {
            return $"{(used.Value.Value / 1024.0).ToString("0.00", CultureInfo.InvariantCulture)} GB";
        }

        return FormatCompactValue(used);
    }

    private static HardwareSensorReading? FindPrimaryTemperature(IReadOnlyList<HardwareSensorReading> readings, params string[] preferredNames)
    {
        foreach (var keyword in preferredNames)
        {
            var match = readings.FirstOrDefault(r =>
                r.SensorType == HardwareSensorType.Temperature &&
                r.Quality == SensorQuality.Valid &&
                r.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return readings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Temperature && r.Quality == SensorQuality.Valid)
            ?? readings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Temperature);
    }

    private static HardwareSensorReading? FindPrimaryClock(IReadOnlyList<HardwareSensorReading> readings) =>
        readings.Where(r => r.SensorType == HardwareSensorType.Clock && r.Quality == SensorQuality.Valid && r.Value.HasValue)
            .OrderByDescending(r => r.Value!.Value)
            .FirstOrDefault()
        ?? readings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Clock);

    private static HardwareSensorReading? FindPrimaryPower(IReadOnlyList<HardwareSensorReading> readings, params string[] preferredNames)
    {
        foreach (var keyword in preferredNames)
        {
            var match = readings.FirstOrDefault(r =>
                r.SensorType == HardwareSensorType.Power &&
                r.Quality == SensorQuality.Valid &&
                r.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return readings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Power && r.Quality == SensorQuality.Valid)
            ?? readings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Power);
    }

    private static (double? UsedGb, double? AvailableGb, double? LoadPct, HardwareSensorReading? UsedReading) ExtractMemoryMetrics(
        IReadOnlyList<HardwareSensorReading> memReadings)
    {
        var used = memReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Data && r.Name.Contains("Used", StringComparison.OrdinalIgnoreCase) && HasDisplayableNumericValue(r));
        var avail = memReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Data && r.Name.Contains("Available", StringComparison.OrdinalIgnoreCase) && HasDisplayableNumericValue(r));
        var load = memReadings.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load && HasDisplayableNumericValue(r));

        return (used?.Value, avail?.Value, load?.Value, used ?? load);
    }

    private static DataAvailabilityState ResolveMetricState(HardwareSensorReading? reading, bool isStale, bool isPollingRunning)
    {
        if (reading is null)
        {
            return isPollingRunning ? DataAvailabilityState.Unavailable : DataAvailabilityState.Unavailable;
        }

        if (isStale && reading.Quality == SensorQuality.Valid)
        {
            return DataAvailabilityState.Stale;
        }

        return MapQualityToAvailability(reading.Quality);
    }

    private static DataAvailabilityState ResolveCategoryState(int validSensors, bool deviceFound, bool isStale, bool isPollingRunning)
    {
        if (validSensors > 0)
        {
            return isStale ? DataAvailabilityState.Stale : DataAvailabilityState.Normal;
        }

        if (deviceFound && isPollingRunning)
        {
            return DataAvailabilityState.Unavailable;
        }

        return DataAvailabilityState.Unavailable;
    }

    private static DataAvailabilityState MapQualityToAvailability(SensorQuality quality) => quality switch
    {
        SensorQuality.Valid => DataAvailabilityState.Normal,
        SensorQuality.Stale => DataAvailabilityState.Stale,
        SensorQuality.Unsupported => DataAvailabilityState.Unsupported,
        SensorQuality.PermissionRestricted => DataAvailabilityState.PermissionRequired,
        SensorQuality.InvalidReading or SensorQuality.ReadError => DataAvailabilityState.Error,
        _ => DataAvailabilityState.Unavailable,
    };

    private static int QualitySortRank(SensorQuality quality) => quality switch
    {
        SensorQuality.Valid => 0,
        SensorQuality.Stale => 1,
        SensorQuality.ReadError or SensorQuality.InvalidReading => 2,
        SensorQuality.Unavailable or SensorQuality.PermissionRestricted => 3,
        SensorQuality.Unsupported => 4,
        _ => 5,
    };

    private static string FormatChipState(DataAvailabilityState state) => state switch
    {
        DataAvailabilityState.Normal => string.Empty,
        DataAvailabilityState.Loading => "Loading",
        DataAvailabilityState.Stale => "Stale",
        DataAvailabilityState.PermissionRequired => "Restricted",
        DataAvailabilityState.Unsupported => "Unsupported",
        DataAvailabilityState.Error => "Error",
        _ => "Unavailable",
    };

    private static string FormatQualityLabel(SensorQuality quality) => quality switch
    {
        SensorQuality.Valid => "Valid",
        SensorQuality.Stale => "Stale",
        SensorQuality.Unsupported => "Unsupported",
        SensorQuality.PermissionRestricted => "Restricted",
        SensorQuality.InvalidReading => "Invalid",
        SensorQuality.ReadError => "Read Error",
        _ => "Unavailable",
    };

    private static string DefaultCompatibilityNote(SensorQuality quality) => quality switch
    {
        SensorQuality.Valid => "Actively reporting valid read-only readings.",
        SensorQuality.Stale => "Last valid value retained after poll timeout/failure.",
        SensorQuality.Unsupported => "Not supported on this hardware or disabled by read-only policy.",
        SensorQuality.PermissionRestricted => "Restricted under standard-user token.",
        SensorQuality.InvalidReading => "Provider returned non-finite or out-of-range value.",
        SensorQuality.ReadError => "Provider failed to read this sensor.",
        _ => "Sensor reported no value in standard-user mode (never substituted with 0).",
    };

    private static string FormatUnavailableReason(HardwareSensorReading? reading, bool isPollingRunning)
    {
        if (!isPollingRunning && reading is null)
        {
            return "Monitoring paused";
        }

        return reading?.Quality switch
        {
            SensorQuality.Stale => "Reading stale — retrying",
            SensorQuality.PermissionRestricted => "Restricted in standard-user mode",
            SensorQuality.ReadError or SensorQuality.InvalidReading => "Provider read error",
            SensorQuality.Unsupported => "Not supported on this hardware",
            _ => "Unavailable on this hardware",
        };
    }

    private static string FormatPatternForType(HardwareSensorType type) => type switch
    {
        HardwareSensorType.Load or HardwareSensorType.Temperature or HardwareSensorType.Fan or HardwareSensorType.Clock => "0",
        HardwareSensorType.Voltage => "0.000",
        HardwareSensorType.Throughput => "0.00",
        _ => "0.0",
    };

    private static bool HasDisplayableNumericValue(HardwareSensorReading? reading) =>
        reading is { Value: { } val, Quality: SensorQuality.Valid or SensorQuality.Stale } &&
        double.IsFinite(val);

    private static string FormatNumericOnly(HardwareSensorReading? reading, string format)
    {
        if (!HasDisplayableNumericValue(reading))
        {
            return "—";
        }

        return reading!.Value!.Value.ToString(format, CultureInfo.InvariantCulture);
    }

    private static string FormatCompactValue(HardwareSensorReading? reading)
    {
        if (!HasDisplayableNumericValue(reading))
        {
            return "—";
        }

        var num = reading!.Value!.Value.ToString(FormatPatternForType(reading.SensorType), CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(reading.Unit) ? num : $"{num} {reading.Unit}".Replace(" %", "%", StringComparison.Ordinal).Replace(" °C", "°C", StringComparison.Ordinal);
    }

    private static string FormatClockCompact(HardwareSensorReading? clock)
    {
        if (!HasDisplayableNumericValue(clock))
        {
            return "—";
        }

        var mhz = clock!.Value!.Value;
        return mhz >= 1000.0
            ? $"{(mhz / 1000.0).ToString("0.00", CultureInfo.InvariantCulture)} GHz"
            : $"{mhz.ToString("0", CultureInfo.InvariantCulture)} MHz";
    }

    private static string FormatLocalTime(DateTimeOffset utc, bool hasData) =>
        hasData ? utc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "Not yet refreshed";

    private static string FormatPresetName(MonitoringPreset preset) => preset switch
    {
        MonitoringPreset.LowResource => "Low Resource",
        MonitoringPreset.Balanced => "Balanced",
        MonitoringPreset.Detailed => "Detailed",
        _ => "Low Resource",
    };

    private static string? FormatMemoryCompactSpec(SystemMemoryInfo? memInfo)
    {
        if (memInfo is not { PopulatedSlots: > 0, TotalInstalledBytes: > 0 })
        {
            return null;
        }

        var gb = memInfo.TotalInstalledBytes / BytesPerGiB;
        var speedPart = memInfo.EffectiveSpeedMtPerSec.HasValue
            ? $"-{memInfo.EffectiveSpeedMtPerSec.Value.ToString(CultureInfo.InvariantCulture)}"
            : string.Empty;
        var perStickGb = memInfo.PopulatedSlots > 0 ? gb / memInfo.PopulatedSlots : gb;
        return $"{gb.ToString("0", CultureInfo.InvariantCulture)} GB {memInfo.PrimaryMemoryType}{speedPart} • {memInfo.PopulatedSlots}×{perStickGb.ToString("0", CultureInfo.InvariantCulture)} GB";
    }

    private static string FormatMemoryHeaderName(SystemMemoryInfo? memInfo, string? fallbackDeviceName)
    {
        if (memInfo is not { PopulatedSlots: > 0, TotalInstalledBytes: > 0 })
        {
            return fallbackDeviceName ?? "System Memory";
        }

        var gb = memInfo.TotalInstalledBytes / BytesPerGiB;
        var speed = memInfo.EffectiveSpeedMtPerSec.HasValue
            ? $" • {memInfo.EffectiveSpeedMtPerSec.Value.ToString(CultureInfo.InvariantCulture)} MT/s"
            : string.Empty;
        var channel = !string.IsNullOrWhiteSpace(memInfo.ChannelSummary)
            ? $" • {memInfo.ChannelSummary}"
            : string.Empty;
        return $"{gb.ToString("0", CultureInfo.InvariantCulture)} GB {memInfo.PrimaryMemoryType}{speed}{channel}";
    }

    private static string FormatStorageHeaderName(
        IReadOnlyList<PhysicalDiskInfo>? disks,
        List<HardwareDeviceInfo> storageDevices,
        IReadOnlyList<StorageVolumeInfo> volumes)
    {
        if (disks is { Count: 1 })
        {
            return $"{disks[0].Model} ({disks[0].BusType}) • {volumes.Count} Volume(s)";
        }

        if (disks is { Count: > 1 })
        {
            return $"{disks.Count} Physical Drives • {volumes.Count} Fixed Volume(s)";
        }

        if (storageDevices.Count > 0)
        {
            return $"{storageDevices[0].Name} • {volumes.Count} Volume(s)";
        }

        return volumes.Count > 0 ? $"{volumes.Count} Fixed OS Volume(s)" : "Storage";
    }

    private static string BuildCpuSpecExtraLabel(CpuTopologyInfo? cpu)
    {
        if (cpu is null)
        {
            return string.Empty;
        }

        var parts = new List<string>(2);
        if (cpu.MaxBoostClockMhz is > 0)
        {
            parts.Add($"Max {(cpu.MaxBoostClockMhz.Value / 1000.0).ToString("0.00", CultureInfo.InvariantCulture)} GHz");
        }

        if (cpu.L3CacheKb is >= 1024)
        {
            parts.Add($"{(cpu.L3CacheKb.Value / 1024.0).ToString("0", CultureInfo.InvariantCulture)} MB L3");
        }

        return string.Join("  •  ", parts);
    }

    private static (string DriveName, double ReadMbPerSec, double WriteMbPerSec, double ActivePercent)? ExtractBusiestDiskActivity(
        IReadOnlyList<HardwareSensorReading> storageReadings)
    {
        var byDevice = storageReadings
            .Where(r => r.SensorType is HardwareSensorType.Throughput or HardwareSensorType.Load && r.Quality == SensorQuality.Valid && r.Value.HasValue)
            .GroupBy(r => r.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (byDevice.Count == 0)
        {
            return null;
        }

        (string DriveName, double ReadMbPerSec, double WriteMbPerSec, double ActivePercent)? best = null;
        double bestScore = -1.0;

        foreach (var grp in byDevice)
        {
            var read = grp.FirstOrDefault(r => r.SensorType == HardwareSensorType.Throughput && r.Name.Contains("Read", StringComparison.OrdinalIgnoreCase))?.Value ?? 0.0;
            var write = grp.FirstOrDefault(r => r.SensorType == HardwareSensorType.Throughput && r.Name.Contains("Write", StringComparison.OrdinalIgnoreCase))?.Value ?? 0.0;
            var active = grp.FirstOrDefault(r => r.SensorType == HardwareSensorType.Load && r.Name.Contains("Active", StringComparison.OrdinalIgnoreCase))?.Value ?? 0.0;
            var score = (read + write) * 10.0 + active;
            if (score > bestScore)
            {
                bestScore = score;
                best = (grp.First().DeviceName, read, write, active);
            }
        }

        return best;
    }

    private static string FormatThroughputCompact(double mbPerSec)
    {
        if (mbPerSec <= 0.0005)
        {
            return "0.0 MB/s";
        }

        if (mbPerSec < 1.0)
        {
            return $"{(mbPerSec * 1000.0).ToString("0", CultureInfo.InvariantCulture)} KB/s";
        }

        return $"{mbPerSec.ToString("0.0", CultureInfo.InvariantCulture)} MB/s";
    }

    private static string CategoryGlyph(HardwareCategory category) => category switch
    {
        HardwareCategory.Processor => "\uE950",
        HardwareCategory.Graphics => "\uE7F4",
        HardwareCategory.Memory => "\uE964",
        HardwareCategory.Storage => "\uEDA2",
        HardwareCategory.Motherboard => "\uE964",
        HardwareCategory.Cooling => "\uE9CA",
        HardwareCategory.Network => "\uE701",
        _ => "\uE95E",
    };
}
