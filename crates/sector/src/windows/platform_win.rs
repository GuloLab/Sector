use crate::windows::caption_button::CaptionButtonOverlay;
use crate::windows::overlays::{Osd, OverlayManager, StackBadges};
use crate::windows::{autostart, monitors, wallpaper, win32, window_ops};
use sector_core::{
    CaptionAction, CaptionButtonLogic, CaptionStyle, Hotkey, KeyModifiers, RectI, Thickness,
    WallpaperPlan, WindowFacts,
};
use sector_engine::{
    ComposeFailure, DesktopBackground, Log, MonitorInfo, MonitorState, MoveResult, Platform,
    PlatformFeatures, SystemConditions, TimerId, WindowEvent,
};
use std::cell::RefCell;
use std::collections::HashMap;
use std::sync::atomic::AtomicBool;
use windows::Win32::Foundation::HWND;
use windows::Win32::System::Power::{GetSystemPowerStatus, SYSTEM_POWER_STATUS};
use windows::Win32::System::Registry::{
    RegCloseKey, RegOpenKeyExW, RegQueryValueExW, HKEY, HKEY_CURRENT_USER, KEY_READ, REG_DWORD,
    REG_VALUE_TYPE,
};
use windows::Win32::UI::Accessibility::{SetWinEventHook, UnhookWinEvent, HWINEVENTHOOK};
use windows::Win32::UI::Input::KeyboardAndMouse::{
    RegisterHotKey, UnregisterHotKey, HOT_KEY_MODIFIERS, MOD_NOREPEAT,
};
use windows::Win32::UI::WindowsAndMessaging::{
    KillTimer, SetTimer, CHILDID_SELF, EVENT_OBJECT_CLOAKED, EVENT_OBJECT_DESTROY,
    EVENT_OBJECT_HIDE, EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_SHOW, EVENT_SYSTEM_FOREGROUND,
    EVENT_SYSTEM_MINIMIZEEND, EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MOVESIZEEND,
    EVENT_SYSTEM_MOVESIZESTART, OBJID_WINDOW, SW_MAXIMIZE, SW_RESTORE, SW_SHOWNOACTIVATE,
    WINEVENT_OUTOFCONTEXT, WINEVENT_SKIPOWNPROCESS,
};

thread_local! {
    static PENDING_WIN_EVENTS: RefCell<Vec<(WindowEvent, isize)>> = const { RefCell::new(Vec::new()) };
    static WIN_EVENT_MSG_HWND: std::cell::Cell<isize> = const { std::cell::Cell::new(0) };
}

pub fn drain_window_events() -> Vec<(WindowEvent, isize)> {
    PENDING_WIN_EVENTS.with(|q| std::mem::take(&mut *q.borrow_mut()))
}

unsafe extern "system" fn win_event_proc(
    _hook: HWINEVENTHOOK,
    ev: u32,
    hwnd: HWND,
    id_object: i32,
    id_child: i32,
    _thread: u32,
    _time: u32,
) {
    if id_object != OBJID_WINDOW.0 || id_child != CHILDID_SELF as i32 || hwnd.0.is_null() {
        return;
    }
    let we = match ev {
        EVENT_SYSTEM_FOREGROUND => WindowEvent::Activated,
        EVENT_SYSTEM_MOVESIZESTART => WindowEvent::MoveResizeStarted,
        EVENT_SYSTEM_MOVESIZEEND => WindowEvent::MoveResizeEnded,
        EVENT_SYSTEM_MINIMIZEEND => WindowEvent::Unminimized,
        EVENT_OBJECT_DESTROY => WindowEvent::Destroyed,
        EVENT_OBJECT_SHOW => WindowEvent::Shown,
        EVENT_SYSTEM_MINIMIZESTART | EVENT_OBJECT_HIDE | EVENT_OBJECT_CLOAKED => {
            WindowEvent::Concealed
        }
        EVENT_OBJECT_LOCATIONCHANGE => WindowEvent::GeometryChanged,
        _ => return,
    };
    let h = hwnd.0 as isize;
    if we == WindowEvent::Destroyed || window_ops::is_top_level(h) {
        let should_wake = PENDING_WIN_EVENTS.with(|q| {
            let mut v = q.borrow_mut();
            let was_empty = v.is_empty();
            v.push((we, h));
            was_empty
        });
        if should_wake {
            let msg_h = WIN_EVENT_MSG_HWND.with(|c| c.get());
            if msg_h != 0 {
                // SAFETY: Réveille immédiatement GetMessageW dès qu'un WinEvent arrive.
                unsafe {
                    let _ = windows::Win32::UI::WindowsAndMessaging::PostMessageW(
                        Some(win32::hwnd(msg_h)),
                        crate::windows::message_window::MSG_WIN_EVENT,
                        windows::Win32::Foundation::WPARAM(0),
                        windows::Win32::Foundation::LPARAM(0),
                    );
                }
            }
        }
    }
}

