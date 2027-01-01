use crate::linux::autostart;
use crate::linux::script_platform::{impl_common_platform_log, DesktopState, ScriptState};
use crate::linux::wayland_keys::WaylandKeys;
use crate::linux::DrainedEvents;
use event_listener::Event;
use futures_lite::{future, StreamExt};
use sector_core::{Hotkey, HotkeyLabels, KeyModifiers, RectI, Thickness, WindowFacts};
use sector_engine::{
    Log, MonitorInfo, MonitorState, MoveResult, Platform, PlatformFeatures, TimerId,
};
use serde_json::json;
use std::collections::HashMap;
use std::fs;
use std::os::raw::c_int;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};
use zbus::blocking::Connection;
use zbus::interface;

const KWIN_QML: &str = include_str!("../../../../src/Sector.Desktop/KWin/sector.qml");
const KWIN_SERVICE: &str = "org.kde.KWin";
const KGLOBAL_SERVICE: &str = "org.kde.kglobalaccel";
const COMP_NAME: &str = "sector";

fn wake_fd(fd: c_int) {
    if fd >= 0 {
        let b: u8 = 1;
        // SAFETY: Écriture non bloquante d'un octet dans wakeup_pipe.
        unsafe {
            let _ = libc::write(fd, (&b as *const u8).cast(), 1);
        }
    }
}

struct SharedKWin {
    peer: String,
    state: ScriptState,
    orders_queue: Vec<serde_json::Value>,
    left: bool,
    ready: bool,
    compositor_gone: Arc<AtomicBool>,
    orders_event: Arc<Event>,
    wakeup_fd: c_int,
}

struct KWinEndpoint {
    shared: Arc<(Mutex<SharedKWin>, Condvar)>,
}

#[interface(name = "fr.gulolab.Sector")]
impl KWinEndpoint {
    #[zbus(name = "State")]
    fn state(&self, #[zbus(header)] hdr: zbus::message::Header<'_>, json: String) {
        let sender = hdr.sender().map(|s| s.as_str()).unwrap_or("");
        let (lock, cvar) = &*self.shared;
        let wakeup = {
            let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
            if !g.peer.is_empty() && sender != g.peer {
                return;
            }
            match serde_json::from_str::<DesktopState>(&json) {
                Ok(ds) => {
                    if ds.bye {
                        g.left = true;
                        cvar.notify_all();
                        g.orders_event.notify(usize::MAX);
                        return;
                    }
                    g.state.apply(ds);
                    g.ready = true;
                    cvar.notify_all();
                }
                Err(e) => {
                    Log::error(&format!("État transmis par KWin illisible : {e}"));
                }
            }
            g.wakeup_fd
        };
        wake_fd(wakeup);
    }

