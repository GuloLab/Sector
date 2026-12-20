using SplitScreen.Core;

namespace SplitScreen.Core.Tests;

public class StateStoreTests
{
    [Fact]
    public void Get_creates_and_reuses_records()
    {
        var s = new WindowStateStore();
        var r = s.Get(1);
        Assert.Same(r, s.Get(1));
        Assert.Same(r, s.TryGet(1));
        Assert.Null(s.TryGet(2));
        s.Remove(1);
        Assert.Null(s.TryGet(1));
    }

    [Fact]
    public void Windows_in_zone_are_ordered_by_activation()
    {
        var s = new WindowStateStore();
        s.Get(1).Assignment = new ZoneAssignment("M", [0]);
        s.Get(2).Assignment = new ZoneAssignment("M", [0, 1]);
        s.Get(3).Assignment = new ZoneAssignment("M", [1]);
        s.Get(4).Assignment = new ZoneAssignment("N", [0]);
        s.MarkActivated(2);
        s.MarkActivated(1);
        Assert.Equal([1, 2], s.WindowsInZone("M", 0));
        s.MarkActivated(2);
        Assert.Equal([2, 1], s.WindowsInZone("M", 0));
        Assert.Equal(4, s.All.Count());
    }

    [Fact]
    public void Suspend_and_resume_skip_closed_windows()
    {
        var s = new WindowStateStore();
        s.Get(1); s.Get(2);
        Assert.False(s.IsSuspended("M"));
        s.Suspend("M", new Dictionary<nint, ZoneAssignment> { [1] = new("M", [0]), [2] = new("M", [3]) });
        Assert.True(s.IsSuspended("M"));
        s.Remove(2);
        var back = s.Resume("M");
        Assert.False(s.IsSuspended("M"));
        Assert.Equal([1], back.Keys);
        Assert.Empty(s.Resume("M"));
    }

    [Fact]
    public void Prune_removes_dead_windows()
    {
        var s = new WindowStateStore();
        s.Get(1); s.Get(2); s.Get(3);
        Assert.Equal(2, s.Prune(h => h == 2));
        Assert.Single(s.All);
    }

    [Fact]
    public void Assignment_equality()
    {
        var a = new ZoneAssignment("M", [0, 1]);
        Assert.True(a.SameAs(new ZoneAssignment("M", [0, 1])));
        Assert.False(a.SameAs(new ZoneAssignment("M", [0])));
        Assert.False(a.SameAs(new ZoneAssignment("N", [0, 1])));
        Assert.False(a.SameAs(null));
    }

    [Fact]
    public void Fight_limiter_blocks_then_recovers()
    {
        var l = new FightLimiter();
        var t = new DateTime(2026, 1, 1);
        for (int i = 0; i < FightLimiter.MaxCorrections; i++) Assert.True(l.TryRegister(t.AddMilliseconds(i * 10)));
        Assert.False(l.TryRegister(t.AddMilliseconds(100)));
        Assert.True(l.IsBlocked(t.AddSeconds(1)));
        Assert.False(l.TryRegister(t.AddSeconds(2)));
        Assert.True(l.TryRegister(t.AddSeconds(6)));
    }

    [Fact]
    public void Fight_limiter_window_slides()
    {
        var l = new FightLimiter();
        var t = new DateTime(2026, 1, 1);
        for (int i = 0; i < 30; i++) Assert.True(l.TryRegister(t.AddSeconds(i)));
    }
}

public class WindowLogicTests
{
    private static WindowFacts Facts(uint style = WindowStyles.WS_CAPTION | WindowStyles.WS_THICKFRAME, uint ex = 0,
        string cls = "Notepad", string proc = "notepad.exe", bool owner = false, bool visible = true, bool cloaked = false, bool own = false) =>
        WindowStyles.ToFacts(cls, "Sans titre", proc, style, ex, owner, visible, cloaked, own);

    [Fact]
    public void Normal_app_window_is_manageable()
    {
        Assert.True(WindowFilter.IsManageable(Facts(), []));
        Assert.True(WindowFilter.IsManageable(Facts(style: WindowStyles.WS_POPUP), []));
        Assert.True(WindowFilter.IsManageable(Facts(style: WindowStyles.WS_CAPTION), []));
        Assert.True(WindowFilter.IsManageable(Facts(style: 0), [])); // plein écran sans bordure « nu »
        Assert.True(WindowFilter.IsManageable(Facts(owner: true, ex: WindowStyles.WS_EX_APPWINDOW), []));
    }

    [Fact]
    public void Filters_out_non_app_windows()
    {
        Assert.False(WindowFilter.IsManageable(Facts(own: true), []));
        Assert.False(WindowFilter.IsManageable(Facts(visible: false), []));
        Assert.False(WindowFilter.IsManageable(Facts(cloaked: true), []));
        Assert.False(WindowFilter.IsManageable(Facts(style: WindowStyles.WS_CHILD), []));
        Assert.False(WindowFilter.IsManageable(Facts(ex: WindowStyles.WS_EX_TOOLWINDOW), []));
        Assert.False(WindowFilter.IsManageable(Facts(ex: WindowStyles.WS_EX_NOACTIVATE), []));
        Assert.False(WindowFilter.IsManageable(Facts(owner: true), []));
        Assert.False(WindowFilter.IsManageable(Facts(cls: "Shell_TrayWnd"), []));
        Assert.False(WindowFilter.IsManageable(Facts(proc: "OBS64.EXE"), ["obs64.exe"]));
        Assert.False(WindowFilter.IsManageable(Facts(ex: WindowStyles.WS_EX_TRANSPARENT), []));
        Assert.False(WindowFilter.IsManageable(Facts(style: WindowStyles.WS_CAPTION | WindowStyles.WS_DISABLED), []));
    }

