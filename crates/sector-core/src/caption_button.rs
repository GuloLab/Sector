use crate::config::MaximizeMode;
use crate::geometry::RectI;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CaptionStyle {
    Standard,
    ChromiumApp,
    ChromiumBrowser,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CaptionAction {
    ZoneMaximize,
    RestoreFloating,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct CaptionFacts {
    pub manageable: bool,
    pub has_maximize_box: bool,
    pub minimized: bool,
    pub hotkey_zoomed: bool,
    pub fullscreen: bool,
    pub has_zones: bool,
    pub paused: bool,
    pub dragging: bool,
    pub hidden_for_process: bool,
    pub visible_width: i32,
    pub dpi: i32,
}

pub struct CaptionButtonLogic;

const STANDARD_GROUP_96: i32 = 140;
const CHROMIUM_GROUP_96: i32 = 137;
const STANDARD_HEIGHT_96: i32 = 30;
const CHROMIUM_APP_HEIGHT_96: i32 = 34;
const CHROMIUM_BROWSER_HEIGHT_96: i32 = 40;

const BROWSERS: &[&str] = &[
    "chrome.exe",
    "msedge.exe",
    "brave.exe",
    "vivaldi.exe",
    "opera.exe",
    "chromium.exe",
    "thorium.exe",
    "arc.exe",
];

impl CaptionButtonLogic {
    pub const BUTTON_WIDTH_96: i32 = 46;

    pub fn style_of(class_name: &str, process_name: &str) -> CaptionStyle {
        if !class_name.starts_with("Chrome_WidgetWin") {
            CaptionStyle::Standard
        } else if BROWSERS.iter().any(|b| b.eq_ignore_ascii_case(process_name)) {
            CaptionStyle::ChromiumBrowser
        } else {
            CaptionStyle::ChromiumApp
        }
    }

    pub fn scale(px96: i32, dpi: i32) -> i32 {
        let d = if dpi <= 0 { 96 } else { dpi };
        (px96 as f64 * d as f64 / 96.0).round() as i32
    }

    pub fn should_show(mode: MaximizeMode, f: CaptionFacts) -> bool {
        mode == MaximizeMode::Button
            && f.manageable
            && f.has_maximize_box
            && !f.minimized
            && !f.hotkey_zoomed
            && !f.fullscreen
            && f.has_zones
            && !f.paused
            && !f.dragging
            && !f.hidden_for_process
            && f.visible_width >= 6 * Self::scale(Self::BUTTON_WIDTH_96, f.dpi)
    }

    pub fn place(
        visible: RectI,
        dwm_buttons: Option<RectI>,
        style: CaptionStyle,
        dpi: i32,
        border: i32,
        mirrored: bool,
    ) -> RectI {
        let chromium = style != CaptionStyle::Standard;
        let w = Self::scale(Self::BUTTON_WIDTH_96, dpi);
        let group = Self::scale(if chromium { CHROMIUM_GROUP_96 } else { STANDARD_GROUP_96 }, dpi);
        let (mut right, top, bottom) = if !chromium
            && let Some(d) = dwm_buttons
            && d.width() >= 2 * w
            && d.height() > 0
            && d.right > visible.left
            && d.right <= visible.right + 2
        {
            (
                d.right - Self::scale(STANDARD_GROUP_96, dpi),
                d.top.max(visible.top + border),
                d.bottom,
            )
        } else {
            let h96 = match style {
                CaptionStyle::ChromiumBrowser => CHROMIUM_BROWSER_HEIGHT_96,
                CaptionStyle::ChromiumApp => CHROMIUM_APP_HEIGHT_96,
                CaptionStyle::Standard => STANDARD_HEIGHT_96,
            };
            (visible.right - group, visible.top + border, visible.top + Self::scale(h96, dpi))
        };
        if mirrored {
            right = visible.left + group + w;
        }
        RectI::new(right - w, top, right, bottom.max(top + 1))
    }

    pub fn backdrop(pixels: &[(u8, u8, u8)]) -> ((u8, u8, u8), bool) {
        if pixels.is_empty() {
            return ((0, 0, 0), false);
        }
        let median = |f: fn(&(u8, u8, u8)) -> u8| -> u8 {
            let mut vals: Vec<u8> = pixels.iter().map(f).collect();
            vals.sort_unstable();
            vals[vals.len() / 2]
        };
        let m = (median(|p| p.0), median(|p| p.1), median(|p| p.2));
        let other = pixels
            .iter()
            .filter(|p| {
                let dr = (p.0 as i32 - m.0 as i32).abs();
                let dg = (p.1 as i32 - m.1 as i32).abs();
                let db = (p.2 as i32 - m.2 as i32).abs();
                dr.max(dg).max(db) > 40
            })
            .count();
        (m, other * 100 > pixels.len())
    }

    pub fn on_click(zone_maximized: bool, natively_maximized: bool) -> CaptionAction {
        if zone_maximized && !natively_maximized {
            CaptionAction::RestoreFloating
        } else {
            CaptionAction::ZoneMaximize
        }
    }
}
