use crate::linux::single_instance;
use sector_core::{l, ConfigStore, MainPages};
use sector_engine::Log;
use std::path::Path;
use std::time::Instant;
use x11rb::connection::Connection;
use x11rb::protocol::xproto::{
    AtomEnum, ChangeGCAux, ConnectionExt, CreateGCAux, CreateWindowAux, EventMask, Gcontext, PropMode,
    Rectangle, WindowClass,
};
use x11rb::protocol::Event;
use x11rb::rust_connection::RustConnection;
use x11rb::wrapper::ConnectionExt as WrapperConnectionExt;

const PAGES: &[&str] = &["home", "screens", "hotkeys", "rules", "workspaces", "options"];

fn page_title(key: &str) -> String {
    format!("Sector — {}", MainPages::title(key))
}

fn draw_window(
    conn: &RustConnection,
    win: u32,
    gc: Gcontext,
    width: u16,
    height: u16,
    page: &str,
    config_path: &str,
) {
    let loaded = ConfigStore::load(Path::new(config_path));
    let cfg = loaded.config;

    // Background
    let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(0x00F8FAFC));
    let _ = conn.poly_fill_rectangle(
        win,
        gc,
        &[Rectangle {
            x: 0,
            y: 0,
            width,
            height,
        }],
    );

    // Sidebar
    let sidebar_w: u16 = 210;
    let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(0x00111315));
    let _ = conn.poly_fill_rectangle(
        win,
        gc,
        &[Rectangle {
            x: 0,
            y: 0,
            width: sidebar_w,
            height,
        }],
    );

    // Accent brand bar
    let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(0x0014B8A6));
    let _ = conn.poly_fill_rectangle(
        win,
        gc,
        &[Rectangle {
            x: 0,
            y: 0,
            width: sidebar_w,
            height: 4,
        }],
    );

    // Brand text
    let _ = conn.change_gc(
        gc,
        &ChangeGCAux::new()
            .foreground(0x00FFFFFF)
            .background(0x00111315),
    );
    let _ = conn.image_text8(win, gc, 20, 36, b"Sector 2.0");

    // Sidebar items
    for (idx, &key) in PAGES.iter().enumerate() {
        let y = 76 + (idx as i16) * 40;
        let active = key == page;
        let bg = if active { 0x000F766E } else { 0x00111315 };
        if active {
            let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(bg));
            let _ = conn.poly_fill_rectangle(
                win,
                gc,
                &[Rectangle {
                    x: 12,
                    y: y - 20,
                    width: sidebar_w - 24,
                    height: 30,
                }],
            );
        }
        let label = format!("{}  {}", idx + 1, ascii_fallback(&MainPages::title(key)));
        let _ = conn.change_gc(
            gc,
            &ChangeGCAux::new()
                .foreground(if active { 0x00FFFFFF } else { 0x00CBD5E1 })
                .background(bg),
        );
        let _ = conn.image_text8(win, gc, 24, y, label.as_bytes());
    }

    // Header
    let heading = ascii_fallback(&MainPages::title(page));
    let _ = conn.change_gc(
        gc,
        &ChangeGCAux::new()
            .foreground(0x000F172A)
            .background(0x00F8FAFC),
    );
    let _ = conn.image_text8(win, gc, (sidebar_w + 32) as i16, 44, heading.as_bytes());

    // Divider
    let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(0x00CBD5E1));
    let _ = conn.poly_fill_rectangle(
        win,
        gc,
        &[Rectangle {
            x: (sidebar_w + 32) as i16,
            y: 62,
            width: width.saturating_sub(sidebar_w + 64),
            height: 1,
        }],
    );

    // Content card
    let card_x = (sidebar_w + 32) as i16;
    let card_y = 84i16;
    let card_w = width.saturating_sub(sidebar_w + 64);
    let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(0x00FFFFFF));
    let _ = conn.poly_fill_rectangle(
        win,
        gc,
        &[Rectangle {
            x: card_x,
            y: card_y,
            width: card_w,
            height: 280,
        }],
    );
    let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(0x00E2E8F0));
    let _ = conn.poly_rectangle(
        win,
        gc,
        &[Rectangle {
            x: card_x,
            y: card_y,
            width: card_w,
            height: 280,
        }],
    );

    let lines: Vec<String> = match page {
        "home" => vec![
            format!("Config: {config_path}"),
            format!("Disposition par defaut: {}", cfg.default_layout_id),
            format!("Marge entre zones: {} px", cfg.gap),
            format!("Mode agrandir: {:?}", cfg.maximize_mode),
            format!("Regles actives: {}", cfg.rules.len()),
            format!("Espaces memorises: {}", cfg.snapshots.len()),
            "Ctrl+1..6: changer de page".to_string(),
        ],
        "screens" => vec![
            format!("Disposition par defaut: {}", cfg.default_layout_id),
            format!("Marge entre zones: {} px", cfg.gap),
            format!("Dispositions personnalisees: {}", cfg.custom_layouts.len()),
            format!("Ensembles d'ecrans: {}", cfg.monitor_sets.len()),
        ],
        "hotkeys" => {
            let mut v: Vec<String> = cfg
                .hotkeys
                .iter()
                .take(9)
                .map(|(a, k)| format!("{a:?}: {k}"))
                .collect();
            if v.is_empty() {
                v.push("Aucun raccourci configure.".to_string());
            }
            v
        }
        "rules" => {
            let mut v: Vec<String> = cfg
                .rules
                .iter()
                .take(8)
                .map(|r| {
                    format!(
                        "{} ({:?}) -> ecran {} zones {:?}",
                        r.process, r.action, r.monitor, r.zones
                    )
                })
                .collect();
            if v.is_empty() {
                v.push("Aucune regle par application.".to_string());
            }
            v
        }
        "workspaces" => {
            let mut v: Vec<String> = cfg
                .snapshots
                .iter()
                .take(8)
                .map(|s| format!("{} ({} fenetres)", s.name, s.entries.len()))
                .collect();
            if v.is_empty() {
                v.push("Aucun espace de travail enregistre.".to_string());
            }
            v
        }
        _ => vec![
            format!("Langue: {}", cfg.language),
            format!("Demarrer reduit: {}", cfg.start_minimized),
            format!("Replacer sur changement d'ecrans: {}", cfg.resnap_on_display_change),
            format!("Plein ecran dans la zone: {}", cfg.fullscreen_in_zone),
            format!("Touche du glisser: {}", cfg.drag_modifier),
            "Fermer cette fenetre libere toute la memoire UI.".to_string(),
        ],
    };

    let _ = conn.change_gc(
        gc,
        &ChangeGCAux::new()
            .foreground(0x001E293B)
            .background(0x00FFFFFF),
    );
    for (i, line) in lines.iter().enumerate() {
        let s = ascii_fallback(line);
        let max_len = s.len().min(78);
        let _ = conn.image_text8(
            win,
            gc,
            card_x + 20,
            card_y + 32 + (i as i16) * 28,
            &s.as_bytes()[..max_len],
        );
    }

    let _ = conn.flush();
}

