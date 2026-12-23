using System.Runtime.InteropServices;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Performance;

namespace TRex.GamePilot.Infrastructure.Integrations;

/// <summary>
/// Core read-only hardware sensor integration adapter (LibreHardwareMonitorLib 0.9.6, MPL-2.0).
/// Exposes live read-only status from the single coordinated ISensorPollingService.
/// </summary>
public sealed class LibreHardwareMonitorIntegrationAdapter : IIntegrationAdapter
{
    private readonly ISystemClock _clock;
    private readonly ISensorPollingService? _pollingService;

    public LibreHardwareMonitorIntegrationAdapter(
        ISystemClock clock,
        ISensorPollingService? pollingService = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _pollingService = pollingService;

        Descriptor = new IntegrationDescriptor(
            Id: "librehardwaremonitor",
            DisplayName: "LibreHardwareMonitor",
            Category: "Core Read-Only Sensor Telemetry",
            Description: "Unmodified MPL-2.0 read-only hardware telemetry adapter supplying CPU, GPU, memory, storage, network, and motherboard sensors in standard-user mode.",
            LicenseIdentifier: "MPL-2.0",
            LicenseSummary: "MPL-2.0 (unmodified NuGet LibreHardwareMonitorLib 0.9.6; source availability link retained in THIRD_PARTY_NOTICES.md).",
            OfficialDocsUrl: "https://github.com/LibreHardwareMonitor/LibreHardwareMonitor",
            DefaultEndpointOrPath: "In-process read-only adapter",
            IsBundled: true,
            RequiresSeparateInstall: false,
            SupportedCapabilities: IntegrationCapabilities.ReadTelemetry | IntegrationCapabilities.CoolingMonitoring,
            CapabilityDescriptions:
            [
                "Read-only CPU, GPU, RAM, storage, network, and fan tachometer telemetry",
                "Standard-user safe (zero silent elevation, zero direct fan/voltage/overclock writes)",
                "Explicit unavailable/unsupported sensor reporting (never substituted with 0)",
            ]);

        CurrentStatus = BuildStatus();
    }

    public IntegrationDescriptor Descriptor { get; }

    public IntegrationStatusReport CurrentStatus { get; private set; }

    public Task<IntegrationStatusReport> InspectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        _ = endpointOrPathOverride;
        cancellationToken.ThrowIfCancellationRequested();
        CurrentStatus = BuildStatus();
        return Task.FromResult(CurrentStatus);
    }

    public async Task<OperationResult<IntegrationStatusReport>> ConnectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        _ = endpointOrPathOverride;
        if (_pollingService is null)
        {
            CurrentStatus = BuildStatus();
            return OperationResult.Failure<IntegrationStatusReport>("LHM_NOT_REGISTERED", "Hardware polling service is not registered.");
        }

        if (!_pollingService.IsRunning)
        {
            await _pollingService.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        CurrentStatus = BuildStatus();
        return OperationResult.Success(CurrentStatus);
    }

    public async Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_pollingService is not null && _pollingService.IsRunning)
        {
            await _pollingService.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        CurrentStatus = BuildStatus();
        return OperationResult.Success(CurrentStatus);
    }

    public Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure<bool>("LHM_IN_PROCESS", "LibreHardwareMonitor runs as an in-process read-only library (no external executable hand-off)."));

    private IntegrationStatusReport BuildStatus()
    {
        if (_pollingService is null)
        {
            return new IntegrationStatusReport(
                Descriptor.Id, Descriptor.DisplayName, Descriptor.Category, "0.9.6", true,
                ProviderConnectionState.Disconnected, "UNAVAILABLE", IntegrationCapabilities.None,
                "Hardware monitoring module not attached.", "Polling service unavailable.", null,
                Descriptor.DefaultEndpointOrPath, Descriptor.OfficialDocsUrl, _clock.UtcNow);
        }

        var snap = _pollingService.LatestSnapshot;
        var valid = snap.Readings.Count(r => r.Quality == SensorQuality.Valid);
        var state = _pollingService.IsRunning ? ProviderConnectionState.Connected : ProviderConnectionState.Disconnected;

        return new IntegrationStatusReport(
            IntegrationId: Descriptor.Id,
            DisplayName: Descriptor.DisplayName,
            Category: Descriptor.Category,
            DetectedVersion: "0.9.6 (MPL-2.0)",
            IsInstalled: true,
            State: state,
            StatusLabel: _pollingService.IsRunning ? "CONNECTED" : "PAUSED",
            ActiveCapabilities: _pollingService.IsRunning ? Descriptor.SupportedCapabilities : IntegrationCapabilities.None,
            CompatibilityNote: "Read-only standard-user mode. Locked EC/MSR sensors stay honestly Unavailable.",
            HealthMessage: _pollingService.IsRunning
                ? $"Polling active ({_pollingService.ActivePreset}, {_pollingService.PollingInterval.TotalSeconds:0.0}s) — {valid} valid sensors across {snap.Devices.Count} devices."
                : "Hardware monitoring paused by user (0 background polling loops).",
            LastError: snap.ErrorMessage,
            DetectedPathOrEndpoint: Descriptor.DefaultEndpointOrPath,
            OfficialDocsUrl: Descriptor.OfficialDocsUrl,
            CheckedUtc: _clock.UtcNow);
    }
}

