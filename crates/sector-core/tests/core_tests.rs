use sector_core::*;
use std::collections::{BTreeMap, HashMap, HashSet};
use std::fs;
use std::path::PathBuf;
use std::time::{Duration, Instant};

fn root_dir() -> PathBuf {
    PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .parent()
        .unwrap()
        .parent()
        .unwrap()
        .to_path_buf()
}

// ── AdminTask & Startup ──

#[test]
fn only_program_files_is_protected() {
    let folders = [r"C:\Program Files", r"C:\Program Files (x86)\", ""];
    assert!(AdminTask::is_protected(r"C:\Program Files\Sector\Sector.exe", &folders));
    assert!(AdminTask::is_protected(r"c:\program files (x86)\Sector.exe", &folders));
    assert!(!AdminTask::is_protected(r"C:\Program Files Perso\Sector.exe", &folders));
    assert!(!AdminTask::is_protected(r"C:\Users\A\Downloads\Sector.exe", &folders));
    assert!(!AdminTask::is_protected(r"D:\Program Files\Sector.exe", &folders));
}

#[test]
fn window_opens_unless_started_at_logon() {
    assert!(Startup::opens_window(false, false, false, false, true));
    assert!(!Startup::opens_window(false, true, false, false, true));
    assert!(Startup::opens_window(false, true, false, false, false));
    assert!(!Startup::opens_window(false, false, true, false, true));
    assert!(Startup::opens_window(true, false, true, false, true));
    assert!(!Startup::opens_window(false, false, false, true, true));
}

#[test]
fn task_definition_is_escaped_and_never_stops_app() {
    let xml = AdminTask::xml(r"C:\Program Files\A & B\Sector.exe", r"PC\Zoé");
    assert!(xml.contains(r"C:\Program Files\A &amp; B\Sector.exe"));
    assert!(xml.contains("<Arguments>--startup</Arguments>"));
    assert!(xml.contains(r"<UserId>PC\Zoé</UserId>"));
    assert!(xml.contains("<RunLevel>HighestAvailable</RunLevel>"));
    assert!(xml.contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>"));
    assert!(xml.contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"));
    assert!(xml.contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>"));
}

// ── CaptionButton ──

fn caption_ok(width: i32, dpi: i32) -> CaptionFacts {
    CaptionFacts {
        manageable: true,
        has_maximize_box: true,
        minimized: false,
        hotkey_zoomed: false,
        fullscreen: false,
        has_zones: true,
        paused: false,
        dragging: false,
        hidden_for_process: false,
        visible_width: width,
        dpi,
    }
}

#[test]
fn caption_shown_only_in_button_mode() {
    assert!(CaptionButtonLogic::should_show(MaximizeMode::Button, caption_ok(1200, 96)));
    assert!(!CaptionButtonLogic::should_show(MaximizeMode::Native, caption_ok(1200, 96)));
    assert!(!CaptionButtonLogic::should_show(MaximizeMode::Off, caption_ok(1200, 96)));
}

#[test]
fn caption_hidden_when_any_condition_fails() {
    let base = caption_ok(1200, 96);
    let cases = [
        CaptionFacts { manageable: false, ..base },
        CaptionFacts { has_maximize_box: false, ..base },
        CaptionFacts { minimized: true, ..base },
        CaptionFacts { hotkey_zoomed: true, ..base },
        CaptionFacts { fullscreen: true, ..base },
        CaptionFacts { has_zones: false, ..base },
        CaptionFacts { paused: true, ..base },
        CaptionFacts { dragging: true, ..base },
        CaptionFacts { hidden_for_process: true, ..base },
    ];
    for f in cases {
        assert!(!CaptionButtonLogic::should_show(MaximizeMode::Button, f));
    }
}

#[test]
fn caption_narrow_windows_dpi_scaled() {
    assert!(CaptionButtonLogic::should_show(MaximizeMode::Button, caption_ok(276, 96)));
    assert!(!CaptionButtonLogic::should_show(MaximizeMode::Button, caption_ok(275, 96)));
    assert!(!CaptionButtonLogic::should_show(MaximizeMode::Button, caption_ok(400, 144)));
    assert!(CaptionButtonLogic::should_show(MaximizeMode::Button, caption_ok(414, 144)));
}

#[test]
fn caption_placement_cases() {
    // Explorateur mesuré
    let r = CaptionButtonLogic::place(
        RectI::from_xywh(1022, 242, 1424, 915),
        Some(RectI::from_xywh(2300, 242, 146, 30)),
        CaptionStyle::Standard,
        96,
        0,
        false,
    );
    assert_eq!(r, RectI::from_xywh(2260, 242, 46, 30));

    // Agrandie : haut borné au haut visible
    let r = CaptionButtonLogic::place(
        RectI::new(0, 0, 3440, 1392),
        Some(RectI::new(3294, -8, 3440, 22)),
        CaptionStyle::Standard,
        96,
        0,
        false,
    );
    assert_eq!(r, RectI::new(3254, 0, 3300, 22));

    // Chromium ignore DWM
    let r = CaptionButtonLogic::place(
        RectI::new(0, 0, 3440, 1392),
        Some(RectI::new(3293, -8, 3439, 22)),
        CaptionStyle::ChromiumBrowser,
        96,
        0,
        false,
    );
    assert_eq!(r, RectI::new(3257, 0, 3303, 40));

    // DWM manquant ou invalide
    let vis = RectI::from_xywh(100, 50, 1000, 600);
    let expected = RectI::new(1100 - 140 - 46, 50, 1100 - 140, 80);
    assert_eq!(CaptionButtonLogic::place(vis, None, CaptionStyle::Standard, 96, 0, false), expected);
    assert_eq!(
        CaptionButtonLogic::place(vis, Some(RectI::from_xywh(1093, 50, 0, 30)), CaptionStyle::Standard, 96, 0, false),
        expected
    );
    assert_eq!(
        CaptionButtonLogic::place(vis, Some(RectI::from_xywh(3000, 50, 146, 30)), CaptionStyle::Standard, 96, 0, false),
        expected
    );

    // Bordure haute DWM
    let std = CaptionButtonLogic::place(
        RectI::from_xywh(1022, 242, 1424, 915),
        Some(RectI::from_xywh(2300, 242, 146, 30)),
        CaptionStyle::Standard,
        96,
        1,
        false,
    );
    assert_eq!(std, RectI::from_xywh(2260, 243, 46, 29));
    let app = CaptionButtonLogic::place(
        RectI::from_xywh(0, 0, 1500, 900),
        None,
        CaptionStyle::ChromiumApp,
        96,
        1,
        false,
    );
    assert_eq!(app, RectI::new(1500 - 137 - 46, 1, 1500 - 137, 34));

    // DPI 144 & DPI 0
    let scaled = CaptionButtonLogic::place(
        RectI::from_xywh(0, 0, 1500, 900),
        None,
        CaptionStyle::ChromiumApp,
        144,
        0,
        false,
    );
    assert_eq!(scaled, RectI::new(1500 - 206 - 69, 0, 1500 - 206, 51));
    assert_eq!(CaptionButtonLogic::scale(46, 0), 46);

    // RTL
    assert_eq!(
        CaptionButtonLogic::place(RectI::new(207, 160, 833, 513), None, CaptionStyle::Standard, 96, 1, true),
        RectI::new(347, 161, 393, 190)
    );
}

#[test]
fn caption_style_and_click_and_backdrop() {
    assert_eq!(CaptionButtonLogic::style_of("CabinetWClass", "explorer.exe"), CaptionStyle::Standard);
    assert_eq!(CaptionButtonLogic::style_of("Chrome_WidgetWin_1", "brave.exe"), CaptionStyle::ChromiumBrowser);
    assert_eq!(CaptionButtonLogic::style_of("Chrome_WidgetWin_1", "MSEDGE.EXE"), CaptionStyle::ChromiumBrowser);
    assert_eq!(CaptionButtonLogic::style_of("Chrome_WidgetWin_1", "Antigravity.exe"), CaptionStyle::ChromiumApp);
    assert_eq!(CaptionButtonLogic::style_of("Chrome_WidgetWin_0", "Discord.exe"), CaptionStyle::ChromiumApp);

    assert_eq!(CaptionButtonLogic::on_click(false, false), CaptionAction::ZoneMaximize);
    assert_eq!(CaptionButtonLogic::on_click(false, true), CaptionAction::ZoneMaximize);
    assert_eq!(CaptionButtonLogic::on_click(true, true), CaptionAction::ZoneMaximize);
    assert_eq!(CaptionButtonLogic::on_click(true, false), CaptionAction::RestoreFloating);

    let gradient: Vec<(u8, u8, u8)> = (0..1000).map(|i| ((200 + i / 50) as u8, 200, 210)).collect();
    let (color, busy) = CaptionButtonLogic::backdrop(&gradient);
    assert!(!busy);
    assert_eq!(color, (210, 200, 210));
    let mut with_title: Vec<(u8, u8, u8)> = gradient[50..].to_vec();
    with_title.extend(std::iter::repeat_n((0u8, 0u8, 0u8), 50));
    assert!(CaptionButtonLogic::backdrop(&with_title).1);
}

// ── DesignLogic ──

#[test]
fn design_keycaps_groups_search_contrast() {
    assert_eq!(HotkeyLabels::key_caps("Ctrl+Alt+Win+Left", None), vec!["Mod", "←"]);
    assert_eq!(HotkeyLabels::key_caps("Ctrl+Alt+Win+Enter", None), vec!["Mod", "Entrée"]);
    assert_eq!(HotkeyLabels::key_caps("Alt+Shift+Win+PageDown", Some(HostOs::Windows)), vec!["Alt", "Maj", "Win", "Pg↓"]);
    assert_eq!(HotkeyLabels::key_caps("Alt+Shift+Win+PageDown", Some(HostOs::Linux)), vec!["Alt", "Maj", "Super", "Pg↓"]);
    assert!(HotkeyLabels::key_caps("", None).is_empty());

    let groups = HotkeyLabels::groups();
    for &a in HotkeyAction::ALL {
        assert!(groups.contains(&HotkeyLabels::group_of(a)));
    }
    assert_eq!(HotkeyLabels::group_of(HotkeyAction::MaximizeInZone), "Fenêtre active");
    assert_eq!(HotkeyLabels::group_of(HotkeyAction::SendToZone5), "Déplacer la fenêtre");
    assert_eq!(HotkeyLabels::group_of(HotkeyAction::PreviousLayout), "Zones et dispositions");

    let entries = vec![
        SearchEntry::new("Marge entre zones", "screens"),
        SearchEntry::new("Démarrer avec Windows", "options"),
        SearchEntry::new("Applications ignorées", "rules"),
        SearchEntry::new("Bouton Agrandir des fenêtres", "options"),
    ];
    assert_eq!(SettingsSearch::find("demarrer", &entries)[0].page, "options");
    assert_eq!(SettingsSearch::find("IGNORÉ", &entries)[0].page, "rules");
    assert_eq!(SettingsSearch::find("ag", &entries)[0].text, "Bouton Agrandir des fenêtres");
    assert!(SettingsSearch::find("   ", &entries).is_empty());
    assert!(SettingsSearch::find("introuvable", &entries).is_empty());

    assert!((ColorContrast::ratio(0, 0, 0, 255, 255, 255) - 21.0).abs() < 0.1);
    assert!((ColorContrast::ratio(90, 90, 90, 90, 90, 90) - 1.0).abs() < 0.01);
    assert!(ColorContrast::ratio(0x0F, 0x76, 0x6E, 0xFF, 0xFF, 0xFF) >= 4.5);
    assert!(ColorContrast::ratio(0x2D, 0xD4, 0xBF, 0x11, 0x13, 0x15) >= 4.5);
}

// ── Geometry & Layouts ──

#[test]
fn geometry_basics_and_thickness() {
    let r = RectI::from_xywh(10, 20, 100, 50);
    assert_eq!(r, RectI::new(10, 20, 110, 70));
    assert_eq!(r.width(), 100);
    assert_eq!(r.height(), 50);
    assert_eq!(r.area(), 5000);
    assert_eq!(r.center_x(), 60.0);
    assert_eq!(r.center_y(), 45.0);
    assert!(r.contains(10, 20));
    assert!(!r.contains(110, 20));
    assert_eq!(r.to_string(), "[10,20 100x50]");

    let a = RectI::new(0, 0, 100, 100);
    let b = RectI::new(50, 50, 150, 150);
    assert_eq!(a.intersect(b), RectI::new(50, 50, 100, 100));
    assert!(a.intersects(b));
    assert_eq!(a.intersect(RectI::new(200, 200, 300, 300)), RectI::default());
    assert_eq!(a.union(b), RectI::new(0, 0, 150, 150));
    assert_eq!(RectI::default().union(a), a);
    assert_eq!(a.inflate(Thickness::new(7, 0, 7, 7)), RectI::new(-7, 0, 107, 107));
    assert_eq!(a.offset(5, -5), RectI::new(5, -5, 105, 95));
    assert!(a.nearly_equals(RectI::new(1, -1, 101, 99), 1));
    assert!(!a.nearly_equals(RectI::new(2, 0, 100, 100), 1));
    assert!(!a.nearly_equals(RectI::new(1, 0, 100, 100), 0));

    let t = Thickness::between(RectI::new(-8, -8, 1928, 1048), RectI::new(0, 0, 1920, 1040));
    assert_eq!(t, Thickness::new(8, 8, 8, 8));
    assert!(t.is_within(8));
    assert!(!t.is_within(7));
    assert_eq!(Thickness::new(-1, 2, -5, 3).clamp_non_negative(), Thickness::new(0, 2, 0, 3));
}

#[test]
fn layout_templates_and_calculator() {
    let work = RectI::new(0, 0, 1920, 1040);
    let all = LayoutTemplates::all();
    for l in &all {
        assert!(l.validate().is_empty());
    }
    let ids: HashSet<_> = all.iter().map(|l| &l.id).collect();
    assert_eq!(ids.len(), all.len());
    assert!(LayoutTemplates::full().is_full());
    assert!(!LayoutTemplates::find("grid2x2").unwrap().is_full());
    assert!(LayoutTemplates::find("nope").is_none());
    assert!(LayoutDefinition::new("x", "x", vec![]).is_full());

    let bad = LayoutDefinition::new(
        "b",
        "b",
        vec![
            NormRect::new(0.0, 0.0, 0.6, 1.0),
            NormRect::new(0.5, 0.0, 0.5, 1.0),
            NormRect::new(0.0, 0.0, 0.0, 1.0),
            NormRect::new(0.9, 0.9, 0.5, 0.5),
        ],
    );
    let errs = bad.validate();
    assert!(errs.iter().any(|e| e.contains("chevauchent")));
    assert!(errs.iter().any(|e| e.contains("vide")));
    assert!(errs.iter().any(|e| e.contains("hors limites")));

    let z = ZoneCalculator::to_pixels(&LayoutTemplates::find("grid2x2").unwrap(), work, 0);
    assert_eq!(z[0], RectI::new(0, 0, 960, 520));
    assert_eq!(z[1], RectI::new(960, 0, 1920, 520));
    assert_eq!(z[2], RectI::new(0, 520, 960, 1040));
    assert_eq!(z[3], RectI::new(960, 520, 1920, 1040));

    let z = ZoneCalculator::to_pixels(&LayoutTemplates::find("cols2").unwrap(), work, 10);
    assert_eq!(z[0], RectI::new(10, 10, 955, 1030));
    assert_eq!(z[1], RectI::new(965, 10, 1910, 1030));
    assert_eq!(z[1].left - z[0].right, 10);

    let z = ZoneCalculator::to_pixels(&LayoutTemplates::find("cols3").unwrap(), RectI::new(100, 0, 1101, 500), 5);
    assert_eq!(z[1].left - z[0].right, 5);
    assert_eq!(z[2].left - z[1].right, 5);
    assert_eq!(z[0].left, 105);
    assert_eq!(z[2].right, 1096);

    let z = ZoneCalculator::to_pixels(&LayoutTemplates::find("grid2x2").unwrap(), RectI::new(0, 0, 100, 100), 500);
    assert!(z.iter().all(|r| !r.is_empty()));
    assert_eq!(ZoneCalculator::scale_gap(8, 96), 8);
    assert_eq!(ZoneCalculator::scale_gap(8, 144), 12);
    assert_eq!(ZoneCalculator::scale_gap(8, 120), 10);
}

// ── Host ──

#[test]
fn host_process_suffix_and_reserved_shortcuts() {
    assert_eq!(RuleLogic::normalize_process(" Firefox ", Some(HostOs::Windows)), "Firefox.exe");
    assert_eq!(RuleLogic::normalize_process(" Firefox ", Some(HostOs::MacOS)), "Firefox");
    assert_eq!(RuleLogic::normalize_process(" Firefox ", Some(HostOs::Linux)), "Firefox");

    for os in [HostOs::Windows, HostOs::MacOS, HostOs::Linux] {
        for text in DefaultHotkeys::create().values() {
            assert!(!ReservedShortcuts::contains(Hotkey::parse(Some(text)).unwrap(), Some(os)));
        }
    }
    let cases = [
        ("Win+Up", HostOs::Windows),
        ("Win+Space", HostOs::MacOS),
        ("Ctrl+Alt+F2", HostOs::Linux),
    ];
    for (text, only) in cases {
        let hk = Hotkey::parse(Some(text)).unwrap();
        for os in [HostOs::Windows, HostOs::MacOS, HostOs::Linux] {
            assert_eq!(ReservedShortcuts::contains(hk, Some(os)), os == only);
        }
        assert_eq!(HotkeyConflicts::find(&AppConfig::default(), hk, None, None, Some(only), None).len(), 1);
    }

    let f = WindowStyles::to_facts(
        "Notepad",
        "t",
        "notepad.exe",
        WindowStyles::WS_CAPTION | WindowStyles::WS_MAXIMIZEBOX,
        0,
        false,
        true,
        false,
        false,
    );
    assert!(f.is_app_window && f.has_caption && f.can_maximize && f.is_visible);
    let border = WindowStyles::to_facts("X", "t", "x.exe", 0x0080_0000, 0, false, true, true, false);
    assert!(!(border.has_caption || border.can_maximize || border.is_visible));
}

// ── Hotkeys & Config ──

#[test]
fn hotkey_parse_roundtrip_and_reserved() {
    assert_eq!(
        Hotkey::parse(Some("Ctrl+Alt+Win+Enter")),
        Some(Hotkey::new(KeyModifiers::CONTROL | KeyModifiers::ALT | KeyModifiers::WIN, 0x0D))
    );
    assert_eq!(
        Hotkey::parse(Some("Maj+Windows+Left")),
        Some(Hotkey::new(KeyModifiers::SHIFT | KeyModifiers::WIN, 0x25))
    );
    assert_eq!(Hotkey::parse(Some("Control+F12")), Some(Hotkey::new(KeyModifiers::CONTROL, 0x7B)));
    assert_eq!(Hotkey::parse(Some("Alt+7")), Some(Hotkey::new(KeyModifiers::ALT, b'7' as i32)));
    assert_eq!(Hotkey::parse(Some("PageDown")), Some(Hotkey::new(KeyModifiers::NONE, 0x22)));

    for bad in [None, Some(""), Some("Ctrl+"), Some("Hyper+A"), Some("Ctrl+F25"), Some("Ctrl+Ü"), Some("Ctrl+Fx")] {
        assert_eq!(Hotkey::parse(bad), None);
    }
    for text in DefaultHotkeys::create().values() {
        let h = Hotkey::parse(Some(text)).unwrap();
        assert_eq!(Hotkey::parse(Some(&h.to_string())), Some(h));
        assert!(!Hotkey::is_known_windows_shortcut(h));
    }
    assert_eq!(Hotkey::parse(Some("Ctrl+Alt+Win+Z")).unwrap().fallback().to_string(), "Alt+Shift+Win+Z");
    assert_eq!(DefaultHotkeys::create().len(), HotkeyAction::ALL.len());
}

#[test]
fn config_roundtrip_migration_tolerance_and_backup() {
    let r = ConfigStore::parse(None);
    assert!(r.migrated);
    assert_eq!(r.config.version, AppConfig::CURRENT_VERSION);
    assert_eq!(r.config.default_layout_id, "grid2x2");

    let mut c = AppConfig { gap: 12, ..Default::default() };
    c.set_layout("A|B", "A", "cols3");
    c.set_layout("A|B", "B", "mine");
    c.custom_layouts.push(LayoutDefinition::new(
        "mine",
        "Mienne",
        vec![NormRect::new(0.0, 0.0, 0.3, 1.0), NormRect::new(0.3, 0.0, 0.7, 1.0)],
    ));
    c.ignored_processes.push("obs64.exe".into());
    c.rules.push(WindowRule {
        process: "outlook.exe".into(),
        monitor: 2,
        zones: vec![1, 2],
        maximize: true,
        ..Default::default()
    });
    c.snapshots.push(Snapshot {
        name: "Dev".into(),
        entries: vec![SnapshotEntry {
            process: "code.exe".into(),
            class_name: "Chrome_WidgetWin_1".into(),
            zones: vec![0],
            rect: Some(RectI::new(1, 2, 3, 4)),
            ..Default::default()
        }],
        ..Default::default()
    });
    let json = ConfigStore::serialize(&c);
    assert!(json.contains("\"ZoomWindow\": \"Ctrl+Alt+Win+Enter\""));
    assert!(!json.contains("maximizeInZone"));
    let back = ConfigStore::parse(Some(&json));
    assert!(!back.migrated);
    assert!(back.warnings.is_empty());
    assert_eq!(back.config.gap, 12);
    assert_eq!(back.config.layout_id_for("A|B", "A"), "cols3");
    assert_eq!(back.config.layout_id_for("A|B", "B"), "mine");
    assert_eq!(back.config.snapshots[0].entries[0].rect, Some(RectI::new(1, 2, 3, 4)));

    // v0/v1 migration
    let v1_off = ConfigStore::parse(Some(r#"{ "version": 1, "maximizeInZone": false }"#));
    assert!(v1_off.migrated);
    assert_eq!(v1_off.config.maximize_mode, MaximizeMode::Off);
    let v1_on = ConfigStore::parse(Some(r#"{ "version": 1, "maximizeInZone": true }"#));
    assert_eq!(v1_on.config.maximize_mode, MaximizeMode::Button);
    let v0 = ConfigStore::parse(Some(r#"{ "gap": 4, "hotkeys": { "ZoomWindow": "Ctrl+Alt+Win+F1" }, }"#));
    assert!(v0.migrated);
    assert_eq!(v0.config.gap, 4);
    assert_eq!(v0.config.hotkeys[&HotkeyAction::ToggleZones], "Ctrl+Alt+Win+Z");

    // Mod+M collision avoided on migration
    let col = ConfigStore::parse(Some(r#"{ "version": 1, "snapshots": [ { "name": "Travail", "hotkey": "Ctrl+Alt+Win+M" } ] }"#)).config;
    assert_eq!(col.hotkeys[&HotkeyAction::MaximizeInZone], "");

    // Newer version warning
    let newer = ConfigStore::parse(Some(r#"{ "version": 99, "unknownField": true }"#));
    assert!(newer.migrated);
    assert_eq!(newer.config.version, AppConfig::CURRENT_VERSION);
    assert!(newer.warnings.iter().any(|w| w.contains("99")));

    // Invalid values sanitized
    let dirty = ConfigStore::parse(Some(
        r#"{
          "version": 1, "gap": 999, "dragModifier": " ",
          "hotkeys": { "ToggleZones": "Hyper+Q" },
          "customLayouts": [
            { "id": "bad", "name": "Bad", "zones": [ { "x": 0, "y": 0, "w": 0.7, "h": 1 }, { "x": 0.5, "y": 0, "w": 0.5, "h": 1 } ] },
            { "id": "grid2x2", "name": "Réservé", "zones": [ { "x": 0, "y": 0, "w": 1, "h": 1 } ] }
          ],
          "rules": [ { "process": "" }, { "process": "a.exe", "action": "Ignore" } ]
        }"#,
    ));
    assert_eq!(dirty.config.gap, 100);
    assert_eq!(dirty.config.drag_modifier, "Shift");
    assert_eq!(dirty.config.hotkeys[&HotkeyAction::ToggleZones], "");
    assert!(dirty.config.custom_layouts.is_empty());
    assert_eq!(dirty.config.rules[0].action, RuleAction::Ignore);

    // Null elements dropped
    let nul = ConfigStore::parse(Some(
        r#"{ "version": 2, "gap": 4, "rules": [null], "snapshots": [null, { "name": "A", "entries": [null] }],
          "customLayouts": [null], "ignoredProcesses": [null], "captionButtonHiddenFor": [null],
          "monitorSets": { "k": null }, "hotkeys": { "ToggleZones": null } }"#,
    )).config;
    assert_eq!(nul.gap, 4);
    assert!(nul.rules.is_empty());
    assert!(nul.snapshots[0].entries.is_empty());
    assert!(nul.custom_layouts.is_empty());
    assert!(nul.ignored_processes.is_empty());
    assert_eq!(nul.hotkeys[&HotkeyAction::ToggleZones], "");

    // Unknown enum/type preserves rest
    let unk = ConfigStore::parse(Some(
        r#"{ "version": 2, "ignoredProcesses": ["obs64.exe"], "hotkeys": { "Futur": "Ctrl+Alt+Win+W", "ZoomWindow": "Ctrl+Alt+Win+F1" } }"#,
    ));
    assert!(unk.error.is_none());
    assert_eq!(unk.config.ignored_processes, vec!["obs64.exe"]);
    assert_eq!(unk.config.hotkeys[&HotkeyAction::ZoomWindow], "Ctrl+Alt+Win+F1");

    // Atomic save, backup & legacy migration
    let dir = std::env::temp_dir().join(format!("sector-cfg-test-{}", uuid::Uuid::new_v4().simple()));
    let path = dir.join("Sector").join("config.json");
    let legacy = dir.join("SplitScreen").join("config.json");
    ConfigStore::save(&legacy, &AppConfig { gap: 12, ..Default::default() }).unwrap();
    fs::write(legacy.parent().unwrap().join("ui-state.json"), r#"{"page":"hotkeys"}"#).unwrap();
    assert!(ConfigStore::migrate_legacy_config(&path, &legacy));
    assert!(legacy.exists());
    assert!(!ConfigStore::migrate_legacy_config(&path, &legacy));
    assert_eq!(ConfigStore::load(&path).config.gap, 12);

    ConfigStore::save(&path, &AppConfig { gap: 5, ..Default::default() }).unwrap();
    fs::write(&path, "{ broken").unwrap();
    let recovered = ConfigStore::load(&path);
    assert!(recovered.error.is_some());
    assert_eq!(recovered.config.gap, 12);
    let _ = fs::remove_dir_all(&dir);
}

// ── Navigator ──

#[test]
fn navigator_majority_neighbor_span() {
    let grid = LayoutTemplates::find("grid2x2").unwrap();
    let a = ZoneCalculator::to_pixels(&grid, RectI::new(0, 0, 1920, 1040), 0);
    let b = ZoneCalculator::to_pixels(&grid, RectI::new(1920, 0, 3840, 1040), 0);
    let all: Vec<ZoneRef> = a
        .iter()
        .enumerate()
        .map(|(i, &r)| ZoneRef::new("A", i, r))
        .chain(b.iter().enumerate().map(|(i, &r)| ZoneRef::new("B", i, r)))
        .collect();

    assert_eq!(ZoneNavigator::majority_zone(&a, RectI::new(900, 10, 1800, 400)), Some(1));
    assert_eq!(ZoneNavigator::majority_zone(&a, RectI::new(-500, 2000, -400, 2100)), Some(2));
    assert_eq!(ZoneNavigator::majority_zone(&[], RectI::new(0, 0, 1, 1)), None);

    let gapped = ZoneCalculator::to_pixels(&LayoutTemplates::find("cols2").unwrap(), RectI::new(0, 0, 1000, 500), 20);
    assert_eq!(ZoneNavigator::zone_at(&gapped, 505, 250), Some(1));

    let n = ZoneNavigator::neighbor(&all, all[1].rect, Direction::Right).unwrap();
    assert_eq!((n.monitor_id.as_str(), n.index), ("B", 0));
    assert!(ZoneNavigator::neighbor(&all, all[0].rect, Direction::Left).is_none());
    assert!(ZoneNavigator::neighbor(&all, all[7].rect, Direction::Down).is_none());

    assert_eq!(ZoneNavigator::span_zones(&a, 0, 3), vec![0, 1, 2, 3]);
    assert_eq!(ZoneNavigator::union_of(&a, &[0, 1, 99]), RectI::new(0, 0, 1920, 520));
}

// ── PortableLogic (Draft, Strut, Edid) ──

#[test]
fn draft_strut_edid() {
    let mut d = LayoutDraft::new();
    d.load([NormRect::new(0.0, 0.0, 1.0, 1.0)]);
    assert!(d.split(0.5, 0.3, false));
    assert!(d.split(0.7, 0.4, true));
    assert_eq!(d.zones().len(), 3);
    assert!(!d.split(0.02, 0.5, false));
    assert_eq!(d.merge_candidate(0, Direction::Right), None);
    let m = d.merge_candidate(1, Direction::Down).unwrap();
    d.merge(1, m);
    assert_eq!(d.zones().len(), 2);
    assert!(d.undo());
    assert_eq!(d.zones().len(), 3);
    d.reset();
    assert_eq!(d.zones().len(), 1);

    let left = RectI::new(0, 0, 1920, 1080);
    let right = RectI::new(1920, 0, 3200, 1024);
    let top = Strut { top: 30, top_start: 1920, top_end: 3199, ..Default::default() };
    let bot = Strut { bottom: 40, bottom_start: 0, bottom_end: 1919, ..Default::default() };
    assert_eq!(Strut::work_area(left, 3200, 1080, [top, bot]), RectI::new(0, 0, 1920, 1040));
    assert_eq!(Strut::work_area(right, 3200, 1080, [top, bot]), RectI::new(1920, 30, 3200, 1024));

    let edid = [0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0x10, 0xAC, 0xA8, 0x41, 1, 2, 3, 4];
    assert_eq!(Edid::model(&edid), "DEL41A8");
    assert_eq!(Edid::model(&[]), "");
}

// ── StateStore & WindowLogic ──

#[test]
fn state_store_limiter_and_window_logic() {
    let mut s = WindowStateStore::new();
    s.get_mut(1).assignment = Some(ZoneAssignment::new("M", vec![0]));
    s.get_mut(2).assignment = Some(ZoneAssignment::new("M", vec![0, 1]));
    s.mark_activated(2);
    s.mark_activated(1);
    assert_eq!(s.windows_in_zone("M", 0), vec![1, 2]);
    s.mark_activated(2);
    assert_eq!(s.windows_in_zone("M", 0), vec![2, 1]);

    let mut saved = HashMap::new();
    saved.insert(1, ZoneAssignment::new("M", vec![0]));
    saved.insert(2, ZoneAssignment::new("M", vec![1]));
    s.suspend("M", saved);
    s.remove(2);
    let back = s.resume("M");
    assert_eq!(back.len(), 1);
    assert!(back.contains_key(&1));

    let mut lim = FightLimiter::default();
    let t = Instant::now();
    for i in 0..FightLimiter::MAX_CORRECTIONS {
        assert!(lim.try_register(t + Duration::from_millis(i as u64 * 10)));
    }
    assert!(!lim.try_register(t + Duration::from_millis(100)));
    assert!(lim.is_blocked(t + Duration::from_secs(1)));
    assert!(lim.try_register(t + Duration::from_secs(6)));

    let f = WindowStyles::to_facts("Notepad", "t", "notepad.exe", WindowStyles::WS_CAPTION, 0, false, true, false, false);
    assert!(WindowFilter::is_manageable(&f, &[]));
    assert!(!WindowFilter::is_manageable(&f, &["NOTEPAD.EXE".into()]));
    assert!(WindowFilter::is_borderless_fullscreen(
        RectI::from_xywh(0, 0, 1920, 1079),
        RectI::new(0, 0, 1920, 1080),
        false,
        false
    ));
    assert_eq!(
        PlacementMath::measure_max_inset(RectI::new(-8, -8, 1928, 1048), RectI::new(0, 0, 1920, 1040)),
        Some(Thickness::new(8, 8, 8, 8))
    );
    assert_eq!(
        MonitorIds::normalize(r"\\?\DISPLAY#DEL41A8#5&2a0e1d4&0&UID4353#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}"),
        "DEL41A8#5&2a0e1d4&0&UID4353"
    );
    assert_eq!(MonitorIds::set_key(["C", "A", "B"]), "A|B|C");
}

// ── UiLogic ──

#[test]
fn ui_logic_capture_rules_layouts_preview_state() {
    let caw = KeyModifiers::CONTROL | KeyModifiers::ALT | KeyModifiers::WIN;
    assert_eq!(HotkeyCapture::from_keys(KeyModifiers::NONE, 0x11).state, CaptureState::Empty);
    assert_eq!(HotkeyCapture::from_keys(KeyModifiers::CONTROL | KeyModifiers::ALT, 0x12).state, CaptureState::Partial);
    assert_eq!(HotkeyCapture::from_keys(caw, b'Z' as i32).state, CaptureState::Complete);
    assert_eq!(HotkeyCapture::from_keys(KeyModifiers::SHIFT, b'A' as i32).state, CaptureState::Invalid);
    assert_eq!(HotkeyCapture::from_keys(caw, 0xBA).state, CaptureState::Invalid);

    assert!(RuleLogic::validate(&WindowRule { process: "outlook.exe".into(), zones: vec![1, 2], ..Default::default() }).is_empty());
    assert_eq!(RuleLogic::validate(&WindowRule { process: " ".into(), ..Default::default() }).len(), 1);
    assert_eq!(RuleLogic::validate(&WindowRule { process: r"C:\x\a.exe".into(), ..Default::default() }).len(), 1);

    let mut cfg = AppConfig::default();
    let copy = LayoutOps::duplicate(&mut cfg, "grid2x2").unwrap();
    assert!(copy.id.starts_with("custom-"));
    assert!(LayoutOps::rename(&mut cfg, &copy.id, " Bureau "));
    cfg.default_layout_id = copy.id.clone();
    cfg.set_layout("set", "m1", &copy.id);
    assert_eq!(LayoutOps::remove(&mut cfg, &copy.id), 1);
    assert_eq!(cfg.default_layout_id, "grid2x2");

    let s = UiState { x: 100, y: 50, width: 900, height: 600, page: "rules".into(), maximized: true };
    let back = UiState::parse(Some(&s.serialize()));
    assert_eq!(back.page, "rules");
    assert_eq!(back.restorable_bounds(&[RectI::new(0, 0, 1920, 1040)], 600, 400), Some(RectI::from_xywh(100, 50, 900, 600)));
    assert!(back.restorable_bounds(&[RectI::new(0, 0, 1920, 1040)], 1000, 400).is_none());

    let mut map: BTreeMap<HotkeyAction, String> = BTreeMap::new();
    map.insert(HotkeyAction::ZoomWindow, "Ctrl+Alt+Win+Enter".into());
    assert!(!map.is_empty());
}

// ── Localization (9 langues intégrées + cohérence des clés) ──

#[test]
fn localization_resolve_and_all_languages_embedded() {
    assert_eq!(l::resolve(Some("auto"), "fr"), "fr");
    assert_eq!(l::resolve(None, "de"), "de");
    assert_eq!(l::resolve(Some("auto"), "nl"), "en");
    assert_eq!(l::resolve(Some("ZH"), "fr"), "zh");
    assert_eq!(l::resolve(Some("ja"), "ja"), "en");

    for &lang in l::LANGUAGES {
        if lang == "fr" {
            continue;
        }
        let dict = l::load(lang);
        assert!(!dict.is_empty(), "{lang} empty");
        for (k, v) in &dict {
            assert!(!v.trim().is_empty(), "{lang}: empty translation for {k}");
            let pk = placeholders(k);
            let pv = placeholders(v);
            assert_eq!(pk, pv, "{lang}: mismatched placeholders for {k}");
        }
    }
    l::use_lang("ar");
    assert!(l::right_to_left());
    l::use_lang("fr");
    assert!(!l::right_to_left());

    // Vérifie que toutes les clés l::t("...") / l::f("...") des crates Rust existent dans en.json
    let en = l::load("en");
    let crates_dir = root_dir().join("crates");
    let mut keys = Vec::new();
    collect_rust_i18n_keys(&crates_dir, &mut keys);
    let missing: Vec<String> = keys
        .into_iter()
        .filter(|k| !k.is_empty() && !en.contains_key(k))
        .collect();
    assert!(missing.is_empty(), "Missing Rust i18n keys in en.json: {missing:?}");
}

fn placeholders(s: &str) -> Vec<u32> {
    let mut found = HashSet::new();
    let b = s.as_bytes();
    let mut i = 0;
    while i < b.len() {
        if b[i] == b'{' {
            let mut j = i + 1;
            while j < b.len() && b[j].is_ascii_digit() {
                j += 1;
            }
            if j > i + 1 && j < b.len() && b[j] == b'}' {
                if let Ok(n) = s[i + 1..j].parse::<u32>() {
                    found.insert(n);
                }
                i = j + 1;
                continue;
            }
        }
        i += 1;
    }
    let mut v: Vec<u32> = found.into_iter().collect();
    v.sort_unstable();
    v
}

fn collect_rust_i18n_keys(dir: &std::path::Path, out: &mut Vec<String>) {
    let Ok(entries) = fs::read_dir(dir) else { return };
    for entry in entries.flatten() {
        let path = entry.path();
        if path.is_dir() {
            if path.file_name().and_then(|n| n.to_str()) == Some("tests") {
                continue;
            }
            collect_rust_i18n_keys(&path, out);
        } else if path.extension().and_then(|e| e.to_str()) == Some("rs")
            && let Ok(text) = fs::read_to_string(&path)
        {
            for marker in ["l::t(\"", "i18n::t(\"", "l::f(\"", "i18n::f(\""] {
                let mut rest = text.as_str();
                while let Some(pos) = rest.find(marker) {
                    let after = &rest[pos + marker.len()..];
                    let mut chars = after.char_indices();
                    let mut s = String::new();
                    let mut closed = false;
                    while let Some((_, ch)) = chars.next() {
                        if ch == '\\' {
                            if let Some((_, esc)) = chars.next() {
                                match esc {
                                    'n' => s.push('\n'),
                                    't' => s.push('\t'),
                                    'r' => s.push('\r'),
                                    '"' => s.push('"'),
                                    '\\' => s.push('\\'),
                                    other => s.push(other),
                                }
                            }
                        } else if ch == '"' {
                            closed = true;
                            break;
                        } else {
                            s.push(ch);
                        }
                    }
                    if closed && !out.contains(&s) {
                        out.push(s);
                    }
                    rest = after;
                }
            }
        }
    }
}