fn ascii_fallback(s: &str) -> String {
    s.chars()
        .map(|c| match c {
            'é' | 'è' | 'ê' | 'ë' => 'e',
            'É' | 'È' | 'Ê' | 'Ë' => 'E',
            'à' | 'â' | 'ä' => 'a',
            'À' | 'Â' | 'Ä' => 'A',
            'î' | 'ï' => 'i',
            'ô' | 'ö' => 'o',
            'ù' | 'û' | 'ü' => 'u',
            'ç' => 'c',
            '—' | '–' => '-',
            '×' => 'x',
            '«' | '»' => '"',
            '’' => '\'',
            c if c.is_ascii() => c,
            _ => ' ',
        })
        .collect()
}

pub fn run(config_path: &str, log_dir: &str, initial_page: &str) -> i32 {
    let start_all = Instant::now();
    let lang = ConfigStore::peek_language(Path::new(config_path));
    l::init(lang.as_deref(), &std::env::var("LANG").unwrap_or_else(|_| "fr".to_string()));
    Log::init(log_dir.to_string());

    let Ok((conn, screen_num)) = RustConnection::connect(None) else {
        return 1;
    };
    let screen = &conn.setup().roots[screen_num];
    let root = screen.root;
    let Ok(win) = conn.generate_id() else {
        return 1;
    };
    let Ok(gc) = conn.generate_id() else {
        return 1;
    };

    let mut width: u16 = 880;
    let mut height: u16 = 540;
    let values = CreateWindowAux::new()
        .background_pixel(0x00F8FAFC)
        .event_mask(
            EventMask::EXPOSURE
                | EventMask::STRUCTURE_NOTIFY
                | EventMask::KEY_PRESS
                | EventMask::BUTTON_PRESS,
        );
    if conn
        .create_window(
            screen.root_depth,
            win,
            root,
            160,
            120,
            width,
            height,
            0,
            WindowClass::INPUT_OUTPUT,
            screen.root_visual,
            &values,
        )
        .is_err()
    {
        return 1;
    }
    if conn.create_gc(gc, win, &CreateGCAux::new()).is_err() {
        return 1;
    }

    let atom = |name: &str| {
        conn.intern_atom(false, name.as_bytes())
            .ok()
            .and_then(|c| c.reply().ok())
            .map(|r| r.atom)
            .unwrap_or(0)
    };
    let utf8 = atom("UTF8_STRING");
    let net_wm_name = atom("_NET_WM_NAME");
    let net_wm_pid = atom("_NET_WM_PID");
    let net_wm_type = atom("_NET_WM_WINDOW_TYPE");
    let net_wm_type_normal = atom("_NET_WM_WINDOW_TYPE_NORMAL");
    let wm_protocols = atom("WM_PROTOCOLS");
    let wm_delete = atom("WM_DELETE_WINDOW");

    let mut current_page = if PAGES.contains(&initial_page) {
        initial_page.to_string()
    } else {
        "home".to_string()
    };

    let set_title = |page: &str| {
        let title = page_title(page);
        let _ = conn.change_property8(PropMode::REPLACE, win, AtomEnum::WM_NAME, AtomEnum::STRING, title.as_bytes());
        let _ = conn.change_property8(PropMode::REPLACE, win, net_wm_name, utf8, title.as_bytes());
    };
    set_title(&current_page);
    let _ = conn.change_property8(PropMode::REPLACE, win, AtomEnum::WM_CLASS, AtomEnum::STRING, b"sector\0Sector\0");
    let _ = conn.change_property32(PropMode::REPLACE, win, net_wm_pid, AtomEnum::CARDINAL, &[std::process::id()]);
    let _ = conn.change_property32(PropMode::REPLACE, win, net_wm_type, AtomEnum::ATOM, &[net_wm_type_normal]);
    let _ = conn.change_property32(PropMode::REPLACE, win, wm_protocols, AtomEnum::ATOM, &[wm_delete]);

    let _ = conn.map_window(win);
    let _ = conn.flush();

    // Keycode table for Ctrl+1..6
    let min_kc = conn.setup().min_keycode;
    let max_kc = conn.setup().max_keycode;
    let digit_codes: Vec<(u8, usize)> = conn
        .get_keyboard_mapping(min_kc, max_kc - min_kc + 1)
        .ok()
        .and_then(|c| c.reply().ok())
        .map(|m| {
            let per = m.keysyms_per_keycode as usize;
            let mut out = Vec::new();
            for i in 0..((max_kc - min_kc + 1) as usize) {
                let kc = min_kc + i as u8;
                let base = i * per;
                if base < m.keysyms.len() {
                    let sym = m.keysyms[base];
                    if (0x31..=0x36).contains(&sym) {
                        out.push((kc, (sym - 0x31) as usize));
                    }
                }
            }
            out
        })
        .unwrap_or_default();

    let sock_path = std::path::PathBuf::from(format!("{}.sock", single_instance::base_path().display()));
    let _ = single_instance::send_to(&sock_path, "ui-ready");

    Log::info(&format!(
        "Fenêtre principale ouverte en {} ms.",
        start_all.elapsed().as_millis()
    ));
    let mut page_start = Instant::now();
    draw_window(&conn, win, gc, width, height, &current_page, config_path);
    Log::info(&format!(
        "{} : prête en {} ms.",
        MainPages::title(&current_page),
        page_start.elapsed().as_millis()
    ));

    loop {
        match conn.wait_for_event() {
            Ok(Event::Expose(ev)) if ev.window == win && ev.count == 0 => {
                draw_window(&conn, win, gc, width, height, &current_page, config_path);
            }
            Ok(Event::ConfigureNotify(ev)) if ev.window == win => {
                width = ev.width;
                height = ev.height;
            }
            Ok(Event::ButtonPress(ev)) if ev.event == win => {
                if ev.event_x >= 12 && ev.event_x <= 198 && ev.event_y >= 56 {
                    let idx = ((ev.event_y - 56) / 40) as usize;
                    if let Some(&key) = PAGES.get(idx)
                        && key != current_page
                    {
                        page_start = Instant::now();
                        current_page = key.to_string();
                        set_title(&current_page);
                        draw_window(&conn, win, gc, width, height, &current_page, config_path);
                        Log::info(&format!(
                            "{} : prête en {} ms.",
                            MainPages::title(&current_page),
                            page_start.elapsed().as_millis()
                        ));
                    }
                }
            }
            Ok(Event::KeyPress(ev)) if ev.event == win => {
                let ctrl = u16::from(ev.state) & u16::from(x11rb::protocol::xproto::KeyButMask::CONTROL) != 0;
                if ctrl
                    && let Some((_, idx)) = digit_codes.iter().find(|(kc, _)| *kc == ev.detail)
                    && let Some(&key) = PAGES.get(*idx)
                {
                    page_start = Instant::now();
                    current_page = key.to_string();
                    set_title(&current_page);
                    draw_window(&conn, win, gc, width, height, &current_page, config_path);
                    Log::info(&format!(
                        "{} : prête en {} ms.",
                        MainPages::title(&current_page),
                        page_start.elapsed().as_millis()
                    ));
                }
            }
            Ok(Event::ClientMessage(ev)) => {
                if ev.window == win && ev.type_ == wm_protocols && ev.data.as_data32()[0] == wm_delete {
                    break;
                }
            }
            Ok(Event::DestroyNotify(ev)) if ev.window == win => break,
            Ok(_) => {}
            Err(_) => break,
        }
    }
    0
}
