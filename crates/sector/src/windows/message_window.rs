use crate::windows::{win32, window_ops};
use sector_engine::Log;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use windows::Win32::Foundation::{HANDLE, HWND, LPARAM, LRESULT, WPARAM};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::System::Registry::{
    RegCloseKey, RegNotifyChangeKeyValue, RegOpenKeyExW, HKEY, HKEY_CURRENT_USER, KEY_NOTIFY,
    REG_NOTIFY_CHANGE_LAST_SET, REG_NOTIFY_THREAD_AGNOSTIC,
};
use windows::Win32::System::RemoteDesktop::{
    WTSRegisterSessionNotification, WTSUnRegisterSessionNotification, NOTIFY_FOR_THIS_SESSION,
};
use windows::Win32::System::Threading::{CreateEventW, SetEvent, WaitForSingleObject, INFINITE};
use windows::Win32::UI::WindowsAndMessaging::{
    ChangeWindowMessageFilterEx, CreateWindowExW, DefWindowProcW, DestroyWindow, FindWindowW,
    KillTimer, PostMessageW, RegisterClassW, RegisterWindowMessageW, SetTimer, MSGFLT_ALLOW,
    SPI_SETDESKWALLPAPER, SPI_SETWORKAREA, WM_APP, WM_DISPLAYCHANGE, WM_HOTKEY,
    WM_POWERBROADCAST, WM_SETTINGCHANGE, WM_TIMECHANGE, WM_TIMER, WM_WTSSESSION_CHANGE,
    WNDCLASSW, WS_EX_TOOLWINDOW, WS_OVERLAPPED,
};

pub const CAPTION: &str = "Sector.MessageWindow";
pub const MSG_BACKGROUND: u32 = WM_APP + 1;
pub const MSG_CAPTION_UNDER: u32 = WM_APP + 2;
pub const MSG_TRAY: u32 = WM_APP + 3;
pub const MSG_WALLPAPER_DONE: u32 = WM_APP + 4;
pub const MSG_UPDATE_CHECK_DONE: u32 = WM_APP + 5;
pub const MSG_UI_COMMAND: u32 = WM_APP + 6;
pub const MSG_WIN_EVENT: u32 = WM_APP + 7;
pub const MSG_TRAY_CLICK_TIMER: usize = 0x7001;
pub const MSG_BACKGROUND_DEBOUNCE_TIMER: usize = 0x7002;
pub const MSG_UI_REFRESH_TIMER: usize = 0x7003;
pub const MSG_UPDATE_CHECK_TIMER: usize = 0x7004;

pub const WTS_SESSION_LOCK: usize = 7;
pub const WTS_SESSION_UNLOCK: usize = 8;
pub const PBT_APMPOWERSTATUSCHANGE: usize = 0xA;
pub const PBT_APMRESUMEAUTOMATIC: usize = 0x12;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum OpenResult {
    Opened,
    NotRunning,
    Blocked,
}

#[derive(Clone, Copy)]
pub struct RegisteredMessages {
    pub exit: u32,
    pub editor: u32,
    pub open: u32,
    pub caption_target: u32,
}

impl RegisteredMessages {
    pub fn load() -> Self {
        let reg = |s: &str| {
            let w = win32::wide(s);
            // SAFETY: RegisterWindowMessageW enregistre ou récupère un identifiant système stable.
            unsafe { RegisterWindowMessageW(win32::pcwstr(&w)) }
        };
        Self {
            exit: reg("Sector.Exit"),
            editor: reg("Sector.Editor"),
            open: reg("Sector.Open"),
            caption_target: reg("Sector.CaptionTarget"),
        }
    }
}

pub fn post_exit() -> bool {
    post(RegisteredMessages::load().exit)
}

pub fn post_editor() -> bool {
    post(RegisteredMessages::load().editor)
}

