namespace TRex.GamePilot.Core.Hardware;

/// <summary>
/// Shared provider-neutral sensor classification and unit conversion utilities
/// used consistently across Hardware projections and Performance telemetry sessions.
/// </summary>
public static class HardwareSensorHelper
{
    public static bool IsPseudoNetworkAdapter(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return true;
        }

        return deviceName.Contains("WFP ", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("QoS Packet", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Filter-", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Kernel Debug", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Local Area Connection*", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Pseudo-Interface", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Pseudo", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Loopback", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Teredo", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("WiFi Filter", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Virtual WiFi", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("vEthernet", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
            || deviceName.Contains("Virtual", StringComparison.OrdinalIgnoreCase);
    }

    public static double ConvertThroughputToMbps(double value, string? unit)
    {
        if (string.Equals(unit, "Mbps", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        if (string.Equals(unit, "MiB/s", StringComparison.OrdinalIgnoreCase))
        {
            return (value * 1_048_576.0 * 8.0) / 1_000_000.0;
        }

        if (string.Equals(unit, "MB/s", StringComparison.OrdinalIgnoreCase))
        {
            return value * 8.0;
        }

        if (string.Equals(unit, "KiB/s", StringComparison.OrdinalIgnoreCase))
        {
            return (value * 1024.0 * 8.0) / 1_000_000.0;
        }

        if (string.Equals(unit, "KB/s", StringComparison.OrdinalIgnoreCase))
        {
            return (value * 8.0) / 1000.0;
        }

        // Raw bytes/sec -> decimal Mbps.
        return (value * 8.0) / 1_000_000.0;
    }
}
