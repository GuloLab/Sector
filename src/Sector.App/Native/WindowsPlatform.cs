using Sector.App.UI;
using Sector.Core;
using Sector.Engine;
using FormsTimer = System.Windows.Forms.Timer;

namespace Sector.App.Native;

/// <summary>Windows vu par le moteur : Win32 pour les fenêtres, WinForms pour les superpositions et les minuteurs.</summary>
internal sealed class WindowsPlatform : IPlatform
{
    private readonly MessageWindow _messages;
    private readonly OverlayManager _overlay = new();
    private readonly Osd _osd = new();
    private readonly StackBadges _badges = new();
    private readonly CaptionButtonOverlay _caption = new();
    private readonly List<nint> _hooks = new();
    private readonly Win32.WinEventProc _proc; // conservé : le délégué ne doit pas être collecté

    public WindowsPlatform(MessageWindow messages)
    {
        _messages = messages;
        _proc = OnWinEvent;
    }

    public PlatformFeatures Features => PlatformFeatures.All;
    public int SettleDelayMs => 0; // SetWindowPos est synchrone

    // ── Événements ──

    public event Action<WindowEvent, nint>? WindowChanged;
    public event Action? DisplayChanged { add => _messages.DisplayChanged += value; remove => _messages.DisplayChanged -= value; }
    public event Action<int>? HotkeyPressed { add => _messages.Hotkey += value; remove => _messages.Hotkey -= value; }
    public event Action<nint>? CaptionClicked { add => _caption.Clicked += value; remove => _caption.Clicked -= value; }
    public event Action<string>? CaptionHideRequested { add => _caption.HideRequested += value; remove => _caption.HideRequested -= value; }

