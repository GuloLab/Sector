use chrono::{NaiveDate, NaiveTime, Utc};
use sector_core::*;
use std::collections::HashMap;
use std::fs;
use std::io::{Cursor, Write};
use zip::write::SimpleFileOptions;

const ABC_SHA256: &str = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

fn release_json(tag: &str, draft: bool, preview: bool, name: &str, size: &str, digest: &str) -> String {
    format!(
        r#"{{"tag_name":"{tag}","draft":{draft},"prerelease":{preview},"assets":[{{"name":"autre.txt","size":1,"digest":null}},{{"name":"{name}","size":{size},"digest":"{digest}","browser_download_url":"https://exemple.invalid/x.zip"}}]}}"#
    )
}

fn make_zip(entries: &[(&str, &str)]) -> Vec<u8> {
    let mut cursor = Cursor::new(Vec::new());
    {
        let mut writer = zip::ZipWriter::new(&mut cursor);
        for &(name, text) in entries {
            writer.start_file(name, SimpleFileOptions::default()).unwrap();
            writer.write_all(text.as_bytes()).unwrap();
        }
        writer.finish().unwrap();
    }
    cursor.into_inner()
}

// ── Updates & ExeSwap ──

#[test]
fn updates_version_validation_and_package() {
    for (tag, expected) in [
        ("v1.6.0", Some("1.6.0")),
        ("v1.5.10", Some("1.5.10")),
        ("v1.5.9", None),
        ("v1.4.9", None),
        ("1.6.0", None),
        ("v1.6", None),
        ("v1.6.0-beta.1", None),
        ("v1.6.0/../../autre", None),
        ("v99999.0.0", None),
    ] {
        let j = release_json(tag, false, false, "Sector-1.6.0-win-x64-portable.zip", "3", &format!("sha256:{ABC_SHA256}"));
        assert_eq!(Updates::newer_json(&j, "1.5.9").unwrap().as_deref(), expected, "tag={tag}");
    }
    let draft = release_json("v1.6.0", true, false, "Sector-1.6.0-win-x64-portable.zip", "3", &format!("sha256:{ABC_SHA256}"));
    let pre = release_json("v1.6.0", false, true, "Sector-1.6.0-win-x64-portable.zip", "3", &format!("sha256:{ABC_SHA256}"));
    assert_eq!(Updates::newer_json(&draft, "1.5.9").unwrap(), None);
    assert_eq!(Updates::newer_json(&pre, "1.5.9").unwrap(), None);
    assert_eq!(Updates::package_of(&pre, "1.6.0").unwrap(), None);

    let ok = release_json("v1.6.0", false, false, "Sector-1.6.0-win-x64-portable.zip", "3", &format!("sha256:{ABC_SHA256}"));
    assert_eq!(
        Updates::package_of(&ok, "1.6.0").unwrap(),
        Some(Package {
            address: "https://github.com/GuloLab/Sector/releases/download/v1.6.0/Sector-1.6.0-win-x64-portable.zip".into(),
            size: 3,
            sha256: ABC_SHA256.into(),
        })
    );
    assert_eq!(Updates::page_of(Some("1.6.0/../x")), "https://github.com/GuloLab/Sector/releases/latest");
    assert!(Updates::verify_sha256(b"abc", ABC_SHA256));
    assert!(!Updates::verify_sha256(b"abd", ABC_SHA256));
}

