use sector_core::*;
use sector_engine::*;
use std::collections::{HashMap, HashSet, VecDeque};
use std::fs;
use std::sync::atomic::AtomicBool;

const BOUNDS: RectI = RectI::new(0, 0, 1920, 1080);
const WORK: RectI = RectI::new(0, 0, 1920, 1040);
const FRAME: Thickness = Thickness::new(7, 0, 7, 7);
const MAX_INSET: Thickness = Thickness::new(8, 8, 8, 8);
const ZONE1: RectI = RectI::new(0, 0, 960, 520);
const ZONE2: RectI = RectI::new(960, 0, 1920, 520);
const FLOATING: RectI = RectI::from_xywh(100, 80, 600, 400);

#[derive(Clone)]
struct FakeWindow {
    handle: isize,
    process: String,
    class_name: String,
    title: String,
    rect: RectI,
    normal: RectI,
    maximized: bool,
    minimized: bool,
    hidden: bool,
    has_caption: bool,
    min: (i32, i32),
    refuses_when_maximized: bool,
    refuses_always: bool,
    denied: bool,
}

enum QueuedOp {
    Step { hwnd: isize, restore: bool, target: RectI, step: u8 },
    SetMax { hwnd: isize, on: bool },
    SetMin { hwnd: isize, on: bool },
    RaiseGeom(isize),
}

struct FakePlatform {
    latency: i64,
    now_ms: i64,
    features: PlatformFeatures,
    windows: Vec<FakeWindow>,
    displays: Vec<MonitorInfo>,
    queue: Vec<(i64, QueuedOp)>,
    pending_events: VecDeque<(WindowEvent, isize)>,
    display_changed: bool,
    conditions_changed: bool,
    timers: HashMap<TimerId, (i64, u32)>,
    hotkeys: HashMap<i32, Hotkey>,
    taken: HashSet<Hotkey>,
    keys: KeyModifiers,
    pointer: (i32, i32),
    moves: usize,
    messages: Vec<String>,
    stacks: Vec<(MonitorState, usize, usize)>,
    zones_visible: bool,
    caption_target: isize,
    no_foreground: bool,
    fullscreen: bool,
    conditions: SystemConditions,
    background_locked: bool,
    background: DesktopBackground,
    composed: Vec<Vec<WallpaperPlan>>,
    restored: Option<DesktopBackground>,
    background_reads: usize,
    compose_failure: Option<String>,
    damaged: HashSet<String>,
    sizes: HashMap<String, (i32, i32)>,
    auto_start: bool,
}

impl FakePlatform {
    fn new(latency: i64) -> Self {
        let mut bg = DesktopBackground::default();
        bg.images.insert("ECRAN".into(), r"C:\origine.jpg".into());
        Self {
            latency,
            now_ms: 0,
            features: PlatformFeatures::ALL,
            windows: Vec::new(),
            displays: vec![MonitorInfo {
                handle: 1,
                id: "ECRAN".into(),
                device_name: "ECRAN".into(),
                bounds: BOUNDS,
                work_area: WORK,
                dpi: 96,
                is_primary: true,
                number: 1,
                mm_width: 0,
                mm_height: 0,
            }],
            queue: Vec::new(),
            pending_events: VecDeque::new(),
            display_changed: false,
            conditions_changed: false,
            timers: HashMap::new(),
            hotkeys: HashMap::new(),
            taken: HashSet::new(),
            keys: KeyModifiers::NONE,
            pointer: (0, 0),
            moves: 0,
            messages: Vec::new(),
            stacks: Vec::new(),
            zones_visible: false,
            caption_target: 0,
            no_foreground: false,
            fullscreen: false,
            conditions: SystemConditions::default(),
            background_locked: false,
            background: bg,
            composed: Vec::new(),
            restored: None,
            background_reads: 0,
            compose_failure: None,
            damaged: HashSet::new(),
            sizes: HashMap::new(),
            auto_start: false,
        }
    }

