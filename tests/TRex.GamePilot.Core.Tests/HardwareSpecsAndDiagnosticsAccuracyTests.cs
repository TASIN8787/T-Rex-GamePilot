using System.Buffers.Binary;
using System.Text;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Hardware;
using TRex.GamePilot.Infrastructure.Diagnostics;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class HardwareSpecsAndDiagnosticsAccuracyTests
{
    private sealed class StubStorageProvider(IReadOnlyList<StorageVolumeInfo> volumes) : IStorageVolumeProvider
    {
        public IReadOnlyList<StorageVolumeInfo> GetFixedVolumes() => volumes;
    }

    private sealed class StubSystemSpecsProvider(SystemHardwareSpecs specs) : ISystemHardwareInfoProvider
    {
        public SystemHardwareSpecs GetSystemSpecs() => specs;
    }

    [Fact]
    public void SmbiosParser_DecodesDdr4DualChannelModulesAndCpuTopologyAccurately()
    {
        var table = BuildSyntheticSmbiosBuffer(
            cpuMaxMhz: 4800,
            cpuBaseMhz: 1800,
            cpuCores: 4,
            cpuThreads: 8,
            totalSlots: 2,
            dimms:
            [
                ("DIMM A", 16384, 0x1A, 0x0D, 2400, 2400, 64, 64, "80CE000080CE", "M471A2K43CB1-CRC"),
                ("DIMM B", 16384, 0x1A, 0x0D, 2400, 2400, 64, 64, "80CE000080CE", "M471A2K43CB1-CRC"),
            ]);

        var (cpu, mem) = WindowsSystemHardwareInfoProvider.ParseSmbiosTable(table);

        Assert.NotNull(cpu);
        Assert.Equal(4, cpu!.PhysicalCores);
        Assert.Equal(8, cpu.LogicalProcessors);
        Assert.Equal(4800, cpu.MaxBoostClockMhz);
        Assert.Equal(1800, cpu.BaseClockMhz);

        Assert.Equal(2, mem.TotalSlots);
        Assert.Equal(2, mem.PopulatedSlots);
        Assert.Equal(32L * 1024 * 1024 * 1024, mem.TotalInstalledBytes);
        Assert.Equal("DDR4", mem.PrimaryMemoryType);
        Assert.Equal(2400, mem.EffectiveSpeedMtPerSec);
        Assert.Equal(64, mem.PerModuleBusWidthBits);
        Assert.Equal(128, mem.AggregateBusWidthBits);
        Assert.Equal("Dual-Channel (128-bit)", mem.ChannelSummary);
        Assert.Equal(2, mem.Modules.Count);
        Assert.Equal("Samsung", mem.Modules[0].Manufacturer);
        Assert.Equal("SO-DIMM", mem.Modules[0].FormFactor);
        Assert.Equal("M471A2K43CB1-CRC", mem.Modules[0].PartNumber);
    }

    [Fact]
    public void SmbiosParser_DecodesDdr5EccDesktopModulesCleanly()
    {
        var table = BuildSyntheticSmbiosBuffer(
            cpuMaxMhz: 5700,
            cpuBaseMhz: 4200,
            cpuCores: 8,
            cpuThreads: 16,
            totalSlots: 4,
            dimms:
            [
                ("DIMM_A2", 32768, 0x22, 0x09, 6000, 6000, 64, 72, "04CD00000000", "F5-6000J3038F32G"),
                ("DIMM_B2", 32768, 0x22, 0x09, 6000, 6000, 64, 72, "04CD00000000", "F5-6000J3038F32G"),
            ]);

        var (_, mem) = WindowsSystemHardwareInfoProvider.ParseSmbiosTable(table);

        Assert.Equal(4, mem.TotalSlots);
        Assert.Equal(2, mem.PopulatedSlots);
        Assert.Equal("DDR5", mem.PrimaryMemoryType);
        Assert.Equal(6000, mem.EffectiveSpeedMtPerSec);
        Assert.Equal("G.Skill", mem.Modules[0].Manufacturer);
        Assert.Equal("DIMM", mem.Modules[0].FormFactor);
        Assert.Equal(72, mem.Modules[0].TotalWidthBits);
    }

    [Fact]
    public void HardwareProjection_DisplaysAccuratePhysicalCoresLiveClockRamSpecsAndStorageFreeWithSpeed()
    {
        var now = new DateTimeOffset(2026, 12, 24, 6, 0, 0, TimeSpan.Zero);
        const long giB = 1024L * 1024 * 1024;

        var specs = new SystemHardwareSpecs(
            Cpu: new CpuTopologyInfo(4, 8, 1800, 4800, 5120, 12288),
            Memory: new SystemMemoryInfo(
                TotalSlots: 2,
                PopulatedSlots: 2,
                TotalInstalledBytes: 32L * giB,
                PrimaryMemoryType: "DDR4",
                EffectiveSpeedMtPerSec: 2400,
                PerModuleBusWidthBits: 64,
                AggregateBusWidthBits: 128,
                ChannelSummary: "Dual-Channel (128-bit)",
                Modules:
                [
                    new("DIMM A", 16L * giB, "DDR4", 2400, 2400, 64, 64, "SO-DIMM", "Samsung", "M471A2K43CB1-CRC"),
                    new("DIMM B", 16L * giB, "DDR4", 2400, 2400, 64, 64, "SO-DIMM", "Samsung", "M471A2K43CB1-CRC"),
                ]),
            Disks: [new PhysicalDiskInfo(0, "PC SN740 NVMe WD 512GB", "NVMe")]);

        var devices = new List<HardwareDeviceInfo>
        {
            new("lhm:/intelcpu/0", null, "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "LibreHardwareMonitor", true, now),
            new("lhm:/ram", null, "Total Memory", HardwareCategory.Memory, "LibreHardwareMonitor", true, now),
            new("lhm:/vram", null, "Virtual Memory", HardwareCategory.Memory, "LibreHardwareMonitor", true, now),
            new("winpdh:disk/0", null, "PC SN740 NVMe WD 512GB (C:)", HardwareCategory.Storage, "Windows PDH", true, now),
        };

        var readings = new List<HardwareSensorReading>
        {
            new("cpu-load", "lhm:/intelcpu/0", "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "CPU Total", HardwareSensorType.Load, 28.0, "%", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("cpu-c1t1", "lhm:/intelcpu/0", "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "CPU Core #1 Thread #1", HardwareSensorType.Load, 20.0, "%", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("cpu-c1t2", "lhm:/intelcpu/0", "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "CPU Core #1 Thread #2", HardwareSensorType.Load, 15.0, "%", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("winpdh:cpu/clock/effective", "winpdh:cpu", "CPU", HardwareCategory.Processor, "CPU Effective Clock", HardwareSensorType.Clock, 2450.0, "MHz", now, "Windows PDH", SensorQuality.Valid),
            new("cpu-pwr", "lhm:/intelcpu/0", "11th Gen Intel Core i7-1185G7", HardwareCategory.Processor, "CPU Package", HardwareSensorType.Power, null, "W", now, "LibreHardwareMonitor", SensorQuality.Unavailable, "RAPL locked"),
            new("ram-used", "lhm:/ram", "Total Memory", HardwareCategory.Memory, "Memory Used", HardwareSensorType.Data, 15.3, "GB", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("ram-avail", "lhm:/ram", "Total Memory", HardwareCategory.Memory, "Memory Available", HardwareSensorType.Data, 16.1, "GB", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("ram-load", "lhm:/ram", "Total Memory", HardwareCategory.Memory, "Memory", HardwareSensorType.Load, 49.0, "%", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("vram-used", "lhm:/vram", "Virtual Memory", HardwareCategory.Memory, "Memory Used", HardwareSensorType.Data, 21.4, "GB", now, "LibreHardwareMonitor", SensorQuality.Valid),
            new("winpdh:disk/0/read", "winpdh:disk/0", "PC SN740 NVMe WD 512GB (C:)", HardwareCategory.Storage, "Read Speed", HardwareSensorType.Throughput, 125.4, "MB/s", now, "Windows PDH", SensorQuality.Valid),
            new("winpdh:disk/0/write", "winpdh:disk/0", "PC SN740 NVMe WD 512GB (C:)", HardwareCategory.Storage, "Write Speed", HardwareSensorType.Throughput, 42.1, "MB/s", now, "Windows PDH", SensorQuality.Valid),
            new("winpdh:disk/0/active", "winpdh:disk/0", "PC SN740 NVMe WD 512GB (C:)", HardwareCategory.Storage, "Drive Active Time", HardwareSensorType.Load, 38.0, "%", now, "Windows PDH", SensorQuality.Valid),
        };

        var storage = new StubStorageProvider([new StorageVolumeInfo(@"C:\", "Local Disk", "NTFS", (long)(475.8 * giB), (long)(152.3 * giB))]);
        var projection = new HardwareProjectionService(storage, new StubSystemSpecsProvider(specs));
        var snapshot = new HardwarePollSnapshot(now, "LibreHardwareMonitor", ProviderConnectionState.Connected, devices, readings);

        var overview = projection.ProjectOverview(snapshot, _ => [], MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), true);
        var hardware = projection.ProjectHardware(snapshot, _ => [], MonitoringPreset.LowResource, TimeSpan.FromSeconds(2), true);

        // Accurate physical core count (4 cores, NOT 8 or 2 thread count) and live clock (2.45 GHz), no 0.0 W.
        var cpuCoresKpi = hardware.CpuKpis.Single(k => k.Id == "cpu-cores");
        Assert.Equal("4", cpuCoresKpi.PrimaryValue);
        Assert.Equal("cores", cpuCoresKpi.Unit);
        var cpuClockKpi = hardware.CpuKpis.Single(k => k.Id == "cpu-clock");
        Assert.Equal("2.45", cpuClockKpi.PrimaryValue);
        Assert.Equal("GHz", cpuClockKpi.Unit);
        var cpuPowerKpi = hardware.CpuKpis.Single(k => k.Id == "cpu-power");
        Assert.Equal("—", cpuPowerKpi.PrimaryValue);

        // Overview & Hardware Memory show DDR4-2400, 128-bit Dual-Channel, per-DIMM rows, and disambiguated Physical vs Virtual rows.
        var memTile = overview.KpiMetrics.Single(k => k.Id == "ram");
        Assert.Contains("DDR4-2400", memTile.Subtitle, StringComparison.Ordinal);
        Assert.Contains("Dual-Channel (128-bit)", memTile.FooterLine, StringComparison.Ordinal);
        Assert.Contains(hardware.MemorySensors, s => s.Label.Contains("DIMM A", StringComparison.Ordinal) && s.ValueDisplay == "2400 MT/s");
        Assert.Contains(hardware.MemorySensors, s => s.Label == "Physical RAM — Memory Used");
        Assert.Contains(hardware.MemorySensors, s => s.Label == "Virtual Memory (Commit) — Memory Used");

        // Overview & Hardware Storage show exact Free Capacity (152.3 GB free), physical model, and live Read/Write MB/s + Active %.
        var storageTile = overview.KpiMetrics.Single(k => k.Id == "storage");
        Assert.Equal("152.3", storageTile.PrimaryValue);
        Assert.Equal("GB free", storageTile.Unit);
        Assert.Contains("PC SN740 NVMe WD 512GB", storageTile.Subtitle, StringComparison.Ordinal);
        Assert.Contains("125.4 MB/s", storageTile.FooterLine, StringComparison.Ordinal);
        Assert.Contains("42.1 MB/s", storageTile.FooterLine, StringComparison.Ordinal);
        Assert.Contains(hardware.StorageDrives, r => r.Label.Contains("Free Capacity", StringComparison.Ordinal) && r.ValueDisplay == "152.3 GB free");
        Assert.Contains(hardware.StorageDrives, r => r.Label.Contains("Active 38%", StringComparison.Ordinal) && r.ValueDisplay.Contains("125.4 MB/s", StringComparison.Ordinal));
    }

    [Fact]
    public void DiagnosticsRuleEngine_RejectsUnrelatedEventLogProvidersSharingEventIds51_153_1000()
    {
        var engine = new DeterministicDiagnosticRuleEngine(new PersonalPathRedactor());
        var t0 = new DateTimeOffset(2026, 12, 24, 6, 0, 0, TimeSpan.Zero);

        var noisyNonErrorEvents = new List<WindowsEventLogQueryResult>
        {
            new("System", true,
            [
                // Real Windows 11 false positives seen in the wild:
                new("System", 51, "Microsoft-Windows-UserModePowerService", "Information", t0.AddMinutes(-10), "Power policy changed"),
                new("System", 153, "Microsoft-Windows-Kernel-Boot", "Information", t0.AddHours(-2), "Virtualization-based security policy"),
            ], "OK"),
            new("Application", true,
            [
                new("Application", 1000, ".NET Runtime", "Information", t0.AddMinutes(-5), "ClassifyFromHandle returned Demand"),
            ], "OK"),
        };

        var bundle = new DiagnosticEvidenceBundle(
            CapturedUtc: t0,
            ScanType: DiagnosticScanType.Full,
            HardwareSnapshot: null,
            LiveTelemetryWindow: [],
            StorageVolumes: [],
            RecentSessions: [],
            Games: [],
            UnfinishedJournalEntries: [],
            FrameRateStatus: null,
            IntegrationPreferences: [],
            EventLogResults: noisyNonErrorEvents,
            AppLogIssues: [],
            DatabaseHealth: null,
            MonitoringEnabled: true,
            IsActiveWorkloadObserved: false);

        var findings = engine.Evaluate(bundle);

        Assert.DoesNotContain(findings, f => f.RuleId == "DIAG-EVT-003");
        Assert.DoesNotContain(findings, f => f.RuleId == "DIAG-EVT-004");
    }

    [Fact]
    public void WindowsEventLogReader_BuildsProviderAndSeverityScopedXPathQueries()
    {
        var sysQuery = WindowsEventLogReader.BuildProviderScopedXPathQuery("System", [4101, 41, 6008, 7, 51, 153], 86_400_000);
        Assert.Contains("Provider[@Name='disk']", sysQuery, StringComparison.Ordinal);
        Assert.Contains("Provider[@Name='stornvme']", sysQuery, StringComparison.Ordinal);
        Assert.Contains("Level<=3", sysQuery, StringComparison.Ordinal);
        Assert.Contains("Provider[@Name='Microsoft-Windows-Kernel-Power']", sysQuery, StringComparison.Ordinal);

        var appQuery = WindowsEventLogReader.BuildProviderScopedXPathQuery("Application", [1000, 1002], 86_400_000);
        Assert.Contains("Provider[@Name='Application Error']", appQuery, StringComparison.Ordinal);
        Assert.Contains("Provider[@Name='Application Hang']", appQuery, StringComparison.Ordinal);
        Assert.Contains("Level<=2", appQuery, StringComparison.Ordinal);
    }

    [Fact]
    public void LiveWindowsSystemAndPdhProviders_CollectValidTopologyAndClockOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var specsProvider = new WindowsSystemHardwareInfoProvider();
        var specs = specsProvider.GetSystemSpecs();

        Assert.InRange(specs.Cpu.PhysicalCores, 1, Environment.ProcessorCount);
        Assert.Equal(Environment.ProcessorCount, specs.Cpu.LogicalProcessors);

        using var pdh = new WindowsPdhTelemetryProvider(specsProvider);
        var now = DateTimeOffset.UtcNow;
        _ = pdh.Collect(now); // baseline
        Thread.Sleep(250);
        var (devices, readings) = pdh.Collect(now.AddMilliseconds(250));

        var clock = Assert.Single(readings, r => r.SensorId == "winpdh:cpu/clock/effective");
        Assert.Equal(SensorQuality.Valid, clock.Quality);
        Assert.True(clock.Value is > 200.0 and < 10_000.0);
        Assert.NotEmpty(devices);
        Assert.Contains(readings, r => r.Category == HardwareCategory.Storage && r.SensorType == HardwareSensorType.Throughput);
    }

    [Fact]
    public async Task LiveWindowsEventLogReader_ReturnsZeroFalsePositiveStorageOrDotNetInfoEvents()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var reader = new WindowsEventLogReader(new PersonalPathRedactor());
        var sysRes = await reader.QueryRelevantEventsAsync("System", [4101, 41, 6008, 7, 51, 153], TimeSpan.FromDays(7), 25);
        var appRes = await reader.QueryRelevantEventsAsync("Application", [1000, 1002], TimeSpan.FromDays(7), 25);

        Assert.True(sysRes.AccessPermitted);
        Assert.True(appRes.AccessPermitted);

        // Must never return unrelated Windows info providers that reuse Event IDs 51, 153, or 1000.
        Assert.DoesNotContain(sysRes.Entries, e => e.ProviderName.Contains("UserModePowerService", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(sysRes.Entries, e => e.ProviderName.Contains("Kernel-Boot", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(appRes.Entries, e => string.Equals(e.ProviderName, ".NET Runtime", StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] BuildSyntheticSmbiosBuffer(
        ushort cpuMaxMhz,
        ushort cpuBaseMhz,
        byte cpuCores,
        byte cpuThreads,
        ushort totalSlots,
        (string Slot, ushort SizeMb, byte MemType, byte FormFactor, ushort Speed, ushort CfgSpeed, ushort DataW, ushort TotalW, string Mfg, string Part)[] dimms)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        // Placeholder 8-byte RawSMBIOSData header
        bw.Write(new byte[8]);

        // Type 4: Processor Information (length 38)
        var t4 = new byte[38];
        t4[0] = 4;
        t4[1] = 38;
        BinaryPrimitives.WriteUInt16LittleEndian(t4.AsSpan(20, 2), cpuMaxMhz);
        BinaryPrimitives.WriteUInt16LittleEndian(t4.AsSpan(22, 2), cpuBaseMhz);
        t4[35] = cpuCores;
        t4[37] = cpuThreads;
        bw.Write(t4);
        bw.Write((ushort)0); // no strings

        // Type 16: Physical Memory Array (length 15)
        var t16 = new byte[15];
        t16[0] = 16;
        t16[1] = 15;
        BinaryPrimitives.WriteUInt16LittleEndian(t16.AsSpan(13, 2), totalSlots);
        bw.Write(t16);
        bw.Write((ushort)0); // no strings

        // Type 17: Memory Devices (length 34 each)
        foreach (var d in dimms)
        {
            var t17 = new byte[34];
            t17[0] = 17;
            t17[1] = 34;
            BinaryPrimitives.WriteUInt16LittleEndian(t17.AsSpan(8, 2), d.TotalW);
            BinaryPrimitives.WriteUInt16LittleEndian(t17.AsSpan(10, 2), d.DataW);
            if (d.SizeMb >= 32767)
            {
                // Per SMBIOS 2.7+ Spec 7.18.5: >= 32,767 MB sets Size=0x7FFF and writes 32-bit MB in ExtendedSize (+28).
                BinaryPrimitives.WriteUInt16LittleEndian(t17.AsSpan(12, 2), 0x7FFF);
                BinaryPrimitives.WriteUInt32LittleEndian(t17.AsSpan(28, 4), d.SizeMb);
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(t17.AsSpan(12, 2), d.SizeMb);
            }

            t17[14] = d.FormFactor;
            t17[16] = 1; // Slot string index
            t17[18] = d.MemType;
            BinaryPrimitives.WriteUInt16LittleEndian(t17.AsSpan(21, 2), d.Speed);
            t17[23] = 2; // Mfg string index
            t17[26] = 3; // Part string index
            BinaryPrimitives.WriteUInt16LittleEndian(t17.AsSpan(32, 2), d.CfgSpeed);
            bw.Write(t17);

            bw.Write(Encoding.ASCII.GetBytes(d.Slot));
            bw.Write((byte)0);
            bw.Write(Encoding.ASCII.GetBytes(d.Mfg));
            bw.Write((byte)0);
            bw.Write(Encoding.ASCII.GetBytes(d.Part));
            bw.Write((byte)0);
            bw.Write((byte)0); // end of structure strings
        }

        // Type 127: End-of-table
        bw.Write(new byte[] { 127, 4, 0, 0, 0, 0 });

        var all = ms.ToArray();
        all[1] = 3; // SMBIOS 3.2
        all[2] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(all.AsSpan(4, 4), (uint)(all.Length - 8));
        return all;
    }
}
