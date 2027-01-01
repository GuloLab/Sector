use crate::linux::DrainedEvents;
use crate::linux::autostart;
use sector_core::{
    Edid, Hotkey, KeyModifiers, RectI, Strut, Thickness, WindowFacts,
};
use sector_engine::{
    DragDetector, Log, MonitorInfo, MonitorState, MoveResult, Platform, PlatformFeatures, TimerId,
    WindowEvent,
};
use std::collections::{HashMap, HashSet};
use std::os::unix::io::AsRawFd;
use std::time::{Duration, Instant};
use x11rb::connection::Connection;
use x11rb::protocol::randr::{ConnectionExt as RandrExt, NotifyMask};
use x11rb::protocol::shape::{ConnectionExt as ShapeExt, SK, SO};
use x11rb::protocol::xinput::{self, ConnectionExt as XiExt, Device, XIEventMask};
use x11rb::protocol::xkb::{self, BoolCtrl, ConnectionExt as XkbExt, PerClientFlag};
use x11rb::protocol::xproto::{
    Atom, AtomEnum, ChangeGCAux, ChangeWindowAttributesAux, ClientMessageEvent, ConfigureWindowAux,
    ConnectionExt, CreateGCAux, CreateWindowAux, EventMask, GrabMode, KeyButMask, ModMask,
    Rectangle, StackMode, Window, WindowClass,
};
use x11rb::protocol::Event;
use x11rb::rust_connection::RustConnection;
use x11rb::wrapper::ConnectionExt as WrapperExt;

const SETTLE_MS: u64 = 150;
const USER_SOURCE: u32 = 2;

struct Win {
    rect: RectI,
    maximized: bool,
    minimized: bool,
    own: bool,
    normal: Option<RectI>,
    process: String,
    frame: Window,
}

struct Target {
    rect: RectI,
    visible: bool,
    deadline: Instant,
    retries: i32,
}

struct GrabbedKey {
    hotkey: Hotkey,
    keycode: u8,
    mods: ModMask,
}

struct Atoms {
    net_client_list: Atom,
    net_client_list_stacking: Atom,
    net_active_window: Atom,
    net_workarea: Atom,
    net_current_desktop: Atom,
    net_wm_state: Atom,
    net_wm_state_max_v: Atom,
    net_wm_state_max_h: Atom,
    net_wm_state_hidden: Atom,
    net_wm_state_fullscreen: Atom,
    net_wm_state_skip_taskbar: Atom,
    net_frame_extents: Atom,
    gtk_frame_extents: Atom,
    net_wm_strut_partial: Atom,
    net_wm_strut: Atom,
    net_wm_name: Atom,
    net_wm_window_type: Atom,
    net_wm_window_type_normal: Atom,
    net_wm_pid: Atom,
    net_wm_desktop: Atom,
    net_moveresize_window: Atom,
    net_supporting_wm_check: Atom,
    edid: Atom,
    resource_manager: Atom,
}

impl Atoms {
    fn intern_all(conn: &RustConnection) -> Result<Self, String> {
        let get = |name: &str| -> Result<Atom, String> {
            conn.intern_atom(false, name.as_bytes())
                .map_err(|e| format!("intern {name}: {e}"))?
                .reply()
                .map(|r| r.atom)
                .map_err(|e| format!("intern reply {name}: {e}"))
        };
        Ok(Self {
            net_client_list: get("_NET_CLIENT_LIST")?,
            net_client_list_stacking: get("_NET_CLIENT_LIST_STACKING")?,
            net_active_window: get("_NET_ACTIVE_WINDOW")?,
            net_workarea: get("_NET_WORKAREA")?,
            net_current_desktop: get("_NET_CURRENT_DESKTOP")?,
            net_wm_state: get("_NET_WM_STATE")?,
            net_wm_state_max_v: get("_NET_WM_STATE_MAXIMIZED_VERT")?,
            net_wm_state_max_h: get("_NET_WM_STATE_MAXIMIZED_HORZ")?,
            net_wm_state_hidden: get("_NET_WM_STATE_HIDDEN")?,
            net_wm_state_fullscreen: get("_NET_WM_STATE_FULLSCREEN")?,
            net_wm_state_skip_taskbar: get("_NET_WM_STATE_SKIP_TASKBAR")?,
            net_frame_extents: get("_NET_FRAME_EXTENTS")?,
            gtk_frame_extents: get("_GTK_FRAME_EXTENTS")?,
            net_wm_strut_partial: get("_NET_WM_STRUT_PARTIAL")?,
            net_wm_strut: get("_NET_WM_STRUT")?,
            net_wm_name: get("_NET_WM_NAME")?,
            net_wm_window_type: get("_NET_WM_WINDOW_TYPE")?,
            net_wm_window_type_normal: get("_NET_WM_WINDOW_TYPE_NORMAL")?,
            net_wm_pid: get("_NET_WM_PID")?,
            net_wm_desktop: get("_NET_WM_DESKTOP")?,
            net_moveresize_window: get("_NET_MOVERESIZE_WINDOW")?,
            net_supporting_wm_check: get("_NET_SUPPORTING_WM_CHECK")?,
            edid: get("EDID")?,
            resource_manager: get("RESOURCE_MANAGER")?,
        })
    }
}

pub fn keysym_from_vk(vk: i32) -> u32 {
    match vk {
        0x41..=0x5A => (vk + 32) as u32,
        0x30..=0x39 | 0x20 => vk as u32,
        0x70..=0x87 => 0xFFBE + (vk - 0x70) as u32,
        0x0D => 0xFF0D,
        0x09 => 0xFF09,
        0x1B => 0xFF1B,
        0x08 => 0xFF08,
        0x25 => 0xFF51,
        0x26 => 0xFF52,
        0x27 => 0xFF53,
        0x28 => 0xFF54,
        0x21 => 0xFF55,
        0x22 => 0xFF56,
        0x23 => 0xFF57,
        0x24 => 0xFF50,
        0x2D => 0xFF63,
        0x2E => 0xFFFF,
        _ => 0,
    }
}

fn mods_mask(m: KeyModifiers) -> ModMask {
    let mut out = ModMask::default();
    if m.contains(KeyModifiers::SHIFT) {
        out |= ModMask::SHIFT;
    }
    if m.contains(KeyModifiers::CONTROL) {
        out |= ModMask::CONTROL;
    }
    if m.contains(KeyModifiers::ALT) {
        out |= ModMask::M1;
    }
    if m.contains(KeyModifiers::WIN) {
        out |= ModMask::M4;
    }
    out
}

