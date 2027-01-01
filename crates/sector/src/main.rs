#![cfg_attr(all(windows, not(test)), windows_subsystem = "windows")]

#[cfg(windows)]
mod ui;
#[cfg(windows)]
mod windows;

#[cfg(windows)]
mod app {
    use crate::ui::{self, MainWindow};
    use crate::windows::caption_button::CaptionUiEvent;
    use crate::windows::message_window::{
        self, MessageWindow, MsgEvent, OpenResult, MSG_TRAY_CLICK_TIMER, MSG_UI_REFRESH_TIMER,
        MSG_UPDATE_CHECK_TIMER, MSG_WALLPAPER_DONE,
    };
    use crate::windows::platform_win::{self, WindowsPlatform};
    use crate::windows::tray::{BalloonIcon, MenuItem, TrayIcon};
    use crate::windows::{autostart, monitors, test_window, updater, win32, window_ops};
    use sector_core::{
        l, AppConfig, ConfigStore, DefaultHotkeys, HotkeyAction, HotkeyLabels, LayoutDefinition,
        LayoutTemplates, MainPages, MaximizeMode, NormRect, OnlineImage, RuleAction, RuleLogic,
        Startup, WallpaperOnline, WallpaperSource, WindowRule,
    };
    use sector_engine::{
        AppCommands, AppHost, EngineEvent, HotkeyManager, HotkeyResolution, Log, MonitorState,
        Platform, WallpaperService, ZoneEngine,
    };
    use std::cell::RefCell;
    use std::path::{Path, PathBuf};
    use std::rc::Rc;
    use std::sync::{Arc, Mutex};
    use windows::Win32::Foundation::{ERROR_ALREADY_EXISTS, LPARAM, WPARAM};
    use windows::Win32::System::Threading::CreateMutexW;
    use windows::Win32::UI::WindowsAndMessaging::{
        DispatchMessageW, GetMessageW, PostMessageW, PostQuitMessage, TranslateMessage,
        MB_ICONINFORMATION, MB_ICONWARNING, MB_OK, MSG, WM_LBUTTONDBLCLK, WM_LBUTTONUP,
        WM_RBUTTONUP,
    };

    const TRAY_CMD_PAUSE: u32 = 1;
    const TRAY_CMD_SHOW_ALL: u32 = 2;
    const TRAY_CMD_OPEN: u32 = 3;
    const TRAY_CMD_EXIT: u32 = 4;
    const TRAY_CMD_FULLSCREEN: u32 = 5;
    const TRAY_CMD_AUTOSTART: u32 = 6;
    const TRAY_CMD_MINIMIZED: u32 = 7;
    const TRAY_CMD_ELEVATED: u32 = 8;
    const TRAY_CMD_OPEN_CONFIG: u32 = 9;
    const TRAY_CMD_RELOAD: u32 = 10;
    const TRAY_CMD_OPEN_LOGS: u32 = 11;
    const TRAY_CMD_HELP: u32 = 12;
    const TRAY_CMD_WP_NEXT: u32 = 13;
    const TRAY_CMD_WP_PREV: u32 = 14;
    const TRAY_CMD_WP_PAUSE: u32 = 15;
    const TRAY_CMD_WP_OPEN: u32 = 16;
    const TRAY_CMD_MAX_NATIVE: u32 = 20;
    const TRAY_CMD_MAX_BUTTON: u32 = 21;
    const TRAY_CMD_MAX_OFF: u32 = 22;
    const TRAY_CMD_GAP_BASE: u32 = 100;
    const TRAY_CMD_MON_LAYOUT_BASE: u32 = 1000;
    const TRAY_CMD_MON_TOGGLE_BASE: u32 = 2000;
    const TRAY_CMD_MON_EDIT_BASE: u32 = 2100;
    const TRAY_CMD_MON_FLASH_BASE: u32 = 2200;
    const TRAY_CMD_SNAP_RESTORE_BASE: u32 = 3000;
    const TRAY_CMD_WP_PROF_BASE: u32 = 4000;

    fn env_path(var: &str, fallback: &str) -> PathBuf {
        std::env::var_os(var)
            .map(PathBuf::from)
            .unwrap_or_else(|| PathBuf::from(fallback))
    }

