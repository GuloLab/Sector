use sector_core::{RectI, Thickness};

/// Déduit le début et la fin d'un glisser là où le système ne les signale pas (X11).
#[derive(Debug, Default)]
pub struct DragDetector {
    press: Option<(i32, i32, i32)>,
    window: isize,
}

const MIN_MOVE: i32 = 3;
const GRIP: Thickness = Thickness::new(16, 16, 16, 16);

impl DragDetector {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn window(&self) -> isize {
        self.window
    }

    pub fn button_down(&self) -> bool {
        self.press.is_some()
    }

    pub fn press(&mut self, button: i32, x: i32, y: i32) {
        if self.press.is_none() {
            self.press = Some((button, x, y));
        }
    }

    pub fn release(&mut self, button: i32) -> isize {
        if self.press.map(|p| p.0) != Some(button) {
            return 0;
        }
        let w = self.window;
        self.window = 0;
        self.press = None;
        w
    }

    pub fn forget(&mut self, window: isize) {
        if self.window == window {
            self.window = 0;
        }
    }

    pub fn moved(&mut self, window: isize, before: RectI, x: i32, y: i32) -> bool {
        let Some((_, px, py)) = self.press else {
            return false;
        };
        if self.window != 0 {
            return false;
        }
        if (x - px).abs() < MIN_MOVE && (y - py).abs() < MIN_MOVE {
            return false;
        }
        if !before.inflate(GRIP).contains(px, py) {
            return false;
        }
        self.window = window;
        true
    }
}
