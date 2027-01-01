use crate::linux::autostart;
use crate::linux::dialog;
use crate::linux::script_platform::{impl_common_platform_log, DesktopState, ScriptState};
use crate::linux::x11::keysym_from_vk;
use crate::linux::DrainedEvents;
use futures_lite::StreamExt;
use sector_core::{l, Hotkey, KeyModifiers, RectI, Thickness, WindowFacts};
use sector_engine::{
    Log, MonitorInfo, MonitorState, MoveResult, Platform, PlatformFeatures, TimerId,
};
use std::collections::HashMap;
use std::fs;
use std::os::raw::c_int;
use std::path::PathBuf;
use std::process::Command;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};
use zbus::blocking::Connection;
use zbus::interface;
use zbus::zvariant::OwnedValue;

const EXT_JS: &str = include_str!("../../../../src/Sector.Desktop/Gnome/extension.js");
const EXT_META: &str = include_str!("../../../../src/Sector.Desktop/Gnome/metadata.json");
const UUID: &str = "sector@gulolab.fr";
const SHELL_SERVICE: &str = "org.gnome.Shell";
const BUS_NAME: &str = "fr.gulolab.Sector";
const OBJ_PATH: &str = "/fr/gulolab/Sector";

fn wake_fd(fd: c_int) {
    if fd >= 0 {
        let b: u8 = 1;
        // SAFETY: Écriture non bloquante d'un octet dans wakeup_pipe.
        unsafe {
            let _ = libc::write(fd, (&b as *const u8).cast(), 1);
        }
    }
}

struct SharedGnome {
    peer: String,
    state: ScriptState,
    left: bool,
    ready: bool,
    reloaded: bool,
    compositor_gone: Arc<AtomicBool>,
    wakeup_fd: c_int,
}

struct GnomeEndpoint {
    shared: Arc<(Mutex<SharedGnome>, Condvar)>,
}

#[interface(name = "fr.gulolab.Sector")]
impl GnomeEndpoint {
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
                Err(e) => {
                    Log::error(&format!("État transmis par GNOME Shell illisible : {e}"));
                }
            }
            g.wakeup_fd
        };
        wake_fd(wakeup);
    }
}

pub struct GnomePlatform {
    conn: Connection,
    peer: String,
    shared: Arc<(Mutex<SharedGnome>, Condvar)>,
    hotkeys: HashMap<i32, Hotkey>,
    compositor_gone: Arc<AtomicBool>,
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

    fn is_installed() -> bool {
        let dir = Self::ext_folder();
        fs::read_to_string(dir.join("extension.js")).ok().as_deref() == Some(EXT_JS)
            && fs::read_to_string(dir.join("metadata.json")).ok().as_deref() == Some(EXT_META)
    }

    fn install_extension() -> Result<(), String> {
        let dir = Self::ext_folder();
        fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
        fs::write(dir.join("extension.js"), EXT_JS).map_err(|e| e.to_string())?;
        fs::write(dir.join("metadata.json"), EXT_META).map_err(|e| e.to_string())?;
        Ok(())
    }

    fn gsettings(args: &[&str]) -> Result<String, String> {
        let out = Command::new("gsettings")
            .args(args)
            .output()
            .map_err(|e| format!("gsettings {} : {e}", args.first().copied().unwrap_or("")))?;
        if !out.status.success() {
            return Err(format!(
                "gsettings {} : code {}",
                args.first().copied().unwrap_or(""),
                out.status.code().unwrap_or(-1)
            ));
        }
        Ok(String::from_utf8_lossy(&out.stdout).trim().to_string())
    }

    fn enable_extension(conn: &Connection, peer: &str) -> Result<(), String> {
        let enabled = conn
            .call_method(
                Some(peer),
                "/org/gnome/Shell",
                Some("org.gnome.Shell.Extensions"),
                "EnableExtension",
                &(UUID,),
            )
            .ok()
            .and_then(|r| r.body().deserialize::<bool>().ok())
            .unwrap_or(false);
        if enabled {
            return Ok(());
        }
        let list = Self::gsettings(&["get", "org.gnome.shell", "enabled-extensions"])?;
        if list.contains(&format!("'{UUID}'")) {
            return Ok(());
        }
        let stripped = list.replace("@as", "");
        let inner = stripped.trim().trim_start_matches('[').trim_end_matches(']');
        let mut items: Vec<String> = inner
            .split(',')
            .map(|s| s.trim().to_string())
            .filter(|s| !s.is_empty())
            .collect();
        items.push(format!("'{UUID}'"));
        let new_val = format!("[{}]", items.join(", "));
        Self::gsettings(&["set", "org.gnome.shell", "enabled-extensions", &new_val])?;
        Ok(())
    }

    fn running_version(conn: &Connection, peer: &str) -> Option<String> {
        conn.call_method(Some(peer), OBJ_PATH, Some(BUS_NAME), "Hello", &())
            .ok()?
            .body()
            .deserialize()
            .ok()
    }

