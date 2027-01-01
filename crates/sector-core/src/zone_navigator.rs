use crate::geometry::{Direction, RectI};

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ZoneRef {
    pub monitor_id: String,
    pub index: usize,
    pub rect: RectI,
}

impl ZoneRef {
    pub fn new(monitor_id: impl Into<String>, index: usize, rect: RectI) -> Self {
        Self {
            monitor_id: monitor_id.into(),
            index,
            rect,
        }
    }
}

pub struct ZoneNavigator;

impl ZoneNavigator {
    pub fn majority_zone(zones: &[RectI], rect: RectI) -> Option<usize> {
        if zones.is_empty() {
            return None;
        }
        let mut best: Option<usize> = None;
        let mut best_area = 0i64;
        for (i, z) in zones.iter().enumerate() {
            let a = z.intersect(rect).area();
            if a > best_area {
                best_area = a;
                best = Some(i);
            }
        }
        best.or_else(|| Self::nearest_zone(zones, rect.center_x(), rect.center_y()))
    }

    pub fn zone_at(zones: &[RectI], x: i32, y: i32) -> Option<usize> {
        zones
            .iter()
            .position(|z| z.contains(x, y))
            .or_else(|| Self::nearest_zone(zones, x as f64, y as f64))
    }

    pub fn nearest_zone(zones: &[RectI], x: f64, y: f64) -> Option<usize> {
        let mut best = None;
        let mut best_d = f64::MAX;
        for (i, z) in zones.iter().enumerate() {
            let dx = (z.left as f64 - x).max(0.0).max(x - z.right as f64);
            let dy = (z.top as f64 - y).max(0.0).max(y - z.bottom as f64);
            let d = dx * dx + dy * dy;
            if d < best_d {
                best_d = d;
                best = Some(i);
            }
        }
        best
    }

    pub fn neighbor(all: &[ZoneRef], current: RectI, dir: Direction) -> Option<&ZoneRef> {
        let mut best: Option<&ZoneRef> = None;
        let mut best_score = (i32::MAX, i64::MAX, i64::MAX, f64::MAX);
        for z in all {
            let r = z.rect;
            if r.nearly_equals(current, 0) {
                continue;
            }
            let ahead = match dir {
                Direction::Right => r.center_x() > current.center_x() + 0.5 && r.right > current.right,
                Direction::Left => r.center_x() < current.center_x() - 0.5 && r.left < current.left,
                Direction::Down => r.center_y() > current.center_y() + 0.5 && r.bottom > current.bottom,
                Direction::Up => r.center_y() < current.center_y() - 0.5 && r.top < current.top,
            };
            if !ahead {
                continue;
            }
            let horizontal = matches!(dir, Direction::Left | Direction::Right);
            let overlap = if horizontal {
                r.bottom.min(current.bottom) - r.top.max(current.top)
            } else {
                r.right.min(current.right) - r.left.max(current.left)
            } as i64;
            let edge = match dir {
                Direction::Right => r.left - current.right,
                Direction::Left => current.left - r.right,
                Direction::Down => r.top - current.bottom,
                Direction::Up => current.top - r.bottom,
            }
            .max(0) as i64;
            let perp = if horizontal {
                (r.center_y() - current.center_y()).abs()
            } else {
                (r.center_x() - current.center_x()).abs()
            };
            let score = (if overlap > 0 { 0 } else { 1 }, edge, -overlap.max(0), perp);
            let better = best.is_none()
                || (score.0, score.1, score.2) < (best_score.0, best_score.1, best_score.2)
                || ((score.0, score.1, score.2) == (best_score.0, best_score.1, best_score.2)
                    && score.3 < best_score.3);
            if better {
                best = Some(z);
                best_score = score;
            }
        }
        best
    }

    pub fn span_zones(zones: &[RectI], anchor: usize, current: usize) -> Vec<usize> {
        if anchor >= zones.len() || current >= zones.len() {
            return if current < zones.len() { vec![current] } else { Vec::new() };
        }
        let b = zones[anchor].union(zones[current]);
        zones
            .iter()
            .enumerate()
            .filter_map(|(i, z)| (b.intersect(*z).area() * 2 > z.area()).then_some(i))
            .collect()
    }

    pub fn union_of(zones: &[RectI], indices: &[usize]) -> RectI {
        let mut u = RectI::default();
        for &i in indices {
            if let Some(&z) = zones.get(i) {
                u = u.union(z);
            }
        }
        u
    }
}
