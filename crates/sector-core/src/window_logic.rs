use crate::config::{SnapshotEntry, WindowRule};
use crate::geometry::{RectI, Thickness};

#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct WindowFacts {
    pub class_name: String,
    pub title: String,
    pub process_name: String,
    pub is_app_window: bool,
    pub has_caption: bool,
    pub can_maximize: bool,
    pub is_visible: bool,
    pub is_own_process: bool,
}

pub struct WindowStyles;

const SHELL_CLASSES: &[&str] = &[
    "Shell_TrayWnd",
    "Shell_SecondaryTrayWnd",
    "Progman",
    "WorkerW",
    "Windows.UI.Core.CoreWindow",
    "XamlExplorerHostIslandWindow",
    "TopLevelWindowForOverflowXamlIsland",
    "NotifyIconOverflowWindow",
    "ForegroundStaging",
    "MultitaskingViewFrame",
    "TaskListThumbnailWnd",
    "#32768",
    "#32770_Tooltip",
    "tooltips_class32",
    "SysShadow",
    "Shell_InputSwitchTopLevelWindow",
    "TaskManagerWindow_Overlay",
];

impl WindowStyles {
    pub const WS_CAPTION: u32 = 0x00C0_0000;
    pub const WS_THICKFRAME: u32 = 0x0004_0000;
    pub const WS_MAXIMIZEBOX: u32 = 0x0001_0000;
    pub const WS_POPUP: u32 = 0x8000_0000;
    pub const WS_CHILD: u32 = 0x4000_0000;
    pub const WS_DISABLED: u32 = 0x0800_0000;
    pub const WS_EX_TOOLWINDOW: u32 = 0x0000_0080;
    pub const WS_EX_APPWINDOW: u32 = 0x0004_0000;
    pub const WS_EX_NOACTIVATE: u32 = 0x0800_0000;
    pub const WS_EX_TOPMOST: u32 = 0x0000_0008;
    pub const WS_EX_TRANSPARENT: u32 = 0x0000_0020;

    #[allow(clippy::too_many_arguments)]
    pub fn to_facts(
        class_name: impl Into<String>,
        title: impl Into<String>,
        process_name: impl Into<String>,
        style: u32,
        ex_style: u32,
        has_owner: bool,
        visible: bool,
        cloaked: bool,
        own_process: bool,
    ) -> WindowFacts {
        let class_name = class_name.into();
        let is_app_window = is_app_window(&class_name, style, ex_style, has_owner);
        WindowFacts {
            class_name,
            title: title.into(),
            process_name: process_name.into(),
            is_app_window,
            has_caption: (style & Self::WS_CAPTION) == Self::WS_CAPTION,
            can_maximize: (style & Self::WS_MAXIMIZEBOX) != 0,
            is_visible: visible && !cloaked,
            is_own_process: own_process,
        }
    }
}

fn is_app_window(class_name: &str, style: u32, ex_style: u32, has_owner: bool) -> bool {
    if (style & WindowStyles::WS_CHILD) != 0 {
        return false;
    }
    if (ex_style & WindowStyles::WS_EX_TOOLWINDOW) != 0
        && (ex_style & WindowStyles::WS_EX_APPWINDOW) == 0
    {
        return false;
    }
    if (ex_style & WindowStyles::WS_EX_NOACTIVATE) != 0 {
        return false;
    }
    if has_owner && (ex_style & WindowStyles::WS_EX_APPWINDOW) == 0 {
        return false;
    }
    if SHELL_CLASSES.iter().any(|s| s.eq_ignore_ascii_case(class_name)) {
        return false;
    }
    if (ex_style & WindowStyles::WS_EX_TRANSPARENT) != 0 {
        return false;
    }
    (style & WindowStyles::WS_DISABLED) == 0
}

pub struct WindowFilter;

impl WindowFilter {
    pub fn is_manageable(f: &WindowFacts, ignored_processes: &[String]) -> bool {
        !f.is_own_process && f.is_visible && f.is_app_window && !Self::is_ignored(f, ignored_processes)
    }

    pub fn is_ignored(f: &WindowFacts, ignored_processes: &[String]) -> bool {
        ignored_processes
            .iter()
            .any(|p| p.eq_ignore_ascii_case(&f.process_name))
    }

