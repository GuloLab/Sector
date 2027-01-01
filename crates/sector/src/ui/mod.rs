use crate::windows::message_window::MSG_UI_COMMAND;
use crate::windows::platform_win;
use crate::windows::win32;
use raw_window_handle::{
    DisplayHandle, HandleError, HasDisplayHandle, HasWindowHandle, RawDisplayHandle,
    RawWindowHandle, Win32WindowHandle, WindowHandle, WindowsDisplayHandle,
};
use sector_core::{RectI, UiState};
use sector_engine::{Log, MonitorInfo};
use std::cell::RefCell;
use std::collections::VecDeque;
use std::fs;
use std::num::NonZeroIsize;
use std::path::{Path, PathBuf};
use windows::Win32::Foundation::{HWND, LPARAM, LRESULT, RECT, WPARAM};
use windows::Win32::Graphics::Gdi::HBRUSH;
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, GetClientRect, GetWindowPlacement,
    IsZoomed, PostMessageW, RegisterClassW, ShowWindow, SW_MAXIMIZE, SW_RESTORE,
    SW_SHOW, WM_CLOSE, WM_DESTROY, WM_GETMINMAXINFO, WM_SIZE, WNDCLASSW, WS_OVERLAPPEDWINDOW,
    MINMAXINFO, WINDOWPLACEMENT,
};
use wry::{Rect as WryRect, WebContext, WebView, WebViewBuilder};
use wry::dpi::{PhysicalPosition, PhysicalSize};

const UI_HTML: &str = include_str!("app.html");
const UI_CLASS: &str = "Sector.MainWindowClass";

struct RawWin32Window {
    hwnd: isize,
}

impl HasWindowHandle for RawWin32Window {
    fn window_handle(&self) -> Result<WindowHandle<'_>, HandleError> {
        let nz = NonZeroIsize::new(self.hwnd).ok_or(HandleError::Unavailable)?;
        let handle = Win32WindowHandle::new(nz);
        let raw = RawWindowHandle::Win32(handle);
        // SAFETY: Le HWND appartient à cette fenêtre Win32 qui survit à la WebView.
        Ok(unsafe { WindowHandle::borrow_raw(raw) })
    }
}

impl HasDisplayHandle for RawWin32Window {
    fn display_handle(&self) -> Result<DisplayHandle<'_>, HandleError> {
        let raw = RawDisplayHandle::Windows(WindowsDisplayHandle::new());
        // SAFETY: Display handle Windows statique.
        Ok(unsafe { DisplayHandle::borrow_raw(raw) })
    }
}

thread_local! {
    static IPC_QUEUE: RefCell<VecDeque<String>> = const { RefCell::new(VecDeque::new()) };
    static UI_CLOSE_REQUESTED: RefCell<bool> = const { RefCell::new(false) };
    static UI_RESIZE: RefCell<Option<(u32, u32)>> = const { RefCell::new(None) };
}

pub fn drain_ipc() -> Vec<String> {
    IPC_QUEUE.with(|q| q.borrow_mut().drain(..).collect())
}

pub fn take_close_requested() -> bool {
    UI_CLOSE_REQUESTED.with(|c| {
        let v = *c.borrow();
        *c.borrow_mut() = false;
        v
    })
}

pub fn take_resize() -> Option<(u32, u32)> {
    UI_RESIZE.with(|r| r.borrow_mut().take())
}

pub fn effective_dark_theme() -> bool {
    let env_theme = std::env::var("SECTOR_THEME")
        .or_else(|_| std::env::var("SPLITSCREEN_THEME"))
        .unwrap_or_default()
        .to_lowercase();
    match env_theme.as_str() {
        "light" => false,
        "dark" => true,
        _ => platform_win::is_dark_theme(),
    }
}

