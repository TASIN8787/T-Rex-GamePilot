namespace TRex.GamePilot.Core.Domain;

public enum MonitoringPreset
{
    LowResource = 0,
    Balanced = 1,
    Detailed = 2,
}

public enum AppThemeMode
{
    Dark = 0,
    Light = 1,
    System = 2,
}

public enum DataAvailabilityState
{
    Normal = 0,
    Loading = 1,
    Empty = 2,
    Unavailable = 3,
    Unsupported = 4,
    PermissionRequired = 5,
    Error = 6,
    Stale = 7,
}

public enum ProviderConnectionState
{
    NotConfigured = 0,
    NotInstalled = 1,
    Disconnected = 2,
    Connecting = 3,
    Connected = 4,
    PermissionRequired = 5,
    Unsupported = 6,
    Error = 7,
}

public enum DiagnosticSeverity
{
    Information = 0,
    Healthy = 1,
    Warning = 2,
    Critical = 3,
}

public enum HardwareCategory
{
    Processor = 0,
    Graphics = 1,
    Memory = 2,
    Storage = 3,
    Motherboard = 4,
    Cooling = 5,
    Network = 6,
}