    pub fn is_borderless_fullscreen(
        window_rect: RectI,
        monitor_rect: RectI,
        has_caption: bool,
        maximized: bool,
    ) -> bool {
        !maximized && !has_caption && window_rect.nearly_equals(monitor_rect, 2)
    }
}

pub struct PlacementMath;

impl PlacementMath {
    pub const MAX_PLAUSIBLE_INSET: i32 = 48;

    pub fn measure_max_inset(window_rect: RectI, work_area: RectI) -> Option<Thickness> {
        let t = Thickness::between(window_rect, work_area);
        if t.left < 0 || t.top < 0 || t.right < 0 || t.bottom < 0 {
            return None;
        }
        t.is_within(Self::MAX_PLAUSIBLE_INSET).then_some(t)
    }

    pub const fn window_rect_for_visible(visible_target: RectI, invisible_margins: Thickness) -> RectI {
        visible_target.inflate(invisible_margins)
    }

    pub fn looks_natively_maximized(window_rect: RectI, work_area: RectI) -> bool {
        Self::measure_max_inset(window_rect, work_area).is_some()
    }

    pub fn rescue_offscreen(window: RectI, work_areas: &[RectI]) -> Option<RectI> {
        for &wa in work_areas {
            let i = window.intersect(wa);
            if i.width() >= 64 && i.height() >= 32 {
                return None;
            }
        }
        let target = *work_areas.first()?;
        let w = window.width().min(target.width());
        let h = window.height().min(target.height());
        let x = target.left + (target.width() - w) / 2;
        let y = target.top + (target.height() - h) / 2;
        Some(RectI::from_xywh(x, y, w, h))
    }
}

pub struct MonitorIds;

impl MonitorIds {
    pub fn normalize(device_path: &str) -> String {
        let mut s = device_path.trim();
        let prefix = r"\\?\DISPLAY#";
        if s.len() >= prefix.len() && s[..prefix.len()].eq_ignore_ascii_case(prefix) {
            s = &s[prefix.len()..];
        }
        if let Some(brace) = s.find("#{") {
            s = &s[..brace];
        }
        s.to_string()
    }

    pub fn set_key<'a>(monitor_ids: impl IntoIterator<Item = &'a str>) -> String {
        let mut ids: Vec<&str> = monitor_ids.into_iter().collect();
        ids.sort_unstable();
        ids.join("|")
    }
}

pub struct RuleMatcher;

impl RuleMatcher {
    pub fn match_rule<'a>(
        rules: &'a [WindowRule],
        process_name: &str,
        class_name: &str,
        title: &str,
    ) -> Option<&'a WindowRule> {
        let title_low = title.to_lowercase();
        rules.iter().find(|r| {
            r.process.eq_ignore_ascii_case(process_name)
                && r.class_name
                    .as_deref()
                    .filter(|c| !c.is_empty())
                    .is_none_or(|c| c.eq_ignore_ascii_case(class_name))
                && r.title_contains
                    .as_deref()
                    .filter(|t| !t.is_empty())
                    .is_none_or(|t| title_low.contains(&t.to_lowercase()))
        })
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct LiveWindow {
    pub handle: isize,
    pub process: String,
    pub class_name: String,
    pub title: String,
}

pub struct SnapshotMatcher;

impl SnapshotMatcher {
    pub fn match_entries<'a>(
        entries: &'a [SnapshotEntry],
        live: &'a [LiveWindow],
    ) -> Vec<(&'a SnapshotEntry, &'a LiveWindow)> {
        let mut used = std::collections::HashSet::new();
        let mut result = Vec::new();
        let mut pending = Vec::new();
        for e in entries {
            if let Some(w) = live
                .iter()
                .find(|l| !used.contains(&l.handle) && same_app(e, l) && l.title == e.title)
            {
                used.insert(w.handle);
                result.push((e, w));
            } else {
                pending.push(e);
            }
        }
        for e in pending {
            if let Some(w) = live
                .iter()
                .find(|l| !used.contains(&l.handle) && same_app(e, l))
            {
                used.insert(w.handle);
                result.push((e, w));
            }
        }
        result
    }
}

fn same_app(e: &SnapshotEntry, l: &LiveWindow) -> bool {
    e.process.eq_ignore_ascii_case(&l.process) && e.class_name == l.class_name
}
