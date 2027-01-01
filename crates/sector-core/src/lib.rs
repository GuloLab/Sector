pub mod admin_task;
pub mod caption_button;
pub mod config;
pub mod geometry;
pub mod host;
pub mod hotkeys;
pub mod i18n;
pub mod layout_draft;
pub mod layouts;
pub mod main_pages;
pub mod screen_logic;
pub mod ui_logic;
pub mod updates;
pub mod wallpaper;
pub mod wallpaper_online;
pub mod wallpaper_show;
pub mod window_logic;
pub mod window_state;
pub mod zone_navigator;

pub use admin_task::AdminTask;
pub use caption_button::{CaptionAction, CaptionButtonLogic, CaptionFacts, CaptionStyle};
pub use config::{AppConfig, ConfigStore, LoadResult, MaximizeMode, RuleAction, Snapshot, SnapshotEntry, WindowRule};
pub use geometry::{Direction, RectD, RectI, Thickness};
pub use host::{Host, HostOs, ReservedShortcuts};
pub use hotkeys::{DefaultHotkeys, Hotkey, HotkeyAction, KeyModifiers};
pub use i18n as l;
pub use layout_draft::LayoutDraft;
pub use layouts::{LayoutDefinition, LayoutTemplates, NormRect, ZoneCalculator};
pub use main_pages::MainPages;
pub use screen_logic::{Edid, Strut};
pub use ui_logic::{
    CaptureResult, CaptureState, ColorContrast, HotkeyCapture, HotkeyConflicts, HotkeyLabels,
    LayoutOps, PreviewTransform, RuleLogic, SearchEntry, SettingsSearch, SnapshotOps, Startup,
    UiState,
};
pub use updates::{ExeSwap, Package, UpdateError, Updates};
pub use wallpaper::{
    WallpaperAdjust, WallpaperBackdrop, WallpaperCell, WallpaperColors, WallpaperConfig,
    WallpaperFit, WallpaperFraming, WallpaperLogic, WallpaperOrder, WallpaperPlan,
    WallpaperProfile, WallpaperScreen, WallpaperSlideshow, WallpaperSlot, WallpaperSource,
    WallpaperSurface, WallpaperTone,
};
pub use wallpaper_online::{OnlineImage, WallpaperOnline, WallpaperOnlineError};
pub use wallpaper_show::{WallpaperCursor, WallpaperFile, WallpaperMoment, WallpaperShow, WallpaperTrigger, WallpaperWhen};
pub use window_logic::{
    LiveWindow, MonitorIds, PlacementMath, RuleMatcher, SnapshotMatcher, WindowFacts, WindowFilter,
    WindowStyles,
};
pub use window_state::{FightLimiter, PlacementKind, WindowRecord, WindowStateStore, ZoneAssignment, ZoomRecord};
pub use zone_navigator::{ZoneNavigator, ZoneRef};
