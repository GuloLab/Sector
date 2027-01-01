#![allow(dead_code)]

use sector_core::RectI;
use std::ffi::OsStr;
use std::os::windows::ffi::OsStrExt;
use windows::core::{PCWSTR, PWSTR};
use windows::Win32::Foundation::{COLORREF, HANDLE, HWND, LPARAM, POINT, RECT, WPARAM};
use windows::Win32::Graphics::Dwm::{
    DwmGetWindowAttribute, DwmSetWindowAttribute, DWMWINDOWATTRIBUTE,
    DWMWA_CAPTION_BUTTON_BOUNDS, DWMWA_CLOAKED, DWMWA_EXTENDED_FRAME_BOUNDS,
    DWMWA_USE_IMMERSIVE_DARK_MODE, DWMWA_VISIBLE_FRAME_BORDER_THICKNESS,
    DWMWA_WINDOW_CORNER_PREFERENCE, DWMWA_BORDER_COLOR,
};
use windows::Win32::Graphics::Gdi::{
    CreateCompatibleDC, CreateDIBSection, DeleteDC, DeleteObject, SelectObject, AC_SRC_ALPHA,
    AC_SRC_OVER, BITMAPINFO, BITMAPINFOHEADER, BI_RGB, BLENDFUNCTION, DIB_RGB_COLORS,
};
use windows::Win32::UI::Shell::{SHQueryUserNotificationState, QUNS_RUNNING_D3D_FULL_SCREEN};
use windows::Win32::UI::WindowsAndMessaging::{
    AllowSetForegroundWindow, BringWindowToTop, GetAncestor, GetClassNameW, GetForegroundWindow,
    GetWindow, GetWindowLongPtrW, GetWindowRect, GetWindowTextLengthW, GetWindowTextW,
    GetWindowThreadProcessId, IsHungAppWindow, IsIconic, IsWindow, IsWindowVisible, IsZoomed,
    SendMessageTimeoutW, SetForegroundWindow, SetWindowPos, ShowWindow, UpdateLayeredWindow,
    GA_ROOT, GWL_EXSTYLE, GWL_STYLE, GW_HWNDPREV, HWND_TOPMOST, SMTO_ABORTIFHUNG, SWP_NOACTIVATE,
    SWP_NOMOVE, SWP_NOSIZE, SWP_SHOWWINDOW, SW_RESTORE, ULW_ALPHA, WM_NULL, WS_EX_TOPMOST,
};
use windows::Win32::System::Threading::{AttachThreadInput, GetCurrentThreadId};
use windows::Win32::UI::Input::KeyboardAndMouse::GetAsyncKeyState;

pub const ERROR_ACCESS_DENIED_CODE: u32 = 5;
pub const ERROR_UNTRUSTED_MOUNT_POINT_CODE: i32 = 448;
pub const ERROR_TIMEOUT_CODE: u32 = 1460;

pub const DWMWA_CAPTION_COLOR: u32 = 35;

pub const VK_SHIFT: i32 = 0x10;
pub const VK_CONTROL: i32 = 0x11;
pub const VK_MENU: i32 = 0x12;
pub const VK_LWIN: i32 = 0x5B;
pub const VK_RWIN: i32 = 0x5C;

pub const WS_EX_LAYOUTRTL: u32 = 0x0040_0000;

/// Encode une chaîne Rust en UTF-16 terminée par NUL.
pub fn wide(s: &str) -> Vec<u16> {
    OsStr::new(s).encode_wide().chain(std::iter::once(0)).collect()
}

/// Convertit un `RECT` Win32 en `RectI`.
pub fn rect_to_i(r: RECT) -> RectI {
    RectI::new(r.left, r.top, r.right, r.bottom)
}

/// Convertit un `RectI` en `RECT` Win32.
pub fn rect_from_i(r: RectI) -> RECT {
    RECT {
        left: r.left,
        top: r.top,
        right: r.right,
        bottom: r.bottom,
    }
}

