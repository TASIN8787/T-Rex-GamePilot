using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Honest fallback provider used when no hardware telemetry provider is available.
/// Never invents readings or device data.
/// </summary>
public sealed class UnavailableHardwareProvider : IHardwareTelemetryProvider, IDisposable
{
    public HardwareProviderCapabilities Capabilities { get; } = new(
        ProviderName: "Unavailable",
        ProviderVersion: "0.0.0",
        SupportsReadOnlyMonitoring: false,
        SupportsDirectControl: false,
        RequiresElevationForFullCoverage: false,
        LicenseIdentifier: "MIT");

    public ProviderConnectionState State => ProviderConnectionState.Unsupported;

    public Task<OperationResult<bool>> InitializeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure<bool>(
            "HW_PROVIDER_UNAVAILABLE",
            "No supported hardware telemetry provider is available on this system."));

    public Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> DiscoverDevicesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Success<IReadOnlyList<HardwareDeviceInfo>>([]));

    public Task<OperationResult<IReadOnlyList<HardwareSensorReading>>> ReadSensorsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure<IReadOnlyList<HardwareSensorReading>>(
            "HW_PROVIDER_UNAVAILABLE",
            "Hardware sensors are unavailable."));

    public Task<OperationResult<IReadOnlyList<HardwareDeviceInfo>>> RefreshHardwareAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Success<IReadOnlyList<HardwareDeviceInfo>>([]));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Dispose()
    {
    }
}