pub fn timer_to_id(timer: TimerId) -> usize {
    match timer {
        TimerId::Drag => 1,
        TimerId::DisplayDebounce => 2,
        TimerId::StackDebounce => 3,
        TimerId::Swap => 4,
        TimerId::CaptionSettle => 5,
        TimerId::CaptionWatch => 6,
        TimerId::WallpaperDebounce => 7,
        TimerId::WallpaperDue => 8,
        TimerId::Delayed(n) => 0x10_0000usize.wrapping_add(n as usize),
    }
}

pub fn id_to_timer(id: usize) -> Option<TimerId> {
    match id {
        1 => Some(TimerId::Drag),
        2 => Some(TimerId::DisplayDebounce),
        3 => Some(TimerId::StackDebounce),
        4 => Some(TimerId::Swap),
        5 => Some(TimerId::CaptionSettle),
        6 => Some(TimerId::CaptionWatch),
        7 => Some(TimerId::WallpaperDebounce),
        8 => Some(TimerId::WallpaperDue),
        n if n >= 0x10_0000 => Some(TimerId::Delayed((n - 0x10_0000) as u64)),
        _ => None,
    }
}

pub struct WindowsPlatform {
    msg_hwnd: isize,
    overlays: OverlayManager,
    osd: Osd,
    badges: StackBadges,
    pub caption: CaptionButtonOverlay,
    hooks: Vec<isize>,
    pub session_locked: bool,
}

impl WindowsPlatform {
    pub fn new(msg_hwnd: isize) -> Self {
        WIN_EVENT_MSG_HWND.with(|c| c.set(msg_hwnd));
        Self {
            msg_hwnd,
            overlays: OverlayManager::new(),
            osd: Osd::new(),
            badges: StackBadges::new(),
            caption: CaptionButtonOverlay::new(msg_hwnd),
            hooks: Vec::new(),
            session_locked: false,
        }
    }

    fn hook(&mut self, min: u32, max: u32, flags: u32) {
        // SAFETY: SetWinEventHook out-of-context avec callback static extern "system".
        let h = unsafe { SetWinEventHook(min, max, None, Some(win_event_proc), 0, 0, flags) };
        self.hooks.push(h.0 as isize);
    }
}

impl Drop for WindowsPlatform {
    fn drop(&mut self) {
        for h in self.hooks.drain(..) {
            if h != 0 {
                // SAFETY: Retire chaque hook WinEvent enregistré par cette instance.
                unsafe {
                    let _ = UnhookWinEvent(HWINEVENTHOOK(h as *mut core::ffi::c_void));
                }
            }
        }
    }
}

pub fn is_dark_theme() -> bool {
    let subkey = win32::wide(r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
    let name = win32::wide("AppsUseLightTheme");
    // SAFETY: Lecture read-only de la préférence thème Windows.
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(HKEY_CURRENT_USER, win32::pcwstr(&subkey), Some(0), KEY_READ, &mut hkey)
            .is_err()
        {
            return false;
        }
        let mut ty = REG_VALUE_TYPE::default();
        let mut val: u32 = 1;
        let mut len: u32 = 4;
        let ok = RegQueryValueExW(
            hkey,
            win32::pcwstr(&name),
            None,
            Some(&mut ty),
            Some((&mut val as *mut u32).cast()),
            Some(&mut len),
        )
        .is_ok();
        let _ = RegCloseKey(hkey);
        ok && ty == REG_DWORD && val == 0
    }
}

impl Platform for WindowsPlatform {
    fn features(&self) -> PlatformFeatures {
        PlatformFeatures::ALL
    }

    fn settle_delay_ms(&self) -> u32 {
        0
    }

