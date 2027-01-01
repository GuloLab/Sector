use crate::geometry::{RectI, Thickness};
use std::collections::{HashMap, VecDeque};
use std::time::{Duration, Instant};

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ZoneAssignment {
    pub monitor_id: String,
    pub zones: Vec<usize>,
}

impl ZoneAssignment {
    pub fn new(monitor_id: impl Into<String>, zones: Vec<usize>) -> Self {
        Self {
            monitor_id: monitor_id.into(),
            zones,
        }
    }

    pub fn same_as(&self, o: Option<&ZoneAssignment>) -> bool {
        matches!(o, Some(other) if self.monitor_id == other.monitor_id && self.zones == other.zones)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PlacementKind {
    Normal,
    Maximized,
    Fullscreen,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ZoomRecord {
    pub kind: PlacementKind,
    pub window_rect: RectI,
    pub assignment: Option<ZoneAssignment>,
}

#[derive(Debug, Clone, Default)]
pub struct WindowRecord {
    pub assignment: Option<ZoneAssignment>,
    pub last_normal_rect: Option<RectI>,
    pub max_inset: Option<Thickness>,
    pub max_inset_dpi: i32,
    pub zoom: Option<ZoomRecord>,
    pub in_fullscreen: bool,
    pub accepted_rect: Option<RectI>,
    pub accepted_target: Option<RectI>,
    pub refuses_maximized_move: bool,
    pub refusal_count: u32,
    pub fullscreen_refusal_reported: bool,
    pub fullscreen_refusals: u32,
    pub pseudo_maximized: bool,
    pub pseudo_restore_rect: Option<RectI>,
    pub ignored: bool,
    pub limiter: FightLimiter,
    pub last_activated: u64,
    pub rule_applied: bool,
    pub access_denied_reported: bool,
}

#[derive(Debug, Default)]
pub struct WindowStateStore {
    windows: HashMap<isize, WindowRecord>,
    suspended: HashMap<String, HashMap<isize, ZoneAssignment>>,
    activation_counter: u64,
}

impl WindowStateStore {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn get_mut(&mut self, hwnd: isize) -> &mut WindowRecord {
        self.windows.entry(hwnd).or_default()
    }

    pub fn try_get(&self, hwnd: isize) -> Option<&WindowRecord> {
        self.windows.get(&hwnd)
    }

    pub fn try_get_mut(&mut self, hwnd: isize) -> Option<&mut WindowRecord> {
        self.windows.get_mut(&hwnd)
    }

    pub fn remove(&mut self, hwnd: isize) -> Option<WindowRecord> {
        for s in self.suspended.values_mut() {
            s.remove(&hwnd);
        }
        self.windows.remove(&hwnd)
    }

    pub fn all(&self) -> &HashMap<isize, WindowRecord> {
        &self.windows
    }

    pub fn keys(&self) -> Vec<isize> {
        self.windows.keys().copied().collect()
    }

    pub fn mark_activated(&mut self, hwnd: isize) {
        self.activation_counter += 1;
        let count = self.activation_counter;
        self.get_mut(hwnd).last_activated = count;
    }

    pub fn windows_in_zone(&self, monitor_id: &str, zone: usize) -> Vec<isize> {
        let mut items: Vec<(isize, u64)> = self
            .windows
            .iter()
            .filter_map(|(&h, r)| {
                let a = r.assignment.as_ref()?;
                (a.monitor_id == monitor_id && a.zones.contains(&zone))
                    .then_some((h, r.last_activated))
            })
            .collect();
        items.sort_unstable_by_key(|a| std::cmp::Reverse(a.1));
        items.into_iter().map(|(h, _)| h).collect()
    }

    pub fn is_suspended(&self, monitor_id: &str) -> bool {
        self.suspended.contains_key(monitor_id)
    }

    pub fn suspend(&mut self, monitor_id: impl Into<String>, zone_maximized: HashMap<isize, ZoneAssignment>) {
        self.suspended.insert(monitor_id.into(), zone_maximized);
    }

    pub fn resume(&mut self, monitor_id: &str) -> HashMap<isize, ZoneAssignment> {
        let Some(saved) = self.suspended.remove(monitor_id) else {
            return HashMap::new();
        };
        saved
            .into_iter()
            .filter(|(h, _)| self.windows.contains_key(h))
            .collect()
    }

    pub fn prune(&mut self, mut is_alive: impl FnMut(isize) -> bool) -> usize {
        let dead: Vec<isize> = self.windows.keys().copied().filter(|&h| !is_alive(h)).collect();
        for &h in &dead {
            self.remove(h);
        }
        dead.len()
    }
}

/// Limiteur anti-combat : au-delà de `MAX_CORRECTIONS` corrections dans `WINDOW`, pause de `COOLDOWN`.
#[derive(Debug, Clone, Default)]
pub struct FightLimiter {
    hits: VecDeque<Instant>,
    blocked_until: Option<Instant>,
}

impl FightLimiter {
    pub const MAX_CORRECTIONS: usize = 6;
    pub const WINDOW: Duration = Duration::from_secs(2);
    pub const COOLDOWN: Duration = Duration::from_secs(5);

    pub fn is_blocked(&self, now: Instant) -> bool {
        self.blocked_until.is_some_and(|until| now < until)
    }

    pub fn try_register(&mut self, now: Instant) -> bool {
        if self.is_blocked(now) {
            return false;
        }
        while let Some(&front) = self.hits.front() {
            if now.saturating_duration_since(front) > Self::WINDOW {
                self.hits.pop_front();
            } else {
                break;
            }
        }
        if self.hits.len() >= Self::MAX_CORRECTIONS {
            self.blocked_until = Some(now + Self::COOLDOWN);
            self.hits.clear();
            return false;
        }
        self.hits.push_back(now);
        true
    }
}