fn state_mods_bits(state: KeyButMask) -> u16 {
    let s = u16::from(state);
    s & (u16::from(ModMask::SHIFT)
        | u16::from(ModMask::CONTROL)
        | u16::from(ModMask::M1)
        | u16::from(ModMask::M4))
}

const LOCK_MASKS: [u16; 4] = [0, 0x02, 0x10, 0x12];

pub struct X11Platform {
    conn: RustConnection,
    screen_num: usize,
    root: Window,
    atoms: Atoms,
    has_xi: bool,
    has_randr: bool,
    has_shape: bool,
    wins: HashMap<Window, Win>,
    frames: HashMap<Window, Window>,
    targets: HashMap<Window, Target>,
    dirty: HashSet<Window>,
    drag: DragDetector,
    hotkeys: HashMap<i32, GrabbedKey>,
    keys_down: HashSet<u8>,
    known_monitors: Vec<MonitorInfo>,
    frozen: Option<Window>,
    last_active: isize,
    own_pid: u32,
    started: bool,
    flush_at: Option<Instant>,
    timers: HashMap<TimerId, (Instant, Duration)>,
    zones_overlay: Option<Window>,
    zones_overlay_gc: Option<u32>,
    zones_visible: bool,
    zones_hide_at: Option<Instant>,
    msg_overlay: Option<Window>,
    msg_overlay_gc: Option<u32>,
    msg_hide_at: Option<Instant>,
    stack_overlays: Vec<Window>,
    pending_window_events: Vec<(WindowEvent, isize)>,
    pending_display_changed: bool,
    pending_hotkeys: Vec<i32>,
}

impl X11Platform {
    pub fn connect() -> Result<Self, String> {
        let (conn, screen_num) =
            RustConnection::connect(None).map_err(|e| format!("Serveur X11 injoignable : {e}"))?;
        let root = conn.setup().roots[screen_num].root;
        let atoms = Atoms::intern_all(&conn)?;

        if conn.xkb_use_extension(1, 0).is_ok() {
            let _ = conn.xkb_per_client_flags(
                xkb::ID::USE_CORE_KBD.into(),
                PerClientFlag::DETECTABLE_AUTO_REPEAT,
                PerClientFlag::DETECTABLE_AUTO_REPEAT,
                BoolCtrl::default(),
                BoolCtrl::default(),
                BoolCtrl::default(),
            );
        }

        let has_xi = conn
            .xinput_xi_query_version(2, 2)
            .ok()
            .and_then(|c| c.reply().ok())
            .is_some();
        if has_xi {
            let mask = xinput::EventMask {
                deviceid: u16::from(Device::ALL_MASTER),
                mask: vec![XIEventMask::RAW_BUTTON_PRESS | XIEventMask::RAW_BUTTON_RELEASE],
            };
            let _ = conn.xinput_xi_select_events(root, &[mask]);
        } else {
            Log::warn("XInput 2 absent : le glisser vers une zone ne fonctionnera pas.");
        }

        let has_shape = conn
            .shape_query_version()
            .ok()
            .and_then(|c| c.reply().ok())
            .is_some();

        let _ = conn.change_window_attributes(
            root,
            &ChangeWindowAttributesAux::new()
                .event_mask(EventMask::PROPERTY_CHANGE | EventMask::STRUCTURE_NOTIFY),
        );

        let has_randr = conn
            .randr_query_version(1, 5)
            .ok()
            .and_then(|c| c.reply().ok())
            .is_some();
        if has_randr {
            let _ = conn.randr_select_input(
                root,
                NotifyMask::SCREEN_CHANGE
                    | NotifyMask::CRTC_CHANGE
                    | NotifyMask::OUTPUT_CHANGE
                    | NotifyMask::OUTPUT_PROPERTY,
            );
        }

        let mut p = Self {
            conn,
            screen_num,
            root,
            atoms,
            has_xi,
            has_randr,
            has_shape,
            wins: HashMap::new(),
            frames: HashMap::new(),
            targets: HashMap::new(),
            dirty: HashSet::new(),
            drag: DragDetector::new(),
            hotkeys: HashMap::new(),
            keys_down: HashSet::new(),
            known_monitors: Vec::new(),
            frozen: None,
            last_active: 0,
            own_pid: std::process::id(),
            started: false,
            flush_at: None,
            timers: HashMap::new(),
            zones_overlay: None,
            zones_overlay_gc: None,
            zones_visible: false,
            zones_hide_at: None,
            msg_overlay: None,
            msg_overlay_gc: None,
            msg_hide_at: None,
            stack_overlays: Vec::new(),
            pending_window_events: Vec::new(),
            pending_display_changed: false,
            pending_hotkeys: Vec::new(),
        };
        let _ = p.conn.flush();
        p.sync_clients();
        p.known_monitors = p.compute_monitors();

        if let Some(check) = p.prop_u32(p.root, p.atoms.net_supporting_wm_check).first().copied() {
            let wm = p.prop_string(check, p.atoms.net_wm_name);
            if wm.is_empty() {
                Log::warn("Aucun gestionnaire de fenêtres EWMH détecté.");
            } else {
                Log::info(&format!("Gestionnaire de fenêtres : {wm}."));
            }
        }
        Ok(p)
    }

    pub fn raw_fd(&self) -> i32 {
        self.conn.stream().as_raw_fd()
    }

    #[allow(dead_code)]
    pub fn last_active(&self) -> isize {
        self.last_active
    }

    pub fn next_deadline(&self) -> Option<Instant> {
        let mut min = self.timers.values().map(|(d, _)| *d).min();
        for t in [self.flush_at, self.zones_hide_at, self.msg_hide_at]
            .into_iter()
            .flatten()
        {
            min = Some(min.map_or(t, |m| m.min(t)));
        }
        min
    }