pub fn post_open() -> OpenResult {
    let msgs = RegisteredMessages::load();
    let cap = win32::wide(CAPTION);
    // SAFETY: FindWindowW + AllowSetForegroundWindow + PostMessageW.
    unsafe {
        let Ok(h) = FindWindowW(windows::core::PCWSTR::null(), win32::pcwstr(&cap)) else {
            return OpenResult::NotRunning;
        };
        if h.0.is_null() || msgs.open == 0 {
            return OpenResult::NotRunning;
        }
        let pid = win32::get_window_pid(h.0 as isize);
        win32::allow_set_foreground_window(pid);
        if PostMessageW(Some(h), msgs.open, WPARAM(0), LPARAM(0)).is_ok() {
            OpenResult::Opened
        } else {
            let err = windows::Win32::Foundation::GetLastError().0;
            if err == win32::ERROR_ACCESS_DENIED_CODE {
                OpenResult::Blocked
            } else {
                OpenResult::NotRunning
            }
        }
    }
}

fn post(msg: u32) -> bool {
    if msg == 0 {
        return false;
    }
    let cap = win32::wide(CAPTION);
    // SAFETY: FindWindowW + PostMessageW sans payload pointeur.
    unsafe {
        let Ok(h) = FindWindowW(windows::core::PCWSTR::null(), win32::pcwstr(&cap)) else {
            return false;
        };
        !h.0.is_null() && PostMessageW(Some(h), msg, WPARAM(0), LPARAM(0)).is_ok()
    }
}

pub enum MsgEvent {
    Exit,
    Editor,
    Open,
    CaptionTarget(isize),
    Hotkey(i32),
    DisplayChanged,
    BackgroundChanged,
    ConditionsChanged { locked: Option<bool> },
    Timer(usize),
    Tray { lparam: u32 },
    CaptionUnder { request: i32 },
    WallpaperDone,
    UpdateCheckDone,
    UiCommand,
    WinEvent,
}

type Handler = Box<dyn FnMut(MsgEvent)>;

pub struct MessageWindow {
    hwnd: isize,
    stop_watch: Arc<AtomicBool>,
    watch_event: HANDLE,
    watch_thread: Option<std::thread::JoinHandle<()>>,
}

thread_local! {
    static HANDLER: std::cell::RefCell<Option<Handler>> = const { std::cell::RefCell::new(None) };
    static MSGS: std::cell::Cell<Option<RegisteredMessages>> = const { std::cell::Cell::new(None) };
}

fn emit(ev: MsgEvent) {
    // Emprunter puis relâcher pour éviter tout double borrow en cas de réentrance Win32.
    let handler_opt = HANDLER.with(|h| h.borrow_mut().take());
    if let Some(mut f) = handler_opt {
        f(ev);
        HANDLER.with(|h| {
            let mut slot = h.borrow_mut();
            if slot.is_none() {
                *slot = Some(f);
            }
        });
    }
}

