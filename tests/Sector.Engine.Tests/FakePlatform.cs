using Sector.Core;

namespace Sector.Engine.Tests;

internal sealed class FakeWindow
{
    public required nint Handle;
    public string Process = "app.exe", ClassName = "App", Title = "Fenêtre";
    public RectI Rect, Normal;
    public bool Maximized, Minimized, Hidden, HasCaption = true;
    /// <summary>Taille minimale imposée par l'application.</summary>
    public (int W, int H) Min;
    /// <summary>L'application annule tout placement reçu à l'état agrandi (Chromium).</summary>
    public bool RefusesWhenMaximized;
    /// <summary>L'application annule tout placement, même forcé.</summary>
    public bool RefusesAlways;
    public bool Denied;
}

/// <summary>
/// Bureau en mémoire : un écran 1920×1080, barre des tâches de 40 px, marges invisibles comme sous Windows.
/// <para>Immédiat (<c>latency</c> = 0) : l'effet précède le retour de l'appel, l'événement suit.
/// Différé : l'effet arrive après <c>latency</c> ms, en deux temps (position, puis taille), comme un gestionnaire de
/// fenêtres X11 ou Wayland.</para>
/// Le temps n'avance que par <see cref="Advance"/>.
/// </summary>
internal sealed class FakePlatform(int latency) : IPlatform
{
    public static readonly RectI Bounds = new(0, 0, 1920, 1080), Work = new(0, 0, 1920, 1040);
    private static readonly Thickness Frame = new(7, 0, 7, 7), MaxInset = new(8, 8, 8, 8);

    private readonly List<(long Due, Action Run)> _queue = new();
    private readonly List<FakeTimer> _timers = new();
    private long _now;

    /// <summary>Ordre d'empilement : la première est au premier plan.</summary>
    public readonly List<FakeWindow> Windows = new();
    public readonly List<string> Messages = new();
    public readonly Dictionary<int, Hotkey> Hotkeys = new();
    public readonly HashSet<Hotkey> Taken = new();
    public KeyModifiers Keys;
    public (int X, int Y) Pointer;
    /// <summary>Ordres de placement reçus.</summary>
    public int Moves;

    public PlatformFeatures Features { get; set; } = PlatformFeatures.All;
    public int SettleDelayMs => latency == 0 ? 0 : 150;

    public event Action<WindowEvent, nint>? WindowChanged;
    public event Action? DisplayChanged;
    public event Action<int>? HotkeyPressed;
    public event Action<nint>? CaptionClicked;
    public event Action<string>? CaptionHideRequested { add { } remove { } }

    // ── Pilotage par les tests ──

    public FakeWindow Open(RectI rect, string process = "app.exe")
    {
        var w = new FakeWindow { Handle = 100 + Windows.Count, Process = process, Rect = rect, Normal = rect };
        Windows.Insert(0, w);
        Raise(WindowEvent.Shown, w);
        Raise(WindowEvent.Activated, w);
        return w;
    }

    public void Raise(WindowEvent ev, FakeWindow w) => WindowChanged?.Invoke(ev, w.Handle);
    public void ChangeDisplays() => DisplayChanged?.Invoke();
    public void Press(int id) => HotkeyPressed?.Invoke(id);
    public void ClickCaption() => CaptionClicked?.Invoke(CaptionTarget);

    /// <summary>L'utilisateur agrandit ou restaure : effet immédiat, sans passer par Sector.</summary>
    public void UserMaximize(FakeWindow w) { SetMaximized(w, true); Raise(WindowEvent.GeometryChanged, w); Advance(1000); }
    public void UserRestore(FakeWindow w) { SetMaximized(w, false); Raise(WindowEvent.GeometryChanged, w); Advance(1000); }

    public void UserDrag(FakeWindow w, int x, int y, KeyModifiers held = KeyModifiers.None, (int X, int Y)? via = null)
    {
        Raise(WindowEvent.MoveResizeStarted, w);
        foreach (var (px, py, keys) in new[] { (via?.X ?? x, via?.Y ?? y, held & ~KeyModifiers.Control), (via?.X ?? x, via?.Y ?? y, held), (x, y, held) })
        {
            Pointer = (px, py);
            Keys = keys;
            w.Rect = w.Normal = RectI.FromXYWH(px - 50, py - 10, w.Rect.Width, w.Rect.Height);
            Raise(WindowEvent.GeometryChanged, w);
            Advance(60);
        }
        Raise(WindowEvent.MoveResizeEnded, w);
        Keys = KeyModifiers.None;
        Advance(1000);
    }

    public void Advance(int ms)
    {
        for (long end = _now + ms; _now < end;)
        {
            _now = Math.Clamp(_queue.Select(q => q.Due).Concat(_timers.Select(t => t.Due)).DefaultIfEmpty(end).Min(), _now + 1, end); // droit à la prochaine échéance
            foreach (var item in _queue.Where(q => q.Due <= _now).ToList()) { _queue.Remove(item); item.Run(); }
            foreach (var t in _timers.Where(t => t.Due <= _now).ToList()) t.Fire();
        }
    }

