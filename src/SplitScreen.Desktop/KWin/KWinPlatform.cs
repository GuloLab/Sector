using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media;
using Avalonia.Threading;
using SplitScreen.Core;
using SplitScreen.Desktop.UI;
using SplitScreen.Engine;
using Tmds.DBus.Protocol;

namespace SplitScreen.Desktop.KWin;

/// <summary>
/// KDE Plasma 6 sous Wayland. Seul KWin peut lire et placer les fenêtres : un script (splitscreen.qml), chargé ici et
/// retiré à l'arrêt, exécute les ordres et décrit le bureau après chaque changement. Les lectures du moteur portent
/// sur cette copie.
/// <para>Un script ne peut pas être appelé : il appelle « Next », et la réponse attend qu'un ordre existe.</para>
/// </summary>
internal sealed class KWinPlatform : IDesktopPlatform, IPathMethodHandler
{
    // ── État reçu du script (noms courts : voir splitscreen.qml) ──

    private sealed record WindowState(
        [property: JsonPropertyName("i")] string Id, [property: JsonPropertyName("r")] int[] Rect,
        [property: JsonPropertyName("c")] string Class, [property: JsonPropertyName("n")] string Name, [property: JsonPropertyName("t")] string? Title,
        [property: JsonPropertyName("p")] int Pid, [property: JsonPropertyName("max")] bool Maximized, [property: JsonPropertyName("min")] bool Minimized,
        [property: JsonPropertyName("full")] bool Fullscreen, [property: JsonPropertyName("hung")] bool Hung, [property: JsonPropertyName("app")] bool App,
        [property: JsonPropertyName("grow")] bool Maximizable, [property: JsonPropertyName("here")] bool Here);

    private sealed record ScreenState(
        [property: JsonPropertyName("n")] string Name, [property: JsonPropertyName("m")] string? Model, [property: JsonPropertyName("r")] int[] Rect,
        [property: JsonPropertyName("a")] int[] Area, [property: JsonPropertyName("p")] int Order);

    private sealed record DesktopState(
        [property: JsonPropertyName("w")] WindowState[] Windows, [property: JsonPropertyName("d")] string[] Gone, [property: JsonPropertyName("a")] string Active,
        [property: JsonPropertyName("m")] string Moving, [property: JsonPropertyName("c")] int[] Cursor, [property: JsonPropertyName("o")] string[] Order,
        [property: JsonPropertyName("s")] ScreenState[]? Screens, [property: JsonPropertyName("k")] int Key, [property: JsonPropertyName("bye")] bool Bye);

    private sealed class Win
    {
        public required string Id, Process;
        public required WindowState State;
        public required bool Own;
        public RectI Rect;
        public RectI? Normal;
    }

    private const string KWinService = "org.kde.KWin";
    /// <summary>D-Bus abandonne un appel sans réponse après 25 s.</summary>
    private const int IdleReplyMs = 20_000;

    private readonly DBusConnection _bus;
    private readonly WaylandKeys _keys = new();
    private readonly GlobalShortcuts _shortcuts;
    private readonly string _plugin = $"splitscreen-{Environment.ProcessId}";
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _left = new();

    // Copie du bureau, tenue par le thread de l'interface
    private readonly Dictionary<string, nint> _ids = new();
    private readonly Dictionary<nint, Win> _wins = new();
    private IReadOnlyList<nint> _order = [];
    private IReadOnlyList<MonitorInfo> _monitors = [];
    private readonly Dictionary<string, nint> _monitorIds = new();
    private nint _active, _moving, _lastId;
    private (int X, int Y) _cursor;
    private bool _started, _disposed;

    // File d'ordres, partagée avec le thread de D-Bus
    private readonly Lock _gate = new();
    private readonly List<object> _orders = [];
    private readonly Timer _idle;
    private MethodContext? _waiting;
    private string? _kwin; // s'il redémarre, Xwayland aussi : SplitScreen s'arrête avec lui