unsafe extern "system" fn ui_wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match msg {
        WM_GETMINMAXINFO => {
            // SAFETY: lparam pointe vers MINMAXINFO fourni par Windows.
            let mmi = unsafe { &mut *(lparam.0 as *mut MINMAXINFO) };
            mmi.ptMinTrackSize.x = 880;
            mmi.ptMinTrackSize.y = 600;
            return LRESULT(0);
        }
        WM_SIZE => {
            let w = (lparam.0 & 0xFFFF) as u32;
            let h = ((lparam.0 >> 16) & 0xFFFF) as u32;
            if w > 0 && h > 0 {
                UI_RESIZE.with(|r| *r.borrow_mut() = Some((w, h)));
            }
        }
        WM_CLOSE => {
            UI_CLOSE_REQUESTED.with(|c| *c.borrow_mut() = true);
            if let Some(msg_hwnd) = MSG_HWND_FOR_UI.with(|m| m.get()) {
                // SAFETY: Notifie la boucle principale pour détruire proprement la fenêtre et le WebView.
                unsafe {
                    let _ = PostMessageW(Some(win32::hwnd(msg_hwnd)), MSG_UI_COMMAND, WPARAM(0), LPARAM(0));
                }
            }
            return LRESULT(0);
        }
        WM_DESTROY => return LRESULT(0),
        _ => {}
    }
    // SAFETY: Procédure par défaut Win32.
    unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
}

thread_local! {
    static MSG_HWND_FOR_UI: std::cell::Cell<Option<isize>> = const { std::cell::Cell::new(None) };
}

pub struct MainWindow {
    hwnd: isize,
    // Ordre critique : `webview` doit être détruit AVANT `_web_context`.
    webview: Option<WebView>,
    _web_context: WebContext,
    state_path: PathBuf,
    pub page: String,
    pub editor_monitor_id: Option<String>,
    pub editor_layout_id: Option<String>,
}

fn webview_data_dir() -> PathBuf {
    let dir = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .map(|p| p.join("Sector").join("WebView2"))
        .unwrap_or_else(|| std::env::temp_dir().join("Sector-WebView2"));
    if fs::create_dir_all(&dir).is_ok() {
        dir
    } else {
        let fallback = std::env::temp_dir().join("Sector-WebView2");
        let _ = fs::create_dir_all(&fallback);
        fallback
    }
}