    public RectI Visible(FakeWindow w) => w.HasCaption ? w.Rect.Inflate(Negative(w.Maximized ? MaxInset : Frame)) : w.Rect;
    private static Thickness Negative(Thickness t) => new(-t.Left, -t.Top, -t.Right, -t.Bottom);
    private FakeWindow? Get(nint h) => Windows.FirstOrDefault(w => w.Handle == h);

    private static void SetMaximized(FakeWindow w, bool on)
    {
        if (on == w.Maximized) return;
        if (on) w.Normal = w.Rect;
        w.Maximized = on;
        w.Rect = on ? Work.Inflate(MaxInset) : w.Normal;
    }

    /// <summary>Applique des étapes : toutes de suite, ou étalées après la latence. Un événement suit chaque étape.</summary>
    private void Effect(FakeWindow w, params Action[] steps)
    {
        if (latency == 0) foreach (var s in steps) s();
        for (int i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            _queue.Add((_now + (latency == 0 ? 1 : latency + i * 20), () =>
            {
                if (latency > 0) step();
                Raise(WindowEvent.GeometryChanged, w);
            }));
        }
    }

    private MoveResult Move(FakeWindow w, RectI r, bool restore)
    {
        Moves++;
        if (w.Denied) return MoveResult.AccessDenied;
        bool refused = w.RefusesAlways || (w.RefusesWhenMaximized && w.Maximized && !restore);
        if (refused) return MoveResult.Ok;
        int width = Math.Max(r.Width, w.Min.W), height = Math.Max(r.Height, w.Min.H);
        var steps = new List<Action>();
        if (restore && (w.Maximized || w.Minimized)) steps.Add(() => { w.Minimized = false; SetMaximized(w, false); });
        steps.Add(() => w.Rect = RectI.FromXYWH(r.Left, r.Top, w.Rect.Width, w.Rect.Height));
        steps.Add(() => { w.Rect = RectI.FromXYWH(r.Left, r.Top, width, height); if (!w.Maximized) w.Normal = w.Rect; });
        Effect(w, steps.ToArray());
        return MoveResult.Ok;
    }

    // ── IPlatform ──

    public void Start() { }
    public List<MonitorInfo> Displays = [new MonitorInfo(1, "ECRAN", "ECRAN", Bounds, Work, 96, true) { Number = 1 }];
    public IReadOnlyList<MonitorInfo> Monitors() => Displays.ToList();

