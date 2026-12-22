using Sector.Core;

namespace Sector.Core.Tests;

public class CaptionButtonTests
{
    private static CaptionFacts Ok(int width = 1200, int dpi = 96) =>
        new(Manageable: true, HasMaximizeBox: true, Minimized: false, HotkeyZoomed: false, Fullscreen: false,
            HasZones: true, Paused: false, Dragging: false, HiddenForProcess: false, VisibleWidth: width, Dpi: dpi);

    [Fact]
    public void Shown_only_in_button_mode()
    {
        Assert.True(CaptionButtonLogic.ShouldShow(MaximizeMode.Button, Ok()));
        Assert.False(CaptionButtonLogic.ShouldShow(MaximizeMode.Native, Ok()));
        Assert.False(CaptionButtonLogic.ShouldShow(MaximizeMode.Off, Ok()));
    }

    [Fact]
    public void Hidden_when_any_condition_fails()
    {
        CaptionFacts[] cases =
        [
            Ok() with { Manageable = false }, Ok() with { HasMaximizeBox = false }, Ok() with { Minimized = true },
            Ok() with { HotkeyZoomed = true }, Ok() with { Fullscreen = true }, Ok() with { HasZones = false },
            Ok() with { Paused = true }, Ok() with { Dragging = true }, Ok() with { HiddenForProcess = true },
        ];
        foreach (var f in cases) Assert.False(CaptionButtonLogic.ShouldShow(MaximizeMode.Button, f), f.ToString());
    }

    [Fact]
    public void Narrow_windows_get_no_button_with_dpi_scaled_threshold()
    {
        Assert.True(CaptionButtonLogic.ShouldShow(MaximizeMode.Button, Ok(width: 276)));
        Assert.False(CaptionButtonLogic.ShouldShow(MaximizeMode.Button, Ok(width: 275)));
        Assert.False(CaptionButtonLogic.ShouldShow(MaximizeMode.Button, Ok(width: 400, dpi: 144)));
        Assert.True(CaptionButtonLogic.ShouldShow(MaximizeMode.Button, Ok(width: 414, dpi: 144)));
    }

    [Fact]
    public void Standard_window_uses_dwm_buttons()
    {
        // Explorateur mesuré : visible 1022,242 1424×915 ; DWM 2300,242 146×30 ; Réduire commence à x = 2306.
        var r = CaptionButtonLogic.Place(RectI.FromXYWH(1022, 242, 1424, 915), RectI.FromXYWH(2300, 242, 146, 30), CaptionStyle.Standard, dpi: 96);
        Assert.Equal(RectI.FromXYWH(2260, 242, 46, 30), r);
    }

    [Fact]
    public void Maximized_standard_window_is_clamped_to_visible_top()
    {
        // Agrandie : DWM place le haut des boutons 8 px au-dessus de l'écran.
        var r = CaptionButtonLogic.Place(new RectI(0, 0, 3440, 1392), new RectI(3294, -8, 3440, 22), CaptionStyle.Standard, dpi: 96);
        Assert.Equal(new RectI(3254, 0, 3300, 22), r);
    }

    [Fact]
    public void Chromium_ignores_dwm_and_uses_measured_group()
    {
        // Brave agrandi mesuré : Réduire à x = 3303 (UI Automation) ; DWM annonce 3293..3439, faux.
        var r = CaptionButtonLogic.Place(new RectI(0, 0, 3440, 1392), new RectI(3293, -8, 3439, 22), CaptionStyle.ChromiumBrowser, dpi: 96);
        Assert.Equal(new RectI(3257, 0, 3303, 40), r);
    }

    [Fact]
    public void Missing_or_invalid_dwm_falls_back_to_visible_edge()
    {
        var vis = RectI.FromXYWH(100, 50, 1000, 600);
        var expected = new RectI(1100 - 140 - 46, 50, 1100 - 140, 80);
        Assert.Equal(expected, CaptionButtonLogic.Place(vis, null, CaptionStyle.Standard, dpi: 96));
        Assert.Equal(expected, CaptionButtonLogic.Place(vis, RectI.FromXYWH(1093, 50, 0, 30), CaptionStyle.Standard, dpi: 96)); // largeur nulle
        Assert.Equal(expected, CaptionButtonLogic.Place(vis, RectI.FromXYWH(3000, 50, 146, 30), CaptionStyle.Standard, dpi: 96)); // hors fenêtre
    }

    [Fact]
    public void Button_starts_below_the_top_frame_border()
    {
        // La ligne de 1 px tracée par DWM en haut de la fenêtre reste visible au-dessus du bouton ; le bas ne bouge pas.
        var std = CaptionButtonLogic.Place(RectI.FromXYWH(1022, 242, 1424, 915), RectI.FromXYWH(2300, 242, 146, 30), CaptionStyle.Standard, dpi: 96, border: 1);
        Assert.Equal(RectI.FromXYWH(2260, 243, 46, 29), std);
        var app = CaptionButtonLogic.Place(RectI.FromXYWH(0, 0, 1500, 900), null, CaptionStyle.ChromiumApp, dpi: 96, border: 1);
        Assert.Equal(new RectI(1500 - 137 - 46, 1, 1500 - 137, 34), app);
    }

