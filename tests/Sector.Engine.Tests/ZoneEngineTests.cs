using Sector.Core;

namespace Sector.Engine.Tests;

/// <summary>
/// Le moteur face à un bureau en mémoire (2×2, marge 0). Chaque scénario est joué avec des déplacements immédiats
/// (latence 0, Windows) et différés (latence 40 ms, X11 et Wayland) : le résultat doit être le même.
/// </summary>
public class ZoneEngineTests
{
    private static readonly RectI Zone1 = new(0, 0, 960, 520), Zone2 = new(960, 0, 1920, 520);
    private static readonly RectI Floating = RectI.FromXYWH(100, 80, 600, 400);

    private readonly List<string> _notifications = new();

    private (FakePlatform P, ZoneEngine E) Start(int latency, MaximizeMode mode = MaximizeMode.Button)
    {
        var p = new FakePlatform(latency);
        var e = new ZoneEngine(new AppConfig { Gap = 0, MaximizeMode = mode }, p);
        e.Notify += _notifications.Add;
        e.Start();
        return (p, e);
    }

    private static void Press(FakePlatform p, ZoneEngine e, HotkeyAction a) { e.OnHotkey(a); p.Advance(1000); }

    [Theory, InlineData(0), InlineData(40)]
    public void Zone_maximize_and_back(int latency)
    {
        var (p, e) = Start(latency);
        var w = p.Open(Floating);
        Press(p, e, HotkeyAction.MaximizeInZone);
        Assert.Equal(Zone1, p.Visible(w));
        Assert.False(w.Maximized);
        Press(p, e, HotkeyAction.MaximizeInZone);
        Assert.Equal(Floating, w.Rect);
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Caption_button_from_full_screen_goes_to_the_zone(int latency)
    {
        var (p, _) = Start(latency);
        var w = p.Open(Floating);
        p.UserMaximize(w);
        Assert.Equal(FakePlatform.Work, p.Visible(w)); // mode Button : Agrandir natif = écran entier
        Assert.Equal(w.Handle, p.CaptionTarget);
        p.ClickCaption(); p.Advance(1000);
        Assert.Equal(Zone1, p.Visible(w));
        p.ClickCaption(); p.Advance(1000);
        Assert.Equal(Floating, w.Rect);
    }

    /// <summary>Le bouton disparaît à l'instant où sa fenêtre change, et ne revient que sur une fenêtre active et immobile.</summary>
    [Fact]
    public void Caption_button_never_outlives_what_it_belongs_to()
    {
        var (p, e) = Start(0);
        var a = p.Open(Floating);
        var b = p.Open(Floating);
        p.Advance(1000);
        Assert.Equal(b.Handle, p.CaptionTarget);

        // Autre fenêtre active.
        p.Activate(a.Handle);
        Assert.Equal(0, p.CaptionTarget);
        p.Advance(1000);
        Assert.Equal(a.Handle, p.CaptionTarget);

        // Mouvement continu, puis arrêt.
        for (int i = 0; i < 20; i++)
        {
            a.Rect = a.Rect.Offset(5, 0);
            p.Raise(WindowEvent.GeometryChanged, a);
            Assert.Equal(0, p.CaptionTarget);
            p.Advance(50);
        }
        p.Advance(1000);
        Assert.Equal(a.Handle, p.CaptionTarget);

        // Réduction annoncée avant que l'état de la fenêtre ne change.
        p.Raise(WindowEvent.Concealed, a);
        Assert.Equal(0, p.CaptionTarget);
        a.Minimized = true;
        p.Advance(1000);
        Assert.Equal(0, p.CaptionTarget);
        a.Minimized = false;
        p.Raise(WindowEvent.Unminimized, a);
        p.Advance(1000);
        Assert.Equal(a.Handle, p.CaptionTarget);

        // Thème changé : la barre de titre est relue.
        p.SetConditions(new SystemConditions(true, false, false));
        Assert.Equal(0, p.CaptionTarget);
        p.Advance(1000);
        Assert.Equal(a.Handle, p.CaptionTarget);

        // Un événement sans changement ne le fait pas clignoter.
        p.Raise(WindowEvent.GeometryChanged, a);
        Assert.Equal(a.Handle, p.CaptionTarget);

        // Changement de fenêtre active que Windows n'annonce pas.
        p.Windows.Remove(b); p.Windows.Insert(0, b);
        p.Advance(110);
        Assert.Equal(0, p.CaptionTarget);
        p.Advance(1000);
        Assert.Equal(b.Handle, p.CaptionTarget);

        // Sans bouton, rien ne tourne.
        e.Paused = true;
        Assert.Equal(0, p.CaptionTarget);
        Assert.Equal(0, p.Timers);
    }

    [Fact]
    public void Caption_button_survives_a_moment_without_active_window()
    {
        var (p, _) = Start(0);
        p.NoForeground = true;
        var w = p.Open(Floating);
        Assert.Equal(0, p.CaptionTarget);
        p.NoForeground = false; // aucun autre événement ne suit
        p.Advance(1000);
        Assert.Equal(w.Handle, p.CaptionTarget);

        // Clic sur le bureau : son activation est annoncée alors que l'ancienne fenêtre paraît encore active.
        var desktop = new FakeWindow { Handle = 99, Hidden = true };
        p.Raise(WindowEvent.Activated, desktop);
        Assert.Equal(0, p.CaptionTarget);
        p.Windows.Insert(0, desktop);
        p.Advance(1000);
        Assert.Equal(0, p.CaptionTarget);
    }

    /// <summary>X11 : une fenêtre agrandie ignore tout placement ; elle passe dans sa zone à l'état normal, puis revient.</summary>
    [Fact]
    public void Native_maximize_without_movable_maximized_windows_goes_straight_to_the_zone()
    {
        var p = new FakePlatform(40) { Features = PlatformFeatures.NativeMaximizeInZone };
        var e = new ZoneEngine(new AppConfig { Gap = 0, MaximizeMode = MaximizeMode.Native }, p);
        e.Start();
        var w = p.Open(Floating);
        w.RefusesWhenMaximized = true;
        p.UserMaximize(w);
        Assert.False(w.Maximized);
        Assert.Equal(Zone1, p.Visible(w));
        Assert.Equal(1, p.Moves);
        Press(p, e, HotkeyAction.MaximizeInZone);
        Assert.Equal(Floating, w.Rect);
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Native_maximize_fills_the_zone_in_one_move(int latency)
    {
        var (p, _) = Start(latency, MaximizeMode.Native);
        var w = p.Open(Floating);
        p.UserMaximize(w);
        Assert.True(w.Maximized);
        Assert.Equal(Zone1, p.Visible(w));
        Assert.Equal(1, p.Moves); // les positions intermédiaires ne provoquent aucune correction
        p.UserRestore(w);
        Assert.Equal(Floating, w.Rect);
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Native_mode_without_platform_support_acts_like_button(int latency)
    {
        var (p, e) = Start(latency, MaximizeMode.Native);
        p.Features = PlatformFeatures.None;
        var w = p.Open(Floating);
        p.UserMaximize(w);
        Assert.Equal(FakePlatform.Work, p.Visible(w));
        Assert.Equal(0, p.CaptionTarget);
        Press(p, e, HotkeyAction.MaximizeInZone);
        Assert.Equal(Zone1, p.Visible(w));
    }

    [Theory]
    [InlineData(0, MaximizeMode.Button), InlineData(40, MaximizeMode.Button)]
    [InlineData(0, MaximizeMode.Native), InlineData(40, MaximizeMode.Native)]
    public void Zoom_and_back(int latency, MaximizeMode mode)
    {
        var (p, e) = Start(latency, mode);
        var w = p.Open(Floating);
        if (mode == MaximizeMode.Native) p.UserMaximize(w); else Press(p, e, HotkeyAction.MaximizeInZone);
        Press(p, e, HotkeyAction.ZoomWindow);
        Assert.Equal(FakePlatform.Work, p.Visible(w));
        Press(p, e, HotkeyAction.ZoomWindow);
        Assert.Equal(Zone1, p.Visible(w));
    }

    [Theory]
    [InlineData(0, MaximizeMode.Button), InlineData(40, MaximizeMode.Button)]
    [InlineData(0, MaximizeMode.Native), InlineData(40, MaximizeMode.Native)]
    public void Toggle_zones_and_back(int latency, MaximizeMode mode)
    {
        var (p, e) = Start(latency, mode);
        var floating = p.Open(RectI.FromXYWH(1100, 600, 500, 300));
        var w = p.Open(Floating);
        if (mode == MaximizeMode.Native) p.UserMaximize(w); else Press(p, e, HotkeyAction.MaximizeInZone);
        Press(p, e, HotkeyAction.ToggleZones);
        Assert.Equal(FakePlatform.Work, p.Visible(w));
        Press(p, e, HotkeyAction.ToggleZones);
        Assert.Equal(Zone1, p.Visible(w));
        Assert.Equal(RectI.FromXYWH(1100, 600, 500, 300), floating.Rect);
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Drag_with_shift_drops_into_the_zone(int latency)
    {
        var (p, _) = Start(latency);
        var w = p.Open(Floating);
        p.UserDrag(w, 1400, 200, KeyModifiers.Shift);
        Assert.Equal(Zone2, p.Visible(w));
        Assert.False(p.ZonesVisible);
        p.UserDrag(w, 1400, 200, KeyModifiers.Shift | KeyModifiers.Control, via: (300, 200));
        Assert.Equal(new RectI(0, 0, 1920, 520), p.Visible(w));
        p.UserDrag(w, 500, 300); // sans Maj : la fenêtre redevient libre
        Assert.Equal((450, 290), (w.Rect.Left, w.Rect.Top));
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Swap_exchanges_two_windows(int latency)
    {
        var (p, e) = Start(latency);
        var right = p.Open(RectI.FromXYWH(1100, 80, 500, 300));
        Press(p, e, HotkeyAction.SendToZone2);
        var left = p.Open(Floating);
        Press(p, e, HotkeyAction.SendToZone1);
        e.OnHotkey(HotkeyAction.SwapStart);
        e.OnSwapArrow(Direction.Right);
        p.Advance(1000);
        Assert.Equal(Zone2, p.Visible(left));
        Assert.Equal(Zone1, p.Visible(right));
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Sent_window_keeps_its_zone_and_stacks(int latency)
    {
        var (p, e) = Start(latency);
        var a = p.Open(Floating);
        Press(p, e, HotkeyAction.SendToZone2);
        var b = p.Open(Floating);
        Press(p, e, HotkeyAction.SendToZone2);
        Assert.Equal(Zone2, p.Visible(a));
        Assert.Equal(Zone2, p.Visible(b));
        Assert.Equal((1, 2), (Assert.Single(p.Stacks).Zone, p.Stacks[0].Count));
        Press(p, e, HotkeyAction.CycleStack);
        Assert.Equal(a.Handle, p.Foreground());
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Layout_change_moves_assigned_windows(int latency)
    {
        var (p, e) = Start(latency);
        var w = p.Open(Floating);
        Press(p, e, HotkeyAction.MaximizeInZone);
        e.Config.Gap = 20;
        e.ApplyConfigChange();
        p.Advance(1000);
        Assert.Equal(e.MonitorStates[0].Zones[0], p.Visible(w));
        Press(p, e, HotkeyAction.MaximizeInZone);
        Assert.Equal(Floating, w.Rect);
    }

    /// <summary>Vrai refus : la fenêtre ne bouge jamais tant qu'elle est agrandie ; elle finit pseudo-agrandie.</summary>
    [Theory]
    [InlineData(0, "Chrome_WidgetWin_1"), InlineData(40, "Chrome_WidgetWin_1")]
    [InlineData(0, "Autre"), InlineData(40, "Autre")]
    public void Refusal_falls_back_to_pseudo_maximize(int latency, string className)
    {
        var (p, _) = Start(latency, MaximizeMode.Native);
        var w = p.Open(Floating);
        w.ClassName = className;
        w.RefusesWhenMaximized = true;
        p.UserMaximize(w);
        Assert.False(w.Maximized);
        Assert.Equal(Zone1, p.Visible(w));
        Assert.True(p.Moves <= 3, $"{p.Moves} ordres");
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Minimum_size_is_centered_once(int latency)
    {
        var (p, _) = Start(latency, MaximizeMode.Native);
        var w = p.Open(Floating);
        w.Min = (1200, 700);
        p.UserMaximize(w);
        Assert.Equal((480.0, 260.0), (w.Rect.CenterX, w.Rect.CenterY));
        Assert.Equal((1200, 700), (w.Rect.Width, w.Rect.Height));
        Assert.Single(p.Messages);
        int moves = p.Moves;
        p.Raise(WindowEvent.GeometryChanged, w);
        p.Advance(1000);
        Assert.Equal(moves, p.Moves);
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Borderless_fullscreen_fills_the_zone(int latency)
    {
        var (p, _) = Start(latency);
        var w = p.Open(Floating);
        p.Raise(WindowEvent.GeometryChanged, w);
        w.HasCaption = false;
        w.Rect = FakePlatform.Bounds;
        p.Raise(WindowEvent.GeometryChanged, w);
        p.Advance(1000);
        Assert.Equal(Zone1, w.Rect);
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Fullscreen_refusal_is_reported_once_then_left_alone(int latency)
    {
        var (p, _) = Start(latency);
        var w = p.Open(Floating);
        w.HasCaption = false;
        w.RefusesAlways = true;
        w.Rect = FakePlatform.Bounds;
        p.Raise(WindowEvent.GeometryChanged, w);
        p.Advance(5000);
        Assert.Equal(FakePlatform.Bounds, w.Rect);
        Assert.Single(p.Messages);
        Assert.True(p.Moves <= 6, $"{p.Moves} ordres");
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Denied_window_is_reported_once(int latency)
    {
        var (p, e) = Start(latency);
        var w = p.Open(Floating);
        w.Denied = true;
        Press(p, e, HotkeyAction.MaximizeInZone);
        Press(p, e, HotkeyAction.SendToZone2);
        Assert.Equal(Floating, w.Rect);
        Assert.Single(_notifications);
    }

    /// <summary>L'utilisateur restaure pendant que notre placement est en cours : son geste l'emporte.</summary>
    [Fact]
    public void User_change_during_a_pending_move_is_not_lost()
    {
        var (p, e) = Start(40, MaximizeMode.Native);
        var w = p.Open(Floating);
        p.UserMaximize(w);
        e.OnHotkey(HotkeyAction.MoveRight);
        p.Advance(70); // placée en zone 2, attente terminée ou presque
        p.UserRestore(w);
        Assert.Equal(Floating, w.Rect);
        p.UserMaximize(w);
        Assert.Equal(Zone1, p.Visible(w)); // la zone suit de nouveau la position réelle
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Window_closed_during_a_move_is_forgotten(int latency)
    {
        var (p, e) = Start(latency);
        var w = p.Open(Floating);
        e.OnHotkey(HotkeyAction.MaximizeInZone);
        p.Windows.Remove(w);
        p.Raise(WindowEvent.Destroyed, w);
        p.Advance(1000);
        Assert.Empty(p.Stacks);
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Snapshot_round_trip(int latency)
    {
        var (p, e) = Start(latency);
        var w = p.Open(Floating);
        Press(p, e, HotkeyAction.MaximizeInZone);
        var snap = e.CaptureSnapshot("Dev");
        Press(p, e, HotkeyAction.SendToZone2);
        e.RestoreSnapshot(snap);
        p.Advance(1000);
        Assert.Equal(Zone1, p.Visible(w));
    }

    /// <summary>X11 : le gestionnaire de fenêtres bouscule les fenêtres quand un écran disparaît ; ce n'est pas un choix de l'utilisateur.</summary>
    [Fact]
    public void Window_pushed_away_by_a_display_change_returns_to_its_zone()
    {
        var (p, e) = Start(40);
        var w = p.Open(Floating);
        Press(p, e, HotkeyAction.SendToZone2);
        p.ChangeDisplays();
        w.Rect = w.Normal = Floating;
        p.Raise(WindowEvent.GeometryChanged, w);
        p.Advance(2000);
        Assert.Equal(Zone2, p.Visible(w));
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Application_ignored_later_is_left_alone(int latency)
    {
        var (p, e) = Start(latency);
        var w = p.Open(Floating, "obs64.exe");
        Press(p, e, HotkeyAction.SendToZone2);
        int moves = p.Moves;
        e.Config.IgnoredProcesses.Add("OBS64.exe");
        e.ForgetIgnored();
        Press(p, e, HotkeyAction.ToggleZones);
        Press(p, e, HotkeyAction.ToggleZones);
        e.Config.Gap = 20;
        e.ApplyConfigChange();
        p.ChangeDisplays();
        p.Advance(2000);
        Assert.Equal(moves, p.Moves);
        Assert.Equal(Zone2, p.Visible(w));
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Suspending_zones_leaves_minimized_and_hidden_windows_alone(int latency)
    {
        var (p, e) = Start(latency);
        var minimized = p.Open(Floating);
        Press(p, e, HotkeyAction.MaximizeInZone);
        minimized.Minimized = true;
        var hidden = p.Open(Floating);
        Press(p, e, HotkeyAction.MaximizeInZone);
        hidden.Hidden = true;
        p.Open(Floating);
        Press(p, e, HotkeyAction.ToggleZones);
        Assert.False(minimized.Maximized);
        Assert.False(hidden.Maximized);
        Press(p, e, HotkeyAction.ToggleZones);
        Assert.True(minimized.Minimized);
    }

    [Theory, InlineData(0), InlineData(40)]
    public void Layout_change_while_suspended_brings_windows_back_to_their_zone(int latency)
    {
        var (p, e) = Start(latency);
        var w = p.Open(Floating);
        Press(p, e, HotkeyAction.MaximizeInZone);
        Press(p, e, HotkeyAction.ToggleZones);
        Assert.True(w.Maximized);
        e.SetLayout(e.Primary!, "cols2");
        p.Advance(1000);
        Assert.False(w.Maximized);
        Assert.Equal(new RectI(0, 0, 960, 1040), p.Visible(w));
        Press(p, e, HotkeyAction.MaximizeInZone);
        Assert.Equal(Floating, w.Rect);
    }

    [Fact]
    public void Hotkey_already_taken_uses_the_fallback()
    {
        var p = new FakePlatform(0);
        var cfg = new AppConfig();
        p.Taken.Add(Hotkey.Parse(cfg.Hotkeys[HotkeyAction.ToggleZones])!.Value);
        var m = new HotkeyManager(p);
        Assert.Single(m.RegisterAll(cfg));
        Assert.Equal("Alt+Shift+Win+Z", m.Effective[HotkeyAction.ToggleZones]);
        Assert.Contains(HotkeyAction.ToggleZones, m.Problems.Keys);
        m.Suspend();
        Assert.Empty(p.Hotkeys);
    }
}