/// <summary>
/// Optional OpenRGB SDK integration adapter (GPL-2.0-or-later external server via clean-room TCP socket client).
/// Never bundled; connects only on user action to localhost:6742 (or user-configured endpoint).
/// </summary>
public sealed class OpenRgbIntegrationAdapter : IIntegrationAdapter
{
    private readonly IRgbLightingService _rgbService;
    private readonly ISystemClock _clock;

    public OpenRgbIntegrationAdapter(IRgbLightingService rgbService, ISystemClock clock)
    {
        _rgbService = rgbService ?? throw new ArgumentNullException(nameof(rgbService));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

        Descriptor = new IntegrationDescriptor(
            Id: "openrgb",
            DisplayName: "OpenRGB",
            Category: "RGB Lighting Integration",
            Description: "Multi-vendor motherboard, RAM, GPU, fan, and peripheral RGB synchronization over the documented OpenRGB SDK TCP protocol (port 6742).",
            LicenseIdentifier: "GPL-2.0-or-later (External Server)",
            LicenseSummary: "External user-installed app (GPL-2.0-or-later). GamePilot uses a clean-room MIT TCP client over localhost IPC with zero GPL code bundled.",
            OfficialDocsUrl: "https://openrgb.org/",
            DefaultEndpointOrPath: "127.0.0.1:6742",
            IsBundled: false,
            RequiresSeparateInstall: true,
            SupportedCapabilities:
                IntegrationCapabilities.RgbDiscovery |
                IntegrationCapabilities.RgbColorControl |
                IntegrationCapabilities.RgbEffectControl |
                IntegrationCapabilities.RgbBrightnessControl |
                IntegrationCapabilities.RgbRestorePriorState,
            CapabilityDescriptions:
            [
                "Capability-gated color, brightness, and effect sync over documented 'ORGB' TCP packets",
                "Read-only conflict detection for iCUE, Armoury Crate, MSI Center, G HUB, Synapse, and SignalRGB",
                "Prior lighting snapshot cache for reversible restore",
            ]);

        CurrentStatus = BuildFromWorkspace(_rgbService.CurrentState);
    }

    public IntegrationDescriptor Descriptor { get; }

    public IntegrationStatusReport CurrentStatus { get; private set; }

    public async Task<IntegrationStatusReport> InspectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        var state = await _rgbService.RefreshDevicesAndConflictsAsync(cancellationToken).ConfigureAwait(false);
        var report = BuildFromWorkspace(state);
        if (!string.IsNullOrWhiteSpace(endpointOrPathOverride) &&
            state.ConnectionState != ProviderConnectionState.Connected)
        {
            report = report with { DetectedPathOrEndpoint = endpointOrPathOverride.Trim() };
        }