    pub fn poll_and_drain(&mut self) -> DrainedEvents {
        loop {
            match self.conn.poll_for_event() {
                Ok(Some(ev)) => self.handle_event(ev),
                Ok(None) => break,
                Err(_) => break,
            }
        }
        let now = Instant::now();
        if let Some(at) = self.flush_at
            && now >= at
        {
            self.flush_dirty();
        }
        if let Some(at) = self.zones_hide_at
            && now >= at
        {
            self.zones_hide_at = None;
            self.hide_zones();
        }
        if let Some(at) = self.msg_hide_at
            && now >= at
        {
            self.msg_hide_at = None;
            if let Some(w) = self.msg_overlay {
                let _ = self.conn.unmap_window(w);
                let _ = self.conn.flush();
            }
        }
        let mut fired = Vec::new();
        for (&id, (deadline, interval)) in &mut self.timers {
            if now >= *deadline {
                fired.push(id);
                *deadline = now + *interval;
            }
        }
        let _ = self.conn.flush();
        let w = std::mem::take(&mut self.pending_window_events);
        let d = std::mem::take(&mut self.pending_display_changed);
        let h = std::mem::take(&mut self.pending_hotkeys);
        (w, d, h, fired)
    }

    fn prop_bytes(&self, win: Window, atom: Atom) -> Option<(u8, Vec<u8>)> {
        let reply = self
            .conn
            .get_property(false, win, atom, AtomEnum::ANY, 0, 1 << 16)
            .ok()?
            .reply()
            .ok()?;
        if reply.type_ == 0 || reply.format == 0 {
            return None;
        }
        Some((reply.format, reply.value))
    }

    fn prop_u32(&self, win: Window, atom: Atom) -> Vec<u32> {
        match self.prop_bytes(win, atom) {
            Some((32, bytes)) => bytes
                .as_chunks::<4>()
                .0
                .iter()
                .map(|c| u32::from_ne_bytes(*c))
                .collect(),
            _ => Vec::new(),
        }
    }

    fn prop_string(&self, win: Window, atom: Atom) -> String {
        match self.prop_bytes(win, atom) {
            Some((8, bytes)) => String::from_utf8_lossy(&bytes).into_owned(),
            _ => String::new(),
        }
    }

    fn extents(&self, win: Window, atom: Atom) -> Thickness {
        let v = self.prop_u32(win, atom);
        if v.len() >= 4 {
            Thickness::new(v[0] as i32, v[2] as i32, v[1] as i32, v[3] as i32)
        } else {
            Thickness::default()
        }
    }

    fn neg(t: Thickness) -> Thickness {
        Thickness::new(-t.left, -t.top, -t.right, -t.bottom)
    }

    fn has_states(&self, win: Window, required: &[Atom]) -> bool {
        let current = self.prop_u32(win, self.atoms.net_wm_state);
        required.iter().all(|s| current.contains(s))
    }

    fn outer_rect(&self, win: Window) -> Option<RectI> {
        let g = self.conn.get_geometry(win).ok()?.reply().ok()?;
        let t = self
            .conn
            .translate_coordinates(win, self.root, 0, 0)
            .ok()?
            .reply()
            .ok()?;
        let base = RectI::from_xywh(t.dst_x as i32, t.dst_y as i32, g.width as i32, g.height as i32);
        Some(base.inflate(self.extents(win, self.atoms.net_frame_extents)))
    }

    fn raise(&mut self, ev: WindowEvent, win: Window) {
        if self.started && self.wins.get(&win).is_some_and(|w| !w.own) {
            self.pending_window_events.push((ev, win as isize));
        }
    }

    fn handle_event(&mut self, ev: Event) {
        match ev {
            Event::ConfigureNotify(e) if e.window == self.root => self.on_displays(),
            Event::ConfigureNotify(e) => {
                let target = self.frames.get(&e.window).copied().unwrap_or(e.window);
                self.on_changed(target);
            }
            Event::ReparentNotify(e) => {
                if self.wins.contains_key(&e.window) {
                    self.watch_frame(e.window);
                    self.on_changed(e.window);
                }
            }
            Event::PropertyNotify(e) if e.window == self.root => {
                if e.atom == self.atoms.net_client_list {
                    self.sync_clients();
                } else if e.atom == self.atoms.net_active_window {
                    self.on_activated();
                } else if e.atom == self.atoms.net_workarea {
                    self.on_displays();
                } else if e.atom == self.atoms.net_current_desktop {
                    self.clear_stack_overlays();
                    self.on_activated();
                }
            }
            Event::PropertyNotify(e) => {
                if e.atom == self.atoms.net_wm_state
                    || e.atom == self.atoms.net_frame_extents
                    || e.atom == self.atoms.gtk_frame_extents
                {
                    self.on_changed(e.window);
                } else if e.atom == self.atoms.net_wm_strut_partial
                    || e.atom == self.atoms.net_wm_strut
                {
                    self.on_displays();
                }
            }
            Event::KeyPress(e) => {
                if self.keys_down.insert(e.detail) {
                    self.on_key(e.detail, e.state);
                }
            }
            Event::KeyRelease(e) => {
                self.keys_down.remove(&e.detail);
            }
            Event::MappingNotify(_) => self.regrab_all(),
            Event::XinputRawButtonPress(e) if self.has_xi => {
                let (x, y) = self.query_cursor();
                self.drag.press(e.detail as i32, x, y);
            }
            Event::XinputRawButtonRelease(e) if self.has_xi => {
                let w = self.drag.release(e.detail as i32);
                if w != 0 {
                    self.raise(WindowEvent::MoveResizeEnded, w as Window);
                }
                if !self.dirty.is_empty() {
                    self.flush_at = Some(Instant::now() + Duration::from_millis(20));
                }
            }
            Event::RandrScreenChangeNotify(_) | Event::RandrNotify(_) => self.on_displays(),
            _ => {}
        }
    }

    fn on_activated(&mut self) {
        let w = self.foreground() as Window;
        if let Some(win) = self.wins.get(&w) {
            if !win.own {
                self.last_active = w as isize;
            }
            self.raise(WindowEvent::Activated, w);
        }
    }

    fn on_displays(&mut self) {
        let now = self.compute_monitors();
        if now != self.known_monitors {
            self.known_monitors = now;
            self.pending_display_changed = true;
        }
    }