#[test]
fn updates_at_start_respects_consent_and_daily_throttle() {
    let mut cfg = AppConfig::default();
    let day = NaiveDate::from_ymd_opt(2026, 12, 21).unwrap();
    let mut calls = 0;
    assert_eq!(
        Updates::at_start(&mut cfg, "1.5.9", day, |_| {
            calls += 1;
            Ok(Some("1.6.0".into()))
        }),
        None
    );
    assert_eq!(calls, 0);

    cfg.check_updates = true;
    assert_eq!(
        Updates::at_start(&mut cfg, "1.5.9", day, |_| {
            calls += 1;
            Ok(Some("1.6.0".into()))
        }),
        Some("1.6.0".into())
    );
    assert_eq!(calls, 1);
    assert_eq!(
        Updates::at_start(&mut cfg, "1.5.9", day, |_| {
            calls += 1;
            Ok(Some("1.6.0".into()))
        }),
        None
    );
    assert_eq!(calls, 1);
    assert_eq!(
        Updates::at_start(&mut cfg, "1.5.9", day.succ_opt().unwrap(), |_| {
            calls += 1;
            Ok(Some("1.6.0".into()))
        }),
        Some("1.6.0".into())
    );
    assert_eq!(calls, 2);
}

#[test]
fn exe_swap_rejects_traps_and_supports_rollback() {
    let dir = std::env::temp_dir().join(format!("sector-upd-{}", uuid::Uuid::new_v4().simple()));
    let app = dir.join("app");
    fs::create_dir_all(&app).unwrap();
    let exe = app.join("Sector.exe");
    fs::write(&exe, "ancienne").unwrap();

    let traps: &[&[(&str, &str)]] = &[
        &[("../Sector.exe", "x")],
        &[(r"..\Sector.exe", "x")],
        &[(r"C:\Sector.exe", "x")],
        &[("dossier/Sector.exe", "x")],
        &[("Sector.exe", "x"), ("../autre.exe", "x")],
        &[("Sector.exe", "")],
        &[],
    ];
    for t in traps {
        assert!(ExeSwap::extract(&make_zip(t), &exe).is_err());
    }
    assert!(ExeSwap::extract(&[0u8; 100], &exe).is_err());

    let file = ExeSwap::extract(&make_zip(&[("Sector.exe", "nouvelle")]), &exe).unwrap();
    assert_eq!(fs::read_to_string(&exe).unwrap(), "ancienne");
    drop(file);

    ExeSwap::apply(&exe).unwrap();
    assert_eq!(fs::read_to_string(&exe).unwrap(), "nouvelle");
    ExeSwap::undo(&exe).unwrap();
    assert_eq!(fs::read_to_string(&exe).unwrap(), "ancienne");

    ExeSwap::apply(&exe).unwrap();
    assert!(ExeSwap::clean_up(&exe));
    assert_eq!(fs::read_to_string(&exe).unwrap(), "nouvelle");
    assert!(!ExeSwap::next_of(&exe).exists());
    assert!(!ExeSwap::previous_of(&exe).exists());

    let _ = fs::remove_dir_all(&dir);
}

// ── WallpaperOnline ──

