using System.Diagnostics;
using System.Text.Json;
using SplitScreen.Core;
using SplitScreen.Desktop.UI;
using SplitScreen.Desktop.X11;
using SplitScreen.Engine;
using Tmds.DBus.Protocol;

namespace SplitScreen.Desktop.Gnome;

/// <summary>
/// GNOME sous Wayland : l'extension splitscreen@gulolab.fr, que SplitScreen installe avec l'accord de l'utilisateur.
/// Elle sert le programme qui tient le nom D-Bus <see cref="Name"/> : ordres par appel de son objet, état par appel en retour.
/// </summary>
internal sealed class GnomePlatform : ScriptPlatform
{
    public const string Uuid = "splitscreen@gulolab.fr";
    private const string ShellService = "org.gnome.Shell", Name = "fr.gulolab.SplitScreen", ObjectPath = "/fr/gulolab/SplitScreen";

    private readonly Dictionary<int, Hotkey> _hotkeys = new();

    private GnomePlatform(DBusConnection bus) : base(bus) { }

    protected override string Compositor => "GNOME Shell";

    private static string Resource(string name)
    {
        using var r = new StreamReader(typeof(GnomePlatform).Assembly.GetManifestResourceStream("gnome/" + name)!);
        return r.ReadToEnd();
    }

    /// <summary>Version de l'extension livrée avec cette version de SplitScreen.</summary>
    private static readonly string Version = JsonDocument.Parse(Resource("metadata.json")).RootElement.GetProperty("version-name").GetString()!;

    /// <summary>Vérifie l'extension, propose de l'installer ou de l'activer, puis attend la première description du bureau.</summary>
    /// <returns>Null si SplitScreen ne peut pas démarrer maintenant : l'utilisateur a été prévenu, ou a refusé.</returns>
    /// <exception cref="InvalidOperationException">D-Bus ou GNOME Shell injoignable.</exception>
    public static async Task<GnomePlatform?> ConnectAsync()
    {
        GnomePlatform p;
        try
        {
            var bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("Bus D-Bus de session absent."));
            await bus.ConnectAsync();
            p = new GnomePlatform(bus);
            p.Peer = await p.NameOwner(ShellService);
        }
        catch (Exception ex) { throw new InvalidOperationException("GNOME Shell : " + ex.Message, ex); }

