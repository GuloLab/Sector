use crate::geometry::RectI;
use crate::i18n;
use serde::{Deserialize, Serialize};

/// Rectangle normalisé (0..1) relatif à la zone de travail d'un moniteur.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct NormRect {
    pub x: f64,
    pub y: f64,
    pub w: f64,
    pub h: f64,
}

impl NormRect {
    pub const fn new(x: f64, y: f64, w: f64, h: f64) -> Self {
        Self { x, y, w, h }
    }

    pub fn right(&self) -> f64 {
        self.x + self.w
    }

    pub fn bottom(&self) -> f64 {
        self.y + self.h
    }
}

/// Disposition : liste ordonnée de zones (la zone n°1 est la première).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct LayoutDefinition {
    pub id: String,
    pub name: String,
    pub zones: Vec<NormRect>,
}

impl LayoutDefinition {
    pub const FULL_ID: &'static str = "full";

    pub fn new(id: impl Into<String>, name: impl Into<String>, zones: Vec<NormRect>) -> Self {
        Self {
            id: id.into(),
            name: name.into(),
            zones,
        }
    }

    pub fn is_full(&self) -> bool {
        self.zones.len() <= 1 && (self.zones.is_empty() || is_whole(&self.zones[0]))
    }

    pub fn validate(&self) -> Vec<String> {
        let mut errors = Vec::new();
        if self.zones.is_empty() {
            errors.push(i18n::t("aucune zone"));
        }
        for i in 0..self.zones.len() {
            let z = self.zones[i];
            if z.w <= 0.0 || z.h <= 0.0 {
                errors.push(i18n::f("zone {0} vide", &[&(i + 1)]));
            }
            if z.x < -1e-9 || z.y < -1e-9 || z.right() > 1.0 + 1e-9 || z.bottom() > 1.0 + 1e-9 {
                errors.push(i18n::f("zone {0} hors limites", &[&(i + 1)]));
            }
            for (j, o) in self.zones.iter().enumerate().skip(i + 1) {
                let ix = z.right().min(o.right()) - z.x.max(o.x);
                let iy = z.bottom().min(o.bottom()) - z.y.max(o.y);
                if ix > 1e-6 && iy > 1e-6 {
                    errors.push(i18n::f("zones {0} et {1} se chevauchent", &[&(i + 1), &(j + 1)]));
                }
            }
        }
        errors
    }
}

fn is_whole(r: &NormRect) -> bool {
    r.x <= 1e-9 && r.y <= 1e-9 && r.right() >= 1.0 - 1e-9 && r.bottom() >= 1.0 - 1e-9
}

pub struct LayoutTemplates;

impl LayoutTemplates {
    pub fn full() -> LayoutDefinition {
        LayoutDefinition::new(
            LayoutDefinition::FULL_ID,
            i18n::t("Écran entier"),
            vec![NormRect::new(0.0, 0.0, 1.0, 1.0)],
        )
    }

    pub fn all() -> Vec<LayoutDefinition> {
        vec![
            Self::full(),
            Self::columns("cols2", i18n::t("2 colonnes"), 2),
            Self::columns("cols3", i18n::t("3 colonnes"), 3),
            Self::grid("grid2x2", i18n::t("4 quarts (2×2)"), 2, 2),
            Self::rows("rows2", i18n::t("2 lignes"), 2),
            LayoutDefinition::new(
                "main-stack",
                i18n::t("1 principale + 2 empilées"),
                vec![
                    NormRect::new(0.0, 0.0, 0.6, 1.0),
                    NormRect::new(0.6, 0.0, 0.4, 0.5),
                    NormRect::new(0.6, 0.5, 0.4, 0.5),
                ],
            ),
            LayoutDefinition::new(
                "center",
                i18n::t("Centrale large (25/50/25)"),
                vec![
                    NormRect::new(0.0, 0.0, 0.25, 1.0),
                    NormRect::new(0.25, 0.0, 0.5, 1.0),
                    NormRect::new(0.75, 0.0, 0.25, 1.0),
                ],
            ),
            Self::grid("grid3x2", i18n::t("6 zones (3×2)"), 3, 2),
        ]
    }

    pub fn find(id: &str) -> Option<LayoutDefinition> {
        Self::all().into_iter().find(|l| l.id == id)
    }

    pub fn columns(id: impl Into<String>, name: impl Into<String>, n: usize) -> LayoutDefinition {
        let zones = (0..n)
            .map(|i| NormRect::new(i as f64 / n as f64, 0.0, 1.0 / n as f64, 1.0))
            .collect();
        LayoutDefinition::new(id, name, zones)
    }

    pub fn rows(id: impl Into<String>, name: impl Into<String>, n: usize) -> LayoutDefinition {
        let zones = (0..n)
            .map(|i| NormRect::new(0.0, i as f64 / n as f64, 1.0, 1.0 / n as f64))
            .collect();
        LayoutDefinition::new(id, name, zones)
    }

    pub fn grid(id: impl Into<String>, name: impl Into<String>, cols: usize, rows: usize) -> LayoutDefinition {
        let mut zones = Vec::with_capacity(cols * rows);
        for r in 0..rows {
            for c in 0..cols {
                zones.push(NormRect::new(
                    c as f64 / cols as f64,
                    r as f64 / rows as f64,
                    1.0 / cols as f64,
                    1.0 / rows as f64,
                ));
            }
        }
        LayoutDefinition::new(id, name, zones)
    }
}

pub struct ZoneCalculator;

impl ZoneCalculator {
    pub fn to_pixels(layout: &LayoutDefinition, work_area: RectI, gap_px: i32) -> Vec<RectI> {
        let gap = gap_px.max(0);
        let half = gap / 2;
        let rest = gap - half;
        let mut result = Vec::with_capacity(layout.zones.len());
        for z in &layout.zones {
            let mut l = edge(work_area.left, work_area.width(), z.x);
            let mut t = edge(work_area.top, work_area.height(), z.y);
            let mut r = edge(work_area.left, work_area.width(), z.right());
            let mut b = edge(work_area.top, work_area.height(), z.bottom());
            l += if is_outer(z.x) { gap } else { rest };
            t += if is_outer(z.y) { gap } else { rest };
            r -= if is_outer(1.0 - z.right()) { gap } else { half };
            b -= if is_outer(1.0 - z.bottom()) { gap } else { half };
            if r - l < 1 {
                let c = (l + r) / 2;
                l = c;
                r = c + 1;
            }
            if b - t < 1 {
                let c = (t + b) / 2;
                t = c;
                b = c + 1;
            }
            result.push(RectI::new(l, t, r, b));
        }
        result
    }

    pub fn scale_gap(gap_at_96: i32, dpi: i32) -> i32 {
        (gap_at_96 as f64 * dpi as f64 / 96.0).round() as i32
    }
}

fn edge(origin: i32, size: i32, frac: f64) -> i32 {
    origin + (size as f64 * frac).round() as i32
}

fn is_outer(distance_to_border: f64) -> bool {
    distance_to_border <= 1e-6
}
