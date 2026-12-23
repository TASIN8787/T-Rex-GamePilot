using System.Runtime.InteropServices;

namespace TRex.GamePilot.Infrastructure.Games;

public enum RegistryHiveRoot
{
    CurrentUser = 0,
    LocalMachine = 1,
}

public interface IReadOnlyRegistryLookup
{
    string? ReadStringValue(RegistryHiveRoot hive, string subKeyPath, string valueName);

    IReadOnlyList<string> EnumerateSubKeyNames(RegistryHiveRoot hive, string subKeyPath);
}

/// <summary>
/// Strictly read-only Windows Registry lookup using advapi32.dll (KEY_READ only).
/// Never writes registry keys or values, and degrades cleanly on missing/restricted keys.
/// </summary>
public sealed class WindowsReadOnlyRegistryReader : IReadOnlyRegistryLookup
{
    private static readonly IntPtr HkeyCurrentUser = new(unchecked((int)0x80000001));
    private static readonly IntPtr HkeyLocalMachine = new(unchecked((int)0x80000002));
    private const uint KeyRead = 0x20019;
    private const uint RegSz = 1;
    private const uint RegExpandSz = 2;
    private const int ErrorSuccess = 0;
    private const int ErrorNoMoreItems = 259;

    public string? ReadStringValue(RegistryHiveRoot hive, string subKeyPath, string valueName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(subKeyPath))
        {
            return null;
        }

        var root = hive == RegistryHiveRoot.CurrentUser ? HkeyCurrentUser : HkeyLocalMachine;
        if (NativeMethods.RegOpenKeyExW(root, subKeyPath, 0, KeyRead, out var hKey) != ErrorSuccess || hKey == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            uint dataType = 0;
            uint byteCount = 0;
            if (NativeMethods.RegQueryValueExW(hKey, valueName, IntPtr.Zero, ref dataType, null, ref byteCount) != ErrorSuccess ||
                (dataType != RegSz && dataType != RegExpandSz) ||
                byteCount == 0 ||
                byteCount > 8192)
            {
                return null;
            }

            var buffer = new byte[byteCount];
            if (NativeMethods.RegQueryValueExW(hKey, valueName, IntPtr.Zero, ref dataType, buffer, ref byteCount) != ErrorSuccess)
            {
                return null;
            }

            var text = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)byteCount).TrimEnd('\0');
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        finally
        {
            _ = NativeMethods.RegCloseKey(hKey);
        }
    }

    public IReadOnlyList<string> EnumerateSubKeyNames(RegistryHiveRoot hive, string subKeyPath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(subKeyPath))
        {
            return [];
        }

        var root = hive == RegistryHiveRoot.CurrentUser ? HkeyCurrentUser : HkeyLocalMachine;
        if (NativeMethods.RegOpenKeyExW(root, subKeyPath, 0, KeyRead, out var hKey) != ErrorSuccess || hKey == IntPtr.Zero)
        {
            return [];
        }

        var names = new List<string>();
        try
        {
            var nameBuffer = new char[256];
            for (uint index = 0; index < 2048; index++)
            {
                var length = (uint)nameBuffer.Length;
                var status = NativeMethods.RegEnumKeyExW(
                    hKey,
                    index,
                    nameBuffer,
                    ref length,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero);

                if (status == ErrorNoMoreItems)
                {
                    break;
                }

                if (status == ErrorSuccess && length > 0)
                {
                    names.Add(new string(nameBuffer, 0, (int)length));
                }
            }
        }
        finally
        {
            _ = NativeMethods.RegCloseKey(hKey);
        }

        return names;
    }

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegOpenKeyExW(
            IntPtr hKey,
            string lpSubKey,
            uint ulOptions,
            uint samDesired,
            out IntPtr phkResult);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegQueryValueExW(
            IntPtr hKey,
            string lpValueName,
            IntPtr lpReserved,
            ref uint lpType,
            byte[]? lpData,
            ref uint lpcbData);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegEnumKeyExW(
            IntPtr hKey,
            uint dwIndex,
            [Out] char[] lpName,
            ref uint lpcchName,
            IntPtr lpReserved,
            IntPtr lpClass,
            IntPtr lpcchClass,
            IntPtr lpftLastWriteTime);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int RegCloseKey(IntPtr hKey);
    }
}