        try
        {
            if (!await p.Prepare()) { p.Bus.Dispose(); return null; }
            p.Bus.AddMethodHandler(p);
            // L'extension suit ce nom : elle décrit le bureau dès qu'il est pris, et rend tout quand il disparaît.
            uint got = await p.Bus.CallMethodAsync(p.Message("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName", "su", Name, 4u), static (Message m, object? _) => m.GetBodyReader().ReadUInt32(), null); // 4 : ne pas attendre
            if (got != 1) throw new InvalidOperationException($"Nom {Name} déjà pris.");
            await p.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return p;
        }
        catch (Exception ex)
        {
            p.Bus.Dispose();
            throw new InvalidOperationException("Extension GNOME : " + ex.Message, ex);
        }
    }

    /// <summary>Appel D-Bus ; arguments string, int ou uint (MessageWriter est une structure : une lambda l'écrirait en copie).</summary>
    private MessageBuffer Message(string service, string path, string iface, string member, string? signature, params object[] args)
    {
        using var w = Bus.GetMessageWriter();
        w.WriteMethodCallHeader(service, path, iface, member, signature);
        foreach (var a in args)
            switch (a)
            {
                case string v: w.WriteString(v); break;
                case int v: w.WriteInt32(v); break;
                case uint v: w.WriteUInt32(v); break;
            }
        return w.CreateMessage();
    }

    // ── Installation ──

    /// <summary>Version de l'extension en marche, ou null.</summary>
    private async Task<string?> Running()
    {
        try { return await Call(Peer!, ObjectPath, Name, "Hello", static (Message m, object? _) => m.GetBodyReader().ReadString()); }
        catch (DBusErrorReplyException) { return null; }
    }

    /// <summary>Vrai si l'extension attendue tourne. Sinon, propose ce qui manque ; faux s'il faut attendre ou renoncer.</summary>
    private async Task<bool> Prepare()
    {
        string? running = await Running();
        if (running == Version) return true;
        var info = await Call(Peer!, "/org/gnome/Shell", "org.gnome.Shell.Extensions", "GetExtensionInfo",
            static (Message m, object? _) => m.GetBodyReader().ReadDictionaryOfStringToVariantValue(), Uuid);
        // 1 active, 2 désactivée, 3 en erreur, 4 version de GNOME non prévue, 6 jamais activée ; absente : rien
        int state = info.TryGetValue("state", out var s) ? (int)s.GetDouble() : 0;
        Log.Warn($"Extension GNOME : en marche {running ?? "non"}, état {state}, attendue {Version}.");

        // Ancienne version, jamais installée, ou en échec avec d'autres fichiers que les nôtres : prise en compte à la prochaine session
        if (running is not null || state == 0 || state is not (2 or 6) && !IsInstalled())
        {
            if (!await Ui.Confirm(null, running is null && state == 0
                ? L.T("Sous GNOME, SplitScreen a besoin de son extension GNOME Shell pour placer les fenêtres et dessiner les zones. L'installer maintenant ? Elle sera active à la prochaine ouverture de session.")
                : L.T("L'extension GNOME Shell de SplitScreen doit être mise à jour. Le faire maintenant ? Elle sera à jour à la prochaine ouverture de session."))) return false;
            Install();
            await Enable();
            await Ui.Info(null, "SplitScreen", L.T("C'est fait. Fermez votre session puis rouvrez-la, et relancez SplitScreen."));
            return false;
        }
        if (state is 2 or 6)
        {
            if (!await Ui.Confirm(null, L.T("L'extension GNOME Shell de SplitScreen est désactivée. L'activer maintenant ?"))) return false;
            Install(); // fichiers à jour avant que GNOME ne les lise
            await Enable();
            for (int i = 0; i < 30 && running != Version; i++)
            {
                await Task.Delay(100);
                running = await Running();
            }
            if (running == Version) return true;
        }
        if (info.TryGetValue("error", out var error)) Log.Warn("Extension GNOME : " + error.GetString());
        await Ui.Info(null, "SplitScreen", L.T("L'extension GNOME Shell de SplitScreen ne répond pas. Vérifiez qu'elle est activée dans l'application Extensions, puis relancez SplitScreen."));
        return false;
    }

    private static readonly string[] Files = ["extension.js", "metadata.json"];

    private static string Folder => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"),
        "gnome-shell", "extensions", Uuid);

    /// <summary>Vrai si les fichiers de l'utilisateur sont ceux livrés avec SplitScreen.</summary>
    private static bool IsInstalled() =>
        Files.All(name => Path.Combine(Folder, name) is var path && File.Exists(path) && File.ReadAllText(path) == Resource(name));

    /// <summary>Copie l'extension, telle que livrée avec SplitScreen, dans les extensions de l'utilisateur.</summary>
    private static void Install()
    {
        Directory.CreateDirectory(Folder);
        foreach (var name in Files) File.WriteAllText(Path.Combine(Folder, name), Resource(name));
        Log.Info($"Extension GNOME {Version} copiée dans {Folder}.");
    }

    /// <summary>GNOME n'active que les extensions qu'il connaît déjà ; une nouvelle s'inscrit dans ses réglages, lus à l'ouverture de session.</summary>
    private async Task Enable()
    {
        if (await Call(Peer!, "/org/gnome/Shell", "org.gnome.Shell.Extensions", "EnableExtension", static (Message m, object? _) => m.GetBodyReader().ReadBool(), Uuid))
            return;
        string list = await Gsettings("get", "org.gnome.shell", "enabled-extensions");
        if (list.Contains($"'{Uuid}'")) return;
        // Forme GVariant : « ['a@b', 'c@d'] », ou « @as [] » si vide
        var items = list.Replace("@as", "").Trim().Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append($"'{Uuid}'");
        await Gsettings("set", "org.gnome.shell", "enabled-extensions", $"[{string.Join(", ", items)}]");
    }

    private static async Task<string> Gsettings(params string[] args)
    {
        var start = new ProcessStartInfo("gsettings") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        string output = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new InvalidOperationException($"gsettings {args[0]} : code {p.ExitCode}");
        return output.Trim();
    }

    // ── Canal avec l'extension ──

    protected override void Send(object order)
    {
        var message = Message(Peer!, ObjectPath, Name, "Run", "s", JsonSerializer.Serialize(new[] { order }));
        Bus.CallMethodAsync(message).ContinueWith(t => Log.Warn("Ordre refusé par l'extension GNOME : " + t.Exception?.InnerException?.Message),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>L'extension, désactivée pendant le verrouillage de l'écran, a lâché les raccourcis.</summary>
    protected override void Reloaded()
    {
        Log.Info("Extension GNOME relancée.");
        foreach (var (id, hotkey) in _hotkeys) Grab(id, hotkey);
    }

    // Mutter garde l'état agrandi ou plein écran tant qu'on ne le quitte pas, et refuse alors de changer la taille.
    public override PlatformFeatures Features => PlatformFeatures.NativeMaximizeInZone;

    // Masques de Clutter : Maj, Ctrl, Alt (Mod1), Super (Mod4 ou Super)
    public override bool IsModifierDown(KeyModifiers modifier) => (Mods & modifier switch
    {
        KeyModifiers.Shift => 1, KeyModifiers.Control => 4, KeyModifiers.Alt => 8, KeyModifiers.Win => 64 | 1 << 26, _ => 0,
    }) != 0;

    private bool Grab(int id, Hotkey hotkey)
    {
        int keysym = X11Platform.Keysym(hotkey.VirtualKey);
        if (keysym == 0) return false;
        var m = hotkey.Modifiers;
        string mods = (m.HasFlag(KeyModifiers.Control) ? "<Control>" : "") + (m.HasFlag(KeyModifiers.Alt) ? "<Alt>" : "")
            + (m.HasFlag(KeyModifiers.Shift) ? "<Shift>" : "") + (m.HasFlag(KeyModifiers.Win) ? "<Super>" : "");
        return Wait(() => Bus.CallMethodAsync(Message(Peer!, ObjectPath, Name, "Grab", "isu", id, mods, (uint)keysym),
            static (Message r, object? _) => r.GetBodyReader().ReadBool(), null));
    }

    public override bool RegisterHotkey(int id, Hotkey hotkey)
    {
        if (!Grab(id, hotkey)) return false;
        _hotkeys[id] = hotkey;
        return true;
    }

    public override void UnregisterHotkey(int id)
    {
        if (_hotkeys.Remove(id)) Wait(async () => { await Bus.CallMethodAsync(Message(Peer!, ObjectPath, Name, "Ungrab", "i", id)); return true; });
    }
}
