use crate::linux::DrainedEvents;
use crate::linux::autostart;
use crate::linux::script_platform::{impl_common_platform_log, DesktopState, ScriptState};
use sector_core::{Hotkey, KeyModifiers, RectI, Thickness, WindowFacts};
use sector_engine::{
    Log, MonitorInfo, MonitorState, MoveResult, Platform, PlatformFeatures, TimerId,
};
use std::collections::HashMap;
use std::fs;
use std::os::unix::net::UnixStream;
use std::path::PathBuf;
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};
use zbus::blocking::Connection;
use zbus::interface;

const KWIN_QML: &str = include_str!("../../../../src/Sector.Desktop/KWin/sector.qml");
const KWIN_SERVICE: &str = "org.kde.KWin";
const KGLOBAL_SERVICE: &str = "org.kde.kglobalaccel";
const COMP_NAME: &str = "sector";

struct SharedKWin {
    peer: String,
    state: ScriptState,
    orders_queue: Vec<serde_json::Value>,
    left: bool,
    ready: bool,
}

struct KWinEndpoint {
    shared: Arc<(Mutex<SharedKWin>, Condvar)>,
}

#[interface(name = "fr.gulolab.Sector")]
impl KWinEndpoint {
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
            g.state.apply(ds);
            g.ready = true;
            cvar.notify_all();
        }
    }

    fn next(&self, #[zbus(header)] hdr: zbus::message::Header<'_>) -> String {
        let sender = hdr.sender().map(|s| s.as_str()).unwrap_or("");
        let (lock, cvar) = &*self.shared;
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        if !g.peer.is_empty() && sender != g.peer {
            return String::new();
        }
        let deadline = Instant::now() + Duration::from_secs(20);
        while g.orders_queue.is_empty() && !g.left {
            let rem = deadline.saturating_duration_since(Instant::now());
            if rem.is_zero() {
                break;
            }
            let (ng, _) = cvar.wait_timeout(g, rem).unwrap_or_else(|e| e.into_inner());
            g = ng;
        }
        if g.orders_queue.is_empty() {
            return String::new();
        }
        let batch = std::mem::take(&mut g.orders_queue);
        serde_json::to_string(&batch).unwrap_or_default()
    }
}

pub struct KWinPlatform {
    conn: Connection,
    shared: Arc<(Mutex<SharedKWin>, Condvar)>,
    hotkeys: HashMap<i32, Hotkey>,
    _wayland_probe: Option<UnixStream>,
}

impl KWinPlatform {
    pub fn connect() -> Result<Self, String> {
        let conn = Connection::session().map_err(|e| format!("KWin D-Bus : {e}"))?;
        let unique = conn
            .unique_name()
            .ok_or_else(|| "KWin : nom D-Bus unique absent".to_string())?
            .to_string();

        let peer: String = conn
            .call_method(
                Some("org.freedesktop.DBus"),
                "/org/freedesktop/DBus",
                Some("org.freedesktop.DBus"),
                "GetNameOwner",
                &(KWIN_SERVICE,),
            )
            .map_err(|e| format!("KWin absent : {e}"))?
            .body()
            .deserialize()
            .map_err(|e| format!("KWin owner : {e}"))?;

        let shared = Arc::new((
            Mutex::new(SharedKWin {
                peer,
                state: ScriptState::new("KWin"),
                orders_queue: Vec::new(),
                left: false,
                ready: false,
            }),
            Condvar::new(),
        ));

        conn.object_server()
            .at(
                "/Sector",
                KWinEndpoint {
                    shared: shared.clone(),
                },
            )
            .map_err(|e| format!("KWin object_server : {e}"))?;

        // Charger sector.qml en mémoire dans KWin et supprimer le fichier temporaire immédiatement.
        let plugin = format!("sector-{}", std::process::id());
        let text = KWIN_QML
            .replace("@SERVICE@", &unique)
            .replace("@PLUGIN@", &plugin);
        let runtime = std::env::var("XDG_RUNTIME_DIR").unwrap_or_else(|_| "/tmp".to_string());
        let qml_path = PathBuf::from(runtime).join(format!("{plugin}-{}.qml", Instant::now().elapsed().as_nanos()));
        fs::write(&qml_path, &text).map_err(|e| format!("KWin qml write : {e}"))?;

        let load_res = conn.call_method(
            Some(KWIN_SERVICE),
            "/Scripting",
            Some("org.kde.kwin.Scripting"),
            "loadDeclarativeScript",
            &(qml_path.to_string_lossy().as_ref(), plugin.as_str()),
        );
        let _ = fs::remove_file(&qml_path);
        let id: i32 = load_res
            .map_err(|e| format!("KWin loadDeclarativeScript : {e}"))?
            .body()
            .deserialize()
            .map_err(|e| format!("KWin id : {e}"))?;
        if id < 0 {
            return Err("KWin a refusé le script.".to_string());
        }
        let _ = conn.call_method(
            Some(KWIN_SERVICE),
            format!("/Scripting/Script{id}"),
            Some("org.kde.kwin.Script"),
            "run",
            &(),
        );
        Log::info("Script KWin chargé.");

        // Attendre le premier état du bureau (max 10 s).
        let (lock, cvar) = &*shared;
        let deadline = Instant::now() + Duration::from_secs(10);
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        while !g.ready {
            let rem = deadline.saturating_duration_since(Instant::now());
            if rem.is_zero() {
                return Err("KWin n'a pas envoyé l'état initial du bureau.".to_string());
            }
            let (ng, _) = cvar.wait_timeout(g, rem).unwrap_or_else(|e| e.into_inner());
            g = ng;
        }
        drop(g);

        impl_common_platform_log("KWin");
        Ok(Self {
            conn,
            shared,
            hotkeys: HashMap::new(),
            _wayland_probe: None,
        })
    }