pub fn hwnd(h: isize) -> HWND {
    HWND(h as *mut core::ffi::c_void)
}

pub fn is_key_down(vk: i32) -> bool {
    // SAFETY: GetAsyncKeyState est une lecture d'état clavier sans pointeur.
    unsafe { (GetAsyncKeyState(vk) as u16 & 0x8000) != 0 }
}

pub fn exists(h: isize) -> bool {
    if h == 0 {
        return false;
    }
    // SAFETY: IsWindow vérifie la validité du handle sans le déréférencer.
    unsafe { IsWindow(Some(hwnd(h))).as_bool() }
}

pub fn is_visible(h: isize) -> bool {
    if h == 0 {
        return false;
    }
    // SAFETY: IsWindowVisible accepte un HWND quelconque.
    unsafe { IsWindowVisible(hwnd(h)).as_bool() }
}

pub fn is_minimized(h: isize) -> bool {
    // SAFETY: IsIconic accepte un HWND quelconque.
    unsafe { IsIconic(hwnd(h)).as_bool() }
}

pub fn is_maximized(h: isize) -> bool {
    // SAFETY: IsZoomed accepte un HWND quelconque.
    unsafe { IsZoomed(hwnd(h)).as_bool() }
}

pub fn is_hung(h: isize) -> bool {
    // SAFETY: IsHungAppWindow accepte un HWND quelconque.
    unsafe { IsHungAppWindow(hwnd(h)).as_bool() }
}

/// Vérifie qu'une fenêtre étrangère répond dans les 5 s pour éviter de figer Sector.
pub fn responds(h: isize) -> bool {
    if h == 0 {
        return false;
    }
    if is_hung(h) {
        return false;
    }
    let mut result: usize = 0;
    // SAFETY: SendMessageTimeoutW envoie WM_NULL sans tampon externe.
    let res = unsafe {
        SendMessageTimeoutW(
            hwnd(h),
            WM_NULL,
            WPARAM(0),
            LPARAM(0),
            SMTO_ABORTIFHUNG,
            5000,
            Some(&mut result),
        )
    };
    if res.0 != 0 {
        return true;
    }
    // SAFETY: Lecture du dernier code d'erreur thread-local.
    let err = unsafe { windows::Win32::Foundation::GetLastError().0 };
    err != ERROR_TIMEOUT_CODE && !is_hung(h)
}

pub fn style(h: isize) -> u32 {
    // SAFETY: GetWindowLongPtrW retourne 0 si le handle est invalide.
    unsafe { GetWindowLongPtrW(hwnd(h), GWL_STYLE) as u32 }
}

pub fn ex_style(h: isize) -> u32 {
    // SAFETY: GetWindowLongPtrW retourne 0 si le handle est invalide.
    unsafe { GetWindowLongPtrW(hwnd(h), GWL_EXSTYLE) as u32 }
}

pub fn class_name(h: isize) -> String {
    let mut buf = [0u16; 256];
    // SAFETY: buf est un tampon mutable valide de 256 u16.
    let len = unsafe { GetClassNameW(hwnd(h), &mut buf) };
    if len <= 0 {
        return String::new();
    }
    String::from_utf16_lossy(&buf[..len as usize])
}

pub fn title(h: isize) -> String {
    // SAFETY: GetWindowTextLengthW ne déréférence aucun tampon.
    let n = unsafe { GetWindowTextLengthW(hwnd(h)) };
    if n <= 0 {
        return String::new();
    }
    let cap = (n as usize).min(1023) + 1;
    let mut buf = vec![0u16; cap];
    // SAFETY: buf est alloué avec cap u16.
    let len = unsafe { GetWindowTextW(hwnd(h), &mut buf) };
    if len <= 0 {
        return String::new();
    }
    String::from_utf16_lossy(&buf[..len as usize])
}

pub fn window_rect(h: isize) -> Option<RectI> {
    let mut r = RECT::default();
    // SAFETY: r est une structure RECT initialisée sur la pile.
    unsafe { GetWindowRect(hwnd(h), &mut r).ok()? };
    Some(rect_to_i(r))
}

