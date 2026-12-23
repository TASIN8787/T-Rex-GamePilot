using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Core.Integrations;

/// <summary>
/// Common capability-gated contract implemented by every optional third-party integration adapter.
/// All adapters must isolate errors from app startup and never fabricate connection states.
/// </summary>
public interface IIntegrationAdapter
{
    IntegrationDescriptor Descriptor { get; }

    IntegrationStatusReport CurrentStatus { get; }

    Task<IntegrationStatusReport> InspectAsync(
        string? endpointOrPathOverride = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<IntegrationStatusReport>> ConnectAsync(
        string? endpointOrPathOverride = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> LaunchCompanionHandoffAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordinates the optional integrations catalogue, persisted user preferences,
/// isolated inspection/connect/disconnect calls, and safe hand-offs.
/// </summary>
public interface IIntegrationHubService
{
    event EventHandler? IntegrationsChanged;

    IReadOnlyList<IntegrationDescriptor> GetCatalog();

    Task<IReadOnlyList<IntegrationStatusReport>> RefreshAllStatusesAsync(
        CancellationToken cancellationToken = default);

    IntegrationStatusReport? GetStatus(string integrationId);

    Task<OperationResult<IntegrationStatusReport>> ConnectAsync(
        string integrationId,
        string? endpointOverride = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(
        string integrationId,
        CancellationToken cancellationToken = default);

    Task<int> DisconnectAllAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> LaunchCompanionAsync(
        string integrationId,
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> OpenDocumentationAsync(
        string integrationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PersistedIntegrationPreferenceRecord>> GetPreferencesAsync(
        CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedIntegrationPreferenceRecord>> SavePreferenceAsync(
        PersistedIntegrationPreferenceRecord preference,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Capability-gated RGB lighting service backed by documented OpenRGB SDK TCP protocol.
/// Handles conflicting vendor software detection, busy/disconnected states, and prior-state restoration.
/// </summary>
public interface IRgbLightingService : IDisposable
{
    RgbWorkspaceState CurrentState { get; }

    event EventHandler<RgbWorkspaceState>? StateChanged;

    Task<OperationResult<RgbWorkspaceState>> ConnectAsync(
        string? endpoint = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<RgbWorkspaceState>> DisconnectAsync(
        CancellationToken cancellationToken = default);

    Task<RgbWorkspaceState> RefreshDevicesAndConflictsAsync(
        CancellationToken cancellationToken = default);

    Task<OperationResult<RgbWorkspaceState>> ApplyLightingAsync(
        RgbLightingRequest request,
        CancellationToken cancellationToken = default);

    Task<OperationResult<RgbWorkspaceState>> RestorePreviousLightingAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Provider abstraction separating read-only cooling telemetry from verified fan-speed control.
/// </summary>
public interface ICoolingControlProvider
{
    Task<CoolingControlCapability> InspectCapabilityAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<CoolingCurveProfile>> ApplyCurveAsync(
        CoolingCurveProfile profile,
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> RestoreDefaultsAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Capability-gated cooling control coordinator supporting preview, explicit approval,
/// restore where supported, and safe FanControl companion hand-off when direct control is unavailable.
/// </summary>
public interface ICoolingControlService
{
    CoolingControlCapability CurrentCapability { get; }

    CoolingCurveProfile? AppliedCurve { get; }

    Task<CoolingControlCapability> InspectCapabilityAsync(CancellationToken cancellationToken = default);

    CoolingCurvePreview PreviewCurve(CoolingCurveProfile profile, string targetScope = "Supported Fan Channels");

    Task<OperationResult<CoolingCurveProfile>> ApplyCurveAsync(
        CoolingCurveProfile profile,
        bool explicitUserApproval,
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> RestoreDefaultsAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> LaunchFanControlHandoffAsync(CancellationToken cancellationToken = default);
}