    [Fact]
    public void Borderless_fullscreen_detection()
    {
        var mon = new RectI(0, 0, 1920, 1080);
        Assert.True(WindowFilter.IsBorderlessFullscreen(mon, mon, Facts(style: WindowStyles.WS_POPUP).HasCaption, false));
        Assert.False(WindowFilter.IsBorderlessFullscreen(mon, mon, Facts(style: WindowStyles.WS_CAPTION).HasCaption, false));
        Assert.False(WindowFilter.IsBorderlessFullscreen(mon, mon, Facts(style: WindowStyles.WS_POPUP).HasCaption, true));
        Assert.False(WindowFilter.IsBorderlessFullscreen(new RectI(0, 0, 1920, 1040), mon, Facts(style: WindowStyles.WS_POPUP).HasCaption, false));
        Assert.True(WindowFilter.IsBorderlessFullscreen(RectI.FromXYWH(0, 0, 1920, 1079), mon, Facts(style: WindowStyles.WS_POPUP).HasCaption, false));
    }

    [Fact]
    public void Max_inset_measurement()
    {
        var work = new RectI(0, 0, 1920, 1040);
        Assert.Equal(new Thickness(8, 8, 8, 8), PlacementMath.MeasureMaxInset(new RectI(-8, -8, 1928, 1048), work));
        Assert.Equal(new Thickness(0, 0, 0, 0), PlacementMath.MeasureMaxInset(work, work));
        Assert.Null(PlacementMath.MeasureMaxInset(new RectI(10, 10, 900, 500), work));
        Assert.Null(PlacementMath.MeasureMaxInset(new RectI(-100, -8, 1928, 1048), work));
        Assert.True(PlacementMath.LooksNativelyMaximized(new RectI(-8, -8, 1928, 1048), work));
        var zone = new RectI(960, 0, 1920, 520);
        Assert.Equal(new RectI(952, -8, 1928, 528), PlacementMath.WindowRectForVisible(zone, new Thickness(8, 8, 8, 8)));
    }

    [Fact]
    public void Rescue_offscreen_windows()
    {
        var works = new List<RectI> { new(0, 0, 1920, 1040) };
        Assert.Null(PlacementMath.RescueOffscreen(new RectI(100, 100, 800, 600), works));
        Assert.Equal(RectI.FromXYWH(610, 270, 700, 500), PlacementMath.RescueOffscreen(new RectI(5000, 100, 5700, 600), works));
        Assert.Equal(new RectI(0, 0, 1920, 1040), PlacementMath.RescueOffscreen(new RectI(5000, 0, 9000, 3000), works));
        Assert.Null(PlacementMath.RescueOffscreen(new RectI(5000, 0, 6000, 100), []));
    }

    [Fact]
    public void Monitor_ids()
    {
        Assert.Equal("DEL41A8#5&2a0e1d4&0&UID4353",
            MonitorIds.Normalize(@"\\?\DISPLAY#DEL41A8#5&2a0e1d4&0&UID4353#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}"));
        Assert.Equal("Default_Monitor", MonitorIds.Normalize(" Default_Monitor "));
        Assert.Equal("A|B|C", MonitorIds.SetKey(["C", "A", "B"]));
    }

    [Fact]
    public void Rule_matching()
    {
        var rules = new List<WindowRule>
        {
            new() { Process = "chrome.exe", TitleContains = "YouTube", Zones = [3] },
            new() { Process = "chrome.exe", ClassName = "Chrome_WidgetWin_1", Zones = [1] },
            new() { Process = "obs64.exe", Action = RuleAction.Ignore },
        };
        Assert.Equal([3], RuleMatcher.Match(rules, "CHROME.exe", "Chrome_WidgetWin_1", "Musique - YouTube")!.Zones);
        Assert.Equal([1], RuleMatcher.Match(rules, "chrome.exe", "Chrome_WidgetWin_1", "Docs")!.Zones);
        Assert.Null(RuleMatcher.Match(rules, "chrome.exe", "Other", "Docs"));
        Assert.Equal(RuleAction.Ignore, RuleMatcher.Match(rules, "obs64.exe", "x", "y")!.Action);
        Assert.Null(RuleMatcher.Match(rules, "notepad.exe", "Notepad", ""));
    }

    [Fact]
    public void Snapshot_matching_prefers_exact_titles()
    {
        var entries = new List<SnapshotEntry>
        {
            new() { Process = "code.exe", ClassName = "C", Title = "projet B" },
            new() { Process = "code.exe", ClassName = "C", Title = "projet A" },
            new() { Process = "code.exe", ClassName = "C", Title = "projet Z" },
            new() { Process = "mspaint.exe", ClassName = "P", Title = "x" },
        };
        var live = new List<LiveWindow>
        {
            new(1, "Code.exe", "C", "projet A"),
            new(2, "code.exe", "C", "projet B"),
        };
        var m = SnapshotMatcher.Match(entries, live);
        Assert.Equal(2, m.Count);
        Assert.Equal((nint)2, m.Single(p => p.Entry.Title == "projet B").Window.Handle);
        Assert.Equal((nint)1, m.Single(p => p.Entry.Title == "projet A").Window.Handle);

        var m2 = SnapshotMatcher.Match(entries.Skip(2).ToList(), live);
        Assert.Single(m2);
        Assert.Equal("projet Z", m2[0].Entry.Title);
    }
}