pub fn visible_rect(h: isize) -> Option<RectI> {
    let mut r = RECT::default();
    // SAFETY: DwmGetWindowAttribute écrit un RECT de taille size_of::<RECT>().
    let hr = unsafe {
        DwmGetWindowAttribute(
            hwnd(h),
            DWMWA_EXTENDED_FRAME_BOUNDS,
            (&mut r as *mut RECT).cast(),
            std::mem::size_of::<RECT>() as u32,
        )
    };
    if hr.is_ok() {
        Some(rect_to_i(r))
    } else {
        window_rect(h)
    }
}

pub fn frame_border(h: isize) -> i32 {
    let mut v: i32 = 1;
    // SAFETY: DwmGetWindowAttribute écrit un i32.
    let hr = unsafe {
        DwmGetWindowAttribute(
            hwnd(h),
            DWMWA_VISIBLE_FRAME_BORDER_THICKNESS,
            (&mut v as *mut i32).cast(),
            std::mem::size_of::<i32>() as u32,
        )
    };
    if hr.is_ok() && (0..=8).contains(&v) {
        v
    } else {
        1
    }
}

pub fn caption_button_bounds(h: isize) -> Option<RectI> {
    let mut r = RECT::default();
    // SAFETY: DwmGetWindowAttribute écrit un RECT.
    let hr = unsafe {
        DwmGetWindowAttribute(
            hwnd(h),
            DWMWA_CAPTION_BUTTON_BOUNDS,
            (&mut r as *mut RECT).cast(),
            std::mem::size_of::<RECT>() as u32,
        )
    };
    if hr.is_err() {
        return None;
    }
    let w = window_rect(h)?;
    let rel = rect_to_i(r);
    if rel.is_empty() {
        None
    } else {
        Some(rel.offset(w.left, w.top))
    }
}

pub fn is_cloaked(h: isize) -> bool {
    let mut v: i32 = 0;
    // SAFETY: DwmGetWindowAttribute écrit un i32.
    let hr = unsafe {
        DwmGetWindowAttribute(
            hwnd(h),
            DWMWA_CLOAKED,
            (&mut v as *mut i32).cast(),
            std::mem::size_of::<i32>() as u32,
        )
    };
    hr.is_ok() && v != 0
}

pub fn set_seamless(h: isize, on: bool) {
    let corner: i32 = if on { 1 } else { 0 }; // DWMWCP_DONOTROUND : DWMWCP_DEFAULT
    let border: i32 = if on { 0xFFFFFFFEu32 as i32 } else { -1 }; // DWMWA_COLOR_NONE : DEFAULT
    // SAFETY: DwmSetWindowAttribute lit un i32 valide sur la pile.
    unsafe {
        let _ = DwmSetWindowAttribute(
            hwnd(h),
            DWMWA_WINDOW_CORNER_PREFERENCE,
            (&corner as *const i32).cast(),
            std::mem::size_of::<i32>() as u32,
        );
        let _ = DwmSetWindowAttribute(
            hwnd(h),
            DWMWA_BORDER_COLOR,
            (&border as *const i32).cast(),
            std::mem::size_of::<i32>() as u32,
        );
    }
}

pub fn set_immersive_dark_mode(h: isize, dark: bool) {
    let v: i32 = if dark { 1 } else { 0 };
    // SAFETY: DwmSetWindowAttribute lit un i32 sur la pile.
    unsafe {
        let _ = DwmSetWindowAttribute(
            hwnd(h),
            DWMWA_USE_IMMERSIVE_DARK_MODE,
            (&v as *const i32).cast(),
            std::mem::size_of::<i32>() as u32,
        );
    }
}

pub fn set_caption_color(h: isize, r: u8, g: u8, b: u8) {
    let colorref: u32 = r as u32 | ((g as u32) << 8) | ((b as u32) << 16);
    // SAFETY: DwmSetWindowAttribute lit un u32 sur la pile.
    unsafe {
        let _ = DwmSetWindowAttribute(
            hwnd(h),
            DWMWINDOWATTRIBUTE(DWMWA_CAPTION_COLOR as i32),
            (&colorref as *const u32).cast(),
            std::mem::size_of::<u32>() as u32,
        );
    }
}

