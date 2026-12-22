using SplitScreen.Core;

namespace SplitScreen.Core.Tests;

public class UiLogicTests
{
    private const KeyModifiers CAW = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Win;

    [Fact]
    public void Labels_cover_every_action_and_essentials()
    {
        foreach (HotkeyAction a in Enum.GetValues<HotkeyAction>())
            Assert.False(string.IsNullOrWhiteSpace(HotkeyLabels.For(a)));
        Assert.Equal("Envoyer dans la zone 3", HotkeyLabels.For(HotkeyAction.SendToZone3));
        Assert.Equal("Envoyer dans la zone 9", HotkeyLabels.For(HotkeyAction.SendToZone9));
        Assert.Equal(4, HotkeyLabels.Essentials.Count);
        Assert.Equal("99", HotkeyLabels.For((HotkeyAction)99));
    }

    [Theory]
    [InlineData(0x10, true)] [InlineData(0x11, true)] [InlineData(0x12, true)] [InlineData(0x5B, true)]
    [InlineData(0x5C, true)] [InlineData(0xA0, true)] [InlineData(0xA5, true)] [InlineData(0x41, false)] [InlineData(0x0D, false)]
    public void Modifier_keys(int vk, bool expected) => Assert.Equal(expected, HotkeyCapture.IsModifierKey(vk));

    [Fact]
    public void Capture_states()
    {
        Assert.Equal(CaptureState.Empty, HotkeyCapture.FromKeys(KeyModifiers.None, 0x11).State);
        var partial = HotkeyCapture.FromKeys(KeyModifiers.Control | KeyModifiers.Alt, 0x12);
        Assert.Equal(CaptureState.Partial, partial.State);
        Assert.Equal("Ctrl+Alt+…", partial.Display);

        var ok = HotkeyCapture.FromKeys(CAW, 'Z');
        Assert.Equal(CaptureState.Complete, ok.State);
        Assert.Equal("Ctrl+Alt+Win+Z", ok.Display);
        Assert.Equal(new Hotkey(CAW, 'Z'), ok.Hotkey);

        var f5 = HotkeyCapture.FromKeys(KeyModifiers.Alt | KeyModifiers.Shift, 0x74);
        Assert.Equal("Alt+Shift+F5", f5.Display);

        var noMod = HotkeyCapture.FromKeys(KeyModifiers.None, 'A');
        Assert.Equal(CaptureState.Invalid, noMod.State);
        Assert.NotNull(noMod.Error);
        var shiftOnly = HotkeyCapture.FromKeys(KeyModifiers.Shift, 'A');
        Assert.Equal(CaptureState.Invalid, shiftOnly.State);
        Assert.Equal("Shift+…", shiftOnly.Display);

        var oem = HotkeyCapture.FromKeys(CAW, 0xBA); // touche OEM ; non représentable
        Assert.Equal(CaptureState.Invalid, oem.State);
        Assert.Contains("non prise en charge", oem.Error);
    }

    [Fact]
    public void Supported_keys_round_trip()
    {
        foreach (int vk in new[] { 'A', 'Z', '0', '9', 0x70, 0x87, 0x0D, 0x20, 0x25, 0x21, 0x2E, 0x08, 0x09, 0x1B })
        {
            Assert.True(Hotkey.IsSupportedKey(vk), vk.ToString("X"));
            var hk = new Hotkey(CAW, vk);
            Assert.Equal(hk, Hotkey.Parse(hk.ToString()));
        }
        Assert.False(Hotkey.IsSupportedKey(0xBA));
        Assert.False(Hotkey.IsSupportedKey(0x5B));
    }

    [Fact]
    public void Conflicts_with_windows_other_actions_and_snapshots()
    {
        var cfg = new AppConfig();
        var snap = new Snapshot { Name = "Dev", Hotkey = "Ctrl+Alt+Win+F1" };
        cfg.Snapshots.Add(snap);

        var zoom = Hotkey.Parse(cfg.Hotkeys[HotkeyAction.ZoomWindow])!.Value;
        Assert.Empty(HotkeyConflicts.Find(cfg, zoom, HotkeyAction.ZoomWindow, null));
        var dup = HotkeyConflicts.Find(cfg, zoom, HotkeyAction.ShowZones, null);
        Assert.Single(dup);
        Assert.Contains("Fenêtre active", dup[0]);

        var f1 = Hotkey.Parse("Ctrl+Alt+Win+F1")!.Value;
        Assert.Contains("Dev", Assert.Single(HotkeyConflicts.Find(cfg, f1, HotkeyAction.ShowZones, null)));
        Assert.Empty(HotkeyConflicts.Find(cfg, f1, null, snap));

        var reserved = Hotkey.Parse("Ctrl+Win+Left")!.Value;
        Assert.Contains("Windows", Assert.Single(HotkeyConflicts.Find(cfg, reserved, HotkeyAction.MoveLeft, null, HostOs.Windows)));
    }

