using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Core.Hardware;

public enum HardwareSensorType
{
    Unknown = 0,
    Temperature = 1,
    Load = 2,
    Clock = 3,
    Voltage = 4,
    Power = 5,
    Fan = 6,
    Flow = 7,
    Control = 8,
    Level = 9,
    Data = 10,
    SmallData = 11,
    Throughput = 12,
    Frequency = 13,
}

public enum SensorQuality
{
    Valid = 0,
    Unavailable = 1,
    Unsupported = 2,
    Stale = 3,
    InvalidReading = 4,
    ReadError = 5,
    PermissionRestricted = 6,
}

public sealed record HardwareProviderCapabilities(
    string ProviderName,
    string ProviderVersion,
    bool SupportsReadOnlyMonitoring,
    bool SupportsDirectControl,
    bool RequiresElevationForFullCoverage,
    string LicenseIdentifier);

public sealed record HardwareDeviceInfo(
    string DeviceId,
    string? ParentDeviceId,
    string Name,
    HardwareCategory Category,
    string ProviderName,
    bool IsAvailable,
    DateTimeOffset DiscoveredUtc,
    string? RawIdentifier = null);

public sealed record HardwareSensorReading(
    string SensorId,
    string DeviceId,
    string DeviceName,
    HardwareCategory Category,
    string Name,
    HardwareSensorType SensorType,
    double? Value,
    string Unit,
    DateTimeOffset TimestampUtc,
    string ProviderName,
    SensorQuality Quality,
    string? DiagnosticNote = null);

public readonly record struct SensorHistoryPoint(
    DateTimeOffset TimestampUtc,
    double? Value,
    SensorQuality Quality);

public sealed record HardwarePollSnapshot(
    DateTimeOffset CapturedUtc,
    string ProviderName,
    ProviderConnectionState ProviderState,
    IReadOnlyList<HardwareDeviceInfo> Devices,
    IReadOnlyList<HardwareSensorReading> Readings,
    bool IsStale = false,
    string? ErrorMessage = null);