    fn flush_orders(&self) {
        let (lock, cvar) = &*self.shared;
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        let drained = g.state.drain_orders();
        if !drained.is_empty() {
            g.orders_queue.extend(drained);
            cvar.notify_all();
        }
    }

    pub fn drain_events(&mut self) -> DrainedEvents {
        self.flush_orders();
        let (lock, _) = &*self.shared;
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        g.state.drain_events()
    }

    pub fn next_deadline(&self) -> Option<Instant> {
        let (lock, _) = &*self.shared;
        lock.lock().unwrap_or_else(|e| e.into_inner()).state.next_deadline()
    }

    pub fn shutdown(&mut self) {
        {
            let (lock, cvar) = &*self.shared;
            let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
            g.state.push_bye();
            let drained = g.state.drain_orders();
            g.orders_queue.extend(drained);
            cvar.notify_all();
            let deadline = Instant::now() + Duration::from_secs(1);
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

    fn qt_key(hotkey: Hotkey) -> i32 {
        let m = hotkey.modifiers;
        let mods = (if m.contains(KeyModifiers::SHIFT) { 0x0200_0000 } else { 0 })
            | (if m.contains(KeyModifiers::CONTROL) { 0x0400_0000 } else { 0 })
            | (if m.contains(KeyModifiers::ALT) { 0x0800_0000 } else { 0 })
            | (if m.contains(KeyModifiers::WIN) { 0x1000_0000 } else { 0 });
        let vk = hotkey.virtual_key;
        let key = match vk {
            0x41..=0x5A | 0x30..=0x39 | 0x20 => vk,
            0x70..=0x87 => 0x0100_0030 + (vk - 0x70),
            0x1B => 0x0100_0000,
            0x09 => 0x0100_0001,
            0x08 => 0x0100_0003,
            0x0D => 0x0100_0004,
            0x2D => 0x0100_0006,
            0x2E => 0x0100_0007,
            0x24 => 0x0100_0010,
            0x23 => 0x0100_0011,
            0x25..=0x28 => 0x0100_0012 + (vk - 0x25),
            0x21 => 0x0100_0016,
            0x22 => 0x0100_0017,
            _ => 0,
        };
        if key == 0 { 0 } else { mods | key }
    }
}

impl Platform for KWinPlatform {
    fn features(&self) -> PlatformFeatures {
        PlatformFeatures::NATIVE_MAXIMIZE_IN_ZONE
            | PlatformFeatures::MOVE_MAXIMIZED
            | PlatformFeatures::FULLSCREEN_IN_ZONE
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
    fn is_modifier_down(&self, _modifier: KeyModifiers) -> bool {
        false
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
        let qt = Self::qt_key(hotkey);
        if qt == 0 {
            return false;
        }
        let name = id.to_string();
        let action = [COMP_NAME.to_string(), name.clone(), "Sector".to_string(), hotkey.to_string()];
        let _ = self.conn.call_method(
            Some(KGLOBAL_SERVICE),
            "/kglobalaccel",
            Some("org.kde.KGlobalAccel"),
            "doRegister",
            &(action.as_slice(),),
        );
        let keys: Vec<(Vec<i32>,)> = vec![(vec![qt, 0, 0, 0],)];
        let res = self.conn.call_method(
            Some(KGLOBAL_SERVICE),
            "/kglobalaccel",
            Some("org.kde.KGlobalAccel"),
            "setShortcutKeys",
            &(action.as_slice(), keys, 6u32),
        );
        if res.is_ok() {
            self.hotkeys.insert(id, hotkey);
            true
        } else {
            false
        }
    }
    fn unregister_hotkey(&mut self, id: i32) {
        if self.hotkeys.remove(&id).is_some() {
            let _ = self.conn.call_method(
                Some(KGLOBAL_SERVICE),
                "/kglobalaccel",
                Some("org.kde.KGlobalAccel"),
                "unregister",
                &(COMP_NAME, id.to_string()),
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