pub fn foreground() -> isize {
    // SAFETY: GetForegroundWindow ne prend aucun argument.
    unsafe { GetForegroundWindow().0 as isize }
}

pub fn get_ancestor_root(h: isize) -> isize {
    // SAFETY: GetAncestor ne prend aucun pointeur.
    unsafe { GetAncestor(hwnd(h), GA_ROOT).0 as isize }
}

pub fn get_window_pid(h: isize) -> u32 {
    let mut pid: u32 = 0;
    // SAFETY: pid est initialisé sur la pile.
    unsafe {
        GetWindowThreadProcessId(hwnd(h), Some(&mut pid));
    }
    pid
}

pub fn get_window_thread_pid(h: isize) -> (u32, u32) {
    let mut pid: u32 = 0;
    // SAFETY: pid est initialisé sur la pile.
    let tid = unsafe { GetWindowThreadProcessId(hwnd(h), Some(&mut pid)) };
    (tid, pid)
}

pub fn allow_set_foreground_window(pid: u32) {
    // SAFETY: Appel Win32 simple sans pointeur.
    unsafe {
        let _ = AllowSetForegroundWindow(pid);
    }
}

pub fn activate(h: isize) {
    if !responds(h) {
        return;
    }
    // SAFETY: Manipulation standard du premier plan avec AttachThreadInput sécurisé.
    unsafe {
        let w = hwnd(h);
        if IsIconic(w).as_bool() {
            let _ = ShowWindow(w, SW_RESTORE);
        }
        if SetForegroundWindow(w).as_bool() {
            return;
        }
        let fg = GetForegroundWindow();
        if !responds(fg.0 as isize) {
            return;
        }
        let fg_thread = GetWindowThreadProcessId(fg, None);
        let me = GetCurrentThreadId();
        if fg_thread != me && fg_thread != 0 {
            let _ = AttachThreadInput(me, fg_thread, true);
        }
        let _ = BringWindowToTop(w);
        let _ = SetForegroundWindow(w);
        if fg_thread != me && fg_thread != 0 {
            let _ = AttachThreadInput(me, fg_thread, false);
        }
    }
}

pub fn exclusive_fullscreen_running() -> bool {
    // SAFETY: SHQueryUserNotificationState retourne l'état courant.
    unsafe {
        matches!(SHQueryUserNotificationState(), Ok(QUNS_RUNNING_D3D_FULL_SCREEN))
    }
}

/// Montre une fenêtre `WS_EX_TOPMOST` sans l'activer juste au-dessus de `target`.
pub fn show_just_above(overlay: isize, target: isize) {
    let overlay_h = hwnd(overlay);
    let mut after = unsafe { GetWindow(hwnd(target), GW_HWNDPREV) }.unwrap_or_default();
    for _ in 0..2000 {
        if after.0.is_null() {
            break;
        }
        if after.0 as isize != overlay && (ex_style(after.0 as isize) & WS_EX_TOPMOST.0) != 0 {
            break;
        }
        // SAFETY: GW_HWNDPREV retourne le HWND précédent dans l'ordre Z.
        after = unsafe { GetWindow(after, GW_HWNDPREV) }.unwrap_or_default();
    }
    let flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW;
    // SAFETY: SetWindowPos est appelé avec des dimensions inchangées.
    let ok = if !after.0.is_null() {
        unsafe { SetWindowPos(overlay_h, Some(after), 0, 0, 0, 0, flags).is_ok() }
    } else {
        false
    };
    if !ok {
        // SAFETY: Repli en haut de la pile topmost.
        unsafe {
            let _ = SetWindowPos(overlay_h, Some(HWND_TOPMOST), 0, 0, 0, 0, flags);
        }
    }
}