    [Fact]
    public void Rule_validation()
    {
        Assert.Empty(RuleLogic.Validate(new WindowRule { Process = "outlook.exe", Zones = [1, 2] }));
        Assert.Single(RuleLogic.Validate(new WindowRule { Process = " " }));
        Assert.Single(RuleLogic.Validate(new WindowRule { Process = @"C:\x\outlook.exe" }));
        Assert.Single(RuleLogic.Validate(new WindowRule { Process = "a.exe", Monitor = 0 }));
        Assert.Single(RuleLogic.Validate(new WindowRule { Process = "a.exe", Zones = [] }));
        Assert.Single(RuleLogic.Validate(new WindowRule { Process = "a.exe", Zones = [0] }));
        Assert.Empty(RuleLogic.Validate(new WindowRule { Process = "a.exe", Action = RuleAction.Ignore, Zones = [], Monitor = 0 }));
    }

    [Fact]
    public void Rule_deleted_during_its_edit_does_not_overwrite_another()
    {
        var cfg = new AppConfig { Rules = [new() { Process = "a.exe" }, new() { Process = "b.exe" }] };
        var edited = RuleLogic.Store(cfg, cfg.Rules[0], new WindowRule { Process = "a2.exe" });
        Assert.Equal(["a2.exe", "b.exe"], cfg.Rules.Select(r => r.Process));
        Assert.Same(cfg.Rules[0], edited);
        cfg.Rules.RemoveAt(0); // supprimée depuis le menu de l'icône
        Assert.Null(RuleLogic.Store(cfg, edited, new WindowRule { Process = "a3.exe" }));
        Assert.Equal("b.exe", cfg.Rules.Single().Process);
        Assert.Same(RuleLogic.Store(cfg, null, new WindowRule { Process = "c.exe" }), cfg.Rules[1]);
    }

    [Fact]
    public void Rule_description_clone_and_normalize()
    {
        var r = new WindowRule { Process = "code.exe", ClassName = "Chrome_WidgetWin_1", TitleContains = "projet", Monitor = 2, Zones = [1, 2], Maximize = true };
        Assert.Equal("code.exe [Chrome_WidgetWin_1] « projet » → écran 2, zone 1+2 (agrandie)", RuleLogic.Describe(r));
        Assert.Equal("Écran 2, zone 1+2, agrandie", RuleLogic.ActionText(r));
        var ign = new WindowRule { Process = "obs64.exe", Action = RuleAction.Ignore };
        Assert.Equal("obs64.exe : ignorée", RuleLogic.Describe(ign));
        Assert.Equal("Ne jamais gérer", RuleLogic.ActionText(ign));

        var c = RuleLogic.Clone(r);
        c.Zones.Add(3);
        Assert.Equal(2, r.Zones.Count);
        Assert.Equal(r.TitleContains, c.TitleContains);

        Assert.Equal("Outlook.exe", RuleLogic.NormalizeProcess(" Outlook ", HostOs.Windows));
        Assert.Equal("a.EXE", RuleLogic.NormalizeProcess("a.EXE", HostOs.Windows));
        Assert.Equal("", RuleLogic.NormalizeProcess("  "));
    }

    [Fact]
    public void Layout_duplicate_rename_remove()
    {
        var cfg = new AppConfig();
        Assert.Equal("Ma disposition", LayoutOps.UniqueName(" ", []));
        Assert.Equal("X (3)", LayoutOps.UniqueName("X", ["x", "X (2)"]));

        var copy = LayoutOps.Duplicate(cfg, "grid2x2");
        Assert.StartsWith("custom-", copy.Id);
        Assert.Equal("Copie de 4 quarts (2×2)", copy.Name);
        Assert.True(LayoutOps.IsCustom(cfg, copy.Id));
        Assert.False(LayoutOps.IsCustom(cfg, "grid2x2"));
        Assert.Equal("Copie de 4 quarts (2×2) (2)", LayoutOps.Duplicate(cfg, "grid2x2").Name);
        Assert.Throws<ArgumentException>(() => LayoutOps.Duplicate(cfg, "inconnue"));

        Assert.True(LayoutOps.Rename(cfg, copy.Id, " Bureau "));
        Assert.Equal("Bureau", cfg.FindLayout(copy.Id)!.Name);
        Assert.False(LayoutOps.Rename(cfg, "grid2x2", "x"));
        Assert.False(LayoutOps.Rename(cfg, copy.Id, ""));

        cfg.DefaultLayoutId = copy.Id;
        cfg.SetLayout("set", "m1", copy.Id);
        cfg.SetLayout("set", "m2", "cols2");
        Assert.Equal(1, LayoutOps.Remove(cfg, copy.Id));
        Assert.Equal("grid2x2", cfg.DefaultLayoutId);
        Assert.False(cfg.MonitorSets["set"].ContainsKey("m1"));
        Assert.Equal("cols2", cfg.MonitorSets["set"]["m2"]);
        Assert.Equal(0, LayoutOps.Remove(cfg, copy.Id));
    }