impl MainWindow {
    pub fn open(
        msg_hwnd: isize,
        config_path: &str,
        monitors: &[MonitorInfo],
        page: Option<&str>,
        editor_target: Option<(String, Option<String>)>,
        initial_state_json: &str,
    ) -> Result<Self, String> {
        let start = std::time::Instant::now();
        MSG_HWND_FOR_UI.with(|m| m.set(Some(msg_hwnd)));
        ensure_class();

        let state_path = Path::new(config_path)
            .parent()
            .unwrap_or_else(|| Path::new("."))
            .join("ui-state.json");
        let saved = fs::read_to_string(&state_path)
            .ok()
            .map(|s| UiState::parse(Some(&s)))
            .unwrap_or_default();

        let initial_page = page
            .map(|s| s.to_string())
            .unwrap_or_else(|| if saved.page.is_empty() { "home".to_string() } else { saved.page.clone() });

        let (mut x, mut y, mut w, mut h) = (160, 100, 1160, 780);
        let screens: Vec<RectI> = monitors.iter().map(|m| m.work_area).collect();
        if let Some(b) = saved.restorable_bounds(&screens, 440, 300) {
            x = b.left;
            y = b.top;
            w = b.width();
            h = b.height();
        } else if let Some(primary) = monitors.iter().find(|m| m.is_primary).or(monitors.first()) {
            let wa = primary.work_area;
            w = w.min(wa.width() - 40).max(880);
            h = h.min(wa.height() - 40).max(600);
            x = wa.left + (wa.width() - w) / 2;
            y = wa.top + (wa.height() - h) / 2;
        }

        let dark = effective_dark_theme();
        let cls = win32::wide(UI_CLASS);
        let title = win32::wide("Sector");
        // SAFETY: Crée la fenêtre principale Win32 native à la demande.
        let hwnd = unsafe {
            let hinst = GetModuleHandleW(None).unwrap_or_default();
            CreateWindowExW(
                Default::default(),
                win32::pcwstr(&cls),
                win32::pcwstr(&title),
                WS_OVERLAPPEDWINDOW,
                x,
                y,
                w,
                h,
                None,
                None,
                Some(hinst.into()),
                None,
            )
            .map_err(|e| format!("CreateWindowExW MainWindow : {e}"))?
            .0 as isize
        };

        win32::set_immersive_dark_mode(hwnd, dark);
        if dark {
            win32::set_caption_color(hwnd, 24, 24, 27);
        } else {
            win32::set_caption_color(hwnd, 245, 247, 250);
        }

        let mut cr = RECT::default();
        unsafe {
            let _ = GetClientRect(win32::hwnd(hwnd), &mut cr);
        }
        let cw = (cr.right - cr.left).max(1) as u32;
        let ch = (cr.bottom - cr.top).max(1) as u32;

        let html = UI_HTML.replace("__INITIAL_STATE__", &escape_for_script(initial_state_json));
        let wrapper = RawWin32Window { hwnd };
        let mut web_context = WebContext::new(Some(webview_data_dir()));
        let webview = WebViewBuilder::new_with_web_context(&mut web_context)
            .with_html(html)
            .with_bounds(WryRect {
                position: PhysicalPosition::new(0, 0).into(),
                size: PhysicalSize::new(cw, ch).into(),
            })
            .with_ipc_handler(move |req| {
                IPC_QUEUE.with(|q| q.borrow_mut().push_back(req.body().to_string()));
                // SAFETY: Signale la boucle principale Win32 qu'une commande UI attend.
                unsafe {
                    let _ = PostMessageW(
                        Some(win32::hwnd(msg_hwnd)),
                        MSG_UI_COMMAND,
                        WPARAM(0),
                        LPARAM(0),
                    );
                }
            })
            .build_as_child(&wrapper)
            .map_err(|e| {
                unsafe {
                    let _ = DestroyWindow(win32::hwnd(hwnd));
                }
                format!("WebView2 : {e}")
            })?;

        unsafe {
            let _ = ShowWindow(
                win32::hwnd(hwnd),
                if saved.maximized { SW_MAXIMIZE } else { SW_SHOW },
            );
        }
        win32::activate(hwnd);

        Log::info(&format!(
            "Fenêtre principale ouverte en {} ms.",
            start.elapsed().as_millis()
        ));

        let (ed_mon, ed_lay) = editor_target.unzip();
        Ok(Self {
            hwnd,
            webview: Some(webview),
            _web_context: web_context,
            state_path,
            page: initial_page,
            editor_monitor_id: ed_mon,
            editor_layout_id: ed_lay.flatten(),
        })
    }

    pub fn hwnd(&self) -> isize {
        self.hwnd
    }

    pub fn focus_and_navigate(&mut self, page: Option<&str>) {
        if let Some(p) = page {
            self.page = p.to_string();
        }
        unsafe {
            if win32::is_minimized(self.hwnd) {
                let _ = ShowWindow(win32::hwnd(self.hwnd), SW_RESTORE);
            }
            let _ = ShowWindow(win32::hwnd(self.hwnd), SW_SHOW);
        }
        win32::activate(self.hwnd);
    }

    pub fn apply_resize(&self, w: u32, h: u32) {
        if let Some(wv) = &self.webview {
            let _ = wv.set_bounds(WryRect {
                position: PhysicalPosition::new(0, 0).into(),
                size: PhysicalSize::new(w, h).into(),
            });
        }
    }

    pub fn push_state(&self, state_json: &str) {
        if let Some(wv) = &self.webview {
            let js = format!("window.__sectorState && window.__sectorState({state_json});");
            let _ = wv.evaluate_script(&js);
        }
    }