    fn bool_dotnet(b: bool) -> &'static str {
        if b { "True" } else { "False" }
    }

    fn full_path_str(p: &str) -> String {
        std::fs::canonicalize(p)
            .map(|c| {
                let s = c.to_string_lossy().into_owned();
                s.strip_prefix(r"\\?\").unwrap_or(&s).to_string()
            })
            .unwrap_or_else(|_| p.to_string())
    }

    fn system_ui_language() -> String {
        unsafe extern "system" {
            fn GetUserDefaultLocaleName(lp_locale_name: *mut u16, cch_locale_name: i32) -> i32;
        }
        let mut buf = [0u16; 85];
        // SAFETY: Tampon pile UTF-16 de 85 u16 (LOCALE_NAME_MAX_LENGTH).
        let len = unsafe { GetUserDefaultLocaleName(buf.as_mut_ptr(), buf.len() as i32) };
        if len > 1 {
            String::from_utf16_lossy(&buf[..(len as usize - 1)])
        } else {
            "fr".to_string()
        }
    }

    type OnlineResultSlot = Arc<Mutex<Option<(String, Result<OnlineImage, (bool, String)>)>>>;

    struct HostState {
        config_path: String,
        tray: TrayIcon,
        pending_open_page: Option<String>,
        pending_editor: Option<(String, Option<String>)>,
        request_exit: bool,
        request_restart: bool,
        ui_refresh_armed: bool,
    }

    impl AppHost for HostState {
        fn config_path(&self) -> &str {
            &self.config_path
        }

        fn save_config(&mut self, config: &AppConfig) {
            if let Err(e) = ConfigStore::save(Path::new(&self.config_path), config) {
                Log::error(&format!("Enregistrement de la configuration : {e}"));
                self.tray.balloon(
                    "Sector",
                    &l::f("Impossible d'enregistrer la configuration : {0}", &[&e.to_string()]),
                    BalloonIcon::Error,
                );
            }
        }

        fn reload_config(&mut self) {
            // Traité par AppState::reload_config.
        }

        fn open_main_window(&mut self, page: Option<&str>) {
            self.pending_open_page = Some(page.unwrap_or("home").to_string());
        }

        fn open_editor(&mut self, monitor: &MonitorState, layout_id: Option<&str>) {
            self.pending_editor = Some((monitor.id().to_string(), layout_id.map(|s| s.to_string())));
        }

        fn open_path(&mut self, path: &str) {
            window_ops::open_with_shell(path);
        }

        fn exit(&mut self) {
            self.request_exit = true;
        }

        fn restart(&mut self) {
            self.request_restart = true;
            self.request_exit = true;
        }
    }

    struct AppState {
        msg_hwnd: isize,
        engine: ZoneEngine,
        platform: WindowsPlatform,
        hotkeys: HotkeyManager,
        wallpaper: WallpaperService,
        host: HostState,
        main_window: Option<MainWindow>,
        pending_tray_click: bool,
        after_update_ok: Option<bool>,
        online_in_flight: Option<String>,
        online_result: OnlineResultSlot,
    }

    impl AppState {
        fn poll_online_fetch(&mut self) {
            if self.online_in_flight.is_some() {
                return;
            }
            let Some(key) = self
                .wallpaper
                .pending_online_fetch(&self.engine, &self.platform)
            else {
                return;
            };
            self.online_in_flight = Some(key.clone());
            let slot = self.online_result.clone();
            let msg_hwnd = self.msg_hwnd;
            std::thread::spawn(move || {
                let res = match WallpaperOnline::get(&key) {
                    Ok(img) => Ok(img),
                    Err(e) => {
                        Log::warn(&format!("Image en ligne : {}", e.message));
                        Err((e.answered, e.message))
                    }
                };
                if let Ok(mut guard) = slot.lock() {
                    *guard = Some((key, res));
                }
                // SAFETY: Réveille le thread principal pour appliquer l'image ou l'erreur.
                unsafe {
                    let _ = PostMessageW(
                        Some(win32::hwnd(msg_hwnd)),
                        MSG_WALLPAPER_DONE,
                        WPARAM(0),
                        LPARAM(0),
                    );
                }
            });
        }

        fn save_config(&mut self) {
            self.host.save_config(&self.engine.config);
        }

        fn drain_engine_events(&mut self) {
            let events = self.engine.drain_events();
            for ev in events {
                match ev {
                    EngineEvent::Notify(msg) => {
                        self.host.tray.balloon("Sector", &msg, BalloonIcon::Warning);
                    }
                    EngineEvent::ConfigChanged => {
                        self.save_config();
                    }
                    EngineEvent::StateChanged => {
                        self.host.tray.set_paused(self.engine.paused());
                        if self.main_window.is_some() && !self.host.ui_refresh_armed {
                            self.host.ui_refresh_armed = true;
                            unsafe {
                                let _ = windows::Win32::UI::WindowsAndMessaging::SetTimer(
                                    Some(win32::hwnd(self.msg_hwnd)),
                                    MSG_UI_REFRESH_TIMER,
                                    100,
                                    None,
                                );
                            }
                        }
                    }
                    EngineEvent::SwapModeChanged(on) => {
                        self.hotkeys.set_swap_keys(&mut self.platform, on);
                    }
                    EngineEvent::SnapshotRestored(_) => {}
                }
            }
            if let Some(page) = self.host.pending_open_page.take() {
                self.open_main_window(Some(&page));
            }
            if let Some((mon_id, lay_id)) = self.host.pending_editor.take() {
                self.open_editor_for(&mon_id, lay_id.as_deref());
            }
            if self.host.request_exit {
                self.shutdown_loop();
            }
        }

        fn build_ui_state_json(&self, page_override: Option<&str>) -> String {
            let page = page_override
                .map(|s| s.to_string())
                .or_else(|| self.main_window.as_ref().map(|w| w.page.clone()))
                .unwrap_or_else(|| "home".to_string());
            let pages: Vec<_> = MainPages::order(true)
                .iter()
                .map(|k| {
                    let icon = match *k {
                        "home" => "⌂",
                        "screens" => "▣",
                        "hotkeys" => "⌨",
                        "rules" => "☰",
                        "workspaces" => "⧉",
                        "wallpaper" => "🖼",
                        _ => "⚙",
                    };
                    serde_json::json!({
                        "key": k,
                        "title": MainPages::title(k),
                        "icon": icon,
                    })
                })
                .collect();
            let search_entries: Vec<_> = MainPages::search_entries(None)
                .iter()
                .map(|e| {
                    serde_json::json!({
                        "page": e.page,
                        "pageTitle": MainPages::title(&e.page),
                        "label": e.text,
                        "keywords": e.target,
                    })
                })
                .collect();
            let monitors_json: Vec<_> = self
                .engine
                .monitor_states()
                .iter()
                .map(|m| {
                    let zones: Vec<_> = m
                        .layout
                        .zones
                        .iter()
                        .map(|z| serde_json::json!({ "l": z.x, "t": z.y, "r": z.right(), "b": z.bottom() }))
                        .collect();
                    serde_json::json!({
                        "id": m.id(),
                        "label": m.label(),
                        "dpi": m.info.dpi,
                        "layoutId": m.layout.id,
                        "layoutName": m.layout.name,
                        "suspended": self.engine.is_suspended(m),
                        "zones": zones,
                    })
                })
                .collect();
            let built_in_ids: std::collections::HashSet<String> = LayoutTemplates::all()
                .into_iter()
                .map(|l| l.id)
                .collect();
            let layouts_json: Vec<_> = self
                .engine
                .config
                .all_layouts()
                .into_iter()
                .map(|l| {
                    let zones: Vec<_> = l
                        .zones
                        .iter()
                        .map(|z| serde_json::json!({ "l": z.x, "t": z.y, "r": z.right(), "b": z.bottom() }))
                        .collect();
                    let is_built_in = built_in_ids.contains(&l.id);
                    serde_json::json!({
                        "id": l.id,
                        "name": l.name,
                        "builtIn": is_built_in,
                        "zones": zones,
                    })
                })
                .collect();
            let hotkeys_json: Vec<_> = HotkeyAction::ALL
                .iter()
                .map(|&a| {
                    let key_str = self
                        .engine
                        .config
                        .hotkeys
                        .get(&a)
                        .cloned()
                        .unwrap_or_default();
                    let problem = self.hotkeys.problems.get(&a).cloned().unwrap_or_default();
                    serde_json::json!({
                        "action": format!("{a:?}"),
                        "label": HotkeyLabels::for_action(a),
                        "display": key_str,
                        "problem": problem,
                    })
                })
                .collect();
            let rules_json: Vec<_> = self
                .engine
                .config
                .rules
                .iter()
                .map(|r| {
                    serde_json::json!({
                        "label": RuleLogic::describe(r),
                        "actionText": match r.action {
                            RuleAction::Ignore => l::t("Ne jamais gérer"),
                            RuleAction::Zone => l::f("Zone {0}", &[&r.zones.first().copied().unwrap_or(1)]),
                        },
                    })
                })
                .collect();
            let snapshots_json: Vec<_> = self
                .engine
                .config
                .snapshots
                .iter()
                .map(|s| {
                    serde_json::json!({
                        "name": s.name,
                        "hotkey": s.hotkey.clone().unwrap_or_default(),
                        "count": s.entries.len(),
                    })
                })
                .collect();
            let max_modes: Vec<_> = AppCommands::maximize_modes(&self.platform)
                .into_iter()
                .map(|(m, label)| {
                    serde_json::json!({
                        "value": format!("{m:?}"),
                        "label": label,
                    })
                })
                .collect();
            let langs: Vec<_> = MainPages::languages()
                .iter()
                .map(|(code, name)| serde_json::json!({ "code": code, "name": name }))
                .collect();

            serde_json::json!({
                "version": updater::current_version(),
                "page": page,
                "dark": ui::effective_dark_theme(),
                "rtl": l::right_to_left(),
                "paused": self.engine.paused(),
                "elevated": window_ops::is_process_elevated(),
                "autoStart": self.platform.auto_start(),
                "pages": pages,
                "searchEntries": search_entries,
                "labels": {
                    "searchPlaceholder": l::t("Rechercher un réglage"),
                    "homeTitle": MainPages::title("home"),
                },
                "config": self.engine.config,
                "monitors": monitors_json,
                "layouts": layouts_json,
                "hotkeys": hotkeys_json,
                "rules": rules_json,
                "snapshots": snapshots_json,
                "maximizeModes": max_modes,
                "languages": langs,
            })
            .to_string()
        }

        fn open_main_window(&mut self, page: Option<&str>) {
            self.platform.hide_caption_button();
            if self.main_window.is_some() {
                if let Some(win) = &mut self.main_window {
                    win.focus_and_navigate(page);
                }
                let json = self.build_ui_state_json(page);
                if let Some(win) = &self.main_window {
                    win.push_state(&json);
                }
                return;
            }
            let json = self.build_ui_state_json(page);
            let mons = self.platform.monitors();
            match MainWindow::open(
                self.msg_hwnd,
                &self.host.config_path,
                &mons,
                page,
                None,
                &json,
            ) {
                Ok(win) => {
                    self.main_window = Some(win);
                }
                Err(e) => {
                    Log::error(&format!("Ouverture fenêtre principale : {e}"));
                    self.host.tray.balloon("Sector", &e, BalloonIcon::Error);
                }
            }
        }

        fn open_editor_for(&mut self, monitor_id: &str, layout_id: Option<&str>) {
            self.open_main_window(Some("screens"));
            if let Some(win) = &mut self.main_window {
                win.editor_monitor_id = Some(monitor_id.to_string());
                win.editor_layout_id = layout_id.map(|s| s.to_string());
            }
            if self.main_window.is_some() {
                let json = self.build_ui_state_json(Some("screens"));
                if let Some(win) = &self.main_window {
                    win.push_state(&json);
                }
            }
        }

        fn open_editor_at_cursor(&mut self) {
            let hmon = monitors::from_cursor();
            let target = self
                .engine
                .monitor_states()
                .iter()
                .find(|m| m.info.handle == hmon)
                .or_else(|| self.engine.primary())
                .map(|m| m.id().to_string());
            if let Some(id) = target {
                self.open_editor_for(&id, None);
            }
        }

        fn push_ui_state(&mut self) {
            self.host.ui_refresh_armed = false;
            if self.main_window.is_some() {
                let json = self.build_ui_state_json(None);
                if let Some(win) = &self.main_window {
                    win.push_state(&json);
                }
            }
        }

        fn handle_ui_ipc(&mut self, raw: &str) {
            let Ok(v) = serde_json::from_str::<serde_json::Value>(raw) else {
                return;
            };
            let cmd = v.get("cmd").and_then(|s| s.as_str()).unwrap_or("");
            match cmd {
                "navigate" => {
                    if let Some(p) = v.get("page").and_then(|s| s.as_str())
                        && let Some(win) = &mut self.main_window
                    {
                        win.page = p.to_string();
                    }
                    self.push_ui_state();
                }
                "setPaused" => {
                    let p = v.get("paused").and_then(|b| b.as_bool()).unwrap_or(false);
                    AppCommands::set_paused(&mut self.engine, &mut self.platform, p);
                }
                "showZones" => {
                    self.engine.on_hotkey(&mut self.platform, HotkeyAction::ShowZones);
                }
                "flashMonitor" => {
                    if let Some(id) = v.get("monitorId").and_then(|s| s.as_str())
                        && let Some(ms) = self
                            .engine
                            .monitor_states()
                            .iter()
                            .find(|m| m.id() == id)
                            .cloned()
                    {
                        self.engine.flash_monitor(&mut self.platform, &ms);
                    }
                }
                "setLayout" => {
                    if let (Some(mid), Some(lid)) = (
                        v.get("monitorId").and_then(|s| s.as_str()),
                        v.get("layoutId").and_then(|s| s.as_str()),
                    ) && let Some(ms) = self
                        .engine
                        .monitor_states()
                        .iter()
                        .find(|m| m.id() == mid)
                        .cloned()
                    {
                        self.engine.set_layout(&mut self.platform, &ms, lid);
                        self.save_config();
                    }
                }
                "toggleZones" => {
                    if let Some(mid) = v.get("monitorId").and_then(|s| s.as_str())
                        && let Some(ms) = self
                            .engine
                            .monitor_states()
                            .iter()
                            .find(|m| m.id() == mid)
                            .cloned()
                    {
                        self.engine.toggle_zones(&mut self.platform, Some(&ms));
                    }
                }
                "saveLayout" => {
                    let name = v
                        .get("name")
                        .and_then(|s| s.as_str())
                        .unwrap_or("Personnalisée")
                        .trim();
                    let existing_id = v.get("layoutId").and_then(|s| s.as_str()).unwrap_or("");
                    let zones: Vec<NormRect> = v
                        .get("zones")
                        .and_then(|a| a.as_array())
                        .map(|arr| {
                            arr.iter()
                                .filter_map(|z| {
                                    let l = z.get("l")?.as_f64()?;
                                    let t = z.get("t")?.as_f64()?;
                                    let r = z.get("r")?.as_f64()?;
                                    let b = z.get("b")?.as_f64()?;
                                    Some(NormRect::new(l, t, (r - l).max(0.01), (b - t).max(0.01)))
                                })
                                .collect()
                        })
                        .unwrap_or_default();
                    if !zones.is_empty() {
                        let id = if existing_id.is_empty() {
                            format!(
                                "custom-{}",
                                std::time::SystemTime::now()
                                    .duration_since(std::time::UNIX_EPOCH)
                                    .map(|d| d.as_millis())
                                    .unwrap_or(1)
                            )
                        } else {
                            existing_id.to_string()
                        };
                        let def = LayoutDefinition {
                            id: id.clone(),
                            name: name.to_string(),
                            zones,
                        };
                        if let Some(pos) = self
                            .engine
                            .config
                            .custom_layouts
                            .iter()
                            .position(|l| l.id == id)
                        {
                            self.engine.config.custom_layouts[pos] = def;
                        } else {
                            self.engine.config.custom_layouts.push(def);
                        }
                        self.save_config();
                        if let Some(mid) = v.get("monitorId").and_then(|s| s.as_str())
                            && let Some(ms) = self
                                .engine
                                .monitor_states()
                                .iter()
                                .find(|m| m.id() == mid)
                                .cloned()
                        {
                            self.engine.set_layout(&mut self.platform, &ms, &id);
                            self.save_config();
                        } else {
                            self.engine.apply_config_change(&mut self.platform);
                        }
                    }
                }
                "deleteLayout" => {
                    if let Some(lid) = v.get("layoutId").and_then(|s| s.as_str()) {
                        self.engine.config.custom_layouts.retain(|l| l.id != lid);
                        self.save_config();
                        self.engine.apply_config_change(&mut self.platform);
                    }
                }
                "setHotkey" => {
                    if let (Some(action_name), Some(val)) = (
                        v.get("action").and_then(|s| s.as_str()),
                        v.get("value").and_then(|s| s.as_str()),
                    ) && let Some(&act) = HotkeyAction::ALL
                        .iter()
                        .find(|a| format!("{a:?}") == action_name)
                    {
                        self.engine.config.hotkeys.insert(act, val.to_string());
                        self.save_config();
                        self.hotkeys.register_all(&mut self.platform, &self.engine.config);
                        self.engine.raise_state_changed(&mut self.platform);
                    }
                }
                "resetHotkeys" => {
                    self.engine.config.hotkeys = DefaultHotkeys::create();
                    self.save_config();
                    self.hotkeys.register_all(&mut self.platform, &self.engine.config);
                    self.engine.raise_state_changed(&mut self.platform);
                }
                "addRule" => {
                    let proc = v
                        .get("process")
                        .and_then(|s| s.as_str())
                        .unwrap_or("")
                        .trim();
                    if !proc.is_empty() {
                        let action = match v.get("action").and_then(|s| s.as_str()) {
                            Some("Ignore") => RuleAction::Ignore,
                            _ => RuleAction::Zone,
                        };
                        let zone = v.get("zone").and_then(|n| n.as_i64()).unwrap_or(0).max(0) as i32;
                        self.engine.config.rules.push(WindowRule {
                            process: proc.to_string(),
                            class_name: None,
                            title_contains: None,
                            action,
                            monitor: 1,
                            zones: vec![zone + 1],
                            maximize: false,
                        });
                        self.save_config();
                        self.engine.raise_state_changed(&mut self.platform);
                    }
                }
                "deleteRule" => {
                    if let Some(i) = v.get("index").and_then(|n| n.as_u64())
                        && (i as usize) < self.engine.config.rules.len()
                    {
                        self.engine.config.rules.remove(i as usize);
                        self.save_config();
                        self.engine.raise_state_changed(&mut self.platform);
                    }
                }
                "saveSnapshot" => {
                    let name = v.get("name").and_then(|s| s.as_str()).unwrap_or("Espace");
                    let hk = v
                        .get("hotkey")
                        .and_then(|s| s.as_str())
                        .filter(|s| !s.trim().is_empty());
                    AppCommands::save_snapshot(
                        &mut self.engine,
                        &mut self.hotkeys,
                        &mut self.platform,
                        &mut self.host,
                        name,
                        hk,
                    );
                }
                "restoreSnapshot" => {
                    if let Some(i) = v.get("index").and_then(|n| n.as_u64())
                        && let Some(s) = self.engine.config.snapshots.get(i as usize).cloned()
                    {
                        self.engine.restore_snapshot(&mut self.platform, &s);
                    }
                }
                "replaceSnapshot" => {
                    if let Some(i) = v.get("index").and_then(|n| n.as_u64())
                        && let Some(existing) = self.engine.config.snapshots.get(i as usize).cloned()
                    {
                        let mut fresh = self.engine.capture_snapshot(&self.platform, &existing.name);
                        fresh.hotkey = existing.hotkey;
                        self.engine.config.snapshots[i as usize] = fresh;
                        self.save_config();
                        self.engine.raise_state_changed(&mut self.platform);
                    }
                }
                "deleteSnapshot" => {
                    if let Some(i) = v.get("index").and_then(|n| n.as_u64())
                        && let Some(s) = self.engine.config.snapshots.get(i as usize).cloned()
                    {
                        AppCommands::delete_snapshot(
                            &mut self.engine,
                            &mut self.hotkeys,
                            &mut self.platform,
                            &mut self.host,
                            &s.name,
                        );
                    }
                }
                "setWallpaperEnabled" => {
                    let on = v.get("enabled").and_then(|b| b.as_bool()).unwrap_or(false);
                    self.engine.config.wallpaper.enabled = on;
                    self.save_config();
                    self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
                    self.engine.raise_state_changed(&mut self.platform);
                }
                "wallpaperStep" => {
                    let delta = v.get("delta").and_then(|n| n.as_i64()).unwrap_or(1) as i32;
                    self.wallpaper.step(delta, &mut self.engine, &mut self.platform);
                }
                "setWallpaperSource" => {
                    if let Some(src_s) = v.get("source").and_then(|s| s.as_str()) {
                        let src = match src_s {
                            "Folder" => WallpaperSource::Folder,
                            "Color" => WallpaperSource::Color,
                            "Gradient" => WallpaperSource::Gradient,
                            "Nasa" => WallpaperSource::Nasa,
                            "Web" => WallpaperSource::Web,
                            _ => WallpaperSource::Image,
                        };
                        if let Some(p) = self.engine.config.wallpaper.active_mut() {
                            if p.surfaces.is_empty() {
                                p.surfaces.push(Default::default());
                            }
                            p.surfaces[0].source = src;
                        }
                        self.save_config();
                        self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
                        self.engine.raise_state_changed(&mut self.platform);
                    }
                }
                "setWallpaperFit" => {
                    if let Some(fit_s) = v.get("fit").and_then(|s| s.as_str()) {
                        let fit = match fit_s {
                            "Fit" => sector_core::WallpaperFit::Fit,
                            "Stretch" => sector_core::WallpaperFit::Stretch,
                            "Center" => sector_core::WallpaperFit::Center,
                            "Tile" => sector_core::WallpaperFit::Tile,
                            _ => sector_core::WallpaperFit::Fill,
                        };
                        if let Some(p) = self.engine.config.wallpaper.active_mut() {
                            if p.surfaces.is_empty() {
                                p.surfaces.push(Default::default());
                            }
                            p.surfaces[0].fit = fit;
                        }
                        self.save_config();
                        self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
                        self.engine.raise_state_changed(&mut self.platform);
                    }
                }
                "pickWallpaperFile" => {
                    let owner = self.main_window.as_ref().map(|w| w.hwnd()).unwrap_or(0);
                    if let Some(file) = ui::pick_image_file(owner) {
                        if let Some(p) = self.engine.config.wallpaper.active_mut() {
                            if p.surfaces.is_empty() {
                                p.surfaces.push(Default::default());
                            }
                            p.surfaces[0].source = WallpaperSource::Image;
                            p.surfaces[0].files = vec![file];
                        }
                        self.save_config();
                        self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
                        self.engine.raise_state_changed(&mut self.platform);
                    }
                }
                "setWallpaperPerZone" => {
                    let on = v.get("enabled").and_then(|b| b.as_bool()).unwrap_or(false);
                    if let Some(p) = self.engine.config.wallpaper.active_mut() {
                        if p.surfaces.is_empty() {
                            p.surfaces.push(Default::default());
                        }
                        p.surfaces[0].per_zone = on;
                    }
                    self.save_config();
                    self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
                    self.engine.raise_state_changed(&mut self.platform);
                }
                "setWallpaperDarken" => {
                    let val = v.get("value").and_then(|n| n.as_i64()).unwrap_or(0).clamp(0, 100) as i32;
                    if let Some(p) = self.engine.config.wallpaper.active_mut() {
                        if p.surfaces.is_empty() {
                            p.surfaces.push(Default::default());
                        }
                        p.surfaces[0].adjust.darken = val;
                    }
                    self.save_config();
                    self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
                    self.engine.raise_state_changed(&mut self.platform);
                }
                "setMaximizeMode" => {
                    let mode = match v.get("mode").and_then(|s| s.as_str()) {
                        Some("Native") => MaximizeMode::Native,
                        Some("Off") => MaximizeMode::Off,
                        _ => MaximizeMode::Button,
                    };
                    AppCommands::set_maximize_mode(
                        &mut self.engine,
                        &mut self.platform,
                        &mut self.host,
                        mode,
                    );
                }
                "setFullscreenInZone" => {
                    let on = v.get("enabled").and_then(|b| b.as_bool()).unwrap_or(true);
                    AppCommands::set_fullscreen_in_zone(
                        &mut self.engine,
                        &mut self.platform,
                        &mut self.host,
                        on,
                    );
                }
                "setGap" => {
                    let g = v.get("gap").and_then(|n| n.as_i64()).unwrap_or(0) as i32;
                    AppCommands::set_gap(&mut self.engine, &mut self.platform, &mut self.host, g);
                }
                "setLanguage" => {
                    if let Some(lang) = v.get("language").and_then(|s| s.as_str()) {
                        self.engine.config.language = lang.to_string();
                        l::init(Some(lang), &system_ui_language());
                        self.save_config();
                        self.host.request_restart = true;
                        self.host.request_exit = true;
                    }
                }
                "setAutoStart" => {
                    let on = v.get("enabled").and_then(|b| b.as_bool()).unwrap_or(false);
                    self.platform.set_auto_start(on);
                    self.engine.raise_state_changed(&mut self.platform);
                }
                "setStartMinimized" => {
                    let on = v.get("enabled").and_then(|b| b.as_bool()).unwrap_or(false);
                    AppCommands::set_start_minimized(
                        &mut self.engine,
                        &mut self.platform,
                        &mut self.host,
                        on,
                    );
                }
                "openConfig" => window_ops::open_with_shell(&self.host.config_path),
                "reloadConfig" => self.reload_config(),
                "openLogs" => window_ops::open_with_shell(&Log::directory()),
                "toggleAdminTask" => self.toggle_elevated_task(),
                "checkUpdates" => {
                    self.host.tray.balloon(
                        "Sector",
                        &l::t("Chercher une nouvelle version"),
                        BalloonIcon::Info,
                    );
                }
                "exit" => self.host.request_exit = true,
                _ => {}
            }
        }

        fn reload_config(&mut self) {
            let loaded = ConfigStore::load(Path::new(&self.host.config_path));
            if let Some(err) = loaded.error {
                self.host.tray.balloon(
                    &l::t("Configuration"),
                    &l::f("Configuration illisible, réglages en cours gardés : {0}", &[&err]),
                    BalloonIcon::Warning,
                );
                return;
            }
            self.engine.config = loaded.config;
            self.engine.apply_config_change(&mut self.platform);
            let problems = self.hotkeys.register_all(&mut self.platform, &self.engine.config);
            self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
            let mut all = loaded.warnings;
            all.extend(problems);
            self.host.tray.balloon(
                &l::t("Configuration rechargée"),
                &if all.is_empty() {
                    l::t("Aucun problème.")
                } else {
                    all.into_iter().take(4).collect::<Vec<_>>().join("\n")
                },
                BalloonIcon::Info,
            );
        }

        fn toggle_elevated_task(&mut self) {
            if window_ops::is_process_elevated() && autostart::is_elevated_task_installed() {
                autostart::remove_elevated_task();
                self.engine.raise_state_changed(&mut self.platform);
                return;
            }
            if !autostart::is_exe_protected() {
                let pf = std::env::var("ProgramFiles")
                    .unwrap_or_else(|_| r"C:\Program Files".to_string());
                let target = Path::new(&pf).join("Sector").to_string_lossy().into_owned();
                win32::show_message_box(
                    "Sector",
                    &l::f(
                        "Pour démarrer en administrateur, Sector doit être dans un dossier protégé. Sinon, n'importe quel programme pourrait prendre sa place et obtenir les droits d'administrateur.\n\nQuittez Sector, déplacez Sector.exe dans « {0} », relancez-le, puis recommencez. Vos réglages sont conservés.",
                        &[&target],
                    ),
                    MB_OK.0 | MB_ICONINFORMATION.0,
                );
                return;
            }
            if autostart::install_elevated_task() {
                self.host.tray.balloon(
                    "Sector",
                    &l::t("Tâche créée : Sector démarrera en administrateur à la prochaine session."),
                    BalloonIcon::Info,
                );
            }
            self.engine.raise_state_changed(&mut self.platform);
        }

        fn show_tray_menu(&mut self) {
            self.engine.refresh_monitors(&self.platform);
            let paused = self.engine.paused();
            let active = self
                .engine
                .monitor_states()
                .iter()
                .filter(|m| !m.layout.is_full() && !self.engine.is_suspended(m))
                .count();
            let header = if paused {
                l::t("Sector · en pause")
            } else if active > 1 {
                l::f("Sector · zones actives sur {0} écrans", &[&active])
            } else {
                l::f("Sector · zones actives sur {0} écran", &[&active])
            };
            let mut items = vec![
                MenuItem::Label(header),
                MenuItem::Action {
                    id: TRAY_CMD_PAUSE,
                    text: if paused {
                        l::t("Reprendre")
                    } else {
                        l::t("Mettre en pause")
                    },
                    checked: false,
                    enabled: true,
                },
                MenuItem::Separator,
            ];
            let layouts = self.engine.config.all_layouts();
            for (mi, ms) in self.engine.monitor_states().iter().enumerate() {
                let mut sub = Vec::new();
                for (li, lay) in layouts.iter().enumerate() {
                    sub.push(MenuItem::Action {
                        id: TRAY_CMD_MON_LAYOUT_BASE + (mi as u32) * 50 + (li as u32),
                        text: lay.name.clone(),
                        checked: ms.layout.id == lay.id,
                        enabled: true,
                    });
                }
                sub.push(MenuItem::Separator);
                sub.push(MenuItem::Action {
                    id: TRAY_CMD_MON_TOGGLE_BASE + mi as u32,
                    text: l::t("Écran entier temporaire (zones suspendues)"),
                    checked: self.engine.is_suspended(ms),
                    enabled: !ms.layout.is_full(),
                });
                sub.push(MenuItem::Action {
                    id: TRAY_CMD_MON_EDIT_BASE + mi as u32,
                    text: l::t("Créer / modifier une disposition…"),
                    checked: false,
                    enabled: true,
                });
                sub.push(MenuItem::Action {
                    id: TRAY_CMD_MON_FLASH_BASE + mi as u32,
                    text: l::t("Montrer les zones"),
                    checked: false,
                    enabled: true,
                });
                items.push(MenuItem::Submenu {
                    text: ms.label(),
                    items: sub,
                });
            }
            items.push(MenuItem::Action {
                id: TRAY_CMD_SHOW_ALL,
                text: l::t("Afficher les zones"),
                checked: false,
                enabled: true,
            });
            if !self.engine.config.snapshots.is_empty() {
                let mut snap_sub = Vec::new();
                for (si, s) in self.engine.config.snapshots.iter().enumerate() {
                    snap_sub.push(MenuItem::Action {
                        id: TRAY_CMD_SNAP_RESTORE_BASE + si as u32,
                        text: l::f("{0} ({1} fenêtres)", &[&s.name, &s.entries.len()]),
                        checked: false,
                        enabled: true,
                    });
                }
                items.push(MenuItem::Submenu {
                    text: l::t("Espaces de travail"),
                    items: snap_sub,
                });
            }
            if self.engine.config.wallpaper.enabled {
                let mut wp_sub = vec![
                    MenuItem::Action {
                        id: TRAY_CMD_WP_NEXT,
                        text: l::t("Image suivante"),
                        checked: false,
                        enabled: true,
                    },
                    MenuItem::Action {
                        id: TRAY_CMD_WP_PREV,
                        text: l::t("Image précédente"),
                        checked: false,
                        enabled: true,
                    },
                    MenuItem::Action {
                        id: TRAY_CMD_WP_PAUSE,
                        text: if self.wallpaper.paused() {
                            l::t("Reprendre le diaporama")
                        } else {
                            l::t("Mettre le diaporama en pause")
                        },
                        checked: false,
                        enabled: true,
                    },
                    MenuItem::Separator,
                ];
                for (pi, p) in self.engine.config.wallpaper.profiles.iter().enumerate() {
                    wp_sub.push(MenuItem::Action {
                        id: TRAY_CMD_WP_PROF_BASE + pi as u32,
                        text: p.name.clone(),
                        checked: self.engine.config.wallpaper.active_profile == p.name,
                        enabled: true,
                    });
                }
                wp_sub.push(MenuItem::Action {
                    id: TRAY_CMD_WP_OPEN,
                    text: l::t("Régler le fond d'écran…"),
                    checked: false,
                    enabled: true,
                });
                items.push(MenuItem::Submenu {
                    text: l::t("Fond d'écran"),
                    items: wp_sub,
                });
            }
            items.push(MenuItem::Separator);
            items.push(MenuItem::Submenu {
                text: l::t("Bouton Agrandir"),
                items: vec![
                    MenuItem::Action {
                        id: TRAY_CMD_MAX_BUTTON,
                        text: l::t("Agrandir = écran entier ; bouton « Agrandir dans la zone » ajouté à côté"),
                        checked: self.engine.config.maximize_mode == MaximizeMode::Button,
                        enabled: true,
                    },
                    MenuItem::Action {
                        id: TRAY_CMD_MAX_NATIVE,
                        text: l::t("Agrandir = dans la zone (sans bouton supplémentaire)"),
                        checked: self.engine.config.maximize_mode == MaximizeMode::Native,
                        enabled: true,
                    },
                    MenuItem::Action {
                        id: TRAY_CMD_MAX_OFF,
                        text: l::t("Agrandir = écran entier (sans bouton supplémentaire)"),
                        checked: self.engine.config.maximize_mode == MaximizeMode::Off,
                        enabled: true,
                    },
                ],
            });
            let mut gap_items = Vec::new();
            for g in [0, 4, 8, 12, 16, 24] {
                gap_items.push(MenuItem::Action {
                    id: TRAY_CMD_GAP_BASE + g as u32,
                    text: format!("{g} px"),
                    checked: self.engine.config.gap == g,
                    enabled: true,
                });
            }
            items.push(MenuItem::Submenu {
                text: l::t("Options"),
                items: vec![
                    MenuItem::Action {
                        id: TRAY_CMD_FULLSCREEN,
                        text: l::t("Plein écran (F11, vidéo) dans la zone"),
                        checked: self.engine.config.fullscreen_in_zone,
                        enabled: true,
                    },
                    MenuItem::Submenu {
                        text: l::t("Marge entre zones"),
                        items: gap_items,
                    },
                    MenuItem::Separator,
                    MenuItem::Action {
                        id: TRAY_CMD_AUTOSTART,
                        text: l::t("Démarrer avec Windows"),
                        checked: self.platform.auto_start(),
                        enabled: true,
                    },
                    MenuItem::Action {
                        id: TRAY_CMD_MINIMIZED,
                        text: l::t("Démarrer réduit dans la zone de notification"),
                        checked: self.engine.config.start_minimized,
                        enabled: true,
                    },
                    MenuItem::Action {
                        id: TRAY_CMD_ELEVATED,
                        text: if window_ops::is_process_elevated() {
                            l::t("Lancé en administrateur ✓ (gère aussi les fenêtres admin)")
                        } else {
                            l::t("Démarrer en administrateur (gérer les fenêtres admin)…")
                        },
                        checked: false,
                        enabled: true,
                    },
                    MenuItem::Separator,
                    MenuItem::Action {
                        id: TRAY_CMD_OPEN_CONFIG,
                        text: l::t("Ouvrir config.json"),
                        checked: false,
                        enabled: true,
                    },
                    MenuItem::Action {
                        id: TRAY_CMD_RELOAD,
                        text: l::t("Recharger la configuration"),
                        checked: false,
                        enabled: true,
                    },
                    MenuItem::Action {
                        id: TRAY_CMD_OPEN_LOGS,
                        text: l::t("Ouvrir les journaux"),
                        checked: false,
                        enabled: true,
                    },
                    MenuItem::Action {
                        id: TRAY_CMD_HELP,
                        text: l::t("Aide — raccourcis"),
                        checked: false,
                        enabled: true,
                    },
                ],
            });
            items.push(MenuItem::Separator);
            items.push(MenuItem::Action {
                id: TRAY_CMD_OPEN,
                text: l::t("Ouvrir Sector"),
                checked: false,
                enabled: true,
            });
            items.push(MenuItem::Action {
                id: TRAY_CMD_EXIT,
                text: l::t("Quitter"),
                checked: false,
                enabled: true,
            });

            if let Some(cmd) = self.host.tray.show_menu(&items) {
                self.dispatch_tray_cmd(cmd, &layouts);
            }
        }

        fn dispatch_tray_cmd(&mut self, cmd: u32, layouts: &[LayoutDefinition]) {
            match cmd {
                TRAY_CMD_PAUSE => {
                    let next = !self.engine.paused();
                    AppCommands::set_paused(&mut self.engine, &mut self.platform, next);
                }
                TRAY_CMD_SHOW_ALL => {
                    self.engine.on_hotkey(&mut self.platform, HotkeyAction::ShowZones);
                }
                TRAY_CMD_OPEN => self.open_main_window(None),
                TRAY_CMD_EXIT => self.host.request_exit = true,
                TRAY_CMD_FULLSCREEN => {
                    let next = !self.engine.config.fullscreen_in_zone;
                    AppCommands::set_fullscreen_in_zone(
                        &mut self.engine,
                        &mut self.platform,
                        &mut self.host,
                        next,
                    );
                }
                TRAY_CMD_AUTOSTART => {
                    let next = !self.platform.auto_start();
                    self.platform.set_auto_start(next);
                    self.engine.raise_state_changed(&mut self.platform);
                }
                TRAY_CMD_MINIMIZED => {
                    let next = !self.engine.config.start_minimized;
                    AppCommands::set_start_minimized(
                        &mut self.engine,
                        &mut self.platform,
                        &mut self.host,
                        next,
                    );
                }
                TRAY_CMD_ELEVATED => self.toggle_elevated_task(),
                TRAY_CMD_OPEN_CONFIG => window_ops::open_with_shell(&self.host.config_path),
                TRAY_CMD_RELOAD => self.reload_config(),
                TRAY_CMD_OPEN_LOGS => window_ops::open_with_shell(&Log::directory()),
                TRAY_CMD_HELP => {
                    let txt = AppCommands::help_text(&self.engine, &self.hotkeys, &self.platform);
                    win32::show_message_box(
                        &l::t("Sector — raccourcis"),
                        &txt,
                        MB_OK.0 | MB_ICONINFORMATION.0,
                    );
                }
                TRAY_CMD_WP_NEXT => self.wallpaper.step(1, &mut self.engine, &mut self.platform),
                TRAY_CMD_WP_PREV => self.wallpaper.step(-1, &mut self.engine, &mut self.platform),
                TRAY_CMD_WP_PAUSE => {
                    let p = !self.wallpaper.paused();
                    self.wallpaper.set_paused(p, &mut self.engine, &mut self.platform);
                }
                TRAY_CMD_WP_OPEN => self.open_main_window(Some("wallpaper")),
                TRAY_CMD_MAX_BUTTON => AppCommands::set_maximize_mode(
                    &mut self.engine,
                    &mut self.platform,
                    &mut self.host,
                    MaximizeMode::Button,
                ),
                TRAY_CMD_MAX_NATIVE => AppCommands::set_maximize_mode(
                    &mut self.engine,
                    &mut self.platform,
                    &mut self.host,
                    MaximizeMode::Native,
                ),
                TRAY_CMD_MAX_OFF => AppCommands::set_maximize_mode(
                    &mut self.engine,
                    &mut self.platform,
                    &mut self.host,
                    MaximizeMode::Off,
                ),
                c if (TRAY_CMD_GAP_BASE..TRAY_CMD_GAP_BASE + 50).contains(&c) => {
                    let g = (c - TRAY_CMD_GAP_BASE) as i32;
                    AppCommands::set_gap(&mut self.engine, &mut self.platform, &mut self.host, g);
                }
                c if (TRAY_CMD_MON_LAYOUT_BASE..TRAY_CMD_MON_TOGGLE_BASE).contains(&c) => {
                    let off = c - TRAY_CMD_MON_LAYOUT_BASE;
                    let mi = (off / 50) as usize;
                    let li = (off % 50) as usize;
                    if let (Some(ms), Some(lay)) = (
                        self.engine.monitor_states().get(mi).cloned(),
                        layouts.get(li),
                    ) {
                        self.engine.set_layout(&mut self.platform, &ms, &lay.id);
                        self.save_config();
                    }
                }
                c if (TRAY_CMD_MON_TOGGLE_BASE..TRAY_CMD_MON_EDIT_BASE).contains(&c) => {
                    let mi = (c - TRAY_CMD_MON_TOGGLE_BASE) as usize;
                    if let Some(ms) = self.engine.monitor_states().get(mi).cloned() {
                        self.engine.toggle_zones(&mut self.platform, Some(&ms));
                    }
                }
                c if (TRAY_CMD_MON_EDIT_BASE..TRAY_CMD_MON_FLASH_BASE).contains(&c) => {
                    let mi = (c - TRAY_CMD_MON_EDIT_BASE) as usize;
                    if let Some(ms) = self.engine.monitor_states().get(mi).cloned() {
                        self.open_editor_for(ms.id(), None);
                    }
                }
                c if (TRAY_CMD_MON_FLASH_BASE..TRAY_CMD_SNAP_RESTORE_BASE).contains(&c) => {
                    let mi = (c - TRAY_CMD_MON_FLASH_BASE) as usize;
                    if let Some(ms) = self.engine.monitor_states().get(mi).cloned() {
                        self.engine.flash_monitor(&mut self.platform, &ms);
                    }
                }
                c if (TRAY_CMD_SNAP_RESTORE_BASE..TRAY_CMD_WP_PROF_BASE).contains(&c) => {
                    let si = (c - TRAY_CMD_SNAP_RESTORE_BASE) as usize;
                    if let Some(s) = self.engine.config.snapshots.get(si).cloned() {
                        self.engine.restore_snapshot(&mut self.platform, &s);
                    }
                }
                c if c >= TRAY_CMD_WP_PROF_BASE => {
                    let pi = (c - TRAY_CMD_WP_PROF_BASE) as usize;
                    if let Some(p) = self.engine.config.wallpaper.profiles.get(pi).cloned() {
                        self.engine.config.wallpaper.active_profile = p.name;
                        self.save_config();
                        self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
                        self.engine.raise_state_changed(&mut self.platform);
                    }
                }
                _ => {}
            }
        }

        fn process_pending_events(&mut self) {
            for (we, hwnd) in platform_win::drain_window_events() {
                self.engine.on_window_event(&mut self.platform, we, hwnd);
            }
            for ce in self.platform.caption.drain_events() {
                match ce {
                    CaptionUiEvent::Clicked(hwnd) => {
                        self.engine.on_caption_clicked(&mut self.platform, hwnd);
                    }
                    CaptionUiEvent::HideRequested(proc) => {
                        self.engine.on_caption_hide_requested(&mut self.platform, &proc);
                    }
                    CaptionUiEvent::MenuClosed => {
                        self.engine.on_conditions_changed(&mut self.platform);
                    }
                }
            }
            if let Some((w, h)) = ui::take_resize()
                && let Some(win) = &self.main_window
            {
                win.apply_resize(w, h);
            }
            if ui::take_close_requested() {
                self.main_window = None;
            }
            let ipc_msgs = ui::drain_ipc();
            for m in ipc_msgs {
                self.handle_ui_ipc(&m);
            }
            self.poll_online_fetch();
            self.drain_engine_events();
        }

        fn on_msg_event(&mut self, ev: MsgEvent) {
            match ev {
                MsgEvent::Exit => self.host.request_exit = true,
                MsgEvent::Editor => self.open_editor_at_cursor(),
                MsgEvent::Open => {
                    self.host.pending_open_page = Some("home".to_string());
                }
                MsgEvent::CaptionTarget(hwnd) => {
                    if Log::verbose() {
                        self.engine.set_caption_test_target(&mut self.platform, hwnd);
                    }
                }
                MsgEvent::Hotkey(id) => {
                    match self.hotkeys.resolve(id) {
                        HotkeyResolution::Action(a) => {
                            self.engine.on_hotkey(&mut self.platform, a);
                        }
                        HotkeyResolution::Snapshot(name) => {
                            if !self.engine.paused()
                                && let Some(s) = self
                                    .engine
                                    .config
                                    .snapshots
                                    .iter()
                                    .find(|s| s.name == name)
                                    .cloned()
                            {
                                self.engine.restore_snapshot(&mut self.platform, &s);
                            }
                        }
                        HotkeyResolution::Wallpaper(profile) => {
                            if profile.is_empty() {
                                self.wallpaper.step(1, &mut self.engine, &mut self.platform);
                            } else {
                                self.engine.config.wallpaper.active_profile = profile;
                                self.save_config();
                                self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
                            }
                        }
                        HotkeyResolution::SwapDir(d) => {
                            self.engine.on_swap_arrow(&mut self.platform, Some(d));
                        }
                        HotkeyResolution::SwapCancel => {
                            self.engine.on_swap_arrow(&mut self.platform, None);
                        }
                        HotkeyResolution::None => {}
                    }
                }
                MsgEvent::DisplayChanged => {
                    self.engine.on_display_changed(&mut self.platform);
                    self.wallpaper.on_state_changed(&mut self.engine, &mut self.platform);
                }
                MsgEvent::BackgroundChanged => {
                    self.wallpaper.on_background_changed(&mut self.engine, &mut self.platform);
                }
                MsgEvent::ConditionsChanged { locked } => {
                    if let Some(l) = locked {
                        self.platform.session_locked = l;
                    }
                    self.engine.on_conditions_changed(&mut self.platform);
                    self.wallpaper.on_conditions_changed(&mut self.engine, &mut self.platform);
                }
                MsgEvent::Timer(id) => match id {
                    MSG_TRAY_CLICK_TIMER => {
                        unsafe {
                            let _ = windows::Win32::UI::WindowsAndMessaging::KillTimer(
                                Some(win32::hwnd(self.msg_hwnd)),
                                MSG_TRAY_CLICK_TIMER,
                            );
                        }
                        if self.pending_tray_click {
                            self.pending_tray_click = false;
                            self.engine.on_hotkey(&mut self.platform, HotkeyAction::ShowZones);
                        }
                    }
                    MSG_UI_REFRESH_TIMER => {
                        unsafe {
                            let _ = windows::Win32::UI::WindowsAndMessaging::KillTimer(
                                Some(win32::hwnd(self.msg_hwnd)),
                                MSG_UI_REFRESH_TIMER,
                            );
                        }
                        self.push_ui_state();
                    }
                    MSG_UPDATE_CHECK_TIMER => {
                        unsafe {
                            let _ = windows::Win32::UI::WindowsAndMessaging::KillTimer(
                                Some(win32::hwnd(self.msg_hwnd)),
                                MSG_UPDATE_CHECK_TIMER,
                            );
                        }
                        if autostart::check_elevated_task() {
                            let pf = std::env::var("ProgramFiles")
                                .unwrap_or_else(|_| r"C:\Program Files".to_string());
                            let target = Path::new(&pf).join("Sector").to_string_lossy().into_owned();
                            self.host.tray.balloon(
                                &l::t("Démarrage en administrateur"),
                                &l::f(
                                    "Sector.exe est dans un dossier que tout programme peut modifier. Par sécurité, déplacez-le dans « {0} », puis activez de nouveau ce démarrage.",
                                    &[&target],
                                ),
                                BalloonIcon::Warning,
                            );
                        }
                    }
                    other => {
                        if let Some(tid) = platform_win::id_to_timer(other) {
                            self.engine.on_timer(tid, &mut self.platform);
                            self.wallpaper.on_timer(tid, &mut self.engine, &mut self.platform);
                        }
                    }
                },
                MsgEvent::Tray { lparam } => match lparam {
                    WM_LBUTTONUP => {
                        self.pending_tray_click = true;
                        let dbl = unsafe {
                            windows::Win32::UI::Input::KeyboardAndMouse::GetDoubleClickTime()
                        };
                        unsafe {
                            let _ = windows::Win32::UI::WindowsAndMessaging::SetTimer(
                                Some(win32::hwnd(self.msg_hwnd)),
                                MSG_TRAY_CLICK_TIMER,
                                dbl.max(200),
                                None,
                            );
                        }
                    }
                    WM_LBUTTONDBLCLK => {
                        self.pending_tray_click = false;
                        unsafe {
                            let _ = windows::Win32::UI::WindowsAndMessaging::KillTimer(
                                Some(win32::hwnd(self.msg_hwnd)),
                                MSG_TRAY_CLICK_TIMER,
                            );
                        }
                        self.open_main_window(None);
                    }
                    WM_RBUTTONUP => self.show_tray_menu(),
                    _ => {}
                },
                MsgEvent::CaptionUnder { request } => {
                    self.platform.caption.on_under_ready(request);
                }
                MsgEvent::WallpaperDone => {
                    self.online_in_flight = None;
                    let item = self.online_result.lock().ok().and_then(|mut g| g.take());
                    if let Some((key, res)) = item {
                        self.wallpaper.apply_online_result(
                            &key,
                            res,
                            &mut self.engine,
                            &mut self.platform,
                        );
                    }
                }
                MsgEvent::UpdateCheckDone | MsgEvent::UiCommand | MsgEvent::WinEvent => {}
            }
            self.process_pending_events();
        }

        fn shutdown_loop(&mut self) {
            self.engine.set_paused(true, &mut self.platform);
            self.engine.release_windows(&mut self.platform);
            self.main_window = None;
            unsafe {
                PostQuitMessage(0);
            }
        }
    }

    pub fn run() -> i32 {
        // Active la protection contre les jonctions non fiables avant tout accès disque.
        let guarded = !window_ops::is_process_elevated() || window_ops::refuse_untrusted_junctions();

        let args: Vec<String> = std::env::args().collect();
        let mut config_path: Option<String> = None;
        let mut log_dir: Option<String> = None;
        let mut test_win: Option<String> = None;
        let mut apply_to: Option<String> = None;
        let mut verbose = false;
        let mut no_activate = false;
        let mut exit = false;
        let mut editor = false;
        let mut ui_flag = false;
        let mut startup = false;
        let mut updated: Option<bool> = None;
        let mut wait_for: u32 = 0;

        let mut i = 1;
        while i < args.len() {
            match args[i].to_lowercase().as_str() {
                "--config" if i + 1 < args.len() => {
                    i += 1;
                    config_path = Some(args[i].clone());
                }
                "--log-dir" if i + 1 < args.len() => {
                    i += 1;
                    log_dir = Some(args[i].clone());
                }
                "--verbose" => verbose = true,
                "--exit" => exit = true,
                "--editor" => editor = true,
                "--ui" => ui_flag = true,
                "--startup" => startup = true,
                "--test-window" if i + 1 < args.len() => {
                    i += 1;
                    test_win = Some(args[i].clone());
                }
                "--apply-update" if i + 1 < args.len() => {
                    i += 1;
                    apply_to = Some(args[i].clone());
                }
                "--wait" if i + 1 < args.len() => {
                    i += 1;
                    wait_for = args[i].parse().unwrap_or(0);
                }
                "--updated" => updated = Some(true),
                "--update-failed" => updated = Some(false),
                "--install-admin-task" => return autostart::register_as_admin(),
                "--no-activate" => no_activate = true,
                "--version" => {
                    println!("Sector {}", updater::current_version());
                    return 0;
                }
                _ => {}
            }
            i += 1;
        }

        if exit {
            return if message_window::post_exit() { 0 } else { 1 };
        }
        if let Some(title) = test_win {
            return test_window::run(&title, no_activate);
        }

        let custom_config = config_path.is_some();
        let mut relaunch = Vec::new();
        if let Some(cp) = &config_path {
            relaunch.push("--config".to_string());
            relaunch.push(full_path_str(cp));
        }
        if let Some(ld) = &log_dir {
            relaunch.push("--log-dir".to_string());
            relaunch.push(full_path_str(ld));
        }

        let appdata = env_path("APPDATA", ".");
        let localappdata = env_path("LOCALAPPDATA", ".");
        let legacy_config_path = if custom_config {
            None
        } else {
            Some(appdata.join("SplitScreen").join("config.json").to_string_lossy().into_owned())
        };
        let config_path = config_path.unwrap_or_else(|| {
            appdata.join("Sector").join("config.json").to_string_lossy().into_owned()
        });
        let log_dir = log_dir.unwrap_or_else(|| {
            localappdata.join("Sector").join("logs").to_string_lossy().into_owned()
        });

        if let Some(target) = apply_to {
            Log::init(&log_dir);
            return updater::apply(&target, wait_for, &relaunch);
        }

        let lang_hint = if Path::new(&config_path).exists() || legacy_config_path.is_none() {
            config_path.as_str()
        } else {
            legacy_config_path.as_deref().unwrap_or(config_path.as_str())
        };
        l::init(
            ConfigStore::peek_language(Path::new(lang_hint)).as_deref(),
            &system_ui_language(),
        );

        // Instance unique via mutex nommé Local\Sector.Instance.
        let mutex_name = win32::wide(r"Local\Sector.Instance");
        // SAFETY: CreateMutexW crée ou ouvre le mutex d'instance unique.
        let mutex = unsafe { CreateMutexW(None, true, win32::pcwstr(&mutex_name)) }.ok();
        let already_exists =
            unsafe { windows::Win32::Foundation::GetLastError() } == ERROR_ALREADY_EXISTS;
        if already_exists {
            if let Some(m) = mutex {
                win32::close_handle(m);
            }
            if editor {
                return if message_window::post_editor() { 0 } else { 1 };
            }
            if startup {
                return 0;
            }
            if custom_config && !ui_flag {
                return 2;
            }
            match message_window::post_open() {
                OpenResult::Opened => return 0,
                OpenResult::Blocked => {
                    win32::show_message_box(
                        "Sector",
                        &l::t("Sector est déjà lancé en administrateur : Windows l'empêche de répondre à ce lancement.\nDouble-cliquez sur son icône dans la zone de notification pour ouvrir sa fenêtre."),
                        MB_OK.0 | MB_ICONINFORMATION.0,
                    );
                    return 2;
                }
                OpenResult::NotRunning => {
                    win32::show_message_box(
                        "Sector",
                        &l::t("Sector est déjà lancé (icône dans la zone de notification)."),
                        MB_OK.0 | MB_ICONINFORMATION.0,
                    );
                    return 2;
                }
            }
        }

        // Vérifie les jonctions non fiables AVANT de créer sector.log.
        let legacy_to_check = legacy_config_path
            .as_deref()
            .filter(|p| Path::new(p).exists());
        let log_file = Path::new(&log_dir).join("sector.log");
        let refused = if window_ops::is_behind_untrusted_junction(Path::new(&config_path)) {
            Some(config_path.as_str())
        } else if let Some(lp) = legacy_to_check
            && window_ops::is_behind_untrusted_junction(Path::new(lp))
        {
            Some(lp)
        } else if window_ops::is_behind_untrusted_junction(&log_file) {
            Some(log_dir.as_str())
        } else {
            None
        };
        if let Some(path) = refused {
            win32::show_message_box(
                "Sector",
                &l::f(
                    "Sector est lancé en administrateur, mais ce chemin passe par une redirection de dossier créée sans droits d'administrateur :\n{0}\n\nPar sécurité, Sector ne la suit pas et s'arrête. Lancez-le sans droits d'administrateur, ou recréez la redirection depuis un terminal administrateur.",
                    &[&path],
                ),
                MB_OK.0 | MB_ICONWARNING.0,
            );
            if let Some(m) = mutex {
                win32::close_handle(m);
            }
            return 3;
        }

        let migrated_legacy = legacy_config_path
            .as_deref()
            .is_some_and(|lp| ConfigStore::migrate_legacy_config(Path::new(&config_path), Path::new(lp)));

        Log::init(&log_dir);
        Log::set_verbose(verbose);
        Log::info(&format!(
            "Démarrage Sector {} (admin={}, config={})",
            updater::current_version(),
            bool_dotnet(window_ops::is_process_elevated()),
            config_path
        ));
        if migrated_legacy
            && let Some(lp) = legacy_config_path.as_deref()
        {
            Log::info(&format!(
                "Réglages migrés depuis l'ancien dossier SplitScreen ({lp})."
            ));
        }
        if !guarded {
            Log::warn("Cette version de Windows ne permet pas de refuser les redirections de dossier.");
        }

        let msg_win = match MessageWindow::new() {
            Ok(w) => w,
            Err(e) => {
                Log::error(&e);
                if let Some(m) = mutex {
                    win32::close_handle(m);
                }
                return 1;
            }
        };
        let msg_hwnd = msg_win.handle();
        let first_run = !Path::new(&config_path).exists();
        let loaded = ConfigStore::load(Path::new(&config_path));
        for w in &loaded.warnings {
            Log::warn(&format!("Configuration : {w}"));
        }

        let mut platform = WindowsPlatform::new(msg_hwnd);
        let mut engine = ZoneEngine::new(loaded.config, &platform);
        let mut hotkeys = HotkeyManager::new();
        let tray = TrayIcon::new(msg_hwnd);
        let host = HostState {
            config_path: config_path.clone(),
            tray,
            pending_open_page: None,
            pending_editor: None,
            request_exit: false,
            request_restart: false,
            ui_refresh_armed: false,
        };

        if loaded.migrated {
            let _ = ConfigStore::save(Path::new(&config_path), &engine.config);
        }

        engine.start(&mut platform);

        let cfg_full = full_path_str(&config_path);
        let log_full = full_path_str(&log_dir);
        let cfg_dir = Path::new(&cfg_full)
            .parent()
            .unwrap_or_else(|| Path::new("."));
        let log_parent = Path::new(&log_full)
            .parent()
            .unwrap_or_else(|| Path::new("."));
        let mut wallpaper = WallpaperService::new(
            &engine,
            cfg_dir.join("wallpaper-state.json"),
            log_parent.join("wallpaper"),
        );
        if let Some(profile) = std::env::var_os("USERPROFILE") {
            wallpaper.pictures_dir = PathBuf::from(profile)
                .join("Pictures")
                .to_string_lossy()
                .into_owned();
        }
        wallpaper.on_state_changed(&mut engine, &mut platform);

        let problems = hotkeys.register_all(&mut platform, &engine.config);
        if !problems.is_empty() {
            let body = problems.into_iter().take(4).collect::<Vec<_>>().join("\n");
            host.tray.balloon(&l::t("Raccourcis"), &body, BalloonIcon::Warning);
        } else if first_run {
            host.tray.balloon(
                &l::t("Sector est actif"),
                &l::f(
                    "{0}+Espace : voir les zones · +PgSuiv : changer de disposition · clic droit sur l'icône : menu.",
                    &[&DefaultHotkeys::MOD],
                ),
                BalloonIcon::Info,
            );
        }
        if !loaded.warnings.is_empty() {
            let body = loaded.warnings.iter().take(3).cloned().collect::<Vec<_>>().join("\n");
            host.tray.balloon(&l::t("Configuration"), &body, BalloonIcon::Warning);
        }
        autostart::refresh();

        let state = Rc::new(RefCell::new(AppState {
            msg_hwnd,
            engine,
            platform,
            hotkeys,
            wallpaper,
            host,
            main_window: None,
            pending_tray_click: false,
            after_update_ok: updated,
            online_in_flight: None,
            online_result: Arc::new(Mutex::new(None)),
        }));

        {
            let mut st = state.borrow_mut();
            if editor {
                st.open_editor_at_cursor();
            }
            if Startup::opens_window(ui_flag, startup, custom_config, editor, st.engine.config.start_minimized) {
                st.open_main_window(None);
            }
            if let Some(ok) = st.after_update_ok.take() {
                if ok {
                    st.host.tray.balloon(
                        "Sector",
                        &l::f("Sector {0} est installé.", &[&updater::current_version()]),
                        BalloonIcon::Info,
                    );
                    updater::started();
                } else {
                    st.host.tray.balloon(
                        "Sector",
                        &l::t("La nouvelle version n'a pas pu être installée. L'ancienne est toujours en place."),
                        BalloonIcon::Warning,
                    );
                }
                updater::clean_up();
            }
            st.drain_engine_events();
        }

        // Vérification différée (tâche admin obsolète) après 20 s.
        msg_win.set_timer(MSG_UPDATE_CHECK_TIMER, 20_000);

        let st_cb = state.clone();
        msg_win.set_handler(move |ev| {
            st_cb.borrow_mut().on_msg_event(ev);
        });

        // Boucle de messages Win32 principale.
        // SAFETY: Boucle standard GetMessageW/TranslateMessage/DispatchMessageW.
        unsafe {
            let mut msg = MSG::default();
            while GetMessageW(&mut msg, None, 0, 0).as_bool() {
                let _ = TranslateMessage(&msg);
                DispatchMessageW(&msg);
                if let Ok(mut st) = state.try_borrow_mut() {
                    st.process_pending_events();
                }
            }
        }

        msg_win.clear_handler();
        let restart = state.borrow().host.request_restart;
        Log::info("Arrêt.");
        drop(state);
        drop(msg_win);
        if let Some(m) = mutex {
            win32::close_handle(m);
        }
        if restart
            && let Ok(exe) = std::env::current_exe()
        {
            let _ = std::process::Command::new(exe)
                .args(&relaunch)
                .arg("--ui")
                .spawn();
        }
        0
    }
}

#[cfg(target_os = "linux")]
mod linux;

#[cfg(windows)]
fn main() {
    std::process::exit(app::run());
}

#[cfg(target_os = "linux")]
fn main() {
    std::process::exit(linux::run());
}

#[cfg(not(any(windows, target_os = "linux")))]
fn main() {
    eprintln!("Plateforme non prise en charge.");
    std::process::exit(1);
}
