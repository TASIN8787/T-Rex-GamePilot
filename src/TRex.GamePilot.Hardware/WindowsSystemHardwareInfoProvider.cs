using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Zero-WMI, standard-user native Windows hardware specification reader:
/// 1) Win32 GetLogicalProcessorInformationEx (exact physical cores, logical threads, L2/L3 cache sizes),
/// 2) Win32 GetSystemFirmwareTable('RSMB') (SMBIOS Type 4 CPU base/boost clocks, Type 16/17 DDR4/DDR5 RAM
///    frequency, bus/data width, channels, slots, form factor, manufacturer, and part numbers), and
/// 3) Read-only HKLM disk enum lookup mapping physical disk index (0, 1, ...) to friendly model &amp; bus type.
/// Cached cleanly in memory with explicit InvalidateCache() support for Re-scan Hardware.
/// </summary>
public sealed class WindowsSystemHardwareInfoProvider : ISystemHardwareInfoProvider
{
    private const uint FirmwareTableProviderRsmb = 0x52534D42; // 'RSMB'
    private const int RelationProcessorCore = 0;
    private const int RelationCache = 2;
    private const int ErrorInsufficientBuffer = 122;

    private readonly object _sync = new();
    private SystemHardwareSpecs? _cached;

    public SystemHardwareSpecs GetSystemSpecs()
    {
        lock (_sync)
        {
            if (_cached is not null)
            {
                return _cached;
            }

            _cached = ReadSystemSpecsCore();
            return _cached;
        }
    }

    public void InvalidateCache()
    {
        lock (_sync)
        {
            _cached = null;
        }
    }

    private static SystemHardwareSpecs ReadSystemSpecsCore()
    {
        var logicalCount = Environment.ProcessorCount;
        var (osPhysicalCores, l2Kb, l3Kb) = ReadWindowsCpuTopology();

        CpuTopologyInfo? smbiosCpu = null;
        SystemMemoryInfo memory = CreateEmptyMemoryInfo();

        if (OperatingSystem.IsWindows())
        {
            var rawSmbios = ReadRawSmbiosTable();
            if (rawSmbios.Length > 8)
            {
                (smbiosCpu, memory) = ParseSmbiosTable(rawSmbios);
            }
        }

        var physicalCores = osPhysicalCores > 0
            ? osPhysicalCores
            : smbiosCpu is { PhysicalCores: > 0 }
                ? smbiosCpu.PhysicalCores
                : logicalCount;

        var cpu = new CpuTopologyInfo(
            PhysicalCores: physicalCores,
            LogicalProcessors: logicalCount,
            BaseClockMhz: smbiosCpu?.BaseClockMhz,
            MaxBoostClockMhz: smbiosCpu?.MaxBoostClockMhz,
            L2CacheKb: l2Kb > 0 ? l2Kb : null,
            L3CacheKb: l3Kb > 0 ? l3Kb : null);

        var disks = OperatingSystem.IsWindows()
            ? ReadPhysicalDiskModelsFromRegistry()
            : [];

        return new SystemHardwareSpecs(cpu, memory, disks);
    }

    /// <summary>
    /// Pure, bounds-checked SMBIOS 2.x/3.x parser (Type 4 Processor, Type 16 Memory Array, Type 17 Memory Device).
    /// Exposed internally for deterministic unit testing across DDR4, DDR5, and multi-DIMM layouts.
    /// </summary>
    internal static (CpuTopologyInfo? SmbiosCpu, SystemMemoryInfo Memory) ParseSmbiosTable(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 12)
        {
            return (null, CreateEmptyMemoryInfo());
        }