    pub fn save_ui_state(&self) {
        let mut wp = WINDOWPLACEMENT {
            length: std::mem::size_of::<WINDOWPLACEMENT>() as u32,
            ..Default::default()
        };
        let bounds = unsafe {
            if GetWindowPlacement(win32::hwnd(self.hwnd), &mut wp).is_ok() {
                Some(win32::rect_to_i(wp.rcNormalPosition))
            } else {
                win32::window_rect(self.hwnd)
            }
        };
        let maximized = unsafe { IsZoomed(win32::hwnd(self.hwnd)).as_bool() };
        let b = bounds.unwrap_or(RectI::new(160, 100, 1320, 880));
        let json = serde_json::json!({
            "page": self.page,
            "left": b.left,
            "top": b.top,
            "width": b.width(),
            "height": b.height(),
            "maximized": maximized,
        });
        let _ = fs::write(&self.state_path, serde_json::to_string_pretty(&json).unwrap_or_default());
    }
}

impl Drop for MainWindow {
    fn drop(&mut self) {
        self.save_ui_state();
        // Détruire WebView2 AVANT le HWND parent pour libérer toute sa mémoire immédiatement.
        self.webview.take();
        if self.hwnd != 0 {
            unsafe {
                let _ = DestroyWindow(win32::hwnd(self.hwnd));
            }
            self.hwnd = 0;
        }
    }
}

fn ensure_class() {
    static INIT: std::sync::Once = std::sync::Once::new();
    INIT.call_once(|| {
        let cls = win32::wide(UI_CLASS);
        unsafe {
            let hinst = GetModuleHandleW(None).unwrap_or_default();
            let wc = WNDCLASSW {
                lpfnWndProc: Some(ui_wnd_proc),
                hInstance: hinst.into(),
                lpszClassName: win32::pcwstr(&cls),
                hbrBackground: HBRUSH(std::ptr::null_mut()),
                ..Default::default()
            };
            RegisterClassW(&wc);
        }
    });
}

fn escape_for_script(json: &str) -> String {
    json.replace("</script>", "<\\/script>")
        .replace('\u{2028}', "\\u2028")
        .replace('\u{2029}', "\\u2029")
}

/// Boîte de dialogue native Windows de sélection de fichier image.
pub fn pick_image_file(owner: isize) -> Option<String> {
    use windows::Win32::UI::Controls::Dialogs::{
        GetOpenFileNameW, OFN_FILEMUSTEXIST, OFN_NOCHANGEDIR, OPENFILENAMEW,
    };
    let mut filter = Vec::new();
    filter.extend(win32::wide("Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.avif;*.heic)"));
    filter.extend(win32::wide("*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.avif;*.heic"));
    filter.extend(win32::wide("Tous les fichiers (*.*)"));
    filter.extend(win32::wide("*.*"));
    filter.push(0);
    let mut file_buf = vec![0u16; 4096];
    let mut ofn = OPENFILENAMEW {
        lStructSize: std::mem::size_of::<OPENFILENAMEW>() as u32,
        hwndOwner: win32::hwnd(owner),
        lpstrFilter: win32::pcwstr(&filter),
        lpstrFile: win32::pwstr(&mut file_buf),
        nMaxFile: file_buf.len() as u32,
        Flags: OFN_FILEMUSTEXIST | OFN_NOCHANGEDIR,
        ..Default::default()
    };
    // SAFETY: Dialogue modal standard Win32 avec tampons valides sur la pile/tas.
    let ok = unsafe { GetOpenFileNameW(&mut ofn).as_bool() };
    if !ok {
        return None;
    }
    let end = file_buf.iter().position(|&c| c == 0).unwrap_or(0);
    if end == 0 {
        None
    } else {
        Some(String::from_utf16_lossy(&file_buf[..end]))
    }
}