    fn open(&mut self, e: &mut ZoneEngine, rect: RectI, process: &str) -> isize {
        let h = 100 + self.windows.len() as isize;
        self.windows.insert(
            0,
            FakeWindow {
                handle: h,
                process: process.into(),
                class_name: "App".into(),
                title: "Fenêtre".into(),
                rect,
                normal: rect,
                maximized: false,
                minimized: false,
                hidden: false,
                has_caption: true,
                min: (0, 0),
                refuses_when_maximized: false,
                refuses_always: false,
                denied: false,
            },
        );
        e.on_window_event(self, WindowEvent::Shown, h);
        e.on_window_event(self, WindowEvent::Activated, h);
        self.pump(e);
        h
    }

    fn win(&self, h: isize) -> &FakeWindow {
        self.windows.iter().find(|w| w.handle == h).unwrap()
    }

    fn win_mut(&mut self, h: isize) -> &mut FakeWindow {
        self.windows.iter_mut().find(|w| w.handle == h).unwrap()
    }

    fn visible_of(w: &FakeWindow) -> RectI {
        if w.has_caption {
            let t = if w.maximized { MAX_INSET } else { FRAME };
            w.rect.inflate(Thickness::new(-t.left, -t.top, -t.right, -t.bottom))
        } else {
            w.rect
        }
    }

    fn set_max_raw(w: &mut FakeWindow, on: bool) {
        if on == w.maximized {
            return;
        }
        if on {
            w.normal = w.rect;
        }
        w.maximized = on;
        w.rect = if on { WORK.inflate(MAX_INSET) } else { w.normal };
    }

    fn pump(&mut self, e: &mut ZoneEngine) {
        while let Some((ev, h)) = self.pending_events.pop_front() {
            e.on_window_event(self, ev, h);
        }
        if self.display_changed {
            self.display_changed = false;
            e.on_display_changed(self);
        }
        if self.conditions_changed {
            self.conditions_changed = false;
            e.on_conditions_changed(self);
        }
    }

    fn advance(&mut self, e: &mut ZoneEngine, ms: i64) {
        let end = self.now_ms + ms;
        while self.now_ms < end {
            self.pump(e);
            let next_q = self.queue.iter().map(|(d, _)| *d).min();
            let next_t = self.timers.values().map(|(d, _)| *d).min();
            let next = match (next_q, next_t) {
                (Some(a), Some(b)) => a.min(b),
                (Some(a), None) => a,
                (None, Some(b)) => b,
                (None, None) => end,
            };
            self.now_ms = next.max(self.now_ms + 1).min(end);

            let due_ops: Vec<QueuedOp> = {
                let mut rest = Vec::new();
                let mut due = Vec::new();
                for (d, op) in self.queue.drain(..) {
                    if d <= self.now_ms {
                        due.push(op);
                    } else {
                        rest.push((d, op));
                    }
                }
                self.queue = rest;
                due
            };
            for op in due_ops {
                match op {
                    QueuedOp::Step { hwnd, restore, target, step } => {
                        if let Some(w) = self.windows.iter_mut().find(|w| w.handle == hwnd) {
                            let width = target.width().max(w.min.0);
                            let height = target.height().max(w.min.1);
                            if step == 0 && restore && (w.maximized || w.minimized) {
                                w.minimized = false;
                                Self::set_max_raw(w, false);
                            } else if step == 1 {
                                w.rect = RectI::from_xywh(target.left, target.top, w.rect.width(), w.rect.height());
                            } else if step == 2 {
                                w.rect = RectI::from_xywh(target.left, target.top, width, height);
                                if !w.maximized {
                                    w.normal = w.rect;
                                }
                            }
                        }
                        e.on_window_event(self, WindowEvent::GeometryChanged, hwnd);
                    }
                    QueuedOp::SetMax { hwnd, on } => {
                        if let Some(w) = self.windows.iter_mut().find(|w| w.handle == hwnd) {
                            Self::set_max_raw(w, on);
                        }
                        e.on_window_event(self, WindowEvent::GeometryChanged, hwnd);
                    }
                    QueuedOp::SetMin { hwnd, on } => {
                        if let Some(w) = self.windows.iter_mut().find(|w| w.handle == hwnd) {
                            w.minimized = on;
                        }
                        e.on_window_event(self, WindowEvent::GeometryChanged, hwnd);
                    }
                    QueuedOp::RaiseGeom(hwnd) => {
                        e.on_window_event(self, WindowEvent::GeometryChanged, hwnd);
                    }
                }
            }

            let due_timers: Vec<TimerId> = self
                .timers
                .iter()
                .filter_map(|(&id, &(d, _))| (d <= self.now_ms).then_some(id))
                .collect();
            for tid in due_timers {
                if let Some((due, interval)) = self.timers.get_mut(&tid) {
                    *due = self.now_ms + *interval as i64;
                }
                e.on_timer(tid, self);
            }
            self.pump(e);
        }
    }