    [Fact]
    public void Snapshot_ops()
    {
        var cfg = new AppConfig();
        var a = new Snapshot { Name = "Dev", Hotkey = "Ctrl+Alt+Win+F1" };
        SnapshotOps.AddOrReplace(cfg, a);
        Assert.True(SnapshotOps.NameTaken(cfg, " dev "));
        Assert.False(SnapshotOps.NameTaken(cfg, "dev", a));
        var b = new Snapshot { Name = "DEV" };
        SnapshotOps.AddOrReplace(cfg, b);
        Assert.Single(cfg.Snapshots);
        Assert.Equal("Ctrl+Alt+Win+F1", cfg.Snapshots[0].Hotkey); // raccourci conservé au remplacement

        Assert.Equal("zone 1+2, agrandie", SnapshotOps.Placement(new SnapshotEntry { Zones = [0, 1], Maximized = true }));
        Assert.Equal("agrandie", SnapshotOps.Placement(new SnapshotEntry { Maximized = true }));
        Assert.Equal("libre 800×600 en 10,20", SnapshotOps.Placement(new SnapshotEntry { Rect = RectI.FromXYWH(10, 20, 800, 600) }));
        Assert.Equal("libre", SnapshotOps.Placement(new SnapshotEntry()));
    }

    [Fact]
    public void Preview_fit_keeps_proportions_and_centers()
    {
        // Écran 5120×1440 à droite d'un écran vertical 1050×1680.
        var big = new RectI(0, 0, 5120, 1440);
        var tall = new RectI(-1050, 0, 0, 1680);
        var t = PreviewTransform.Fit([big, tall], 620, 200, 10);
        var a = t.Apply(big);
        var b = t.Apply(tall);
        Assert.Equal(b.Right, a.Left);           // contigus
        Assert.True(a.Right <= 610 && b.Left >= 10);
        Assert.True(Math.Abs(a.Width / (double)a.Height - 5120 / 1440.0) < 0.05);
        Assert.Equal(10, b.Left);                // limité par la largeur : touche la marge gauche…
        Assert.Equal(610, a.Right);              // … et la marge droite
        Assert.Equal(200 - b.Bottom, b.Top);     // centré verticalement
        var (x, y) = t.Unapply(a.Left + 1, a.Top + 1);
        Assert.InRange(x, -5, 30);
        Assert.InRange(y, -5, 30);

        var empty = PreviewTransform.Fit([], 100, 100, 4);
        Assert.Equal(1, empty.Scale);
        Assert.Equal(new RectI(4, 4, 14, 14), empty.Apply(new RectI(0, 0, 10, 10)));
    }

    [Fact]
    public void Ui_state_parse_and_restore()
    {
        Assert.Equal("home", UiState.Parse(null).Page);
        Assert.Equal("home", UiState.Parse("{ pas du json").Page);
        Assert.Equal("home", UiState.Parse("null").Page);
        var s = new UiState { X = 100, Y = 50, Width = 900, Height = 600, Page = "rules", Maximized = true };
        var back = UiState.Parse(s.Serialize());
        Assert.Equal("rules", back.Page);
        Assert.True(back.Maximized);
        Assert.Equal(900, back.Width);

        var screens = new[] { new RectI(0, 0, 1920, 1040) };
        Assert.Equal(RectI.FromXYWH(100, 50, 900, 600), back.RestorableBounds(screens, 600, 400));
        Assert.Null(back.RestorableBounds(screens, 1000, 400));                 // trop petite
        Assert.Null(new UiState { X = 5000, Y = 0, Width = 900, Height = 600 }.RestorableBounds(screens, 600, 400)); // hors écran
    }
}
