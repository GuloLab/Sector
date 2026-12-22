using Sector.Core;

namespace Sector.Engine.Tests;

public sealed class WallpaperServiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sector-fonds-").FullName;
    private string StatePath => Path.Combine(_dir, "wallpaper-state.json");
    private string Images => Path.Combine(_dir, "images");
    private string Photos => Path.Combine(_dir, "photos");
    private int _saved;
    /// <summary>Minutes passées sans que les minuteurs tournent (veille).</summary>
    private int _skipped;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static Task Now(Action a) { a(); return Task.CompletedTask; }

    private (FakePlatform P, ZoneEngine E, WallpaperService S) Start(FakePlatform? p = null, AppConfig? cfg = null)
    {
        p ??= new FakePlatform(0);
        var e = new ZoneEngine(cfg ?? new AppConfig(), p);
        var s = new WallpaperService(e, p, StatePath, Images, () => _saved++) { Run = Now, Now = () => p.Clock.AddMinutes(_skipped), Zone = TimeZoneInfo.Utc, Pictures = Photos };
        p.Advance(1000);
        return (p, e, s);
    }

    private static void Enable(FakePlatform p, ZoneEngine e, bool on = true) { e.Config.Wallpaper.Enabled = on; e.RaiseStateChanged(); p.Advance(1000); }
    private static void Edit(FakePlatform p, ZoneEngine e, WallpaperFit fit) { e.Config.Wallpaper.Active()!.Surfaces[0].Fit = fit; e.RaiseStateChanged(); p.Advance(1000); }

    [Fact]
    public void Disabled_touches_nothing()
    {
        var (p, e, _) = Start();
        e.RaiseStateChanged(); p.ChangeDisplays(); p.ChangeBackground("x"); p.Advance(3000);
        Assert.Equal(0, p.BackgroundReads);
        Assert.Empty(p.Composed);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void Enable_starts_from_the_current_image_and_disable_restores_it()
    {
        var (p, e, _) = Start();
        Enable(p, e);
        Assert.Equal(@"C:\origine.jpg", Assert.Single(Assert.Single(p.Composed)).Cells[0].File);
        Assert.StartsWith(Images, p.Background.Images["ECRAN"]);
        Assert.Equal(1, _saved);
        Enable(p, e, false);
        Assert.Equal(@"C:\origine.jpg", p.Background.Images["ECRAN"]);
        Assert.False(File.Exists(StatePath));
        Assert.Empty(Directory.GetFiles(Images));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_original_image_survives_its_deletion(bool slow)
    {
        var file = Path.Combine(_dir, "photo.jpg");
        File.WriteAllText(file, "photo");
        var (p, e, _) = Start(new FakePlatform(0) { Background = new(new() { ["ECRAN"] = file }), SlowBackground = slow });
        Enable(p, e);
        var composed = p.Background.Images["ECRAN"];
        File.WriteAllText(composed, "composée");
        File.Delete(file);
        Enable(p, e, false);
        Assert.Equal("photo", File.ReadAllText(p.Background.Images["ECRAN"]));
        Assert.False(File.Exists(composed));
    }

    [Fact]
    public void Quick_edits_give_one_composition_and_old_files_go()
    {
        var (p, e, _) = Start();
        Enable(p, e);
        foreach (var fit in new[] { WallpaperFit.Tile, WallpaperFit.Center, WallpaperFit.Fit })
        {
            e.Config.Wallpaper.Active()!.Surfaces[0].Fit = fit;
            e.RaiseStateChanged();
            p.Advance(100);
        }
        p.Advance(1000);
        Assert.Equal(2, p.Composed.Count);
        Assert.Equal(p.Background.Images["ECRAN"], Assert.Single(Directory.GetFiles(Images)));
    }

    [Fact]
    public void Display_change_recomposes_once_and_only_what_changed()
    {
        var (p, e, _) = Start();
        Enable(p, e);
        p.Displays.Add(new MonitorInfo(2, "B", "B", new(1920, 0, 3840, 1080), new(1920, 0, 3840, 1080), 96, false) { Number = 2 });
        p.Background.Images["B"] = "";
        p.ChangeDisplays(); p.ChangeDisplays(); p.Advance(3000);
        Assert.Equal(["B"], p.Composed[1].Select(c => c.MonitorId));
        Assert.Equal(2, p.Composed.Count);
        e.RaiseStateChanged(); p.Advance(3000);
        Assert.Equal(2, p.Composed.Count);
    }

    [Fact]
    public void A_change_made_outside_is_not_fought()
    {
        var (p, e, s) = Start();
        Enable(p, e);
        p.ChangeBackground(@"C:\choisie.jpg");
        Assert.True(s.Released);
        p.Displays[0] = p.Displays[0] with { Bounds = new(0, 0, 1280, 720) };
        p.ChangeDisplays(); p.Advance(3000);
        Assert.Equal(@"C:\choisie.jpg", p.Background.Images["ECRAN"]);
        s.TakeBack(); p.Advance(1000);
        Assert.False(s.Released);
        Assert.StartsWith(Images, p.Background.Images["ECRAN"]);
    }

    [Fact]
    public void After_a_change_made_outside_an_edit_takes_over_and_disable_keeps_the_choice()
    {
        var (p, e, s) = Start();
        Enable(p, e);
        p.ChangeBackground(@"C:\choisie.jpg");
        Edit(p, e, WallpaperFit.Tile);
        Assert.False(s.Released);
        Assert.StartsWith(Images, p.Background.Images["ECRAN"]);
        p.ChangeBackground(@"C:\choisie.jpg");
        Enable(p, e, false);
        Assert.Null(p.Restored);
        Assert.Equal(@"C:\choisie.jpg", p.Background.Images["ECRAN"]);
    }

    [Fact]
    public void After_the_renaming_the_image_set_by_SplitScreen_is_still_ours_and_the_original_comes_back()
    {
        var former = Path.Combine(_dir, "SplitScreen", "wallpaper");
        var original = Path.Combine(_dir, "origine.jpg");
        File.WriteAllText(original, "x");
        var p = new FakePlatform(0);
        p.ChangeBackground(original);
        var e = new ZoneEngine(new AppConfig(), p);
        WallpaperService In(string folder)
        {
            var s = new WallpaperService(e, p, StatePath, folder, () => { }) { Run = Now, Now = () => p.Clock, Zone = TimeZoneInfo.Utc, Pictures = Photos };
            p.Advance(1000);
            return s;
        }
        using (In(former)) Enable(p, e);
        Assert.StartsWith(former, p.Background.Images["ECRAN"]);
        File.Delete(original);

        using var after = In(Path.Combine(_dir, "Sector", "wallpaper"));
        Assert.False(after.Released);
        Enable(p, e, false);
        Assert.StartsWith(Path.Combine(former, "origine-"), p.Restored!.Images["ECRAN"]);
    }

    [Fact]
    public void Restart_reuses_the_image_and_notices_a_change_made_meanwhile()
    {
        var (p, e, s) = Start();
        Enable(p, e);
        s.Dispose();
        var (_, _, s2) = Start(p, e.Config);
        Assert.Single(p.Composed);
        Assert.False(s2.Released);
        s2.Dispose();
        p.ChangeBackground(@"C:\choisie.jpg");
        var (_, _, s3) = Start(p, e.Config);
        Assert.True(s3.Released);
        Assert.Single(p.Composed);
    }

    [Fact]
    public void Disabled_by_hand_while_stopped_restores_at_the_next_start()
    {
        var (p, e, s) = Start();
        Enable(p, e);
        s.Dispose();
        e.Config.Wallpaper.Enabled = false;
        Start(p, e.Config);
        Assert.Equal(@"C:\origine.jpg", p.Background.Images["ECRAN"]);
    }

    [Fact]
    public void A_bad_image_keeps_the_current_one_and_tells_why()
    {
        var (p, e, s) = Start();
        Enable(p, e);
        var before = p.Background.Images["ECRAN"];
        p.ComposeFailure = "illisible";
        Edit(p, e, WallpaperFit.Tile);
        Assert.Equal(before, p.Background.Images["ECRAN"]);
        Assert.True(File.Exists(before));
        Assert.Equal("illisible", s.Problems["ECRAN"]);
        p.ComposeFailure = null;
        Edit(p, e, WallpaperFit.Fit);
        Assert.Empty(s.Problems);
        Assert.NotEqual(before, p.Background.Images["ECRAN"]);
    }

    [Fact]
    public void Locked_by_the_administrator_nothing_is_written()
    {
        var (p, e, _) = Start(new FakePlatform(0) { BackgroundLocked = true });
        Enable(p, e);
        Assert.Empty(p.Composed);
        Assert.False(File.Exists(StatePath));
    }

    [Fact]
    public void Editing_several_screens_keeps_each_image()
    {
        var p = new FakePlatform(0);
        p.Displays.Add(new MonitorInfo(2, "B", "B", new(1920, 0, 3840, 1080), new(1920, 0, 3840, 1080), 96, false) { Number = 2 });
        p.Background.Images["B"] = @"C:\autre.jpg";
        var (_, e, _) = Start(p);
        Enable(p, e);
        var profile = e.Config.Wallpaper.Active()!;
        var commands = new AppCommands(e, new HotkeyManager(p), p, new Host());
        commands.EditWallpaper(["ECRAN", "B"], false, s => s.Fit = WallpaperFit.Tile);
        Assert.Equal([@"C:\origine.jpg", @"C:\autre.jpg"], new[] { "ECRAN", "B" }.Select(id => WallpaperLogic.SurfaceOf(profile, id)!.File));
        Assert.All(new[] { "ECRAN", "B" }, id => Assert.Equal(WallpaperFit.Tile, WallpaperLogic.SurfaceOf(profile, id)!.Fit));
        commands.EditWallpaper(["B", "ECRAN"], true, _ => { });
        Assert.Equal((2, @"C:\autre.jpg"), (WallpaperLogic.SurfaceOf(profile, "ECRAN")!.Monitors.Count, WallpaperLogic.SurfaceOf(profile, "ECRAN")!.File));
    }

    // ── Diaporama ──

    private string[] MakePhotos(int count)
    {
        Directory.CreateDirectory(Photos);
        var files = Enumerable.Range(1, count).Select(i => Path.Combine(Photos, $"{i}.jpg")).ToArray();
        foreach (var f in files) File.WriteAllText(f, "");
        File.WriteAllText(Path.Combine(Photos, "notes.txt"), "");
        return files;
    }

    private static AppConfig Show(Action<WallpaperSurface>? more = null, params WallpaperTrigger[] triggers)
    {
        var s = new WallpaperSurface { Source = WallpaperSource.Folder, Slideshow = new() { Minutes = 10, Order = WallpaperOrder.Name } };
        more?.Invoke(s);
        return new() { Wallpaper = new() { Enabled = true, ActiveProfile = "jour", Triggers = triggers.ToList(),
            Profiles = { new() { Name = "jour", Surfaces = { s } }, new() { Name = "nuit", Surfaces = { new() { Source = WallpaperSource.Color } } } } } };
    }

    private static string Seen(FakePlatform p) => Path.GetFileNameWithoutExtension(p.Composed[^1][0].Cells[0].File);

    [Fact]
    public void Slideshow_turns_at_each_interval_and_goes_round()
    {
        MakePhotos(3);
        var (p, _, s) = Start(cfg: Show());
        var seen = new List<string> { Seen(p) };
        for (int i = 0; i < 3; i++) { p.Advance(600_000); seen.Add(Seen(p)); }
        Assert.Equal(["1", "2", "3", "1"], seen);
        Assert.Equal(4, p.Composed.Count);
        Assert.Equal(1, p.Timers);
        s.Step(1); Assert.Equal("2", Seen(p));
        s.Step(-1); s.Step(-1); Assert.Equal("3", Seen(p));
        s.Step(1); Assert.Equal("1", Seen(p));
        Assert.Single(Directory.GetFiles(Images, "*.png"));
    }

    [Fact]
    public void After_a_sleep_a_single_image_is_shown()
    {
        MakePhotos(9);
        var (p, _, _) = Start(cfg: Show());
        _skipped = 95; // neuf échéances manquées
        p.SetConditions(default); // réveil
        p.Advance(2000);
        Assert.Equal((2, "2"), (p.Composed.Count, Seen(p)));
        p.Advance(500_000);
        Assert.Equal(2, p.Composed.Count);
    }

    [Fact]
    public void Slideshow_waits_while_locked_on_battery_paused_or_full_screen()
    {
        MakePhotos(3);
        var (p, _, s) = Start(cfg: Show());
        foreach (var c in new SystemConditions[] { new(false, false, true), new(false, true, false) })
        {
            int before = p.Composed.Count;
            p.SetConditions(c);
            Assert.Equal(0, p.Timers);
            p.Advance(3_600_000);
            Assert.Equal(before, p.Composed.Count);
            p.SetConditions(default); p.Advance(1000);
            Assert.Equal(before + 1, p.Composed.Count);
        }
        int n = p.Composed.Count;
        p.Fullscreen = true; p.Advance(1_200_000); Assert.Equal(n, p.Composed.Count);
        p.Fullscreen = false; p.Advance(61_000); Assert.Equal(n + 1, p.Composed.Count);
        s.SetPaused(true); p.Advance(3_600_000); Assert.Equal((n + 1, 0), (p.Composed.Count, p.Timers));
        s.Step(1); Assert.Equal(n + 2, p.Composed.Count); // à la main, toujours
        s.SetPaused(false); p.Advance(600_100); Assert.Equal(n + 3, p.Composed.Count);
    }

    [Fact]
    public void No_timer_without_slideshow_and_none_when_released()
    {
        var (p, e, s) = Start();
        Enable(p, e);
        Assert.Equal(0, p.Timers);
        Assert.False(s.HasSlideshow);
        MakePhotos(2);
        e.Config.Wallpaper.Active()!.Surfaces[0].Source = WallpaperSource.Folder;
        e.RaiseStateChanged(); p.Advance(1000);
        Assert.True(s.HasSlideshow);
        p.ChangeBackground(@"C:\choisie.jpg");
        int n = p.Composed.Count;
        p.Advance(7_200_000);
        Assert.Equal((n, 0), (p.Composed.Count, p.Timers));
        Assert.Equal(@"C:\choisie.jpg", p.Background.Images["ECRAN"]);
    }

    [Fact]
    public void Damaged_excluded_or_empty()
    {
        var files = MakePhotos(4);
        var p = new FakePlatform(0) { Damaged = { files[0] }, Sizes = f => f == files[1] ? null : (100, 50) };
        var (_, e, s) = Start(p, Show());
        Assert.Equal("3", Seen(p));                       // 1 abîmée à la composition, 2 à la lecture
        Assert.Empty(s.Problems);
        var commands = new AppCommands(e, new HotkeyManager(p), p, new Host());
        commands.ExcludeWallpaper(files[2]); p.Advance(1000);
        Assert.Equal("4", Seen(p));
        Assert.True(File.Exists(files[2]));
        var shown = p.Background.Images["ECRAN"];
        commands.ExcludeWallpaper(files[3]); p.Advance(1000);
        Assert.NotEmpty(s.Problems["ECRAN"]);
        Assert.Equal(shown, p.Background.Images["ECRAN"]); // le fond actuel reste
        Assert.True(File.Exists(shown));
        int reads = p.BackgroundReads;
        p.Advance(599_000);
        Assert.Equal(reads, p.BackgroundReads);            // pas d'essais en boucle
    }

    [Fact]
    public void Restart_keeps_the_image_unless_asked()
    {
        MakePhotos(5);
        var (p, e, s) = Start(cfg: Show());
        s.Step(1); s.Dispose();
        var (_, _, s2) = Start(p, e.Config);
        Assert.Equal((2, "2"), (p.Composed.Count, Seen(p)));
        s2.Dispose();
        e.Config.Wallpaper.Active()!.Surfaces[0].Slideshow.AtStart = true;
        Start(p, e.Config);
        Assert.Equal((3, "3"), (p.Composed.Count, Seen(p)));
    }

    [Fact]
    public void Editing_a_look_keeps_the_image_and_editing_the_interval_composes_nothing()
    {
        MakePhotos(5);
        var p = new FakePlatform(0);
        p.Displays.Add(new MonitorInfo(2, "B", "B", new(1920, 0, 3840, 1080), new(1920, 0, 3840, 1080), 96, false) { Number = 2 });
        p.Background.Images["B"] = "";
        var (_, e, s) = Start(p, Show());
        Assert.Equal(["1", "2"], p.Composed[0].Select(c => Path.GetFileNameWithoutExtension(c.Cells[0].File)));
        var commands = new AppCommands(e, new HotkeyManager(p), p, new Host());
        commands.EditWallpaper(["B"], false, x => x.Adjust.Blur = 10); p.Advance(1000);
        Assert.Equal(("B", "2"), (Assert.Single(p.Composed[1]).MonitorId, Seen(p)));
        commands.EditWallpaper(["B"], false, x => x.Slideshow.Minutes = 1); p.Advance(1000);
        Assert.Equal(2, p.Composed.Count);
        p.Advance(60_000);
        Assert.Equal("B", Assert.Single(p.Composed[2]).MonitorId); // seul cet écran change chaque minute
        Assert.Equal(2, s.Images().Count);
    }

    [Fact]
    public void One_image_per_zone_follows_the_layout()
    {
        var files = MakePhotos(2);
        var cfg = Show(s => { s.Source = WallpaperSource.Image; s.Files = files.ToList(); s.PerZone = true; });
        var (p, e, _) = Start(cfg: cfg); // disposition 2 × 2
        Assert.Equal(["1", "2", "1", "2"], p.Composed[^1][0].Cells.Select(c => Path.GetFileNameWithoutExtension(c.File)));
        e.ToggleZones(e.MonitorStates[0]); p.Advance(2000);
        Assert.Single(p.Composed);
        e.SetLayout(e.MonitorStates[0], "cols2"); p.Advance(2000);
        Assert.Equal(2, p.Composed[^1][0].Cells.Count);
        Assert.Equal(2, p.Composed.Count);
    }

    // ── Déclencheurs, profils et raccourcis ──

    [Fact]
    public void Triggers_apply_when_the_state_changes_and_leave_a_manual_choice_alone()
    {
        var (p, e, _) = Start(cfg: Show(s => s.Source = WallpaperSource.Gradient, new() { When = WallpaperWhen.Theme, Value = "Dark", Profile = "nuit" },
            new() { When = WallpaperWhen.Theme, Value = "Light", Profile = "jour" }));
        string Active() => e.Config.Wallpaper.Active()!.Name;
        p.SetConditions(new(true, false, false)); p.Advance(1000);
        Assert.Equal("nuit", Active());
        Assert.Equal(WallpaperSource.Color, p.Composed[^1][0].Surface.Source);
        e.Config.Wallpaper.ActiveProfile = "jour"; e.RaiseStateChanged(); p.Advance(1000);
        p.SetConditions(new(true, true, false)); p.Advance(1000);
        Assert.Equal("jour", Active());
        p.SetConditions(new(false, false, false)); p.SetConditions(new(true, false, false)); p.Advance(1000);
        Assert.Equal("nuit", Active());
    }

    [Fact]
    public void Time_and_workspace_triggers()
    {
        var (p, e, _) = Start(cfg: Show(s => s.Source = WallpaperSource.Gradient, new() { When = WallpaperWhen.Workspace, Value = "Dev", Profile = "jour" },
            new() { When = WallpaperWhen.Time, Value = "13:00-06:00", Profile = "nuit" })); // il est midi
        string Active() => e.Config.Wallpaper.Active()!.Name;
        Assert.Equal(1, p.Timers);
        p.Advance(3_500_000); Assert.Equal("jour", Active());
        p.Advance(100_000); Assert.Equal("nuit", Active());
        e.RestoreSnapshot(new Snapshot { Name = "Dev" }); p.Advance(1000);
        Assert.Equal("jour", Active());
    }

    [Fact]
    public void A_trigger_does_not_fight_a_change_made_outside()
    {
        var (p, e, s) = Start(cfg: Show(x => x.Source = WallpaperSource.Gradient, new WallpaperTrigger { When = WallpaperWhen.Theme, Value = "Dark", Profile = "nuit" }));
        p.ChangeBackground(@"C:\choisie.jpg");
        p.SetConditions(new(true, false, false)); p.Advance(1000);
        Assert.True(s.Released);
        Assert.Equal((@"C:\choisie.jpg", "jour"), (p.Background.Images["ECRAN"], e.Config.Wallpaper.Active()!.Name));
    }

    [Fact]
    public void Profiles_and_their_hotkeys()
    {
        var p = new FakePlatform(0);
        var e = new ZoneEngine(Show(null, new WallpaperTrigger { When = WallpaperWhen.Theme, Value = "Dark", Profile = "nuit" }), p);
        var keys = new HotkeyManager(p);
        var c = new AppCommands(e, keys, p, new Host());
        var cfg = e.Config.Wallpaper;
        c.SetWallpaperHotkey("", "Ctrl+Alt+Win+F9"); c.SetWallpaperHotkey("nuit", "Ctrl+Alt+Win+F10");
        int Id(string text) => p.Hotkeys.Single(h => h.Value == Hotkey.Parse(text)).Key;
        Assert.Equal(("", "nuit"), (keys.ResolveWallpaper(Id("Ctrl+Alt+Win+F9")), keys.ResolveWallpaper(Id("Ctrl+Alt+Win+F10"))));
        Assert.Null(keys.ResolveWallpaper(1));
        Assert.NotEmpty(c.HotkeyConflictsFor(Hotkey.Parse("Ctrl+Alt+Win+F9")!.Value, null, null, "nuit"));
        Assert.Empty(c.HotkeyConflictsFor(Hotkey.Parse("Ctrl+Alt+Win+F10")!.Value, null, null, "nuit"));
        Assert.True(c.RenameWallpaperProfile(cfg.Profiles[1], "soir"));
        Assert.False(c.RenameWallpaperProfile(cfg.Profiles[1], "Jour"));
        Assert.Equal("soir", cfg.Triggers[0].Profile);
        c.AddWallpaperProfile(cfg.Profiles[0], "jour");
        Assert.Equal(("jour 2", 3), (cfg.ActiveProfile, cfg.Profiles.Count));
        c.DeleteWallpaperProfile(cfg.Profiles[1]);
        Assert.Empty(cfg.Triggers);
        c.SetWallpaperEnabled(false);
        Assert.DoesNotContain(p.Hotkeys.Values, h => h == Hotkey.Parse("Ctrl+Alt+Win+F9"));
    }

    private sealed class Host : IAppHost
    {
        public string ConfigPath => "";
        public void SaveConfig() { }
        public void ReloadConfig() { }
        public void OpenMainWindow(string? page) { }
        public void OpenEditor(MonitorState monitor, string? layoutId) { }
        public void OpenPath(string path) { }
        public void Exit() { }
        public void Restart() { }
    }

    // ── Images en ligne ──

    private readonly List<string> _asked = [];
    private Func<string, Task<OnlineImage>> _server = key => Task.FromResult(new OnlineImage([1], ".jpg", "Titre", "Ann"));
    private string[] Received => Directory.Exists(Path.Combine(Images, "en-ligne")) ? Directory.GetFiles(Path.Combine(Images, "en-ligne")) : [];

    private (FakePlatform P, ZoneEngine E, WallpaperService S) Online(WallpaperSource source = WallpaperSource.Nasa, FakePlatform? p = null, bool enabled = true, params WallpaperSurface[] more)
    {
        p ??= new FakePlatform(0);
        var cfg = new AppConfig();
        cfg.Wallpaper.Enabled = enabled;
        cfg.Wallpaper.Profiles.Add(new() { Name = "x", Surfaces = [new() { Source = source, Address = "https://exemple.fr/a.jpg" }, .. more] });
        var e = new ZoneEngine(cfg, p);
        var s = new WallpaperService(e, p, StatePath, Images, () => _saved++) { Run = Now, Now = () => p.Clock.AddMinutes(_skipped), Zone = TimeZoneInfo.Utc, Pictures = Photos,
            Download = (key, _) => { _asked.Add(key); return _server(key); } };
        p.Advance(2000);
        return (p, e, s);
    }

    private static WallpaperOnlineException Failure(bool answered) => new("échec", answered);

    [Fact]
    public void Online_image_is_asked_once_a_day_and_replaces_the_previous_one()
    {
        var (p, e, s) = Online();
        var first = Assert.Single(Received);
        Assert.Equal(first, Assert.Single(p.Composed[^1]).Cells[0].File);
        Assert.Equal(("Titre", "Ann", "", false), s.OnlineStatus(e.Config.Wallpaper.Profiles[0].Surfaces[0]));
        Assert.Equal("Titre", s.NameOf(first));
        e.RaiseStateChanged(); p.ChangeDisplays(); Edit(p, e, WallpaperFit.Fit); p.Advance(17 * 60 * 60_000); // de midi à 5 h
        Assert.Equal(["nasa"], _asked);
        p.Advance(61 * 60_000);
        Assert.Equal(["nasa", "nasa"], _asked);
        Assert.NotEqual(first, Assert.Single(Received));
        Assert.Equal(Received[0], Assert.Single(p.Composed[^1]).Cells[0].File);
    }

    [Theory]
    [InlineData(WallpaperSource.Image, true)]
    [InlineData(WallpaperSource.Color, true)]
    [InlineData(WallpaperSource.Nasa, false)]
    [InlineData(WallpaperSource.Web, false)]
    public void No_connection_without_an_online_source_in_use(WallpaperSource source, bool enabled)
    {
        var (p, e, _) = Online(source, enabled: enabled);
        e.Config.Wallpaper.Profiles.Add(new() { Name = "autre", Surfaces = [new() { Source = WallpaperSource.Nasa }] });
        e.RaiseStateChanged(); p.Advance(48 * 60 * 60_000);
        Assert.Empty(_asked);
    }

    [Fact]
    public void A_restart_does_not_ask_again()
    {
        var (p, _, s) = Online(WallpaperSource.Web);
        var shown = p.Background.Images["ECRAN"];
        s.Dispose();
        Online(WallpaperSource.Web, p);
        Assert.Equal(["https://exemple.fr/a.jpg"], _asked);
        Assert.Single(Received);
        Assert.Single(p.Composed);
        Assert.Equal(shown, p.Background.Images["ECRAN"]);
    }

    [Fact]
    public void A_refusal_waits_for_tomorrow_and_silence_for_half_an_hour()
    {
        _server = _ => throw Failure(answered: true);
        var (p, e, s) = Online();
        var surface = e.Config.Wallpaper.Profiles[0].Surfaces[0];
        Assert.Equal("échec", s.Problems["ECRAN"]);
        Assert.Equal(@"C:\origine.jpg", p.Background.Images["ECRAN"]);
        p.Advance(10 * 60 * 60_000);
        Assert.Single(_asked);
        _server = _ => throw Failure(answered: false);
        s.RetryOnline(surface); p.Advance(1000);
        Assert.Equal(2, _asked.Count);
        p.Advance(29 * 60_000);
        Assert.Equal(2, _asked.Count);
        _server = _ => Task.FromResult(new OnlineImage([1], ".png", "", ""));
        p.Advance(2 * 60_000);
        Assert.Equal(3, _asked.Count);
        Assert.Empty(s.Problems);
        Assert.Equal(Assert.Single(Received), Assert.Single(p.Composed[^1]).Cells[0].File);
    }

    [Fact]
    public void A_failure_keeps_yesterdays_image()
    {
        var (p, e, s) = Online();
        var file = Assert.Single(Received);
        p.Sizes = _ => null; // reçue, mais illisible
        p.Advance(19 * 60 * 60_000);
        Assert.Equal(2, _asked.Count);
        Assert.Equal(file, Assert.Single(Received));
        Assert.Equal(file, Assert.Single(p.Composed[^1]).Cells[0].File);
        Assert.NotEmpty(s.OnlineStatus(e.Config.Wallpaper.Profiles[0].Surfaces[0]).Problem);
    }

    [Fact]
    public void A_slow_server_does_not_hold_the_other_screens()
    {
        var answer = new TaskCompletionSource<OnlineImage>();
        _server = _ => answer.Task;
        var platform = new FakePlatform(0);
        platform.Displays.Add(new MonitorInfo(2, "AUTRE", "AUTRE", new(1920, 0, 3840, 1080), new(1920, 0, 3840, 1080), 96, false) { Number = 2 });
        platform.Background.Images["AUTRE"] = "";
        var (p, e, s) = Online(p: platform, more: new WallpaperSurface { Monitors = ["AUTRE"], File = "b.jpg" });
        Assert.Equal("AUTRE", Assert.Single(p.Composed[^1]).MonitorId);
        Assert.Empty(s.Problems);
        Assert.True(s.OnlineStatus(e.Config.Wallpaper.Profiles[0].Surfaces[0]).Busy);
        Enable(p, e, false); // désactivée pendant l'attente : rien n'est gardé
        answer.SetResult(new([1], ".jpg", "", ""));
        p.Advance(1000);
        Assert.Empty(Received);
        Assert.False(File.Exists(StatePath));
        Assert.Equal(@"C:\origine.jpg", p.Background.Images["ECRAN"]);
    }

    [Fact]
    public void Choosing_an_online_source_after_a_change_in_the_system_takes_back_control()
    {
        var (p, e, s) = Online(WallpaperSource.Color);
        p.ChangeBackground(@"C:\autre.jpg"); p.Advance(1000);
        Assert.True(s.Released);
        e.Config.Wallpaper.Profiles[0].Surfaces[0].Source = WallpaperSource.Nasa;
        e.RaiseStateChanged(); p.Advance(3000);
        Assert.False(s.Released);
        Assert.StartsWith(Images, p.Background.Images["ECRAN"]);
    }

    [Fact]
    public void A_background_chosen_in_the_system_stops_the_connections()
    {
        var (p, _, s) = Online();
        p.ChangeBackground(@"C:\autre.jpg"); p.Advance(48 * 60 * 60_000);
        Assert.True(s.Released);
        Assert.Single(_asked);
    }
}
