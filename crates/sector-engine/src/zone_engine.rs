use crate::log::Log;
use crate::platform::{MonitorInfo, MoveResult, Platform, PlatformFeatures, TimerId, WindowEvent};
use sector_core::{
    AppConfig, CaptionAction, CaptionButtonLogic, CaptionFacts, Direction, HotkeyAction,
    KeyModifiers, LayoutDefinition, LayoutTemplates, LiveWindow, MaximizeMode, MonitorIds,
    PlacementKind, PlacementMath, RectI, RuleAction, RuleMatcher, Snapshot, SnapshotEntry,
    SnapshotMatcher, Thickness, WindowFacts, WindowFilter, WindowRecord, WindowStateStore,
    ZoneAssignment, ZoneCalculator, ZoneNavigator, ZoneRef, ZoomRecord,
};
use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

#[derive(Debug, Clone, PartialEq)]
pub struct MonitorState {
    pub info: MonitorInfo,
    pub layout: LayoutDefinition,
    pub zones: Vec<RectI>,
}

impl MonitorState {
    pub fn id(&self) -> &str {
        &self.info.id
    }

    pub fn label(&self) -> String {
        if self.info.is_primary {
            sector_core::l::f(
                "Écran {0} — {1}×{2} (principal)",
                &[&self.info.number, &self.info.bounds.width(), &self.info.bounds.height()],
            )
        } else {
            sector_core::l::f(
                "Écran {0} — {1}×{2}",
                &[&self.info.number, &self.info.bounds.width(), &self.info.bounds.height()],
            )
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum EngineEvent {
    Notify(String),
    ConfigChanged,
    StateChanged,
    SwapModeChanged(bool),
    SnapshotRestored(String),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum ApplyResult {
    NoOp,
    Applied,
    Refused,
    Skipped,
}

enum MoveKind {
    WindowRect(RectI),
    VisibleRect(RectI),
    Maximized,
    Restored,
}

enum MoveFollowUp {
    None,
    VerifyAccepted,
    RecordLastNormal,
    ApplyFollowUp {
        before: RectI,
        target: RectI,
        force_fallback: bool,
        kind: ApplyCallback,
    },
}

#[derive(Clone)]
enum ApplyCallback {
    None,
    Fullscreen { process: String },
    MaximizeMove { zone: RectI },
}

struct PendingMove {
    kind: MoveKind,
    follow_up: MoveFollowUp,
    missed: bool,
    timer_id: u64,
}

enum DelayedAction {
    Evaluate(isize),
    ApplyRule(isize),
    SettleExpired { hwnd: isize, timer_id: u64 },
}

const CAPTION_SETTLE_MS: u32 = 300;
const SWAP_WINDOW_MS: u32 = 2500;

pub struct ZoneEngine {
    pub config: AppConfig,
    paused: bool,
    store: WindowStateStore,
    seamless: HashSet<isize>,
    caption_test_target: isize,
    monitors: Vec<MonitorState>,
    set_key: String,
    display_changing: bool,

    // Glisser en cours
    drag_hwnd: isize,
    drag_start: RectI,
    drag_was_max: bool,
    drag_is_move: Option<bool>,
    drag_mon_id: Option<String>,
    drag_anchor: Option<usize>,
    drag_sel: Vec<usize>,

    // Échange
    swap_until: Option<Instant>,

    // Bouton de légende
    caption_at: Option<(isize, RectI)>,
    caption_pending: bool,

    // Placements différés
    settling: HashMap<isize, PendingMove>,
    delayed: HashMap<u64, DelayedAction>,
    next_timer_id: u64,

    // Événements sortants
    events: Vec<EngineEvent>,

    // Horloge injectable pour les tests
    pub now_override: Option<Instant>,
}

impl ZoneEngine {
    pub fn new(config: AppConfig, platform: &impl Platform) -> Self {
        let mut engine = Self {
            config,
            paused: false,
            store: WindowStateStore::new(),
            seamless: HashSet::new(),
            caption_test_target: 0,
            monitors: Vec::new(),
            set_key: String::new(),
            display_changing: false,
            drag_hwnd: 0,
            drag_start: RectI::default(),
            drag_was_max: false,
            drag_is_move: None,
            drag_mon_id: None,
            drag_anchor: None,
            drag_sel: Vec::new(),
            swap_until: None,
            caption_at: None,
            caption_pending: false,
            settling: HashMap::new(),
            delayed: HashMap::new(),
            next_timer_id: 1,
            events: Vec::new(),
            now_override: None,
        };
        engine.refresh_monitors(platform);
        engine
    }

    fn now(&self) -> Instant {
        self.now_override.unwrap_or_else(Instant::now)
    }

    pub fn drain_events(&mut self) -> Vec<EngineEvent> {
        std::mem::take(&mut self.events)
    }

    pub fn paused(&self) -> bool {
        self.paused
    }

    pub fn set_paused(&mut self, paused: bool, platform: &mut impl Platform) {
        if self.paused == paused {
            return;
        }
        self.paused = paused;
        self.raise_state_changed(platform);
    }

    pub fn monitor_states(&self) -> &[MonitorState] {
        &self.monitors
    }

    pub fn set_key(&self) -> &str {
        &self.set_key
    }

    pub fn primary(&self) -> Option<&MonitorState> {
        self.monitors
            .iter()
            .find(|m| m.info.is_primary)
            .or_else(|| self.monitors.first())
    }

    pub fn raise_state_changed(&mut self, platform: &mut impl Platform) {
        self.refresh_caption(platform, false);
        self.events.push(EngineEvent::StateChanged);
    }

    pub fn raise_config_changed(&mut self) {
        self.events.push(EngineEvent::ConfigChanged);
    }

    fn has(platform: &impl Platform, feature: PlatformFeatures) -> bool {
        platform.features().contains(feature)
    }

    fn mode(&self, platform: &impl Platform) -> MaximizeMode {
        if self.config.maximize_mode == MaximizeMode::Native
            && !Self::has(platform, PlatformFeatures::NATIVE_MAXIMIZE_IN_ZONE)
        {
            MaximizeMode::Button
        } else {
            self.config.maximize_mode
        }
    }

    pub fn start(&self, platform: &mut impl Platform) {
        platform.start();
        Log::info(&format!(
            "Moteur démarré : {} écran(s), configuration « {} ».",
            self.monitors.len(),
            self.set_key
        ));
    }

    pub fn release_windows(&mut self, platform: &mut impl Platform) {
        let all: Vec<(isize, WindowRecord)> = self
            .store
            .all()
            .iter()
            .map(|(&h, r)| (h, r.clone()))
            .collect();
        for (h, rec) in all {
            if !platform.exists(h) || platform.is_minimized(h) {
                continue;
            }
            let Some(_) = rec.assignment else { continue };
            let Some(ms) = self.monitor_of(platform, h) else {
                continue;
            };
            if platform.is_maximized(h) {
                let inset = self.max_inset(platform, h, &rec, &ms);
                let _ = platform.set_rect(h, ms.info.work_area.inflate(inset), false);
            } else if rec.in_fullscreen {
                let _ = platform.set_rect(h, ms.info.bounds, false);
            }
        }
        let seamless: Vec<isize> = self.seamless.drain().collect();
        for h in seamless {
            if platform.exists(h) {
                platform.set_seamless(h, false);
            }
        }
    }

    fn sync_seamless(&mut self, platform: &mut impl Platform, hwnd: isize) {
        let want = Self::has(platform, PlatformFeatures::SEAMLESS)
            && self.config.gap == 0
            && self.store.try_get(hwnd).is_some_and(|r| r.assignment.is_some());
        if want == self.seamless.contains(&hwnd) {
            return;
        }
        platform.set_seamless(hwnd, want);
        if want {
            self.seamless.insert(hwnd);
        } else {
            self.seamless.remove(&hwnd);
        }
    }

    // ───────────────────────────── Minuteurs ─────────────────────────────

    pub fn on_timer(&mut self, id: TimerId, platform: &mut impl Platform) {
        match id {
            TimerId::Drag => self.update_drag(platform),
            TimerId::DisplayDebounce => {
                platform.stop_timer(TimerId::DisplayDebounce);
                self.on_display_changed_now(platform);
            }
            TimerId::StackDebounce => {
                platform.stop_timer(TimerId::StackDebounce);
                self.refresh_stacks(platform);
            }
            TimerId::Swap => self.end_swap(platform),
            TimerId::CaptionSettle => self.settle_caption(platform),
            TimerId::CaptionWatch => {
                if self.target_window(platform) != platform.caption_target() {
                    self.refresh_caption(platform, false);
                }
            }
            TimerId::Delayed(tid) => {
                platform.stop_timer(id);
                if let Some(action) = self.delayed.remove(&tid) {
                    match action {
                        DelayedAction::Evaluate(h) => {
                            if platform.exists(h) {
                                self.evaluate(platform, h);
                            }
                        }
                        DelayedAction::ApplyRule(h) => self.apply_rule_delayed(platform, h),
                        DelayedAction::SettleExpired { hwnd, timer_id } => {
                            let matches = self
                                .settling
                                .get(&hwnd)
                                .is_some_and(|m| m.timer_id == timer_id);
                            if matches
                                && let Some(mv) = self.settling.remove(&hwnd)
                            {
                                let resume = self.finish_move(platform, hwnd, mv);
                                if resume
                                    && !self.settling.contains_key(&hwnd)
                                    && !self.paused
                                {
                                    self.evaluate(platform, hwnd);
                                }
                            }
                        }
                    }
                }
            }
            TimerId::WallpaperDebounce | TimerId::WallpaperDue => {}
        }
    }

    fn delay(&mut self, platform: &mut impl Platform, ms: u32, action: DelayedAction) -> u64 {
        let id = self.next_timer_id;
        self.next_timer_id += 1;
        self.delayed.insert(id, action);
        platform.start_timer(TimerId::Delayed(id), ms);
        id
    }

    // ───────────────────────────── Moniteurs ─────────────────────────────

    pub fn refresh_monitors(&mut self, platform: &impl Platform) {
        let infos = platform.monitors();
        let id_refs: Vec<&str> = infos.iter().map(|m| m.id.as_str()).collect();
        self.set_key = MonitorIds::set_key(id_refs);
        self.monitors = infos
            .into_iter()
            .map(|i| {
                let layout = self
                    .config
                    .find_layout(&self.config.layout_id_for(&self.set_key, &i.id))
                    .unwrap_or_else(LayoutTemplates::full);
                let zones = ZoneCalculator::to_pixels(
                    &layout,
                    i.work_area,
                    ZoneCalculator::scale_gap(self.config.gap, i.dpi),
                );
                MonitorState { info: i, layout, zones }
            })
            .collect();
    }

    pub fn on_display_changed(&mut self, platform: &mut impl Platform) {
        self.display_changing = true;
        platform.stop_timer(TimerId::DisplayDebounce);
        platform.start_timer(TimerId::DisplayDebounce, 800);
    }

    fn is_displaced(&self, platform: &impl Platform, a: &ZoneAssignment) -> bool {
        platform.settle_delay_ms() > 0 && (self.display_changing || self.find(&a.monitor_id).is_none())
    }

    fn on_display_changed_now(&mut self, platform: &mut impl Platform) {
        self.display_changing = false;
        self.refresh_monitors(platform);
        Log::info(&format!(
            "Changement d'écrans : {} écran(s), configuration « {} ».",
            self.monitors.len(),
            self.set_key
        ));
        self.store.prune(|h| platform.exists(h));
        if self.config.resnap_on_display_change {
            let candidates: Vec<(isize, String)> = self
                .store
                .all()
                .iter()
                .filter_map(|(&h, r)| {
                    let a = r.assignment.as_ref()?;
                    (r.zoom.is_none() && !platform.is_minimized(h))
                        .then(|| (h, a.monitor_id.clone()))
                })
                .collect();
            for (h, mid) in candidates {
                if let Some(ms) = self.find(&mid).cloned() {
                    self.reapply_window(platform, h, &ms);
                }
            }
        }
        self.rescue_offscreen_windows(platform);
        self.invalidate_stacks(platform);
        self.raise_state_changed(platform);
    }

    pub fn find(&self, id: &str) -> Option<&MonitorState> {
        self.monitors.iter().find(|m| m.info.id == id)
    }

    fn by_handle(&mut self, platform: &impl Platform, h_mon: isize) -> Option<MonitorState> {
        if let Some(m) = self.monitors.iter().find(|x| x.info.handle == h_mon) {
            return Some(m.clone());
        }
        if h_mon != 0 {
            self.refresh_monitors(platform);
            return self.monitors.iter().find(|x| x.info.handle == h_mon).cloned();
        }
        None
    }

    fn monitor_of(&mut self, platform: &impl Platform, hwnd: isize) -> Option<MonitorState> {
        let h = platform.monitor_from_window(hwnd);
        self.by_handle(platform, h)
    }

    fn monitor_at_cursor(&mut self, platform: &impl Platform) -> Option<MonitorState> {
        let h = platform.monitor_from_cursor();
        self.by_handle(platform, h)
    }

    fn active_monitor(&mut self, platform: &impl Platform) -> Option<MonitorState> {
        let fg = self.target_window(platform);
        if fg != 0 && self.track(platform, fg).is_some() {
            self.monitor_of(platform, fg)
        } else {
            self.monitor_at_cursor(platform)
        }
    }

    pub fn has_zones(&self, m: &MonitorState) -> bool {
        !m.layout.is_full() && !self.store.is_suspended(&m.info.id)
    }

    pub fn is_suspended(&self, m: &MonitorState) -> bool {
        self.store.is_suspended(&m.info.id)
    }

    pub fn effective_zones(&self, m: &MonitorState) -> Vec<RectI> {
        if self.has_zones(m) {
            m.zones.clone()
        } else {
            vec![m.info.work_area]
        }
    }

    fn all_zone_refs(&self) -> Vec<ZoneRef> {
        self.monitors
            .iter()
            .flat_map(|m| {
                self.effective_zones(m)
                    .into_iter()
                    .enumerate()
                    .map(|(i, r)| ZoneRef::new(m.info.id.clone(), i, r))
            })
            .collect()
    }

    fn zone_union(&self, m: &MonitorState, a: &ZoneAssignment) -> RectI {
        let u = ZoneNavigator::union_of(&self.effective_zones(m), &a.zones);
        if u.is_empty() { m.info.work_area } else { u }
    }

    fn is_valid(&self, a: &ZoneAssignment, m: &MonitorState) -> bool {
        a.monitor_id == m.info.id
            && !a.zones.is_empty()
            && a.zones.iter().all(|&i| i < self.effective_zones(m).len())
    }

    // ───────────────────────────── Événements ─────────────────────────────

    pub fn on_window_event(&mut self, platform: &mut impl Platform, ev: WindowEvent, hwnd: isize) {
        if ev == WindowEvent::Destroyed {
            if self.store.remove(hwnd).is_some() {
                self.invalidate_stacks(platform);
            }
            self.seamless.remove(&hwnd);
            self.settling.remove(&hwnd);
            if hwnd == self.drag_hwnd {
                self.end_drag(platform, false);
            }
            if hwnd == platform.caption_target() || hwnd == self.caption_test_target {
                if hwnd == self.caption_test_target {
                    self.caption_test_target = 0;
                }
                self.refresh_caption(platform, false);
            }
            return;
        }
        if self.paused {
            return;
        }
        self.dispatch(platform, ev, hwnd);
        self.sync_seamless(platform, hwnd);
        if ev == WindowEvent::Activated
            || hwnd == platform.caption_target()
            || hwnd == self.target_window(platform)
        {
            let stale = ev == WindowEvent::Concealed
                || (ev == WindowEvent::Activated && hwnd != platform.foreground());
            self.refresh_caption(platform, stale);
        }
    }

    pub fn on_caption_clicked(&mut self, platform: &mut impl Platform, hwnd: isize) {
        self.toggle_zone_maximize(platform, hwnd);
    }

    pub fn on_caption_hide_requested(&mut self, platform: &mut impl Platform, process: &str) {
        if !self
            .config
            .caption_button_hidden_for
            .iter()
            .any(|p| p.eq_ignore_ascii_case(process))
        {
            self.config.caption_button_hidden_for.push(process.to_string());
        }
        Log::info(&format!("Bouton « Agrandir dans la zone » masqué pour {process}."));
        self.events.push(EngineEvent::ConfigChanged);
        self.raise_state_changed(platform);
    }

    pub fn on_conditions_changed(&mut self, platform: &mut impl Platform) {
        if platform.caption_target() != 0 || self.caption_pending {
            self.refresh_caption(platform, true);
        }
    }

    fn dispatch(&mut self, platform: &mut impl Platform, ev: WindowEvent, hwnd: isize) {
        match ev {
            WindowEvent::Activated => {
                if self.track(platform, hwnd).is_some() {
                    self.store.mark_activated(hwnd);
                    self.invalidate_stacks(platform);
                }
            }
            WindowEvent::Shown => self.on_shown(platform, hwnd),
            WindowEvent::MoveResizeStarted => self.begin_drag(platform, hwnd),
            WindowEvent::MoveResizeEnded => {
                if hwnd == self.drag_hwnd {
                    self.end_drag(platform, true);
                }
            }
            WindowEvent::Unminimized => self.evaluate(platform, hwnd),
            WindowEvent::GeometryChanged => {
                if hwnd == self.drag_hwnd {
                    self.update_drag(platform);
                } else {
                    self.evaluate(platform, hwnd);
                }
            }
            WindowEvent::Concealed | WindowEvent::Destroyed => {}
        }
    }

    fn track(&mut self, platform: &impl Platform, hwnd: isize) -> Option<WindowFacts> {
        let facts = platform.facts(hwnd);
        if !WindowFilter::is_manageable(&facts, &self.config.ignored_processes) {
            return None;
        }
        let mut newly_ignored = false;
        let ignored = {
            let rec = self.store.get_mut(hwnd);
            if !rec.ignored
                && rec.last_activated == 0
                && rec.assignment.is_none()
                && rec.last_normal_rect.is_none()
                && !rec.rule_applied
            {
                let rule = RuleMatcher::match_rule(
                    &self.config.rules,
                    &facts.process_name,
                    &facts.class_name,
                    &facts.title,
                );
                if rule.is_some_and(|r| r.action == RuleAction::Ignore) {
                    rec.ignored = true;
                    newly_ignored = true;
                }
            }
            rec.ignored
        };
        if newly_ignored {
            Log::info(&format!("Ignorée par règle : {}", self.describe(platform, hwnd)));
        }
        if ignored { None } else { Some(facts) }
    }

    // ───────────────────────────── Évaluation ─────────────────────────────

    fn evaluate(&mut self, platform: &mut impl Platform, hwnd: isize) {
        if self.is_settling(platform, hwnd) {
            return;
        }
        let Some(facts) = self.track(platform, hwnd) else {
            return;
        };
        if platform.is_minimized(hwnd) {
            return;
        }
        let Some(rect) = platform.window_rect(hwnd) else {
            return;
        };
        let Some(ms) = self.monitor_of(platform, hwnd) else {
            return;
        };

        if platform.is_maximized(hwnd) {
            let mut inset_update = None;
            if let Some(inset) = PlacementMath::measure_max_inset(rect, ms.info.work_area) {
                inset_update = Some((inset, ms.info.dpi));
            }
            let (has_zoom, has_asg, rec_snapshot) = {
                let rec = self.store.get_mut(hwnd);
                rec.in_fullscreen = false;
                if let Some((inset, dpi)) = inset_update {
                    rec.max_inset = Some(inset);
                    rec.max_inset_dpi = dpi;
                }
                (rec.zoom.is_some(), rec.assignment.is_some(), rec.clone())
            };
            if has_zoom {
                return;
            }
            if self.mode(platform) != MaximizeMode::Native || !self.has_zones(&ms) {
                if has_asg
                    && !PlacementMath::looks_natively_maximized(rect, ms.info.work_area)
                    && !self.store.is_suspended(&ms.info.id)
                {
                    self.store.get_mut(hwnd).assignment = None;
                    let inset = self.max_inset(platform, hwnd, &rec_snapshot, &ms);
                    self.apply(
                        platform,
                        hwnd,
                        rect,
                        ms.info.work_area.inflate(inset),
                        false,
                        ApplyCallback::None,
                    );
                }
                return;
            }
            let asg = self.resolve_assignment(platform, hwnd, &rec_snapshot, &ms);
            self.store.get_mut(hwnd).assignment = Some(asg.clone());
            self.maximize_into_zone(platform, hwnd, &ms, &asg, rect);
            return;
        }

        let fullscreen =
            WindowFilter::is_borderless_fullscreen(rect, ms.info.bounds, facts.has_caption, false);
        let has_zoom = self.store.get_mut(hwnd).zoom.is_some();
        if fullscreen
            && !has_zoom
            && self.config.fullscreen_in_zone
            && Self::has(platform, PlatformFeatures::FULLSCREEN_IN_ZONE)
            && self.has_zones(&ms)
            && !platform.exclusive_fullscreen_running()
        {
            let rec_snapshot = self.store.get_mut(hwnd).clone();
            let asg = self.resolve_assignment(platform, hwnd, &rec_snapshot, &ms);
            {
                let rec = self.store.get_mut(hwnd);
                rec.assignment = Some(asg.clone());
                rec.in_fullscreen = true;
            }
            let zone = self.zone_union(&ms, &asg);
            self.apply_fullscreen(platform, hwnd, rect, zone, &facts.process_name);
            return;
        }
        if fullscreen {
            return;
        }
        if let Some(rec) = self.store.try_get(hwnd)
            && rec.in_fullscreen
            && let Some(fa) = rec.assignment.as_ref()
            && let Some(fm) = self.find(&fa.monitor_id)
            && rect.nearly_equals(self.zone_union(fm, fa), 1)
        {
            return;
        }

        let drag_hwnd = self.drag_hwnd;
        let vis = if drag_hwnd != hwnd {
            platform.visible_rect(hwnd)
        } else {
            None
        };
        let has_zones = self.has_zones(&ms);
        let should_clear = if let Some(rec) = self.store.try_get(hwnd)
            && drag_hwnd != hwnd
            && !rec.pseudo_maximized
            && has_zones
            && let Some(a) = rec.assignment.as_ref()
            && !self.is_displaced(platform, a)
            && let Some(v) = vis
        {
            a.monitor_id != ms.info.id
                || ZoneNavigator::majority_zone(&ms.zones, v)
                    .is_none_or(|mz| !a.zones.contains(&mz))
        } else {
            false
        };
        {
            let rec = self.store.get_mut(hwnd);
            rec.in_fullscreen = false;
            rec.zoom = None;
            if drag_hwnd != hwnd {
                rec.last_normal_rect = Some(rect);
                if should_clear {
                    rec.assignment = None;
                }
            }
        }
        if should_clear {
            self.invalidate_stacks(platform);
        }
    }

    fn on_fullscreen_applied(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        process: &str,
        result: ApplyResult,
    ) {
        if result == ApplyResult::Applied {
            self.store.get_mut(hwnd).fullscreen_refusals = 0;
        }
        if result != ApplyResult::Refused {
            return;
        }
        let (refusals, reported) = {
            let rec = self.store.get_mut(hwnd);
            rec.in_fullscreen = false;
            rec.fullscreen_refusals += 1;
            (rec.fullscreen_refusals, rec.fullscreen_refusal_reported)
        };
        if refusals < 3 {
            self.delay(platform, 300, DelayedAction::Evaluate(hwnd));
            return;
        }
        if reported {
            return;
        }
        self.store.get_mut(hwnd).fullscreen_refusal_reported = true;
        Log::info(&format!(
            "Plein écran non limitable à la zone (l'application impose l'écran entier) : {}",
            self.describe(platform, hwnd)
        ));
        if let Some(ms) = self.monitor_of(platform, hwnd) {
            platform.show_message(
                &ms,
                &sector_core::l::f("{0} impose l'écran entier en plein écran", &[&process]),
            );
        }
    }

    fn maximize_into_zone(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        ms: &MonitorState,
        asg: &ZoneAssignment,
        current: RectI,
    ) {
        let zone = self.zone_union(ms, asg);
        if !Self::has(platform, PlatformFeatures::MOVE_MAXIMIZED) {
            let now = self.now();
            if self.store.get_mut(hwnd).limiter.try_register(now) {
                self.pseudo_maximize(platform, hwnd, zone);
            }
            return;
        }
        let rec_snapshot = self.store.get_mut(hwnd).clone();
        if rec_snapshot.refuses_maximized_move {
            self.pseudo_maximize(platform, hwnd, zone);
            return;
        }
        let inset = self.max_inset(platform, hwnd, &rec_snapshot, ms);
        self.apply(
            platform,
            hwnd,
            current,
            zone.inflate(inset),
            false,
            ApplyCallback::MaximizeMove { zone },
        );
    }

    fn on_maximize_move_result(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        zone: RectI,
        result: ApplyResult,
    ) {
        if result == ApplyResult::Applied {
            self.store.get_mut(hwnd).refusal_count = 0;
        }
        if result != ApplyResult::Refused {
            return;
        }
        let known_refuser = platform
            .facts(hwnd)
            .class_name
            .starts_with("Chrome_WidgetWin");
        let count = {
            let rec = self.store.get_mut(hwnd);
            rec.refusal_count += 1;
            rec.refusal_count
        };
        if !known_refuser && count < 2 {
            self.delay(platform, 250, DelayedAction::Evaluate(hwnd));
            return;
        }
        self.store.get_mut(hwnd).refuses_maximized_move = true;
        Log::info(&format!(
            "Refuse d'être redimensionnée une fois agrandie, pseudo-agrandissement : {}",
            self.describe(platform, hwnd)
        ));
        self.pseudo_maximize(platform, hwnd, zone);
    }

    fn pseudo_maximize(&mut self, platform: &mut impl Platform, hwnd: isize, zone: RectI) {
        let was = {
            let rec = self.store.get_mut(hwnd);
            let w = rec.pseudo_maximized;
            if !w {
                rec.pseudo_restore_rect = rec.last_normal_rect;
                rec.pseudo_maximized = true;
            }
            w
        };
        if self.place(platform, hwnd, zone, MoveFollowUp::None) == MoveResult::AccessDenied {
            if !was {
                let rec = self.store.get_mut(hwnd);
                rec.pseudo_maximized = false;
                rec.pseudo_restore_rect = None;
            }
            self.report_denied(platform, hwnd);
        }
        self.invalidate_stacks(platform);
    }

    // ───────────────────────────── Agrandir dans la zone ─────────────────────────────

    pub fn toggle_zone_maximize(&mut self, platform: &mut impl Platform, hwnd: isize) {
        if self.paused || platform.is_minimized(hwnd) {
            return;
        }
        if self.track(platform, hwnd).is_none() {
            return;
        }
        let Some(ms) = self.monitor_of(platform, hwnd) else {
            return;
        };
        let (zone_max, native_full) = self.maximize_state(platform, hwnd);
        if CaptionButtonLogic::on_click(zone_max, native_full) == CaptionAction::RestoreFloating {
            self.restore_floating(platform, hwnd);
        } else if !self.has_zones(&ms) {
            platform.show_message(&ms, &sector_core::l::t("Aucune zone sur cet écran"));
        } else {
            let rec_snapshot = self.store.get_mut(hwnd).clone();
            let asg = self.resolve_assignment(platform, hwnd, &rec_snapshot, &ms);
            self.zone_maximize(platform, hwnd, &ms, &asg);
        }
        self.invalidate_stacks(platform);
        self.refresh_caption(platform, false);
    }

    fn zone_maximize(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        ms: &MonitorState,
        asg: &ZoneAssignment,
    ) {
        let primary_info = self.primary().map(|m| m.info.clone());
        {
            let rec = self.store.get_mut(hwnd);
            if !rec.pseudo_maximized {
                let normal = if platform.is_maximized(hwnd) {
                    platform.normal_rect(hwnd, primary_info.as_ref())
                } else {
                    platform.window_rect(hwnd)
                };
                if let Some(n) = normal
                    && !n.is_empty()
                {
                    rec.last_normal_rect = Some(n);
                }
            }
            rec.assignment = Some(asg.clone());
            rec.zoom = None;
            rec.accepted_rect = None;
            rec.accepted_target = None;
        }
        let zone = self.zone_union(ms, asg);
        self.pseudo_maximize(platform, hwnd, zone);
    }

    fn maximize_state(&self, platform: &impl Platform, hwnd: isize) -> (bool, bool) {
        let zoomed = platform.is_maximized(hwnd);
        let Some(rec) = self.store.try_get(hwnd) else {
            return (false, zoomed);
        };
        let real_zone_max = zoomed
            && rec.assignment.as_ref().is_some_and(|a| {
                self.find(&a.monitor_id).is_some_and(|am| {
                    self.has_zones(am)
                        && platform
                            .visible_rect(hwnd)
                            .is_some_and(|v| v.nearly_equals(self.zone_union(am, a), 2))
                })
            });
        (rec.pseudo_maximized || real_zone_max, zoomed && !real_zone_max)
    }

    fn restore_floating(&mut self, platform: &mut impl Platform, hwnd: isize) {
        self.store.get_mut(hwnd).assignment = None;
        if platform.is_maximized(hwnd) {
            self.restore_win(platform, hwnd);
            return;
        }
        let mut back = {
            let rec = self.store.get_mut(hwnd);
            rec.pseudo_maximized = false;
            rec.pseudo_restore_rect.take()
        };
        if back.is_none_or(|b| b.is_empty())
            && let Some(cur) = platform.window_rect(hwnd)
        {
            back = Some(RectI::from_xywh(
                cur.left + cur.width() * 15 / 100,
                cur.top + cur.height() * 15 / 100,
                cur.width() * 70 / 100,
                cur.height() * 70 / 100,
            ));
        }
        let Some(b) = back.filter(|r| !r.is_empty()) else {
            return;
        };
        if self.move_to(platform, hwnd, b, MoveFollowUp::None) == MoveResult::AccessDenied {
            self.report_denied(platform, hwnd);
            return;
        }
        self.store.get_mut(hwnd).last_normal_rect = Some(b);
    }

    pub fn set_caption_test_target(&mut self, platform: &mut impl Platform, hwnd: isize) {
        self.caption_test_target = if hwnd != 0 && platform.exists(hwnd) {
            hwnd
        } else {
            0
        };
        Log::info(&format!(
            "Bouton de légende : cible de test {}.",
            if hwnd == 0 {
                "retirée".to_string()
            } else {
                self.describe(platform, hwnd)
            }
        ));
        self.refresh_caption(platform, false);
    }

    fn target_window(&self, platform: &impl Platform) -> isize {
        if self.caption_test_target != 0 {
            self.caption_test_target
        } else {
            platform.foreground()
        }
    }

    fn caption_enabled(&self, platform: &impl Platform) -> bool {
        Self::has(platform, PlatformFeatures::CAPTION_BUTTON)
            && self.mode(platform) == MaximizeMode::Button
            && !self.paused
    }

    fn refresh_caption(&mut self, platform: &mut impl Platform, stale: bool) {
        let wanted = if stale { None } else { self.wanted_caption(platform) };
        let at = wanted.as_ref().map(|w| (w.0, w.2));
        let shown = platform.caption_target() != 0;
        if !stale && at == self.caption_at && (shown || self.caption_pending) {
            if shown && let Some(w) = wanted {
                self.show_caption(platform, w);
            }
            return;
        }
        platform.hide_caption_button();
        platform.stop_timer(TimerId::CaptionWatch);
        self.caption_at = at;
        platform.stop_timer(TimerId::CaptionSettle);
        self.caption_pending = self.caption_enabled(platform) && self.drag_hwnd == 0;
        if self.caption_pending {
            platform.start_timer(TimerId::CaptionSettle, CAPTION_SETTLE_MS);
        }
    }

    fn settle_caption(&mut self, platform: &mut impl Platform) {
        platform.stop_timer(TimerId::CaptionSettle);
        self.caption_pending = false;
        if let Some(w) = self.wanted_caption(platform) {
            self.show_caption(platform, w);
        }
    }

    fn show_caption(&mut self, platform: &mut impl Platform, w: (isize, String, RectI, CaptionAction)) {
        self.caption_at = Some((w.0, w.2));
        if platform.caption_target() == 0 {
            Log::debug(&format!("Bouton de légende sur 0x{:X} : {}", w.0, w.2));
        }
        platform.show_caption_button(w.0, &w.1, w.2, w.3);
        platform.start_timer(TimerId::CaptionWatch, 100);
    }

    fn wanted_caption(&mut self, platform: &impl Platform) -> Option<(isize, String, RectI, CaptionAction)> {
        let h = self.target_window(platform);
        if !self.caption_enabled(platform) || h == 0 || h == self.drag_hwnd || !platform.exists(h) {
            return None;
        }
        let facts = self.track(platform, h)?;
        let ms = self.monitor_of(platform, h)?;
        let vis = platform.visible_rect(h)?;
        let wr = platform.window_rect(h)?;
        let zoomed = platform.is_maximized(h);
        let rec = self.store.try_get(h)?;
        let f = CaptionFacts {
            manageable: true,
            has_maximize_box: facts.can_maximize,
            minimized: platform.is_minimized(h),
            hotkey_zoomed: rec.zoom.is_some(),
            fullscreen: rec.in_fullscreen
                || WindowFilter::is_borderless_fullscreen(wr, ms.info.bounds, facts.has_caption, zoomed),
            has_zones: self.has_zones(&ms),
            paused: self.paused,
            dragging: self.drag_hwnd == h,
            hidden_for_process: self
                .config
                .caption_button_hidden_for
                .iter()
                .any(|p| p.eq_ignore_ascii_case(&facts.process_name)),
            visible_width: vis.width(),
            dpi: ms.info.dpi,
        };
        if !CaptionButtonLogic::should_show(self.mode(platform), f) {
            return None;
        }
        let (zone_max, native_full) = self.maximize_state(platform, h);
        let rect = platform.caption_button_rect(h, &facts, vis, ms.info.dpi);
        Some((
            h,
            facts.process_name,
            rect,
            CaptionButtonLogic::on_click(zone_max, native_full),
        ))
    }

    fn leave_pseudo_maximize(&mut self, platform: &mut impl Platform, hwnd: isize) {
        let back = {
            let rec = self.store.get_mut(hwnd);
            rec.pseudo_maximized = false;
            rec.pseudo_restore_rect.take()
        };
        let Some(b) = back else { return };
        let Some(cur) = platform.window_rect(hwnd) else {
            return;
        };
        if cur.width() <= 0 {
            return;
        }
        let (cx, _) = platform.cursor();
        let ratio = ((cx - cur.left) as f64 / cur.width() as f64).clamp(0.0, 1.0);
        let left = (cx as f64 - ratio * b.width() as f64).round() as i32;
        let _ = self.move_to(
            platform,
            hwnd,
            RectI::from_xywh(left, cur.top, b.width(), b.height()),
            MoveFollowUp::None,
        );
    }

    fn max_inset(&self, platform: &impl Platform, hwnd: isize, rec: &WindowRecord, ms: &MonitorState) -> Thickness {
        if let Some(t) = rec.max_inset
            && rec.max_inset_dpi == ms.info.dpi
        {
            t
        } else {
            platform.default_max_inset(hwnd, ms.info.dpi)
        }
    }

    fn resolve_assignment(
        &self,
        platform: &impl Platform,
        hwnd: isize,
        rec: &WindowRecord,
        ms: &MonitorState,
    ) -> ZoneAssignment {
        if let Some(a) = rec.assignment.as_ref()
            && self.is_valid(a, ms)
        {
            return a.clone();
        }
        let zones = self.effective_zones(ms);
        let primary_info = self.primary().map(|m| m.info.clone());
        let reference = rec
            .last_normal_rect
            .filter(|ln| ln.intersects(ms.info.work_area))
            .or_else(|| {
                platform
                    .normal_rect(hwnd, primary_info.as_ref())
                    .filter(|nr| nr.intersects(ms.info.work_area))
            });
        let idx = if let Some(r) = reference {
            ZoneNavigator::majority_zone(&zones, r).unwrap_or(0)
        } else {
            let (cx, cy) = platform.cursor();
            if ms.info.bounds.contains(cx, cy) {
                ZoneNavigator::zone_at(&zones, cx, cy).unwrap_or(0)
            } else {
                0
            }
        };
        ZoneAssignment::new(ms.info.id.clone(), vec![idx])
    }

    // ───────────────────────────── Application & Différé ─────────────────────────────

    fn apply(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        current: RectI,
        target: RectI,
        force: bool,
        callback: ApplyCallback,
    ) {
        if current.nearly_equals(target, 1) {
            self.dispatch_apply_callback(platform, hwnd, callback, ApplyResult::NoOp);
            return;
        }
        if let Some(rec) = self.store.try_get(hwnd)
            && rec.accepted_target == Some(target)
            && let Some(acc) = rec.accepted_rect
            && current.nearly_equals(acc, 1)
        {
            self.dispatch_apply_callback(platform, hwnd, callback, ApplyResult::NoOp);
            return;
        }
        if platform.is_hung(hwnd) {
            self.dispatch_apply_callback(platform, hwnd, callback, ApplyResult::Skipped);
            return;
        }
        let now = self.now();
        let allowed = self.store.get_mut(hwnd).limiter.try_register(now);
        if !allowed {
            if self.store.get_mut(hwnd).limiter.is_blocked(now) {
                Log::warn(&format!(
                    "L'application résiste au placement, pause de 5 s : {}",
                    self.describe(platform, hwnd)
                ));
            }
            self.dispatch_apply_callback(platform, hwnd, callback, ApplyResult::Skipped);
            return;
        }
        if platform.set_rect(hwnd, target, force) == MoveResult::AccessDenied {
            self.report_denied(platform, hwnd);
            self.dispatch_apply_callback(platform, hwnd, callback, ApplyResult::Skipped);
            return;
        }
        Log::debug(&format!("Placée {target} : {}", self.describe(platform, hwnd)));
        self.settle(
            platform,
            hwnd,
            MoveKind::WindowRect(target),
            MoveFollowUp::ApplyFollowUp {
                before: current,
                target,
                force_fallback: !force && matches!(callback, ApplyCallback::Fullscreen { .. }),
                kind: callback,
            },
        );
    }

    fn apply_fullscreen(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        current: RectI,
        zone: RectI,
        process: &str,
    ) {
        self.apply(
            platform,
            hwnd,
            current,
            zone,
            false,
            ApplyCallback::Fullscreen {
                process: process.to_string(),
            },
        );
    }

    fn dispatch_apply_callback(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        callback: ApplyCallback,
        result: ApplyResult,
    ) {
        match callback {
            ApplyCallback::None => {}
            ApplyCallback::Fullscreen { process } => {
                self.on_fullscreen_applied(platform, hwnd, &process, result);
            }
            ApplyCallback::MaximizeMove { zone } => {
                self.on_maximize_move_result(platform, hwnd, zone, result);
            }
        }
    }

    fn verify(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        before: RectI,
        target: RectI,
    ) -> ApplyResult {
        let Some(after) = platform.window_rect(hwnd) else {
            return ApplyResult::Applied;
        };
        if after.nearly_equals(before, 0) {
            return ApplyResult::Refused;
        }
        if after.width() > target.width() + 2 || after.height() > target.height() + 2 {
            let centered = RectI::from_xywh(
                (target.center_x() - after.width() as f64 / 2.0) as i32,
                (target.center_y() - after.height() as f64 / 2.0) as i32,
                after.width(),
                after.height(),
            );
            {
                let rec = self.store.get_mut(hwnd);
                rec.accepted_target = Some(target);
                rec.accepted_rect = Some(centered);
            }
            let _ = self.move_to(platform, hwnd, centered, MoveFollowUp::VerifyAccepted);
            Log::info(&format!(
                "Fenêtre plus grande que sa zone (taille minimale) : {}",
                self.describe(platform, hwnd)
            ));
            if let Some(m) = self.monitor_of(platform, hwnd) {
                platform.show_message(
                    &m,
                    &sector_core::l::t("Fenêtre trop grande pour la zone : centrée"),
                );
            }
        } else if platform.settle_delay_ms() > 0 && !after.nearly_equals(target, 1) {
            let rec = self.store.get_mut(hwnd);
            rec.accepted_target = Some(target);
            rec.accepted_rect = Some(after);
        }
        ApplyResult::Applied
    }

    fn move_reached(platform: &impl Platform, hwnd: isize, kind: &MoveKind) -> bool {
        match *kind {
            MoveKind::WindowRect(rect) => platform.window_rect(hwnd).is_some_and(|r| r.nearly_equals(rect, 1)),
            MoveKind::VisibleRect(visible) => {
                !platform.is_maximized(hwnd)
                    && platform.visible_rect(hwnd).is_some_and(|r| r.nearly_equals(visible, 1))
            }
            MoveKind::Maximized => platform.is_maximized(hwnd),
            MoveKind::Restored => !platform.is_maximized(hwnd),
        }
    }

    fn settle(&mut self, platform: &mut impl Platform, hwnd: isize, kind: MoveKind, follow_up: MoveFollowUp) {
        let delay_ms = platform.settle_delay_ms();
        if delay_ms == 0 {
            let _ = self.finish_move(
                platform,
                hwnd,
                PendingMove {
                    kind,
                    follow_up,
                    missed: false,
                    timer_id: 0,
                },
            );
            return;
        }
        let tid = self.next_timer_id;
        self.next_timer_id += 1;
        self.settling.insert(
            hwnd,
            PendingMove {
                kind,
                follow_up,
                missed: false,
                timer_id: tid,
            },
        );
        self.delayed
            .insert(tid, DelayedAction::SettleExpired { hwnd, timer_id: tid });
        platform.start_timer(TimerId::Delayed(tid), delay_ms);
    }

    fn finish_move(&mut self, platform: &mut impl Platform, hwnd: isize, mv: PendingMove) -> bool {
        match mv.follow_up {
            MoveFollowUp::None => true,
            MoveFollowUp::VerifyAccepted => {
                self.store.get_mut(hwnd).accepted_rect = platform.window_rect(hwnd);
                true
            }
            MoveFollowUp::RecordLastNormal => {
                self.store.get_mut(hwnd).last_normal_rect = platform.window_rect(hwnd);
                true
            }
            MoveFollowUp::ApplyFollowUp {
                before,
                target,
                force_fallback,
                kind,
            } => {
                let result = self.verify(platform, hwnd, before, target);
                if force_fallback && result == ApplyResult::Refused {
                    self.apply(platform, hwnd, before, target, true, kind);
                    return false;
                }
                self.dispatch_apply_callback(platform, hwnd, kind, result);
                result != ApplyResult::Refused
            }
        }
    }

    fn is_settling(&mut self, platform: &mut impl Platform, hwnd: isize) -> bool {
        let reached = match self.settling.get(&hwnd) {
            None => return false,
            Some(mv) => Self::move_reached(platform, hwnd, &mv.kind),
        };
        if reached {
            if let Some(mv) = self.settling.remove(&hwnd) {
                let resume = self.finish_move(platform, hwnd, mv);
                return !(resume && !self.settling.contains_key(&hwnd));
            }
            false
        } else {
            if let Some(mv) = self.settling.get_mut(&hwnd) {
                mv.missed = true;
            }
            true
        }
    }

    fn move_to(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        rect: RectI,
        follow_up: MoveFollowUp,
    ) -> MoveResult {
        let res = platform.set_rect(hwnd, rect, false);
        if res != MoveResult::AccessDenied {
            self.settle(platform, hwnd, MoveKind::WindowRect(rect), follow_up);
        }
        res
    }

    fn place(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        visible: RectI,
        follow_up: MoveFollowUp,
    ) -> MoveResult {
        let res = platform.place_visible(hwnd, visible);
        if res != MoveResult::AccessDenied {
            self.settle(platform, hwnd, MoveKind::VisibleRect(visible), follow_up);
        }
        res
    }

    fn maximize_win(&mut self, platform: &mut impl Platform, hwnd: isize) {
        platform.maximize(hwnd);
        self.settle(platform, hwnd, MoveKind::Maximized, MoveFollowUp::None);
    }

    fn restore_win(&mut self, platform: &mut impl Platform, hwnd: isize) {
        platform.restore(hwnd);
        self.settle(platform, hwnd, MoveKind::Restored, MoveFollowUp::None);
    }

    fn report_denied(&mut self, platform: &impl Platform, hwnd: isize) {
        if self.store.get_mut(hwnd).access_denied_reported {
            return;
        }
        self.store.get_mut(hwnd).access_denied_reported = true;
        let who = platform.facts(hwnd).process_name;
        Log::warn(&format!(
            "Accès refusé (fenêtre administrateur ?) : {}",
            self.describe(platform, hwnd)
        ));
        self.events.push(EngineEvent::Notify(sector_core::l::f(
            "« {0} » s'exécute en administrateur : Sector ne peut pas la déplacer. Utilisez « Démarrer en administrateur » dans le menu pour la gérer.",
            &[&who],
        )));
    }

    // ───────────────────────────── Placement ─────────────────────────────

    fn snap(
        &mut self,
        platform: &mut impl Platform,
        hwnd: isize,
        ms: &MonitorState,
        zones: &[usize],
        maximize: Option<bool>,
    ) {
        if platform.is_hung(hwnd) {
            return;
        }
        let asg = ZoneAssignment::new(ms.info.id.clone(), zones.to_vec());
        let visible = self.zone_union(ms, &asg);
        let has_zones = self.has_zones(ms);
        {
            let rec = self.store.get_mut(hwnd);
            rec.assignment = has_zones.then(|| asg.clone());
            rec.accepted_rect = None;
            rec.accepted_target = None;
            rec.zoom = None;
        }
        let is_max = platform.is_maximized(hwnd);
        let want_max = maximize.unwrap_or(is_max);
        if want_max && self.mode(platform) == MaximizeMode::Button && has_zones {
            self.zone_maximize(platform, hwnd, ms, &asg);
        } else if want_max {
            if is_max && self.monitor_of(platform, hwnd).as_ref().map(|m| m.info.id.as_str()) == Some(&ms.info.id) {
                if let Some(cur) = platform.window_rect(hwnd) {
                    if has_zones {
                        self.maximize_into_zone(platform, hwnd, ms, &asg, cur);
                    } else {
                        let rec = self.store.get_mut(hwnd).clone();
                        let inset = self.max_inset(platform, hwnd, &rec, ms);
                        self.apply(
                            platform,
                            hwnd,
                            cur,
                            ms.info.work_area.inflate(inset),
                            false,
                            ApplyCallback::None,
                        );
                    }
                }
            } else {
                if self.place(platform, hwnd, visible, MoveFollowUp::None) == MoveResult::AccessDenied {
                    self.report_denied(platform, hwnd);
                    return;
                }
                self.maximize_win(platform, hwnd);
            }
        } else if self.place(platform, hwnd, visible, MoveFollowUp::RecordLastNormal) == MoveResult::AccessDenied {
            self.report_denied(platform, hwnd);
            return;
        }
        self.invalidate_stacks(platform);
    }

    fn reapply_window(&mut self, platform: &mut impl Platform, hwnd: isize, ms: &MonitorState) {
        let Some(mut a) = self.store.try_get(hwnd).and_then(|r| r.assignment.clone()) else {
            return;
        };
        if !Self::has(platform, PlatformFeatures::FULLSCREEN_IN_ZONE)
            && let Some(full) = platform.window_rect(hwnd)
            && WindowFilter::is_borderless_fullscreen(
                full,
                ms.info.bounds,
                platform.facts(hwnd).has_caption,
                false,
            )
        {
            return;
        }
        if !self.has_zones(ms) {
            if platform.is_maximized(hwnd) {
                self.evaluate(platform, hwnd);
            } else {
                self.store.get_mut(hwnd).assignment = None;
            }
            return;
        }
        if !self.is_valid(&a, ms) {
            let vis = platform.visible_rect(hwnd).unwrap_or(ms.info.work_area);
            let idx = ZoneNavigator::majority_zone(&ms.zones, vis).unwrap_or(0);
            a = ZoneAssignment::new(ms.info.id.clone(), vec![idx]);
        }
        let in_fs = self.store.try_get(hwnd).is_some_and(|r| r.in_fullscreen);
        if platform.is_maximized(hwnd) || in_fs {
            self.store.get_mut(hwnd).assignment = Some(a.clone());
            if in_fs && let Some(cur) = platform.window_rect(hwnd) {
                let proc_name = platform.facts(hwnd).process_name;
                let zone = self.zone_union(ms, &a);
                self.apply_fullscreen(platform, hwnd, cur, zone, &proc_name);
            } else {
                self.evaluate(platform, hwnd);
            }
        } else {
            self.snap(platform, hwnd, ms, &a.zones, Some(false));
        }
    }

    fn rescue_offscreen_windows(&mut self, platform: &mut impl Platform) {
        let works: Vec<RectI> = self.monitors.iter().map(|m| m.info.work_area).collect();
        for h in platform.windows_z_order() {
            if self.track(platform, h).is_none() || platform.is_minimized(h) || platform.is_maximized(h) {
                continue;
            }
            if let Some(vis) = platform.visible_rect(h)
                && let Some(target) = PlacementMath::rescue_offscreen(vis, &works)
            {
                Log::info(&format!("Fenêtre hors écran ramenée : {}", self.describe(platform, h)));
                let _ = self.place(platform, h, target, MoveFollowUp::None);
            }
        }
    }

    // ───────────────────────────── Glisser ─────────────────────────────

    fn drag_key(&self) -> KeyModifiers {
        match self.config.drag_modifier.to_lowercase().as_str() {
            "ctrl" | "control" => KeyModifiers::CONTROL,
            "alt" => KeyModifiers::ALT,
            _ => KeyModifiers::SHIFT,
        }
    }

    fn begin_drag(&mut self, platform: &mut impl Platform, hwnd: isize) {
        if self.track(platform, hwnd).is_none() {
            return;
        }
        self.settling.remove(&hwnd);
        self.drag_hwnd = hwnd;
        self.drag_start = platform.window_rect(hwnd).unwrap_or_default();
        self.drag_was_max = platform.is_maximized(hwnd);
        self.drag_is_move = None;
        self.drag_mon_id = None;
        self.drag_anchor = None;
        self.drag_sel.clear();
        platform.start_timer(TimerId::Drag, 30);
    }

    fn update_drag(&mut self, platform: &mut impl Platform) {
        if self.drag_hwnd == 0 {
            return;
        }
        let Some(r) = platform.window_rect(self.drag_hwnd) else {
            return;
        };
        if self.drag_is_move.is_none() {
            if self.drag_was_max {
                self.drag_is_move = Some(true);
            } else if r.width() != self.drag_start.width() || r.height() != self.drag_start.height() {
                self.drag_is_move = Some(false);
            } else if r != self.drag_start {
                self.drag_is_move = Some(true);
            }
        }
        let dk = self.drag_key();
        if self.drag_is_move != Some(true) || !platform.is_modifier_down(dk) {
            if !self.drag_sel.is_empty() || platform.zones_visible() {
                self.drag_sel.clear();
                platform.hide_zones();
            }
            return;
        }
        let (cx, cy) = platform.cursor();
        let ms = self.monitor_at_cursor(platform);
        let shown: Vec<MonitorState> = self
            .monitors
            .iter()
            .filter(|m| self.has_zones(m))
            .cloned()
            .collect();
        let Some(ms) = ms.filter(|m| self.has_zones(m)) else {
            self.drag_sel.clear();
            self.drag_mon_id = None;
            platform.show_zones(&shown, None, &[]);
            return;
        };
        let z = ZoneNavigator::zone_at(&ms.zones, cx, cy).unwrap_or(0);
        if platform.is_modifier_down(KeyModifiers::CONTROL) && dk != KeyModifiers::CONTROL {
            if self.drag_anchor.is_none() || self.drag_mon_id.as_deref() != Some(&ms.info.id) {
                self.drag_anchor = Some(z);
            }
            self.drag_sel = ZoneNavigator::span_zones(&ms.zones, self.drag_anchor.unwrap_or(z), z);
        } else {
            self.drag_anchor = None;
            self.drag_sel = vec![z];
        }
        self.drag_mon_id = Some(ms.info.id.clone());
        platform.show_zones(&shown, Some(&ms.info.id), &self.drag_sel);
    }

    fn end_drag(&mut self, platform: &mut impl Platform, commit: bool) {
        platform.stop_timer(TimerId::Drag);
        let hwnd = self.drag_hwnd;
        self.drag_hwnd = 0;
        let dk = self.drag_key();
        let snap_now = commit
            && self.drag_is_move == Some(true)
            && !self.drag_sel.is_empty()
            && self.drag_mon_id.is_some()
            && platform.is_modifier_down(dk);
        platform.hide_zones();
        if hwnd == 0 || !commit || self.store.try_get(hwnd).is_none() {
            return;
        }
        if snap_now {
            let mon_id = self.drag_mon_id.clone().unwrap_or_default();
            let sel = self.drag_sel.clone();
            if let Some(ms) = self.find(&mon_id).cloned() {
                {
                    let rec = self.store.get_mut(hwnd);
                    rec.pseudo_maximized = false;
                    rec.pseudo_restore_rect = None;
                }
                self.snap(platform, hwnd, &ms, &sel, Some(false));
            }
        } else if let Some(is_move) = self.drag_is_move {
            let was_pseudo = {
                let rec = self.store.get_mut(hwnd);
                rec.assignment = None;
                rec.pseudo_maximized
            };
            if was_pseudo && is_move {
                self.leave_pseudo_maximize(platform, hwnd);
            }
            {
                let rec = self.store.get_mut(hwnd);
                rec.pseudo_maximized = false;
                rec.pseudo_restore_rect = None;
                if !platform.is_maximized(hwnd) {
                    rec.last_normal_rect = platform.window_rect(hwnd);
                }
            }
            self.invalidate_stacks(platform);
        }
    }

    // ───────────────────────────── Raccourcis ─────────────────────────────

    pub fn on_hotkey(&mut self, platform: &mut impl Platform, action: HotkeyAction) {
        if self.paused {
            return;
        }
        if let Some(i) = action.zone_index() {
            self.send_to_zone(platform, i);
            return;
        }
        match action {
            HotkeyAction::ZoomWindow => self.zoom(platform),
            HotkeyAction::ToggleZones => {
                let ms = self.active_monitor(platform);
                self.toggle_zones(platform, ms.as_ref());
            }
            HotkeyAction::MoveLeft => self.directional(platform, Direction::Left),
            HotkeyAction::MoveUp => self.directional(platform, Direction::Up),
            HotkeyAction::MoveRight => self.directional(platform, Direction::Right),
            HotkeyAction::MoveDown => self.directional(platform, Direction::Down),
            HotkeyAction::SwapStart => self.begin_swap(platform),
            HotkeyAction::NextLayout => self.cycle_layout(platform, 1),
            HotkeyAction::PreviousLayout => self.cycle_layout(platform, -1),
            HotkeyAction::CycleStack => self.cycle_stack(platform),
            HotkeyAction::ShowZones => self.show_zones(platform),
            HotkeyAction::MaximizeInZone => {
                if let Some((fh, _)) = self.foreground(platform) {
                    self.toggle_zone_maximize(platform, fh);
                }
            }
            _ => {}
        }
    }

    pub fn on_swap_arrow(&mut self, platform: &mut impl Platform, dir: Option<Direction>) {
        let active = self.swap_until.is_some_and(|u| self.now() < u);
        self.end_swap(platform);
        if active && let Some(d) = dir {
            self.swap(platform, d);
        }
    }

    fn foreground(&mut self, platform: &impl Platform) -> Option<(isize, MonitorState)> {
        let h = self.target_window(platform);
        if h == 0 || self.track(platform, h).is_none() {
            return None;
        }
        let ms = self.monitor_of(platform, h)?;
        Some((h, ms))
    }

    fn current_zone(
        &self,
        platform: &impl Platform,
        hwnd: isize,
        ms: &MonitorState,
    ) -> (MonitorState, Vec<usize>, RectI) {
        if let Some(rec) = self.store.try_get(hwnd)
            && let Some(a) = rec.assignment.as_ref()
            && let Some(am) = self.find(&a.monitor_id)
            && self.is_valid(a, am)
            && self.has_zones(am)
        {
            return (am.clone(), a.zones.clone(), self.zone_union(am, a));
        }
        let vis = platform.visible_rect(hwnd).unwrap_or(ms.info.work_area);
        let zones = self.effective_zones(ms);
        let i = ZoneNavigator::majority_zone(&zones, vis).unwrap_or(0);
        if self.has_zones(ms) {
            return (ms.clone(), vec![i], zones[i]);
        }
        let clipped = vis.intersect(ms.info.work_area);
        (
            ms.clone(),
            vec![i],
            if clipped.is_empty() { ms.info.work_area } else { clipped },
        )
    }

    fn directional(&mut self, platform: &mut impl Platform, dir: Direction) {
        if self.swap_until.is_some_and(|u| self.now() < u) {
            self.on_swap_arrow(platform, Some(dir));
            return;
        }
        let Some((h, ms)) = self.foreground(platform) else {
            return;
        };
        let cur = self.current_zone(platform, h, &ms);
        let refs = self.all_zone_refs();
        let Some(n) = ZoneNavigator::neighbor(&refs, cur.2, dir) else {
            return;
        };
        let Some(target) = self.find(&n.monitor_id).cloned() else {
            return;
        };
        self.snap(platform, h, &target, &[n.index], None);
    }

    fn send_to_zone(&mut self, platform: &mut impl Platform, index: usize) {
        let Some((h, ms)) = self.foreground(platform) else {
            return;
        };
        let zones = self.effective_zones(&ms);
        if index >= zones.len() {
            platform.show_message(
                &ms,
                &sector_core::l::f("Pas de zone {0} sur cet écran", &[&(index + 1)]),
            );
            return;
        }
        self.snap(platform, h, &ms, &[index], None);
    }

    fn zoom(&mut self, platform: &mut impl Platform) {
        let Some((h, ms)) = self.foreground(platform) else {
            return;
        };
        let existing_zoom = self.store.get_mut(h).zoom.clone();
        if let Some(z) = existing_zoom {
            self.store.get_mut(h).zoom = None;
            match z.kind {
                PlacementKind::Maximized => {
                    if let Some(a) = z.assignment {
                        self.store.get_mut(h).assignment = Some(a);
                    }
                    if platform.is_maximized(h) {
                        self.evaluate(platform, h);
                    }
                }
                PlacementKind::Fullscreen => {
                    if let Some(a) = z.assignment {
                        self.store.get_mut(h).assignment = Some(a);
                    }
                    self.evaluate(platform, h);
                }
                PlacementKind::Normal => {
                    if platform.is_maximized(h) {
                        self.restore_win(platform, h);
                    }
                    let _ = self.move_to(platform, h, z.window_rect, MoveFollowUp::None);
                    let rec = self.store.get_mut(h);
                    rec.assignment = z.assignment;
                    rec.last_normal_rect = Some(z.window_rect);
                }
            }
            platform.show_message(&ms, &sector_core::l::t("Retour dans la zone"));
            return;
        }
        let Some(wr) = platform.window_rect(h) else {
            return;
        };
        let (kind, rec_snapshot) = {
            let rec = self.store.get_mut(h);
            let k = if platform.is_maximized(h) {
                PlacementKind::Maximized
            } else if rec.in_fullscreen {
                PlacementKind::Fullscreen
            } else {
                PlacementKind::Normal
            };
            rec.zoom = Some(ZoomRecord {
                kind: k,
                window_rect: wr,
                assignment: rec.assignment.clone(),
            });
            (k, rec.clone())
        };
        match kind {
            PlacementKind::Maximized => {
                let inset = self.max_inset(platform, h, &rec_snapshot, &ms);
                let _ = self.move_to(
                    platform,
                    h,
                    ms.info.work_area.inflate(inset),
                    MoveFollowUp::None,
                );
            }
            PlacementKind::Fullscreen => {
                self.store.get_mut(h).in_fullscreen = false;
                let _ = self.move_to(platform, h, ms.info.bounds, MoveFollowUp::None);
            }
            PlacementKind::Normal => self.maximize_win(platform, h),
        }
        platform.show_message(
            &ms,
            &sector_core::l::t("Écran entier — même raccourci pour revenir"),
        );
    }

    pub fn toggle_zones(&mut self, platform: &mut impl Platform, ms: Option<&MonitorState>) {
        let Some(ms) = ms.cloned() else { return };
        if ms.layout.is_full() {
            platform.show_message(&ms, &sector_core::l::t("Aucune zone sur cet écran"));
            return;
        }
        if !self.store.is_suspended(&ms.info.id) {
            let mut saved = HashMap::new();
            let all_keys = self.store.keys();
            for h in all_keys {
                if !platform.exists(h) || platform.is_minimized(h) || !platform.is_visible(h) {
                    continue;
                }
                let Some((is_zoom, a, in_fs, pseudo_max)) = self.store.try_get(h).map(|rec| {
                    (rec.zoom.is_some(), rec.assignment.clone(), rec.in_fullscreen, rec.pseudo_maximized)
                }) else {
                    continue;
                };
                if is_zoom {
                    continue;
                }
                let Some(a) = a else {
                    continue;
                };
                if a.monitor_id != ms.info.id {
                    continue;
                }
                if self.monitor_of(platform, h).as_ref().map(|m| m.info.id.as_str()) != Some(&ms.info.id) {
                    continue;
                }
                if platform.is_maximized(h) || in_fs || pseudo_max {
                    saved.insert(h, a);
                }
            }
            let count = saved.len();
            let keys: Vec<isize> = saved.keys().copied().collect();
            self.store.suspend(ms.info.id.clone(), saved);
            for h in keys {
                let rec = self.store.get_mut(h).clone();
                if rec.pseudo_maximized && !platform.is_maximized(h) {
                    self.maximize_win(platform, h);
                } else if platform.is_maximized(h) {
                    let inset = self.max_inset(platform, h, &rec, &ms);
                    let _ = self.move_to(
                        platform,
                        h,
                        ms.info.work_area.inflate(inset),
                        MoveFollowUp::None,
                    );
                } else {
                    self.store.get_mut(h).in_fullscreen = false;
                    let _ = self.move_to(platform, h, ms.info.bounds, MoveFollowUp::None);
                }
            }
            Log::info(&format!(
                "Zones suspendues sur {} ({count} fenêtre(s) agrandie(s)).",
                ms.label()
            ));
            platform.show_message(&ms, &sector_core::l::t("Écran entier — zones suspendues"));
        } else {
            let back = self.store.resume(&ms.info.id);
            let count = back.len();
            for (h, a) in back {
                if !platform.exists(h) {
                    continue;
                }
                let pseudo = {
                    let r = self.store.get_mut(h);
                    r.assignment = Some(a.clone());
                    r.pseudo_maximized
                };
                if pseudo && platform.is_maximized(h) {
                    if let Some(pm) = self.find(&a.monitor_id).cloned() {
                        let z = self.zone_union(&pm, &a);
                        self.pseudo_maximize(platform, h, z);
                    }
                } else {
                    self.evaluate(platform, h);
                }
            }
            Log::info(&format!("Zones rétablies sur {} ({count} fenêtre(s)).", ms.label()));
            platform.show_message(
                &ms,
                &sector_core::l::f("Zones rétablies — {0}", &[&ms.layout.name]),
            );
        }
        self.invalidate_stacks(platform);
        self.raise_state_changed(platform);
    }

    fn begin_swap(&mut self, platform: &mut impl Platform) {
        let Some((_, ms)) = self.foreground(platform) else {
            return;
        };
        self.swap_until = Some(self.now() + Duration::from_millis(SWAP_WINDOW_MS as u64));
        platform.stop_timer(TimerId::Swap);
        platform.start_timer(TimerId::Swap, SWAP_WINDOW_MS);
        self.events.push(EngineEvent::SwapModeChanged(true));
        platform.show_message(&ms, &sector_core::l::t("Échanger avec… (flèche)"));
    }

    fn end_swap(&mut self, platform: &mut impl Platform) {
        platform.stop_timer(TimerId::Swap);
        if self.swap_until.take().is_some() {
            self.events.push(EngineEvent::SwapModeChanged(false));
        }
    }

    fn swap(&mut self, platform: &mut impl Platform, dir: Direction) {
        let Some((h, ms)) = self.foreground(platform) else {
            return;
        };
        let cur = self.current_zone(platform, h, &ms);
        let refs = self.all_zone_refs();
        let Some(n) = ZoneNavigator::neighbor(&refs, cur.2, dir) else {
            return;
        };
        let Some(target) = self.find(&n.monitor_id).cloned() else {
            return;
        };
        let target_idx = n.index;
        let mut other = 0;
        for w in platform.windows_z_order() {
            if w == h || self.track(platform, w).is_none() || platform.is_minimized(w) {
                continue;
            }
            if self.monitor_of(platform, w).as_ref().map(|m| m.info.id.as_str()) != Some(&target.info.id) {
                continue;
            }
            let matches = if let Some(a) = self.store.try_get(w).and_then(|r| r.assignment.as_ref()) {
                a.monitor_id == target.info.id && a.zones.contains(&target_idx)
            } else {
                self.has_zones(&target)
                    && platform
                        .visible_rect(w)
                        .and_then(|v| ZoneNavigator::majority_zone(&target.zones, v))
                        == Some(target_idx)
            };
            if matches {
                other = w;
                break;
            }
        }
        self.snap(platform, h, &target, &[target_idx], None);
        if other != 0 {
            self.snap(platform, other, &cur.0, &cur.1, None);
        }
        platform.show_message(
            &target,
            &if other != 0 {
                sector_core::l::t("Fenêtres échangées")
            } else {
                sector_core::l::t("Déplacée (zone vide)")
            },
        );
    }

    fn cycle_stack(&mut self, platform: &mut impl Platform) {
        let Some((h, ms)) = self.foreground(platform) else {
            return;
        };
        let Some(a) = self.store.try_get(h).and_then(|r| r.assignment.clone()) else {
            platform.show_message(&ms, &sector_core::l::t("Fenêtre hors zone"));
            return;
        };
        let list: Vec<isize> = self
            .store
            .windows_in_zone(&a.monitor_id, a.zones[0])
            .into_iter()
            .filter(|&w| platform.exists(w) && platform.is_visible(w) && !platform.is_minimized(w))
            .collect();
        if list.len() < 2 {
            platform.show_message(&ms, &sector_core::l::t("Une seule fenêtre dans cette zone"));
            return;
        }
        if let Some(&next) = list.last() {
            platform.activate(next);
            platform.show_message(&ms, &sector_core::l::f("Pile : {0} fenêtres", &[&list.len()]));
        }
    }

    fn show_zones(&mut self, platform: &mut impl Platform) {
        let shown: Vec<MonitorState> = self
            .monitors
            .iter()
            .filter(|m| self.has_zones(m))
            .cloned()
            .collect();
        if shown.is_empty() {
            if let Some(m) = self.active_monitor(platform) {
                platform.show_message(&m, &sector_core::l::t("Aucune zone active"));
            }
            return;
        }
        platform.flash_zones(&shown, 1500, None);
    }

    // ───────────────────────────── Dispositions ─────────────────────────────

    fn cycle_layout(&mut self, platform: &mut impl Platform, delta: isize) {
        let Some(ms) = self.active_monitor(platform) else {
            return;
        };
        let all = self.config.all_layouts();
        if all.is_empty() {
            return;
        }
        let i = all.iter().position(|l| l.id == ms.layout.id).unwrap_or(0) as isize;
        let next = &all[((i + delta).rem_euclid(all.len() as isize)) as usize];
        self.set_layout(platform, &ms, &next.id.clone());
    }

    pub fn set_layout(&mut self, platform: &mut impl Platform, ms: &MonitorState, layout_id: &str) {
        self.config.set_layout(&self.set_key, &ms.info.id, layout_id);
        self.events.push(EngineEvent::ConfigChanged);
        let back = self.store.resume(&ms.info.id);
        self.apply_config_change(platform);
        let Some(fresh) = self.find(&ms.info.id).cloned() else {
            return;
        };
        if self.has_zones(&fresh) {
            for h in back.keys().copied() {
                if let Some(rec) = self.store.try_get(h)
                    && rec.pseudo_maximized
                    && rec.zoom.is_none()
                    && let Some(a) = rec.assignment.clone()
                    && platform.is_maximized(h)
                {
                    let z = self.zone_union(&fresh, &a);
                    self.pseudo_maximize(platform, h, z);
                }
            }
            platform.flash_zones(std::slice::from_ref(&fresh), 900, Some(&fresh.layout.name));
        } else {
            platform.show_message(&fresh, &fresh.layout.name);
        }
        Log::info(&format!(
            "Disposition « {} » sur {}.",
            fresh.layout.name,
            fresh.label()
        ));
    }

    pub fn apply_config_change(&mut self, platform: &mut impl Platform) {
        self.forget_ignored(platform);
        self.refresh_monitors(platform);
        let candidates: Vec<(isize, String)> = self
            .store
            .all()
            .iter()
            .filter_map(|(&h, r)| {
                let a = r.assignment.as_ref()?;
                (r.zoom.is_none() && platform.exists(h) && !platform.is_minimized(h))
                    .then(|| (h, a.monitor_id.clone()))
            })
            .collect();
        for (h, mid) in candidates {
            if let Some(m) = self.find(&mid).cloned() {
                self.reapply_window(platform, h, &m);
            }
        }
        self.invalidate_stacks(platform);
        self.raise_state_changed(platform);
    }

    pub fn forget_ignored(&mut self, platform: &mut impl Platform) {
        for h in self.store.keys() {
            if !WindowFilter::is_ignored(&platform.facts(h), &self.config.ignored_processes) {
                continue;
            }
            self.store.remove(h);
            self.settling.remove(&h);
            self.sync_seamless(platform, h);
        }
        self.invalidate_stacks(platform);
    }

    pub fn flash_monitor(&self, platform: &mut impl Platform, ms: &MonitorState) {
        if self.has_zones(ms) {
            platform.flash_zones(std::slice::from_ref(ms), 1200, Some(&ms.layout.name));
        } else {
            platform.show_message(ms, &ms.layout.name);
        }
    }

    // ───────────────────────────── Règles ─────────────────────────────

    fn on_shown(&mut self, platform: &mut impl Platform, hwnd: isize) {
        if self.track(platform, hwnd).is_none() {
            return;
        }
        self.evaluate(platform, hwnd);
        let already = self.store.get_mut(hwnd).rule_applied;
        if already || self.config.rules.is_empty() {
            return;
        }
        self.store.get_mut(hwnd).rule_applied = true;
        self.delay(platform, 300, DelayedAction::ApplyRule(hwnd));
    }

    fn apply_rule_delayed(&mut self, platform: &mut impl Platform, hwnd: isize) {
        if !platform.exists(hwnd) {
            return;
        }
        let Some(f) = self.track(platform, hwnd) else {
            return;
        };
        let Some(rule) = RuleMatcher::match_rule(
            &self.config.rules,
            &f.process_name,
            &f.class_name,
            &f.title,
        )
        .cloned() else {
            return;
        };
        if rule.action != RuleAction::Zone {
            return;
        }
        let Some(ms) = self
            .monitors
            .iter()
            .find(|m| m.info.number == rule.monitor)
            .or_else(|| self.primary())
            .cloned()
        else {
            return;
        };
        let count = self.effective_zones(&ms).len();
        let mut zones: Vec<usize> = rule
            .zones
            .iter()
            .filter_map(|&z| (z >= 1).then_some((z - 1) as usize))
            .filter(|&z| z < count)
            .collect();
        if zones.is_empty() {
            zones.push(0);
        }
        Log::info(&format!(
            "Règle appliquée ({} → écran {}, zones {:?}) : {}",
            rule.process,
            ms.info.number,
            zones,
            self.describe(platform, hwnd)
        ));
        self.snap(
            platform,
            hwnd,
            &ms,
            &zones,
            rule.maximize.then_some(true),
        );
    }

    fn describe(&self, platform: &impl Platform, hwnd: isize) -> String {
        let f = platform.facts(hwnd);
        let title = if f.title.chars().count() <= 40 {
            f.title
        } else {
            format!("{}…", f.title.chars().take(40).collect::<String>())
        };
        format!("0x{hwnd:X} {} « {title} »", f.process_name)
    }

    // ───────────────────────────── Instantanés ─────────────────────────────

    fn managed_windows(&mut self, platform: &impl Platform, include_minimized: bool) -> Vec<isize> {
        platform
            .windows_z_order()
            .into_iter()
            .filter(|&h| {
                self.track(platform, h).is_some()
                    && (include_minimized || !platform.is_minimized(h))
            })
            .collect()
    }

    pub fn capture_snapshot(&mut self, platform: &impl Platform, name: &str) -> Snapshot {
        let mut snap = Snapshot {
            name: name.to_string(),
            hotkey: None,
            entries: Vec::new(),
        };
        let mut windows = self.managed_windows(platform, false);
        windows.reverse();
        let mode = self.mode(platform);
        for h in windows {
            let f = platform.facts(h);
            let Some(ms) = self.monitor_of(platform, h) else {
                continue;
            };
            let (pseudo_max, assignment) = {
                let rec = self.store.get_mut(h);
                (rec.pseudo_maximized, rec.assignment.clone())
            };
            let max = platform.is_maximized(h) || pseudo_max;
            let full = platform.is_maximized(h) && !pseudo_max && mode != MaximizeMode::Native;
            let zones = if !full
                && let Some(a) = assignment.as_ref()
                && a.monitor_id == ms.info.id
                && self.has_zones(&ms)
                && self.is_valid(a, &ms)
            {
                a.zones.clone()
            } else {
                Vec::new()
            };
            let rect = if zones.is_empty() && !max {
                platform.visible_rect(h)
            } else {
                None
            };
            snap.entries.push(SnapshotEntry {
                process: f.process_name,
                class_name: f.class_name,
                title: f.title,
                monitor_id: ms.info.id.clone(),
                zones,
                maximized: max,
                rect,
            });
        }
        snap
    }

    pub fn restore_snapshot(&mut self, platform: &mut impl Platform, snap: &Snapshot) -> usize {
        let live: Vec<LiveWindow> = self
            .managed_windows(platform, true)
            .into_iter()
            .map(|h| {
                let f = platform.facts(h);
                LiveWindow {
                    handle: h,
                    process: f.process_name,
                    class_name: f.class_name,
                    title: f.title,
                }
            })
            .collect();
        let matches: Vec<(SnapshotEntry, isize)> = SnapshotMatcher::match_entries(&snap.entries, &live)
            .into_iter()
            .map(|(e, w)| (e.clone(), w.handle))
            .collect();
        let mode = self.mode(platform);
        let mut n = 0usize;
        for (e, h) in matches {
            let Some(ms) = self.find(&e.monitor_id).or_else(|| self.primary()).cloned() else {
                continue;
            };
            if platform.is_minimized(h) {
                platform.unminimize(h);
            }
            if !e.zones.is_empty()
                && self.has_zones(&ms)
                && e.zones.iter().all(|&z| z < ms.zones.len())
            {
                self.snap(platform, h, &ms, &e.zones, Some(e.maximized));
            } else if e.maximized && mode != MaximizeMode::Native {
                {
                    let rec = self.store.get_mut(h);
                    rec.assignment = None;
                    rec.pseudo_maximized = false;
                    rec.pseudo_restore_rect = None;
                }
                if !platform.is_maximized(h)
                    || self.monitor_of(platform, h).as_ref().map(|m| m.info.id.as_str()) != Some(&ms.info.id)
                {
                    let _ = self.place(platform, h, ms.info.work_area, MoveFollowUp::None);
                    self.maximize_win(platform, h);
                }
            } else if e.maximized {
                let vis = platform.visible_rect(h).unwrap_or(ms.info.work_area);
                let z = ZoneNavigator::majority_zone(&self.effective_zones(&ms), vis).unwrap_or(0);
                self.snap(platform, h, &ms, &[z], Some(true));
            } else if let Some(r) = e.rect {
                self.store.get_mut(h).assignment = None;
                let _ = self.place(platform, h, r, MoveFollowUp::None);
            }
            n += 1;
        }
        if let Some(am) = self.active_monitor(platform) {
            platform.show_message(
                &am,
                &sector_core::l::f(
                    "Espace « {0} » : {1} fenêtre(s) replacée(s)",
                    &[&snap.name, &n],
                ),
            );
        }
        Log::info(&format!(
            "Instantané « {} » restauré : {n}/{}.",
            snap.name,
            snap.entries.len()
        ));
        self.events.push(EngineEvent::SnapshotRestored(snap.name.clone()));
        n
    }

    // ───────────────────────────── Piles ─────────────────────────────

    fn invalidate_stacks(&self, platform: &mut impl Platform) {
        platform.stop_timer(TimerId::StackDebounce);
        platform.start_timer(TimerId::StackDebounce, 250);
    }

    fn refresh_stacks(&self, platform: &mut impl Platform) {
        if self.paused {
            platform.show_stacks(&[]);
            return;
        }
        let mut stacks = Vec::new();
        for ms in &self.monitors {
            if !self.has_zones(ms) {
                continue;
            }
            for z in 0..ms.zones.len() {
                let list: Vec<isize> = self
                    .store
                    .windows_in_zone(&ms.info.id, z)
                    .into_iter()
                    .filter(|&w| platform.exists(w) && platform.is_visible(w) && !platform.is_minimized(w))
                    .collect();
                if list.iter().any(|&w| self.store.try_get(w).is_some_and(|r| r.in_fullscreen)) {
                    continue;
                }
                if list.len() >= 2 {
                    stacks.push((ms.clone(), z, list.len()));
                }
            }
        }
        platform.show_stacks(&stacks);
    }

    pub fn show_message(&mut self, platform: &mut impl Platform, text: &str) {
        if let Some(m) = self.active_monitor(platform) {
            platform.show_message(&m, text);
        }
    }

    pub fn store(&self) -> &WindowStateStore {
        &self.store
    }

    pub fn store_mut(&mut self) -> &mut WindowStateStore {
        &mut self.store
    }
}
