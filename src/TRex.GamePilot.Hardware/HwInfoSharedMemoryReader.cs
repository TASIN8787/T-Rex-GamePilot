using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

public sealed record HwInfoSharedMemorySnapshot(
    bool IsMapped,
    uint Version,
    uint Revision,
    uint SensorCount,
    uint ReadingCount,
    IReadOnlyList<HardwareDeviceInfo> Devices,
    IReadOnlyList<HardwareSensorReading> Readings)
{
    public static HwInfoSharedMemorySnapshot Empty { get; } = new(false, 0, 0, 0, 0, [], []);
}

/// <summary>
/// Passive read-only parser for HWiNFO64 Shared Memory (Global\HWiNFO_SENS_SM2).
/// Never bundles HWiNFO binaries, never requests elevation, enforces strict buffer bounds (max 16 MB),
/// and allows standard-user GamePilot sessions to receive live CPU/GPU/VRM/Fan/SMART readings when
/// the user opts in and runs HWiNFO64 with Shared Memory Support enabled.
/// </summary>
public sealed class HwInfoSharedMemoryReader
{
    public const string ProviderDisplayName = "HWiNFO64 (Shared Memory)";
    public const string DefaultMappingName = @"Global\HWiNFO_SENS_SM2";
    public const string DefaultMutexName = @"Global\HWiNFO_SM2_MUTEX";
    public const uint ExpectedSignature = 0x53695748; // "HWiS" little-endian

    public const int HeaderSizeBytes = 44;
    public const int MinSensorElementSizeBytes = 264;
    public const int MinReadingElementSizeBytes = 316;
    private const int MaxSharedMemoryBytes = 16 * 1024 * 1024;
    private const uint MaxSensorElements = 256;
    private const uint MaxReadingElements = 4_096;
    private const uint FileMapRead = 0x0004;

    private readonly string _mappingName;
    private readonly string _mutexName;

    public HwInfoSharedMemoryReader(
        string mappingName = DefaultMappingName,
        string mutexName = DefaultMutexName)
    {
        _mappingName = string.IsNullOrWhiteSpace(mappingName) ? DefaultMappingName : mappingName;
        _mutexName = string.IsNullOrWhiteSpace(mutexName) ? DefaultMutexName : mutexName;
    }

    public HwInfoSharedMemorySnapshot TryReadSnapshot(DateTimeOffset capturedUtc)
    {
        if (!OperatingSystem.IsWindows())
        {
            return HwInfoSharedMemorySnapshot.Empty;
        }

        var mapHandle = NativeMethods.OpenFileMappingW(FileMapRead, false, _mappingName);
        if (mapHandle == IntPtr.Zero)
        {
            return HwInfoSharedMemorySnapshot.Empty;
        }

        try
        {
            // Step 1: Map only the 44-byte header to validate signature and exact required byte size safely.
            var headerView = NativeMethods.MapViewOfFile(mapHandle, FileMapRead, 0, 0, (UIntPtr)HeaderSizeBytes);
            if (headerView == IntPtr.Zero)
            {
                return HwInfoSharedMemorySnapshot.Empty;
            }

            ulong totalRequiredBytes;
            try
            {
                var managedHeader = new byte[HeaderSizeBytes];
                Marshal.Copy(headerView, managedHeader, 0, HeaderSizeBytes);

                if (!TryValidateHeader(managedHeader, out _, out _, out _, out _, out totalRequiredBytes))
                {
                    return HwInfoSharedMemorySnapshot.Empty;
                }
            }
            finally
            {
                _ = NativeMethods.UnmapViewOfFile(headerView);
            }

            if (totalRequiredBytes == 0 || totalRequiredBytes > MaxSharedMemoryBytes)
            {
                return HwInfoSharedMemorySnapshot.Empty;
            }

            var byteCount = (int)totalRequiredBytes;
            var snapshotBuffer = new byte[byteCount];

            // Step 2: Map the exact bounded region and copy under a brief optional HWiNFO mutex wait.
            Mutex? syncMutex = null;
            var lockAcquired = false;
            try
            {
                if (Mutex.TryOpenExisting(_mutexName, out syncMutex))
                {
                    try
                    {
                        lockAcquired = syncMutex.WaitOne(15);
                    }
                    catch (AbandonedMutexException)
                    {
                        lockAcquired = true;
                    }
                }

                var fullView = NativeMethods.MapViewOfFile(mapHandle, FileMapRead, 0, 0, (UIntPtr)byteCount);
                if (fullView == IntPtr.Zero)
                {
                    return HwInfoSharedMemorySnapshot.Empty;
                }

                try
                {
                    Marshal.Copy(fullView, snapshotBuffer, 0, byteCount);
                }
                finally
                {
                    _ = NativeMethods.UnmapViewOfFile(fullView);
                }
            }
            finally
            {
                if (lockAcquired && syncMutex is not null)
                {
                    try
                    {
                        syncMutex.ReleaseMutex();
                    }
                    catch (ApplicationException)
                    {
                        // Ignore release error if mutex ownership changed.
                    }
                }

                syncMutex?.Dispose();
            }

            return ParseBuffer(snapshotBuffer, capturedUtc);
        }
        catch
        {
            // Never let optional shared-memory errors disrupt core hardware telemetry.
            return HwInfoSharedMemorySnapshot.Empty;
        }
        finally
        {
            _ = NativeMethods.CloseHandle(mapHandle);
        }
    }