    fn start(&mut self) {
        let skip_own = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
        // Nos propres fenêtres incluses pour le focus du bouton de légende.
        self.hook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, WINEVENT_OUTOFCONTEXT);
        self.hook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, skip_own);
        self.hook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, skip_own);
        self.hook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE, skip_own);
        self.hook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_CLOAKED, skip_own);
        self.hook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, skip_own);
        if self.hooks.contains(&0) {
            Log::error("SetWinEventHook a échoué pour au moins un crochet.");
        }
    }

    fn monitors(&self) -> Vec<MonitorInfo> {
        monitors::enumerate()
    }

    fn monitor_from_window(&self, hwnd: isize) -> isize {
        monitors::from_window(hwnd)
    }

    fn monitor_from_cursor(&self) -> isize {
        monitors::from_cursor()
    }

    fn cursor(&self) -> (i32, i32) {
        let mut p = windows::Win32::Foundation::POINT::default();
        // SAFETY: Lecture simple de la position curseur.
        unsafe {
            let _ = windows::Win32::UI::WindowsAndMessaging::GetCursorPos(&mut p);
        }
        (p.x, p.y)
    }

    fn is_modifier_down(&self, modifier: KeyModifiers) -> bool {
        if modifier.contains(KeyModifiers::CONTROL) {
            win32::is_key_down(win32::VK_CONTROL)
        } else if modifier.contains(KeyModifiers::ALT) {
            win32::is_key_down(win32::VK_MENU)
        } else if modifier.contains(KeyModifiers::SHIFT) {
            win32::is_key_down(win32::VK_SHIFT)
        } else {
            win32::is_key_down(win32::VK_LWIN) || win32::is_key_down(win32::VK_RWIN)
        }
    }

    fn exclusive_fullscreen_running(&self) -> bool {
        win32::exclusive_fullscreen_running()
    }

    fn foreground(&self) -> isize {
        win32::foreground()
    }

    fn windows_z_order(&self) -> Vec<isize> {
        window_ops::top_level_windows_z_order()
    }

    fn facts(&self, hwnd: isize) -> WindowFacts {
        window_ops::facts(hwnd)
    }

    fn exists(&self, hwnd: isize) -> bool {
        win32::exists(hwnd)
    }

    fn is_visible(&self, hwnd: isize) -> bool {
        win32::is_visible(hwnd) && !win32::is_cloaked(hwnd)
    }

    fn is_minimized(&self, hwnd: isize) -> bool {
        win32::is_minimized(hwnd)
    }

    fn is_maximized(&self, hwnd: isize) -> bool {
        win32::is_maximized(hwnd)
    }

    fn is_hung(&self, hwnd: isize) -> bool {
        win32::is_hung(hwnd)
    }

    fn window_rect(&self, hwnd: isize) -> Option<RectI> {
        win32::window_rect(hwnd)
    }

    fn visible_rect(&self, hwnd: isize) -> Option<RectI> {
        win32::visible_rect(hwnd)
    }

    fn normal_rect(&self, hwnd: isize, primary: Option<&MonitorInfo>) -> Option<RectI> {
        window_ops::normal_rect(hwnd, primary)
    }

    fn default_max_inset(&self, hwnd: isize, dpi: i32) -> Thickness {
        window_ops::default_max_inset(hwnd, dpi)
    }

    fn set_rect(&mut self, hwnd: isize, rect: RectI, force: bool) -> MoveResult {
        window_ops::set_rect(hwnd, rect, force)
    }

    fn place_visible(&mut self, hwnd: isize, visible: RectI) -> MoveResult {
        window_ops::place_visible(hwnd, visible)
    }

    fn maximize(&mut self, hwnd: isize) {
        window_ops::show(hwnd, SW_MAXIMIZE);
    }

    fn restore(&mut self, hwnd: isize) {
        window_ops::show(hwnd, SW_RESTORE);
    }

    fn unminimize(&mut self, hwnd: isize) {
        window_ops::show(hwnd, SW_SHOWNOACTIVATE);
    }

    fn activate(&mut self, hwnd: isize) {
        win32::activate(hwnd);
    }

    fn set_seamless(&mut self, hwnd: isize, on: bool) {
        win32::set_seamless(hwnd, on);
    }

    fn zones_visible(&self) -> bool {
        self.overlays.visible()
    }

    fn show_zones(
        &mut self,
        monitors: &[MonitorState],
        highlight_monitor: Option<&str>,
        highlight: &[usize],
    ) {
        self.overlays.show(monitors, highlight_monitor, highlight, None);
    }

    fn flash_zones(&mut self, monitors: &[MonitorState], duration_ms: u32, caption: Option<&str>) {
        self.overlays.flash(monitors, duration_ms, caption);
    }

    fn hide_zones(&mut self) {
        self.overlays.hide();
    }

    fn show_message(&mut self, monitor: &MonitorState, text: &str) {
        self.osd.show(monitor, text);
    }

    fn show_stacks(&mut self, stacks: &[(MonitorState, usize, usize)]) {
        self.badges.show(stacks);
    }

    fn caption_target(&self) -> isize {
        self.caption.target()
    }

    fn caption_button_rect(
        &self,
        hwnd: isize,
        facts: &WindowFacts,
        visible: RectI,
        dpi: i32,
    ) -> RectI {
        let style = CaptionButtonLogic::style_of(&facts.class_name, &facts.process_name);
        let dwm = if style == CaptionStyle::Standard {
            win32::caption_button_bounds(hwnd)
        } else {
            None
        };
        let border = if win32::is_maximized(hwnd) {
            0
        } else {
            win32::frame_border(hwnd)
        };
        let mirrored = (win32::ex_style(hwnd) & win32::WS_EX_LAYOUTRTL) != 0;
        CaptionButtonLogic::place(visible, dwm, style, dpi, border, mirrored)
    }

    fn show_caption_button(
        &mut self,
        hwnd: isize,
        process: &str,
        rect: RectI,
        action: CaptionAction,
    ) {
        self.caption.show_for(hwnd, process, rect, action);
    }

    fn hide_caption_button(&mut self) {
        self.caption.hide();
    }

    fn start_timer(&mut self, id: TimerId, interval_ms: u32) {
        // SAFETY: Arme un timer Win32 attaché à la fenêtre de messages.
        unsafe {
            let _ = SetTimer(
                Some(win32::hwnd(self.msg_hwnd)),
                timer_to_id(id),
                interval_ms.max(1),
                None,
            );
        }
    }

    fn stop_timer(&mut self, id: TimerId) {
        // SAFETY: Arrête le timer Win32 correspondant.
        unsafe {
            let _ = KillTimer(Some(win32::hwnd(self.msg_hwnd)), timer_to_id(id));
        }
    }

    fn register_hotkey(&mut self, id: i32, hotkey: Hotkey) -> bool {
        let mods = HOT_KEY_MODIFIERS(hotkey.modifiers.bits() | MOD_NOREPEAT.0);
        // SAFETY: Enregistre un raccourci global attaché à la fenêtre de messages.
        unsafe {
            RegisterHotKey(
                Some(win32::hwnd(self.msg_hwnd)),
                id,
                mods,
                hotkey.virtual_key as u32,
            )
            .is_ok()
        }
    }

    fn unregister_hotkey(&mut self, id: i32) {
        // SAFETY: Désinscrit un raccourci global.
        unsafe {
            let _ = UnregisterHotKey(Some(win32::hwnd(self.msg_hwnd)), id);
        }
    }

    fn auto_start(&self) -> bool {
        autostart::is_enabled()
    }

    fn set_auto_start(&mut self, enabled: bool) {
        autostart::set(enabled);
    }

    fn conditions(&self) -> SystemConditions {
        let mut sps = SYSTEM_POWER_STATUS::default();
        // SAFETY: Lecture de l'état d'alimentation système.
        let on_battery = unsafe { GetSystemPowerStatus(&mut sps).is_ok() && sps.ACLineStatus == 0 };
        SystemConditions {
            dark_theme: is_dark_theme(),
            on_battery,
            locked: self.session_locked,
        }
    }

    fn background_locked(&self) -> bool {
        wallpaper::background_locked()
    }

    fn read_background(&mut self) -> Result<DesktopBackground, String> {
        wallpaper::read_background()
    }

    fn image_size(&self, file: &str) -> Option<(i32, i32)> {
        wallpaper::image_size(file)
    }

    fn compose_background(
        &mut self,
        work: &[(WallpaperPlan, String)],
        stop: &AtomicBool,
    ) -> HashMap<String, ComposeFailure> {
        wallpaper::compose_background(work, stop)
    }

    fn set_background(&mut self, files: &HashMap<String, String>) -> Result<(), String> {
        wallpaper::set_background(files)
    }

    fn restore_background(&mut self, original: &DesktopBackground) -> Result<(), String> {
        wallpaper::restore_background(original)
    }
}