        CurrentStatus = report;
        return CurrentStatus;
    }

    public async Task<OperationResult<IntegrationStatusReport>> ConnectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        var res = await _rgbService.ConnectAsync(endpointOrPathOverride, cancellationToken).ConfigureAwait(false);
        CurrentStatus = BuildFromWorkspace(_rgbService.CurrentState);
        return res.IsSuccess
            ? OperationResult.Success(CurrentStatus)
            : OperationResult.Failure<IntegrationStatusReport>(res.Error!.Code, res.Error.Message, res.Error.Detail);
    }

    public async Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _rgbService.DisconnectAsync(cancellationToken).ConfigureAwait(false);
        CurrentStatus = BuildFromWorkspace(_rgbService.CurrentState);
        return OperationResult.Success(CurrentStatus);
    }

    public Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure<bool>(
            "OPENRGB_START_MANUALLY",
            "Start OpenRGB with SDK Server enabled (Settings > SDK Server > Start Server on port 6742), then click Connect."));

    private IntegrationStatusReport BuildFromWorkspace(RgbWorkspaceState ws)
    {
        var connected = ws.ConnectionState == ProviderConnectionState.Connected;
        var statusLabel = ws.ConnectionState switch
        {
            ProviderConnectionState.Connected => $"CONNECTED ({ws.Devices.Count} DEVICES)",
            ProviderConnectionState.Error => "ERROR",
            _ => "DISCONNECTED",
        };

        var conflictSummary = ws.DetectedConflicts.Count > 0
            ? $" Warning: {ws.DetectedConflicts.Count} potentially conflicting vendor RGB app(s) detected ({string.Join(", ", ws.DetectedConflicts.Select(c => c.VendorSuiteName))})."
            : string.Empty;

        return new IntegrationStatusReport(
            IntegrationId: Descriptor.Id,
            DisplayName: Descriptor.DisplayName,
            Category: Descriptor.Category,
            DetectedVersion: connected ? $"SDK Protocol v{ws.NegotiatedProtocolVersion}" : null,
            IsInstalled: connected,
            State: ws.ConnectionState,
            StatusLabel: statusLabel,
            ActiveCapabilities: connected ? Descriptor.SupportedCapabilities : IntegrationCapabilities.None,
            CompatibilityNote: "Requires OpenRGB running locally with SDK Server enabled on TCP port 6742." + conflictSummary,
            HealthMessage: ws.StatusMessage,
            LastError: ws.ConnectionState == ProviderConnectionState.Error ? ws.StatusMessage : null,
            DetectedPathOrEndpoint: ws.Endpoint,
            OfficialDocsUrl: Descriptor.OfficialDocsUrl,
            CheckedUtc: _clock.UtcNow);
    }
}

/// <summary>
/// Optional FanControl companion-app hand-off adapter (Rem0o FanControl, Proprietary Freeware).
/// Separates fan RPM telemetry from fan curve control and keeps direct curve writes disabled.
/// </summary>
public sealed class FanControlIntegrationAdapter : IIntegrationAdapter
{
    private readonly ICoolingControlService _coolingService;
    private readonly ISystemClock _clock;

    public FanControlIntegrationAdapter(ICoolingControlService coolingService, ISystemClock clock)
    {
        _coolingService = coolingService ?? throw new ArgumentNullException(nameof(coolingService));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

        Descriptor = new IntegrationDescriptor(
            Id: "fancontrol",
            DisplayName: "FanControl",
            Category: "Cooling Companion Hand-Off",
            Description: "Popular Windows fan curve companion utility by Rem0o. Because FanControl provides in-process plugins rather than an external IPC curve API, GamePilot uses safe companion hand-off only.",
            LicenseIdentifier: "Proprietary Freeware (Personal Use)",
            LicenseSummary: "External user-installed app (Rem0o FanControl). Binaries and FanControl.Plugins.dll are never bundled or redistributed.",
            OfficialDocsUrl: FanControlHandoffCoolingProvider.OfficialWebsiteUrl,
            DefaultEndpointOrPath: @"C:\Program Files\FanControl\FanControl.exe",
            IsBundled: false,
            RequiresSeparateInstall: true,
            SupportedCapabilities: IntegrationCapabilities.CompanionLaunchHandoff,
            CapabilityDescriptions:
            [
                "Safe companion-app launch hand-off (`FanControl.exe -w`, UseShellExecute=false)",
                "Preserves read-only fan telemetry separation and motherboard BIOS/VBIOS fail-safe curves",
                "Zero kernel fan drivers or undocumented external fan writes",
            ]);

        CurrentStatus = BuildStatus(_coolingService.CurrentCapability);
    }

    public IntegrationDescriptor Descriptor { get; }

    public IntegrationStatusReport CurrentStatus { get; private set; }

