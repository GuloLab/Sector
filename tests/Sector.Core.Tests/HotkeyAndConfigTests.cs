using Sector.Core;

namespace Sector.Core.Tests;

public class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Win+Enter", KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Win, 0x0D)]
    [InlineData("ctrl + alt + win + z", KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Win, 'Z')]
    [InlineData("Maj+Windows+Left", KeyModifiers.Shift | KeyModifiers.Win, 0x25)]
    [InlineData("Control+F12", KeyModifiers.Control, 0x7B)]
    [InlineData("Alt+7", KeyModifiers.Alt, '7')]
    [InlineData("PageDown", KeyModifiers.None, 0x22)]
    public void Parse_valid(string text, KeyModifiers mods, int vk)
    {
        Assert.Equal(new Hotkey(mods, vk), Hotkey.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+A")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+Ü")]
    [InlineData("Ctrl+Fx")]
    public void Parse_invalid(string? text) => Assert.Null(Hotkey.Parse(text));

    [Fact]
    public void Roundtrip_all_defaults()
    {
        foreach (var (_, text) in DefaultHotkeys.Create())
        {
            var h = Hotkey.Parse(text)!.Value;
            Assert.Equal(h, Hotkey.Parse(h.ToString()));
            Assert.False(Hotkey.IsKnownWindowsShortcut(h), text);
        }
    }

    [Theory]
    [InlineData("Shift+Space")]
    [InlineData("Escape")]
    [InlineData("Tab")]
    [InlineData("Home")]
    [InlineData("End")]
    [InlineData("Insert")]
    [InlineData("Delete")]
    [InlineData("Backspace")]
    [InlineData("F1")]
    public void ToString_roundtrip_named_keys(string text)
    {
        var h = Hotkey.Parse(text)!.Value;
        Assert.Equal(h, Hotkey.Parse(h.ToString()));
    }

    [Theory]
    [InlineData("Ctrl+Win+Left")]
    [InlineData("Ctrl+Win+Enter")]
    [InlineData("Ctrl+Alt+Shift+Win+W")]
    [InlineData("Win+Up")]
    [InlineData("Shift+Win+Right")]
    [InlineData("Ctrl+Alt+Win+Tab")]
    public void Detects_windows_shortcuts(string text) => Assert.True(Hotkey.IsKnownWindowsShortcut(Hotkey.Parse(text)!.Value));

    [Fact]
    public void Fallback_uses_alt_shift_win()
    {
        var f = Hotkey.Parse("Ctrl+Alt+Win+Z")!.Value.Fallback();
        Assert.Equal("Alt+Shift+Win+Z", f.ToString());
    }

    [Fact]
    public void Defaults_cover_every_action()
    {
        var d = DefaultHotkeys.Create();
        foreach (HotkeyAction a in Enum.GetValues<HotkeyAction>()) Assert.True(d.ContainsKey(a), a.ToString());
    }
}

public class ConfigTests
{
    [Fact]
    public void Empty_or_null_gives_defaults()
    {
        var r = ConfigStore.Parse(null);
        Assert.True(r.Migrated);
        Assert.Equal(AppConfig.CurrentVersion, r.Config.Version);
        Assert.Equal("grid2x2", r.Config.DefaultLayoutId);
    }

    [Fact]
    public void Roundtrip_preserves_everything()
    {
        var c = new AppConfig { Gap = 12 };
        c.SetLayout("A|B", "A", "cols3");
        c.SetLayout("A|B", "B", "mine");
        c.CustomLayouts.Add(new LayoutDefinition("mine", "Mienne", [new NormRect(0, 0, 0.3, 1), new NormRect(0.3, 0, 0.7, 1)]));
        c.IgnoredProcesses.Add("obs64.exe");
        c.Rules.Add(new WindowRule { Process = "outlook.exe", Monitor = 2, Zones = [1, 2], Maximize = true });
        c.Snapshots.Add(new Snapshot { Name = "Dev", Entries = [new SnapshotEntry { Process = "code.exe", ClassName = "Chrome_WidgetWin_1", Zones = [0], Rect = new RectI(1, 2, 3, 4) }] });

        var json = ConfigStore.Serialize(c);
        Assert.Contains("\"ZoomWindow\": \"Ctrl+Alt+Win+Enter\"", json);
        Assert.DoesNotContain("isFull", json);
        Assert.DoesNotContain("centerX", json);

        var r = ConfigStore.Parse(json);
        Assert.False(r.Migrated);
        Assert.Empty(r.Warnings);
        var d = r.Config;
        Assert.Equal(12, d.Gap);
        Assert.Equal("cols3", d.LayoutIdFor("A|B", "A"));
        Assert.Equal("mine", d.LayoutIdFor("A|B", "B"));
        Assert.Equal(2, d.FindLayout("mine")!.Zones.Count);
        Assert.Equal("obs64.exe", d.IgnoredProcesses.Single());
        Assert.Equal([1, 2], d.Rules.Single().Zones);
        Assert.Equal(RuleAction.Zone, d.Rules.Single().Action);
        Assert.Equal(new RectI(1, 2, 3, 4), d.Snapshots.Single().Entries.Single().Rect);
    }