    private KWinPlatform(DBusConnection bus)
    {
        _bus = bus;
        _shortcuts = new GlobalShortcuts(bus, _keys);
        _shortcuts.Pressed += id => Order(new { op = "key", k = id });
        _keys.LayoutChanged += () => Dispatcher.UIThread.Post(_shortcuts.RegisterAgain);
        _idle = new Timer(_ => Answer(evenIfEmpty: true));
        _messageTimer = new UiTimer(1300, () =>
        {
            _messageTimer!.Stop();
            Order(new { op = "message", t = "", a = new[] { 0, 0, 0, 0 } });
        });
    }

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
            p._kwin = await p.Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner",
                static (Message m, object? _) => m.GetBodyReader().ReadString(), KWinService);
            await p.LoadScript();
            await p._ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (!p._keys.HasKeyState) Log.Warn("KWin ne donne pas l'état des touches : le glisser vers une zone ne fonctionnera pas.");
            return p;
        }
        catch (Exception ex) // D-Bus, Wayland, délai : l'utilisateur est prévenu, sans détail
        {
            throw new InvalidOperationException("KWin : " + ex.Message, ex);
        }
    }

    // ── KWin ──

    private Task<T> Call<T>(string service, string path, string iface, string member, MessageValueReader<T> read, params string[] args)
    {
        using var w = _bus.GetMessageWriter();
        w.WriteMethodCallHeader(service, path, iface, member, args.Length == 0 ? null : new string('s', args.Length));
        foreach (var a in args) w.WriteString(a);
        return _bus.CallMethodAsync(w.CreateMessage(), read, null);
    }

    /// <summary>
    /// Le script ne vit que dans la mémoire de KWin : son fichier, propre à ce lancement, est supprimé dès sa lecture. Rien ne
    /// reste installé, et une nouvelle version de SplitScreen apporte la sienne.
    /// </summary>
    private async Task LoadScript()
    {
        using var source = new StreamReader(typeof(KWinPlatform).Assembly.GetManifestResourceStream("splitscreen.qml")!);
        string text = (await source.ReadToEndAsync()).Replace("@SERVICE@", _bus.UniqueName).Replace("@PLUGIN@", _plugin);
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

    // ── Canal avec le script ──

    string IPathMethodHandler.Path => "/KWin";
    bool IPathMethodHandler.HandlesChildPaths => false;

    ValueTask IPathMethodHandler.HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        // Seul KWin parle à SplitScreen : tout autre programme de la session est refusé.
        if (request.SenderAsString != _kwin) { context.ReplyError("org.freedesktop.DBus.Error.AccessDenied", "KWin only"); return default; }
        switch (request.MemberAsString)
        {
            case "Next":
                context.DisposesAsynchronously = true;
                lock (_gate)
                {
                    _waiting?.Dispose();
                    _waiting = context;
                }
                _idle.Change(IdleReplyMs, Timeout.Infinite);
                Answer();
                break;
            case "State":
                var state = JsonSerializer.Deserialize<DesktopState>(request.GetBodyReader().ReadString())!;
                if (!context.NoReplyExpected)
                {
                    using var w = context.CreateReplyWriter(null);
                    context.Reply(w.CreateMessage());
                }
                if (state.Bye) { _left.Set(); break; }
                Dispatcher.UIThread.Post(() =>
                {
                    try { Apply(state); }
                    catch (Exception ex) { Log.Error("État transmis par KWin", ex); }
                    _ready.TrySetResult();
                });
                break;
            default: context.ReplyUnknownMethodError(); break;
        }
        return default;
    }

    private void Order(object order)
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

    private static RectI Box(int[] r) => RectI.FromXYWH(r[0], r[1], r[2], r[3]);
    private static int[] Box(RectI r) => [r.Left, r.Top, r.Width, r.Height];

    /// <summary>Met la copie à jour en entier, puis seulement prévient le moteur.</summary>
    private void Apply(DesktopState s)
    {
        foreach (var id in s.Gone)
            if (_ids.TryGetValue(id, out var h)) Forget(h);
        var events = new List<(WindowEvent Event, nint Window)>();
        foreach (var w in s.Windows)
        {
            var rect = Box(w.Rect);
            if (!_ids.TryGetValue(w.Id, out var h))
            {
                _ids[w.Id] = h = ++_lastId;
                _wins[h] = new Win { Id = w.Id, State = w, Rect = rect, Own = w.Pid == Environment.ProcessId, Process = DesktopServices.ProcessName(w.Pid) ?? w.Name };
                events.Add((WindowEvent.Shown, h));
            }
            var win = _wins[h];
            var old = win.State;
            if (old.Minimized && !w.Minimized) events.Add((WindowEvent.Unminimized, h));
            else if (rect != win.Rect || old.Maximized != w.Maximized || old.Fullscreen != w.Fullscreen) events.Add((WindowEvent.GeometryChanged, h));
            (win.State, win.Rect) = (w, rect);
            if (w is { Maximized: false, Minimized: false, Fullscreen: false }) win.Normal = rect;
        }
        _order = [.. s.Order.Reverse().Select(id => _ids.GetValueOrDefault(id)).Where(h => h != 0)];
        _cursor = (s.Cursor[0], s.Cursor[1]);

        var active = _ids.GetValueOrDefault(s.Active);
        if (active != _active && active != 0)
        {
            if (!_wins[active].Own) LastActive = active;
            events.Add((WindowEvent.Activated, active));
        }
        _active = active;

        var moving = _ids.GetValueOrDefault(s.Moving);
        if (moving != _moving)
        {
            if (moving != 0) events.Insert(0, (WindowEvent.MoveResizeStarted, moving));
            if (_moving != 0) events.Add((WindowEvent.MoveResizeEnded, _moving));
            _moving = moving;
        }

        if (s.Screens is not null && Update(s.Screens) && _started) DisplayChanged?.Invoke();
        foreach (var (e, h) in events)
            if (_started && _wins.TryGetValue(h, out var win) && !win.Own) WindowChanged?.Invoke(e, h);
        if (s.Key != 0) HotkeyPressed?.Invoke(s.Key);
    }

    private bool Update(ScreenState[] screens)
    {
        var now = screens.Select(s =>
        {
            string id = string.IsNullOrEmpty(s.Model) ? s.Name : $"{s.Model}#{s.Name}";
            if (!_monitorIds.TryGetValue(id, out var handle)) _monitorIds[id] = handle = _monitorIds.Count + 1;
            // KWin compte déjà en unités logiques : 96 ppp, pour ne pas mettre la marge deux fois à l'échelle.
            return new MonitorInfo(handle, id, s.Name, Box(s.Rect), Box(s.Area), 96, s.Order == 0);
        }).OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top)
          .Select((m, i) => m with { Number = i + 1, IsPrimary = i == 0 }).ToList();
        if (now.SequenceEqual(_monitors)) return false;
        _monitors = now;
        return true;
    }

    private void Forget(nint h)
    {
        if (!_wins.Remove(h, out var win)) return;
        _ids.Remove(win.Id);
        if (_active == h) _active = 0;
        if (LastActive == h) LastActive = 0;
        if (_moving == h) _moving = 0;
        if (!win.Own && _started) WindowChanged?.Invoke(WindowEvent.Destroyed, h);
    }

    // ── IPlatform ──

    // KWin garde l'état d'une fenêtre agrandie ou en plein écran même si on change sa taille.
    public PlatformFeatures Features => PlatformFeatures.NativeMaximizeInZone | PlatformFeatures.MoveMaximized | PlatformFeatures.FullscreenInZone;
    public int SettleDelayMs => 150; // une fenêtre Wayland ne change de taille qu'une fois redessinée par son application

    public event Action<WindowEvent, nint>? WindowChanged;
    public event Action? DisplayChanged;
    public event Action<int>? HotkeyPressed;
    public event Action<nint>? CaptionClicked { add { } remove { } }
    public event Action<string>? CaptionHideRequested { add { } remove { } }

    public nint LastActive { get; private set; }

    public void Start() => _started = true;

    public IReadOnlyList<MonitorInfo> Monitors() => _monitors;

    public nint MonitorFromWindow(nint hwnd)
    {
        if (WindowRect(hwnd) is not { } r) return 0;
        var best = _monitors.MaxBy(m => m.Bounds.Intersect(r).Area);
        return best is not null && best.Bounds.Intersects(r) ? best.Handle : Nearest((int)r.CenterX, (int)r.CenterY);
    }

    public nint MonitorFromCursor() => Nearest(_cursor.X, _cursor.Y);

    private nint Nearest(int x, int y) => _monitors.MinBy(m =>
    {
        double dx = x - Math.Clamp(x, m.Bounds.Left, m.Bounds.Right - 1), dy = y - Math.Clamp(y, m.Bounds.Top, m.Bounds.Bottom - 1);
        return dx * dx + dy * dy;
    })?.Handle ?? 0;

    // Position au dernier changement du bureau (un glisser en est un, à chaque pas) : la suivre sans cesse réveillerait SplitScreen.
    public (int X, int Y) Cursor() => _cursor;
    public bool IsModifierDown(KeyModifiers modifier) => _keys.IsDown(modifier);
    public bool ExclusiveFullscreenRunning() => false;

    public nint Foreground() => _active;
    public IReadOnlyList<nint> WindowsZOrder() => _order;

    public WindowFacts Facts(nint hwnd) => _wins.GetValueOrDefault(hwnd) is { State: var s } win
        ? new(s.Class, s.Title ?? "", win.Process, IsAppWindow: s.App, HasCaption: !s.Fullscreen, CanMaximize: s.Maximizable, IsVisible: s.Here, IsOwnProcess: win.Own)
        : new("", "", "", false, false, false, false, false);

    private WindowState? State(nint hwnd) => _wins.GetValueOrDefault(hwnd)?.State;
    public bool Exists(nint hwnd) => _wins.ContainsKey(hwnd);
    public bool IsVisible(nint hwnd) => State(hwnd)?.Here == true;
    public bool IsMinimized(nint hwnd) => State(hwnd)?.Minimized == true;
    public bool IsMaximized(nint hwnd) => State(hwnd)?.Maximized == true;
    public bool IsHung(nint hwnd) => State(hwnd)?.Hung == true;
    public RectI? WindowRect(nint hwnd) => _wins.GetValueOrDefault(hwnd)?.Rect;
    public RectI? VisibleRect(nint hwnd) => WindowRect(hwnd); // KWin ne compte pas l'ombre
    public RectI? NormalRect(nint hwnd, MonitorInfo? primary) => _wins.GetValueOrDefault(hwnd)?.Normal;
    public Thickness DefaultMaxInset(nint hwnd, int dpi) => default;

    private MoveResult Tell(string op, nint hwnd, RectI rect = default)
    {
        if (_wins.GetValueOrDefault(hwnd) is not { } win) return MoveResult.Failed;
        Order(new { op, i = win.Id, r = Box(rect) });
        return MoveResult.Ok;
    }

    public MoveResult SetRect(nint hwnd, RectI rect, bool force = false) => Tell("rect", hwnd, rect);
    public MoveResult PlaceVisible(nint hwnd, RectI visible) => Tell("place", hwnd, visible);
    public void Maximize(nint hwnd) => Tell("maximize", hwnd);
    public void Restore(nint hwnd) => Tell("restore", hwnd);
    public void Unminimize(nint hwnd) => Tell("unminimize", hwnd);
    public void Activate(nint hwnd) => Tell("activate", hwnd);
    public void SetSeamless(nint hwnd, bool on) { }

    // ── Superpositions, dessinées par le script ──

    private readonly UiTimer _messageTimer;
    private UiTimer? _zonesTimer;
    private string _zones = "";

    private static string AccentColor => ((ISolidColorBrush)Ui.Accent).Color is var c ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : "";

    public bool ZonesVisible => _zones.Length > 0;

    private void Draw(IReadOnlyList<MonitorState> monitors, string? highlightMonitor, IReadOnlyList<int> highlight, string? caption)
    {
        _zonesTimer?.Stop();
        var drop = L.T("Relâcher pour placer ici");
        var screens = monitors.Select(m =>
        {
            IReadOnlyList<int> on = m.Id == highlightMonitor ? highlight : [];
            return new
            {
                r = Box(m.Info.Bounds),
                t = caption ?? (highlightMonitor is null ? m.Layout.Name : ""),
                z = m.Zones.Select((z, i) => new { r = Box(z), n = (i + 1).ToString(), on = on.Contains(i), t = on.Count > 0 && on[0] == i ? drop : "" }),
            };
        }).ToList();
        string now = JsonSerializer.Serialize(screens);
        if (now == _zones) return; // appelé toutes les 30 ms pendant un glisser
        _zones = now;
        Order(new { op = "zones", s = screens, c = AccentColor });
    }

    public void ShowZones(IReadOnlyList<MonitorState> monitors, string? highlightMonitor, IReadOnlyList<int> highlight) =>
        Draw(monitors, highlightMonitor, highlight, null);

    public void FlashZones(IReadOnlyList<MonitorState> monitors, int durationMs, string? caption = null)
    {
        Draw(monitors, null, [], caption);
        _zonesTimer = new UiTimer(durationMs, HideZones);
        _zonesTimer.Start();
    }

    public void HideZones()
    {
        _zonesTimer?.Stop();
        if (_zones.Length == 0) return;
        _zones = "";
        Order(new { op = "zones", s = Array.Empty<object>(), c = AccentColor });
    }

    public void ShowMessage(MonitorState monitor, string text)
    {
        _messageTimer.Stop();
        Order(new { op = "message", t = text, a = Box(monitor.Info.WorkArea) });
        _messageTimer.Start();
    }

    public void ShowStacks(IReadOnlyList<(MonitorState Monitor, int Zone, int Count)> stacks) => Order(new
    {
        op = "stacks", c = AccentColor,
        s = stacks.Select(s => new { x = (int)s.Monitor.Zones[s.Zone].CenterX, y = s.Monitor.Zones[s.Zone].Top, n = s.Count }).ToList(),
    });

    public nint CaptionTarget => 0;
    public RectI CaptionButtonRect(nint hwnd, WindowFacts facts, RectI visible, int dpi) => default;
    public void ShowCaptionButton(nint hwnd, string process, RectI rect, CaptionAction action) { }
    public void HideCaptionButton() { }

    // ── Services ──

    public IEngineTimer CreateTimer(int intervalMs, Action tick) => new UiTimer(intervalMs, tick);
    public bool RegisterHotkey(int id, Hotkey hotkey) => _shortcuts.Register(id, hotkey);
    public void UnregisterHotkey(int id) => _shortcuts.Unregister(id);
    public bool AutoStart { get => DesktopServices.AutoStart; set => DesktopServices.AutoStart = value; }

    /// <summary>Les derniers ordres (fenêtres rendues à l'écran entier) sont exécutés avant que le script se retire.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Order(new { op = "bye" });
        if (!_left.Wait(1000)) Log.Warn("Le script KWin n'a pas confirmé son arrêt.");
        _idle.Dispose();
        _keys.Dispose();
        _bus.Dispose();
    }
}