unsafe extern "system" fn wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if let Some(msgs) = MSGS.with(|m| m.get()) {
        if msg == msgs.exit && msgs.exit != 0 {
            emit(MsgEvent::Exit);
            return LRESULT(0);
        }
        if msg == msgs.editor && msgs.editor != 0 {
            emit(MsgEvent::Editor);
            return LRESULT(0);
        }
        if msg == msgs.open && msgs.open != 0 {
            emit(MsgEvent::Open);
            return LRESULT(0);
        }
        if msg == msgs.caption_target && msgs.caption_target != 0 {
            emit(MsgEvent::CaptionTarget(wparam.0 as isize));
            return LRESULT(0);
        }
    }
    match msg {
        WM_HOTKEY => {
            emit(MsgEvent::Hotkey(wparam.0 as i32));
            return LRESULT(0);
        }
        WM_DISPLAYCHANGE => {
            emit(MsgEvent::DisplayChanged);
        }
        WM_SETTINGCHANGE => {
            if wparam.0 == SPI_SETWORKAREA.0 as usize {
                emit(MsgEvent::DisplayChanged);
            } else if wparam.0 == SPI_SETDESKWALLPAPER.0 as usize {
                // SAFETY: Arme un timer de debounce de 500 ms sur la fenêtre de messages.
                unsafe {
                    let _ = SetTimer(Some(hwnd), MSG_BACKGROUND_DEBOUNCE_TIMER, 500, None);
                }
            } else if lparam.0 != 0 {
                // SAFETY: WM_SETTINGCHANGE garantit une chaîne UTF-16 nul-terminated en lParam.
                let ptr = lparam.0 as *const u16;
                let mut len = 0usize;
                while len < 64 && unsafe { *ptr.add(len) } != 0 {
                    len += 1;
                }
                let s = String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(ptr, len) });
                if s == "ImmersiveColorSet" {
                    emit(MsgEvent::ConditionsChanged { locked: None });
                }
            }
        }
        MSG_BACKGROUND => {
            // SAFETY: Debounce 500 ms pour laisser Windows finir de mettre à jour IDesktopWallpaper.
            unsafe {
                let _ = SetTimer(Some(hwnd), MSG_BACKGROUND_DEBOUNCE_TIMER, 500, None);
            }
            return LRESULT(0);
        }
        WM_TIMECHANGE => {
            emit(MsgEvent::ConditionsChanged { locked: None });
        }
        WM_POWERBROADCAST => {
            if wparam.0 == PBT_APMPOWERSTATUSCHANGE || wparam.0 == PBT_APMRESUMEAUTOMATIC {
                emit(MsgEvent::ConditionsChanged { locked: None });
            }
        }
        WM_WTSSESSION_CHANGE => {
            if wparam.0 == WTS_SESSION_LOCK {
                emit(MsgEvent::ConditionsChanged { locked: Some(true) });
            } else if wparam.0 == WTS_SESSION_UNLOCK {
                emit(MsgEvent::ConditionsChanged { locked: Some(false) });
            }
        }
        WM_TIMER => {
            if wparam.0 == MSG_BACKGROUND_DEBOUNCE_TIMER {
                // SAFETY: Timer one-shot arrêté avant de notifier.
                unsafe {
                    let _ = KillTimer(Some(hwnd), MSG_BACKGROUND_DEBOUNCE_TIMER);
                }
                emit(MsgEvent::BackgroundChanged);
            } else {
                emit(MsgEvent::Timer(wparam.0));
            }
            return LRESULT(0);
        }
        MSG_TRAY => {
            emit(MsgEvent::Tray {
                lparam: (lparam.0 & 0xFFFF) as u32,
            });
            return LRESULT(0);
        }
        MSG_CAPTION_UNDER => {
            emit(MsgEvent::CaptionUnder {
                request: wparam.0 as i32,
            });
            return LRESULT(0);
        }
        MSG_WALLPAPER_DONE => {
            emit(MsgEvent::WallpaperDone);
            return LRESULT(0);
        }
        MSG_UPDATE_CHECK_DONE => {
            emit(MsgEvent::UpdateCheckDone);
            return LRESULT(0);
        }
        MSG_UI_COMMAND => {
            emit(MsgEvent::UiCommand);
            return LRESULT(0);
        }
        MSG_WIN_EVENT => {
            emit(MsgEvent::WinEvent);
            return LRESULT(0);
        }
        _ => {}
    }
    // SAFETY: Comportement standard Win32 pour les autres messages.
    unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
}