    fn press(&mut self, e: &mut ZoneEngine, a: HotkeyAction) {
        e.on_hotkey(self, a);
        self.advance(e, 1000);
    }

    fn user_maximize(&mut self, e: &mut ZoneEngine, h: isize) {
        Self::set_max_raw(self.win_mut(h), true);
        e.on_window_event(self, WindowEvent::GeometryChanged, h);
        self.advance(e, 1000);
    }

    fn user_restore(&mut self, e: &mut ZoneEngine, h: isize) {
        Self::set_max_raw(self.win_mut(h), false);
        e.on_window_event(self, WindowEvent::GeometryChanged, h);
        self.advance(e, 1000);
    }

    fn user_drag(&mut self, e: &mut ZoneEngine, h: isize, x: i32, y: i32, held: KeyModifiers, via: Option<(i32, i32)>) {
        e.on_window_event(self, WindowEvent::MoveResizeStarted, h);
        let (vx, vy) = via.unwrap_or((x, y));
        for (px, py, keys) in [
            (vx, vy, held & !KeyModifiers::CONTROL),
            (vx, vy, held),
            (x, y, held),
        ] {
            self.pointer = (px, py);
            self.keys = keys;
            let w = self.win_mut(h);
            w.rect = RectI::from_xywh(px - 50, py - 10, w.rect.width(), w.rect.height());
            w.normal = w.rect;
            e.on_window_event(self, WindowEvent::GeometryChanged, h);
            self.advance(e, 60);
        }
        e.on_window_event(self, WindowEvent::MoveResizeEnded, h);
        self.keys = KeyModifiers::NONE;
        self.advance(e, 1000);
    }

    fn do_move(&mut self, hwnd: isize, r: RectI, restore: bool) -> MoveResult {
        self.moves += 1;
        let (denied, refused, min) = {
            let Some(w) = self.windows.iter().find(|w| w.handle == hwnd) else {
                return MoveResult::Failed;
            };
            (
                w.denied,
                w.refuses_always || (w.refuses_when_maximized && w.maximized && !restore),
                w.min,
            )
        };
        if denied {
            return MoveResult::AccessDenied;
        }
        if refused {
            return MoveResult::Ok;
        }
        let target = RectI::from_xywh(r.left, r.top, r.width().max(min.0), r.height().max(min.1));
        if self.latency == 0 {
            let w = self.win_mut(hwnd);
            if restore && (w.maximized || w.minimized) {
                w.minimized = false;
                Self::set_max_raw(w, false);
            }
            w.rect = target;
            if !w.maximized {
                w.normal = target;
            }
            self.queue.push((self.now_ms + 1, QueuedOp::RaiseGeom(hwnd)));
        } else {
            let mut idx = 0i64;
            if restore && (self.win(hwnd).maximized || self.win(hwnd).minimized) {
                self.queue.push((self.now_ms + self.latency + idx * 20, QueuedOp::Step { hwnd, restore: true, target, step: 0 }));
                idx += 1;
            }
            self.queue.push((self.now_ms + self.latency + idx * 20, QueuedOp::Step { hwnd, restore: false, target, step: 1 }));
            self.queue.push((self.now_ms + self.latency + (idx + 1) * 20, QueuedOp::Step { hwnd, restore: false, target, step: 2 }));
        }
        MoveResult::Ok
    }
}