    fn sync_clients(&mut self) {
        let now: Vec<Window> = self.prop_u32(self.root, self.atoms.net_client_list);
        let now_set: HashSet<Window> = now.iter().copied().collect();
        let gone: Vec<Window> = self
            .wins
            .keys()
            .copied()
            .filter(|w| !now_set.contains(w))
            .collect();
        let mut panels = false;
        for w in gone {
            if let Some(win) = self.wins.remove(&w) {
                if win.frame != 0 {
                    self.frames.remove(&win.frame);
                }
                self.targets.remove(&w);
                self.dirty.remove(&w);
                self.drag.forget(w as isize);
                if self.last_active == w as isize {
                    self.last_active = 0;
                }
                if !win.own && self.started {
                    self.pending_window_events.push((WindowEvent::Destroyed, w as isize));
                }
                panels = true;
            }
        }
        for w in now {
            if self.wins.contains_key(&w) {
                continue;
            }
            let _ = self.conn.change_window_attributes(
                w,
                &ChangeWindowAttributesAux::new()
                    .event_mask(EventMask::PROPERTY_CHANGE | EventMask::STRUCTURE_NOTIFY),
            );
            let pid = self.prop_u32(w, self.atoms.net_wm_pid).first().copied().unwrap_or(0);
            let proc_name = autostart::process_name(pid).unwrap_or_else(|| {
                self.prop_string(w, AtomEnum::WM_CLASS.into())
                    .split('\0')
                    .next()
                    .unwrap_or("")
                    .to_string()
            });
            let win = Win {
                rect: RectI::default(),
                maximized: false,
                minimized: false,
                own: pid == self.own_pid,
                normal: None,
                process: proc_name,
                frame: 0,
            };
            self.wins.insert(w, win);
            self.watch_frame(w);
            self.update_win(w);
            self.raise(WindowEvent::Shown, w);
            if self.strut_of(w).is_some() {
                panels = true;
            }
        }
        if self.started && panels {
            self.on_displays();
        }
    }

    fn watch_frame(&mut self, w: Window) {
        if let Some(old_frame) = self.wins.get_mut(&w).map(|win| {
            let f = win.frame;
            win.frame = 0;
            f
        }) && old_frame != 0
        {
            self.frames.remove(&old_frame);
        }
        let mut c = w;
        for _ in 0..16 {
            let Ok(cookie) = self.conn.query_tree(c) else {
                return;
            };
            let Ok(reply) = cookie.reply() else {
                return;
            };
            if reply.parent != self.root && reply.parent != 0 {
                c = reply.parent;
                continue;
            }
            if c == w {
                return;
            }
            if let Some(win) = self.wins.get_mut(&w) {
                win.frame = c;
            }
            self.frames.insert(c, w);
            let _ = self.conn.change_window_attributes(
                c,
                &ChangeWindowAttributesAux::new().event_mask(EventMask::STRUCTURE_NOTIFY),
            );
            return;
        }
    }

    fn update_win(&mut self, w: Window) {
        let max = self.has_states(w, &[self.atoms.net_wm_state_max_v, self.atoms.net_wm_state_max_h]);
        let min = self.has_states(w, &[self.atoms.net_wm_state_hidden]);
        let full = self.has_states(w, &[self.atoms.net_wm_state_fullscreen]);
        let outer = self.outer_rect(w);
        if let Some(win) = self.wins.get_mut(&w) {
            win.maximized = max;
            win.minimized = min;
            if let Some(r) = outer {
                win.rect = r;
                if !max && !min && !full {
                    win.normal = Some(r);
                }
            }
        }
    }

    fn on_changed(&mut self, w: Window) {
        let Some((own, prev_rect)) = self.wins.get(&w).map(|win| (win.own, win.rect)) else {
            return;
        };
        self.dirty.insert(w);
        if !self.drag.button_down() {
            self.flush_at = Some(Instant::now() + Duration::from_millis(20));
            return;
        }
        if self.drag.window() == w as isize {
            self.raise(WindowEvent::GeometryChanged, w);
            return;
        }
        if self.drag.window() != 0 || own {
            return;
        }
        let Some(now) = self.outer_rect(w) else {
            return;
        };
        if now == prev_rect {
            return;
        }
        let (x, y) = self.query_cursor();
        if !self.drag.moved(w as isize, prev_rect, x, y) {
            return;
        }
        self.targets.remove(&w);
        self.frozen = Some(w);
        self.raise(WindowEvent::MoveResizeStarted, w);
        self.raise(WindowEvent::GeometryChanged, w);
        self.frozen = None;
    }

    fn flush_dirty(&mut self) {
        self.flush_at = None;
        if self.drag.button_down() {
            return;
        }
        let changed: Vec<Window> = self.dirty.drain().collect();
        let now_instant = Instant::now();
        for w in changed {
            if !self.wins.contains_key(&w) {
                continue;
            }
            let retry_rect = if let Some((t_rect, t_visible, t_deadline, t_retries)) = self
                .targets
                .get(&w)
                .map(|t| (t.rect, t.visible, t.deadline, t.retries))
            {
                let current = if t_visible {
                    self.visible_rect(w as isize)
                } else {
                    self.outer_rect(w)
                };
                if now_instant > t_deadline
                    || current.is_none()
                    || current.is_some_and(|c| c.nearly_equals(t_rect, 2))
                {
                    self.targets.remove(&w);
                    None
                } else if t_retries > 0 {
                    if let Some(t) = self.targets.get_mut(&w) {
                        t.retries -= 1;
                    }
                    Some((t_rect, t_visible))
                } else {
                    None
                }
            } else {
                None
            };
            if let Some((rect, vis)) = retry_rect {
                self.send_move_resize(w, rect, vis);
                self.dirty.insert(w);
                self.flush_at = Some(now_instant + Duration::from_millis(20));
            }
            let was_min = self.wins.get(&w).is_some_and(|win| win.minimized);
            self.update_win(w);
            let is_min = self.wins.get(&w).is_some_and(|win| win.minimized);
            self.raise(
                if was_min && !is_min {
                    WindowEvent::Unminimized
                } else {
                    WindowEvent::GeometryChanged
                },
                w,
            );
        }
    }

    fn strut_of(&self, w: Window) -> Option<Strut> {
        let v = self.prop_u32(w, self.atoms.net_wm_strut_partial);
        if v.len() >= 12 {
            return Some(Strut {
                left: v[0] as i32,
                right: v[1] as i32,
                top: v[2] as i32,
                bottom: v[3] as i32,
                left_start: v[4] as i32,
                left_end: v[5] as i32,
                right_start: v[6] as i32,
                right_end: v[7] as i32,
                top_start: v[8] as i32,
                top_end: v[9] as i32,
                bottom_start: v[10] as i32,
                bottom_end: v[11] as i32,
            });
        }
        let v = self.prop_u32(w, self.atoms.net_wm_strut);
        if v.len() >= 4 {
            let all = i16::MAX as i32;
            return Some(Strut {
                left: v[0] as i32,
                right: v[1] as i32,
                top: v[2] as i32,
                bottom: v[3] as i32,
                left_start: 0,
                left_end: all,
                right_start: 0,
                right_end: all,
                top_start: 0,
                top_end: all,
                bottom_start: 0,
                bottom_end: all,
            });
        }
        None
    }