impl MessageWindow {
    pub fn new() -> Result<Self, String> {
        let msgs = RegisteredMessages::load();
        MSGS.with(|m| m.set(Some(msgs)));

        let cls = win32::wide("Sector.MessageWindowClass");
        let cap = win32::wide(CAPTION);
        // SAFETY: Création d'une fenêtre top-level cachée (non message-only) pour recevoir les diffusions système.
        let hwnd = unsafe {
            let hinst = GetModuleHandleW(None).unwrap_or_default();
            let wc = WNDCLASSW {
                lpfnWndProc: Some(wnd_proc),
                hInstance: hinst.into(),
                lpszClassName: win32::pcwstr(&cls),
                ..Default::default()
            };
            RegisterClassW(&wc);
            let h = CreateWindowExW(
                WS_EX_TOOLWINDOW,
                win32::pcwstr(&cls),
                win32::pcwstr(&cap),
                WS_OVERLAPPED,
                0,
                0,
                0,
                0,
                None,
                None,
                Some(hinst.into()),
                None,
            )
            .map_err(|e| format!("CreateWindowExW MessageWindow : {e}"))?;

            if !WTSRegisterSessionNotification(h, NOTIFY_FOR_THIS_SESSION).is_ok() {
                Log::warn("Verrouillage de la session non suivi.");
            }
            if msgs.open != 0
                && window_ops::is_process_elevated()
                && ChangeWindowMessageFilterEx(h, msgs.open, MSGFLT_ALLOW, None).is_err()
            {
                let err = windows::Win32::Foundation::GetLastError().0;
                Log::warn(&format!("Filtre de messages : {err}"));
            }
            h.0 as isize
        };

        let stop_watch = Arc::new(AtomicBool::new(false));
        let watch_event = unsafe { CreateEventW(None, false, false, windows::core::PCWSTR::null()) }
            .unwrap_or_default();
        let watch_thread = if !watch_event.is_invalid() && !watch_event.0.is_null() {
            let stop_c = stop_watch.clone();
            let ev_raw = watch_event.0 as isize;
            Some(std::thread::spawn(move || {
                watch_desktop_registry(hwnd, HANDLE(ev_raw as *mut core::ffi::c_void), stop_c);
            }))
        } else {
            None
        };

        Ok(Self {
            hwnd,
            stop_watch,
            watch_event,
            watch_thread,
        })
    }

    pub fn set_handler<F: FnMut(MsgEvent) + 'static>(&self, handler: F) {
        HANDLER.with(|h| *h.borrow_mut() = Some(Box::new(handler)));
    }

    pub fn clear_handler(&self) {
        HANDLER.with(|h| *h.borrow_mut() = None);
    }

    pub fn handle(&self) -> isize {
        self.hwnd
    }

    pub fn set_timer(&self, id: usize, interval_ms: u32) {
        // SAFETY: Arme un timer Win32 attaché à la fenêtre de messages.
        unsafe {
            let _ = SetTimer(Some(win32::hwnd(self.hwnd)), id, interval_ms.max(1), None);
        }
    }
}

fn watch_desktop_registry(hwnd: isize, event: HANDLE, stop: Arc<AtomicBool>) {
    let subkey = win32::wide(r"Control Panel\Desktop");
    // SAFETY: Surveillance read-only de HKCU\Control Panel\Desktop avec RegNotifyChangeKeyValue.
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(
            HKEY_CURRENT_USER,
            win32::pcwstr(&subkey),
            Some(0),
            KEY_NOTIFY,
            &mut hkey,
        )
        .is_err()
        {
            Log::warn("Changements de fond d'écran faits ailleurs : non suivis.");
            return;
        }
        while !stop.load(Ordering::Relaxed) {
            let err = RegNotifyChangeKeyValue(
                hkey,
                false,
                REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
                Some(event),
                true,
            );
            if err.is_err() {
                Log::warn("Changements de fond d'écran faits ailleurs : non suivis.");
                break;
            }
            let _ = WaitForSingleObject(event, INFINITE);
            if stop.load(Ordering::Relaxed) {
                break;
            }
            let _ = PostMessageW(Some(win32::hwnd(hwnd)), MSG_BACKGROUND, WPARAM(0), LPARAM(0));
        }
        let _ = RegCloseKey(hkey);
    }
}

impl Drop for MessageWindow {
    fn drop(&mut self) {
        self.stop_watch.store(true, Ordering::Relaxed);
        if !self.watch_event.is_invalid() && !self.watch_event.0.is_null() {
            // SAFETY: Réveille le thread watcher pour un arrêt propre.
            unsafe {
                let _ = SetEvent(self.watch_event);
            }
        }
        if let Some(t) = self.watch_thread.take() {
            let _ = t.join();
        }
        win32::close_handle(self.watch_event);
        if self.hwnd != 0 {
            // SAFETY: Désinscrit les notifications WTS et détruit la fenêtre.
            unsafe {
                let _ = WTSUnRegisterSessionNotification(win32::hwnd(self.hwnd));
                let _ = DestroyWindow(win32::hwnd(self.hwnd));
            }
        }
    }
}
