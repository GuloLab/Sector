use sector_core::{
    CaptionAction, Hotkey, KeyModifiers, RectI, Thickness, WallpaperFit, WallpaperPlan, WindowFacts,
};
use bitflags::bitflags;
use serde::{Deserialize, Serialize};
use std::collections::HashMap;
use std::sync::atomic::AtomicBool;
use crate::zone_engine::MonitorState;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum WindowEvent {
    Activated,
    Shown,
    Concealed,
    Destroyed,
    Unminimized,
    GeometryChanged,
    MoveResizeStarted,
    MoveResizeEnded,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum MoveResult {
    Ok,
    Failed,
    AccessDenied,
}

bitflags! {
    #[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
    pub struct PlatformFeatures: u32 {
        const NONE = 0;
        const ELEVATION = 1;
        const FULLSCREEN_IN_ZONE = 2;
        const CAPTION_BUTTON = 4;
        const SEAMLESS = 8;
        const NATIVE_MAXIMIZE_IN_ZONE = 16;
        const MOVE_MAXIMIZED = 32;
        const WALLPAPER = 64;
        const ALL = Self::ELEVATION.bits()
            | Self::FULLSCREEN_IN_ZONE.bits()
            | Self::CAPTION_BUTTON.bits()
            | Self::SEAMLESS.bits()
            | Self::NATIVE_MAXIMIZE_IN_ZONE.bits()
            | Self::MOVE_MAXIMIZED.bits()
            | Self::WALLPAPER.bits();
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct MonitorInfo {
    pub handle: isize,
    pub id: String,
    pub device_name: String,
    pub bounds: RectI,
    pub work_area: RectI,
    pub dpi: i32,
    pub is_primary: bool,
    pub number: i32,
    pub mm_width: i32,
    pub mm_height: i32,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct SystemConditions {
    pub dark_theme: bool,
    pub on_battery: bool,
    pub locked: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ComposeFailure {
    pub file: String,
    pub reason: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct DesktopBackground {
    pub images: HashMap<String, String>,
    pub position: i32,
    pub color: i32,
    pub slideshow: Vec<String>,
    pub slideshow_options: i32,
    pub slideshow_tick: u32,
    pub fit: WallpaperFit,
    pub span: bool,
    pub managed: bool,
}

impl Default for DesktopBackground {
    fn default() -> Self {
        Self {
            images: HashMap::new(),
            position: 0,
            color: 0,
            slideshow: Vec::new(),
            slideshow_options: 0,
            slideshow_tick: 0,
            fit: WallpaperFit::Fill,
            span: false,
            managed: false,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum TimerId {
    Drag,
    DisplayDebounce,
    StackDebounce,
    Swap,
    CaptionSettle,
    CaptionWatch,
    WallpaperDebounce,
    WallpaperDue,
    Delayed(u64),
}

pub trait Platform {
    fn features(&self) -> PlatformFeatures;
    fn settle_delay_ms(&self) -> u32;
    fn start(&mut self);

    // Écrans et entrées
    fn monitors(&self) -> Vec<MonitorInfo>;
    fn monitor_from_window(&self, hwnd: isize) -> isize;
    fn monitor_from_cursor(&self) -> isize;
    fn cursor(&self) -> (i32, i32);
    fn is_modifier_down(&self, modifier: KeyModifiers) -> bool;
    fn exclusive_fullscreen_running(&self) -> bool;

    // Fenêtres : lecture
    fn foreground(&self) -> isize;
    fn windows_z_order(&self) -> Vec<isize>;
    fn facts(&self, hwnd: isize) -> WindowFacts;
    fn exists(&self, hwnd: isize) -> bool;
    fn is_visible(&self, hwnd: isize) -> bool;
    fn is_minimized(&self, hwnd: isize) -> bool;
    fn is_maximized(&self, hwnd: isize) -> bool;
    fn is_hung(&self, hwnd: isize) -> bool;
    fn window_rect(&self, hwnd: isize) -> Option<RectI>;
    fn visible_rect(&self, hwnd: isize) -> Option<RectI>;
    fn normal_rect(&self, hwnd: isize, primary: Option<&MonitorInfo>) -> Option<RectI>;
    fn default_max_inset(&self, hwnd: isize, dpi: i32) -> Thickness;

    // Fenêtres : actions
    fn set_rect(&mut self, hwnd: isize, rect: RectI, force: bool) -> MoveResult;
    fn place_visible(&mut self, hwnd: isize, visible: RectI) -> MoveResult;
    fn maximize(&mut self, hwnd: isize);
    fn restore(&mut self, hwnd: isize);
    fn unminimize(&mut self, hwnd: isize);
    fn activate(&mut self, hwnd: isize);
    fn set_seamless(&mut self, hwnd: isize, on: bool);

    // Superpositions
    fn zones_visible(&self) -> bool;
    fn show_zones(&mut self, monitors: &[MonitorState], highlight_monitor: Option<&str>, highlight: &[usize]);
    fn flash_zones(&mut self, monitors: &[MonitorState], duration_ms: u32, caption: Option<&str>);
    fn hide_zones(&mut self);
    fn show_message(&mut self, monitor: &MonitorState, text: &str);
    fn show_stacks(&mut self, stacks: &[(MonitorState, usize, usize)]);
    fn caption_target(&self) -> isize;
    fn caption_button_rect(&self, hwnd: isize, facts: &WindowFacts, visible: RectI, dpi: i32) -> RectI;
    fn show_caption_button(&mut self, hwnd: isize, process: &str, rect: RectI, action: CaptionAction);
    fn hide_caption_button(&mut self);

    // Services
    fn start_timer(&mut self, id: TimerId, interval_ms: u32);
    fn stop_timer(&mut self, id: TimerId);
    fn register_hotkey(&mut self, id: i32, hotkey: Hotkey) -> bool;
    fn unregister_hotkey(&mut self, id: i32);
    fn auto_start(&self) -> bool;
    fn set_auto_start(&mut self, enabled: bool);

    // Fond d'écran (capacité WALLPAPER)
    fn conditions(&self) -> SystemConditions {
        SystemConditions::default()
    }
    fn background_locked(&self) -> bool {
        true
    }
    fn read_background(&mut self) -> Result<DesktopBackground, String> {
        Err("not supported".to_string())
    }
    fn image_size(&self, _file: &str) -> Option<(i32, i32)> {
        None
    }
    fn compose_background(
        &mut self,
        _work: &[(WallpaperPlan, String)],
        _stop: &AtomicBool,
    ) -> HashMap<String, ComposeFailure> {
        HashMap::new()
    }
    fn set_background(&mut self, _files: &HashMap<String, String>) -> Result<(), String> {
        Err("not supported".to_string())
    }
    fn restore_background(&mut self, _original: &DesktopBackground) -> Result<(), String> {
        Err("not supported".to_string())
    }
}

pub trait AppHost {
    fn config_path(&self) -> &str;
    fn save_config(&mut self, config: &sector_core::AppConfig);
    fn reload_config(&mut self);
    fn open_main_window(&mut self, page: Option<&str>);
    fn open_editor(&mut self, monitor: &MonitorState, layout_id: Option<&str>);
    fn open_path(&mut self, path: &str);
    fn exit(&mut self);
    fn restart(&mut self);
}