#[test]
fn wallpaper_online_validation_nasa_and_sniffing() {
    assert_eq!(WallpaperOnline::address("https://exemple.fr/a.jpg").as_deref(), Some("https://exemple.fr/a.jpg"));
    assert!(WallpaperOnline::address("http://exemple.fr/a.jpg").is_none());
    assert!(WallpaperOnline::address("https://moi:secret@exemple.fr/a.jpg").is_none());
    assert!(WallpaperOnline::address(r"\\pirate\part\a.jpg").is_none());
    assert!(WallpaperOnline::address("https://").is_none());

    let json = br#"[{"media_type":"video","hdurl":"https://assets.science.nasa.gov/v.png"},{"title":"Le <b>Soleil</b>","media_type":"image","copyright":"<a href='x'>Ann &amp;\n Bob</a>","hdurl":"https://assets.science.nasa.gov/a.jpg"}]"#;
    let (url, title, credit) = WallpaperOnline::latest(json).unwrap();
    assert_eq!(url, "https://assets.science.nasa.gov/a.jpg");
    assert_eq!(title, "Le Soleil");
    assert_eq!(credit, "Ann & Bob");

    for bad in [
        "pas du json",
        "{}",
        "[]",
        r#"[{"media_type":"image","hdurl":"https://pirate.fr/a.jpg"}]"#,
        r#"[{"media_type":"image","hdurl":"https://piratenasa.gov/a.jpg"}]"#,
        r#"[{"media_type":"image","hdurl":"http://assets.science.nasa.gov/a.jpg"}]"#,
    ] {
        assert!(WallpaperOnline::latest(bad.as_bytes()).is_err());
    }

    assert_eq!(WallpaperOnline::extension(&[0xFF, 0xD8, 0xFF, 0xE0]), Some(".jpg"));
    assert_eq!(WallpaperOnline::extension(&[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]), Some(".png"));
    assert_eq!(WallpaperOnline::extension(b"RIFF1234WEBPVP8 "), Some(".webp"));
    for other in ["", "GIF89a", "BM", "RIFF1234WAVEfmt ", "<svg", "MZ"] {
        assert_eq!(WallpaperOnline::extension(other.as_bytes()), None);
    }

    assert_eq!(WallpaperOnline::plain("<p onclick='x'>a\r\n &lt;b&gt;\u{202E}\t c</p>"), "a <b> c");
    assert_eq!(WallpaperOnline::plain(&"x".repeat(5000)).chars().count(), 151);

    let p = WallpaperProfile {
        name: "x".into(),
        hotkey: None,
        surfaces: vec![WallpaperSurface {
            source: WallpaperSource::Nasa,
            address: "https://exemple.fr/a.jpg?code=secret".into(),
            files: vec![r"C:\ancienne.jpg".into()],
            ..Default::default()
        }],
    };
    let exported = WallpaperLogic::export(&p);
    assert!(!exported.contains("exemple.fr"));
    let imported = WallpaperLogic::import(&exported).unwrap();
    assert_eq!(imported.surfaces[0].source, WallpaperSource::Image);
    assert!(imported.surfaces[0].address.is_empty());
}

// ── Wallpaper geometry & colors ──

#[test]
fn wallpaper_geometry_bezel_physical_and_colors() {
    let main = WallpaperScreen { id: "P".into(), bounds: RectI::new(0, 0, 3440, 1440), dpi: 96, mm_width: 800, mm_height: 335, zones: None };
    let left = WallpaperScreen { id: "G".into(), bounds: RectI::new(-2560, 0, 0, 1440), dpi: 96, mm_width: 600, mm_height: 340, zones: None };
    let right = WallpaperScreen { id: "D".into(), bounds: RectI::new(3440, 0, 6000, 1440), dpi: 96, mm_width: 600, mm_height: 340, zones: None };
    let three = vec![main.clone(), left.clone(), right.clone()];

    let span = WallpaperProfile {
        name: "1".into(),
        hotkey: None,
        surfaces: vec![WallpaperSurface { monitors: vec!["G".into(), "P".into(), "D".into()], ..Default::default() }],
    };
    let plans = WallpaperLogic::plan(&span, &three, |s, slot| Some(WallpaperLogic::fixed(s, slot)));
    assert_eq!(plans.len(), 3);
    assert!(plans.iter().all(|p| p.canvas_width == 8560.0 && p.canvas_height == 1440.0));

    let (w, _, views) = WallpaperLogic::canvas(&three, false, 10.0);
    let bezel = 10.0 * 3440.0 / 800.0;
    assert!((w - (8560.0 + 2.0 * bezel)).abs() < 0.01);
    assert!((views[0].x - (2560.0 + bezel)).abs() < 0.01);

    let a = WallpaperScreen { id: "A".into(), bounds: RectI::new(0, 0, 1920, 1080), dpi: 96, mm_width: 600, mm_height: 340, zones: None };
    let b = WallpaperScreen { id: "B".into(), bounds: RectI::new(1920, 0, 5760, 2160), dpi: 192, mm_width: 600, mm_height: 340, zones: None };
    let (pw, _, pviews) = WallpaperLogic::canvas(&[a, b], true, 0.0);
    assert!((pw - 3840.0).abs() < 0.01);
    assert!((pviews[1].w - 1920.0).abs() < 0.01);

    assert_eq!(WallpaperLogic::adjust(WallpaperLogic::matrix(&WallpaperAdjust { tone: WallpaperTone::Gray, ..Default::default() }).as_ref(), 0xFF0000), 0x4C4C4C);
    assert_eq!(WallpaperLogic::adjust(WallpaperLogic::matrix(&WallpaperAdjust { tone: WallpaperTone::Invert, ..Default::default() }).as_ref(), 0xFF0000), 0x00FFFF);
    assert_eq!(WallpaperLogic::adjust(WallpaperLogic::matrix(&WallpaperAdjust { tint: "#3366CC".into(), tint_strength: 100, ..Default::default() }).as_ref(), 0xFFFFFF), 0x3366CC);
    assert_eq!(WallpaperLogic::blur_width(0, 1920.0), 1920);
    assert_eq!(WallpaperLogic::blur_width(100, 1920.0), 24);

    let mut pixels = vec![0xFF20_4060u32 as i32; 60];
    pixels.extend(std::iter::repeat_n(0xFFFF_0000u32 as i32, 40));
    pixels.extend(std::iter::repeat_n(0x00FF_FFFFi32, 100));
    assert_eq!(WallpaperLogic::dominant(&pixels), 0x204060);
    assert_eq!(WallpaperLogic::dominant(&[]), 0);

    assert!(MainPages::order(true).contains(&"wallpaper"));
    assert!(!MainPages::order(false).contains(&"wallpaper"));
    assert!(!MainPages::search_entries(Some(HostOs::Linux)).iter().any(|e| e.page == "wallpaper"));
}