impl Platform for FakePlatform {
    fn features(&self) -> PlatformFeatures { self.features }
    fn settle_delay_ms(&self) -> u32 { if self.latency == 0 { 0 } else { 150 } }
    fn start(&mut self) {}
    fn monitors(&self) -> Vec<MonitorInfo> { self.displays.clone() }
    fn monitor_from_window(&self, _hwnd: isize) -> isize { 1 }
    fn monitor_from_cursor(&self) -> isize { 1 }
    fn cursor(&self) -> (i32, i32) { self.pointer }
    fn is_modifier_down(&self, m: KeyModifiers) -> bool { self.keys.contains(m) }
    fn exclusive_fullscreen_running(&self) -> bool { self.fullscreen }
    fn foreground(&self) -> isize { if self.no_foreground { 0 } else { self.windows.first().map(|w| w.handle).unwrap_or(0) } }
    fn windows_z_order(&self) -> Vec<isize> { self.windows.iter().map(|w| w.handle).collect() }
    fn facts(&self, hwnd: isize) -> WindowFacts {
        self.windows.iter().find(|w| w.handle == hwnd).map(|w| WindowFacts {
            class_name: w.class_name.clone(),
            title: w.title.clone(),
            process_name: w.process.clone(),
            is_app_window: true,
            has_caption: w.has_caption,
            can_maximize: true,
            is_visible: !w.hidden,
            is_own_process: false,
        }).unwrap_or_default()
    }
    fn exists(&self, hwnd: isize) -> bool { self.windows.iter().any(|w| w.handle == hwnd) }
    fn is_visible(&self, hwnd: isize) -> bool { self.windows.iter().find(|w| w.handle == hwnd).is_some_and(|w| !w.hidden) }
    fn is_minimized(&self, hwnd: isize) -> bool { self.windows.iter().find(|w| w.handle == hwnd).is_some_and(|w| w.minimized) }
    fn is_maximized(&self, hwnd: isize) -> bool { self.windows.iter().find(|w| w.handle == hwnd).is_some_and(|w| w.maximized) }
    fn is_hung(&self, _hwnd: isize) -> bool { false }
    fn window_rect(&self, hwnd: isize) -> Option<RectI> { self.windows.iter().find(|w| w.handle == hwnd).map(|w| w.rect) }
    fn visible_rect(&self, hwnd: isize) -> Option<RectI> { self.windows.iter().find(|w| w.handle == hwnd).map(Self::visible_of) }
    fn normal_rect(&self, hwnd: isize, _primary: Option<&MonitorInfo>) -> Option<RectI> { self.windows.iter().find(|w| w.handle == hwnd).map(|w| w.normal) }
    fn default_max_inset(&self, _hwnd: isize, _dpi: i32) -> Thickness { MAX_INSET }
    fn set_rect(&mut self, hwnd: isize, rect: RectI, _force: bool) -> MoveResult { self.do_move(hwnd, rect, false) }
    fn place_visible(&mut self, hwnd: isize, visible: RectI) -> MoveResult {
        let has_cap = self.windows.iter().find(|w| w.handle == hwnd).is_some_and(|w| w.has_caption);
        let target = if has_cap { visible.inflate(FRAME) } else { visible };
        self.do_move(hwnd, target, true)
    }
    fn maximize(&mut self, hwnd: isize) {
        if self.latency == 0 {
            if let Some(w) = self.windows.iter_mut().find(|w| w.handle == hwnd) { Self::set_max_raw(w, true); }
            self.queue.push((self.now_ms + 1, QueuedOp::RaiseGeom(hwnd)));
        } else {
            self.queue.push((self.now_ms + self.latency, QueuedOp::SetMax { hwnd, on: true }));
        }
    }
    fn restore(&mut self, hwnd: isize) {
        if self.latency == 0 {
            if let Some(w) = self.windows.iter_mut().find(|w| w.handle == hwnd) { Self::set_max_raw(w, false); }
            self.queue.push((self.now_ms + 1, QueuedOp::RaiseGeom(hwnd)));
        } else {
            self.queue.push((self.now_ms + self.latency, QueuedOp::SetMax { hwnd, on: false }));
        }
    }
    fn unminimize(&mut self, hwnd: isize) {
        if self.latency == 0 {
            if let Some(w) = self.windows.iter_mut().find(|w| w.handle == hwnd) { w.minimized = false; }
        } else {
            self.queue.push((self.now_ms + self.latency, QueuedOp::SetMin { hwnd, on: false }));
        }
    }
    fn activate(&mut self, hwnd: isize) {
        if let Some(pos) = self.windows.iter().position(|w| w.handle == hwnd) {
            let w = self.windows.remove(pos);
            self.windows.insert(0, w);
            self.pending_events.push_back((WindowEvent::Activated, hwnd));
        }
    }
    fn set_seamless(&mut self, _hwnd: isize, _on: bool) {}
    fn zones_visible(&self) -> bool { self.zones_visible }
    fn show_zones(&mut self, _monitors: &[MonitorState], _hm: Option<&str>, _h: &[usize]) { self.zones_visible = true; }
    fn flash_zones(&mut self, _monitors: &[MonitorState], _ms: u32, _cap: Option<&str>) {}
    fn hide_zones(&mut self) { self.zones_visible = false; }
    fn show_message(&mut self, _m: &MonitorState, text: &str) { self.messages.push(text.to_string()); }
    fn show_stacks(&mut self, stacks: &[(MonitorState, usize, usize)]) { self.stacks = stacks.to_vec(); }
    fn caption_target(&self) -> isize { self.caption_target }
    fn caption_button_rect(&self, _hwnd: isize, _f: &WindowFacts, visible: RectI, _dpi: i32) -> RectI { visible }
    fn show_caption_button(&mut self, hwnd: isize, _p: &str, _r: RectI, _a: CaptionAction) { self.caption_target = hwnd; }
    fn hide_caption_button(&mut self) { self.caption_target = 0; }
    fn start_timer(&mut self, id: TimerId, interval_ms: u32) {
        self.timers.entry(id).or_insert((self.now_ms + interval_ms as i64, interval_ms));
    }
    fn stop_timer(&mut self, id: TimerId) { self.timers.remove(&id); }
    fn register_hotkey(&mut self, id: i32, hk: Hotkey) -> bool {
        if self.taken.contains(&hk) || self.hotkeys.contains_key(&id) { return false; }
        self.hotkeys.insert(id, hk);
        true
    }
    fn unregister_hotkey(&mut self, id: i32) { self.hotkeys.remove(&id); }
    fn auto_start(&self) -> bool { self.auto_start }
    fn set_auto_start(&mut self, on: bool) { self.auto_start = on; }
    fn conditions(&self) -> SystemConditions { self.conditions }
    fn background_locked(&self) -> bool { self.background_locked }
    fn read_background(&mut self) -> Result<DesktopBackground, String> {
        self.background_reads += 1;
        Ok(self.background.clone())
    }
    fn image_size(&self, file: &str) -> Option<(i32, i32)> {
        self.sizes.get(file).copied().or(Some((100, 50)))
    }
    fn compose_background(&mut self, work: &[(WallpaperPlan, String)], _stop: &AtomicBool) -> HashMap<String, ComposeFailure> {
        if let Some(reason) = self.compose_failure.clone() {
            return work.iter().map(|(p, _)| (p.monitor_id.clone(), ComposeFailure { file: String::new(), reason: reason.clone() })).collect();
        }
        if !work.is_empty() {
            self.composed.push(work.iter().map(|(p, _)| p.clone()).collect());
        }
        for (_, f) in work {
            let _ = fs::write(f, b"");
        }
        let mut fail = HashMap::new();
        for (p, _) in work {
            if let Some(bad) = p.cells.iter().find(|c| self.damaged.contains(&c.file)) {
                fail.insert(p.monitor_id.clone(), ComposeFailure { file: bad.file.clone(), reason: "abîmée".into() });
            }
        }
        fail
    }
    fn set_background(&mut self, files: &HashMap<String, String>) -> Result<(), String> {
        for (k, v) in files { self.background.images.insert(k.clone(), v.clone()); }
        Ok(())
    }
    fn restore_background(&mut self, original: &DesktopBackground) -> Result<(), String> {
        self.restored = Some(original.clone());
        self.background = original.clone();
        Ok(())
    }
}

