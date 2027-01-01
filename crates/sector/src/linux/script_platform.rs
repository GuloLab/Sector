use crate::linux::DrainedEvents;
use crate::linux::autostart;
use sector_core::{
    Hotkey, KeyModifiers, RectI, Thickness, WindowFacts,
};
use sector_engine::{
    Log, MonitorInfo, MonitorState, MoveResult, Platform, PlatformFeatures, TimerId, WindowEvent,
};
use serde::{Deserialize, Serialize};
use serde_json::json;
use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default)]
pub struct WindowState {
    pub i: String,
    pub r: [i32; 4],
    pub c: String,
    pub n: String,
    pub t: Option<String>,
    pub p: i32,
    pub max: bool,
    pub min: bool,
    pub full: bool,
    pub hung: bool,
    pub app: bool,
    pub grow: bool,
    pub here: bool,
}

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default)]
pub struct ScreenState {
    pub n: String,
    pub m: Option<String>,
    pub r: [i32; 4],
    pub a: [i32; 4],
    pub p: i32,
}

#[derive(Debug, Clone, Default, Deserialize)]
#[serde(default)]
pub struct DesktopState {
    pub w: Vec<WindowState>,
    pub d: Vec<String>,
    pub a: String,
    pub m: String,
    pub c: [i32; 2],
    pub o: Vec<String>,
    pub s: Option<Vec<ScreenState>>,
    pub k: i32,
    pub bye: bool,
    pub all: bool,
    pub km: i32,
}

#[derive(Debug, Clone)]
pub struct ScriptWin {
    pub id: String,
    pub process: String,
    pub state: WindowState,
    pub own: bool,
    pub rect: RectI,
    pub normal: Option<RectI>,
}

#[derive(Debug, Clone, Serialize)]
struct ZoneJson {
    r: [i32; 4],
    n: String,
    on: bool,
    t: String,
}

#[derive(Debug, Clone, Serialize)]
struct ScreenJson {
    r: [i32; 4],
    t: String,
    z: Vec<ZoneJson>,
}

pub struct ScriptState {
    ids: HashMap<String, isize>,
    wins: HashMap<isize, ScriptWin>,
    order: Vec<isize>,
    monitors: Vec<MonitorInfo>,
    monitor_ids: HashMap<String, isize>,
    active: isize,
    moving: isize,
    last_id: isize,
    last_active: isize,
    cursor: (i32, i32),
    mods: i32,
    started: bool,
    zones_json: String,
    timers: HashMap<TimerId, (Instant, Duration)>,
    zones_hide_at: Option<Instant>,
    message_hide_at: Option<Instant>,
    pending_orders: Vec<serde_json::Value>,
    pending_window_events: Vec<(WindowEvent, isize)>,
    pending_display_changed: bool,
    pending_hotkeys: Vec<i32>,
    own_pid: i32,
    accent: String,
}

impl ScriptState {
    pub fn new(_compositor: &str) -> Self {
        Self {
            ids: HashMap::new(),
            wins: HashMap::new(),
            order: Vec::new(),
            monitors: Vec::new(),
            monitor_ids: HashMap::new(),
            active: 0,
            moving: 0,
            last_id: 0,
            last_active: 0,
            cursor: (0, 0),
            mods: 0,
            started: false,
            zones_json: String::new(),
            timers: HashMap::new(),
            zones_hide_at: None,
            message_hide_at: None,
            pending_orders: Vec::new(),
            pending_window_events: Vec::new(),
            pending_display_changed: false,
            pending_hotkeys: Vec::new(),
            own_pid: std::process::id() as i32,
            accent: "#14b8a6".to_string(),
        }
    }

    pub fn mods(&self) -> i32 {
        self.mods
    }

    #[allow(dead_code)]
    pub fn last_active(&self) -> isize {
        self.last_active
    }

    pub fn push_order(&mut self, order: serde_json::Value) {
        self.pending_orders.push(order);
    }

    pub fn drain_orders(&mut self) -> Vec<serde_json::Value> {
        std::mem::take(&mut self.pending_orders)
    }

    pub fn drain_events(&mut self) -> DrainedEvents {
        let now = Instant::now();
        if let Some(at) = self.zones_hide_at
            && now >= at
        {
            self.zones_hide_at = None;
            self.hide_zones();
        }
        if let Some(at) = self.message_hide_at
            && now >= at
        {
            self.message_hide_at = None;
            self.push_order(json!({ "op": "message", "t": "", "a": [0, 0, 0, 0] }));
        }
        let mut fired = Vec::new();
        for (&id, (deadline, interval)) in &mut self.timers {
            if now >= *deadline {
                fired.push(id);
                *deadline = now + *interval;
            }
        }
        let w = std::mem::take(&mut self.pending_window_events);
        let d = std::mem::take(&mut self.pending_display_changed);
        let h = std::mem::take(&mut self.pending_hotkeys);
        (w, d, h, fired)
    }

