using System.Runtime.InteropServices;

namespace SideCarMonitor.Services;

/// <summary>
/// The kiosk's notification-area (tray) icon: the kiosk window has no taskbar button, so this is how you bring it
/// back or quit it. Click: show the kiosk. Right-click: Show kiosk / Quit SideCar. Plain Win32 (Shell_NotifyIcon on a hidden
/// top-level window, not a message-only one, so it hears the "TaskbarCreated" broadcast and adds the icon again after
/// Explorer restarts); events arrive on the UI thread that created it.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_APP_TRAY = 0x8000 + 1, WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_COMMAND = 0x0111;
    private const int NIM_ADD = 0, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private const int CMD_OPEN = 1, CMD_QUIT = 2;
    private const int WS_EX_TOOLWINDOW = 0x80;

    private readonly WndProc _proc; // kept alive: Windows calls it
    private readonly IntPtr _hwnd;
    private readonly IntPtr _icon;
    private readonly string _tooltip;
    private readonly uint _taskbarCreated;
    private bool _added;

    public event Action? OpenRequested;
    public event Action? QuitRequested;

    public TrayIcon(string tooltip)
    {
        _proc = Handle;
        var hInstance = GetModuleHandle(null);
        var cls = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = hInstance, lpszClassName = "SideCarKioskTray",
        };
        RegisterClassEx(ref cls);
        // Hidden top-level window (never shown, tool window so it never gets a taskbar button): message-only windows
        // don't receive broadcasts such as TaskbarCreated.
        _hwnd = CreateWindowEx(WS_EX_TOOLWINDOW, "SideCarKioskTray", "SideCar tray", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        if (_taskbarCreated != 0) ChangeWindowMessageFilterEx(_hwnd, _taskbarCreated, 1 /* MSGFLT_ALLOW */, IntPtr.Zero); // in case the kiosk runs elevated
        _icon = ExtractIcon(hInstance, Environment.ProcessPath ?? "", 0);
        if (_icon == IntPtr.Zero || _icon == new IntPtr(1)) _icon = LoadIcon(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION
        _tooltip = tooltip.Length > 120 ? tooltip[..120] : tooltip;
        Add();
    }

    /// <summary>Adds the icon (at start, and again whenever Explorer's taskbar is recreated).</summary>
    private void Add()
    {
        var data = Data();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.szTip = _tooltip;
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
    }

    private NOTIFYICONDATA Data() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _hwnd, uID = 1, uCallbackMessage = WM_APP_TRAY, hIcon = _icon, szTip = "", szInfo = "", szInfoTitle = "",
    };

    private IntPtr Handle(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_APP_TRAY)
        {
            var ev = (int)(lParam.ToInt64() & 0xFFFF);
            if (ev == WM_LBUTTONUP) OpenRequested?.Invoke();
            else if (ev == WM_RBUTTONUP) ShowMenu();
            return IntPtr.Zero;
        }
        if (_taskbarCreated != 0 && msg == _taskbarCreated)
        {
            // Explorer restarted: the old icon is gone and, with no taskbar button, the tray icon is the only way back.
            _added = false;
            Add();
            return IntPtr.Zero;
        }
        if (msg == WM_COMMAND)
        {
            var cmd = (int)(wParam.ToInt64() & 0xFFFF);
            if (cmd == CMD_OPEN) OpenRequested?.Invoke();
            else if (cmd == CMD_QUIT) QuitRequested?.Invoke();
            return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, 0, CMD_OPEN, "Show kiosk");
        AppendMenu(menu, 0x800 /* separator */, 0, null);
        AppendMenu(menu, 0, CMD_QUIT, "Quit SideCar");
        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd); // so the menu closes when you click elsewhere
        TrackPopupMenu(menu, 0, pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);
        DestroyMenu(menu);
    }

    public void Dispose()
    {
        if (_added) { var data = Data(); Shell_NotifyIcon(NIM_DELETE, ref data); _added = false; }
        DestroyWindow(_hwnd);
    }

    // ---- Win32 ----

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize; public IntPtr hWnd; public uint uID, uFlags, uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, int id, string? text);
    [DllImport("user32.dll")] private static extern bool TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int r, IntPtr h, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr LoadIcon(IntPtr inst, IntPtr name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr ExtractIcon(IntPtr inst, string file, int index);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(int msg, ref NOTIFYICONDATA data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr h, uint msg, uint action, IntPtr changeInfo);
}