/// Met à jour une fenêtre `WS_EX_LAYERED` à partir d'un tampon BGRA pré-multiplié (top-down).
pub fn set_layered_bgra(h: isize, x: i32, y: i32, width: i32, height: i32, bgra_premul: &[u8]) -> bool {
    if width <= 0 || height <= 0 || bgra_premul.len() < (width as usize) * (height as usize) * 4 {
        return false;
    }
    // SAFETY: Création d'un DIB 32-bit top-down, copie du buffer et UpdateLayeredWindow avec nettoyage complet.
    unsafe {
        let hdc_mem = CreateCompatibleDC(None);
        if hdc_mem.is_invalid() {
            return false;
        }
        let bmi = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: width,
                biHeight: -height, // top-down
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB.0,
                ..Default::default()
            },
            ..Default::default()
        };
        let mut bits: *mut core::ffi::c_void = std::ptr::null_mut();
        let Ok(dib) = CreateDIBSection(Some(hdc_mem), &bmi, DIB_RGB_COLORS, &mut bits, None, 0) else {
            let _ = DeleteDC(hdc_mem);
            return false;
        };
        if bits.is_null() {
            let _ = DeleteObject(dib.into());
            let _ = DeleteDC(hdc_mem);
            return false;
        }
        let byte_len = (width as usize) * (height as usize) * 4;
        std::ptr::copy_nonoverlapping(bgra_premul.as_ptr(), bits.cast::<u8>(), byte_len);

        let old = SelectObject(hdc_mem, dib.into());
        let dst = POINT { x, y };
        let size = windows::Win32::Foundation::SIZE { cx: width, cy: height };
        let src = POINT { x: 0, y: 0 };
        let blend = BLENDFUNCTION {
            BlendOp: AC_SRC_OVER as u8,
            BlendFlags: 0,
            SourceConstantAlpha: 255,
            AlphaFormat: AC_SRC_ALPHA as u8,
        };
        let res = UpdateLayeredWindow(
            hwnd(h),
            None,
            Some(&dst),
            Some(&size),
            Some(hdc_mem),
            Some(&src),
            COLORREF(0),
            Some(&blend),
            ULW_ALPHA,
        )
        .is_ok();
        SelectObject(hdc_mem, old);
        let _ = DeleteObject(dib.into());
        let _ = DeleteDC(hdc_mem);
        res
    }
}

pub fn show_message_box(title: &str, text: &str, flags: u32) -> i32 {
    let t = wide(title);
    let m = wide(text);
    // SAFETY: Les pointeurs UTF-16 restent valides pendant toute la durée de MessageBoxW.
    unsafe {
        windows::Win32::UI::WindowsAndMessaging::MessageBoxW(
            None,
            PCWSTR(m.as_ptr()),
            PCWSTR(t.as_ptr()),
            windows::Win32::UI::WindowsAndMessaging::MESSAGEBOX_STYLE(flags),
        )
        .0
    }
}

pub fn pcwstr(buf: &[u16]) -> PCWSTR {
    PCWSTR(buf.as_ptr())
}

pub fn pwstr(buf: &mut [u16]) -> PWSTR {
    PWSTR(buf.as_mut_ptr())
}

pub fn close_handle(h: HANDLE) {
    if !h.is_invalid() && !h.0.is_null() {
        // SAFETY: Fermeture unique d'un handle Win32 valide.
        unsafe {
            let _ = windows::Win32::Foundation::CloseHandle(h);
        }
    }
}

/// Pré-multiplie un pixel RGBA (sRGB non pré-multiplié) en BGRA pré-multiplié pour `UpdateLayeredWindow`.
#[inline]
pub fn pack_bgra_premul(r: u8, g: u8, b: u8, a: u8) -> [u8; 4] {
    let af = a as u16;
    let rp = ((r as u16 * af + 127) / 255) as u8;
    let gp = ((g as u16 * af + 127) / 255) as u8;
    let bp = ((b as u16 * af + 127) / 255) as u8;
    [bp, gp, rp, a]
}
