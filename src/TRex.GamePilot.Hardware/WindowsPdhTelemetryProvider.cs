using System.Globalization;
using System.Runtime.InteropServices;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Zero-WMI, standard-user native Windows PDH (pdh.dll) telemetry provider collecting:
/// 1) Live CPU effective clock speed (Base Frequency * % Processor Performance, matching Windows Task Manager),
/// 2) Live per-physical-drive Read Speed (MB/s), Write Speed (MB/s), and Active Time (%) mapped to physical disk models, and
/// 3) Optional standard-user ACPI Thermal Zone temperatures when exposed by system firmware.
/// Deterministically disposes its PDH query handle on shutdown.
/// </summary>
public sealed class WindowsPdhTelemetryProvider : IDisposable
{
    private const string ProviderDisplayName = "Windows PDH";
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;
    private const uint PdhCstatusValidData = 0x00000000;
    private const uint PdhCstatusNewData = 0x00000001;

    private readonly ISystemHardwareInfoProvider _systemInfoProvider;
    private readonly object _sync = new();

    private IntPtr _queryHandle;
    private IntPtr _cpuBaseFreqCounter;
    private IntPtr _cpuPerfPctCounter;
    private IntPtr _diskReadCounter;
    private IntPtr _diskWriteCounter;
    private IntPtr _diskActiveCounter;
    private IntPtr _thermalHighPrecCounter;
    private IntPtr _thermalStandardCounter;
    private bool _initialized;
    private bool _hasBaselineSample;
    private bool _disposed;

    public WindowsPdhTelemetryProvider(ISystemHardwareInfoProvider systemInfoProvider)
    {
        _systemInfoProvider = systemInfoProvider ?? throw new ArgumentNullException(nameof(systemInfoProvider));
    }