    fn dpi(&self) -> i32 {
        let rm = self.prop_string(self.root, self.atoms.resource_manager);
        for line in rm.lines() {
            if let Some(rest) = line.strip_prefix("Xft.dpi:")
                && let Ok(v) = rest.trim().parse::<f64>()
                && (48.0..=768.0).contains(&v)
            {
                return v.round() as i32;
            }
        }
        96
    }

    fn output_edid(&self, output: u32) -> Vec<u8> {
        self.conn
            .randr_get_output_property(output, self.atoms.edid, AtomEnum::ANY, 0, 32, false, false)
            .ok()
            .and_then(|c| c.reply().ok())
            .filter(|r| r.format == 8)
            .map(|r| r.data)
            .unwrap_or_default()
    }

    fn compute_monitors(&self) -> Vec<MonitorInfo> {
        let (root_w, root_h) = self
            .conn
            .get_geometry(self.root)
            .ok()
            .and_then(|c| c.reply().ok())
            .map(|g| (g.width as i32, g.height as i32))
            .unwrap_or((1920, 1080));
        let struts: Vec<Strut> = self.wins.keys().filter_map(|&w| self.strut_of(w)).collect();
        let dpi = self.dpi();
        let mut list = Vec::new();
        if self.has_randr
            && let Ok(cookie) = self.conn.randr_get_monitors(self.root, true)
            && let Ok(reply) = cookie.reply()
        {
            for m in reply.monitors {
                let name = self
                    .conn
                    .get_atom_name(m.name)
                    .ok()
                    .and_then(|c| c.reply().ok())
                    .map(|r| String::from_utf8_lossy(&r.name).into_owned())
                    .unwrap_or_default();
                let edid = m.outputs.first().map(|&o| self.output_edid(o)).unwrap_or_default();
                let model = Edid::model(&edid);
                let (mm_w, mm_h) = Edid::size_mm(&edid);
                let id = if model.is_empty() {
                    name.clone()
                } else {
                    format!("{model}#{name}")
                };
                let bounds = RectI::from_xywh(m.x as i32, m.y as i32, m.width as i32, m.height as i32);
                let work_area = Strut::work_area(bounds, root_w, root_h, struts.iter().copied());
                list.push(MonitorInfo {
                    handle: m.name as isize,
                    id,
                    device_name: name,
                    bounds,
                    work_area,
                    dpi,
                    is_primary: m.primary,
                    number: 1,
                    mm_width: mm_w,
                    mm_height: mm_h,
                });
            }
        }
        if list.is_empty() {
            let bounds = RectI::from_xywh(0, 0, root_w, root_h);
            list.push(MonitorInfo {
                handle: 1,
                id: "default".to_string(),
                device_name: "default".to_string(),
                bounds,
                work_area: Strut::work_area(bounds, root_w, root_h, struts.iter().copied()),
                dpi,
                is_primary: true,
                number: 1,
                mm_width: 0,
                mm_height: 0,
            });
        }
        list.sort_by(|a, b| {
            b.is_primary
                .cmp(&a.is_primary)
                .then(a.bounds.left.cmp(&b.bounds.left))
                .then(a.bounds.top.cmp(&b.bounds.top))
        });
        for (i, m) in list.iter_mut().enumerate() {
            m.number = (i + 1) as i32;
            m.is_primary = i == 0;
        }
        list
    }

    fn nearest_monitor(&self, x: i32, y: i32) -> isize {
        self.known_monitors
            .iter()
            .min_by_key(|m| {
                let cx = x.clamp(m.bounds.left, (m.bounds.right - 1).max(m.bounds.left));
                let cy = y.clamp(m.bounds.top, (m.bounds.bottom - 1).max(m.bounds.top));
                let dx = (x - cx) as i64;
                let dy = (y - cy) as i64;
                dx * dx + dy * dy
            })
            .map(|m| m.handle)
            .unwrap_or(0)
    }

    fn query_pointer(&self) -> (i32, i32, KeyButMask) {
        self.conn
            .query_pointer(self.root)
            .ok()
            .and_then(|c| c.reply().ok())
            .map(|r| (r.root_x as i32, r.root_y as i32, r.mask))
            .unwrap_or((0, 0, KeyButMask::default()))
    }

    fn query_cursor(&self) -> (i32, i32) {
        let (x, y, _) = self.query_pointer();
        (x, y)
    }

    fn send_client_message(&self, win: Window, msg_type: Atom, data: [u32; 5]) {
        let ev = ClientMessageEvent::new(32, win, msg_type, data);
        let _ = self.conn.send_event(
            false,
            self.root,
            EventMask::SUBSTRUCTURE_REDIRECT | EventMask::SUBSTRUCTURE_NOTIFY,
            ev,
        );
        let _ = self.conn.flush();
    }

    fn set_state(&self, win: Window, on: bool, a: Atom, b: Atom) {
        self.send_client_message(
            win,
            self.atoms.net_wm_state,
            [u32::from(on), a, b, USER_SOURCE, 0],
        );
    }

    fn send_move_resize(&self, win: Window, rect: RectI, visible: bool) {
        let outer = if visible {
            rect.inflate(self.extents(win, self.atoms.gtk_frame_extents))
        } else {
            rect
        };
        let r = outer.inflate(Self::neg(self.extents(win, self.atoms.net_frame_extents)));
        let flags = 10u32 | (0xF << 8) | (USER_SOURCE << 12);
        self.send_client_message(
            win,
            self.atoms.net_moveresize_window,
            [
                flags,
                r.left as u32,
                r.top as u32,
                r.width().max(1) as u32,
                r.height().max(1) as u32,
            ],
        );
    }

    fn move_window(&mut self, hwnd: isize, rect: RectI, visible: bool) -> MoveResult {
        if !self.exists(hwnd) {
            return MoveResult::Failed;
        }
        let w = hwnd as Window;
        self.targets.insert(
            w,
            Target {
                rect,
                visible,
                deadline: Instant::now() + Duration::from_millis(SETTLE_MS),
                retries: 3,
            },
        );
        self.send_move_resize(w, rect, visible);
        self.dirty.insert(w);
        self.flush_at = Some(Instant::now() + Duration::from_millis(20));
        MoveResult::Ok
    }

