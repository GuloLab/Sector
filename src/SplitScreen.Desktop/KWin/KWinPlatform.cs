using System.Text.Json;
using Avalonia.Threading;
using SplitScreen.Core;
using SplitScreen.Engine;
using Tmds.DBus.Protocol;

namespace SplitScreen.Desktop.KWin;

/// <summary>
/// KDE Plasma 6 sous Wayland : le script splitscreen.qml, chargé ici et retiré à l'arrêt.
/// <para>Un script ne peut pas être appelé : il appelle « Next », et la réponse attend qu'un ordre existe.</para>
/// </summary>
internal sealed class KWinPlatform : ScriptPlatform
{
    private const string KWinService = "org.kde.KWin";
    /// <summary>D-Bus abandonne un appel sans réponse après 25 s.</summary>
    private const int IdleReplyMs = 20_000;

    private readonly WaylandKeys _keys = new();
    private readonly GlobalShortcuts _shortcuts;
    private readonly string _plugin = $"splitscreen-{Environment.ProcessId}";

    // File d'ordres, partagée avec le thread de D-Bus
    private readonly Lock _gate = new();
    private readonly List<object> _orders = [];
    private readonly Timer _idle;
    private MethodContext? _waiting;

    private KWinPlatform(DBusConnection bus) : base(bus)
    {
        _shortcuts = new GlobalShortcuts(bus, _keys);
        _shortcuts.Pressed += id => Send(new { op = "key", k = id });
        _keys.LayoutChanged += () => Dispatcher.UIThread.Post(_shortcuts.RegisterAgain);
        _idle = new Timer(_ => Answer(evenIfEmpty: true));
    }

    protected override string Compositor => "KWin";

    /// <summary>Charge le script et attend la première description du bureau.</summary>
    /// <exception cref="InvalidOperationException">KWin absent ou script refusé.</exception>
    public static async Task<KWinPlatform> ConnectAsync()
    {
        try
        {
            var bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("Bus D-Bus de session absent."));
            await bus.ConnectAsync();
            var p = new KWinPlatform(bus);
            bus.AddMethodHandler(p);
            await p._shortcuts.StartAsync();
            p.Peer = await p.NameOwner(KWinService); // s'il redémarre, Xwayland aussi : SplitScreen s'arrête avec lui
            await p.LoadScript();
            await p.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (!p._keys.HasKeyState) Log.Warn("KWin ne donne pas l'état des touches : le glisser vers une zone ne fonctionnera pas.");
            return p;
        }
        catch (Exception ex) // D-Bus, Wayland, délai : l'utilisateur est prévenu, sans détail
        {
            throw new InvalidOperationException("KWin : " + ex.Message, ex);
        }
    }

    /// <summary>
    /// Le script ne vit que dans la mémoire de KWin : son fichier, propre à ce lancement, est supprimé dès sa lecture. Rien ne
    /// reste installé, et une nouvelle version de SplitScreen apporte la sienne.
    /// </summary>
    private async Task LoadScript()
    {
        using var source = new StreamReader(typeof(KWinPlatform).Assembly.GetManifestResourceStream("splitscreen.qml")!);
        string text = (await source.ReadToEndAsync()).Replace("@SERVICE@", Bus.UniqueName).Replace("@PLUGIN@", _plugin);
        // Nom neuf à chaque fois : KWin garde en mémoire les fichiers QML déjà lus.
        string file = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!, $"{_plugin}-{Environment.TickCount64}.qml");
        await File.WriteAllTextAsync(file, text);
        try
        {
            int id = await Call(KWinService, "/Scripting", "org.kde.kwin.Scripting", "loadDeclarativeScript",
                static (Message m, object? _) => m.GetBodyReader().ReadInt32(), file, _plugin);
            if (id < 0) throw new InvalidOperationException("KWin a refusé le script.");
            await Call(KWinService, $"/Scripting/Script{id}", "org.kde.kwin.Script", "run", static (Message _, object? _) => true);
        }
        finally { File.Delete(file); }
        Log.Info("Script KWin chargé.");
    }

    protected override bool Handle(MethodContext context)
    {
        if (context.Request.MemberAsString != "Next") return false;
        context.DisposesAsynchronously = true;
        lock (_gate)
        {
            _waiting?.Dispose();
            _waiting = context;
        }
        _idle.Change(IdleReplyMs, Timeout.Infinite);
        Answer();
        return true;
    }

    protected override void Send(object order)
    {
        lock (_gate) _orders.Add(order);
        Answer();
    }

    /// <summary>Donne au script les ordres en attente, s'il les attend.</summary>
    private void Answer(bool evenIfEmpty = false)
    {
        lock (_gate)
        {
            if (_waiting is null || (_orders.Count == 0 && !evenIfEmpty)) return;
            using (_waiting)
            {
                using var w = _waiting.CreateReplyWriter("s");
                w.WriteString(_orders.Count == 0 ? "" : JsonSerializer.Serialize(_orders));
                _waiting.Reply(w.CreateMessage());
            }
            _waiting = null;
            _orders.Clear();
        }
    }

    // KWin garde l'état d'une fenêtre agrandie ou en plein écran même si on change sa taille.
    public override PlatformFeatures Features => PlatformFeatures.NativeMaximizeInZone | PlatformFeatures.MoveMaximized | PlatformFeatures.FullscreenInZone;
    public override bool IsModifierDown(KeyModifiers modifier) => _keys.IsDown(modifier);
    public override bool RegisterHotkey(int id, Hotkey hotkey) => _shortcuts.Register(id, hotkey);
    public override void UnregisterHotkey(int id) => _shortcuts.Unregister(id);

    protected override void Close()
    {
        _idle.Dispose();
        _keys.Dispose();
    }
}