        // RawSMBIOSData header: [0]=Used20CallingMethod, [1]=Major, [2]=Minor, [3]=DmiRev, [4..7]=Length, [8..]=TableData
        var tableLen = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(4, 4));
        var end = (int)Math.Min((long)raw.Length, 8L + tableLen);
        var offset = 8;

        CpuTopologyInfo? cpu = null;
        var totalSlots = 0;
        var modules = new List<MemoryModuleInfo>(4);

        while (offset + 4 <= end)
        {
            var type = raw[offset];
            var length = raw[offset + 1];
            if (length < 4 || offset + length > end)
            {
                break;
            }

            var strings = new List<string>(8);
            var pos = offset + length;
            if (pos + 1 < end && raw[pos] == 0 && raw[pos + 1] == 0)
            {
                pos += 2;
            }
            else
            {
                while (pos < end && raw[pos] != 0)
                {
                    var strStart = pos;
                    while (pos < end && raw[pos] != 0)
                    {
                        pos++;
                    }

                    strings.Add(Encoding.ASCII.GetString(raw.Slice(strStart, pos - strStart)).Trim());
                    if (pos < end)
                    {
                        pos++; // skip null terminator of this string
                    }
                }

                if (pos < end && raw[pos] == 0)
                {
                    pos++; // skip double-null structure terminator
                }
            }

            if (type == 4 && length >= 26 && cpu is null)
            {
                var maxSpeed = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 20, 2));
                var curSpeed = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 22, 2));
                var cores = 0;
                var threads = 0;
                if (length >= 38)
                {
                    cores = raw[offset + 35];
                    threads = raw[offset + 37];
                    if (cores == 0xFF && length >= 44)
                    {
                        cores = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 42, 2));
                    }

                    if (threads == 0xFF && length >= 48)
                    {
                        threads = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 46, 2));
                    }
                }

                cpu = new CpuTopologyInfo(
                    PhysicalCores: cores,
                    LogicalProcessors: threads,
                    BaseClockMhz: curSpeed is > 100 and < 10_000 ? curSpeed : null,
                    MaxBoostClockMhz: maxSpeed is > 100 and < 12_000 ? maxSpeed : null);
            }
            else if (type == 16 && length >= 15)
            {
                var arraySlots = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 13, 2));
                if (arraySlots is > 0 and <= 64)
                {
                    totalSlots += arraySlots;
                }
            }
            else if (type == 17 && length >= 27)
            {
                var totalWidthRaw = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 8, 2));
                var dataWidthRaw = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 10, 2));
                var sizeRaw = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 12, 2));

                long capacityBytes = 0;
                if (sizeRaw != 0 && sizeRaw != 0xFFFF)
                {
                    if (sizeRaw == 0x7FFF && length >= 32)
                    {
                        var extMb = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(offset + 28, 4)) & 0x7FFF_FFFFu;
                        capacityBytes = extMb * 1024L * 1024L;
                    }
                    else if ((sizeRaw & 0x8000) != 0)
                    {
                        capacityBytes = (sizeRaw & 0x7FFF) * 1024L; // KiB
                    }
                    else
                    {
                        capacityBytes = sizeRaw * 1024L * 1024L; // MiB
                    }
                }

                if (capacityBytes > 0)
                {
                    var formFactorCode = raw[offset + 14];
                    var slotLabel = ResolveSmbiosString(strings, raw[offset + 16]);
                    var bankLabel = ResolveSmbiosString(strings, raw[offset + 17]);
                    var memTypeCode = raw[offset + 18];
                    var speedRaw = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 21, 2));
                    var mfgRaw = ResolveSmbiosString(strings, raw[offset + 23]);
                    var partRaw = ResolveSmbiosString(strings, raw[offset + 26]);

                    int? ratedSpeed = speedRaw is > 0 and < 0xFFFF ? speedRaw : null;
                    if (speedRaw == 0xFFFF && length >= 88)
                    {
                        var extSpeed = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(offset + 84, 4));
                        if (extSpeed is > 0 and < 100_000)
                        {
                            ratedSpeed = (int)extSpeed;
                        }
                    }

                    int? configuredSpeed = null;
                    if (length >= 34)
                    {
                        var cfgRaw = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(offset + 32, 2));
                        if (cfgRaw is > 0 and < 0xFFFF)
                        {
                            configuredSpeed = cfgRaw;
                        }
                        else if (cfgRaw == 0xFFFF && length >= 92)
                        {
                            var extCfg = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(offset + 88, 4));
                            if (extCfg is > 0 and < 100_000)
                            {
                                configuredSpeed = (int)extCfg;
                            }
                        }
                    }

                    var dataWidth = dataWidthRaw is > 0 and < 0xFFFF ? (int?)dataWidthRaw : null;
                    var totalWidth = totalWidthRaw is > 0 and < 0xFFFF ? (int?)totalWidthRaw : null;
                    var label = !string.IsNullOrWhiteSpace(slotLabel)
                        ? slotLabel
                        : !string.IsNullOrWhiteSpace(bankLabel)
                            ? bankLabel
                            : $"Slot {modules.Count + 1}";

                    modules.Add(new MemoryModuleInfo(
                        SlotLabel: label,
                        CapacityBytes: capacityBytes,
                        MemoryType: MapSmbiosMemoryType(memTypeCode),
                        RatedSpeedMtPerSec: ratedSpeed,
                        ConfiguredSpeedMtPerSec: configuredSpeed ?? ratedSpeed,
                        DataWidthBits: dataWidth,
                        TotalWidthBits: totalWidth,
                        FormFactor: MapSmbiosFormFactor(formFactorCode),
                        Manufacturer: NormalizeMemoryManufacturer(mfgRaw),
                        PartNumber: string.IsNullOrWhiteSpace(partRaw) || partRaw.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                            ? "—"
                            : partRaw));
                }
            }

            offset = pos;
            if (type == 127)
            {
                break;
            }
        }

        if (modules.Count == 0)
        {
            return (cpu, CreateEmptyMemoryInfo(totalSlots));
        }

        var populated = modules.Count;
        var effectiveTotalSlots = Math.Max(totalSlots, populated);
        var totalInstalledBytes = modules.Sum(m => m.CapacityBytes);
        var primaryType = modules.FirstOrDefault(m => m.MemoryType != "Unknown")?.MemoryType ?? "RAM";
        var effectiveSpeed = modules
            .Select(m => m.ConfiguredSpeedMtPerSec ?? m.RatedSpeedMtPerSec)
            .Where(s => s is > 0)
            .Min();
        var perModuleWidth = modules.Select(m => m.DataWidthBits).FirstOrDefault(w => w is > 0);
        var aggregateWidth = perModuleWidth.HasValue ? perModuleWidth.Value * populated : (int?)null;

        var channelSummary = populated switch
        {
            1 => perModuleWidth.HasValue ? $"Single-Channel ({perModuleWidth.Value}-bit)" : "Single-Channel",
            2 => aggregateWidth.HasValue ? $"Dual-Channel ({aggregateWidth.Value}-bit)" : "Dual-Channel",
            4 => aggregateWidth.HasValue ? $"Quad-Channel ({aggregateWidth.Value}-bit)" : "Quad-Channel",
            _ => aggregateWidth.HasValue ? $"{populated} Modules ({aggregateWidth.Value}-bit)" : $"{populated} Modules",
        };

        return (cpu, new SystemMemoryInfo(
            TotalSlots: effectiveTotalSlots,
            PopulatedSlots: populated,
            TotalInstalledBytes: totalInstalledBytes,
            PrimaryMemoryType: primaryType,
            EffectiveSpeedMtPerSec: effectiveSpeed,
            PerModuleBusWidthBits: perModuleWidth,
            AggregateBusWidthBits: aggregateWidth,
            ChannelSummary: channelSummary,
            Modules: modules));
    }

    internal static string MapSmbiosMemoryType(byte code) => code switch
    {
        0x12 => "DDR",
        0x13 => "DDR2",
        0x14 => "DDR2 FB-DIMM",
        0x18 => "DDR3",
        0x1A => "DDR4",
        0x1B => "LPDDR",
        0x1C => "LPDDR2",
        0x1D => "LPDDR3",
        0x1E => "LPDDR4",
        0x22 => "DDR5",
        0x23 => "LPDDR5",
        _ => "Unknown",
    };

    internal static string MapSmbiosFormFactor(byte code) => code switch
    {
        0x09 => "DIMM",
        0x0D => "SO-DIMM",
        0x0B => "RIMM",
        0x0C => "SRIMM",
        0x0E => "SMD",
        0x0F => "Die",
        0x08 => "Row of Chips",
        _ => "Module",
    };

    internal static string NormalizeMemoryManufacturer(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Unknown";
        }

        var trimmed = raw.Trim();
        var upper = trimmed.ToUpperInvariant();

        // Common JEDEC 2-byte / 6-byte hex manufacturer codes embedded in OEM SMBIOS tables.
        if (upper.StartsWith("80CE", StringComparison.Ordinal) || upper.Contains("SAMSUNG", StringComparison.Ordinal))
        {
            return "Samsung";
        }

        if (upper.StartsWith("80AD", StringComparison.Ordinal) || upper.Contains("HYNIX", StringComparison.Ordinal))
        {
            return "SK Hynix";
        }

        if (upper.StartsWith("802C", StringComparison.Ordinal) || upper.Contains("MICRON", StringComparison.Ordinal))
        {
            return "Micron";
        }

        if (upper.StartsWith("859B", StringComparison.Ordinal) || upper.Contains("CRUCIAL", StringComparison.Ordinal))
        {
            return "Crucial";
        }

        if (upper.StartsWith("0198", StringComparison.Ordinal) || upper.Contains("KINGSTON", StringComparison.Ordinal))
        {
            return "Kingston";
        }

        if (upper.StartsWith("029E", StringComparison.Ordinal) || upper.Contains("CORSAIR", StringComparison.Ordinal))
        {
            return "Corsair";
        }

        if (upper.StartsWith("04CD", StringComparison.Ordinal) || upper.Contains("G.SKILL", StringComparison.Ordinal) || upper.Contains("G SKILL", StringComparison.Ordinal))
        {
            return "G.Skill";
        }

        if (upper.StartsWith("04CB", StringComparison.Ordinal) || upper.Contains("ADATA", StringComparison.Ordinal))
        {
            return "ADATA";
        }

        if (upper.StartsWith("04EF", StringComparison.Ordinal) || upper.Contains("TEAM", StringComparison.Ordinal))
        {
            return "TeamGroup";
        }

        if (upper.StartsWith("830B", StringComparison.Ordinal) || upper.Contains("NANYA", StringComparison.Ordinal))
        {
            return "Nanya";
        }

        return trimmed.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("Not Specified", StringComparison.OrdinalIgnoreCase)
            ? "Unknown"
            : trimmed;
    }

    private static string ResolveSmbiosString(List<string> strings, byte index) =>
        index > 0 && index <= strings.Count ? strings[index - 1] : string.Empty;

    private static SystemMemoryInfo CreateEmptyMemoryInfo(int totalSlots = 0) => new(
        TotalSlots: totalSlots,
        PopulatedSlots: 0,
        TotalInstalledBytes: 0,
        PrimaryMemoryType: "RAM",
        EffectiveSpeedMtPerSec: null,
        PerModuleBusWidthBits: null,
        AggregateBusWidthBits: null,
        ChannelSummary: string.Empty,
        Modules: []);

    private static byte[] ReadRawSmbiosTable()
    {
        try
        {
            var size = NativeMethods.GetSystemFirmwareTable(FirmwareTableProviderRsmb, 0, null, 0);
            if (size is < 12 or > 4 * 1024 * 1024)
            {
                return [];
            }

            var buffer = new byte[size];
            var read = NativeMethods.GetSystemFirmwareTable(FirmwareTableProviderRsmb, 0, buffer, size);
            return read == size ? buffer : [];
        }
        catch
        {
            return [];
        }
    }

    private static (int PhysicalCores, int L2CacheKb, int L3CacheKb) ReadWindowsCpuTopology()
    {
        if (!OperatingSystem.IsWindows())
        {
            return (0, 0, 0);
        }

        var cores = CountLogicalProcessorInfoEntries(RelationProcessorCore);
        var (l2Kb, l3Kb) = ReadCacheSizesKb();
        return (cores, l2Kb, l3Kb);
    }

    private static int CountLogicalProcessorInfoEntries(int relationship)
    {
        try
        {
            uint len = 0;
            _ = NativeMethods.GetLogicalProcessorInformationEx(relationship, IntPtr.Zero, ref len);
            if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || len is 0 or > 1024 * 1024)
            {
                return 0;
            }

            var buffer = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!NativeMethods.GetLogicalProcessorInformationEx(relationship, buffer, ref len))
                {
                    return 0;
                }

                var count = 0;
                var offset = 0;
                while (offset + 8 <= len)
                {
                    var rel = Marshal.ReadInt32(buffer, offset);
                    var size = Marshal.ReadInt32(buffer, offset + 4);
                    if (size < 8 || offset + size > len)
                    {
                        break;
                    }

                    if (rel == relationship)
                    {
                        count++;
                    }

                    offset += size;
                }

                return count;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return 0;
        }
    }

    private static (int L2Kb, int L3Kb) ReadCacheSizesKb()
    {
        try
        {
            uint len = 0;
            _ = NativeMethods.GetLogicalProcessorInformationEx(RelationCache, IntPtr.Zero, ref len);
            if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || len is 0 or > 1024 * 1024)
            {
                return (0, 0);
            }

            var buffer = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!NativeMethods.GetLogicalProcessorInformationEx(RelationCache, buffer, ref len))
                {
                    return (0, 0);
                }

                long l2Bytes = 0;
                long l3Bytes = 0;
                var offset = 0;
                while (offset + 20 <= len)
                {
                    var rel = Marshal.ReadInt32(buffer, offset);
                    var size = Marshal.ReadInt32(buffer, offset + 4);
                    if (size < 20 || offset + size > len)
                    {
                        break;
                    }

                    // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX: [0..3]=Relationship, [4..7]=Size,
                    // CACHE_RELATIONSHIP starts at +8: [8]=Level, [9]=Associativity, [10..11]=LineSize, [12..15]=CacheSize
                    if (rel == RelationCache)
                    {
                        var level = Marshal.ReadByte(buffer, offset + 8);
                        var cacheSizeBytes = (uint)Marshal.ReadInt32(buffer, offset + 12);
                        if (level == 2)
                        {
                            l2Bytes += cacheSizeBytes;
                        }
                        else if (level == 3)
                        {
                            l3Bytes += cacheSizeBytes;
                        }
                    }

                    offset += size;
                }

                return ((int)(l2Bytes / 1024), (int)(l3Bytes / 1024));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return (0, 0);
        }
    }

    private static List<PhysicalDiskInfo> ReadPhysicalDiskModelsFromRegistry()
    {
        var results = new List<PhysicalDiskInfo>(4);
        if (!OperatingSystem.IsWindows())
        {
            return results;
        }

        try
        {
            using var enumKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\disk\Enum", writable: false);
            if (enumKey is null)
            {
                return results;
            }

            var countObj = enumKey.GetValue("Count");
            var count = countObj is int i ? Math.Clamp(i, 0, 32) : 0;

            for (var idx = 0; idx < count; idx++)
            {
                var instancePath = enumKey.GetValue(idx.ToString(CultureInfo.InvariantCulture)) as string;
                if (string.IsNullOrWhiteSpace(instancePath))
                {
                    continue;
                }

                string? friendly = null;
                try
                {
                    using var devKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instancePath}", writable: false);
                    friendly = devKey?.GetValue("FriendlyName") as string
                        ?? devKey?.GetValue("DeviceDesc") as string;
                }
                catch
                {
                    // Fallback to instance identifier parsing below.
                }

                var model = string.IsNullOrWhiteSpace(friendly)
                    ? ParseDiskNameFromInstance(instancePath, idx)
                    : friendly.Trim();

                var bus = InferBusType(instancePath, model);
                results.Add(new PhysicalDiskInfo(idx, model, bus));
            }
        }
        catch
        {
            // Return whatever was discovered cleanly.
        }

        return results;
    }

    internal static string InferBusType(string instancePath, string model)
    {
        var combined = $"{instancePath} {model}".ToUpperInvariant();
        if (combined.Contains("NVME", StringComparison.Ordinal))
        {
            return "NVMe";
        }

        if (combined.Contains("USBSTOR", StringComparison.Ordinal) || combined.Contains("USB", StringComparison.Ordinal))
        {
            return "USB";
        }

        if (combined.Contains("SATA", StringComparison.Ordinal) || combined.Contains("AHCI", StringComparison.Ordinal))
        {
            return "SATA";
        }

        if (combined.Contains("RAID", StringComparison.Ordinal))
        {
            return "RAID";
        }

        return "Storage";
    }

    private static string ParseDiskNameFromInstance(string instancePath, int index)
    {
        var prodMarker = "Prod_";
        var idx = instancePath.IndexOf(prodMarker, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var start = idx + prodMarker.Length;
            var end = instancePath.IndexOfAny(['\\', '&'], start);
            var raw = end > start ? instancePath[start..end] : instancePath[start..];
            var clean = raw.Replace('_', ' ').Trim();
            if (!string.IsNullOrWhiteSpace(clean))
            {
                return clean;
            }
        }

        return $"Physical Drive {index}";
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint GetSystemFirmwareTable(
            uint firmwareTableProviderSignature,
            uint firmwareTableId,
            [Out] byte[]? firmwareTableBuffer,
            uint bufferSize);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetLogicalProcessorInformationEx(
            int relationshipType,
            IntPtr buffer,
            ref uint returnedLength);
    }
}
