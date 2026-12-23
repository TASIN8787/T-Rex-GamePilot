using System.Runtime.InteropServices;
using System.Text;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Notifications;

namespace TRex.GamePilot.Infrastructure.Lifecycle;

/// <summary>
/// Injectable user-scoped Windows Registry Run-key backend so startup registration can be unit-tested
/// deterministically without touching the developer's real HKCU Run key.
/// </summary>
public interface IStartupRunRegistryStore
{
    bool IsSupported { get; }

    string? ReadValue(string valueName);

    OperationResult<bool> WriteValue(string valueName, string commandLine);

    OperationResult<bool> DeleteValue(string valueName);
}

/// <summary>
/// Standard-user Windows Registry Run-key store (HKCU\Software\Microsoft\Windows\CurrentVersion\Run only).
/// Zero admin elevation, zero Windows services, zero extra NuGet packages.
/// </summary>
public sealed class WindowsHkcuStartupRegistryStore : IStartupRunRegistryStore
{
    public const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly IntPtr HkeyCurrentUser = new(unchecked((int)0x80000001));
    private const uint KeyQueryValue = 0x0001;
    private const uint KeySetValue = 0x0002;
    private const uint RegSz = 1;
    private const int ErrorSuccess = 0;
    private const int ErrorFileNotFound = 2;

    public bool IsSupported => OperatingSystem.IsWindows();

    public string? ReadValue(string valueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var openRes = NativeMethods.RegOpenKeyExW(HkeyCurrentUser, RunSubKey, 0, KeyQueryValue, out var hKey);
        if (openRes != ErrorSuccess || hKey == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            uint dataType = 0;
            uint byteLength = 0;
            var probe = NativeMethods.RegQueryValueExW(hKey, valueName, IntPtr.Zero, ref dataType, null, ref byteLength);
            if (probe != ErrorSuccess || dataType != RegSz || byteLength == 0 || byteLength > 8192)
            {
                return null;
            }

            var buffer = new byte[byteLength];
            var read = NativeMethods.RegQueryValueExW(hKey, valueName, IntPtr.Zero, ref dataType, buffer, ref byteLength);
            if (read != ErrorSuccess)
            {
                return null;
            }

            return Encoding.Unicode.GetString(buffer, 0, (int)byteLength).TrimEnd('\0');
        }
        finally
        {
            _ = NativeMethods.RegCloseKey(hKey);
        }
    }

    public OperationResult<bool> WriteValue(string valueName, string commandLine)
    {
        if (!OperatingSystem.IsWindows())
        {
            return OperationResult.Failure<bool>("STARTUP_UNSUPPORTED_OS", "Windows startup registration is only supported on Windows.");
        }

        var openRes = NativeMethods.RegCreateKeyExW(HkeyCurrentUser, RunSubKey, 0, null, 0, KeySetValue, IntPtr.Zero, out var hKey, out _);
        if (openRes != ErrorSuccess || hKey == IntPtr.Zero)
        {
            return OperationResult.Failure<bool>("STARTUP_REG_OPEN_FAILED", $"Could not open user Run registry key (Win32 error {openRes}).");
        }

        try
        {
            var bytes = Encoding.Unicode.GetBytes(commandLine + "\0");
            var setRes = NativeMethods.RegSetValueExW(hKey, valueName, 0, RegSz, bytes, (uint)bytes.Length);
            return setRes == ErrorSuccess
                ? OperationResult.Success(true)
                : OperationResult.Failure<bool>("STARTUP_REG_WRITE_FAILED", $"Could not write user Run startup entry (Win32 error {setRes}).");
        }
        finally
        {
            _ = NativeMethods.RegCloseKey(hKey);
        }
    }

    public OperationResult<bool> DeleteValue(string valueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return OperationResult.Success(true);
        }

        var openRes = NativeMethods.RegOpenKeyExW(HkeyCurrentUser, RunSubKey, 0, KeySetValue, out var hKey);
        if (openRes == ErrorFileNotFound)
        {
            return OperationResult.Success(true);
        }

        if (openRes != ErrorSuccess || hKey == IntPtr.Zero)
        {
            return OperationResult.Failure<bool>("STARTUP_REG_OPEN_FAILED", $"Could not open user Run registry key (Win32 error {openRes}).");
        }

