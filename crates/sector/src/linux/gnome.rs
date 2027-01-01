use crate::linux::DrainedEvents;
use crate::linux::autostart;
use crate::linux::script_platform::{impl_common_platform_log, DesktopState, ScriptState};
use crate::linux::x11::keysym_from_vk;
use sector_core::{Hotkey, KeyModifiers, RectI, Thickness, WindowFacts};
use sector_engine::{
    Log, MonitorInfo, MonitorState, MoveResult, Platform, PlatformFeatures, TimerId,
};
use std::collections::HashMap;
use std::fs;
use std::path::PathBuf;
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};
use zbus::blocking::Connection;
use zbus::interface;

const EXT_JS: &str = include_str!("../../../../src/Sector.Desktop/Gnome/extension.js");
const EXT_META: &str = include_str!("../../../../src/Sector.Desktop/Gnome/metadata.json");
const UUID: &str = "sector@gulolab.fr";
const SHELL_SERVICE: &str = "org.gnome.Shell";
const BUS_NAME: &str = "fr.gulolab.Sector";
const OBJ_PATH: &str = "/fr/gulolab/Sector";

struct SharedGnome {
    peer: String,
    state: ScriptState,
    left: bool,
    ready: bool,
    reloaded: bool,
}

struct GnomeEndpoint {
    shared: Arc<(Mutex<SharedGnome>, Condvar)>,
}

#[interface(name = "fr.gulolab.Sector")]
impl GnomeEndpoint {
    fn state(&self, #[zbus(header)] hdr: zbus::message::Header<'_>, json: String) {
        let sender = hdr.sender().map(|s| s.as_str()).unwrap_or("");
        let (lock, cvar) = &*self.shared;
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        if !g.peer.is_empty() && sender != g.peer {
            return;
        }
        if let Ok(ds) = serde_json::from_str::<DesktopState>(&json) {
            if ds.bye {
                g.left = true;
                cvar.notify_all();
                return;
            }
            let is_reload = ds.all && g.ready;
            g.state.apply(ds);
            if is_reload {
                g.reloaded = true;
            }
            g.ready = true;
            cvar.notify_all();
        }
    }
}

pub struct GnomePlatform {
    conn: Connection,
    peer: String,
    shared: Arc<(Mutex<SharedGnome>, Condvar)>,
    hotkeys: HashMap<i32, Hotkey>,
}

impl GnomePlatform {
    fn ext_folder() -> PathBuf {
        let data = std::env::var_os("XDG_DATA_HOME")
            .filter(|s| !s.is_empty())
            .map(PathBuf::from)
            .unwrap_or_else(|| {
                let home = std::env::var_os("HOME").unwrap_or_default();
                PathBuf::from(home).join(".local").join("share")
            });
        data.join("gnome-shell").join("extensions").join(UUID)
    }

    fn install_extension() -> Result<(), String> {
        let dir = Self::ext_folder();
        fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
        fs::write(dir.join("extension.js"), EXT_JS).map_err(|e| e.to_string())?;
        fs::write(dir.join("metadata.json"), EXT_META).map_err(|e| e.to_string())?;
        Ok(())
    }

    fn running_version(conn: &Connection, peer: &str) -> Option<String> {
        conn.call_method(Some(peer), OBJ_PATH, Some(BUS_NAME), "Hello", &())
            .ok()?
            .body()
            .deserialize()
            .ok()
    }

    pub fn connect() -> Result<Self, String> {
        let conn = Connection::session().map_err(|e| format!("GNOME D-Bus : {e}"))?;
        let peer: String = conn
            .call_method(
                Some("org.freedesktop.DBus"),
                "/org/freedesktop/DBus",
                Some("org.freedesktop.DBus"),
                "GetNameOwner",
                &(SHELL_SERVICE,),
            )
            .map_err(|e| format!("GNOME Shell absent : {e}"))?
            .body()
            .deserialize()
            .map_err(|e| format!("GNOME owner : {e}"))?;

        let expected: String = serde_json::from_str::<serde_json::Value>(EXT_META)
            .ok()
            .and_then(|v| v.get("version-name").and_then(|x| x.as_str()).map(|s| s.to_string()))
            .unwrap_or_default();

        if Self::running_version(&conn, &peer).as_deref() != Some(expected.as_str()) {
            let _ = Self::install_extension();
            let _ = conn.call_method(
                Some(peer.as_str()),
                "/org/gnome/Shell",
                Some("org.gnome.Shell.Extensions"),
                "EnableExtension",
                &(UUID,),
            );
            for _ in 0..30 {
                if Self::running_version(&conn, &peer).as_deref() == Some(expected.as_str()) {
                    break;
                }
                std::thread::sleep(Duration::from_millis(100));
            }
            if Self::running_version(&conn, &peer).as_deref() != Some(expected.as_str()) {
                return Err(
                    "L'extension GNOME Shell de Sector ne répond pas. Activez-la puis relancez Sector."
                        .to_string(),
                );
            }
        }

        let shared = Arc::new((
            Mutex::new(SharedGnome {
                peer: peer.clone(),
                state: ScriptState::new("GNOME Shell"),
                left: false,
                ready: false,
                reloaded: false,
            }),
            Condvar::new(),
        ));

        conn.object_server()
            .at(
                "/Sector",
                GnomeEndpoint {
                    shared: shared.clone(),
                },
            )
            .map_err(|e| format!("GNOME object_server : {e}"))?;

        let got: u32 = conn
            .call_method(
                Some("org.freedesktop.DBus"),
                "/org/freedesktop/DBus",
                Some("org.freedesktop.DBus"),
                "RequestName",
                &(BUS_NAME, 4u32),
            )
            .map_err(|e| format!("RequestName : {e}"))?
            .body()
            .deserialize()
            .map_err(|e| format!("RequestName reply : {e}"))?;
        if got != 1 {
            return Err(format!("Nom {BUS_NAME} déjà pris."));
        }

        let (lock, cvar) = &*shared;
        let deadline = Instant::now() + Duration::from_secs(10);
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        while !g.ready {
            let rem = deadline.saturating_duration_since(Instant::now());
            if rem.is_zero() {
                return Err("Extension GNOME muette.".to_string());
            }
            let (ng, _) = cvar.wait_timeout(g, rem).unwrap_or_else(|e| e.into_inner());
            g = ng;
        }
        drop(g);

        impl_common_platform_log("GNOME Shell");
        Ok(Self {
            conn,
            peer,
            shared,
            hotkeys: HashMap::new(),
        })
    }