    [Fact]
    public void LayoutIdFor_falls_back_to_default_then_full()
    {
        var c = new AppConfig();
        Assert.Equal("grid2x2", c.LayoutIdFor("k", "m"));
        c.SetLayout("k", "m", "deleted-layout");
        Assert.Equal("grid2x2", c.LayoutIdFor("k", "m"));
        c.DefaultLayoutId = "also-missing";
        Assert.Equal(LayoutDefinition.FullId, c.LayoutIdFor("k", "m"));
        Assert.Null(c.FindLayout(null));
        Assert.Equal(LayoutTemplates.All.Count, c.AllLayouts().Count);
    }

    [Fact]
    public void Migrates_v0_and_fills_missing_hotkeys()
    {
        var r = ConfigStore.Parse("""{ "gap": 4, "hotkeys": { "ZoomWindow": "Ctrl+Alt+Win+F1" }, }""");
        Assert.True(r.Migrated);
        Assert.Equal(2, r.Config.Version);
        Assert.Equal(4, r.Config.Gap);
        Assert.Equal("Ctrl+Alt+Win+F1", r.Config.Hotkeys[HotkeyAction.ZoomWindow]);
        Assert.Equal("Ctrl+Alt+Win+Z", r.Config.Hotkeys[HotkeyAction.ToggleZones]);
    }

    [Fact]
    public void Newer_version_is_accepted_with_warning()
    {
        var r = ConfigStore.Parse("""{ "version": 99, "unknownField": true }""");
        Assert.True(r.Migrated);
        Assert.Equal(AppConfig.CurrentVersion, r.Config.Version);
        Assert.Contains(r.Warnings, w => w.Contains("99"));
    }

    [Fact]
    public void Invalid_values_are_sanitized()
    {
        var json = """
        {
          "version": 1, "gap": 999, "dragModifier": " ",
          "hotkeys": { "ToggleZones": "Hyper+Q" },
          "customLayouts": [
            { "id": "bad", "name": "Bad", "zones": [ { "x": 0, "y": 0, "w": 0.7, "h": 1 }, { "x": 0.5, "y": 0, "w": 0.5, "h": 1 } ] },
            { "id": "grid2x2", "name": "Réservé", "zones": [ { "x": 0, "y": 0, "w": 1, "h": 1 } ] }
          ],
          "rules": [ { "process": "" }, { "process": "a.exe", "action": "Ignore" } ]
        }
        """;
        var r = ConfigStore.Parse(json);
        Assert.Equal(100, r.Config.Gap);
        Assert.Equal("Shift", r.Config.DragModifier);
        Assert.Equal("", r.Config.Hotkeys[HotkeyAction.ToggleZones]);
        Assert.Empty(r.Config.CustomLayouts);
        Assert.Equal(3, r.Warnings.Count);
        Assert.Equal(RuleAction.Ignore, r.Config.Rules.Single().Action);
    }

    [Fact]
    public void Garbage_json_gives_defaults_with_warning()
    {
        var r = ConfigStore.Parse("{ not json");
        Assert.True(r.Migrated);
        Assert.Single(r.Warnings);
        Assert.Equal(8, r.Config.Gap);
        Assert.Single(ConfigStore.Parse("null").Warnings);
    }

    /// <summary>Retour à une version antérieure, ou faute de frappe : seule la partie en cause est perdue.</summary>
    [Theory]
    [InlineData("\"hotkeys\": { \"Futur\": \"Ctrl+Alt+Win+W\", \"ZoomWindow\": \"Ctrl+Alt+Win+F1\" }", "hotkeys.Futur")]
    [InlineData("\"maximizeMode\": \"Futur\"", "maximizeMode")]
    [InlineData("\"gap\": \"3\"", "gap")]
    [InlineData("\"version\": \"2\"", "version")]
    [InlineData("\"rules\": [ { \"process\": \"a.exe\", \"action\": \"Futur\" }, { \"process\": \"b.exe\" } ]", "rules[0]")]
    [InlineData("\"snapshots\": [ { \"name\": null } ]", "snapshots[0]")]
    [InlineData("\"customLayouts\": [ { \"id\": \"x\", \"name\": \"X\" } ]", "customLayouts")]
    public void Unknown_value_loses_nothing_else(string part, string named)
    {
        string version = part.Contains("version") ? "" : "\"version\": 2, ";
        var r = ConfigStore.Parse($$"""{ {{version}}"ignoredProcesses": ["obs64.exe"], {{part}} }""");
        Assert.Null(r.Error);
        Assert.EndsWith(" " + named, Assert.Single(r.Warnings));
        Assert.Equal("obs64.exe", r.Config.IgnoredProcesses.Single());
        if (named.StartsWith("hotkeys")) Assert.Equal("Ctrl+Alt+Win+F1", r.Config.Hotkeys[HotkeyAction.ZoomWindow]);
        if (named.StartsWith("rules")) Assert.Equal("b.exe", r.Config.Rules.Single().Process);
    }