fn start_engine(latency: i64, mode: MaximizeMode) -> (FakePlatform, ZoneEngine) {
    let mut p = FakePlatform::new(latency);
    let e = ZoneEngine::new(AppConfig { gap: 0, maximize_mode: mode, ..Default::default() }, &p);
    e.start(&mut p);
    (p, e)
}

// ── DragDetector ──

#[test]
fn drag_detector_scenarios() {
    let win = RectI::new(100, 100, 500, 400);
    let mut d = DragDetector::new();
    assert!(!d.moved(1, win, 300, 110));
    d.press(1, 300, 110);
    assert!(!d.moved(1, win, 301, 110));
    assert!(d.moved(1, win, 330, 120));
    assert!(!d.moved(1, win, 360, 120));
    // Molette ne termine pas le glisser
    d.press(4, 340, 120);
    assert_eq!(d.release(4), 0);
    assert!(d.button_down());
    assert_eq!(d.release(1), 1);
    assert_eq!(d.release(1), 0);
    assert!(!d.button_down());

    d.press(1, 900, 900);
    assert!(!d.moved(1, win, 930, 900));
}

// ── ZoneEngine (mode immédiat 0 ms et mode différé 40 ms) ──

#[test]
fn zone_maximize_zoom_toggle_drag_swap_stack_refusal() {
    for latency in [0, 40] {
        // Maximize & back
        let (mut p, mut e) = start_engine(latency, MaximizeMode::Button);
        let w = p.open(&mut e, FLOATING, "app.exe");
        p.press(&mut e, HotkeyAction::MaximizeInZone);
        assert_eq!(FakePlatform::visible_of(p.win(w)), ZONE1, "lat={latency}");
        assert!(!p.win(w).maximized);
        p.press(&mut e, HotkeyAction::MaximizeInZone);
        assert_eq!(p.win(w).rect, FLOATING);

        // Native maximize fills zone in 1 move
        let (mut p, mut e) = start_engine(latency, MaximizeMode::Native);
        let w = p.open(&mut e, FLOATING, "app.exe");
        p.user_maximize(&mut e, w);
        assert!(p.win(w).maximized);
        assert_eq!(FakePlatform::visible_of(p.win(w)), ZONE1);
        assert_eq!(p.moves, 1);
        p.user_restore(&mut e, w);
        assert_eq!(p.win(w).rect, FLOATING);

        // Zoom & back (Button & Native)
        for mode in [MaximizeMode::Button, MaximizeMode::Native] {
            let (mut p, mut e) = start_engine(latency, mode);
            let w = p.open(&mut e, FLOATING, "app.exe");
            if mode == MaximizeMode::Native { p.user_maximize(&mut e, w); } else { p.press(&mut e, HotkeyAction::MaximizeInZone); }
            p.press(&mut e, HotkeyAction::ZoomWindow);
            assert_eq!(FakePlatform::visible_of(p.win(w)), WORK);
            p.press(&mut e, HotkeyAction::ZoomWindow);
            assert_eq!(FakePlatform::visible_of(p.win(w)), ZONE1);
        }

        // Drag with Shift and Shift+Ctrl
        let (mut p, mut e) = start_engine(latency, MaximizeMode::Button);
        let w = p.open(&mut e, FLOATING, "app.exe");
        p.user_drag(&mut e, w, 1400, 200, KeyModifiers::SHIFT, None);
        assert_eq!(FakePlatform::visible_of(p.win(w)), ZONE2);
        assert!(!p.zones_visible);
        p.user_drag(&mut e, w, 1400, 200, KeyModifiers::SHIFT | KeyModifiers::CONTROL, Some((300, 200)));
        assert_eq!(FakePlatform::visible_of(p.win(w)), RectI::new(0, 0, 1920, 520));
        p.user_drag(&mut e, w, 500, 300, KeyModifiers::NONE, None);
        assert_eq!((p.win(w).rect.left, p.win(w).rect.top), (450, 290));

        // Swap
        let (mut p, mut e) = start_engine(latency, MaximizeMode::Button);
        let right = p.open(&mut e, RectI::from_xywh(1100, 80, 500, 300), "app.exe");
        p.press(&mut e, HotkeyAction::SendToZone2);
        let left = p.open(&mut e, FLOATING, "app.exe");
        p.press(&mut e, HotkeyAction::SendToZone1);
        e.on_hotkey(&mut p, HotkeyAction::SwapStart);
        e.on_swap_arrow(&mut p, Some(Direction::Right));
        p.advance(&mut e, 1000);
        assert_eq!(FakePlatform::visible_of(p.win(left)), ZONE2);
        assert_eq!(FakePlatform::visible_of(p.win(right)), ZONE1);

        // Stack & cycle
        let (mut p, mut e) = start_engine(latency, MaximizeMode::Button);
        let a = p.open(&mut e, FLOATING, "app.exe");
        p.press(&mut e, HotkeyAction::SendToZone2);
        let _b = p.open(&mut e, FLOATING, "app.exe");
        p.press(&mut e, HotkeyAction::SendToZone2);
        assert_eq!(p.stacks.len(), 1);
        assert_eq!((p.stacks[0].1, p.stacks[0].2), (1, 2));
        p.press(&mut e, HotkeyAction::CycleStack);
        assert_eq!(p.foreground(), a);

        // Refusal falls back to pseudo-maximize
        for cls in ["Chrome_WidgetWin_1", "Autre"] {
            let (mut p, mut e) = start_engine(latency, MaximizeMode::Native);
            let w = p.open(&mut e, FLOATING, "app.exe");
            p.win_mut(w).class_name = cls.into();
            p.win_mut(w).refuses_when_maximized = true;
            p.user_maximize(&mut e, w);
            assert!(!p.win(w).maximized);
            assert_eq!(FakePlatform::visible_of(p.win(w)), ZONE1);
            assert!(p.moves <= 3);
        }

        // Minimum size centered once
        let (mut p, mut e) = start_engine(latency, MaximizeMode::Native);
        let w = p.open(&mut e, FLOATING, "app.exe");
        p.win_mut(w).min = (1200, 700);
        p.user_maximize(&mut e, w);
        assert_eq!((p.win(w).rect.center_x(), p.win(w).rect.center_y()), (480.0, 260.0));
        assert_eq!((p.win(w).rect.width(), p.win(w).rect.height()), (1200, 700));
        assert_eq!(p.messages.len(), 1);

        // Denied reported once
        let (mut p, mut e) = start_engine(latency, MaximizeMode::Button);
        let w = p.open(&mut e, FLOATING, "app.exe");
        p.win_mut(w).denied = true;
        p.press(&mut e, HotkeyAction::MaximizeInZone);
        p.press(&mut e, HotkeyAction::SendToZone2);
        let notifs: Vec<_> = e.drain_events().into_iter().filter(|ev| matches!(ev, EngineEvent::Notify(_))).collect();
        assert_eq!(notifs.len(), 1);
    }
}

