using System.Runtime.InteropServices;
using TRex.GamePilot.Core.Games;

namespace TRex.GamePilot.Infrastructure.Games;

/// <summary>
/// Supported Windows process enumerator using CreateToolhelp32Snapshot + QueryFullProcessImageNameW
/// with PROCESS_QUERY_LIMITED_INFORMATION only.
/// Never opens VM_READ, never reads memory, never injects, and never terminates processes.
/// </summary>
public sealed class WindowsProcessEnumerator : IProcessEnumerator
{
    private const uint Th32csSnapProcess = 0x00000002;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    private readonly object _cacheSync = new();
    private readonly Dictionary<uint, CachedProcessImage> _imageCache = new(256);

    private readonly record struct CachedProcessImage(string ExeName, string? ImagePath, bool Restricted);

    public IReadOnlyList<RunningProcessSnapshot> EnumerateProcesses()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var snapshotHandle = NativeMethods.CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshotHandle == IntPtr.Zero || snapshotHandle == InvalidHandleValue)
        {
            return [];
        }

        var results = new List<RunningProcessSnapshot>(128);
        var seenPids = new HashSet<uint>(256);
        var pathBuffer = new char[1024];
        try
        {
            var entry = new ProcessEntry32W
            {
                DwSize = (uint)Marshal.SizeOf<ProcessEntry32W>(),
            };

            if (!NativeMethods.Process32FirstW(snapshotHandle, ref entry))
            {
                return results;
            }

            do
            {
                var pid = unchecked((int)entry.Th32ProcessId);
                var parentPid = unchecked((int)entry.Th32ParentProcessId);
                var exeName = entry.SzExeFile ?? string.Empty;

                if (pid <= 4 || string.IsNullOrWhiteSpace(exeName))
                {
                    continue;
                }

                seenPids.Add(entry.Th32ProcessId);

                string? imagePath;
                bool restricted;
                var cacheHit = false;
                lock (_cacheSync)
                {
                    if (_imageCache.TryGetValue(entry.Th32ProcessId, out var cached) &&
                        string.Equals(cached.ExeName, exeName, StringComparison.OrdinalIgnoreCase))
                    {
                        imagePath = cached.ImagePath;
                        restricted = cached.Restricted;
                        cacheHit = true;
                    }
                    else
                    {
                        imagePath = null;
                        restricted = false;
                    }
                }

                if (!cacheHit)
                {
                    (imagePath, restricted) = TryQueryImagePath(entry.Th32ProcessId, pathBuffer);
                    lock (_cacheSync)
                    {
                        _imageCache[entry.Th32ProcessId] = new CachedProcessImage(exeName, imagePath, restricted);
                    }
                }

                results.Add(new RunningProcessSnapshot(pid, parentPid, exeName, imagePath, restricted));
            }
            while (NativeMethods.Process32NextW(snapshotHandle, ref entry));

            // Evict exited PIDs so the process path cache stays strictly bounded to currently live processes.
            lock (_cacheSync)
            {
                if (_imageCache.Count > seenPids.Count)
                {
                    List<uint>? stalePids = null;
                    foreach (var cachedPid in _imageCache.Keys)
                    {
                        if (!seenPids.Contains(cachedPid))
                        {
                            stalePids ??= [];
                            stalePids.Add(cachedPid);
                        }
                    }

                    if (stalePids is not null)
                    {
                        for (var i = 0; i < stalePids.Count; i++)
                        {
                            _imageCache.Remove(stalePids[i]);
                        }
                    }
                }
            }
        }
        finally
        {
            _ = NativeMethods.CloseHandle(snapshotHandle);
        }

        return results;
    }

    private static (string? ImagePath, bool Restricted) TryQueryImagePath(uint pid, char[] buffer)
    {
        var hProcess = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, pid);
        if (hProcess == IntPtr.Zero)
        {
            return (null, true);
        }

        try
        {
            var size = (uint)buffer.Length;
            if (NativeMethods.QueryFullProcessImageNameW(hProcess, 0, buffer, ref size) && size > 0)
            {
                return (new string(buffer, 0, (int)size), false);
            }

            return (null, true);
        }
        finally
        {
            _ = NativeMethods.CloseHandle(hProcess);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint DwSize;
        public uint CntUsage;
        public uint Th32ProcessId;
        public IntPtr Th32DefaultHeapId;
        public uint Th32ModuleId;
        public uint CntThreads;
        public uint Th32ParentProcessId;
        public int PcPriClassBase;
        public uint DwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzExeFile;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr OpenProcess(
            uint dwDesiredAccess,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
            uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryFullProcessImageNameW(
            IntPtr hProcess,
            uint dwFlags,
            [Out] char[] lpExeName,
            ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr hObject);
    }
}