        try
        {
            var delRes = NativeMethods.RegDeleteValueW(hKey, valueName);
            return delRes is ErrorSuccess or ErrorFileNotFound
                ? OperationResult.Success(true)
                : OperationResult.Failure<bool>("STARTUP_REG_DELETE_FAILED", $"Could not remove user Run startup entry (Win32 error {delRes}).");
        }
        finally
        {
            _ = NativeMethods.RegCloseKey(hKey);
        }
    }

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegOpenKeyExW(IntPtr hKey, string lpSubKey, uint ulOptions, uint samDesired, out IntPtr phkResult);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegCreateKeyExW(IntPtr hKey, string lpSubKey, uint reserved, string? lpClass, uint dwOptions, uint samDesired, IntPtr lpSecurityAttributes, out IntPtr phkResult, out uint lpdwDisposition);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegQueryValueExW(IntPtr hKey, string lpValueName, IntPtr lpReserved, ref uint lpType, [Out] byte[]? lpData, ref uint lpcbData);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegSetValueExW(IntPtr hKey, string lpValueName, uint reserved, uint dwType, byte[] lpData, uint cbData);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegDeleteValueW(IntPtr hKey, string lpValueName);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegCloseKey(IntPtr hKey);
    }
}

/// <summary>
/// Manages strictly opt-in, standard-user Run-at-Windows-Startup registration under HKCU\...\Run.
/// Never runs automatically without user consent, never installs a Windows service, and never elevates.
/// </summary>
public sealed class WindowsStartupRegistrationService : IStartupRegistrationService
{
    public const string StartupValueName = "TRexGamePilot";
    public const string MinimizedArgument = "--minimized-to-tray";
    public const string FullRegistryPath = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run\TRexGamePilot";

    private readonly IStartupRunRegistryStore _store;
    private readonly Func<string?> _executablePathProvider;

    public WindowsStartupRegistrationService()
        : this(new WindowsHkcuStartupRegistryStore(), () => Environment.ProcessPath)
    {
    }

    public WindowsStartupRegistrationService(
        IStartupRunRegistryStore store,
        Func<string?> executablePathProvider)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _executablePathProvider = executablePathProvider ?? throw new ArgumentNullException(nameof(executablePathProvider));
    }

    public StartupRegistrationStatus InspectStatus()
    {
        if (!_store.IsSupported)
        {
            return new StartupRegistrationStatus(
                IsSupported: false,
                IsEnabled: false,
                StartsMinimizedToTray: false,
                RegisteredCommandLine: null,
                RegistryKeyPath: FullRegistryPath,
                StatusMessage: "Windows startup registration is unavailable on this platform.");
        }

        var existing = _store.ReadValue(StartupValueName);
        if (string.IsNullOrWhiteSpace(existing))
        {
            return new StartupRegistrationStatus(
                IsSupported: true,
                IsEnabled: false,
                StartsMinimizedToTray: false,
                RegisteredCommandLine: null,
                RegistryKeyPath: FullRegistryPath,
                StatusMessage: "Not registered for Windows sign-in startup (opt-in only; no Windows service installed).");
        }

        var startsMinimized = existing.Contains(MinimizedArgument, StringComparison.OrdinalIgnoreCase);
        return new StartupRegistrationStatus(
            IsSupported: true,
            IsEnabled: true,
            StartsMinimizedToTray: startsMinimized,
            RegisteredCommandLine: existing,
            RegistryKeyPath: FullRegistryPath,
            StatusMessage: startsMinimized
                ? "Registered for standard-user Windows sign-in startup (starts minimised in system tray)."
                : "Registered for standard-user Windows sign-in startup (opens main window).");
    }

    public OperationResult<StartupRegistrationStatus> SetStartupEnabled(bool enabled, bool startMinimizedToTray)
    {
        if (!_store.IsSupported)
        {
            return OperationResult.Failure<StartupRegistrationStatus>(
                "STARTUP_UNSUPPORTED",
                "Windows startup registration is not supported in this environment.");
        }

        if (!enabled)
        {
            var deleteRes = _store.DeleteValue(StartupValueName);
            return deleteRes.IsSuccess
                ? OperationResult.Success(InspectStatus())
                : OperationResult.Failure<StartupRegistrationStatus>(deleteRes.Error!.Code, deleteRes.Error.Message);
        }

        var exePath = _executablePathProvider();
        if (string.IsNullOrWhiteSpace(exePath) ||
            !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            !Storage.LocalFileSecurityHelper.IsSafeLocalFilePath(exePath, requireFixedDrive: false))
        {
            return OperationResult.Failure<StartupRegistrationStatus>(
                "STARTUP_INVALID_EXECUTABLE",
                "Unable to resolve a safe local T-Rex GamePilot executable path for startup registration.");
        }

        var fullPath = Path.GetFullPath(exePath);
        var commandLine = startMinimizedToTray
            ? $"\"{fullPath}\" {MinimizedArgument}"
            : $"\"{fullPath}\"";

        var writeRes = _store.WriteValue(StartupValueName, commandLine);
        return writeRes.IsSuccess
            ? OperationResult.Success(InspectStatus())
            : OperationResult.Failure<StartupRegistrationStatus>(writeRes.Error!.Code, writeRes.Error.Message);
    }
}
