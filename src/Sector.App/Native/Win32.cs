using System.Runtime.InteropServices;
using System.Text;
using Sector.Core;

namespace Sector.App.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    public int Left, Top, Right, Bottom;
    public RectI ToRectI() => new(Left, Top, Right, Bottom);
    public static RECT From(RectI r) => new() { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
}

[StructLayout(LayoutKind.Sequential)]
internal struct POINT { public int X, Y; }

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct MONITORINFOEX
{
    public int cbSize;
    public RECT rcMonitor;
    public RECT rcWork;
    public uint dwFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DISPLAY_DEVICE
{
    public int cb;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
    public uint StateFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WINDOWPLACEMENT
{
    public int length;
    public int flags;
    public int showCmd;
    public POINT ptMinPosition;
    public POINT ptMaxPosition;
    public RECT rcNormalPosition;
}

internal static class Win32
{
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
    public const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    public const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    public const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    public const uint EVENT_OBJECT_CREATE = 0x8000;
    public const uint EVENT_OBJECT_DESTROY = 0x8001;
    public const uint EVENT_OBJECT_SHOW = 0x8002;
    public const uint EVENT_OBJECT_HIDE = 0x8003;
    public const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    public const uint EVENT_OBJECT_CLOAKED = 0x8017;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    public const int OBJID_WINDOW = 0;
    public const int CHILDID_SELF = 0;

    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const uint GW_OWNER = 4;
    public const uint GW_HWNDPREV = 3;
    public const uint WS_EX_TOPMOST = 0x8, WS_EX_LAYOUTRTL = 0x400000;
    public const uint GA_ROOT = 2;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOOWNERZORDER = 0x0200;
    public const uint SWP_NOSENDCHANGING = 0x0400;
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;

    public const int SW_SHOWNOACTIVATE = 4;
    public const int SW_MAXIMIZE = 3;
    public const int SW_RESTORE = 9;
    public const int SW_SHOWNORMAL = 1;

    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const uint MONITORINFOF_PRIMARY = 1;
    public const uint EDD_GET_DEVICE_INTERFACE_NAME = 1;

    public const int DWMWA_CAPTION_BUTTON_BOUNDS = 5;
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const int DWMWA_CLOAKED = 14;

    public const int WM_HOTKEY = 0x0312;
    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int WM_SETTINGCHANGE = 0x001A;
    public const int WM_TIMECHANGE = 0x001E;
    public const int WM_POWERBROADCAST = 0x0218;
    public const int WM_WTSSESSION_CHANGE = 0x02B1;
    public const int WM_DPICHANGED = 0x02E0;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int MA_NOACTIVATE = 3;
    public const int SPI_SETWORKAREA = 0x002F;
    public const int SPI_SETDESKWALLPAPER = 0x0014;

    public const uint MOD_NOREPEAT = 0x4000;
    public const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_ESCAPE = 0x1B;

    public const int SM_CXSIZEFRAME = 32, SM_CYSIZEFRAME = 33, SM_CXFIXEDFRAME = 7, SM_CYFIXEDFRAME = 8, SM_CXPADDEDBORDER = 92;

    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const int ERROR_ACCESS_DENIED = 5;
    public const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

    public delegate void WinEventProc(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime);
    public delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    public delegate bool MonitorEnumProc(nint hMonitor, nint hdc, ref RECT rc, nint data);

    [DllImport("user32.dll")] public static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint hmodWinEventProc, WinEventProc proc, uint idProcess, uint idThread, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(nint hook);
    [DllImport("advapi32.dll")] public static extern int RegNotifyChangeKeyValue(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, bool subtree, int filter, Microsoft.Win32.SafeHandles.SafeWaitHandle signal, bool asynchronous);
    [DllImport("wtsapi32.dll")] public static extern bool WTSRegisterSessionNotification(nint hwnd, int flags);
    [DllImport("wtsapi32.dll")] public static extern bool WTSUnRegisterSessionNotification(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindow(string? cls, string? title);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool PostMessage(nint hwnd, int msg, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool ChangeWindowMessageFilterEx(nint hwnd, int msg, uint action, nint changeInfo);
    public const uint MSGFLT_ALLOW = 1;
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)] private static extern nint SendMessageTimeout(nint hwnd, int msg, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);

    /// <summary>
    /// À vérifier avant de déplacer la fenêtre d'une autre application : Windows attend sa réponse sans limite, et Sector
    /// se figerait avec elle. <see cref="IsHungAppWindow"/> ne la reconnaît qu'après 5 s ; on attend donc jusque-là, au plus.
    /// </summary>
    public static bool Responds(nint hwnd)
    {
        const uint abortIfHung = 2;
        const int timedOut = 1460;
        if (IsHungAppWindow(hwnd)) return false;
        if (SendMessageTimeout(hwnd, 0 /* WM_NULL */, 0, 0, abortIfHung, 5000, out _) != 0) return true;
        return Marshal.GetLastWin32Error() != timedOut && !IsHungAppWindow(hwnd); // autre échec (fenêtre administrateur) : l'appel suivant le dira
    }
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(nint hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(nint hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(nint hwnd);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll")] public static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] public static extern nint MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFOEX info);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc proc, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplayDevices(string? device, uint devNum, ref DISPLAY_DEVICE dd, uint flags);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(nint hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc proc, nint lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] public static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(nint hMonitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(nint hwnd, int attr, out RECT value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
    public const int DWMWA_CAPTION_COLOR = 35;
    /// <summary>Couleur de la barre de titre (Windows 11 ; sans effet ailleurs).</summary>
    public static void SetCaptionColor(nint hwnd, Color c)
    {
        int colorref = c.R | (c.G << 8) | (c.B << 16);
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref colorref, sizeof(int));
    }
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_BORDER_COLOR = 34;
    /// <summary>
    /// Fenêtre « jointive » (Windows 11) : coins droits et sans bordure DWM, comme une fenêtre ancrée par Snap ;
    /// false rétablit l'apparence par défaut. Fonctionne sur les fenêtres des autres processus.
    /// </summary>
    public static void SetSeamless(nint hwnd, bool on)
    {
        int corner = on ? 1 : 0;                         // DWMWCP_DONOTROUND : DWMWCP_DEFAULT
        int border = on ? unchecked((int)0xFFFFFFFE) : -1; // DWMWA_COLOR_NONE : DWMWA_COLOR_DEFAULT
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
    }
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint hdc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(nint hwnd, nint hdcDst, ref POINT pos, ref POINT size, nint hdcSrc, ref POINT src, uint key, ref int blend, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetProcessMitigationPolicy(int policy, ref uint flags, nuint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool QueryFullProcessImageName(nint hProcess, int flags, StringBuilder sb, ref int size);

    public static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public static RectI? WindowRect(nint hwnd) => GetWindowRect(hwnd, out var r) ? r.ToRectI() : null;

    /// <summary>Partie visible d'une fenêtre (sans les bordures invisibles de Windows 10/11).</summary>
    public static RectI? VisibleRect(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, Marshal.SizeOf<RECT>()) == 0 ? r.ToRectI() : WindowRect(hwnd);

    public const int DWMWA_VISIBLE_FRAME_BORDER_THICKNESS = 37;

    /// <summary>Épaisseur de la bordure visible tracée par DWM autour d'une fenêtre (1 px si Windows ne la donne pas).</summary>
    public static int FrameBorder(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_VISIBLE_FRAME_BORDER_THICKNESS, out int v, sizeof(int)) == 0 && v is >= 0 and <= 8 ? v : 1;

    /// <summary>Boutons de légende selon DWM, en coordonnées écran (null si DWM ne les connaît pas).</summary>
    public static RectI? CaptionButtonBounds(nint hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_CAPTION_BUTTON_BOUNDS, out RECT r, Marshal.SizeOf<RECT>()) != 0 || WindowRect(hwnd) is not { } w) return null;
        var rel = r.ToRectI();
        return rel.IsEmpty ? null : rel.Offset(w.Left, w.Top);
    }

    /// <summary>Donne à une fenêtre WS_EX_LAYERED sa position, sa taille et son image (transparence par pixel) en une seule fois.</summary>
    public static bool SetLayeredImage(nint hwnd, int x, int y, System.Drawing.Bitmap image)
    {
        nint dc = CreateCompatibleDC(0), bmp = image.GetHbitmap(System.Drawing.Color.FromArgb(0)), old = SelectObject(dc, bmp);
        try
        {
            POINT pos = new() { X = x, Y = y }, size = new() { X = image.Width, Y = image.Height }, src = default;
            int blend = 0x01FF0000; // AC_SRC_OVER, opacité 255, AC_SRC_ALPHA
            return UpdateLayeredWindow(hwnd, 0, ref pos, ref size, dc, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
        }
        finally { SelectObject(dc, old); DeleteObject(bmp); DeleteDC(dc); }
    }

    /// <summary>
    /// Montre une fenêtre toujours visible, sans l'activer, juste au-dessus d'une autre : sous toutes les autres fenêtres
    /// toujours visibles (menus, notifications, vidéo flottante), qui doivent pouvoir la couvrir.
    /// </summary>
    public static void ShowJustAbove(nint hwnd, nint target)
    {
        nint after = GetWindow(target, GW_HWNDPREV);
        // Borné : l'ordre peut changer pendant le parcours.
        for (int i = 0; i < 2000 && after != 0 && (after == hwnd || (ExStyle(after) & WS_EX_TOPMOST) == 0); i++) after = GetWindow(after, GW_HWNDPREV);
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW;
        if (after == 0 || !SetWindowPos(hwnd, after, 0, 0, 0, 0, flags)) SetWindowPos(hwnd, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, flags);
    }

    public static bool IsCloaked(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int v, sizeof(int)) == 0 && v != 0;

    public static uint Style(nint hwnd) => (uint)(long)GetWindowLongPtr(hwnd, GWL_STYLE);
    public static uint ExStyle(nint hwnd) => (uint)(long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);

    public static string ClassName(nint hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string Title(nint hwnd)
    {
        int n = GetWindowTextLength(hwnd);
        if (n <= 0) return "";
        var sb = new StringBuilder(Math.Min(n + 1, 1024));
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static bool ExclusiveFullscreenRunning() =>
        SHQueryUserNotificationState(out int s) == 0 && s == QUNS_RUNNING_D3D_FULL_SCREEN;

    /// <summary>Met une fenêtre au premier plan, avec contournement du verrou de premier plan.</summary>
    public static void Activate(nint hwnd)
    {
        if (!Responds(hwnd)) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (SetForegroundWindow(hwnd)) return;
        nint foreground = GetForegroundWindow();
        if (!Responds(foreground)) return; // s'attacher à elle nous bloquerait
        uint fgThread = GetWindowThreadProcessId(foreground, out _);
        uint me = GetCurrentThreadId();
        if (fgThread != me) AttachThreadInput(me, fgThread, true);
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        if (fgThread != me) AttachThreadInput(me, fgThread, false);
    }
}
