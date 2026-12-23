using System.Net.NetworkInformation;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Zero-WMI, zero-dependency standard-user physical network adapter telemetry provider
/// built on System.Net.NetworkInformation.NetworkInterface.
/// Replaces LibreHardwareMonitor's network module to avoid enumerating 30+ virtual WFP/QoS/Miniport pseudo-adapters.
/// </summary>
public sealed class WindowsNetworkTelemetryProvider
{
    public const string ProviderDisplayName = "Windows NetworkInterface";

    private readonly object _gate = new();
    private readonly Dictionary<string, InterfaceSampleState> _previous = new(StringComparer.Ordinal);

    private readonly record struct InterfaceSampleState(long BytesReceived, long BytesSent, DateTimeOffset TimestampUtc);

    public (IReadOnlyList<HardwareDeviceInfo> Devices, IReadOnlyList<HardwareSensorReading> Readings) Collect(DateTimeOffset capturedUtc)
    {
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return ([], []);
        }

        var devices = new List<HardwareDeviceInfo>(4);
        var readings = new List<HardwareSensorReading>(12);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < interfaces.Length; i++)
        {
            var nic = interfaces[i];
            if (!IsPhysicalActiveInterface(nic))
            {
                continue;
            }

            var nicId = string.IsNullOrWhiteSpace(nic.Id) ? nic.Name : nic.Id;
            seenIds.Add(nicId);

            var displayName = !string.IsNullOrWhiteSpace(nic.Description) ? nic.Description : nic.Name;
            var deviceId = $"net:{nicId}";

            devices.Add(new HardwareDeviceInfo(
                DeviceId: deviceId,
                ParentDeviceId: null,
                Name: displayName,
                Category: HardwareCategory.Network,
                ProviderName: ProviderDisplayName,
                IsAvailable: true,
                DiscoveredUtc: capturedUtc,
                RawIdentifier: nicId));

            IPInterfaceStatistics stats;
            try
            {
                stats = nic.GetIPStatistics();
            }
            catch (NetworkInformationException)
            {
                continue;
            }
            catch (PlatformNotSupportedException)
            {
                continue;
            }

            double? downloadMBs = null;
            double? uploadMBs = null;
            double? utilizationPct = null;

            lock (_gate)
            {
                if (_previous.TryGetValue(nicId, out var prev))
                {
                    var elapsedSeconds = (capturedUtc - prev.TimestampUtc).TotalSeconds;
                    if (elapsedSeconds >= 0.1)
                    {
                        var rxDelta = Math.Max(0L, stats.BytesReceived - prev.BytesReceived);
                        var txDelta = Math.Max(0L, stats.BytesSent - prev.BytesSent);

                        // True decimal MB/s (1 MB = 1,000,000 B) so MB/s * 8.0 == exact Mbps.
                        downloadMBs = rxDelta / elapsedSeconds / 1_000_000.0;
                        uploadMBs = txDelta / elapsedSeconds / 1_000_000.0;

                        if (nic.Speed > 0)
                        {
                            var totalBitsPerSec = ((rxDelta + txDelta) * 8.0) / elapsedSeconds;
                            utilizationPct = Math.Clamp((totalBitsPerSec / nic.Speed) * 100.0, 0.0, 100.0);
                        }
                    }
                }

                _previous[nicId] = new InterfaceSampleState(stats.BytesReceived, stats.BytesSent, capturedUtc);
            }

            readings.Add(SensorReadingNormalizer.Normalize(
                sensorId: $"{deviceId}/download",
                deviceId: deviceId,
                deviceName: displayName,
                category: HardwareCategory.Network,
                sensorName: "Download Speed",
                sensorType: HardwareSensorType.Throughput,
                rawValue: downloadMBs,
                timestampUtc: capturedUtc,
                providerName: ProviderDisplayName));

            readings.Add(SensorReadingNormalizer.Normalize(
                sensorId: $"{deviceId}/upload",
                deviceId: deviceId,
                deviceName: displayName,
                category: HardwareCategory.Network,
                sensorName: "Upload Speed",
                sensorType: HardwareSensorType.Throughput,
                rawValue: uploadMBs,
                timestampUtc: capturedUtc,
                providerName: ProviderDisplayName));

            if (utilizationPct.HasValue)
            {
                readings.Add(SensorReadingNormalizer.Normalize(
                    sensorId: $"{deviceId}/utilization",
                    deviceId: deviceId,
                    deviceName: displayName,
                    category: HardwareCategory.Network,
                    sensorName: "Network Utilization",
                    sensorType: HardwareSensorType.Load,
                    rawValue: utilizationPct,
                    timestampUtc: capturedUtc,
                    providerName: ProviderDisplayName));
            }
        }

        // Evict disconnected adapters from state cache.
        lock (_gate)
        {
            if (_previous.Count > seenIds.Count)
            {
                List<string>? stale = null;
                foreach (var key in _previous.Keys)
                {
                    if (!seenIds.Contains(key))
                    {
                        stale ??= [];
                        stale.Add(key);
                    }
                }

                if (stale is not null)
                {
                    for (var i = 0; i < stale.Count; i++)
                    {
                        _previous.Remove(stale[i]);
                    }
                }
            }
        }

        return (devices, readings);
    }

    internal static bool IsPhysicalActiveInterface(NetworkInterface nic)
    {
        if (nic.OperationalStatus != OperationalStatus.Up)
        {
            return false;
        }

        var supportedType = nic.NetworkInterfaceType is
            NetworkInterfaceType.Ethernet or
            NetworkInterfaceType.GigabitEthernet or
            NetworkInterfaceType.FastEthernetT or
            NetworkInterfaceType.FastEthernetFx or
            NetworkInterfaceType.Wireless80211;

        if (!supportedType)
        {
            return false;
        }

        return !HardwareSensorHelper.IsPseudoNetworkAdapter(nic.Description)
            && !HardwareSensorHelper.IsPseudoNetworkAdapter(nic.Name);
    }
}