    // Fond d'écran : « composer » écrit un fichier vide.
    public event Action? BackgroundChanged;
    public bool BackgroundLocked { get; set; }
    public DesktopBackground Background = new(new() { ["ECRAN"] = @"C:\origine.jpg" });
    public readonly List<IReadOnlyList<WallpaperPlan>> Composed = new();
    public DesktopBackground? Restored;
    public int BackgroundReads;
    public string? ComposeFailure;
    public readonly HashSet<string> Damaged = new();
    public Func<string, (int, int)?> Sizes = _ => (100, 50);
    public (int Width, int Height)? ImageSize(string file) => Sizes(file);
    public SystemConditions Conditions { get; private set; }
    public event Action? ConditionsChanged;
    public void SetConditions(SystemConditions c) { Conditions = c; ConditionsChanged?.Invoke(); }
    public bool Fullscreen;
    public DateTimeOffset Clock => new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero).AddMilliseconds(_now);
    /// <summary>Minuteurs armés.</summary>
    public int Timers => _timers.Count(t => t.Due != long.MaxValue);
    public void ChangeBackground(string file) { foreach (var id in Background.Images.Keys.ToList()) Background.Images[id] = file; BackgroundChanged?.Invoke(); }
    /// <summary>Comme Windows : juste après un rétablissement, le fond lu est encore l'ancien.</summary>
    public bool SlowBackground;
    private DesktopBackground? _stale;
    public DesktopBackground ReadBackground() { BackgroundReads++; var b = _stale ?? Background; return b with { Images = new(b.Images) }; }
    public IReadOnlyDictionary<string, ComposeFailure> ComposeBackground(IReadOnlyList<(WallpaperPlan Plan, string File)> work, CancellationToken stop)
    {
        if (ComposeFailure is { } reason) return work.ToDictionary(w => w.Plan.MonitorId, _ => new ComposeFailure("", reason));
        if (work.Count > 0) Composed.Add(work.Select(w => w.Plan).ToList());
        foreach (var (_, file) in work) File.WriteAllText(file, "");
        return work.Where(w => w.Plan.Cells.Any(c => Damaged.Contains(c.File))).ToDictionary(w => w.Plan.MonitorId, w => new ComposeFailure(w.Plan.Cells.First(c => Damaged.Contains(c.File)).File, "abîmée"));
    }
    public void SetBackground(IReadOnlyDictionary<string, string> files) { foreach (var (id, f) in files) Background.Images[id] = f; BackgroundChanged?.Invoke(); }
    public void RestoreBackground(DesktopBackground original) { Restored = original; if (SlowBackground) _stale = Background; Background = original with { Images = new(original.Images) }; }
    public nint MonitorFromWindow(nint hwnd) => 1;
    public nint MonitorFromCursor() => 1;
    public (int X, int Y) Cursor() => Pointer;
    public bool IsModifierDown(KeyModifiers modifier) => Keys.HasFlag(modifier);
    public bool ExclusiveFullscreenRunning() => Fullscreen;

    /// <summary>Comme Windows pendant un changement de fenêtre active : aucune n'est encore annoncée.</summary>
    public bool NoForeground;
    public nint Foreground() => NoForeground ? 0 : Windows.FirstOrDefault()?.Handle ?? 0;
    public IReadOnlyList<nint> WindowsZOrder() => Windows.Select(w => w.Handle).ToList();
    public WindowFacts Facts(nint hwnd) => Get(hwnd) is { } w
        ? new(w.ClassName, w.Title, w.Process, true, w.HasCaption, true, !w.Hidden, false)
        : new("", "", "", false, false, false, false, false);
    public bool Exists(nint hwnd) => Get(hwnd) is not null;
    public bool IsVisible(nint hwnd) => Get(hwnd) is { Hidden: false };
    public bool IsMinimized(nint hwnd) => Get(hwnd)?.Minimized == true;
    public bool IsMaximized(nint hwnd) => Get(hwnd)?.Maximized == true;
    public bool IsHung(nint hwnd) => false;
    public RectI? WindowRect(nint hwnd) => Get(hwnd)?.Rect;
    public RectI? VisibleRect(nint hwnd) => Get(hwnd) is { } w ? Visible(w) : null;
    public RectI? NormalRect(nint hwnd, MonitorInfo? primary) => Get(hwnd)?.Normal;
    public Thickness DefaultMaxInset(nint hwnd, int dpi) => MaxInset;

    public MoveResult SetRect(nint hwnd, RectI rect, bool force = false) => Get(hwnd) is { } w ? Move(w, rect, restore: false) : MoveResult.Failed;
    public MoveResult PlaceVisible(nint hwnd, RectI visible) =>
        Get(hwnd) is { } w ? Move(w, w.HasCaption ? visible.Inflate(Frame) : visible, restore: true) : MoveResult.Failed;
    public void Maximize(nint hwnd) { if (Get(hwnd) is { } w) Effect(w, () => SetMaximized(w, true)); }
    public void Restore(nint hwnd) { if (Get(hwnd) is { } w) Effect(w, () => SetMaximized(w, false)); }
    public void Unminimize(nint hwnd) { if (Get(hwnd) is { } w) Effect(w, () => w.Minimized = false); }
    public void Activate(nint hwnd) { if (Get(hwnd) is { } w) { Windows.Remove(w); Windows.Insert(0, w); Raise(WindowEvent.Activated, w); } }
    public void SetSeamless(nint hwnd, bool on) { }

    public bool ZonesVisible { get; private set; }
    public void ShowZones(IReadOnlyList<MonitorState> monitors, string? highlightMonitor, IReadOnlyList<int> highlight) => ZonesVisible = true;
    public void FlashZones(IReadOnlyList<MonitorState> monitors, int durationMs, string? caption = null) { }
    public void HideZones() => ZonesVisible = false;
    public void ShowMessage(MonitorState monitor, string text) => Messages.Add(text);
    public IReadOnlyList<(MonitorState Monitor, int Zone, int Count)> Stacks = [];
    public void ShowStacks(IReadOnlyList<(MonitorState Monitor, int Zone, int Count)> stacks) => Stacks = stacks;
    public nint CaptionTarget { get; private set; }
    public RectI CaptionButtonRect(nint hwnd, WindowFacts facts, RectI visible, int dpi) => visible;
    public void ShowCaptionButton(nint hwnd, string process, RectI rect, CaptionAction action) => CaptionTarget = hwnd;
    public void HideCaptionButton() => CaptionTarget = 0;

    public IEngineTimer CreateTimer(int intervalMs, Action tick) { var t = new FakeTimer(this, intervalMs, tick); _timers.Add(t); return t; }
    public bool RegisterHotkey(int id, Hotkey hotkey) => !Taken.Contains(hotkey) && Hotkeys.TryAdd(id, hotkey);
    public void UnregisterHotkey(int id) => Hotkeys.Remove(id);
    public bool AutoStart { get; set; }
    public void Dispose() { }

    private sealed class FakeTimer(FakePlatform owner, int interval, Action tick) : IEngineTimer
    {
        public long Due { get; private set; } = long.MaxValue;
        public void Start() { if (Due == long.MaxValue) Due = owner._now + interval; }
        public void Stop() => Due = long.MaxValue;
        public void Fire() { Due = owner._now + interval; tick(); }
        public void Dispose() { Stop(); owner._timers.Remove(this); }
    }
}
