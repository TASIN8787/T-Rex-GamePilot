using System.Runtime.InteropServices;

namespace TRex.GamePilot.App.Services;

public enum TrayMenuAction
{
    Open = 1001,
    Overview = 1002,
    HardwareMonitor = 1003,
    ToggleMonitoring = 1004,
    QuickDiagnostics = 1005,
    Settings = 1006,
    Exit = 1007,
}

/// <summary>
/// Zero-dependency native Win32 system tray icon &amp; context menu built directly on shell32.dll
/// (Shell_NotifyIconW) and a dedicated HWND_MESSAGE window.
/// Disposes deterministically so no orphaned tray icon ever remains after exit.
/// </summary>
public sealed class WindowsTrayIconService : IDisposable
{
    private const uint WmNull = 0x0000;
    private const uint WmApp = 0x8000;
    private const uint WmTrayCallback = WmApp + 1;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;
    private const uint LrDefaultSize = 0x0040;

    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint MfGrayed = 0x00000001;

    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmNoNotify = 0x0080;

    private const uint TrayIconId = 1;
    private static readonly IntPtr HwndMessage = new(-3);

    private readonly string _windowClassName = $"TRexGamePilotTray_{Guid.NewGuid():N}";
    private readonly WndProcDelegate _wndProc;

    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _ownsIcon;
    private bool _trayAdded;
    private bool _classRegistered;
    private bool _disposed;

    private bool _isMonitoringActive = true;
    private string _monitoringLabel = "Active (2.0s)";
    private string? _activeGameTitle;

    public WindowsTrayIconService()
    {
        _wndProc = HandleWindowMessage;
    }

    public bool IsActive => _trayAdded && !_disposed;

    public event EventHandler<TrayMenuAction>? ActionInvoked;