    fn flush_orders(&self) {
        let orders = {
            let (lock, _) = &*self.shared;
            lock.lock().unwrap_or_else(|e| e.into_inner()).state.drain_orders()
        };
        if orders.is_empty() {
            return;
        }
        let payload = serde_json::to_string(&orders).unwrap_or_default();
        if let Err(e) = self.conn.call_method(
            Some(self.peer.as_str()),
            OBJ_PATH,
            Some(BUS_NAME),
            "Run",
            &(payload,),
        ) {
            Log::warn(&format!("Ordre refusé par l'extension GNOME : {e}"));
        }
    }

    fn grab(&self, id: i32, hotkey: Hotkey) -> bool {
        let keysym = keysym_from_vk(hotkey.virtual_key);
        if keysym == 0 {
            return false;
        }
        let m = hotkey.modifiers;
        let mut mods = String::new();
        if m.contains(KeyModifiers::CONTROL) {
            mods.push_str("<Control>");
        }
        if m.contains(KeyModifiers::ALT) {
            mods.push_str("<Alt>");
        }
        if m.contains(KeyModifiers::SHIFT) {
            mods.push_str("<Shift>");
        }
        if m.contains(KeyModifiers::WIN) {
            mods.push_str("<Super>");
        }
        self.conn
            .call_method(
                Some(self.peer.as_str()),
                OBJ_PATH,
                Some(BUS_NAME),
                "Grab",
                &(id, mods, keysym),
            )
            .ok()
            .and_then(|r| r.body().deserialize::<bool>().ok())
            .unwrap_or(false)
    }

    pub fn drain_events(&mut self) -> DrainedEvents {
        let reloaded = {
            let mut g = self.shared.0.lock().unwrap_or_else(|e| e.into_inner());
            let r = g.reloaded;
            g.reloaded = false;
            r
        };
        if reloaded {
            Log::info("Extension GNOME relancée.");
            let keys: Vec<_> = self.hotkeys.iter().map(|(&id, &hk)| (id, hk)).collect();
            for (id, hk) in keys {
                self.grab(id, hk);
            }
        }
        self.flush_orders();
        let mut g = self.shared.0.lock().unwrap_or_else(|e| e.into_inner());
        g.state.drain_events()
    }

    pub fn next_deadline(&self) -> Option<Instant> {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.next_deadline()
    }

    pub fn shutdown(&mut self) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.push_bye();
        self.flush_orders();
        let (lock, cvar) = &*self.shared;
        let deadline = Instant::now() + Duration::from_secs(1);
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        while !g.left {
            let rem = deadline.saturating_duration_since(Instant::now());
            if rem.is_zero() {
                break;
            }
            let (ng, _) = cvar.wait_timeout(g, rem).unwrap_or_else(|e| e.into_inner());
            g = ng;
        }
    }
}

