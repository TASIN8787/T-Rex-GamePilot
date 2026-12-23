using System.Runtime.InteropServices;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Infrastructure.Storage;

namespace TRex.GamePilot.Infrastructure.Performance;

/// <summary>
/// Optional live stream seam for verified Intel PresentMon API2 frame sampling.
/// Allows attaching a verified API2 binding once the PresentMonAPI2.h ABI header is bundled/reviewed.
/// </summary>
public interface IPresentMonStreamClient : IDisposable
{
    bool IsConnected { get; }

    FrameRateSample? TryReadSample(int targetProcessId);
}

/// <summary>
/// Read-only capability inspector and cached status provider for Intel PresentMon (MIT License, GameTechDev/PresentMon).
/// Supports custom library path overrides, caches SCM/file probes (eliminating repeated startup syscalls),
/// verifies PresentMon API2 DLL exports cleanly via NativeLibrary.TryLoad without calling unverified ABI structs,
/// and never fabricates FPS, 1% low, or frame-time values when no verified live stream is attached.
/// </summary>
public sealed class PresentMonFrameRateProvider : IFrameRateProvider
{
    public const string ProviderDisplayName = "Intel PresentMon (API2)";
    public const string ProviderLicense = "MIT";

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceRunning = 0x00000004;
    private static readonly TimeSpan DefaultStatusCacheTtl = TimeSpan.FromSeconds(30);

    private static readonly string[] RequiredApi2Exports =
    [
        "pmOpenSession",
        "pmCloseSession",
        "pmStartTrackingProcess",
        "pmRegisterDynamicQuery",
        "pmPollDynamicQuery",
    ];