    #[zbus(name = "Next")]
    async fn next(&self, #[zbus(header)] hdr: zbus::message::Header<'_>) -> String {
        let sender = hdr.sender().map(|s| s.as_str()).unwrap_or("");
        let ev = {
            let (lock, _) = &*self.shared;
            let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
            if !g.peer.is_empty() && sender != g.peer {
                return String::new();
            }
            if !g.orders_queue.is_empty() {
                let batch = std::mem::take(&mut g.orders_queue);
                return serde_json::to_string(&batch).unwrap_or_default();
            }
            if g.left {
                return String::new();
            }
            g.orders_event.clone()
        };

        let listener = ev.listen();
        {
            let (lock, _) = &*self.shared;
            let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
            if !g.orders_queue.is_empty() {
                let batch = std::mem::take(&mut g.orders_queue);
                return serde_json::to_string(&batch).unwrap_or_default();
            }
            if g.left {
                return String::new();
            }
        }

        // Attente non bloquante : ne bloque jamais le thread D-Bus de zbus.
        future::or(listener, async {
            async_io::Timer::after(Duration::from_secs(20)).await;
        })
        .await;

        let (lock, _) = &*self.shared;
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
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
    keys: Option<WaylandKeys>,
    compositor_gone: Arc<AtomicBool>,
}

impl KWinPlatform {
    pub fn connect(wakeup_fd: c_int) -> Result<Self, String> {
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

        let keys = match WaylandKeys::connect(wakeup_fd) {
            Ok(k) => Some(k),
            Err(e) => {
                Log::warn(&format!("WaylandKeys indisponible : {e}"));
                None
            }
        };

        // Nettoyage des raccourcis résiduels après un arrêt brutal.
        if let Ok(reply) = conn.call_method(
            Some(KGLOBAL_SERVICE),
            format!("/component/{COMP_NAME}"),
            Some("org.kde.kglobalaccel.Component"),
            "shortcutNames",
            &(),
        ) && let Ok(old_names) = reply.body().deserialize::<Vec<String>>()
        {
            for old in old_names {
                let _ = conn.call_method(
                    Some(KGLOBAL_SERVICE),
                    "/kglobalaccel",
                    Some("org.kde.KGlobalAccel"),
                    "unregister",
                    &(COMP_NAME, old),
                );
            }
        }

        let compositor_gone = Arc::new(AtomicBool::new(false));
        let orders_event = Arc::new(Event::new());
        let shared = Arc::new((
            Mutex::new(SharedKWin {
                peer,
                state: ScriptState::new("KWin"),
                orders_queue: Vec::new(),
                left: false,
                ready: false,
                compositor_gone: compositor_gone.clone(),
                orders_event: orders_event.clone(),
                wakeup_fd,
            }),
            Condvar::new(),
        ));

        // Abonnement aux signaux D-Bus (raccourcis globaux KDE + disparition de KWin).
        let async_conn = conn.inner().clone();
        let shared_sig = shared.clone();
        let rule_hk = "type='signal',sender='org.kde.kglobalaccel',interface='org.kde.kglobalaccel.Component',member='globalShortcutPressed'";
        let rule_owner = "type='signal',sender='org.freedesktop.DBus',interface='org.freedesktop.DBus',member='NameOwnerChanged',arg0='org.kde.KWin'";
        let _ = conn.call_method(
            Some("org.freedesktop.DBus"),
            "/org/freedesktop/DBus",
            Some("org.freedesktop.DBus"),
            "AddMatch",
            &(rule_hk,),
        );
        let _ = conn.call_method(
            Some("org.freedesktop.DBus"),
            "/org/freedesktop/DBus",
            Some("org.freedesktop.DBus"),
            "AddMatch",
            &(rule_owner,),
        );

        std::thread::spawn(move || {
            async_io::block_on(async move {
                let mut stream = zbus::MessageStream::from(&async_conn);
                while let Some(Ok(msg)) = stream.next().await {
                    let hdr = msg.header();
                    let Some(member) = hdr.member().map(|m| m.as_str()) else {
                        continue;
                    };
                    if member == "globalShortcutPressed" {
                        if let Ok((comp, action, _ts)) =
                            msg.body().deserialize::<(String, String, i64)>()
                            && comp == COMP_NAME
                            && let Ok(id) = action.parse::<i32>()
                        {
                            let mut g = shared_sig.0.lock().unwrap_or_else(|e| e.into_inner());
                            g.orders_queue.push(json!({ "op": "key", "k": id }));
                            g.orders_event.notify(usize::MAX);
                        }
                    } else if member == "NameOwnerChanged"
                        && let Ok((name, _old, new_owner)) =
                            msg.body().deserialize::<(String, String, String)>()
                        && name == KWIN_SERVICE
                        && new_owner.is_empty()
                    {
                        let fd = {
                            let mut g = shared_sig.0.lock().unwrap_or_else(|e| e.into_inner());
                            g.compositor_gone.store(true, Ordering::Relaxed);
                            g.left = true;
                            g.orders_event.notify(usize::MAX);
                            g.wakeup_fd
                        };
                        wake_fd(fd);
                        break;
                    }
                }
            });
        });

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
        let qml_path = PathBuf::from(runtime).join(format!(
            "{plugin}-{}.qml",
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map(|d| d.as_nanos())
                .unwrap_or(0)
        ));
        fs::write(&qml_path, &text).map_err(|e| format!("KWin qml write : {e}"))?;

        let load_res = conn.call_method(
            Some(KWIN_SERVICE),
            "/Scripting",
            Some("org.kde.kwin.Scripting"),
            "loadDeclarativeScript",
            &(qml_path.to_string_lossy().as_ref(), plugin.as_str()),
        );
        let id: i32 = match load_res
            .map_err(|e| format!("KWin loadDeclarativeScript : {e}"))
            .and_then(|r| r.body().deserialize().map_err(|e| format!("KWin id : {e}")))
        {
            Ok(id) => id,
            Err(e) => {
                let _ = fs::remove_file(&qml_path);
                return Err(e);
            }
        };
        if id < 0 {
            let _ = fs::remove_file(&qml_path);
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

        // Attendre le premier état du bureau (max 10 s), puis supprimer le fichier QML temporaire.
        let (lock, cvar) = &*shared;
        let deadline = Instant::now() + Duration::from_secs(10);
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        while !g.ready {
            let rem = deadline.saturating_duration_since(Instant::now());
            if rem.is_zero() {
                drop(g);
                let _ = fs::remove_file(&qml_path);
                return Err("KWin n'a pas envoyé l'état initial du bureau.".to_string());
            }
            let (ng, _) = cvar.wait_timeout(g, rem).unwrap_or_else(|e| e.into_inner());
            g = ng;
        }
        drop(g);
        let _ = fs::remove_file(&qml_path);

        if keys.as_ref().is_none_or(|k| !k.has_key_state()) {
            Log::warn(
                "KWin ne donne pas l'état des touches : le glisser vers une zone ne fonctionnera pas.",
            );
        }
        impl_common_platform_log("KWin");
        Ok(Self {
            conn,
            shared,
            hotkeys: HashMap::new(),
            keys,
            compositor_gone,
        })
    }

    pub fn compositor_gone(&self) -> bool {
        self.compositor_gone.load(Ordering::Relaxed)
    }

    fn flush_orders(&self) {
        let (lock, _) = &*self.shared;
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        let drained = g.state.drain_orders();
        if !drained.is_empty() {
            g.orders_queue.extend(drained);
            g.orders_event.notify(usize::MAX);
        }
    }

    pub fn drain_events(&mut self) -> DrainedEvents {
        if self.keys.as_ref().is_some_and(|k| k.take_layout_changed()) {
            let saved: Vec<(i32, Hotkey)> = self.hotkeys.iter().map(|(&id, &hk)| (id, hk)).collect();
            for (id, hk) in saved {
                if !self.register_hotkey_inner(id, hk) {
                    Log::warn(&format!(
                        "Raccourci {} perdu.",
                        HotkeyLabels::display(&hk.to_string(), None)
                    ));
                }
            }
        }
        let ev = {
            let (lock, _) = &*self.shared;
            let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
            g.state.drain_events()
        };
        self.flush_orders();
        ev
    }

    pub fn next_deadline(&self) -> Option<Instant> {
        let (lock, _) = &*self.shared;
        lock.lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .next_deadline()
    }

    pub fn shutdown(&mut self) {
        let (lock, cvar) = &*self.shared;
        let mut g = lock.lock().unwrap_or_else(|e| e.into_inner());
        g.state.push_bye();
        let drained = g.state.drain_orders();
        g.orders_queue.extend(drained);
        g.orders_event.notify(usize::MAX);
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

    fn qt_keys(hotkey: Hotkey, digits: &HashMap<char, Vec<i32>>) -> Vec<i32> {
        let m = hotkey.modifiers;
        let mods = (if m.contains(KeyModifiers::SHIFT) {
            0x0200_0000
        } else {
            0
        }) | (if m.contains(KeyModifiers::CONTROL) {
            0x0400_0000
        } else {
            0
        }) | (if m.contains(KeyModifiers::ALT) {
            0x0800_0000
        } else {
            0
        }) | (if m.contains(KeyModifiers::WIN) {
            0x1000_0000
        } else {
            0
        });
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
        if key == 0 {
            return Vec::new();
        }
        let mut out = vec![mods | key];
        if (0x30..=0x39).contains(&vk)
            && let Some(ch) = char::from_u32(vk as u32)
            && let Some(others) = digits.get(&ch)
        {
            for &k in others {
                out.push(mods | k);
            }
        }
        out
    }

    fn register_hotkey_inner(&self, id: i32, hotkey: Hotkey) -> bool {
        let digits = self
            .keys
            .as_ref()
            .map(|k| k.digit_symbols())
            .unwrap_or_default();
        let qt_list = Self::qt_keys(hotkey, &digits);
        if qt_list.is_empty() {
            return false;
        }
        let name = id.to_string();
        let display = HotkeyLabels::display(&hotkey.to_string(), None);
        let action = [
            COMP_NAME.to_string(),
            name.clone(),
            "Sector".to_string(),
            display,
        ];
        let _ = self.conn.call_method(
            Some(KGLOBAL_SERVICE),
            "/kglobalaccel",
            Some("org.kde.KGlobalAccel"),
            "doRegister",
            &(action.as_slice(),),
        );
        let keys: Vec<(Vec<i32>,)> = qt_list.into_iter().map(|k| (vec![k, 0, 0, 0],)).collect();
        let ok = self
            .conn
            .call_method(
                Some(KGLOBAL_SERVICE),
                "/kglobalaccel",
                Some("org.kde.KGlobalAccel"),
                "setShortcutKeys",
                &(action.as_slice(), keys, 6u32),
            )
            .ok()
            .and_then(|r| r.body().deserialize::<Vec<(Vec<i32>,)>>().ok())
            .is_some_and(|res| res.first().and_then(|t| t.0.first()).is_some_and(|&v| v != 0));
        if !ok {
            let _ = self.conn.call_method(
                Some(KGLOBAL_SERVICE),
                "/kglobalaccel",
                Some("org.kde.KGlobalAccel"),
                "unregister",
                &(COMP_NAME, name),
            );
        }
        ok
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
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .start();
    }
    fn monitors(&self) -> Vec<MonitorInfo> {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .monitors()
    }
    fn monitor_from_window(&self, hwnd: isize) -> isize {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .monitor_from_window(hwnd)
    }
    fn monitor_from_cursor(&self) -> isize {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .monitor_from_cursor()
    }
    fn cursor(&self) -> (i32, i32) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .cursor()
    }
    fn is_modifier_down(&self, modifier: KeyModifiers) -> bool {
        self.keys.as_ref().is_some_and(|k| k.is_down(modifier))
    }
    fn exclusive_fullscreen_running(&self) -> bool {
        false
    }
    fn foreground(&self) -> isize {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .foreground()
    }
    fn windows_z_order(&self) -> Vec<isize> {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .windows_z_order()
    }
    fn facts(&self, hwnd: isize) -> WindowFacts {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .facts(hwnd)
    }
    fn exists(&self, hwnd: isize) -> bool {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .exists(hwnd)
    }
    fn is_visible(&self, hwnd: isize) -> bool {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .is_visible(hwnd)
    }
    fn is_minimized(&self, hwnd: isize) -> bool {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .is_minimized(hwnd)
    }
    fn is_maximized(&self, hwnd: isize) -> bool {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .is_maximized(hwnd)
    }
    fn is_hung(&self, hwnd: isize) -> bool {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .is_hung(hwnd)
    }
    fn window_rect(&self, hwnd: isize) -> Option<RectI> {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .window_rect(hwnd)
    }
    fn visible_rect(&self, hwnd: isize) -> Option<RectI> {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .visible_rect(hwnd)
    }
    fn normal_rect(&self, hwnd: isize, _primary: Option<&MonitorInfo>) -> Option<RectI> {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .normal_rect(hwnd)
    }
    fn default_max_inset(&self, _hwnd: isize, _dpi: i32) -> Thickness {
        Thickness::default()
    }
    fn set_rect(&mut self, hwnd: isize, rect: RectI, _force: bool) -> MoveResult {
        let r = self
            .shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .set_rect(hwnd, rect);
        self.flush_orders();
        r
    }
    fn place_visible(&mut self, hwnd: isize, visible: RectI) -> MoveResult {
        let r = self
            .shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .place_visible(hwnd, visible);
        self.flush_orders();
        r
    }
    fn maximize(&mut self, hwnd: isize) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .maximize(hwnd);
        self.flush_orders();
    }
    fn restore(&mut self, hwnd: isize) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .restore(hwnd);
        self.flush_orders();
    }
    fn unminimize(&mut self, hwnd: isize) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .unminimize(hwnd);
        self.flush_orders();
    }
    fn activate(&mut self, hwnd: isize) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .activate(hwnd);
        self.flush_orders();
    }
    fn set_seamless(&mut self, _hwnd: isize, _on: bool) {}
    fn zones_visible(&self) -> bool {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .zones_visible()
    }
    fn show_zones(
        &mut self,
        monitors: &[MonitorState],
        highlight_monitor: Option<&str>,
        highlight: &[usize],
    ) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .show_zones(monitors, highlight_monitor, highlight);
        self.flush_orders();
    }
    fn flash_zones(&mut self, monitors: &[MonitorState], duration_ms: u32, caption: Option<&str>) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .flash_zones(monitors, duration_ms, caption);
        self.flush_orders();
    }
    fn hide_zones(&mut self) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .hide_zones();
        self.flush_orders();
    }
    fn show_message(&mut self, monitor: &MonitorState, text: &str) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .show_message(monitor, text);
        self.flush_orders();
    }
    fn show_stacks(&mut self, stacks: &[(MonitorState, usize, usize)]) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .show_stacks(stacks);
        self.flush_orders();
    }
    fn caption_target(&self) -> isize {
        0
    }
    fn caption_button_rect(
        &self,
        _hwnd: isize,
        _facts: &WindowFacts,
        _visible: RectI,
        _dpi: i32,
    ) -> RectI {
        RectI::default()
    }
    fn show_caption_button(
        &mut self,
        _hwnd: isize,
        _process: &str,
        _rect: RectI,
        _action: sector_core::CaptionAction,
    ) {
    }
    fn hide_caption_button(&mut self) {}
    fn start_timer(&mut self, id: TimerId, interval_ms: u32) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .start_timer(id, interval_ms);
    }
    fn stop_timer(&mut self, id: TimerId) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .stop_timer(id);
    }
    fn register_hotkey(&mut self, id: i32, hotkey: Hotkey) -> bool {
        if self.register_hotkey_inner(id, hotkey) {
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
