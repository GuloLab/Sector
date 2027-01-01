use serde::{Deserialize, Serialize};
use std::fmt;

/// Rectangle entier en pixels physiques (bords exclusifs à droite et en bas, comme Win32).
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RectI {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

impl RectI {
    pub const fn new(left: i32, top: i32, right: i32, bottom: i32) -> Self {
        Self { left, top, right, bottom }
    }

    pub const fn from_xywh(x: i32, y: i32, w: i32, h: i32) -> Self {
        Self {
            left: x,
            top: y,
            right: x + w,
            bottom: y + h,
        }
    }

    pub const fn width(&self) -> i32 {
        self.right - self.left
    }

    pub const fn height(&self) -> i32 {
        self.bottom - self.top
    }

    pub const fn is_empty(&self) -> bool {
        self.width() <= 0 || self.height() <= 0
    }

    pub fn center_x(&self) -> f64 {
        (self.left as f64 + self.right as f64) / 2.0
    }

    pub fn center_y(&self) -> f64 {
        (self.top as f64 + self.bottom as f64) / 2.0
    }

    pub fn area(&self) -> i64 {
        if self.is_empty() {
            0
        } else {
            self.width() as i64 * self.height() as i64
        }
    }

    pub const fn contains(&self, x: i32, y: i32) -> bool {
        x >= self.left && x < self.right && y >= self.top && y < self.bottom
    }

    pub fn intersect(&self, o: RectI) -> RectI {
        let r = RectI::new(
            self.left.max(o.left),
            self.top.max(o.top),
            self.right.min(o.right),
            self.bottom.min(o.bottom),
        );
        if r.is_empty() { RectI::default() } else { r }
    }

    pub fn union(&self, o: RectI) -> RectI {
        if self.is_empty() {
            o
        } else if o.is_empty() {
            *self
        } else {
            RectI::new(
                self.left.min(o.left),
                self.top.min(o.top),
                self.right.max(o.right),
                self.bottom.max(o.bottom),
            )
        }
    }

    pub fn intersects(&self, o: RectI) -> bool {
        !self.intersect(o).is_empty()
    }

    /// Agrandit chaque côté de la marge donnée (valeurs positives = vers l'extérieur).
    pub const fn inflate(&self, t: Thickness) -> RectI {
        RectI::new(
            self.left - t.left,
            self.top - t.top,
            self.right + t.right,
            self.bottom + t.bottom,
        )
    }

    pub const fn offset(&self, dx: i32, dy: i32) -> RectI {
        RectI::new(self.left + dx, self.top + dy, self.right + dx, self.bottom + dy)
    }

    /// Égalité à une tolérance près (en pixels) sur chaque bord.
    pub fn nearly_equals(&self, o: RectI, tolerance: i32) -> bool {
        (self.left - o.left).abs() <= tolerance
            && (self.top - o.top).abs() <= tolerance
            && (self.right - o.right).abs() <= tolerance
            && (self.bottom - o.bottom).abs() <= tolerance
    }
}

impl fmt::Display for RectI {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "[{},{} {}x{}]", self.left, self.top, self.width(), self.height())
    }
}

/// Rectangle flottant (toile des fonds d'écran).
#[derive(Debug, Clone, Copy, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RectD {
    pub x: f64,
    pub y: f64,
    pub w: f64,
    pub h: f64,
}

impl RectD {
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

/// Épaisseurs par côté (marges invisibles d'une fenêtre, par exemple).
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Thickness {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

impl Thickness {
    pub const fn new(left: i32, top: i32, right: i32, bottom: i32) -> Self {
        Self { left, top, right, bottom }
    }

    pub const fn between(outer: RectI, inner: RectI) -> Self {
        Self::new(
            inner.left - outer.left,
            inner.top - outer.top,
            outer.right - inner.right,
            outer.bottom - inner.bottom,
        )
    }

    pub fn clamp_non_negative(&self) -> Self {
        Self::new(
            self.left.max(0),
            self.top.max(0),
            self.right.max(0),
            self.bottom.max(0),
        )
    }

    pub const fn is_within(&self, max: i32) -> bool {
        self.left <= max && self.top <= max && self.right <= max && self.bottom <= max
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
pub enum Direction {
    Left,
    Up,
    Right,
    Down,
}