    fn on_current_desktop(&self, w: Window) -> bool {
        let desk = self.prop_u32(w, self.atoms.net_wm_desktop).first().copied();
        let cur = self.prop_u32(self.root, self.atoms.net_current_desktop).first().copied();
        match (desk, cur) {
            (Some(d), Some(c)) if d != u32::MAX => d == c,
            _ => true,
        }
    }

    fn keycode_for_keysym(&self, target: u32) -> Option<u8> {
        if target == 0 {
            return None;
        }
        let min_kc = self.conn.setup().min_keycode;
        let max_kc = self.conn.setup().max_keycode;
        let count = max_kc.checked_sub(min_kc)?.checked_add(1)?;
        let reply = self.conn.get_keyboard_mapping(min_kc, count).ok()?.reply().ok()?;
        let per = reply.keysyms_per_keycode as usize;
        if per == 0 {
            return None;
        }
        for i in 0..(count as usize) {
            let base = i * per;
            if let Some(&sym) = reply.keysyms.get(base)
                && sym == target
            {
                return Some(min_kc + i as u8);
            }
            if per > 1
                && let Some(&sym) = reply.keysyms.get(base + 1)
                && sym == target
            {
                return Some(min_kc + i as u8);
            }
        }
        None
    }

    fn regrab_all(&mut self) {
        let snapshot: Vec<(i32, Hotkey, u8)> = self
            .hotkeys
            .iter()
            .map(|(&id, g)| (id, g.hotkey, g.keycode))
            .collect();
        let changed = snapshot
            .iter()
            .any(|(_, hk, code)| self.keycode_for_keysym(keysym_from_vk(hk.virtual_key)) != Some(*code));
        if !changed {
            return;
        }
        for (id, _, _) in &snapshot {
            self.unregister_hotkey(*id);
        }
        for (id, hk, _) in snapshot {
            if !self.register_hotkey(id, hk) {
                Log::warn(&format!("Raccourci {hk} perdu après changement de clavier."));
            }
        }
    }

    fn on_key(&mut self, code: u8, state: KeyButMask) {
        let mods = state_mods_bits(state);
        for (&id, g) in &self.hotkeys {
            if g.keycode == code && u16::from(g.mods) == mods {
                self.pending_hotkeys.push(id);
                return;
            }
        }
    }

    fn ensure_overlay(&mut self, bg: u32) -> Option<(Window, u32)> {
        let screen = &self.conn.setup().roots[self.screen_num];
        let win = self.conn.generate_id().ok()?;
        let gc = self.conn.generate_id().ok()?;
        let aux = CreateWindowAux::new()
            .override_redirect(1)
            .background_pixel(bg)
            .save_under(1);
        self.conn
            .create_window(
                screen.root_depth,
                win,
                self.root,
                0,
                0,
                1,
                1,
                0,
                WindowClass::INPUT_OUTPUT,
                screen.root_visual,
                &aux,
            )
            .ok()?;
        self.conn.create_gc(gc, win, &CreateGCAux::new()).ok()?;
        if self.has_shape {
            let _ = self.conn.shape_rectangles(SO::SET, SK::INPUT, x11rb::protocol::xproto::ClipOrdering::UNSORTED, win, 0, 0, &[]);
        }
        Some((win, gc))
    }

    fn pin_overlay(&self, win: Window, bounds: RectI, rects: &[Rectangle]) {
        if self.has_shape {
            let _ = self.conn.shape_rectangles(
                SO::SET,
                SK::BOUNDING,
                x11rb::protocol::xproto::ClipOrdering::UNSORTED,
                win,
                0,
                0,
                rects,
            );
            let _ = self.conn.shape_rectangles(
                SO::SET,
                SK::INPUT,
                x11rb::protocol::xproto::ClipOrdering::UNSORTED,
                win,
                0,
                0,
                &[],
            );
        }
        let _ = self.conn.configure_window(
            win,
            &ConfigureWindowAux::new()
                .x(bounds.left)
                .y(bounds.top)
                .width(bounds.width().max(1) as u32)
                .height(bounds.height().max(1) as u32)
                .stack_mode(StackMode::ABOVE),
        );
        let _ = self.conn.map_window(win);
        let _ = self.conn.flush();
    }

    fn draw_zones_overlay(&mut self, monitors: &[MonitorState], highlight_monitor: Option<&str>, highlight: &[usize]) {
        if monitors.is_empty() {
            self.hide_zones();
            return;
        }
        let mut min_x = i32::MAX;
        let mut min_y = i32::MAX;
        let mut max_x = i32::MIN;
        let mut max_y = i32::MIN;
        for m in monitors {
            min_x = min_x.min(m.info.bounds.left);
            min_y = min_y.min(m.info.bounds.top);
            max_x = max_x.max(m.info.bounds.right);
            max_y = max_y.max(m.info.bounds.bottom);
        }
        let bounds = RectI::new(min_x, min_y, max_x, max_y);
        let (win, gc) = match (self.zones_overlay, self.zones_overlay_gc) {
            (Some(w), Some(g)) => (w, g),
            _ => match self.ensure_overlay(0x0014B8A6) {
                Some((w, g)) => {
                    self.zones_overlay = Some(w);
                    self.zones_overlay_gc = Some(g);
                    (w, g)
                }
                None => return,
            },
        };

        let mut rects = Vec::new();
        let border = 3i32;
        for m in monitors {
            let is_hl_mon = Some(m.id()) == highlight_monitor;
            for (idx, z) in m.zones.iter().enumerate() {
                let x = z.left - bounds.left;
                let y = z.top - bounds.top;
                let w = z.width().max(1);
                let h = z.height().max(1);
                let t = if is_hl_mon && highlight.contains(&idx) {
                    6
                } else {
                    border
                };
                // Top, bottom, left, right border strips
                rects.push(Rectangle { x: x as i16, y: y as i16, width: w as u16, height: t.min(h) as u16 });
                rects.push(Rectangle { x: x as i16, y: (y + h - t.min(h)) as i16, width: w as u16, height: t.min(h) as u16 });
                rects.push(Rectangle { x: x as i16, y: y as i16, width: t.min(w) as u16, height: h as u16 });
                rects.push(Rectangle { x: (x + w - t.min(w)) as i16, y: y as i16, width: t.min(w) as u16, height: h as u16 });
            }
        }
        let _ = self.conn.change_gc(gc, &ChangeGCAux::new().foreground(0x0014B8A6));
        self.pin_overlay(win, bounds, &rects);
        self.zones_visible = true;
    }