    pub fn next_deadline(&self) -> Option<Instant> {
        let mut min = self.timers.values().map(|(d, _)| *d).min();
        for t in [self.zones_hide_at, self.message_hide_at].into_iter().flatten() {
            min = Some(min.map_or(t, |m| m.min(t)));
        }
        min
    }

    pub fn apply(&mut self, s: DesktopState) {
        for id in &s.d {
            if let Some(&h) = self.ids.get(id) {
                self.forget(h);
            }
        }
        if s.all {
            let keep: HashSet<&str> = s.w.iter().map(|w| w.i.as_str()).collect();
            let gone: Vec<isize> = self
                .wins
                .iter()
                .filter(|(_, win)| !keep.contains(win.id.as_str()))
                .map(|(&h, _)| h)
                .collect();
            for h in gone {
                self.forget(h);
            }
        }

        let mut events = Vec::new();
        for w in s.w {
            let rect = RectI::from_xywh(w.r[0], w.r[1], w.r[2], w.r[3]);
            let h = if let Some(&existing) = self.ids.get(&w.i) {
                existing
            } else {
                self.last_id += 1;
                let h = self.last_id;
                self.ids.insert(w.i.clone(), h);
                let proc_name = if w.p > 0 {
                    autostart::process_name(w.p as u32).unwrap_or_else(|| w.n.clone())
                } else {
                    w.n.clone()
                };
                self.wins.insert(
                    h,
                    ScriptWin {
                        id: w.i.clone(),
                        process: proc_name,
                        own: w.p == self.own_pid,
                        rect,
                        normal: if !w.max && !w.min && !w.full {
                            Some(rect)
                        } else {
                            None
                        },
                        state: w.clone(),
                    },
                );
                events.push((WindowEvent::Shown, h));
                h
            };

            if let Some(win) = self.wins.get_mut(&h) {
                let old = &win.state;
                if old.min && !w.min {
                    events.push((WindowEvent::Unminimized, h));
                } else if rect != win.rect || old.max != w.max || old.full != w.full {
                    events.push((WindowEvent::GeometryChanged, h));
                }
                if !w.max && !w.min && !w.full {
                    win.normal = Some(rect);
                }
                win.rect = rect;
                win.state = w;
            }
        }

        self.order = s
            .o
            .iter()
            .rev()
            .filter_map(|id| self.ids.get(id).copied())
            .collect();
        self.cursor = (s.c[0], s.c[1]);
        self.mods = s.km;

        let active = self.ids.get(&s.a).copied().unwrap_or(0);
        if active != self.active && active != 0 {
            if let Some(win) = self.wins.get(&active)
                && !win.own
            {
                self.last_active = active;
            }
            events.push((WindowEvent::Activated, active));
        }
        self.active = active;

        let moving = self.ids.get(&s.m).copied().unwrap_or(0);
        if moving != self.moving {
            if moving != 0 {
                events.insert(0, (WindowEvent::MoveResizeStarted, moving));
            }
            if self.moving != 0 {
                events.push((WindowEvent::MoveResizeEnded, self.moving));
            }
            self.moving = moving;
        }

        if let Some(screens) = s.s
            && self.update_monitors(screens)
            && self.started
        {
            self.pending_display_changed = true;
        }
        for (ev, h) in events {
            if self.started && self.wins.get(&h).is_some_and(|win| !win.own) {
                self.pending_window_events.push((ev, h));
            }
        }
        if s.k != 0 {
            self.pending_hotkeys.push(s.k);
        }
    }

    fn update_monitors(&mut self, screens: Vec<ScreenState>) -> bool {
        let mut now: Vec<MonitorInfo> = screens
            .into_iter()
            .map(|s| {
                let id = match s.m.as_deref() {
                    Some(m) if !m.is_empty() => format!("{m}#{}", s.n),
                    _ => s.n.clone(),
                };
                let next_id = (self.monitor_ids.len() + 1) as isize;
                let handle = *self.monitor_ids.entry(id.clone()).or_insert(next_id);
                MonitorInfo {
                    handle,
                    id,
                    device_name: s.n,
                    bounds: RectI::from_xywh(s.r[0], s.r[1], s.r[2], s.r[3]),
                    work_area: RectI::from_xywh(s.a[0], s.a[1], s.a[2], s.a[3]),
                    dpi: 96,
                    is_primary: s.p == 0,
                    number: 1,
                    mm_width: 0,
                    mm_height: 0,
                }
            })
            .collect();
        now.sort_by(|a, b| {
            b.is_primary
                .cmp(&a.is_primary)
                .then(a.bounds.left.cmp(&b.bounds.left))
                .then(a.bounds.top.cmp(&b.bounds.top))
        });
        for (i, m) in now.iter_mut().enumerate() {
            m.number = (i + 1) as i32;
            m.is_primary = i == 0;
        }
        if now == self.monitors {
            return false;
        }
        self.monitors = now;
        true
    }

