using System.Globalization;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Models;

namespace TRex.GamePilot.Core.Integrations;

[Flags]
public enum IntegrationCapabilities
{
    None = 0,
    ReadTelemetry = 1 << 0,
    ReadFps = 1 << 1,
    RgbDiscovery = 1 << 2,
    RgbColorControl = 1 << 3,
    RgbEffectControl = 1 << 4,
    RgbBrightnessControl = 1 << 5,
    RgbRestorePriorState = 1 << 6,
    CoolingMonitoring = 1 << 7,
    CoolingCurveControl = 1 << 8,
    CompanionLaunchHandoff = 1 << 9,
}

public sealed record IntegrationDescriptor(
    string Id,
    string DisplayName,
    string Category,
    string Description,
    string LicenseIdentifier,
    string LicenseSummary,
    string OfficialDocsUrl,
    string DefaultEndpointOrPath,
    bool IsBundled,
    bool RequiresSeparateInstall,
    IntegrationCapabilities SupportedCapabilities,
    IReadOnlyList<string> CapabilityDescriptions);

public sealed record IntegrationStatusReport(
    string IntegrationId,
    string DisplayName,
    string Category,
    string? DetectedVersion,
    bool IsInstalled,
    ProviderConnectionState State,
    string StatusLabel,
    IntegrationCapabilities ActiveCapabilities,
    string CompatibilityNote,
    string HealthMessage,
    string? LastError,
    string? DetectedPathOrEndpoint,
    string OfficialDocsUrl,
    DateTimeOffset CheckedUtc);

public readonly record struct RgbColorValue(byte R, byte G, byte B)
{
    public string ToHexString() => string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", R, G, B);

    public RgbColorValue ScaleBrightness(int brightnessPercent)
    {
        var factor = Math.Clamp(brightnessPercent, 0, 100) / 100.0;
        return new RgbColorValue(
            (byte)Math.Round(R * factor),
            (byte)Math.Round(G * factor),
            (byte)Math.Round(B * factor));
    }
}

public sealed record RgbModeInfo(
    int Index,
    string Name,
    uint Value,
    uint Flags,
    uint SpeedMin,
    uint SpeedMax,
    uint BrightnessMin,
    uint BrightnessMax,
    uint ColorsMin,
    uint ColorsMax,
    uint Speed,
    uint Brightness,
    uint Direction,
    uint ColorMode,
    IReadOnlyList<RgbColorValue> Colors)
{
    // Documented OpenRGB RGBController ModeFlags bitmask constants.
    public const uint FlagHasSpeed = 1u << 0;
    public const uint FlagHasDirectionLr = 1u << 1;
    public const uint FlagHasDirectionUd = 1u << 2;
    public const uint FlagHasDirectionHv = 1u << 3;
    public const uint FlagHasBrightness = 1u << 4;
    public const uint FlagHasPerLedColor = 1u << 5;
    public const uint FlagHasModeSpecificColor = 1u << 6;
    public const uint FlagHasRandomColor = 1u << 7;

    public bool SupportsPerLedColor => (Flags & FlagHasPerLedColor) != 0;

    public bool SupportsModeSpecificColor => (Flags & FlagHasModeSpecificColor) != 0;

    public bool SupportsBrightness => (Flags & FlagHasBrightness) != 0;

    public bool SupportsSpeed => (Flags & FlagHasSpeed) != 0;
}

public sealed record RgbControllerDevice(
    int DeviceIndex,
    string Name,
    string Vendor,
    string Description,
    string Location,
    string DeviceGroup,
    int LedCount,
    int ActiveModeIndex,
    IReadOnlyList<RgbModeInfo> Modes,
    IReadOnlyList<RgbColorValue> CurrentColors,
    bool SupportsColorWrite,
    bool SupportsEffectWrite,
    bool SupportsBrightnessWrite,
    ProviderConnectionState State,
    string StatusNote);

public sealed record RgbConflictInfo(
    int ProcessId,
    string ProcessName,
    string VendorSuiteName,
    string Guidance);

public sealed record RgbWorkspaceState(
    ProviderConnectionState ConnectionState,
    string Endpoint,
    int NegotiatedProtocolVersion,
    string StatusMessage,
    IReadOnlyList<RgbControllerDevice> Devices,
    IReadOnlyList<RgbConflictInfo> DetectedConflicts,
    bool CanRestorePreviousState,
    DateTimeOffset UpdatedUtc);

public sealed record RgbLightingRequest(
    RgbColorValue Color,
    int BrightnessPercent,
    string? EffectName = null,
    int? TargetDeviceIndex = null,
    string? TargetGroup = null);

public sealed record CoolingCurveProfile(
    string Name,
    IReadOnlyList<FanCurvePoint> Points,
    int MinSpeedPercent,
    int TargetTempCelsius,
    int MaxSpeedPercent,
    int HysteresisCelsius,
    int ResponseSeconds);

public sealed record CoolingControlCapability(
    string ProviderName,
    bool DirectControlSupported,
    bool CompanionHandoffAvailable,
    string? DetectedCompanionPath,
    string StatusMessage,
    string FailSafePolicy,
    string OfficialDocsUrl);

public sealed record CoolingCurvePreview(
    CoolingCurveProfile ProposedProfile,
    string TargetScope,
    string ExactChangeSummary,
    string FailSafeFallback,
    bool CanApplyDirectly,
    string? BlockedReason);