impl Platform for GnomePlatform {
    fn features(&self) -> PlatformFeatures {
        PlatformFeatures::NATIVE_MAXIMIZE_IN_ZONE
    }
    fn settle_delay_ms(&self) -> u32 {
        150
    }
    fn start(&mut self) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.start();
    }
    fn monitors(&self) -> Vec<MonitorInfo> {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.monitors()
    }
    fn monitor_from_window(&self, hwnd: isize) -> isize {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.monitor_from_window(hwnd)
    }
    fn monitor_from_cursor(&self) -> isize {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.monitor_from_cursor()
    }
    fn cursor(&self) -> (i32, i32) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.cursor()
    }
    fn is_modifier_down(&self, modifier: KeyModifiers) -> bool {
        let mods = self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.mods();
        let mask = match modifier {
            KeyModifiers::SHIFT => 1,
            KeyModifiers::CONTROL => 4,
            KeyModifiers::ALT => 8,
            KeyModifiers::WIN => 64 | (1 << 26),
            _ => 0,
        };
        (mods & mask) != 0
    }
    fn exclusive_fullscreen_running(&self) -> bool {
        false
    }
    fn foreground(&self) -> isize {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.foreground()
    }
    fn windows_z_order(&self) -> Vec<isize> {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.windows_z_order()
    }
    fn facts(&self, hwnd: isize) -> WindowFacts {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.facts(hwnd)
    }
    fn exists(&self, hwnd: isize) -> bool {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.exists(hwnd)
    }
    fn is_visible(&self, hwnd: isize) -> bool {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.is_visible(hwnd)
    }
    fn is_minimized(&self, hwnd: isize) -> bool {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.is_minimized(hwnd)
    }
    fn is_maximized(&self, hwnd: isize) -> bool {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.is_maximized(hwnd)
    }
    fn is_hung(&self, hwnd: isize) -> bool {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.is_hung(hwnd)
    }
    fn window_rect(&self, hwnd: isize) -> Option<RectI> {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.window_rect(hwnd)
    }
    fn visible_rect(&self, hwnd: isize) -> Option<RectI> {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.visible_rect(hwnd)
    }
    fn normal_rect(&self, hwnd: isize, _primary: Option<&MonitorInfo>) -> Option<RectI> {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.normal_rect(hwnd)
    }
    fn default_max_inset(&self, _hwnd: isize, _dpi: i32) -> Thickness {
        Thickness::default()
    }
    fn set_rect(&mut self, hwnd: isize, rect: RectI, _force: bool) -> MoveResult {
        let r = self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.set_rect(hwnd, rect);
        self.flush_orders();
        r
    }
    fn place_visible(&mut self, hwnd: isize, visible: RectI) -> MoveResult {
        let r = self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.place_visible(hwnd, visible);
        self.flush_orders();
        r
    }
    fn maximize(&mut self, hwnd: isize) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.maximize(hwnd);
        self.flush_orders();
    }
    fn restore(&mut self, hwnd: isize) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.restore(hwnd);
        self.flush_orders();
    }
    fn unminimize(&mut self, hwnd: isize) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.unminimize(hwnd);
        self.flush_orders();
    }
    fn activate(&mut self, hwnd: isize) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.activate(hwnd);
        self.flush_orders();
    }
    fn set_seamless(&mut self, _hwnd: isize, _on: bool) {}
    fn zones_visible(&self) -> bool {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.zones_visible()
    }
    fn show_zones(&mut self, monitors: &[MonitorState], highlight_monitor: Option<&str>, highlight: &[usize]) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.show_zones(monitors, highlight_monitor, highlight);
        self.flush_orders();
    }
    fn flash_zones(&mut self, monitors: &[MonitorState], duration_ms: u32, caption: Option<&str>) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.flash_zones(monitors, duration_ms, caption);
        self.flush_orders();
    }
    fn hide_zones(&mut self) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.hide_zones();
        self.flush_orders();
    }
    fn show_message(&mut self, monitor: &MonitorState, text: &str) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.show_message(monitor, text);
        self.flush_orders();
    }
    fn show_stacks(&mut self, stacks: &[(MonitorState, usize, usize)]) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.show_stacks(stacks);
        self.flush_orders();
    }
    fn caption_target(&self) -> isize {
        0
    }
    fn caption_button_rect(&self, _hwnd: isize, _facts: &WindowFacts, _visible: RectI, _dpi: i32) -> RectI {
        RectI::default()
    }
    fn show_caption_button(&mut self, _hwnd: isize, _process: &str, _rect: RectI, _action: sector_core::CaptionAction) {}
    fn hide_caption_button(&mut self) {}
    fn start_timer(&mut self, id: TimerId, interval_ms: u32) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.start_timer(id, interval_ms);
    }
    fn stop_timer(&mut self, id: TimerId) {
        self.shared.0.lock().unwrap_or_else(|e| e.into_inner()).state.stop_timer(id);
    }
    fn register_hotkey(&mut self, id: i32, hotkey: Hotkey) -> bool {
        if self.grab(id, hotkey) {
            self.hotkeys.insert(id, hotkey);
            true
        } else {
            false
        }
    }
    fn unregister_hotkey(&mut self, id: i32) {
        if self.hotkeys.remove(&id).is_some() {
            let _ = self.conn.call_method(
                Some(self.peer.as_str()),
                OBJ_PATH,
                Some(BUS_NAME),
                "Ungrab",
                &(id,),
            );
        }
    }
    fn auto_start(&self) -> bool {
        autostart::is_enabled()
    }
    fn set_auto_start(&mut self, enabled: bool) {
        autostart::set_enabled(enabled);
    }
}