// ── WallpaperShow ──

#[test]
fn wallpaper_show_random_orientation_triggers() {
    let pool: Vec<WallpaperFile> = (1..=20)
        .map(|i| WallpaperFile { path: format!(r"C:\p\{i:03}.jpg"), date: Utc::now() })
        .collect();
    let s = WallpaperSurface {
        source: WallpaperSource::Folder,
        slideshow: WallpaperSlideshow { order: WallpaperOrder::Random, ..Default::default() },
        ..Default::default()
    };
    let slot = WallpaperSlot { id: "A".into(), area: RectD::new(0.0, 0.0, 1920.0, 1080.0), index: 0, count: 1 };
    let mut cursors = HashMap::new();
    let mut current = HashMap::new();
    let mut seed = 0;
    let mut seen = Vec::new();
    for _ in 0..20 {
        let picked = WallpaperShow::next(&s, std::slice::from_ref(&slot), &current, &pool, &mut cursors, |_| Some((3000, 2000)), || { seed += 1; seed });
        let f = picked["A"].clone();
        current.insert("A".into(), f.clone());
        seen.push(f);
    }
    let unique: std::collections::HashSet<_> = seen.iter().collect();
    assert_eq!(unique.len(), 20);

    let triggers = [
        WallpaperTrigger { when: WallpaperWhen::Workspace, value: "Dev".into(), profile: "a".into() },
        WallpaperTrigger { when: WallpaperWhen::Time, value: "22:00-06:00".into(), profile: "b".into() },
        WallpaperTrigger { when: WallpaperWhen::Theme, value: "Dark".into(), profile: "c".into() },
    ];
    let at = |h, m, dark, ws: Option<&str>| WallpaperMoment {
        displays: "X".into(),
        dark,
        time: NaiveTime::from_hms_opt(h, m, 0).unwrap(),
        workspace: ws.map(ToString::to_string),
    };
    assert_eq!(WallpaperShow::choose(&triggers, &at(12, 0, false, None)), None);
    assert_eq!(WallpaperShow::choose(&triggers, &at(23, 30, true, None)), Some("b"));
    assert_eq!(WallpaperShow::choose(&triggers, &at(5, 59, false, None)), Some("b"));
    assert_eq!(WallpaperShow::choose(&triggers, &at(6, 0, true, None)), Some("c"));
    assert_eq!(WallpaperShow::choose(&triggers, &at(23, 30, false, Some("dev"))), Some("a"));
}