    public async Task<IntegrationStatusReport> InspectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        var cap = await _coolingService.InspectCapabilityAsync(cancellationToken).ConfigureAwait(false);
        var report = BuildStatus(cap);
        if (!cap.CompanionHandoffAvailable &&
            !string.IsNullOrWhiteSpace(endpointOrPathOverride) &&
            string.Equals(Path.GetFileName(endpointOrPathOverride.Trim()), "FanControl.exe", StringComparison.OrdinalIgnoreCase) &&
            Storage.LocalFileSecurityHelper.IsSafeLocalFilePath(endpointOrPathOverride, requireFixedDrive: true, rejectProtectedSystemPaths: true) &&
            File.Exists(endpointOrPathOverride.Trim()))
        {
            report = report with
            {
                IsInstalled = true,
                State = ProviderConnectionState.Connected,
                StatusLabel = "HAND-OFF READY",
                ActiveCapabilities = IntegrationCapabilities.CompanionLaunchHandoff,
                DetectedVersion = "Installed (Custom Path Hand-Off)",
                DetectedPathOrEndpoint = endpointOrPathOverride,
                HealthMessage = "FanControl detected via custom path override. Use 'Open FanControl' hand-off to adjust curves safely.",
            };
        }

        CurrentStatus = report;
        return CurrentStatus;
    }

    public async Task<OperationResult<IntegrationStatusReport>> ConnectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        var status = await InspectAsync(endpointOrPathOverride, cancellationToken).ConfigureAwait(false);
        return status.IsInstalled
            ? OperationResult.Success(status)
            : OperationResult.Failure<IntegrationStatusReport>("FANCONTROL_NOT_INSTALLED", status.HealthMessage);
    }

    public Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        CurrentStatus = BuildStatus(_coolingService.CurrentCapability);
        return Task.FromResult(OperationResult.Success(CurrentStatus));
    }

    public Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default) =>
        _coolingService.LaunchFanControlHandoffAsync(cancellationToken);

    private IntegrationStatusReport BuildStatus(CoolingControlCapability cap)
    {
        var state = cap.CompanionHandoffAvailable
            ? ProviderConnectionState.Connected
            : ProviderConnectionState.NotInstalled;

        return new IntegrationStatusReport(
            IntegrationId: Descriptor.Id,
            DisplayName: Descriptor.DisplayName,
            Category: Descriptor.Category,
            DetectedVersion: cap.CompanionHandoffAvailable ? "Installed (Hand-Off Only)" : null,
            IsInstalled: cap.CompanionHandoffAvailable,
            State: state,
            StatusLabel: cap.CompanionHandoffAvailable ? "HAND-OFF READY" : "NOT INSTALLED",
            ActiveCapabilities: cap.CompanionHandoffAvailable ? IntegrationCapabilities.CompanionLaunchHandoff : IntegrationCapabilities.None,
            CompatibilityNote: "Direct fan-curve control remains disabled (no external IPC API). BIOS/VBIOS fail-safe preserved.",
            HealthMessage: cap.StatusMessage,
            LastError: null,
            DetectedPathOrEndpoint: cap.DetectedCompanionPath ?? Descriptor.DefaultEndpointOrPath,
            OfficialDocsUrl: Descriptor.OfficialDocsUrl,
            CheckedUtc: _clock.UtcNow);
    }
}

/// <summary>
/// Passive read-only HWiNFO Shared Memory probe (Global\HWiNFO_SENS_SM2).
/// Never bundles HWiNFO binaries and transparently documents the 12-hour freeware Shared Memory timeout
/// and HWiNFO Pro requirement for continuous/commercial use.
/// </summary>
public sealed class HwInfoIntegrationAdapter : IIntegrationAdapter
{
    public const uint HwInfoSignature = 0x53695748; // "HWiS" little-endian
    private const uint FileMapRead = 0x0004;