#[test]
fn caption_button_lifecycle_and_hotkey_fallback() {
    let (mut p, mut e) = start_engine(0, MaximizeMode::Button);
    let a = p.open(&mut e, FLOATING, "app.exe");
    let b = p.open(&mut e, FLOATING, "app.exe");
    p.advance(&mut e, 1000);
    assert_eq!(p.caption_target, b);

    p.activate(a);
    p.pump(&mut e);
    assert_eq!(p.caption_target, 0);
    p.advance(&mut e, 1000);
    assert_eq!(p.caption_target, a);

    // Concealed hides immediately
    e.on_window_event(&mut p, WindowEvent::Concealed, a);
    assert_eq!(p.caption_target, 0);
    p.win_mut(a).minimized = true;
    p.advance(&mut e, 1000);
    assert_eq!(p.caption_target, 0);

    // Pause clears caption & timers
    e.set_paused(true, &mut p);
    assert_eq!(p.caption_target, 0);
    assert!(p.timers.is_empty());

    // Hotkey fallback when already taken
    let mut p2 = FakePlatform::new(0);
    let cfg = AppConfig::default();
    p2.taken.insert(Hotkey::parse(Some(&cfg.hotkeys[&HotkeyAction::ToggleZones])).unwrap());
    let mut hm = HotkeyManager::new();
    assert_eq!(hm.register_all(&mut p2, &cfg).len(), 1);
    assert_eq!(hm.effective[&HotkeyAction::ToggleZones], "Alt+Shift+Win+Z");
    hm.suspend(&mut p2);
    assert!(p2.hotkeys.is_empty());
}

