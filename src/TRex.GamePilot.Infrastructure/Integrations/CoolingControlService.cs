using System.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Infrastructure.Storage;

namespace TRex.GamePilot.Infrastructure.Integrations;

/// <summary>
/// Documented safe companion-app hand-off provider for Rem0o FanControl (Freeware, personal use).
/// FanControl exposes in-process plugins (IPlugin) rather than an external IPC curve-control API,
/// so GamePilot separates read-only fan RPM monitoring from control, keeps direct fan curve writes
/// disabled, preserves motherboard BIOS/VBIOS fail-safe curves, and offers a verified local launch hand-off.
/// </summary>
public sealed class FanControlHandoffCoolingProvider : ICoolingControlProvider
{
    public const string OfficialWebsiteUrl = "https://getfancontrol.com/";
    public const string DefaultFailSafePolicy =
        "Motherboard BIOS / VBIOS thermal fallback remains active at all times. " +
        "GamePilot never installs kernel fan drivers or overrides firmware thermal protection.";

    private static readonly string[] DefaultSearchPaths =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FanControl", "FanControl.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FanControl", "FanControl.exe"),
        @"C:\FanControl\FanControl.exe",
    ];

    private readonly IIntegrationPreferenceRepository _preferenceRepository;
    private readonly IReadOnlyList<string> _candidatePaths;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, OperationResult<bool>> _launchExecutable;

    public FanControlHandoffCoolingProvider(IIntegrationPreferenceRepository preferenceRepository)
        : this(preferenceRepository, DefaultSearchPaths, File.Exists, LaunchVerifiedFanControlExecutable)
    {
    }

    public FanControlHandoffCoolingProvider(
        IIntegrationPreferenceRepository preferenceRepository,
        IReadOnlyList<string> candidatePaths,
        Func<string, bool> fileExists,
        Func<string, OperationResult<bool>> launchExecutable)
    {
        _preferenceRepository = preferenceRepository ?? throw new ArgumentNullException(nameof(preferenceRepository));
        _candidatePaths = candidatePaths ?? throw new ArgumentNullException(nameof(candidatePaths));
        _fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));
        _launchExecutable = launchExecutable ?? throw new ArgumentNullException(nameof(launchExecutable));
    }

    public async Task<CoolingControlCapability> InspectCapabilityAsync(CancellationToken cancellationToken = default)
    {
        var detectedPath = await ResolveInstalledPathAsync(cancellationToken).ConfigureAwait(false);
        var installed = !string.IsNullOrWhiteSpace(detectedPath);

        return new CoolingControlCapability(
            ProviderName: "FanControl (Companion Hand-Off)",
            DirectControlSupported: false,
            CompanionHandoffAvailable: installed,
            DetectedCompanionPath: detectedPath,
            StatusMessage: installed
                ? "FanControl detected locally. FanControl has no external IPC curve-control API, so direct curve writes remain disabled; use 'Open FanControl' hand-off to adjust curves safely."
                : "FanControl is not installed. Fan RPM monitoring stays read-only (LibreHardwareMonitor) and BIOS/VBIOS curves remain untouched. Install FanControl separately for companion hand-off.",
            FailSafePolicy: DefaultFailSafePolicy,
            OfficialDocsUrl: OfficialWebsiteUrl);
    }

    public Task<OperationResult<CoolingCurveProfile>> ApplyCurveAsync(
        CoolingCurveProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Task.FromResult(OperationResult.Failure<CoolingCurveProfile>(
            "COOLING_DIRECT_CONTROL_UNSUPPORTED",
            "Direct fan curve control is disabled because no verified provider confirms external curve-write support. Use 'Open FanControl' hand-off or UEFI/BIOS fan settings."));
    }

    public Task<OperationResult<bool>> RestoreDefaultsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure<bool>(
            "COOLING_NO_ACTIVE_OVERRIDE",
            "No custom fan curve was written by GamePilot; motherboard BIOS / VBIOS defaults remain active."));

    public async Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default)
    {
        var detectedPath = await ResolveInstalledPathAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(detectedPath))
        {
            return OperationResult.Failure<bool>(
                "FANCONTROL_NOT_INSTALLED",
                "FanControl.exe was not found in standard folders or custom integration settings. Install FanControl from getfancontrol.com or configure its executable path in Integrations.");
        }

        return _launchExecutable(detectedPath);
    }

    private async Task<string?> ResolveInstalledPathAsync(CancellationToken cancellationToken)
    {
        try
        {
            var prefs = await _preferenceRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
            var fcPref = prefs.FirstOrDefault(p => string.Equals(p.IntegrationId, "fancontrol", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(fcPref?.EndpointAddress) &&
                string.Equals(Path.GetFileName(fcPref.EndpointAddress.Trim()), "FanControl.exe", StringComparison.OrdinalIgnoreCase) &&
                LocalFileSecurityHelper.IsSafeLocalFilePath(fcPref.EndpointAddress, requireFixedDrive: true, rejectProtectedSystemPaths: true) &&
                _fileExists(fcPref.EndpointAddress))
            {
                return fcPref.EndpointAddress.Trim();
            }
        }
        catch
        {
            // Isolate persistence lookup from capability check.
        }

        for (var i = 0; i < _candidatePaths.Count; i++)
        {
            var p = _candidatePaths[i];
            if (!string.IsNullOrWhiteSpace(p) && _fileExists(p))
            {
                return p;
            }
        }

        return null;
    }

    private static OperationResult<bool> LaunchVerifiedFanControlExecutable(string executablePath)
    {
        try
        {
            if (!LocalFileSecurityHelper.IsSafeLocalFilePath(executablePath, requireFixedDrive: true, rejectProtectedSystemPaths: true))
            {
                return OperationResult.Failure<bool>(
                    "FANCONTROL_UNSAFE_PATH",
                    "Refused to launch FanControl from a non-local, symlinked, or protected system path.");
            }

            var fullPath = Path.GetFullPath(executablePath.Trim());
            if (!File.Exists(fullPath) ||
                !string.Equals(Path.GetFileName(fullPath), "FanControl.exe", StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Failure<bool>("FANCONTROL_INVALID_PATH", "Verified FanControl.exe executable was not found.");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = fullPath,
                WorkingDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("-w"); // Documented FanControl CLI flag: open window cleanly.

            using var proc = Process.Start(startInfo);
            return proc is not null
                ? OperationResult.Success(true)
                : OperationResult.Failure<bool>("FANCONTROL_LAUNCH_FAILED", "Windows did not return a process handle for FanControl.");
        }
        catch (Exception ex)
        {
            return OperationResult.Failure<bool>("FANCONTROL_LAUNCH_ERROR", $"Could not launch FanControl: {ex.Message}");
        }
    }
}

/// <summary>
/// Capability-gated cooling coordinator enforcing curve validation, preview, explicit user approval,
/// restore where supported, and safe FanControl companion hand-off.
/// </summary>
public sealed class CoolingControlService : ICoolingControlService
{
    private readonly ICoolingControlProvider _provider;

    public CoolingControlService(ICoolingControlProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        CurrentCapability = new CoolingControlCapability(
            ProviderName: "Read-Only Monitoring",
            DirectControlSupported: false,
            CompanionHandoffAvailable: false,
            DetectedCompanionPath: null,
            StatusMessage: "Inspecting cooling control capabilities...",
            FailSafePolicy: FanControlHandoffCoolingProvider.DefaultFailSafePolicy,
            OfficialDocsUrl: FanControlHandoffCoolingProvider.OfficialWebsiteUrl);
    }

    public CoolingControlCapability CurrentCapability { get; private set; }

    public CoolingCurveProfile? AppliedCurve { get; private set; }

    public async Task<CoolingControlCapability> InspectCapabilityAsync(CancellationToken cancellationToken = default)
    {
        CurrentCapability = await _provider.InspectCapabilityAsync(cancellationToken).ConfigureAwait(false);
        return CurrentCapability;
    }

    public CoolingCurvePreview PreviewCurve(CoolingCurveProfile profile, string targetScope = "Supported Fan Channels")
    {
        ArgumentNullException.ThrowIfNull(profile);

        var validation = ValidateCurve(profile);
        var pointsSummary = string.Join(", ", profile.Points.Select(p => $"{p.TemperatureCelsius:0}°C->{p.DutyPercent:0}%"));
        var summary = $"Preset '{profile.Name}' ({pointsSummary}; min {profile.MinSpeedPercent}%, max {profile.MaxSpeedPercent}%, hysteresis {profile.HysteresisCelsius}°C, response {profile.ResponseSeconds}s).";

        if (validation.IsFailure)
        {
            return new CoolingCurvePreview(
                profile,
                targetScope,
                summary,
                CurrentCapability.FailSafePolicy,
                CanApplyDirectly: false,
                BlockedReason: validation.Error?.Message);
        }

        return new CoolingCurvePreview(
            profile,
            targetScope,
            summary,
            CurrentCapability.FailSafePolicy,
            CanApplyDirectly: CurrentCapability.DirectControlSupported,
            BlockedReason: CurrentCapability.DirectControlSupported
                ? null
                : "Direct fan curve control is disabled because no verified provider confirms write support. Use Open FanControl hand-off or UEFI/BIOS settings.");
    }

    public async Task<OperationResult<CoolingCurveProfile>> ApplyCurveAsync(
        CoolingCurveProfile profile,
        bool explicitUserApproval,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (!explicitUserApproval)
        {
            return OperationResult.Failure<CoolingCurveProfile>(
                "COOLING_APPROVAL_REQUIRED",
                "Explicit user approval is required after previewing a fan curve before any change can be applied.");
        }

        var validation = ValidateCurve(profile);
        if (validation.IsFailure)
        {
            return OperationResult.Failure<CoolingCurveProfile>(
                validation.Error!.Code,
                validation.Error.Message);
        }

        CurrentCapability = await _provider.InspectCapabilityAsync(cancellationToken).ConfigureAwait(false);
        if (!CurrentCapability.DirectControlSupported)
        {
            return OperationResult.Failure<CoolingCurveProfile>(
                "COOLING_DIRECT_CONTROL_UNSUPPORTED",
                CurrentCapability.StatusMessage);
        }

        var applied = await _provider.ApplyCurveAsync(profile, cancellationToken).ConfigureAwait(false);
        if (applied.IsSuccess)
        {
            AppliedCurve = applied.Value;
        }

        return applied;
    }

    public async Task<OperationResult<bool>> RestoreDefaultsAsync(CancellationToken cancellationToken = default)
    {
        CurrentCapability = await _provider.InspectCapabilityAsync(cancellationToken).ConfigureAwait(false);
        if (!CurrentCapability.DirectControlSupported)
        {
            return OperationResult.Failure<bool>(
                "COOLING_DIRECT_CONTROL_UNSUPPORTED",
                "Direct fan control is not active; motherboard BIOS / VBIOS defaults remain in control.");
        }

        var res = await _provider.RestoreDefaultsAsync(cancellationToken).ConfigureAwait(false);
        if (res.IsSuccess)
        {
            AppliedCurve = null;
        }

        return res;
    }

    public Task<OperationResult<bool>> LaunchFanControlHandoffAsync(CancellationToken cancellationToken = default) =>
        _provider.LaunchCompanionHandoffAsync(cancellationToken);

    private static OperationResult<bool> ValidateCurve(CoolingCurveProfile profile)
    {
        if (profile.Points.Count < 2)
        {
            return OperationResult.Failure<bool>("COOLING_CURVE_POINTS_INVALID", "A fan curve must contain at least 2 temperature/speed points.");
        }

        if (profile.MinSpeedPercent is < 0 or > 100 ||
            profile.MaxSpeedPercent is < 0 or > 100 ||
            profile.MinSpeedPercent > profile.MaxSpeedPercent)
        {
            return OperationResult.Failure<bool>("COOLING_CURVE_SPEED_RANGE", "Fan speed bounds must be 0–100% with MinSpeed <= MaxSpeed.");
        }

        if (profile.HysteresisCelsius is < 0 or > 15 || profile.ResponseSeconds is < 1 or > 30)
        {
            return OperationResult.Failure<bool>("COOLING_CURVE_TIMING_INVALID", "Hysteresis must be 0–15°C and response time 1–30 seconds.");
        }

        for (var i = 0; i < profile.Points.Count; i++)
        {
            var pt = profile.Points[i];
            if (pt.TemperatureCelsius is < 10 or > 105 || pt.DutyPercent is < 0 or > 100)
            {
                return OperationResult.Failure<bool>("COOLING_CURVE_POINT_OUT_OF_RANGE", "Curve points must stay within 10–105°C and 0–100% speed.");
            }

            if (i > 0 && pt.TemperatureCelsius <= profile.Points[i - 1].TemperatureCelsius)
            {
                return OperationResult.Failure<bool>("COOLING_CURVE_NON_MONOTONIC", "Fan curve temperatures must strictly increase.");
            }
        }

        return OperationResult.Success(true);
    }
}