    private static readonly string[] DefaultCandidateLibraries =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Intel", "PresentMon", "SDK", "PresentMonAPI2Loader.dll"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Intel", "PresentMon", "SDK", "PresentMonAPI2.dll"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Intel", "PresentMon", "PresentMonAPI2Loader.dll"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Intel", "PresentMon", "PresentMonAPI2.dll"),
    ];

    private readonly IReadOnlyList<string> _candidateLibraryPaths;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<bool> _isServiceRunning;
    private readonly Func<string, bool> _verifyDllExports;
    private readonly IPresentMonStreamClient? _streamClient;
    private readonly object _statusSync = new();

    private string? _customLibraryPath;
    private readonly bool _requireFixedDrive;
    private FrameRateProviderStatus? _cachedStatus;
    private DateTimeOffset _cachedStatusUtc = DateTimeOffset.MinValue;

    public PresentMonFrameRateProvider()
        : this(DefaultCandidateLibraries, File.Exists, QueryPresentMonServiceRunning, VerifyPresentMonApi2Exports, streamClient: null, requireFixedDrive: true)
    {
    }

    public PresentMonFrameRateProvider(
        IReadOnlyList<string> candidateLibraryPaths,
        Func<string, bool> fileExists,
        Func<bool> isServiceRunning,
        Func<string, bool>? verifyDllExports = null,
        IPresentMonStreamClient? streamClient = null,
        bool requireFixedDrive = false)
    {
        _candidateLibraryPaths = candidateLibraryPaths ?? throw new ArgumentNullException(nameof(candidateLibraryPaths));
        _fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));
        _isServiceRunning = isServiceRunning ?? throw new ArgumentNullException(nameof(isServiceRunning));
        _verifyDllExports = verifyDllExports ?? VerifyPresentMonApi2Exports;
        _streamClient = streamClient;
        _requireFixedDrive = requireFixedDrive;
    }

    public void SetCustomLibraryPath(string? libraryPath)
    {
        var normalized = string.IsNullOrWhiteSpace(libraryPath) ? null : libraryPath.Trim();
        lock (_statusSync)
        {
            if (!string.Equals(_customLibraryPath, normalized, StringComparison.OrdinalIgnoreCase))
            {
                _customLibraryPath = normalized;
                _cachedStatus = null;
            }
        }
    }

    public FrameRateProviderStatus RefreshStatus(string? customLibraryPath = null)
    {
        if (customLibraryPath is not null)
        {
            SetCustomLibraryPath(customLibraryPath);
        }

        lock (_statusSync)
        {
            _cachedStatus = null;
        }

        return InspectStatus();
    }

    public FrameRateProviderStatus InspectStatus()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_statusSync)
        {
            if (_cachedStatus is not null && (now - _cachedStatusUtc) < DefaultStatusCacheTtl)
            {
                return _cachedStatus;
            }
        }

        var status = InspectStatusCore();
        lock (_statusSync)
        {
            _cachedStatus = status;
            _cachedStatusUtc = now;
        }

        return status;
    }

    public FrameRateSample? TryReadSample(int targetProcessId)
    {
        if (_streamClient is { IsConnected: true } && targetProcessId > 0)
        {
            return _streamClient.TryReadSample(targetProcessId);
        }

        // Never fabricate FPS, 1% lows, or frame-time values without a live verified provider stream.
        return null;
    }

    private FrameRateProviderStatus InspectStatusCore()
    {
        string? customPath;
        lock (_statusSync)
        {
            customPath = _customLibraryPath;
        }

        string? detectedPath = null;
        if (!string.IsNullOrWhiteSpace(customPath) &&
            customPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            LocalFileSecurityHelper.IsSafeLocalFilePath(customPath, requireFixedDrive: _requireFixedDrive) &&
            _fileExists(customPath))
        {
            detectedPath = customPath;
        }

        if (detectedPath is null)
        {
            foreach (var path in _candidateLibraryPaths)
            {
                if (!string.IsNullOrWhiteSpace(path) && _fileExists(path))
                {
                    detectedPath = path;
                    break;
                }
            }
        }

        var serviceRunning = _isServiceRunning();

        if (_streamClient is { IsConnected: true } && serviceRunning)
        {
            return new FrameRateProviderStatus(
                ProviderName: ProviderDisplayName,
                LicenseIdentifier: ProviderLicense,
                State: ProviderConnectionState.Connected,
                IsAvailable: true,
                DetectedPath: detectedPath,
                StatusMessage: "Intel PresentMon API2 stream active (MIT). Live FPS, 1% Low, and Frame-Time metrics are verified.");
        }

        if (detectedPath is null && !serviceRunning)
        {
            return new FrameRateProviderStatus(
                ProviderName: ProviderDisplayName,
                LicenseIdentifier: ProviderLicense,
                State: ProviderConnectionState.NotInstalled,
                IsAvailable: false,
                DetectedPath: null,
                StatusMessage: "Intel PresentMon (MIT) is not installed on this PC. FPS, 1% Low, and Frame-Time metrics remain unavailable (never fabricated).");
        }

        if (detectedPath is not null && !serviceRunning)
        {
            return new FrameRateProviderStatus(
                ProviderName: ProviderDisplayName,
                LicenseIdentifier: ProviderLicense,
                State: ProviderConnectionState.Disconnected,
                IsAvailable: false,
                DetectedPath: detectedPath,
                StatusMessage: "Intel PresentMon libraries detected, but PresentMonService is not running. Start PresentMon Service to enable frame capture.");
        }

        var exportsVerified = detectedPath is not null && _verifyDllExports(detectedPath);
        return new FrameRateProviderStatus(
            ProviderName: ProviderDisplayName,
            LicenseIdentifier: ProviderLicense,
            State: ProviderConnectionState.Disconnected,
            IsAvailable: false,
            DetectedPath: detectedPath,
            StatusMessage: exportsVerified
                ? "PresentMonService running and PresentMonAPI2 DLL exports verified (MIT). Live API2 stream client is awaiting verified SDK header binding; FPS stays unavailable rather than fabricated."
                : "PresentMonService detected (MIT), but PresentMonAPI2Loader.dll was not found or failed export verification. FPS metrics remain unavailable.");
    }

    private static bool VerifyPresentMonApi2Exports(string dllPath) =>
        OperatingSystem.IsWindows() &&
        LocalFileSecurityHelper.VerifyPeExportsWithoutExecution(dllPath, RequiredApi2Exports);

    private static bool QueryPresentMonServiceRunning()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var scm = NativeMethods.OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var svc = NativeMethods.OpenServiceW(scm, "PresentMonService", ServiceQueryStatus);
            if (svc == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                if (NativeMethods.QueryServiceStatus(svc, out var status))
                {
                    return status.CurrentState == ServiceRunning;
                }

                return false;
            }
            finally
            {
                _ = NativeMethods.CloseServiceHandle(svc);
            }
        }
        finally
        {
            _ = NativeMethods.CloseServiceHandle(scm);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusNative
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint desiredAccess);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryServiceStatus(IntPtr service, out ServiceStatusNative serviceStatus);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseServiceHandle(IntPtr scObject);
    }
}