    fn extension_info(conn: &Connection, peer: &str) -> (i32, Option<String>) {
        let Ok(reply) = conn.call_method(
            Some(peer),
            "/org/gnome/Shell",
            Some("org.gnome.Shell.Extensions"),
            "GetExtensionInfo",
            &(UUID,),
        ) else {
            return (0, None);
        };
        let Ok(map) = reply.body().deserialize::<HashMap<String, OwnedValue>>() else {
            return (0, None);
        };
        let state = map
            .get("state")
            .map(|v| {
                f64::try_from(v.clone())
                    .map(|f| f as i32)
                    .or_else(|_| i32::try_from(v.clone()))
                    .or_else(|_| u32::try_from(v.clone()).map(|u| u as i32))
                    .unwrap_or(0)
            })
            .unwrap_or(0);
        let error = map
            .get("error")
            .and_then(|v| String::try_from(v.clone()).ok());
        (state, error)
    }

    fn prepare(conn: &Connection, peer: &str, expected: &str) -> Result<bool, String> {
        let mut running = Self::running_version(conn, peer);
        if running.as_deref() == Some(expected) {
            return Ok(true);
        }
        let (state, error) = Self::extension_info(conn, peer);
        Log::warn(&format!(
            "Extension GNOME : en marche {}, état {state}, attendue {expected}.",
            running.as_deref().unwrap_or("non")
        ));

        if running.is_some() || state == 0 || (state != 2 && state != 6 && !Self::is_installed()) {
            let prompt = if running.is_none() && state == 0 {
                l::t(
                    "Sous GNOME, Sector a besoin de son extension GNOME Shell pour placer les fenêtres et dessiner les zones. L'installer maintenant ? Elle sera active à la prochaine ouverture de session.",
                )
            } else {
                l::t(
                    "L'extension GNOME Shell de Sector doit être mise à jour. Le faire maintenant ? Elle sera à jour à la prochaine ouverture de session.",
                )
            };
            if !dialog::confirm(&prompt) {
                return Ok(false);
            }
            Self::install_extension()?;
            Log::info(&format!(
                "Extension GNOME {expected} copiée dans {}.",
                Self::ext_folder().display()
            ));
            Self::enable_extension(conn, peer)?;
            dialog::info(&l::t(
                "C'est fait. Fermez votre session puis rouvrez-la, et relancez Sector.",
            ));
            return Ok(false);
        }

        if state == 2 || state == 6 {
            if !dialog::confirm(&l::t(
                "L'extension GNOME Shell de Sector est désactivée. L'activer maintenant ?",
            )) {
                return Ok(false);
            }
            Self::install_extension()?;
            Self::enable_extension(conn, peer)?;
            for _ in 0..30 {
                std::thread::sleep(Duration::from_millis(100));
                running = Self::running_version(conn, peer);
                if running.as_deref() == Some(expected) {
                    return Ok(true);
                }
            }
        }

        if let Some(err) = error {
            Log::warn(&format!("Extension GNOME : {err}"));
        }
        dialog::info(&l::t(
            "L'extension GNOME Shell de Sector ne répond pas. Vérifiez qu'elle est activée dans l'application Extensions, puis relancez Sector.",
        ));
        Ok(false)
    }

    pub fn connect(wakeup_fd: c_int) -> Result<Option<Self>, String> {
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
            .and_then(|v| {
                v.get("version-name")
                    .and_then(|x| x.as_str())
                    .map(|s| s.to_string())
            })
            .unwrap_or_default();

        if !Self::prepare(&conn, &peer, &expected)? {
            return Ok(None);
        }

        let compositor_gone = Arc::new(AtomicBool::new(false));
        let shared = Arc::new((
            Mutex::new(SharedGnome {
                peer: peer.clone(),
                state: ScriptState::new("GNOME Shell"),
                left: false,
                ready: false,
                reloaded: false,
                compositor_gone: compositor_gone.clone(),
                wakeup_fd,
            }),
            Condvar::new(),
        ));

        // Surveiller la disparition de GNOME Shell.
        let async_conn = conn.inner().clone();
        let shared_sig = shared.clone();
        let rule_owner = "type='signal',sender='org.freedesktop.DBus',interface='org.freedesktop.DBus',member='NameOwnerChanged',arg0='org.gnome.Shell'";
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
                    if msg.header().member().map(|m| m.as_str()) == Some("NameOwnerChanged")
                        && let Ok((name, _old, new_owner)) =
                            msg.body().deserialize::<(String, String, String)>()
                        && name == SHELL_SERVICE
                        && new_owner.is_empty()
                    {
                        let fd = {
                            let g = shared_sig.0.lock().unwrap_or_else(|e| e.into_inner());
                            g.compositor_gone.store(true, Ordering::Relaxed);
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
        Ok(Some(Self {
            conn,
            peer,
            shared,
            hotkeys: HashMap::new(),
            compositor_gone,
        }))
    }

    pub fn compositor_gone(&self) -> bool {
        self.compositor_gone.load(Ordering::Relaxed)
    }

    fn flush_orders(&self) {
        let orders = {
            let (lock, _) = &*self.shared;
            lock.lock()
                .unwrap_or_else(|e| e.into_inner())
                .state
                .drain_orders()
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
        let ev = {
            let mut g = self.shared.0.lock().unwrap_or_else(|e| e.into_inner());
            g.state.drain_events()
        };
        self.flush_orders();
        ev
    }

    pub fn next_deadline(&self) -> Option<Instant> {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .next_deadline()
    }

    pub fn shutdown(&mut self) {
        self.shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .push_bye();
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
        let mods = self
            .shared
            .0
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .state
            .mods();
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
