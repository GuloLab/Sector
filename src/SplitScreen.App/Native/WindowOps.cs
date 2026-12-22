using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.App.Native;

/// <summary>Opérations sur les fenêtres des autres applications.</summary>
internal static class WindowOps
{
    private static readonly uint OwnPid = (uint)Environment.ProcessId;
    /// <summary>Par fenêtre et non par processus seul : Windows redonne vite le numéro d'un processus terminé.</summary>
    private static readonly Dictionary<(nint Window, uint Process), string> ProcessNames = new();

    public static string ProcessName(nint hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (ProcessNames.TryGetValue((hwnd, pid), out var name)) return name;
        if (ProcessNames.Count > 512) ProcessNames.Clear();
        name = "";
        nint h = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h != 0)
        {
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (Win32.QueryFullProcessImageName(h, 0, sb, ref size)) name = Path.GetFileName(sb.ToString());
            }
            finally { Win32.CloseHandle(h); }
        }
        return ProcessNames[(hwnd, pid)] = name;
    }

    public static bool IsOwnProcess(nint hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == OwnPid;
    }

    public static WindowFacts Facts(nint hwnd) => WindowStyles.ToFacts(
        Win32.ClassName(hwnd),
        Win32.Title(hwnd),
        ProcessName(hwnd),
        Win32.Style(hwnd),
        Win32.ExStyle(hwnd),
        Win32.GetWindow(hwnd, Win32.GW_OWNER) != 0,
        Win32.IsWindowVisible(hwnd),
        Win32.IsCloaked(hwnd),
        IsOwnProcess(hwnd));

    public static bool IsTopLevel(nint hwnd) => hwnd != 0 && Win32.GetAncestor(hwnd, Win32.GA_ROOT) == hwnd;

    /// <summary>Marges invisibles (fenêtre − partie visible) d'une fenêtre à l'état normal.</summary>
    public static Thickness FrameMargins(nint hwnd)
    {
        var wr = Win32.WindowRect(hwnd);
        var vr = Win32.VisibleRect(hwnd);
        if (wr is null || vr is null) return default;
        return Thickness.Between(wr.Value, vr.Value).ClampNonNegative();
    }

    /// <summary>Marges hors écran d'une fenêtre agrandie, calculées depuis les métriques système (repli).</summary>
    public static Thickness DefaultMaxInset(nint hwnd, int dpi)
    {
        uint style = Win32.Style(hwnd);
        uint d = (uint)dpi;
        int pad = Win32.GetSystemMetricsForDpi(Win32.SM_CXPADDEDBORDER, d);
        int cx, cy;
        if ((style & WindowStyles.WS_THICKFRAME) != 0)
        {
            cx = Win32.GetSystemMetricsForDpi(Win32.SM_CXSIZEFRAME, d) + pad;
            cy = Win32.GetSystemMetricsForDpi(Win32.SM_CYSIZEFRAME, d) + pad;
        }
        else if ((style & WindowStyles.WS_CAPTION) == WindowStyles.WS_CAPTION)
        {
            cx = Win32.GetSystemMetricsForDpi(Win32.SM_CXFIXEDFRAME, d) + pad;
            cy = Win32.GetSystemMetricsForDpi(Win32.SM_CYFIXEDFRAME, d) + pad;
        }
        else return default;
        return new Thickness(cx, cy, cx, cy);
    }

    /// <summary>Rectangle normal (restauré) d'après GetWindowPlacement, converti en coordonnées écran.</summary>
    public static RectI? NormalRect(nint hwnd, MonitorInfo? primary)
    {
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!Win32.GetWindowPlacement(hwnd, ref wp)) return null;
        var r = wp.rcNormalPosition.ToRectI();
        if ((Win32.ExStyle(hwnd) & WindowStyles.WS_EX_TOOLWINDOW) == 0 && primary is not null)
            r = r.Offset(primary.WorkArea.Left - primary.Bounds.Left, primary.WorkArea.Top - primary.Bounds.Top);
        return r;
    }

    /// <summary>Applique un rectangle fenêtre exact (sans activer ni changer l'ordre Z).</summary>
    /// <param name="force">Ne pas envoyer WM_WINDOWPOSCHANGING : l'application ne peut plus annuler
    /// le déplacement (Chromium en plein écran).</param>
    public static MoveResult SetRect(nint hwnd, RectI r, bool force = false)
    {
        if (!Win32.Responds(hwnd)) return MoveResult.Failed;
        uint flags = Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER;
        if (force) flags |= Win32.SWP_NOSENDCHANGING;
        bool ok = Win32.SetWindowPos(hwnd, 0, r.Left, r.Top, r.Width, r.Height, flags);
        if (ok) return MoveResult.Ok;
        return Marshal.GetLastWin32Error() == Win32.ERROR_ACCESS_DENIED ? MoveResult.AccessDenied : MoveResult.Failed;
    }

    /// <summary>Change l'état d'une fenêtre (agrandie, réduite, normale), si son application répond.</summary>
    public static void Show(nint hwnd, int command) { if (Win32.Responds(hwnd)) Win32.ShowWindow(hwnd, command); }

    /// <summary>
    /// Place une fenêtre à l'état normal pour que sa partie visible couvre <paramref name="visible"/>.
    /// Deux passes si le DPI change en route (les bordures invisibles dépendent du DPI).
    /// </summary>
    public static MoveResult PlaceVisible(nint hwnd, RectI visible)
    {
        if (Win32.IsIconic(hwnd) || Win32.IsZoomed(hwnd)) Show(hwnd, Win32.SW_RESTORE);
        var margins = FrameMargins(hwnd);
        var res = SetRect(hwnd, PlacementMath.WindowRectForVisible(visible, margins));
        if (res != MoveResult.Ok) return res;
        var after = FrameMargins(hwnd);
        if (after != margins) res = SetRect(hwnd, PlacementMath.WindowRectForVisible(visible, after));
        return res;
    }

    /// <summary>Fenêtres de premier niveau, de la plus haute à la plus basse dans l'ordre Z.</summary>
    public static List<nint> TopLevelWindowsZOrder()
    {
        var list = new List<nint>();
        Win32.EnumWindows((h, _) => { list.Add(h); return true; }, 0);
        return list;
    }

    public static bool IsProcessElevated()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// Refuse, jusqu'à l'arrêt, de suivre une jonction créée sans droits d'administrateur. Les réglages, journaux et fonds
    /// d'écran sont dans des dossiers modifiables par tout programme de l'utilisateur : lancé en administrateur, SplitScreen
    /// pourrait sinon être mené à lire, écraser ou supprimer un fichier protégé.
    /// </summary>
    /// <returns>Faux si cette version de Windows ne le permet pas.</returns>
    public static bool RefuseUntrustedJunctions()
    {
        const int ProcessRedirectionTrustPolicy = 16;
        uint enforce = 1;
        return Win32.SetProcessMitigationPolicy(ProcessRedirectionTrustPolicy, ref enforce, sizeof(uint));
    }

    /// <summary>Vrai si Windows refuse ce chemin à cause de <see cref="RefuseUntrustedJunctions"/> ; File.Exists répond seulement « absent ».</summary>
    public static bool IsBehindUntrustedJunction(string path)
    {
        const int ERROR_UNTRUSTED_MOUNT_POINT = 448;
        try { File.GetAttributes(path); return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (e.HResult & 0xFFFF) == ERROR_UNTRUSTED_MOUNT_POINT; }
    }

    /// <summary>
    /// Ouvre un fichier ou un dossier. Lancé en administrateur, SplitScreen n'utilise pas les associations de
    /// fichiers (modifiables sans droits administrateur, l'application associée hériterait de l'élévation) :
    /// les fichiers s'ouvrent dans le Bloc-notes et les dossiers dans l'Explorateur, par leur chemin système.
    /// </summary>
    public static void OpenWithShell(string path)
    {
        if (!IsProcessElevated())
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }
        string exe = Directory.Exists(path)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")
            : Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        psi.ArgumentList.Add(path);
        Process.Start(psi);
    }
}