    public void Start()
    {
        // Nos propres fenêtres comprises : le bouton de légende doit quitter la fenêtre qu'elles remplacent au premier plan.
        Hook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, Win32.WINEVENT_OUTOFCONTEXT);
        Hook(Win32.EVENT_SYSTEM_MOVESIZESTART, Win32.EVENT_SYSTEM_MOVESIZEEND);
        Hook(Win32.EVENT_SYSTEM_MINIMIZESTART, Win32.EVENT_SYSTEM_MINIMIZEEND);
        Hook(Win32.EVENT_OBJECT_DESTROY, Win32.EVENT_OBJECT_HIDE);
        Hook(Win32.EVENT_OBJECT_CLOAKED, Win32.EVENT_OBJECT_CLOAKED);
        Hook(Win32.EVENT_OBJECT_LOCATIONCHANGE, Win32.EVENT_OBJECT_LOCATIONCHANGE);
        if (_hooks.Any(h => h == 0)) Log.Error("SetWinEventHook a échoué pour au moins un crochet.");
    }

    private void Hook(uint min, uint max, uint flags = Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS) =>
        _hooks.Add(Win32.SetWinEventHook(min, max, 0, _proc, 0, 0, flags));

    private void OnWinEvent(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != Win32.OBJID_WINDOW || idChild != Win32.CHILDID_SELF || hwnd == 0) return;
        WindowEvent? e = ev switch
        {
            Win32.EVENT_SYSTEM_FOREGROUND => WindowEvent.Activated,
            Win32.EVENT_SYSTEM_MOVESIZESTART => WindowEvent.MoveResizeStarted,
            Win32.EVENT_SYSTEM_MOVESIZEEND => WindowEvent.MoveResizeEnded,
            Win32.EVENT_SYSTEM_MINIMIZEEND => WindowEvent.Unminimized,
            Win32.EVENT_OBJECT_DESTROY => WindowEvent.Destroyed,
            Win32.EVENT_OBJECT_SHOW => WindowEvent.Shown,
            Win32.EVENT_SYSTEM_MINIMIZESTART or Win32.EVENT_OBJECT_HIDE or Win32.EVENT_OBJECT_CLOAKED => WindowEvent.Concealed,
            Win32.EVENT_OBJECT_LOCATIONCHANGE => WindowEvent.GeometryChanged,
            _ => null,
        };
        // Une fenêtre détruite n'a plus d'ancêtre : elle est signalée sans vérification.
        if (e is { } known && (known == WindowEvent.Destroyed || WindowOps.IsTopLevel(hwnd))) WindowChanged?.Invoke(known, hwnd);
    }

    // ── Écrans et entrées ──

    public IReadOnlyList<MonitorInfo> Monitors() => Native.Monitors.Enumerate();
    public nint MonitorFromWindow(nint hwnd) => Native.Monitors.FromWindow(hwnd);
    public nint MonitorFromCursor() => Native.Monitors.FromCursor();
    public (int X, int Y) Cursor() { Win32.GetCursorPos(out var p); return (p.X, p.Y); }
    public bool ExclusiveFullscreenRunning() => Win32.ExclusiveFullscreenRunning();

    public bool IsModifierDown(KeyModifiers modifier) => modifier switch
    {
        KeyModifiers.Control => Win32.IsKeyDown(Win32.VK_CONTROL),
        KeyModifiers.Alt => Win32.IsKeyDown(Win32.VK_MENU),
        KeyModifiers.Shift => Win32.IsKeyDown(Win32.VK_SHIFT),
        _ => Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN),
    };

    // ── Fenêtres ──

    public nint Foreground() => Win32.GetForegroundWindow();
    public IReadOnlyList<nint> WindowsZOrder() => WindowOps.TopLevelWindowsZOrder();
    public WindowFacts Facts(nint hwnd) => WindowOps.Facts(hwnd);
    public bool Exists(nint hwnd) => Win32.IsWindow(hwnd);
    public bool IsVisible(nint hwnd) => Win32.IsWindowVisible(hwnd) && !Win32.IsCloaked(hwnd);
    public bool IsMinimized(nint hwnd) => Win32.IsIconic(hwnd);
    public bool IsMaximized(nint hwnd) => Win32.IsZoomed(hwnd);
    public bool IsHung(nint hwnd) => Win32.IsHungAppWindow(hwnd);
    public RectI? WindowRect(nint hwnd) => Win32.WindowRect(hwnd);
    public RectI? VisibleRect(nint hwnd) => Win32.VisibleRect(hwnd);
    public RectI? NormalRect(nint hwnd, MonitorInfo? primary) => WindowOps.NormalRect(hwnd, primary);
    public Thickness DefaultMaxInset(nint hwnd, int dpi) => WindowOps.DefaultMaxInset(hwnd, dpi);

    public MoveResult SetRect(nint hwnd, RectI rect, bool force = false) => WindowOps.SetRect(hwnd, rect, force);
    public MoveResult PlaceVisible(nint hwnd, RectI visible) => WindowOps.PlaceVisible(hwnd, visible);
    public void Maximize(nint hwnd) => WindowOps.Show(hwnd, Win32.SW_MAXIMIZE);
    public void Restore(nint hwnd) => WindowOps.Show(hwnd, Win32.SW_RESTORE);
    public void Unminimize(nint hwnd) => WindowOps.Show(hwnd, Win32.SW_SHOWNOACTIVATE);
    public void Activate(nint hwnd) => Win32.Activate(hwnd);
    public void SetSeamless(nint hwnd, bool on) => Win32.SetSeamless(hwnd, on);

    // ── Superpositions ──

    public bool ZonesVisible => _overlay.Visible;
    public void ShowZones(IReadOnlyList<MonitorState> monitors, string? highlightMonitor, IReadOnlyList<int> highlight) =>
        _overlay.Show(monitors, highlightMonitor, highlight, null);
    public void FlashZones(IReadOnlyList<MonitorState> monitors, int durationMs, string? caption = null) => _overlay.Flash(monitors, durationMs, caption);
    public void HideZones() => _overlay.Hide();
    public void ShowMessage(MonitorState monitor, string text) => _osd.Show(monitor, text);
    public void ShowStacks(IReadOnlyList<(MonitorState Monitor, int Zone, int Count)> stacks) => _badges.Show(stacks);

    public nint CaptionTarget => _caption.Target;

    public RectI CaptionButtonRect(nint hwnd, WindowFacts facts, RectI visible, int dpi)
    {
        var style = CaptionButtonLogic.StyleOf(facts.ClassName, facts.ProcessName);
        var dwm = style == CaptionStyle.Standard ? Win32.CaptionButtonBounds(hwnd) : null;
        return CaptionButtonLogic.Place(visible, dwm, style, dpi, Win32.IsZoomed(hwnd) ? 0 : Win32.FrameBorder(hwnd),
            mirrored: (Win32.ExStyle(hwnd) & Win32.WS_EX_LAYOUTRTL) != 0);
    }

    public void ShowCaptionButton(nint hwnd, string process, RectI rect, CaptionAction action) => _caption.ShowFor(hwnd, process, rect, action);
    public void HideCaptionButton() => _caption.Hide();

    // ── Services ──

    public IEngineTimer CreateTimer(int intervalMs, Action tick) => new UiTimer(intervalMs, tick);

    public bool RegisterHotkey(int id, Hotkey hotkey) =>
        Win32.RegisterHotKey(_messages.Handle, id, (uint)hotkey.Modifiers | Win32.MOD_NOREPEAT, (uint)hotkey.VirtualKey);

    public void UnregisterHotkey(int id) => Win32.UnregisterHotKey(_messages.Handle, id);

    public bool AutoStart { get => App.AutoStart.IsEnabled(); set => App.AutoStart.Set(value); }

    // ── Fond d'écran ──

    public event Action? BackgroundChanged { add => _messages.BackgroundChanged += value; remove => _messages.BackgroundChanged -= value; }
    public bool BackgroundLocked => DesktopWallpaper.Locked;
    public DesktopBackground ReadBackground() => DesktopWallpaper.Read();
    public void SetBackground(IReadOnlyDictionary<string, string> files) => DesktopWallpaper.Set(files);
    public void RestoreBackground(DesktopBackground original) => DesktopWallpaper.Restore(original);
    public event Action? ConditionsChanged { add => _messages.ConditionsChanged += value; remove => _messages.ConditionsChanged -= value; }
    public SystemConditions Conditions => new(
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0,
        SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline, _messages.SessionLocked);
    public (int Width, int Height)? ImageSize(string file) => WallpaperComposer.Size(file);
    public IReadOnlyDictionary<string, ComposeFailure> ComposeBackground(IReadOnlyList<(WallpaperPlan Plan, string File)> work, CancellationToken stop) =>
        WallpaperComposer.Compose(work, stop);

    public void Dispose()
    {
        foreach (var h in _hooks) if (h != 0) Win32.UnhookWinEvent(h);
        _hooks.Clear();
        _overlay.Dispose();
        _osd.Dispose();
        _badges.Dispose();
        _caption.Dispose();
    }

    private sealed class UiTimer : IEngineTimer
    {
        private readonly FormsTimer _timer;

        public UiTimer(int intervalMs, Action tick)
        {
            _timer = new FormsTimer { Interval = intervalMs };
            _timer.Tick += (_, _) => tick();
        }

        public void Start() => _timer.Start();
        public void Stop() => _timer.Stop();
        public void Dispose() => _timer.Dispose();
    }
}
