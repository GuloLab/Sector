using System.Runtime.InteropServices;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.App.Native;

internal static class Monitors
{
    public static IReadOnlyList<MonitorInfo> Enumerate()
    {
        var list = new List<MonitorInfo>();
        Win32.EnumDisplayMonitors(0, 0, (nint h, nint _, ref RECT _, nint _) =>
        {
            var info = Describe(h);
            if (info is not null) list.Add(info);
            return true;
        }, 0);
        var ordered = list.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
        // Deux moniteurs identiques sans identifiant distinct : rendre les identifiants uniques.
        var seen = new HashSet<string>();
        for (int i = 0; i < ordered.Count; i++)
        {
            var m = ordered[i];
            string id = m.Id;
            if (!seen.Add(id)) { id = $"{m.Id}@{m.DeviceName}"; seen.Add(id); }
            ordered[i] = m with { Id = id, Number = i + 1 };
        }
        return ordered;
    }

    private static MonitorInfo? Describe(nint hMon)
    {
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!Win32.GetMonitorInfo(hMon, ref mi)) return null;
        uint dpi = Win32.GetDpiForMonitor(hMon, 0, out uint dx, out _) == 0 ? dx : 96;
        string id = mi.szDevice;
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        if (Win32.EnumDisplayDevices(mi.szDevice, 0, ref dd, Win32.EDD_GET_DEVICE_INTERFACE_NAME) && !string.IsNullOrEmpty(dd.DeviceID))
            id = MonitorIds.Normalize(dd.DeviceID);
        var (mmWidth, mmHeight) = Edid.SizeMm(ReadEdid(id));
        return new MonitorInfo(hMon, id, mi.szDevice, mi.rcMonitor.ToRectI(), mi.rcWork.ToRectI(), (int)dpi,
            (mi.dwFlags & Win32.MONITORINFOF_PRIMARY) != 0) { MmWidth = mmWidth, MmHeight = mmHeight };
    }

    /// <param name="id">« DEL41A8#5&amp;2a0e1d4&amp;0&amp;UID4353 » (voir <see cref="MonitorIds.Normalize"/>).</param>
    private static byte[] ReadEdid(string id)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{id.Replace('#', '\\')}\Device Parameters");
            return key?.GetValue("EDID") as byte[] ?? [];
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return []; }
    }

    public static nint FromWindow(nint hwnd) => Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST);

    public static nint FromCursor()
    {
        Win32.GetCursorPos(out var p);
        return Win32.MonitorFromPoint(p, Win32.MONITOR_DEFAULTTONEAREST);
    }
}