    fn clear_stack_overlays(&mut self) {
        for w in self.stack_overlays.drain(..) {
            let _ = self.conn.destroy_window(w);
        }
        let _ = self.conn.flush();
    }
}

impl Platform for X11Platform {
    fn features(&self) -> PlatformFeatures {
        PlatformFeatures::NATIVE_MAXIMIZE_IN_ZONE
    }

    fn settle_delay_ms(&self) -> u32 {
        SETTLE_MS as u32
    }

    fn start(&mut self) {
        self.started = true;
    }

    fn monitors(&self) -> Vec<MonitorInfo> {
        self.compute_monitors()
    }

    fn monitor_from_window(&self, hwnd: isize) -> isize {
        let Some(r) = self.visible_rect(hwnd) else {
            return 0;
        };
        let best = self
            .known_monitors
            .iter()
            .max_by_key(|m| m.bounds.intersect(r).area());
        match best {
            Some(m) if m.bounds.intersects(r) => m.handle,
            _ => self.nearest_monitor(r.center_x() as i32, r.center_y() as i32),
        }
    }

    fn monitor_from_cursor(&self) -> isize {
        let (x, y) = self.query_cursor();
        self.nearest_monitor(x, y)
    }

    fn cursor(&self) -> (i32, i32) {
        self.query_cursor()
    }

    fn is_modifier_down(&self, modifier: KeyModifiers) -> bool {
        let (_, _, mask) = self.query_pointer();
        (u16::from(mask) & u16::from(mods_mask(modifier))) != 0
    }

    fn exclusive_fullscreen_running(&self) -> bool {
        false
    }

    fn foreground(&self) -> isize {
        self.prop_u32(self.root, self.atoms.net_active_window)
            .first()
            .copied()
            .unwrap_or(0) as isize
    }

    fn windows_z_order(&self) -> Vec<isize> {
        let mut list = self.prop_u32(self.root, self.atoms.net_client_list_stacking);
        list.reverse();
        list.into_iter().map(|w| w as isize).collect()
    }

    fn facts(&self, hwnd: isize) -> WindowFacts {
        let w = hwnd as Window;
        let Some(win) = self.wins.get(&w) else {
            return WindowFacts::default();
        };
        let cls_raw = self.prop_string(w, AtomEnum::WM_CLASS.into());
        let cls_parts: Vec<&str> = cls_raw.split('\0').collect();
        let class_name = cls_parts
            .get(1)
            .filter(|s| !s.is_empty())
            .or_else(|| cls_parts.first())
            .copied()
            .unwrap_or("")
            .to_string();
        let mut title = self.prop_string(w, self.atoms.net_wm_name);
        if title.is_empty() {
            title = self.prop_string(w, AtomEnum::WM_NAME.into());
        }
        let types = self.prop_u32(w, self.atoms.net_wm_window_type);
        let normal = types.is_empty() || types.contains(&self.atoms.net_wm_window_type_normal);
        let transient = !self.prop_u32(w, AtomEnum::WM_TRANSIENT_FOR.into()).is_empty();
        let skip = self.has_states(w, &[self.atoms.net_wm_state_skip_taskbar]);
        let full = self.has_states(w, &[self.atoms.net_wm_state_fullscreen]);
        WindowFacts {
            class_name,
            title,
            process_name: win.process.clone(),
            is_app_window: normal && !transient && !skip,
            has_caption: !full,
            can_maximize: true,
            is_visible: self.on_current_desktop(w),
            is_own_process: win.own,
        }
    }

    fn exists(&self, hwnd: isize) -> bool {
        self.wins.contains_key(&(hwnd as Window))
    }

    fn is_visible(&self, hwnd: isize) -> bool {
        let w = hwnd as Window;
        self.exists(hwnd) && self.on_current_desktop(w)
    }

    fn is_minimized(&self, hwnd: isize) -> bool {
        let w = hwnd as Window;
        self.exists(hwnd) && self.has_states(w, &[self.atoms.net_wm_state_hidden])
    }

    fn is_maximized(&self, hwnd: isize) -> bool {
        let w = hwnd as Window;
        let Some(win) = self.wins.get(&w) else {
            return false;
        };
        if self.frozen == Some(w) {
            win.maximized
        } else {
            self.has_states(w, &[self.atoms.net_wm_state_max_v, self.atoms.net_wm_state_max_h])
        }
    }

    fn is_hung(&self, _hwnd: isize) -> bool {
        false
    }

    fn window_rect(&self, hwnd: isize) -> Option<RectI> {
        let w = hwnd as Window;
        let win = self.wins.get(&w)?;
        if self.frozen == Some(w) {
            Some(win.rect)
        } else {
            self.outer_rect(w)
        }
    }

    fn visible_rect(&self, hwnd: isize) -> Option<RectI> {
        let w = hwnd as Window;
        Some(self.window_rect(hwnd)?.inflate(Self::neg(self.extents(w, self.atoms.gtk_frame_extents))))
    }

    fn normal_rect(&self, hwnd: isize, _primary: Option<&MonitorInfo>) -> Option<RectI> {
        self.wins.get(&(hwnd as Window)).and_then(|w| w.normal)
    }

    fn default_max_inset(&self, _hwnd: isize, _dpi: i32) -> Thickness {
        Thickness::default()
    }

    fn set_rect(&mut self, hwnd: isize, rect: RectI, _force: bool) -> MoveResult {
        self.move_window(hwnd, rect, false)
    }

    fn place_visible(&mut self, hwnd: isize, visible: RectI) -> MoveResult {
        let w = hwnd as Window;
        if self.has_states(w, &[self.atoms.net_wm_state_fullscreen]) {
            self.set_state(w, false, self.atoms.net_wm_state_fullscreen, 0);
        }
        if self.has_states(w, &[self.atoms.net_wm_state_max_v])
            || self.has_states(w, &[self.atoms.net_wm_state_max_h])
        {
            self.restore(hwnd);
        }
        if self.is_minimized(hwnd) {
            self.unminimize(hwnd);
        }
        self.move_window(hwnd, visible, true)
    }

    fn maximize(&mut self, hwnd: isize) {
        let w = hwnd as Window;
        self.targets.remove(&w);
        self.set_state(w, true, self.atoms.net_wm_state_max_v, self.atoms.net_wm_state_max_h);
    }

