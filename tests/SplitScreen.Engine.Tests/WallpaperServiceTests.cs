using SplitScreen.Core;

namespace SplitScreen.Engine.Tests;

public sealed class WallpaperServiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("splitscreen-fonds-").FullName;
    private string StatePath => Path.Combine(_dir, "wallpaper-state.json");
    private string Images => Path.Combine(_dir, "images");
    private int _saved;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static Task Now(Action a) { a(); return Task.CompletedTask; }

    private (FakePlatform P, ZoneEngine E, WallpaperService S) Start(FakePlatform? p = null, AppConfig? cfg = null)
    {
        p ??= new FakePlatform(0);
        var e = new ZoneEngine(cfg ?? new AppConfig(), p);
        var s = new WallpaperService(e, p, StatePath, Images, () => _saved++) { Run = Now };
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
        Assert.Equal(@"C:\origine.jpg", Assert.Single(Assert.Single(p.Composed)).Surface.File);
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
}