    [Fact]
    public void Null_elements_are_dropped()
    {
        foreach (int version in new[] { 1, 2 })
        {
            var c = ConfigStore.Parse($$"""
                { "version": {{version}}, "gap": 4, "rules": [null], "snapshots": [null, { "name": "A", "entries": [null] }], "customLayouts": [null],
                  "ignoredProcesses": [null], "captionButtonHiddenFor": [null], "monitorSets": { "k": null }, "hotkeys": { "ToggleZones": null } }
                """).Config;
            Assert.Equal(4, c.Gap);
            Assert.Empty(c.Rules);
            Assert.Empty(c.Snapshots.Single().Entries);
            Assert.Empty(c.CustomLayouts);
            Assert.Empty(c.IgnoredProcesses);
            Assert.Empty(c.CaptionButtonHiddenFor);
            Assert.Equal("grid2x2", c.LayoutIdFor("k", "m"));
            Assert.Equal("", c.Hotkeys[HotkeyAction.ToggleZones]);
        }
    }

    [Theory, InlineData("{ \"version\": 2, \"gap\": 3,, }"), InlineData(""), InlineData("{ \"gap\": 1, \"gap\": \"x\" }")]
    public void Unreadable_file_uses_the_backup_and_is_kept(string broken)
    {
        var dir = Directory.CreateTempSubdirectory("ss-test-").FullName;
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, broken);
            Assert.Equal(8, ConfigStore.Load(path).Config.Gap); // sans copie de secours : valeurs par défaut
            ConfigStore.Save(path + ".bak", new AppConfig { Gap = 3 });
            var r = ConfigStore.Load(path);
            Assert.NotNull(r.Error);
            Assert.True(r.Migrated);
            Assert.Equal(3, r.Config.Gap);
            // Même après deux enregistrements, qui remplacent le fichier puis la copie de secours.
            ConfigStore.Save(path, r.Config);
            ConfigStore.Save(path, r.Config);
            Assert.Equal(broken, File.ReadAllText(Assert.Single(Directory.GetFiles(dir, "config.json.*-*.bak"))));
            Assert.Empty(ConfigStore.Load(path).Warnings);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Save_is_atomic_and_keeps_backup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ss-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "sub", "config.json");
            Assert.Equal(8, ConfigStore.Load(path).Config.Gap); // absent → défauts
            ConfigStore.Save(path, new AppConfig { Gap = 3 });
            ConfigStore.Save(path, new AppConfig { Gap = 5 });
            Assert.Equal(5, ConfigStore.Load(path).Config.Gap);
            Assert.Equal(3, ConfigStore.Parse(File.ReadAllText(path + ".bak")).Config.Gap);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void MigrateLegacyConfig_copies_settings_without_deleting_old_folder()
    {
        var root = Directory.CreateTempSubdirectory("sector-mig-").FullName;
        try
        {
            var legacyDir = Directory.CreateDirectory(Path.Combine(root, "SplitScreen")).FullName;
            var targetDir = Path.Combine(root, "Sector");
            var legacyConfig = Path.Combine(legacyDir, "config.json");
            var targetConfig = Path.Combine(targetDir, "config.json");

            // Absent des deux côtés : aucune migration
            Assert.False(ConfigStore.MigrateLegacyConfig(targetConfig, legacyConfig));

            // Présent dans SplitScreen uniquement : migration et conservation de l'ancien dossier
            File.WriteAllText(legacyConfig, "{\"gap\": 12}");
            File.WriteAllText(Path.Combine(legacyDir, "ui-state.json"), "{\"page\": \"hotkeys\"}");
            File.WriteAllText(Path.Combine(legacyDir, "wallpaper-state.json"), "{}");
            Assert.True(ConfigStore.MigrateLegacyConfig(targetConfig, legacyConfig));
            Assert.Equal("{\"gap\": 12}", File.ReadAllText(targetConfig));
            Assert.Equal("{\"page\": \"hotkeys\"}", File.ReadAllText(Path.Combine(targetDir, "ui-state.json")));
            Assert.Equal("{}", File.ReadAllText(Path.Combine(targetDir, "wallpaper-state.json")));
            Assert.True(File.Exists(legacyConfig));

            // Déjà présent dans Sector : ne jamais écraser
            File.WriteAllText(legacyConfig, "{\"gap\": 99}");
            Assert.False(ConfigStore.MigrateLegacyConfig(targetConfig, legacyConfig));
            Assert.Equal("{\"gap\": 12}", File.ReadAllText(targetConfig));
        }
        finally { Directory.Delete(root, true); }
    }
}