    public void Initialize(string? iconPath)
    {
        if (_disposed || _trayAdded || !OperatingSystem.IsWindows())
        {
            return;
        }

        var hInstance = NativeMethods.GetModuleHandleW(null);
        var wc = new WndClassExW
        {
            CbSize = (uint)Marshal.SizeOf<WndClassExW>(),
            LpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            HInstance = hInstance,
            LpszClassName = _windowClassName,
        };

        if (NativeMethods.RegisterClassExW(ref wc) == 0)
        {
            return;
        }

        _classRegistered = true;
        _hwnd = NativeMethods.CreateWindowExW(
            0,
            _windowClassName,
            "T-Rex GamePilot Tray Host",
            0,
            0,
            0,
            0,
            0,
            HwndMessage,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            CleanupHandles();
            return;
        }

        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
        {
            _hIcon = NativeMethods.LoadImageW(IntPtr.Zero, iconPath, ImageIcon, 16, 16, LrLoadFromFile | LrDefaultSize);
            _ownsIcon = _hIcon != IntPtr.Zero;
        }

        if (_hIcon == IntPtr.Zero)
        {
            _hIcon = NativeMethods.LoadIconW(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION fallback
            _ownsIcon = false;
        }

        var data = BuildNotifyIconData(BuildTooltip());
        _trayAdded = NativeMethods.Shell_NotifyIconW(NimAdd, ref data);
    }

    private readonly Lock _syncLock = new();

    public void UpdateStatus(bool isMonitoringActive, string monitoringLabel, string? activeGameTitle)
    {
        var normalizedLabel = string.IsNullOrWhiteSpace(monitoringLabel)
            ? (isMonitoringActive ? "Active" : "Paused")
            : monitoringLabel.Trim();
        var normalizedGame = string.IsNullOrWhiteSpace(activeGameTitle) ? null : activeGameTitle.Trim();

        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            // Skip Explorer Shell_NotifyIconW IPC completely when tray state is unchanged.
            if (_isMonitoringActive == isMonitoringActive &&
                string.Equals(_monitoringLabel, normalizedLabel, StringComparison.Ordinal) &&
                string.Equals(_activeGameTitle, normalizedGame, StringComparison.Ordinal))
            {
                return;
            }

            _isMonitoringActive = isMonitoringActive;
            _monitoringLabel = normalizedLabel;
            _activeGameTitle = normalizedGame;

            if (!_trayAdded || _hwnd == IntPtr.Zero)
            {
                return;
            }

            var data = BuildNotifyIconData(BuildTooltip());
            _ = NativeMethods.Shell_NotifyIconW(NimModify, ref data);
        }
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CleanupHandles();
        }
    }

    private string BuildTooltip()
    {
        var gameSuffix = string.IsNullOrWhiteSpace(_activeGameTitle) ? string.Empty : $" • {_activeGameTitle}";
        var raw = $"T-Rex GamePilot — {(_isMonitoringActive ? "Monitoring" : "Paused")}{gameSuffix}";
        return raw.Length <= 120 ? raw : raw[..120];
    }

    private NotifyIconDataW BuildNotifyIconData(string tip) => new()
    {
        CbSize = (uint)Marshal.SizeOf<NotifyIconDataW>(),
        HWnd = _hwnd,
        UId = TrayIconId,
        UFlags = NifMessage | NifIcon | NifTip,
        UCallbackMessage = WmTrayCallback,
        HIcon = _hIcon,
        SzTip = tip,
    };

    private IntPtr HandleWindowMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmTrayCallback)
        {
            var mouseMsg = unchecked((uint)(lParam.ToInt64() & 0xFFFF));
            if (mouseMsg == WmLButtonDblClk)
            {
                ActionInvoked?.Invoke(this, TrayMenuAction.Open);
                return IntPtr.Zero;
            }

            if (mouseMsg is WmRButtonUp or WmContextMenu)
            {
                ShowContextMenu();
                return IntPtr.Zero;
            }
        }

        return NativeMethods.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        if (_disposed || _hwnd == IntPtr.Zero)
        {
            return;
        }

        var hMenu = NativeMethods.CreatePopupMenu();
        if (hMenu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var monitoringStatusText = _isMonitoringActive
                ? $"Monitoring: {_monitoringLabel}"
                : "Monitoring: Paused";
            var toggleLabel = _isMonitoringActive ? "Pause Monitoring" : "Resume Monitoring";
            var activeGameText = string.IsNullOrWhiteSpace(_activeGameTitle)
                ? "Active Game: None"
                : $"Active Game: {_activeGameTitle}";

            _ = NativeMethods.AppendMenuW(hMenu, MfString, (UIntPtr)(uint)TrayMenuAction.Open, "Open T-Rex GamePilot");
            _ = NativeMethods.AppendMenuW(hMenu, MfString, (UIntPtr)(uint)TrayMenuAction.Overview, "Overview");
            _ = NativeMethods.AppendMenuW(hMenu, MfString, (UIntPtr)(uint)TrayMenuAction.HardwareMonitor, "Hardware Monitor");
            _ = NativeMethods.AppendMenuW(hMenu, MfSeparator, UIntPtr.Zero, null);
            _ = NativeMethods.AppendMenuW(hMenu, MfString | MfGrayed, UIntPtr.Zero, monitoringStatusText);
            _ = NativeMethods.AppendMenuW(hMenu, MfString, (UIntPtr)(uint)TrayMenuAction.ToggleMonitoring, toggleLabel);
            _ = NativeMethods.AppendMenuW(hMenu, MfString | MfGrayed, UIntPtr.Zero, activeGameText);
            _ = NativeMethods.AppendMenuW(hMenu, MfSeparator, UIntPtr.Zero, null);
            _ = NativeMethods.AppendMenuW(hMenu, MfString, (UIntPtr)(uint)TrayMenuAction.QuickDiagnostics, "Quick Diagnostics");
            _ = NativeMethods.AppendMenuW(hMenu, MfString, (UIntPtr)(uint)TrayMenuAction.Settings, "Settings");
            _ = NativeMethods.AppendMenuW(hMenu, MfSeparator, UIntPtr.Zero, null);
            _ = NativeMethods.AppendMenuW(hMenu, MfString, (UIntPtr)(uint)TrayMenuAction.Exit, "Exit T-Rex GamePilot");

            _ = NativeMethods.SetMenuDefaultItem(hMenu, (uint)TrayMenuAction.Open, 0);

            if (!NativeMethods.GetCursorPos(out var pt))
            {
                return;
            }

            _ = NativeMethods.SetForegroundWindow(_hwnd);
            var selected = NativeMethods.TrackPopupMenuEx(
                hMenu,
                TpmRightButton | TpmReturnCmd | TpmNoNotify,
                pt.X,
                pt.Y,
                _hwnd,
                IntPtr.Zero);
            _ = NativeMethods.PostMessageW(_hwnd, WmNull, IntPtr.Zero, IntPtr.Zero);

            if (selected != 0 && Enum.IsDefined(typeof(TrayMenuAction), (int)selected))
            {
                ActionInvoked?.Invoke(this, (TrayMenuAction)selected);
            }
        }
        finally
        {
            _ = NativeMethods.DestroyMenu(hMenu);
        }
    }

    private void CleanupHandles()
    {
        if (_trayAdded && _hwnd != IntPtr.Zero)
        {
            var data = BuildNotifyIconData(string.Empty);
            _ = NativeMethods.Shell_NotifyIconW(NimDelete, ref data);
            _trayAdded = false;
        }

        if (_hwnd != IntPtr.Zero)
        {
            _ = NativeMethods.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        if (_classRegistered)
        {
            _ = NativeMethods.UnregisterClassW(_windowClassName, NativeMethods.GetModuleHandleW(null));
            _classRegistered = false;
        }

        if (_ownsIcon && _hIcon != IntPtr.Zero)
        {
            _ = NativeMethods.DestroyIcon(_hIcon);
            _ownsIcon = false;
        }

        _hIcon = IntPtr.Zero;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint CbSize;
        public uint Style;
        public IntPtr LpfnWndProc;
        public int CbClsExtra;
        public int CbWndExtra;
        public IntPtr HInstance;
        public IntPtr HIcon;
        public IntPtr HCursor;
        public IntPtr HbrBackground;
        public string? LpszMenuName;
        public string LpszClassName;
        public IntPtr HIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconDataW
    {
        public uint CbSize;
        public IntPtr HWnd;
        public uint UId;
        public uint UFlags;
        public uint UCallbackMessage;
        public IntPtr HIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string SzTip;

        public uint DwState;
        public uint DwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string SzInfo;

        public uint UVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string SzInfoTitle;

        public uint DwInfoFlags;
        public Guid GuidItem;
        public IntPtr HBalloonIcon;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr GetModuleHandleW(string? lpModuleName);

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern ushort RegisterClassExW(ref WndClassExW lpwcx);

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr CreateWindowExW(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconDataW lpData);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out PointNative lpPoint);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