#[test]
fn displaced_window_returns_after_display_change_and_ignored_stays() {
    let (mut p, mut e) = start_engine(40, MaximizeMode::Button);
    let w = p.open(&mut e, FLOATING, "app.exe");
    p.press(&mut e, HotkeyAction::SendToZone2);
    e.on_display_changed(&mut p);
    p.win_mut(w).rect = FLOATING;
    p.win_mut(w).normal = FLOATING;
    e.on_window_event(&mut p, WindowEvent::GeometryChanged, w);
    p.advance(&mut e, 2000);
    assert_eq!(FakePlatform::visible_of(p.win(w)), ZONE2);

    let (mut p, mut e) = start_engine(0, MaximizeMode::Button);
    let obs = p.open(&mut e, FLOATING, "obs64.exe");
    p.press(&mut e, HotkeyAction::SendToZone2);
    let moves = p.moves;
    e.config.ignored_processes.push("OBS64.exe".into());
    e.forget_ignored(&mut p);
    p.press(&mut e, HotkeyAction::ToggleZones);
    p.press(&mut e, HotkeyAction::ToggleZones);
    assert_eq!(p.moves, moves);
    assert_eq!(FakePlatform::visible_of(p.win(obs)), ZONE2);
}

// ── WallpaperService ──

#[test]
fn wallpaper_service_enable_disable_release_and_slideshow() {
    let dir = std::env::temp_dir().join(format!("sector-ws-{}", uuid::Uuid::new_v4().simple()));
    let state = dir.join("wallpaper-state.json");
    let images = dir.join("images");
    let photos = dir.join("photos");
    fs::create_dir_all(&photos).unwrap();

    // Disabled touches nothing
    let (mut p, mut e) = start_engine(0, MaximizeMode::Button);
    let mut ws = WallpaperService::new(&e, &state, &images);
    ws.pictures_dir = photos.to_string_lossy().to_string();
    ws.on_state_changed(&mut e, &mut p);
    assert_eq!(p.background_reads, 0);
    assert!(p.composed.is_empty());

    // Enable -> composes & sets -> disable -> restores original
    e.config.wallpaper.enabled = true;
    ws.on_state_changed(&mut e, &mut p);
    ws.run_now(&mut e, &mut p);
    assert_eq!(p.composed.len(), 1);
    assert!(p.background.images["ECRAN"].starts_with(images.to_string_lossy().as_ref()));

    // Outside change releases control
    p.background.images.insert("ECRAN".into(), r"C:\choisie.jpg".into());
    ws.on_background_changed(&mut e, &mut p);
    assert!(ws.released());

    // Take back control & disable restores original
    ws.take_back(&mut e, &mut p);
    ws.run_now(&mut e, &mut p);
    assert!(!ws.released());
    e.config.wallpaper.enabled = false;
    ws.run_now(&mut e, &mut p);
    assert_eq!(p.background.images["ECRAN"], r"C:\origine.jpg");
    assert!(!state.exists());

    // Slideshow rotation
    for i in 1..=3 {
        fs::write(photos.join(format!("{i}.jpg")), b"").unwrap();
    }
    e.config.wallpaper.enabled = true;
    e.config.wallpaper.active_profile = "jour".into();
    e.config.wallpaper.profiles = vec![WallpaperProfile {
        name: "jour".into(),
        hotkey: None,
        surfaces: vec![WallpaperSurface {
            source: WallpaperSource::Folder,
            slideshow: WallpaperSlideshow { minutes: 10, order: WallpaperOrder::Name, ..Default::default() },
            ..Default::default()
        }],
    }];
    let mut ws2 = WallpaperService::new(&e, &state, &images);
    ws2.pictures_dir = photos.to_string_lossy().to_string();
    p.composed.clear();
    ws2.run_now(&mut e, &mut p);
    assert_eq!(p.composed.len(), 1);
    ws2.step(1, &mut e, &mut p);
    ws2.step(-1, &mut e, &mut p);
    assert_eq!(p.composed.len(), 3);

    let _ = fs::remove_dir_all(&dir);
}
