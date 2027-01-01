use crate::windows::win32;
use windows::Win32::Foundation::{HWND, LPARAM, LRESULT, WPARAM};
use windows::Win32::Graphics::Gdi::{COLOR_WINDOW, HBRUSH};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::System::Threading::GetCurrentThreadId;
use windows::Win32::UI::WindowsAndMessaging::{
    CallNextHookEx, CreateWindowExW, DefWindowProcW, DispatchMessageW, GetMessageW,
    PostQuitMessage, RegisterClassW, SetWindowsHookExW, ShowWindow, TranslateMessage,
    UnhookWindowsHookEx, HCBT_ACTIVATE, HHOOK, MSG, SW_SHOWNOACTIVATE, WH_CBT, WM_DESTROY,
    WNDCLASSW, WS_EX_NOACTIVATE, WS_OVERLAPPEDWINDOW,
};

unsafe extern "system" fn wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if msg == WM_DESTROY {
        // SAFETY: Termine la boucle de messages de la fenêtre de test.
        unsafe { PostQuitMessage(0) };
        return LRESULT(0);
    }
    // SAFETY: Procédure de fenêtre par défaut Win32.
    unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
}

unsafe extern "system" fn refuse_activation(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code as u32 == HCBT_ACTIVATE {
        return LRESULT(1);
    }
    // SAFETY: Passe les autres codes CBT à la chaîne suivante.
    unsafe { CallNextHookEx(None, code, wparam, lparam) }
}

pub fn run(title: &str, no_activate: bool) -> i32 {
    let cls = win32::wide("Sector.TestWindow");
    let title_w = win32::wide(title);
    // SAFETY: Enregistrement d'une classe Win32 standard, création d'une fenêtre redimensionnable et boucle MSG.
    unsafe {
        let hinst = GetModuleHandleW(None).unwrap_or_default();
        let wc = WNDCLASSW {
            lpfnWndProc: Some(wnd_proc),
            hInstance: hinst.into(),
            lpszClassName: win32::pcwstr(&cls),
            hbrBackground: HBRUSH((COLOR_WINDOW.0 + 1) as *mut core::ffi::c_void),
            ..Default::default()
        };
        RegisterClassW(&wc);
        let hook: Option<HHOOK> = if no_activate {
            SetWindowsHookExW(WH_CBT, Some(refuse_activation), None, GetCurrentThreadId()).ok()
        } else {
            None
        };
        let ex_style = if no_activate {
            WS_EX_NOACTIVATE
        } else {
            Default::default()
        };
        let Ok(hwnd) = CreateWindowExW(
            ex_style,
            win32::pcwstr(&cls),
            win32::pcwstr(&title_w),
            WS_OVERLAPPEDWINDOW,
            200,
            200,
            640,
            420,
            None,
            None,
            Some(hinst.into()),
            None,
        ) else {
            if let Some(h) = hook {
                let _ = UnhookWindowsHookEx(h);
            }
            return 1;
        };
        let _ = ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        let mut msg = MSG::default();
        while GetMessageW(&mut msg, None, 0, 0).as_bool() {
            let _ = TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        if let Some(h) = hook {
            let _ = UnhookWindowsHookEx(h);
        }
    }
    0
}