    public (IReadOnlyList<HardwareDeviceInfo> Devices, IReadOnlyList<HardwareSensorReading> Readings) Collect(
        DateTimeOffset capturedUtc)
    {
        if (!OperatingSystem.IsWindows())
        {
            return ([], []);
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return ([], []);
            }

            if (!_initialized)
            {
                TryInitializeUnlocked();
            }

            if (_queryHandle == IntPtr.Zero)
            {
                return ([], []);
            }

            if (NativeMethods.PdhCollectQueryData(_queryHandle) != 0)
            {
                return ([], []);
            }

            if (!_hasBaselineSample)
            {
                // Rate counters (% Processor Performance, Bytes/sec, % Disk Time) need 2 samples;
                // collect static base clock on tick 0 and full rate readings starting tick 1.
                _hasBaselineSample = true;
                var devicesInit = new List<HardwareDeviceInfo>(4);
                var readingsInit = new List<HardwareSensorReading>(4);
                CollectCpuClock(capturedUtc, readingsInit, baselineOnly: true);
                CollectDisks(capturedUtc, devicesInit, readingsInit, baselineOnly: true);
                return (devicesInit, readingsInit);
            }

            var devices = new List<HardwareDeviceInfo>(4);
            var readings = new List<HardwareSensorReading>(16);

            CollectCpuClock(capturedUtc, readings, baselineOnly: false);
            CollectDisks(capturedUtc, devices, readings, baselineOnly: false);
            CollectThermalZones(capturedUtc, readings);

            return (devices, readings);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_queryHandle != IntPtr.Zero)
            {
                _ = NativeMethods.PdhCloseQuery(_queryHandle);
                _queryHandle = IntPtr.Zero;
            }
        }
    }

    private void TryInitializeUnlocked()
    {
        _initialized = true;
        if (NativeMethods.PdhOpenQueryW(null, IntPtr.Zero, out _queryHandle) != 0 || _queryHandle == IntPtr.Zero)
        {
            _queryHandle = IntPtr.Zero;
            return;
        }

        _ = NativeMethods.PdhAddEnglishCounterW(_queryHandle, @"\Processor Information(_Total)\Processor Frequency", IntPtr.Zero, out _cpuBaseFreqCounter);
        _ = NativeMethods.PdhAddEnglishCounterW(_queryHandle, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _cpuPerfPctCounter);
        _ = NativeMethods.PdhAddEnglishCounterW(_queryHandle, @"\PhysicalDisk(*)\Disk Read Bytes/sec", IntPtr.Zero, out _diskReadCounter);
        _ = NativeMethods.PdhAddEnglishCounterW(_queryHandle, @"\PhysicalDisk(*)\Disk Write Bytes/sec", IntPtr.Zero, out _diskWriteCounter);
        _ = NativeMethods.PdhAddEnglishCounterW(_queryHandle, @"\PhysicalDisk(*)\% Disk Time", IntPtr.Zero, out _diskActiveCounter);
        _ = NativeMethods.PdhAddEnglishCounterW(_queryHandle, @"\Thermal Zone Information(*)\High Precision Temperature", IntPtr.Zero, out _thermalHighPrecCounter);
        _ = NativeMethods.PdhAddEnglishCounterW(_queryHandle, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out _thermalStandardCounter);
    }

    private void CollectCpuClock(
        DateTimeOffset capturedUtc,
        List<HardwareSensorReading> destination,
        bool baselineOnly)
    {
        if (!TryReadDouble(_cpuBaseFreqCounter, out var baseMhz) || baseMhz <= 100.0)
        {
            return;
        }

        double effectiveMhz;
        string note;
        if (!baselineOnly && TryReadDouble(_cpuPerfPctCounter, out var perfPct) && perfPct > 1.0 && perfPct < 600.0)
        {
            effectiveMhz = baseMhz * (perfPct / 100.0);
            note = $"Windows PDH effective clock ({baseMhz:0} MHz base × {perfPct:0.#}% performance).";
        }
        else
        {
            effectiveMhz = baseMhz;
            note = "Windows PDH nominal CPU clock (sampling turbo boost ratio).";
        }

        if (effectiveMhz is < 100.0 or > 12_000.0)
        {
            return;
        }

        destination.Add(new HardwareSensorReading(
            SensorId: "winpdh:cpu/clock/effective",
            DeviceId: "winpdh:cpu",
            DeviceName: "CPU",
            Category: HardwareCategory.Processor,
            Name: "CPU Effective Clock",
            SensorType: HardwareSensorType.Clock,
            Value: Math.Round(effectiveMhz, 0),
            Unit: "MHz",
            TimestampUtc: capturedUtc,
            ProviderName: ProviderDisplayName,
            Quality: SensorQuality.Valid,
            DiagnosticNote: note));
    }

    private void CollectDisks(
        DateTimeOffset capturedUtc,
        List<HardwareDeviceInfo> devices,
        List<HardwareSensorReading> readings,
        bool baselineOnly)
    {
        var specs = _systemInfoProvider.GetSystemSpecs();
        var diskModelLookup = new Dictionary<int, PhysicalDiskInfo>();
        foreach (var disk in specs.Disks)
        {
            diskModelLookup[disk.DiskIndex] = disk;
        }

        var readRates = ReadCounterArray(_diskReadCounter);
        var writeRates = ReadCounterArray(_diskWriteCounter);
        var activePcts = ReadCounterArray(_diskActiveCounter);

        var instanceNames = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in readRates.Keys)
        {
            instanceNames.Add(key);
        }

        foreach (var key in writeRates.Keys)
        {
            instanceNames.Add(key);
        }

        foreach (var key in activePcts.Keys)
        {
            instanceNames.Add(key);
        }

        foreach (var instance in instanceNames)
        {
            if (string.IsNullOrWhiteSpace(instance) ||
                string.Equals(instance, "_Total", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var (diskIndex, driveLetters) = ParsePhysicalDiskInstance(instance);
            var diskInfo = diskIndex.HasValue && diskModelLookup.TryGetValue(diskIndex.Value, out var found)
                ? found
                : null;

            var modelName = diskInfo is not null ? diskInfo.Model : $"Physical Drive {instance}";
            var busTag = diskInfo is not null ? diskInfo.BusType : "Storage";
            var lettersPart = string.IsNullOrWhiteSpace(driveLetters) ? string.Empty : $" ({driveLetters})";
            var displayName = $"{modelName}{lettersPart}";
            var deviceId = diskIndex.HasValue ? $"winpdh:disk/{diskIndex.Value}" : $"winpdh:disk/{instance}";

            devices.Add(new HardwareDeviceInfo(
                DeviceId: deviceId,
                ParentDeviceId: null,
                Name: displayName,
                Category: HardwareCategory.Storage,
                ProviderName: ProviderDisplayName,
                IsAvailable: true,
                DiscoveredUtc: capturedUtc,
                RawIdentifier: $"{busTag}|{instance}"));

            if (baselineOnly)
            {
                continue;
            }

            var readBytesPerSec = readRates.TryGetValue(instance, out var r) && r >= 0.0 ? r : 0.0;
            var writeBytesPerSec = writeRates.TryGetValue(instance, out var w) && w >= 0.0 ? w : 0.0;
            var activePct = activePcts.TryGetValue(instance, out var a) && double.IsFinite(a)
                ? Math.Clamp(a, 0.0, 100.0)
                : 0.0;

            var readMbPerSec = readBytesPerSec / 1_000_000.0;
            var writeMbPerSec = writeBytesPerSec / 1_000_000.0;

            readings.Add(new HardwareSensorReading(
                SensorId: $"{deviceId}/read",
                DeviceId: deviceId,
                DeviceName: displayName,
                Category: HardwareCategory.Storage,
                Name: "Read Speed",
                SensorType: HardwareSensorType.Throughput,
                Value: readMbPerSec,
                Unit: "MB/s",
                TimestampUtc: capturedUtc,
                ProviderName: ProviderDisplayName,
                Quality: SensorQuality.Valid,
                DiagnosticNote: $"{busTag} live read throughput ({instance})."));

            readings.Add(new HardwareSensorReading(
                SensorId: $"{deviceId}/write",
                DeviceId: deviceId,
                DeviceName: displayName,
                Category: HardwareCategory.Storage,
                Name: "Write Speed",
                SensorType: HardwareSensorType.Throughput,
                Value: writeMbPerSec,
                Unit: "MB/s",
                TimestampUtc: capturedUtc,
                ProviderName: ProviderDisplayName,
                Quality: SensorQuality.Valid,
                DiagnosticNote: $"{busTag} live write throughput ({instance})."));

            readings.Add(new HardwareSensorReading(
                SensorId: $"{deviceId}/active",
                DeviceId: deviceId,
                DeviceName: displayName,
                Category: HardwareCategory.Storage,
                Name: "Drive Active Time",
                SensorType: HardwareSensorType.Load,
                Value: activePct,
                Unit: "%",
                TimestampUtc: capturedUtc,
                ProviderName: ProviderDisplayName,
                Quality: SensorQuality.Valid,
                DiagnosticNote: $"{busTag} live I/O busy percentage ({instance})."));
        }
    }

    private void CollectThermalZones(DateTimeOffset capturedUtc, List<HardwareSensorReading> destination)
    {
        var highPrec = ReadCounterArray(_thermalHighPrecCounter);
        var addedAny = false;

        foreach (var (name, rawDeciKelvin) in highPrec)
        {
            if (rawDeciKelvin <= 0.0)
            {
                continue;
            }

            var celsius = (rawDeciKelvin / 10.0) - 273.15;
            if (celsius is < 10.0 or > 125.0)
            {
                continue;
            }

            addedAny = true;
            destination.Add(new HardwareSensorReading(
                SensorId: $"winpdh:thermal/{name}",
                DeviceId: "winpdh:thermal",
                DeviceName: "ACPI Thermal Zone",
                Category: HardwareCategory.Processor,
                Name: $"ACPI Thermal Zone ({name})",
                SensorType: HardwareSensorType.Temperature,
                Value: Math.Round(celsius, 1),
                Unit: "°C",
                TimestampUtc: capturedUtc,
                ProviderName: ProviderDisplayName,
                Quality: SensorQuality.Valid,
                DiagnosticNote: "Standard-user Windows ACPI thermal zone sensor."));
        }

        if (addedAny)
        {
            return;
        }

        var standard = ReadCounterArray(_thermalStandardCounter);
        foreach (var (name, rawKelvin) in standard)
        {
            if (rawKelvin <= 0.0)
            {
                continue;
            }

            var celsius = rawKelvin - 273.15;
            if (celsius is < 10.0 or > 125.0)
            {
                continue;
            }

            destination.Add(new HardwareSensorReading(
                SensorId: $"winpdh:thermal/{name}",
                DeviceId: "winpdh:thermal",
                DeviceName: "ACPI Thermal Zone",
                Category: HardwareCategory.Processor,
                Name: $"ACPI Thermal Zone ({name})",
                SensorType: HardwareSensorType.Temperature,
                Value: Math.Round(celsius, 1),
                Unit: "°C",
                TimestampUtc: capturedUtc,
                ProviderName: ProviderDisplayName,
                Quality: SensorQuality.Valid,
                DiagnosticNote: "Standard-user Windows ACPI thermal zone sensor."));
        }
    }

    internal static (int? DiskIndex, string DriveLetters) ParsePhysicalDiskInstance(string instance)
    {
        var trimmed = instance.Trim();
        var spaceIdx = trimmed.IndexOf(' ', StringComparison.Ordinal);
        if (spaceIdx < 0)
        {
            return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var solo)
                ? (solo, string.Empty)
                : (null, trimmed);
        }

        var idxPart = trimmed[..spaceIdx];
        var rest = trimmed[(spaceIdx + 1)..].Trim();
        return int.TryParse(idxPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? (parsed, rest)
            : (null, trimmed);
    }

    private static bool TryReadDouble(IntPtr counterHandle, out double value)
    {
        value = 0.0;
        if (counterHandle == IntPtr.Zero)
        {
            return false;
        }

        var status = NativeMethods.PdhGetFormattedCounterValue(counterHandle, PdhFmtDouble, out _, out var fmt);
        if (status != 0 || (fmt.CStatus != PdhCstatusValidData && fmt.CStatus != PdhCstatusNewData) || !double.IsFinite(fmt.DoubleValue))
        {
            return false;
        }

        value = fmt.DoubleValue;
        return true;
    }

    private static Dictionary<string, double> ReadCounterArray(IntPtr counterHandle)
    {
        var results = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (counterHandle == IntPtr.Zero)
        {
            return results;
        }

        uint bufferSize = 0;
        uint itemCount = 0;
        var status = NativeMethods.PdhGetFormattedCounterArrayW(counterHandle, PdhFmtDouble, ref bufferSize, out itemCount, IntPtr.Zero);
        if (status != PdhMoreData || bufferSize == 0 || bufferSize > 2 * 1024 * 1024)
        {
            return results;
        }

        var buffer = Marshal.AllocHGlobal((int)bufferSize);
        try
        {
            status = NativeMethods.PdhGetFormattedCounterArrayW(counterHandle, PdhFmtDouble, ref bufferSize, out itemCount, buffer);
            if (status != 0 || itemCount == 0)
            {
                return results;
            }

            var stride = Marshal.SizeOf<NativeMethods.PdhFmtCounterValueItem>();
            for (var i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<NativeMethods.PdhFmtCounterValueItem>(IntPtr.Add(buffer, i * stride));
                if (item.SzName == IntPtr.Zero)
                {
                    continue;
                }

                if (item.FmtValue.CStatus != PdhCstatusValidData && item.FmtValue.CStatus != PdhCstatusNewData)
                {
                    continue;
                }

                var name = Marshal.PtrToStringUni(item.SzName);
                if (!string.IsNullOrWhiteSpace(name) && double.IsFinite(item.FmtValue.DoubleValue))
                {
                    results[name] = item.FmtValue.DoubleValue;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return results;
    }

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Explicit)]
        public struct PdhFmtCounterValue
        {
            [FieldOffset(0)]
            public uint CStatus;

            [FieldOffset(8)]
            public double DoubleValue;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PdhFmtCounterValueItem
        {
            public IntPtr SzName;
            public PdhFmtCounterValue FmtValue;
        }

        [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PdhGetFormattedCounterValue(
            IntPtr counter,
            uint format,
            out uint counterType,
            out PdhFmtCounterValue value);

        [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PdhGetFormattedCounterArrayW(
            IntPtr counter,
            uint format,
            ref uint bufferSize,
            out uint itemCount,
            IntPtr itemBuffer);

        [DllImport("pdh.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint PdhCloseQuery(IntPtr query);
    }
}
