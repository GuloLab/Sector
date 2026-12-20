using SplitScreen.Core;
using SplitScreen.Engine;
using Tmds.DBus.Protocol;

namespace SplitScreen.Desktop.KWin;

/// <summary>
/// Raccourcis globaux de KDE (« kglobalaccel »). Demandés par l'application et non par le script : KDE mémorise les
/// touches d'un script et ignorerait ensuite celles choisies dans SplitScreen. Retirés à l'arrêt, ils ne laissent rien.
/// </summary>
internal sealed class GlobalShortcuts(DBusConnection bus, WaylandKeys keys)
{
    private const string Service = "org.kde.kglobalaccel", Name = "splitscreen";
    private readonly Dictionary<int, Hotkey> _registered = new();

    /// <summary>Raccourci enfoncé (hors du thread de l'interface).</summary>
    public event Action<int>? Pressed;

    public async Task StartAsync()
    {
        await bus.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Sender = Service, Interface = "org.kde.kglobalaccel.Component", Member = "globalShortcutPressed" },
            static (Message m, object? _) => { var r = m.GetBodyReader(); return (Component: r.ReadString(), Action: r.ReadString()); },
            (Notification<(string Component, string Action)> n) =>
            {
                if (n.HasValue && n.Value.Component == Name && int.TryParse(n.Value.Action, out int id)) Pressed?.Invoke(id);
            }, false, ObserverFlags.None, null);
        // Restes d'un arrêt brutal : KDE garderait ces touches pour lui.
        try
        {
            foreach (var old in await Component("shortcutNames", static (Message m, object? _) => m.GetBodyReader().ReadArrayOfString())) await Remove(old);
        }
        catch (DBusErrorReplyException) { } // composant inconnu : rien à nettoyer
    }

    private Task<T> Component<T>(string member, MessageValueReader<T> read)
    {
        var w = bus.GetMessageWriter();
        w.WriteMethodCallHeader(Service, "/component/" + Name, "org.kde.kglobalaccel.Component", member, null);
        return bus.CallMethodAsync(w.CreateMessage(), read, null);
    }

    private static void Header(ref MessageWriter w, string member, string signature) =>
        w.WriteMethodCallHeader(Service, "/kglobalaccel", "org.kde.KGlobalAccel", member, signature);

    private Task Remove(string action)
    {
        var w = bus.GetMessageWriter();
        Header(ref w, "unregister", "ss");
        w.WriteString(Name);
        w.WriteString(action);
        return bus.CallMethodAsync(w.CreateMessage());
    }

    private Task Declare(string[] action)
    {
        var w = bus.GetMessageWriter();
        Header(ref w, "doRegister", "as");
        w.WriteArray(action);
        return bus.CallMethodAsync(w.CreateMessage());
    }

    /// <summary>Faux si la combinaison appartient déjà à une autre application : KDE renvoie alors la touche 0.</summary>
    private Task<bool> Assign(string[] action, IReadOnlyList<int> keys)
    {
        var w = bus.GetMessageWriter();
        Header(ref w, "setShortcutKeys", "asa(ai)u");
        w.WriteArray(action);
        var list = w.WriteArrayStart(DBusType.Struct);
        foreach (int key in keys)
        {
            w.WriteStructureStart();
            w.WriteArray(new[] { key, 0, 0, 0 });
        }
        w.WriteArrayEnd(list);
        w.WriteUInt32(2 | 4); // actif ; la valeur donnée l'emporte sur celle que KDE a mémorisée
        return bus.CallMethodAsync(w.CreateMessage(), static (Message m, object? _) =>
        {
            var r = m.GetBodyReader();
            var end = r.ReadArrayStart(DBusType.Struct);
            if (!r.HasNext(end)) return false;
            r.AlignStruct();
            return r.ReadArrayOfInt32() is [not 0, ..];
        }, null);
    }

    private async Task<bool> Set(int id, Hotkey hotkey)
    {
        string name = id.ToString();
        // Nom lisible dans les réglages de KDE : la combinaison telle que SplitScreen l'affiche.
        string[] action = [Name, name, "SplitScreen", HotkeyLabels.Display(hotkey.ToString())];
        await Declare(action);
        if (await Assign(action, QtKeys(hotkey, keys.DigitSymbols))) return true;
        await Remove(name);
        return false;
    }

    /// <summary>Le moteur attend une réponse immédiate ; KDE répond en une milliseconde environ.</summary>
    private static bool Wait(Func<Task<bool>> call)
    {
        try { return Task.Run(call) is var t && t.Wait(1000) && t.Result; }
        catch (AggregateException ex) { Log.Error("Raccourci global KDE", ex.InnerException); return false; }
    }

    public bool Register(int id, Hotkey hotkey)
    {
        if (QtKeys(hotkey, keys.DigitSymbols).Count == 0 || !Wait(() => Set(id, hotkey))) return false;
        _registered[id] = hotkey;
        return true;
    }

    public void Unregister(int id)
    {
        if (_registered.Remove(id)) Wait(async () => { await Remove(id.ToString()); return true; });
    }

    /// <summary>Disposition du clavier changée.</summary>
    public void RegisterAgain()
    {
        foreach (var (id, hotkey) in _registered)
            if (!Wait(() => Set(id, hotkey))) Log.Warn($"Raccourci {HotkeyLabels.Display(hotkey.ToString())} perdu.");
    }

    /// <summary>
    /// Touches Qt d'un raccourci. Un chiffre en donne deux sur un clavier AZERTY, où KDE reçoit « & » et non « 1 ».
    /// </summary>
    private static IReadOnlyList<int> QtKeys(Hotkey hotkey, IReadOnlyDictionary<char, IReadOnlyList<int>> digits)
    {
        int Mod(KeyModifiers m, int qt) => hotkey.Modifiers.HasFlag(m) ? qt : 0;
        int mods = Mod(KeyModifiers.Shift, 0x02000000) | Mod(KeyModifiers.Control, 0x04000000) | Mod(KeyModifiers.Alt, 0x08000000) | Mod(KeyModifiers.Win, 0x10000000);
        int vk = hotkey.VirtualKey;
        int key = vk switch
        {
            >= 'A' and <= 'Z' or >= '0' and <= '9' or 0x20 => vk,
            >= 0x70 and <= 0x87 => 0x01000030 + vk - 0x70, // F1 à F24
            0x1B => 0x01000000, // Échap
            0x09 => 0x01000001, // Tab
            0x08 => 0x01000003, // Retour arrière
            0x0D => 0x01000004, // Entrée
            0x2D => 0x01000006, // Inser
            0x2E => 0x01000007, // Suppr
            0x24 => 0x01000010, // Origine
            0x23 => 0x01000011, // Fin
            >= 0x25 and <= 0x28 => 0x01000012 + vk - 0x25, // flèches
            0x21 => 0x01000016, // Page préc.
            0x22 => 0x01000017, // Page suiv.
            _ => 0,
        };
        if (key == 0) return [];
        return [mods | key, .. vk is >= '0' and <= '9' && digits.TryGetValue((char)vk, out var other) ? other.Select(k => mods | k) : []];
    }
}