    [Fact]
    public void Geometry_scales_with_dpi()
    {
        var r = CaptionButtonLogic.Place(RectI.FromXYWH(0, 0, 1500, 900), null, CaptionStyle.ChromiumApp, dpi: 144);
        Assert.Equal(new RectI(1500 - 206 - 69, 0, 1500 - 206, 51), r);
        Assert.Equal(46, CaptionButtonLogic.Scale(46, 0));
    }

    [Theory]
    [InlineData("CabinetWClass", "explorer.exe", CaptionStyle.Standard)]
    [InlineData("Chrome_WidgetWin_1", "brave.exe", CaptionStyle.ChromiumBrowser)]
    [InlineData("Chrome_WidgetWin_1", "MSEDGE.EXE", CaptionStyle.ChromiumBrowser)]
    [InlineData("Chrome_WidgetWin_1", "Antigravity.exe", CaptionStyle.ChromiumApp)]
    [InlineData("Chrome_WidgetWin_0", "Discord.exe", CaptionStyle.ChromiumApp)]
    public void Style_from_class_and_process(string cls, string process, CaptionStyle expected) =>
        Assert.Equal(expected, CaptionButtonLogic.StyleOf(cls, process));

    [Theory]
    [InlineData(false, false, CaptionAction.ZoneMaximize)]
    [InlineData(false, true, CaptionAction.ZoneMaximize)]
    [InlineData(true, true, CaptionAction.ZoneMaximize)] // agrandie sur l'écran entier depuis sa zone : y revenir
    [InlineData(true, false, CaptionAction.RestoreFloating)]
    public void Click_toggles_zone_maximize(bool zoneMax, bool nativeMax, CaptionAction expected) =>
        Assert.Equal(expected, CaptionButtonLogic.OnClick(zoneMax, nativeMax));
}

public class MaximizeModeConfigTests
{
    [Theory]
    [InlineData("""{ "version": 1, "maximizeInZone": false }""", MaximizeMode.Off)]
    [InlineData("""{ "version": 1, "maximizeInZone": true }""", MaximizeMode.Button)]
    [InlineData("""{ "version": 1 }""", MaximizeMode.Button)]
    [InlineData("""{ "gap": 4 }""", MaximizeMode.Button)]
    public void V1_is_migrated_to_maximize_mode(string json, MaximizeMode expected)
    {
        var r = ConfigStore.Parse(json);
        Assert.True(r.Migrated);
        Assert.Equal(2, r.Config.Version);
        Assert.Equal(expected, r.Config.MaximizeMode);
        Assert.DoesNotContain("maximizeInZone", ConfigStore.Serialize(r.Config));
    }

    [Fact]
    public void V2_roundtrip_keeps_mode_and_hidden_list()
    {
        var c = new AppConfig { MaximizeMode = MaximizeMode.Native };
        c.CaptionButtonHiddenFor.Add("Discord.exe");
        var json = ConfigStore.Serialize(c);
        Assert.Contains("\"maximizeMode\": \"Native\"", json);
        var r = ConfigStore.Parse(json);
        Assert.False(r.Migrated);
        Assert.Equal(MaximizeMode.Native, r.Config.MaximizeMode);
        Assert.Equal("Discord.exe", r.Config.CaptionButtonHiddenFor.Single());
        Assert.Null(ConfigStore.Parse("""{ "version": 2, "maximizeInZone": false }""").Config.MaximizeInZone);
    }

    [Fact]
    public void New_default_hotkey_is_not_added_when_already_used_by_a_workspace()
    {
        var c = ConfigStore.Parse("""{ "version": 1, "snapshots": [ { "name": "Travail", "hotkey": "Ctrl+Alt+Win+M" } ] }""").Config;
        Assert.Equal("", c.Hotkeys[HotkeyAction.MaximizeInZone]);
        var d = ConfigStore.Parse("""{ "version": 1, "hotkeys": { "ShowZones": "Ctrl+Alt+Win+M" } }""").Config;
        Assert.Equal("", d.Hotkeys[HotkeyAction.MaximizeInZone]);
    }

    [Fact]
    public void Maximize_in_zone_hotkey_has_default_and_label()
    {
        var c = ConfigStore.Parse("""{ "version": 1 }""").Config;
        Assert.Equal("Ctrl+Alt+Win+M", c.Hotkeys[HotkeyAction.MaximizeInZone]);
        Assert.NotEqual(nameof(HotkeyAction.MaximizeInZone), HotkeyLabels.For(HotkeyAction.MaximizeInZone));
    }

    /// <summary>Fenêtre de droite à gauche : boutons natifs à gauche (Réduire mesuré à [300,161 47x30]).</summary>
    [Fact]
    public void Place_FenetreDeDroiteAGauche() =>
        Assert.Equal(new RectI(347, 161, 393, 190), CaptionButtonLogic.Place(new RectI(207, 160, 833, 513), null, CaptionStyle.Standard, 96, 1, mirrored: true));

    [Fact]
    public void Backdrop_DegradeOuTitre()
    {
        var gradient = Enumerable.Range(0, 1000).Select(i => ((byte)(200 + i / 50), (byte)200, (byte)210)).ToList();
        var (color, busy) = CaptionButtonLogic.Backdrop(gradient);
        Assert.False(busy);
        Assert.Equal((210, 200, 210), (color.R, color.G, color.B));
        // Un titre couvre une petite partie de la surface.
        Assert.True(CaptionButtonLogic.Backdrop([.. gradient.Skip(50), .. Enumerable.Repeat(((byte)0, (byte)0, (byte)0), 50)]).Busy);
    }
}
