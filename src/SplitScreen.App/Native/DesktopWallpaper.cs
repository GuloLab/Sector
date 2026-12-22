using System.Runtime.InteropServices;
using Microsoft.Win32;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.App.Native;

/// <summary>Fond d'écran de Windows, écran par écran (<c>IDesktopWallpaper</c>). Peut attendre l'Explorateur : hors du thread de l'interface.</summary>
internal static class DesktopWallpaper
{
    private const int PositionFill = 4, PositionSpan = 5; // DESKTOP_WALLPAPER_POSITION

    public static DesktopBackground Read()
    {
        var d = Create();
        try
        {
            var images = Screens(d).ToDictionary(s => s.Id, s => Try(() => d.GetWallpaper(s.Path)) ?? "");
            int position = d.GetPosition(), color = (int)d.GetBackgroundColor(), options = 0;
            uint tick = 0;
            string[] show = [];
            if ((d.GetStatus() & 2) != 0) // DSS_SLIDESHOW
            {
                show = Items(d.GetSlideshow());
                d.GetSlideshowOptions(out options, out tick);
            }
            return new DesktopBackground(images, position, (color & 0xFF) << 16 | color & 0xFF00 | color >> 16 & 0xFF)
            {
                Slideshow = show, SlideshowOptions = options, SlideshowTick = tick, Span = position == PositionSpan,
                Fit = position switch { 0 => WallpaperFit.Center, 1 => WallpaperFit.Tile, 2 => WallpaperFit.Stretch, 3 => WallpaperFit.Fit, _ => WallpaperFit.Fill },
                Managed = ManagedByWindows(),
            };
        }
        finally { Marshal.ReleaseComObject(d); }
    }

    public static void Set(IReadOnlyDictionary<string, string> files)
    {
        var d = Create();
        try
        {
            // Images déjà à la taille de l'écran : seuls « Étendre » et « Mosaïque » les découperaient autrement.
            if (d.GetPosition() != PositionFill) d.SetPosition(PositionFill);
            foreach (var (id, path) in Screens(d))
                if (files.TryGetValue(id, out var file)) d.SetWallpaper(path, file);
        }
        finally { Marshal.ReleaseComObject(d); }
    }

    public static void Restore(DesktopBackground original)
    {
        var d = Create();
        try
        {
            int c = original.Color;
            d.SetBackgroundColor((uint)((c & 0xFF) << 16 | c & 0xFF00 | c >> 16 & 0xFF));
            d.SetPosition(original.Position);
            var files = original.Images.Values.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (original.Slideshow.Length > 0 && original.Slideshow.All(Path.Exists))
            {
                d.SetSlideshow(Array(original.Slideshow));
                d.SetSlideshowOptions(original.SlideshowOptions, original.SlideshowTick);
            }
            else if (files.Count == 0) SystemParametersInfo(Win32.SPI_SETDESKWALLPAPER, 0, "", 3); // couleur unie
            else if (files.Count == 1) d.SetWallpaper(null, files[0]);
            else
                foreach (var (id, path) in Screens(d)) // un écran arrivé depuis reçoit la première image
                    d.SetWallpaper(path, original.Images.GetValueOrDefault(id) is { } f && File.Exists(f) ? f : files[0]);
        }
        finally { Marshal.ReleaseComObject(d); }
    }

    /// <summary>L'API ne vérifie pas ces stratégies : c'est à l'application de les respecter.</summary>
    public static bool Locked
    {
        get
        {
            const string policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\";
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                if (Value(root, policies + "ActiveDesktop", "NoChangingWallPaper") is int and not 0) return true;
                if (Value(root, policies + "System", "Wallpaper") is string { Length: > 0 }) return true;
            }
            return Value(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\PersonalizationCSP", "DesktopImagePath") is string { Length: > 0 };
        }
    }

    /// <summary>Windows à la une, ou une image propre à chaque bureau virtuel.</summary>
    private static bool ManagedByWindows()
    {
        if (Value(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\DesktopSpotlight\Settings", "EnabledState") is int and not 0) return true;
        const string desktops = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops";
        using var key = Registry.CurrentUser.OpenSubKey(desktops);
        return key is not null && key.GetSubKeyNames().Select(n => Value(key, n, "Wallpaper") as string).Where(w => !string.IsNullOrEmpty(w))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
    }

    private static object? Value(RegistryKey root, string path, string name)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue(name);
    }

    /// <summary>Écrans branchés : identifiant de SplitScreen et chemin attendu par l'API. Le rectangle départage deux écrans identiques.</summary>
    private static List<(string Id, string Path)> Screens(IDesktopWallpaper d)
    {
        var monitors = Monitors.Enumerate();
        var list = new List<(string, string)>();
        for (uint i = 0, n = d.GetMonitorDevicePathCount(); i < n; i++)
        {
            string? path = Try(() => d.GetMonitorDevicePathAt(i));
            if (string.IsNullOrEmpty(path) || Try(() => (RECT?)d.GetMonitorRECT(path)) is not { } r) continue; // écran débranché
            var m = monitors.FirstOrDefault(m => m.Bounds == r.ToRectI()) ?? monitors.FirstOrDefault(m => m.Id == MonitorIds.Normalize(path));
            if (m is not null && list.All(x => x.Item1 != m.Id)) list.Add((m.Id, path));
        }
        return list;
    }

    private static T? Try<T>(Func<T?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is COMException or ArgumentException or FileNotFoundException) { return default; }
    }

    // ── COM ──

    private static IDesktopWallpaper Create() =>
        (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), throwOnError: true)!)!;

    private static string[] Items(IShellItemArray array)
    {
        var list = new List<string>();
        for (uint i = 0, n = array.GetCount(); i < n; i++)
            if (Try(() => array.GetItemAt(i).GetDisplayName(0x80058000)) is { } path) list.Add(path); // SIGDN_FILESYSPATH
        return list.ToArray();
    }

    private static IShellItemArray Array(string[] paths)
    {
        var ids = paths.Select(p => ILCreateFromPath(p)).ToArray();
        try
        {
            SHCreateShellItemArrayFromIDLists((uint)ids.Length, ids, out var array);
            return array;
        }
        finally { foreach (var id in ids) ILFree(id); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint ILCreateFromPath(string path);
    [DllImport("shell32.dll")] private static extern void ILFree(nint idList);
    [DllImport("shell32.dll", PreserveSig = false)] private static extern void SHCreateShellItemArrayFromIDLists(uint count, nint[] idLists, out IShellItemArray array);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(int action, int param, string value, int flags);

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string file);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
        uint GetMonitorDevicePathCount();
        RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
        void SetSlideshow(IShellItemArray items);
        IShellItemArray GetSlideshow();
        void SetSlideshowOptions(int options, uint tick);
        void GetSlideshowOptions(out int options, out uint tick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string? monitor, int direction);
        int GetStatus();
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(); void GetPropertyStore(); void GetPropertyDescriptionList(); void GetAttributes(); // non utilisées
        uint GetCount();
        IShellItem GetItemAt(uint index);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(); void GetParent(); // non utilisées
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint form);
    }
}