    fn forget(&mut self, h: isize) {
        let Some(win) = self.wins.remove(&h) else {
            return;
        };
        self.ids.remove(&win.id);
        if self.active == h {
            self.active = 0;
        }
        if self.last_active == h {
            self.last_active = 0;
        }
        if self.moving == h {
            self.moving = 0;
        }
        if !win.own && self.started {
            self.pending_window_events.push((WindowEvent::Destroyed, h));
        }
    }

    fn nearest(&self, x: i32, y: i32) -> isize {
        self.monitors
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

    fn tell(&mut self, op: &str, hwnd: isize, rect: RectI) -> MoveResult {
        let Some(id) = self.wins.get(&hwnd).map(|w| w.id.clone()) else {
            return MoveResult::Failed;
        };
        self.push_order(json!({
            "op": op,
            "i": id,
            "r": [rect.left, rect.top, rect.width(), rect.height()]
        }));
        MoveResult::Ok
    }

    fn draw(
        &mut self,
        monitors: &[MonitorState],
        highlight_monitor: Option<&str>,
        highlight: &[usize],
        caption: Option<&str>,
    ) {
        self.zones_hide_at = None;
        let drop_txt = sector_core::l::t("Relâcher pour placer ici");
        let screens: Vec<ScreenJson> = monitors
            .iter()
            .map(|m| {
                let on: &[usize] = if Some(m.id()) == highlight_monitor {
                    highlight
                } else {
                    &[]
                };
                let t = caption
                    .map(|c| c.to_string())
                    .unwrap_or_else(|| {
                        if highlight_monitor.is_none() {
                            m.layout.name.clone()
                        } else {
                            String::new()
                        }
                    });
                let z = m
                    .zones
                    .iter()
                    .enumerate()
                    .map(|(i, zr)| ZoneJson {
                        r: [zr.left, zr.top, zr.width(), zr.height()],
                        n: (i + 1).to_string(),
                        on: on.contains(&i),
                        t: if on.first() == Some(&i) {
                            drop_txt.clone()
                        } else {
                            String::new()
                        },
                    })
                    .collect();
                ScreenJson {
                    r: [
                        m.info.bounds.left,
                        m.info.bounds.top,
                        m.info.bounds.width(),
                        m.info.bounds.height(),
                    ],
                    t,
                    z,
                }
            })
            .collect();
        let now = serde_json::to_string(&screens).unwrap_or_default();
        if now == self.zones_json {
            return;
        }
        self.zones_json = now;
        self.push_order(json!({ "op": "zones", "s": screens, "c": self.accent }));
    }

    pub fn hide_zones(&mut self) {
        self.zones_hide_at = None;
        if self.zones_json.is_empty() {
            return;
        }
        self.zones_json.clear();
        self.push_order(json!({ "op": "zones", "s": [], "c": self.accent }));
    }

    pub fn push_bye(&mut self) {
        self.push_order(json!({ "op": "bye" }));
    }

    // Platform delegates
    pub fn start(&mut self) {
        self.started = true;
    }

    pub fn monitors(&self) -> Vec<MonitorInfo> {
        self.monitors.clone()
    }

    pub fn monitor_from_window(&self, hwnd: isize) -> isize {
        let Some(r) = self.window_rect(hwnd) else {
            return 0;
        };
        let best = self
            .monitors
            .iter()
            .max_by_key(|m| m.bounds.intersect(r).area());
        match best {
            Some(m) if m.bounds.intersects(r) => m.handle,
            _ => self.nearest(r.center_x() as i32, r.center_y() as i32),
        }
    }

    pub fn monitor_from_cursor(&self) -> isize {
        self.nearest(self.cursor.0, self.cursor.1)
    }

    pub fn cursor(&self) -> (i32, i32) {
        self.cursor
    }

    pub fn foreground(&self) -> isize {
        self.active
    }

    pub fn windows_z_order(&self) -> Vec<isize> {
        self.order.clone()
    }

    pub fn facts(&self, hwnd: isize) -> WindowFacts {
        match self.wins.get(&hwnd) {
            Some(win) => WindowFacts {
                class_name: win.state.c.clone(),
                title: win.state.t.clone().unwrap_or_default(),
                process_name: win.process.clone(),
                is_app_window: win.state.app,
                has_caption: !win.state.full,
                can_maximize: win.state.grow,
                is_visible: win.state.here,
                is_own_process: win.own,
            },
            None => WindowFacts::default(),
        }
    }

    pub fn exists(&self, hwnd: isize) -> bool {
        self.wins.contains_key(&hwnd)
    }

    pub fn is_visible(&self, hwnd: isize) -> bool {
        self.wins.get(&hwnd).is_some_and(|w| w.state.here)
    }

    pub fn is_minimized(&self, hwnd: isize) -> bool {
        self.wins.get(&hwnd).is_some_and(|w| w.state.min)
    }

    pub fn is_maximized(&self, hwnd: isize) -> bool {
        self.wins.get(&hwnd).is_some_and(|w| w.state.max)
    }

    pub fn is_hung(&self, hwnd: isize) -> bool {
        self.wins.get(&hwnd).is_some_and(|w| w.state.hung)
    }

    pub fn window_rect(&self, hwnd: isize) -> Option<RectI> {
        self.wins.get(&hwnd).map(|w| w.rect)
    }

    pub fn visible_rect(&self, hwnd: isize) -> Option<RectI> {
        self.window_rect(hwnd)
    }

    pub fn normal_rect(&self, hwnd: isize) -> Option<RectI> {
        self.wins.get(&hwnd).and_then(|w| w.normal)
    }

    pub fn set_rect(&mut self, hwnd: isize, rect: RectI) -> MoveResult {
        self.tell("rect", hwnd, rect)
    }

    pub fn place_visible(&mut self, hwnd: isize, visible: RectI) -> MoveResult {
        self.tell("place", hwnd, visible)
    }

    pub fn maximize(&mut self, hwnd: isize) {
        self.tell("maximize", hwnd, RectI::default());
    }

    pub fn restore(&mut self, hwnd: isize) {
        self.tell("restore", hwnd, RectI::default());
    }

    pub fn unminimize(&mut self, hwnd: isize) {
        self.tell("unminimize", hwnd, RectI::default());
    }

    pub fn activate(&mut self, hwnd: isize) {
        self.tell("activate", hwnd, RectI::default());
    }

    pub fn zones_visible(&self) -> bool {
        !self.zones_json.is_empty()
    }

    pub fn show_zones(
        &mut self,
        monitors: &[MonitorState],
        highlight_monitor: Option<&str>,
        highlight: &[usize],
    ) {
        self.draw(monitors, highlight_monitor, highlight, None);
    }

    pub fn flash_zones(&mut self, monitors: &[MonitorState], duration_ms: u32, caption: Option<&str>) {
        self.draw(monitors, None, &[], caption);
        self.zones_hide_at = Some(Instant::now() + Duration::from_millis(duration_ms as u64));
    }

    pub fn show_message(&mut self, monitor: &MonitorState, text: &str) {
        let a = monitor.info.work_area;
        self.push_order(json!({
            "op": "message",
            "t": text,
            "a": [a.left, a.top, a.width(), a.height()]
        }));
        self.message_hide_at = Some(Instant::now() + Duration::from_millis(1300));
    }

    pub fn show_stacks(&mut self, stacks: &[(MonitorState, usize, usize)]) {
        let s: Vec<_> = stacks
            .iter()
            .filter_map(|(m, z, n)| {
                let zr = m.zones.get(*z)?;
                Some(json!({ "x": zr.center_x() as i32, "y": zr.top, "n": n }))
            })
            .collect();
        self.push_order(json!({ "op": "stacks", "c": self.accent, "s": s }));
    }

    pub fn start_timer(&mut self, id: TimerId, interval_ms: u32) {
        let d = Duration::from_millis(interval_ms.max(1) as u64);
        self.timers.insert(id, (Instant::now() + d, d));
    }

    pub fn stop_timer(&mut self, id: TimerId) {
        self.timers.remove(&id);
    }
}

pub fn impl_common_platform_log(compositor: &str) {
    Log::info(&format!("Adaptateur Wayland actif : {compositor}"));
}

#[allow(dead_code)]
pub fn unused_marker(_f: PlatformFeatures, _m: KeyModifiers, _h: Hotkey, _t: Thickness) {}

#[allow(dead_code)]
pub trait ScriptBackend: Platform {}