    private static readonly string[] DefaultInstallPaths =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HWiNFO64", "HWiNFO64.EXE"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "HWiNFO64", "HWiNFO64.EXE"),
    ];

    private readonly ISystemClock _clock;
    private readonly IReadOnlyList<string> _candidatePaths;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<HwInfoSharedMemoryProbe> _probeSharedMemory;

    public HwInfoIntegrationAdapter(ISystemClock clock)
        : this(clock, DefaultInstallPaths, File.Exists, ProbeWindowsSharedMemory)
    {
    }

    public HwInfoIntegrationAdapter(
        ISystemClock clock,
        IReadOnlyList<string> candidatePaths,
        Func<string, bool> fileExists,
        Func<HwInfoSharedMemoryProbe> probeSharedMemory)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _candidatePaths = candidatePaths ?? throw new ArgumentNullException(nameof(candidatePaths));
        _fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));
        _probeSharedMemory = probeSharedMemory ?? throw new ArgumentNullException(nameof(probeSharedMemory));

        Descriptor = new IntegrationDescriptor(
            Id: "hwinfo",
            DisplayName: "HWiNFO",
            Category: "Extended Sensor Telemetry (Optional)",
            Description: "Passive read-only reader for HWiNFO64 Shared Memory (Global\\HWiNFO_SENS_SM2) when separately installed and enabled by the user.",
            LicenseIdentifier: "Proprietary Freeware / HWiNFO Pro",
            LicenseSummary: "Not bundled. Free personal edition disables Shared Memory after 12 hours; continuous or commercial use requires HWiNFO Pro.",
            OfficialDocsUrl: "https://www.hwinfo.com/",
            DefaultEndpointOrPath: @"Global\HWiNFO_SENS_SM2",
            IsBundled: false,
            RequiresSeparateInstall: true,
            SupportedCapabilities: IntegrationCapabilities.ReadTelemetry,
            CapabilityDescriptions:
            [
                "Passive read-only shared-memory sensor & reading ingestion into live hardware views (zero binary bundling)",
                "Transparent 12-hour freeware Shared Memory timeout notice (HWiNFO Pro for continuous use)",
                "Completely optional — GamePilot launches and runs cleanly without HWiNFO",
            ]);

        CurrentStatus = BuildStatus();
    }

    public IntegrationDescriptor Descriptor { get; }

    public IntegrationStatusReport CurrentStatus { get; private set; }

    public Task<IntegrationStatusReport> InspectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        _ = endpointOrPathOverride;
        cancellationToken.ThrowIfCancellationRequested();
        CurrentStatus = BuildStatus();
        return Task.FromResult(CurrentStatus);
    }

    public Task<OperationResult<IntegrationStatusReport>> ConnectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        _ = endpointOrPathOverride;
        cancellationToken.ThrowIfCancellationRequested();
        CurrentStatus = BuildStatus();
        return Task.FromResult(CurrentStatus.State == ProviderConnectionState.Connected
            ? OperationResult.Success(CurrentStatus)
            : OperationResult.Failure<IntegrationStatusReport>("HWINFO_SM2_UNAVAILABLE", CurrentStatus.HealthMessage));
    }

    public Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        CurrentStatus = new IntegrationStatusReport(
            Descriptor.Id, Descriptor.DisplayName, Descriptor.Category, CurrentStatus.DetectedVersion,
            CurrentStatus.IsInstalled, ProviderConnectionState.Disconnected, "DISCONNECTED",
            IntegrationCapabilities.None, CurrentStatus.CompatibilityNote,
            "Detached from HWiNFO shared memory probe.", null, Descriptor.DefaultEndpointOrPath,
            Descriptor.OfficialDocsUrl, _clock.UtcNow);
        return Task.FromResult(OperationResult.Success(CurrentStatus));
    }

    public Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure<bool>(
            "HWINFO_START_MANUALLY",
            "Start HWiNFO64 manually in Sensors-Only mode with 'Shared Memory Support' enabled, then click Connect."));

    private IntegrationStatusReport BuildStatus()
    {
        var probe = _probeSharedMemory();
        string? exePath = null;
        for (var i = 0; i < _candidatePaths.Count; i++)
        {
            if (_fileExists(_candidatePaths[i]))
            {
                exePath = _candidatePaths[i];
                break;
            }
        }

        if (probe.IsMapped)
        {
            return new IntegrationStatusReport(
                IntegrationId: Descriptor.Id,
                DisplayName: Descriptor.DisplayName,
                Category: Descriptor.Category,
                DetectedVersion: $"Shared Memory v{probe.Version}.{probe.Revision}",
                IsInstalled: true,
                State: ProviderConnectionState.Connected,
                StatusLabel: $"CONNECTED ({probe.ReadingCount} READINGS)",
                ActiveCapabilities: IntegrationCapabilities.ReadTelemetry,
                CompatibilityNote: "Free HWiNFO disables Shared Memory after 12 hours (HWiNFO Pro removes this limit).",
                HealthMessage: $"Read-only HWiNFO Shared Memory active ({probe.SensorCount} sensors, {probe.ReadingCount} readings) — live supplemental readings automatically merged into Hardware views.",
                LastError: null,
                DetectedPathOrEndpoint: Descriptor.DefaultEndpointOrPath,
                OfficialDocsUrl: Descriptor.OfficialDocsUrl,
                CheckedUtc: _clock.UtcNow);
        }

        if (exePath is not null)
        {
            return new IntegrationStatusReport(
                IntegrationId: Descriptor.Id,
                DisplayName: Descriptor.DisplayName,
                Category: Descriptor.Category,
                DetectedVersion: "Installed (Shared Memory Inactive)",
                IsInstalled: true,
                State: ProviderConnectionState.Disconnected,
                StatusLabel: "DISCONNECTED",
                ActiveCapabilities: IntegrationCapabilities.None,
                CompatibilityNote: "Free HWiNFO Shared Memory times out after 12 hours; enable Shared Memory Support inside HWiNFO64 settings.",
                HealthMessage: "HWiNFO64 detected on disk, but Global\\HWiNFO_SENS_SM2 is not currently mapped.",
                LastError: null,
                DetectedPathOrEndpoint: exePath,
                OfficialDocsUrl: Descriptor.OfficialDocsUrl,
                CheckedUtc: _clock.UtcNow);
        }

        return new IntegrationStatusReport(
            IntegrationId: Descriptor.Id,
            DisplayName: Descriptor.DisplayName,
            Category: Descriptor.Category,
            DetectedVersion: null,
            IsInstalled: false,
            State: ProviderConnectionState.NotInstalled,
            StatusLabel: "NOT INSTALLED",
            ActiveCapabilities: IntegrationCapabilities.None,
            CompatibilityNote: "Proprietary freeware / HWiNFO Pro (not bundled). Optional external prerequisite only.",
            HealthMessage: "HWiNFO64 is not installed and Global\\HWiNFO_SENS_SM2 is not active.",
            LastError: null,
            DetectedPathOrEndpoint: Descriptor.DefaultEndpointOrPath,
            OfficialDocsUrl: Descriptor.OfficialDocsUrl,
            CheckedUtc: _clock.UtcNow);
    }

    public readonly record struct HwInfoSharedMemoryProbe(bool IsMapped, uint Version, uint Revision, uint SensorCount, uint ReadingCount);

    private static HwInfoSharedMemoryProbe ProbeWindowsSharedMemory()
    {
        if (!OperatingSystem.IsWindows())
        {
            return default;
        }

        var mapHandle = NativeMethods.OpenFileMappingW(FileMapRead, false, @"Global\HWiNFO_SENS_SM2");
        if (mapHandle == IntPtr.Zero)
        {
            return default;
        }

        try
        {
            var view = NativeMethods.MapViewOfFile(mapHandle, FileMapRead, 0, 0, (UIntPtr)44);
            if (view == IntPtr.Zero)
            {
                return default;
            }

            try
            {
                var header = Marshal.PtrToStructure<HwInfoHeaderNative>(view);
                if (header.Signature != HwInfoSignature)
                {
                    return default;
                }

                return new HwInfoSharedMemoryProbe(true, header.Version, header.Revision, header.NumSensorElements, header.NumReadingElements);
            }
            finally
            {
                _ = NativeMethods.UnmapViewOfFile(view);
            }
        }
        finally
        {
            _ = NativeMethods.CloseHandle(mapHandle);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct HwInfoHeaderNative
    {
        public uint Signature;
        public uint Version;
        public uint Revision;
        public long PollTime;
        public uint OffsetOfSensorSection;
        public uint SizeOfSensorElement;
        public uint NumSensorElements;
        public uint OffsetOfReadingSection;
        public uint SizeOfReadingElement;
        public uint NumReadingElements;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr OpenFileMappingW(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr MapViewOfFile(IntPtr hFileMappingObject, uint dwDesiredAccess, uint dwFileOffsetHigh, uint dwFileOffsetLow, UIntPtr dwNumberOfBytesToMap);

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

/// <summary>
/// Optional Intel PresentMon (MIT) integration adapter wrapping Phase 09's IFrameRateProvider.
/// Never installs PresentMonService silently and never fabricates FPS metrics.
/// </summary>
public sealed class PresentMonIntegrationAdapter : IIntegrationAdapter
{
    private readonly IFrameRateProvider _frameRateProvider;
    private readonly ISystemClock _clock;

    public PresentMonIntegrationAdapter(IFrameRateProvider frameRateProvider, ISystemClock clock)
    {
        _frameRateProvider = frameRateProvider ?? throw new ArgumentNullException(nameof(frameRateProvider));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

        Descriptor = new IntegrationDescriptor(
            Id: "presentmon",
            DisplayName: "Intel PresentMon",
            Category: "FPS & Frame-Time Analytics",
            Description: "Verified ETW frame-time, average FPS, and 1% low telemetry via Intel PresentMon (MIT). GamePilot never fabricates FPS when PresentMon is absent.",
            LicenseIdentifier: "MIT (External Service / API2)",
            LicenseSummary: "MIT License (GameTechDev/PresentMon). Requires user installation of Intel PresentMon Service; never bundled or silently elevated.",
            OfficialDocsUrl: "https://github.com/GameTechDev/PresentMon",
            DefaultEndpointOrPath: @"C:\Program Files\Intel\PresentMon\SDK\PresentMonAPI2Loader.dll",
            IsBundled: false,
            RequiresSeparateInstall: true,
            SupportedCapabilities: IntegrationCapabilities.ReadFps,
            CapabilityDescriptions:
            [
                "Read-only standard-user detection of PresentMon API2 libraries and PresentMonService state",
                "Zero game memory injection and zero anti-cheat tampering",
                "Honest Unavailable state until a verified PresentMon stream is connected",
            ]);

        CurrentStatus = BuildStatus();
    }

    public IntegrationDescriptor Descriptor { get; }

    public IntegrationStatusReport CurrentStatus { get; private set; }

    public Task<IntegrationStatusReport> InspectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_frameRateProvider is Performance.PresentMonFrameRateProvider pmProvider)
        {
            pmProvider.SetCustomLibraryPath(endpointOrPathOverride);
        }

        CurrentStatus = BuildStatus();
        return Task.FromResult(CurrentStatus);
    }

    public Task<OperationResult<IntegrationStatusReport>> ConnectAsync(string? endpointOrPathOverride = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_frameRateProvider is Performance.PresentMonFrameRateProvider pmProvider)
        {
            pmProvider.RefreshStatus(endpointOrPathOverride);
        }

        CurrentStatus = BuildStatus();
        return Task.FromResult(CurrentStatus.State == ProviderConnectionState.Connected
            ? OperationResult.Success(CurrentStatus)
            : OperationResult.Failure<IntegrationStatusReport>("PRESENTMON_UNAVAILABLE", CurrentStatus.HealthMessage));
    }

    public Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        CurrentStatus = BuildStatus();
        return Task.FromResult(OperationResult.Success(CurrentStatus));
    }

    public Task<OperationResult<bool>> LaunchCompanionHandoffAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure<bool>(
            "PRESENTMON_SERVICE_BASED",
            "Intel PresentMon runs via PresentMonService. Install Intel PresentMon from its official GitHub release page."));

    private IntegrationStatusReport BuildStatus()
    {
        var s = _frameRateProvider.InspectStatus();
        var label = s.State switch
        {
            ProviderConnectionState.Connected => "CONNECTED",
            ProviderConnectionState.Disconnected => "DISCONNECTED",
            ProviderConnectionState.NotInstalled => "NOT INSTALLED",
            _ => "UNAVAILABLE",
        };

        return new IntegrationStatusReport(
            IntegrationId: Descriptor.Id,
            DisplayName: Descriptor.DisplayName,
            Category: Descriptor.Category,
            DetectedVersion: s.DetectedPath is not null ? "API2 SDK Detected (MIT)" : null,
            IsInstalled: s.State != ProviderConnectionState.NotInstalled,
            State: s.State,
            StatusLabel: label,
            ActiveCapabilities: s.IsAvailable ? IntegrationCapabilities.ReadFps : IntegrationCapabilities.None,
            CompatibilityNote: "MIT License. Requires separate user installation; FPS remains honestly unavailable when disconnected.",
            HealthMessage: s.StatusMessage,
            LastError: null,
            DetectedPathOrEndpoint: s.DetectedPath ?? Descriptor.DefaultEndpointOrPath,
            OfficialDocsUrl: Descriptor.OfficialDocsUrl,
            CheckedUtc: _clock.UtcNow);
    }
}