    fn restore(&mut self, hwnd: isize) {
        let w = hwnd as Window;
        self.targets.remove(&w);
        self.set_state(w, false, self.atoms.net_wm_state_max_v, self.atoms.net_wm_state_max_h);
    }

    fn unminimize(&mut self, hwnd: isize) {
        let _ = self.conn.map_window(hwnd as Window);
        let _ = self.conn.flush();
    }

    fn activate(&mut self, hwnd: isize) {
        self.send_client_message(hwnd as Window, self.atoms.net_active_window, [USER_SOURCE, 0, 0, 0, 0]);
    }

    fn set_seamless(&mut self, _hwnd: isize, _on: bool) {}

    fn zones_visible(&self) -> bool {
        self.zones_visible
    }

    fn show_zones(&mut self, monitors: &[MonitorState], highlight_monitor: Option<&str>, highlight: &[usize]) {
        self.zones_hide_at = None;
        self.draw_zones_overlay(monitors, highlight_monitor, highlight);
    }

    fn flash_zones(&mut self, monitors: &[MonitorState], duration_ms: u32, _caption: Option<&str>) {
        self.draw_zones_overlay(monitors, None, &[]);
        self.zones_hide_at = Some(Instant::now() + Duration::from_millis(duration_ms as u64));
    }

    fn hide_zones(&mut self) {
        self.zones_hide_at = None;
        self.zones_visible = false;
        if let Some(w) = self.zones_overlay {
            let _ = self.conn.unmap_window(w);
            let _ = self.conn.flush();
        }
    }

    fn show_message(&mut self, monitor: &MonitorState, text: &str) {
        let (win, gc) = match (self.msg_overlay, self.msg_overlay_gc) {
            (Some(w), Some(g)) => (w, g),
            _ => match self.ensure_overlay(0x00111315) {
                Some((w, g)) => {
                    self.msg_overlay = Some(w);
                    self.msg_overlay_gc = Some(g);
                    (w, g)
                }
                None => return,
            },
        };
        let w = (text.chars().count() as i32 * 8 + 40).clamp(180, 720);
        let h = 42;
        let a = monitor.info.work_area;
        let bounds = RectI::from_xywh(a.left + (a.width() - w) / 2, a.bottom - h - 24, w, h);
        self.pin_overlay(
            win,
            bounds,
            &[Rectangle {
                x: 0,
                y: 0,
                width: w as u16,
                height: h as u16,
            }],
        );
        let _ = self.conn.change_gc(
            gc,
            &ChangeGCAux::new()
                .foreground(0x00FFFFFF)
                .background(0x00111315),
        );
        let ascii: String = text.chars().map(|c| if c.is_ascii() { c } else { ' ' }).collect();
        let _ = self.conn.image_text8(win, gc, 20, 26, ascii.as_bytes());
        let _ = self.conn.flush();
        self.msg_hide_at = Some(Instant::now() + Duration::from_millis(1300));
    }

    fn show_stacks(&mut self, stacks: &[(MonitorState, usize, usize)]) {
        self.clear_stack_overlays();
        for (m, z, count) in stacks {
            let Some(zr) = m.zones.get(*z) else {
                continue;
            };
            let Some((win, gc)) = self.ensure_overlay(0x000F766E) else {
                continue;
            };
            let w = 36;
            let h = 24;
            let bounds = RectI::from_xywh(zr.center_x() as i32 - w / 2, zr.top + 4, w, h);
            self.pin_overlay(
                win,
                bounds,
                &[Rectangle {
                    x: 0,
                    y: 0,
                    width: w as u16,
                    height: h as u16,
                }],
            );
            let _ = self.conn.change_gc(
                gc,
                &ChangeGCAux::new()
                    .foreground(0x00FFFFFF)
                    .background(0x000F766E),
            );
            let lbl = count.to_string();
            let _ = self.conn.image_text8(win, gc, 12, 16, lbl.as_bytes());
            self.stack_overlays.push(win);
        }
        let _ = self.conn.flush();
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
        let d = Duration::from_millis(interval_ms.max(1) as u64);
        self.timers.insert(id, (Instant::now() + d, d));
    }

    fn stop_timer(&mut self, id: TimerId) {
        self.timers.remove(&id);
    }

    fn register_hotkey(&mut self, id: i32, hotkey: Hotkey) -> bool {
        let Some(code) = self.keycode_for_keysym(keysym_from_vk(hotkey.virtual_key)) else {
            return false;
        };
        let mods = mods_mask(hotkey.modifiers);
        if self.hotkeys.values().any(|g| g.keycode == code && g.mods == mods) {
            return false;
        }
        let mut grabbed = Vec::new();
        let mut ok = true;
        for lock in LOCK_MASKS {
            let m = ModMask::from(u16::from(mods) | lock);
            match self.conn.grab_key(true, self.root, m, code, GrabMode::ASYNC, GrabMode::ASYNC) {
                Ok(cookie) => {
                    if cookie.check().is_ok() {
                        grabbed.push(m);
                    } else {
                        ok = false;
                        break;
                    }
                }
                Err(_) => {
                    ok = false;
                    break;
                }
            }
        }
        if ok {
            self.hotkeys.insert(
                id,
                GrabbedKey {
                    hotkey,
                    keycode: code,
                    mods,
                },
            );
            true
        } else {
            for m in grabbed {
                let _ = self.conn.ungrab_key(code, self.root, m);
            }
            let _ = self.conn.flush();
            false
        }
    }

    fn unregister_hotkey(&mut self, id: i32) {
        if let Some(g) = self.hotkeys.remove(&id) {
            for lock in LOCK_MASKS {
                let m = ModMask::from(u16::from(g.mods) | lock);
                let _ = self.conn.ungrab_key(g.keycode, self.root, m);
            }
            let _ = self.conn.flush();
        }
    }

    fn auto_start(&self) -> bool {
        autostart::is_enabled()
    }

    fn set_auto_start(&mut self, enabled: bool) {
        autostart::set_enabled(enabled);
    }
}

impl Drop for X11Platform {
    fn drop(&mut self) {
        let ids: Vec<i32> = self.hotkeys.keys().copied().collect();
        for id in ids {
            self.unregister_hotkey(id);
        }
        if let Some(w) = self.zones_overlay {
            let _ = self.conn.destroy_window(w);
        }
        if let Some(w) = self.msg_overlay {
            let _ = self.conn.destroy_window(w);
        }
        self.clear_stack_overlays();
        let _ = self.conn.sync();
    }
}