    /// <summary>
    /// Pure managed parser for a HWiNFO SM2 binary buffer (100% deterministic & testable without HWiNFO64 installed).
    /// </summary>
    public static HwInfoSharedMemorySnapshot ParseBuffer(ReadOnlySpan<byte> buffer, DateTimeOffset capturedUtc)
    {
        if (!TryValidateHeader(
            buffer,
            out var version,
            out var revision,
            out var sensorCount,
            out var readingCount,
            out var totalRequiredBytes))
        {
            return HwInfoSharedMemorySnapshot.Empty;
        }

        if ((ulong)buffer.Length < totalRequiredBytes)
        {
            return HwInfoSharedMemorySnapshot.Empty;
        }

        var sensorOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(20, 4));
        var sensorSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(24, 4));
        var readingOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(32, 4));
        var readingSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(36, 4));

        var devices = new List<HardwareDeviceInfo>((int)sensorCount);
        var deviceByIndex = new Dictionary<uint, HardwareDeviceInfo>((int)sensorCount);

        for (uint i = 0; i < sensorCount; i++)
        {
            var offset = (int)(sensorOffset + (i * sensorSize));
            var slice = buffer.Slice(offset, (int)sensorSize);

            var dwSensorId = BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(0, 4));
            var dwSensorInst = BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(4, 4));
            var nameOrig = ReadNullTerminatedAnsi(slice.Slice(8, 128));
            var nameUser = ReadNullTerminatedAnsi(slice.Slice(136, 128));
            var displayName = !string.IsNullOrWhiteSpace(nameUser) ? nameUser : nameOrig;
            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = $"HWiNFO Sensor {i}";
            }

            var category = ClassifyDeviceCategory(displayName);
            var deviceId = $"hwinfo:{dwSensorId:X8}:{dwSensorInst}:{i}";

            var device = new HardwareDeviceInfo(
                DeviceId: deviceId,
                ParentDeviceId: null,
                Name: displayName,
                Category: category,
                ProviderName: ProviderDisplayName,
                IsAvailable: true,
                DiscoveredUtc: capturedUtc,
                RawIdentifier: $"{dwSensorId:X8}/{dwSensorInst}");

            devices.Add(device);
            deviceByIndex[i] = device;
        }

        var readings = new List<HardwareSensorReading>((int)readingCount);
        for (uint i = 0; i < readingCount; i++)
        {
            var offset = (int)(readingOffset + (i * readingSize));
            var slice = buffer.Slice(offset, (int)readingSize);

            var dwType = BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(0, 4));
            var dwSensorIndex = BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(4, 4));
            var dwReadingId = BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(8, 4));
            var labelOrig = ReadNullTerminatedAnsi(slice.Slice(12, 128));
            var labelUser = ReadNullTerminatedAnsi(slice.Slice(140, 128));
            var unit = ReadNullTerminatedAnsi(slice.Slice(268, 16));
            var value = BinaryPrimitives.ReadDoubleLittleEndian(slice.Slice(284, 8));

            if (!deviceByIndex.TryGetValue(dwSensorIndex, out var parentDevice))
            {
                continue;
            }

            var label = !string.IsNullOrWhiteSpace(labelUser) ? labelUser : labelOrig;
            if (string.IsNullOrWhiteSpace(label))
            {
                continue;
            }

            var mappedType = MapReadingType(dwType, unit, label, out var normalizedValue, value);
            if (mappedType == HardwareSensorType.Unknown)
            {
                continue;
            }

            var readingCategory = mappedType == HardwareSensorType.Fan && parentDevice.Category == HardwareCategory.Motherboard
                ? HardwareCategory.Cooling
                : parentDevice.Category;

            readings.Add(SensorReadingNormalizer.Normalize(
                sensorId: $"hwinfo:{parentDevice.RawIdentifier}:{dwReadingId:X8}:{i}",
                deviceId: parentDevice.DeviceId,
                deviceName: parentDevice.Name,
                category: readingCategory,
                sensorName: label,
                sensorType: mappedType,
                rawValue: double.IsFinite(normalizedValue) ? normalizedValue : null,
                timestampUtc: capturedUtc,
                providerName: ProviderDisplayName));
        }

        return new HwInfoSharedMemorySnapshot(
            IsMapped: true,
            Version: version,
            Revision: revision,
            SensorCount: sensorCount,
            ReadingCount: readingCount,
            Devices: devices,
            Readings: readings);
    }

    private static bool TryValidateHeader(
        ReadOnlySpan<byte> header,
        out uint version,
        out uint revision,
        out uint sensorCount,
        out uint readingCount,
        out ulong totalRequiredBytes)
    {
        version = 0;
        revision = 0;
        sensorCount = 0;
        readingCount = 0;
        totalRequiredBytes = 0;

        if (header.Length < HeaderSizeBytes)
        {
            return false;
        }

        var signature = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0, 4));
        if (signature != ExpectedSignature)
        {
            return false;
        }

        version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
        revision = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
        // PollTime = bytes 12..19 (long)
        var sensorOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20, 4));
        var sensorSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(24, 4));
        sensorCount = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(28, 4));
        var readingOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(32, 4));
        var readingSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(36, 4));
        readingCount = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(40, 4));

        if (sensorCount > MaxSensorElements || readingCount > MaxReadingElements)
        {
            return false;
        }

        if (sensorCount > 0 && (sensorSize < MinSensorElementSizeBytes || sensorOffset < HeaderSizeBytes))
        {
            return false;
        }

        if (readingCount > 0 && (readingSize < MinReadingElementSizeBytes || readingOffset < HeaderSizeBytes))
        {
            return false;
        }

        var sensorEnd = sensorCount > 0 ? (ulong)sensorOffset + ((ulong)sensorCount * sensorSize) : HeaderSizeBytes;
        var readingEnd = readingCount > 0 ? (ulong)readingOffset + ((ulong)readingCount * readingSize) : HeaderSizeBytes;
        totalRequiredBytes = Math.Max(HeaderSizeBytes, Math.Max(sensorEnd, readingEnd));

        return totalRequiredBytes <= MaxSharedMemoryBytes;
    }

    private static HardwareCategory ClassifyDeviceCategory(string name)
    {
        if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Intel Core", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Processor", StringComparison.OrdinalIgnoreCase))
        {
            return HardwareCategory.Processor;
        }

        if (name.Contains("GPU", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Arc", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Iris", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("UHD Graphics", StringComparison.OrdinalIgnoreCase))
        {
            return HardwareCategory.Graphics;
        }

        if (name.Contains("Memory", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("DIMM", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("RAM", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("SPD", StringComparison.OrdinalIgnoreCase))
        {
            return HardwareCategory.Memory;
        }

        if (name.Contains("S.M.A.R.T", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Drive", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("NVMe", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("SSD", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("HDD", StringComparison.OrdinalIgnoreCase))
        {
            return HardwareCategory.Storage;
        }

        if (name.Contains("Network", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Ethernet", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("WLAN", StringComparison.OrdinalIgnoreCase))
        {
            return HardwareCategory.Network;
        }

        if (name.Contains("Cooler", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Fan", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Pump", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Commander", StringComparison.OrdinalIgnoreCase))
        {
            return HardwareCategory.Cooling;
        }

        return HardwareCategory.Motherboard;
    }

    private static HardwareSensorType MapReadingType(
        uint dwType,
        string unit,
        string label,
        out double normalizedValue,
        double rawValue)
    {
        normalizedValue = rawValue;

        switch (dwType)
        {
            case 1: // SENSOR_TYPE_TEMP
                if (unit.Contains('F', StringComparison.OrdinalIgnoreCase))
                {
                    normalizedValue = (rawValue - 32.0) * (5.0 / 9.0);
                }

                return HardwareSensorType.Temperature;
            case 2: // SENSOR_TYPE_VOLT
                if (string.Equals(unit, "mV", StringComparison.OrdinalIgnoreCase))
                {
                    normalizedValue = rawValue / 1000.0;
                }

                return HardwareSensorType.Voltage;
            case 3: // SENSOR_TYPE_FAN
                return HardwareSensorType.Fan;
            case 5: // SENSOR_TYPE_POWER
                return HardwareSensorType.Power;
            case 6: // SENSOR_TYPE_CLOCK
                if (string.Equals(unit, "GHz", StringComparison.OrdinalIgnoreCase))
                {
                    normalizedValue = rawValue * 1000.0;
                }

                return HardwareSensorType.Clock;
            case 7: // SENSOR_TYPE_USAGE
                return HardwareSensorType.Load;
            case 8: // SENSOR_TYPE_OTHER (infer cleanly from unit/label)
                if (string.Equals(unit, "GB", StringComparison.OrdinalIgnoreCase))
                {
                    return HardwareSensorType.Data;
                }

                if (string.Equals(unit, "MB", StringComparison.OrdinalIgnoreCase))
                {
                    if (label.Contains("Memory", StringComparison.OrdinalIgnoreCase) ||
                        label.Contains("VRAM", StringComparison.OrdinalIgnoreCase))
                    {
                        normalizedValue = rawValue / 1024.0;
                        return HardwareSensorType.Data;
                    }

                    return HardwareSensorType.SmallData;
                }

                if (string.Equals(unit, "MB/s", StringComparison.OrdinalIgnoreCase))
                {
                    return HardwareSensorType.Throughput;
                }

                if (string.Equals(unit, "KB/s", StringComparison.OrdinalIgnoreCase))
                {
                    normalizedValue = rawValue / 1000.0;
                    return HardwareSensorType.Throughput;
                }

                if (string.Equals(unit, "%", StringComparison.Ordinal))
                {
                    return HardwareSensorType.Load;
                }

                return HardwareSensorType.Unknown;
            default:
                return HardwareSensorType.Unknown;
        }
    }

    private static string ReadNullTerminatedAnsi(ReadOnlySpan<byte> span)
    {
        var nullIndex = span.IndexOf((byte)0);
        var length = nullIndex >= 0 ? nullIndex : span.Length;
        return length == 0 ? string.Empty : Encoding.Latin1.GetString(span.Slice(0, length)).Trim();
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr OpenFileMappingW(
            uint dwDesiredAccess,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
            string lpName);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr MapViewOfFile(
            IntPtr hFileMappingObject,
            uint dwDesiredAccess,
            uint dwFileOffsetHigh,
            uint dwFileOffsetLow,
            UIntPtr dwNumberOfBytesToMap);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr hObject);
    }
}
