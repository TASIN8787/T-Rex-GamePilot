using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.App.Controls;

public static class StatusToneMapper
{
    public static StatusChipTone FromAvailability(DataAvailabilityState state) => state switch
    {
        DataAvailabilityState.Normal => StatusChipTone.Healthy,
        DataAvailabilityState.Loading => StatusChipTone.Info,
        DataAvailabilityState.Stale or DataAvailabilityState.PermissionRequired => StatusChipTone.Warning,
        DataAvailabilityState.Error or DataAvailabilityState.Unsupported => StatusChipTone.Critical,
        _ => StatusChipTone.Neutral,
    };

    public static StatusChipTone FromConnection(ProviderConnectionState state) => state switch
    {
        ProviderConnectionState.Connected => StatusChipTone.Healthy,
        ProviderConnectionState.Connecting => StatusChipTone.Info,
        ProviderConnectionState.PermissionRequired or ProviderConnectionState.Disconnected => StatusChipTone.Warning,
        ProviderConnectionState.Unsupported or ProviderConnectionState.Error => StatusChipTone.Critical,
        _ => StatusChipTone.Neutral,
    };

    public static StatusChipTone FromSeverity(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Healthy => StatusChipTone.Healthy,
        DiagnosticSeverity.Warning => StatusChipTone.Warning,
        DiagnosticSeverity.Critical => StatusChipTone.Critical,
        _ => StatusChipTone.Info,
    };
}
