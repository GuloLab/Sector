use crate::geometry::Direction;
use crate::layouts::NormRect;

const MIN_SIZE: f64 = 0.05;
const SNAP: f64 = 0.01;
const EPS: f64 = 1e-6;

#[derive(Debug, Default)]
pub struct LayoutDraft {
    zones: Vec<NormRect>,
    history: Vec<Vec<NormRect>>,
    edge: Option<(bool, f64)>,
}

impl LayoutDraft {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn zones(&self) -> &[NormRect] {
        &self.zones
    }

    pub fn dragging_edge(&self) -> bool {
        self.edge.is_some()
    }

    pub fn load(&mut self, zones: impl IntoIterator<Item = NormRect>) {
        self.history.clear();
        self.edge = None;
        self.zones = zones.into_iter().collect();
    }

    pub fn undo(&mut self) -> bool {
        if let Some(prev) = self.history.pop() {
            self.zones = prev;
            true
        } else {
            false
        }
    }

    pub fn reset(&mut self) {
        self.push();
        self.zones = vec![NormRect::new(0.0, 0.0, 1.0, 1.0)];
    }

    pub fn zone_at(&self, x: f64, y: f64) -> Option<usize> {
        self.zones
            .iter()
            .position(|z| x >= z.x && x < z.right() && y >= z.y && y < z.bottom())
    }

    pub fn edge_at(&self, x: f64, y: f64, tol_x: f64, tol_y: f64) -> Option<(bool, f64)> {
        for z in &self.zones {
            if y >= z.y && y <= z.bottom() {
                for v in [z.x, z.right()] {
                    if v > EPS && v < 1.0 - EPS && (x - v).abs() <= tol_x {
                        return Some((true, v));
                    }
                }
            }
            if x >= z.x && x <= z.right() {
                for v in [z.y, z.bottom()] {
                    if v > EPS && v < 1.0 - EPS && (y - v).abs() <= tol_y {
                        return Some((false, v));
                    }
                }
            }
        }
        None
    }

    pub fn split(&mut self, x: f64, y: f64, horizontal: bool) -> bool {
        let Some(i) = self.zone_at(x, y) else {
            return true;
        };
        let z = self.zones[i];
        let at = snap_value(if horizontal { y } else { x });
        let (start, end) = if horizontal {
            (z.y, z.bottom())
        } else {
            (z.x, z.right())
        };
        if at - start < MIN_SIZE - EPS || end - at < MIN_SIZE - EPS {
            return false;
        }
        self.push();
        if horizontal {
            self.zones[i] = NormRect { h: at - z.y, ..z };
            self.zones.insert(i + 1, NormRect::new(z.x, at, z.w, z.bottom() - at));
        } else {
            self.zones[i] = NormRect { w: at - z.x, ..z };
            self.zones.insert(i + 1, NormRect::new(at, z.y, z.right() - at, z.h));
        }
        self.renumber();
        true
    }

    pub fn begin_edge(&mut self, edge: (bool, f64)) {
        self.push();
        self.edge = Some(edge);
    }

    pub fn end_edge(&mut self) {
        self.edge = None;
    }

    pub fn move_edge(&mut self, x: f64, y: f64) -> bool {
        let Some((vertical, from)) = self.edge else {
            return false;
        };
        let to = snap_value(if vertical { x } else { y });
        if (to - from).abs() < EPS || to <= EPS || to >= 1.0 - EPS {
            return false;
        }
        for z in &self.zones {
            let (start, end) = if vertical {
                (z.x, z.right())
            } else {
                (z.y, z.bottom())
            };
            if (start - from).abs() < EPS && end - to < MIN_SIZE - EPS {
                return false;
            }
            if (end - from).abs() < EPS && to - start < MIN_SIZE - EPS {
                return false;
            }
        }
        for z in &mut self.zones {
            if vertical {
                if (z.x - from).abs() < EPS {
                    let right = z.right();
                    z.x = to;
                    z.w = right - to;
                } else if (z.right() - from).abs() < EPS {
                    z.w = to - z.x;
                }
            } else if (z.y - from).abs() < EPS {
                let bottom = z.bottom();
                z.y = to;
                z.h = bottom - to;
            } else if (z.bottom() - from).abs() < EPS {
                z.h = to - z.y;
            }
        }
        self.edge = Some((vertical, to));
        true
    }

    pub fn merge_candidate(&self, i: usize, d: Direction) -> Option<usize> {
        let z = self.zones.get(i)?;
        let eq = |a: f64, b: f64| (a - b).abs() < EPS;
        self.zones.iter().enumerate().find_map(|(idx, o)| {
            if idx == i {
                return None;
            }
            let ok = match d {
                Direction::Left => eq(o.right(), z.x) && eq(o.y, z.y) && eq(o.h, z.h),
                Direction::Right => eq(o.x, z.right()) && eq(o.y, z.y) && eq(o.h, z.h),
                Direction::Up => eq(o.bottom(), z.y) && eq(o.x, z.x) && eq(o.w, z.w),
                Direction::Down => eq(o.y, z.bottom()) && eq(o.x, z.x) && eq(o.w, z.w),
            };
            ok.then_some(idx)
        })
    }

    pub fn merge(&mut self, i: usize, j: usize) {
        if i == j || i >= self.zones.len() || j >= self.zones.len() {
            return;
        }
        self.push();
        let a = self.zones[i];
        let b = self.zones[j];
        let l = a.x.min(b.x);
        let t = a.y.min(b.y);
        let r = a.right().max(b.right());
        let btm = a.bottom().max(b.bottom());
        self.zones[i.min(j)] = NormRect::new(l, t, r - l, btm - t);
        self.zones.remove(i.max(j));
        self.renumber();
    }

    fn push(&mut self) {
        self.history.push(self.zones.clone());
    }

    fn renumber(&mut self) {
        self.zones.sort_by(|a, b| {
            let ay = (a.y * 10000.0).round();
            let by = (b.y * 10000.0).round();
            ay.total_cmp(&by)
                .then_with(|| (a.x * 10000.0).round().total_cmp(&(b.x * 10000.0).round()))
        });
    }
}

fn snap_value(v: f64) -> f64 {
    (v / SNAP).round() * SNAP
}
