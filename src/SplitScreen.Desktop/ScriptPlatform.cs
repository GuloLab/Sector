using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media;
using Avalonia.Threading;
using SplitScreen.Core;
using SplitScreen.Desktop.UI;
using SplitScreen.Engine;
using Tmds.DBus.Protocol;

namespace SplitScreen.Desktop;

/// <summary>
/// Bureau Wayland piloté par un script logé dans le compositeur (KWin, GNOME Shell) : seul lui peut lire et placer les
/// fenêtres. Il exécute les ordres, décrit le bureau après chaque changement et dessine les superpositions. Les lectures
/// du moteur portent sur cette copie. Le transport des ordres revient à chaque bureau.
/// </summary>
internal abstract class ScriptPlatform : IDesktopPlatform, IPathMethodHandler
{
    // ── État reçu du script (noms courts : voir splitscreen.qml et extension.js) ──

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
        [property: JsonPropertyName("s")] ScreenState[]? Screens, [property: JsonPropertyName("k")] int Key, [property: JsonPropertyName("bye")] bool Bye,
        [property: JsonPropertyName("all")] bool All, [property: JsonPropertyName("km")] int Mods);

    private sealed class Win
    {
        public required string Id, Process;
        public required WindowState State;
        public required bool Own;
        public RectI Rect;
        public RectI? Normal;
    }

    protected readonly DBusConnection Bus;
    /// <summary>Seul programme autorisé à parler à SplitScreen : le compositeur.</summary>
    protected string? Peer;
    protected readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
    /// <summary>Modificateurs enfoncés, si le script les donne (GNOME).</summary>
    protected int Mods { get; private set; }

    protected ScriptPlatform(DBusConnection bus)
    {
        Bus = bus;
        _messageTimer = new UiTimer(1300, () =>
        {
            _messageTimer!.Stop();
            Send(new { op = "message", t = "", a = new[] { 0, 0, 0, 0 } });
        });
    }

    /// <summary>Nom du compositeur, pour le journal.</summary>
    protected abstract string Compositor { get; }

    /// <summary>Transmet un ordre au script, dans l'ordre d'arrivée.</summary>
    protected abstract void Send(object order);

    /// <summary>Appel du script autre que « State ». Faux s'il est inconnu.</summary>
    protected virtual bool Handle(MethodContext context) => false;

    /// <summary>Le script a été rechargé (GNOME, après le verrouillage de l'écran) : ce qu'il tenait est à redonner.</summary>
    protected virtual void Reloaded() { }

    protected Task<T> Call<T>(string service, string path, string iface, string member, MessageValueReader<T> read, params string[] args)
    {
        using var w = Bus.GetMessageWriter();
        w.WriteMethodCallHeader(service, path, iface, member, args.Length == 0 ? null : new string('s', args.Length));
        foreach (var a in args) w.WriteString(a);
        return Bus.CallMethodAsync(w.CreateMessage(), read, null);
    }

    protected Task<string> NameOwner(string name) => Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner",
        static (Message m, object? _) => m.GetBodyReader().ReadString(), name);

    /// <summary>Appel bloquant, borné à 1 s (enregistrement d'un raccourci).</summary>
    protected static bool Wait(Func<Task<bool>> call)
    {
        try { return Task.Run(call) is var t && t.Wait(1000) && t.Result; }
        catch (AggregateException) { return false; }
    }

    // ── Canal avec le script ──

    string IPathMethodHandler.Path => "/SplitScreen";
    bool IPathMethodHandler.HandlesChildPaths => false;

    ValueTask IPathMethodHandler.HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        // Seul le compositeur parle à SplitScreen : tout autre programme de la session est refusé.
        if (request.SenderAsString != Peer) { context.ReplyError("org.freedesktop.DBus.Error.AccessDenied", "Compositor only"); return default; }
        if (request.MemberAsString != "State")
        {
            if (!Handle(context)) context.ReplyUnknownMethodError();
            return default;
        }
        var state = JsonSerializer.Deserialize<DesktopState>(request.GetBodyReader().ReadString())!;
        if (!context.NoReplyExpected)
        {
            using var w = context.CreateReplyWriter(null);
            context.Reply(w.CreateMessage());
        }
        if (state.Bye) { _left.Set(); return default; }
        Dispatcher.UIThread.Post(() =>
        {
            try { Apply(state); }
            catch (Exception ex) { Log.Error($"État transmis par {Compositor}", ex); }
            if (state.All && Ready.Task.IsCompleted) Reloaded();
            Ready.TrySetResult();
        });
        return default;
    }

    private static RectI Box(int[] r) => RectI.FromXYWH(r[0], r[1], r[2], r[3]);
    private static int[] Box(RectI r) => [r.Left, r.Top, r.Width, r.Height];

    /// <summary>Met la copie à jour en entier, puis seulement prévient le moteur.</summary>
    private void Apply(DesktopState s)
    {
        foreach (var id in s.Gone)
            if (_ids.TryGetValue(id, out var h)) Forget(h);
        if (s.All) // liste complète : une fenêtre absente a disparu pendant que le script ne tournait pas
            foreach (var h in _wins.Where(p => !s.Windows.Any(w => w.Id == p.Value.Id)).Select(p => p.Key).ToList()) Forget(h);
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
        Mods = s.Mods;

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
            // Le compositeur compte déjà en unités logiques : 96 ppp, pour ne pas mettre la marge deux fois à l'échelle.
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

    public abstract PlatformFeatures Features { get; }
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
    public abstract bool IsModifierDown(KeyModifiers modifier);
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
    public RectI? VisibleRect(nint hwnd) => WindowRect(hwnd); // le cadre donné par le compositeur ne compte pas l'ombre
    public RectI? NormalRect(nint hwnd, MonitorInfo? primary) => _wins.GetValueOrDefault(hwnd)?.Normal;
    public Thickness DefaultMaxInset(nint hwnd, int dpi) => default;

    private MoveResult Tell(string op, nint hwnd, RectI rect = default)
    {
        if (_wins.GetValueOrDefault(hwnd) is not { } win) return MoveResult.Failed;
        Send(new { op, i = win.Id, r = Box(rect) });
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
        Send(new { op = "zones", s = screens, c = AccentColor });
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
        Send(new { op = "zones", s = Array.Empty<object>(), c = AccentColor });
    }

    public void ShowMessage(MonitorState monitor, string text)
    {
        _messageTimer.Stop();
        Send(new { op = "message", t = text, a = Box(monitor.Info.WorkArea) });
        _messageTimer.Start();
    }

    public void ShowStacks(IReadOnlyList<(MonitorState Monitor, int Zone, int Count)> stacks) => Send(new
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
    public abstract bool RegisterHotkey(int id, Hotkey hotkey);
    public abstract void UnregisterHotkey(int id);
    public bool AutoStart { get => DesktopServices.AutoStart; set => DesktopServices.AutoStart = value; }

    /// <summary>Les derniers ordres (fenêtres rendues à l'écran entier) sont exécutés avant que le script se retire.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Send(new { op = "bye" });
        if (!_left.Wait(1000)) Log.Warn($"Le script de {Compositor} n'a pas confirmé son arrêt.");
        Close();
        Bus.Dispose();
    }

    /// <summary>Libère ce qui est propre au bureau, avant la fermeture du bus.</summary>
    protected virtual void Close() { }
}
