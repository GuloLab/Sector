use crate::windows::win32;
use sector_core::{PlacementMath, RectI, Thickness, WindowFacts, WindowStyles};
use sector_engine::{MonitorInfo, MoveResult};
use std::cell::RefCell;
use std::collections::HashMap;
use std::path::Path;
use std::process::Command;
use windows::core::BOOL;
use windows::Win32::Foundation::{HWND, LPARAM};
use windows::Win32::Security::{
    CheckTokenMembership, CreateWellKnownSid, WinBuiltinAdministratorsSid, PSID,
    SECURITY_MAX_SID_SIZE,
};
use windows::Win32::System::Threading::{
    OpenProcess, ProcessRedirectionTrustPolicy, QueryFullProcessImageNameW,
    SetProcessMitigationPolicy, PROCESS_MITIGATION_POLICY, PROCESS_NAME_WIN32,
    PROCESS_QUERY_LIMITED_INFORMATION,
};
use windows::Win32::UI::HiDpi::GetSystemMetricsForDpi;
use windows::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GetWindow, GetWindowPlacement, SetWindowPos, ShowWindow, GW_OWNER,
    SM_CXFIXEDFRAME, SM_CXPADDEDBORDER, SM_CXSIZEFRAME, SM_CYFIXEDFRAME, SM_CYSIZEFRAME,
    SWP_NOACTIVATE, SWP_NOOWNERZORDER, SWP_NOSENDCHANGING, SWP_NOZORDER, SW_RESTORE,
    WINDOWPLACEMENT,
};

thread_local! {
    static PROCESS_NAMES: RefCell<HashMap<(isize, u32), String>> = RefCell::new(HashMap::new());
}

pub fn own_pid() -> u32 {
    std::process::id()
}

pub fn is_own_process(hwnd: isize) -> bool {
    win32::get_window_pid(hwnd) == own_pid()
}

pub fn process_name(hwnd: isize) -> String {
    let pid = win32::get_window_pid(hwnd);
    if pid == 0 {
        return String::new();
    }
    let key = (hwnd, pid);
    if let Some(cached) = PROCESS_NAMES.with(|m| m.borrow().get(&key).cloned()) {
        return cached;
    }
    let mut name = String::new();
    // SAFETY: OpenProcess avec PROCESS_QUERY_LIMITED_INFORMATION et fermeture systématique du handle.
    unsafe {
        if let Ok(h) = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) {
            let mut buf = [0u16; 1024];
            let mut size = buf.len() as u32;
            if QueryFullProcessImageNameW(h, PROCESS_NAME_WIN32, win32::pwstr(&mut buf), &mut size)
                .is_ok()
            {
                let full = String::from_utf16_lossy(&buf[..size as usize]);
                if let Some(file) = Path::new(&full).file_name() {
                    name = file.to_string_lossy().into_owned();
                }
            }
            win32::close_handle(h);
        }
    }
    PROCESS_NAMES.with(|m| {
        let mut map = m.borrow_mut();
        if map.len() > 512 {
            map.clear();
        }
        map.insert(key, name.clone());
    });
    name
}

pub fn facts(hwnd: isize) -> WindowFacts {
    let owner = unsafe { GetWindow(win32::hwnd(hwnd), GW_OWNER) }
        .map(|w| !w.0.is_null())
        .unwrap_or(false);
    WindowStyles::to_facts(
        win32::class_name(hwnd),
        win32::title(hwnd),
        process_name(hwnd),
        win32::style(hwnd),
        win32::ex_style(hwnd),
        owner,
        win32::is_visible(hwnd),
        win32::is_cloaked(hwnd),
        is_own_process(hwnd),
    )
}

pub fn is_top_level(hwnd: isize) -> bool {
    hwnd != 0 && win32::get_ancestor_root(hwnd) == hwnd
}

pub fn frame_margins(hwnd: isize) -> Thickness {
    let (Some(wr), Some(vr)) = (win32::window_rect(hwnd), win32::visible_rect(hwnd)) else {
        return Thickness::default();
    };
    Thickness::between(wr, vr).clamp_non_negative()
}

pub fn default_max_inset(hwnd: isize, dpi: i32) -> Thickness {
    let style = win32::style(hwnd);
    let d = dpi.max(96) as u32;
    // SAFETY: GetSystemMetricsForDpi lit uniquement des métriques système.
    unsafe {
        let pad = GetSystemMetricsForDpi(SM_CXPADDEDBORDER, d);
        let (cx, cy) = if (style & WindowStyles::WS_THICKFRAME) != 0 {
            (
                GetSystemMetricsForDpi(SM_CXSIZEFRAME, d) + pad,
                GetSystemMetricsForDpi(SM_CYSIZEFRAME, d) + pad,
            )
        } else if (style & WindowStyles::WS_CAPTION) == WindowStyles::WS_CAPTION {
            (
                GetSystemMetricsForDpi(SM_CXFIXEDFRAME, d) + pad,
                GetSystemMetricsForDpi(SM_CYFIXEDFRAME, d) + pad,
            )
        } else {
            return Thickness::default();
        };
        Thickness::new(cx, cy, cx, cy)
    }
}

pub fn normal_rect(hwnd: isize, primary: Option<&MonitorInfo>) -> Option<RectI> {
    let mut wp = WINDOWPLACEMENT {
        length: std::mem::size_of::<WINDOWPLACEMENT>() as u32,
        ..Default::default()
    };
    // SAFETY: wp est initialisé avec sa taille exacte.
    unsafe { GetWindowPlacement(win32::hwnd(hwnd), &mut wp).ok()? };
    let mut r = win32::rect_to_i(wp.rcNormalPosition);
    if (win32::ex_style(hwnd) & WindowStyles::WS_EX_TOOLWINDOW) == 0
        && let Some(p) = primary
    {
        r = r.offset(
            p.work_area.left - p.bounds.left,
            p.work_area.top - p.bounds.top,
        );
    }
    Some(r)
}

pub fn set_rect(hwnd: isize, r: RectI, force: bool) -> MoveResult {
    if !win32::responds(hwnd) {
        return MoveResult::Failed;
    }
    let mut flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
    if force {
        flags |= SWP_NOSENDCHANGING;
    }
    // SAFETY: SetWindowPos est appelé sur une fenêtre réactive sans pointeur externe.
    let res = unsafe { SetWindowPos(win32::hwnd(hwnd), None, r.left, r.top, r.width(), r.height(), flags) };
    if res.is_ok() {
        return MoveResult::Ok;
    }
    // SAFETY: Lecture du dernier code d'erreur thread-local.
    let err = unsafe { windows::Win32::Foundation::GetLastError().0 };
    if err == win32::ERROR_ACCESS_DENIED_CODE {
        MoveResult::AccessDenied
    } else {
        MoveResult::Failed
    }
}

pub fn show(hwnd: isize, cmd: windows::Win32::UI::WindowsAndMessaging::SHOW_WINDOW_CMD) {
    if win32::responds(hwnd) {
        // SAFETY: ShowWindow est appelé uniquement si la fenêtre répond.
        unsafe {
            let _ = ShowWindow(win32::hwnd(hwnd), cmd);
        }
    }
}

pub fn place_visible(hwnd: isize, visible: RectI) -> MoveResult {
    if win32::is_minimized(hwnd) || win32::is_maximized(hwnd) {
        show(hwnd, SW_RESTORE);
    }
    let margins = frame_margins(hwnd);
    let res = set_rect(hwnd, PlacementMath::window_rect_for_visible(visible, margins), false);
    if res != MoveResult::Ok {
        return res;
    }
    let after = frame_margins(hwnd);
    if after != margins {
        return set_rect(hwnd, PlacementMath::window_rect_for_visible(visible, after), false);
    }
    res
}

pub fn top_level_windows_z_order() -> Vec<isize> {
    let mut list: Vec<isize> = Vec::new();
    unsafe extern "system" fn enum_proc(hwnd: HWND, lparam: LPARAM) -> BOOL {
        // SAFETY: lparam pointe vers le Vec vivant pendant toute la durée de EnumWindows.
        let list = unsafe { &mut *(lparam.0 as *mut Vec<isize>) };
        list.push(hwnd.0 as isize);
        BOOL(1)
    }
    // SAFETY: list reste immobile sur la pile pendant EnumWindows (synchrone).
    unsafe {
        let _ = EnumWindows(Some(enum_proc), LPARAM(&mut list as *mut Vec<isize> as isize));
    }
    list
}

pub fn is_process_elevated() -> bool {
    let mut sid_buf = [0u8; SECURITY_MAX_SID_SIZE as usize];
    let mut sid_len = sid_buf.len() as u32;
    let psid = PSID(sid_buf.as_mut_ptr().cast());
    // SAFETY: Correspond exactement à WindowsPrincipal.IsInRole(WindowsBuiltInRole.Administrator) :
    // détecte correctement runas /trustlevel:0x20000 même dans Windows Sandbox.
    unsafe {
        if CreateWellKnownSid(WinBuiltinAdministratorsSid, None, Some(psid), &mut sid_len).is_err() {
            return false;
        }
        let mut is_member = BOOL(0);
        if CheckTokenMembership(None, psid, &mut is_member).is_err() {
            return false;
        }
        is_member.as_bool()
    }
}

/// Active `ProcessRedirectionTrustPolicy` pour refuser toute jonction créée sans droits admin.
pub fn refuse_untrusted_junctions() -> bool {
    // PROCESS_MITIGATION_REDIRECTION_TRUST_POLICY = un u32 avec EnforceRedirectionTrust = bit 0
    let enforce: u32 = 1;
    // SAFETY: enforce est un u32 valide sur la pile (taille 4 octets requise par ProcessRedirectionTrustPolicy).
    unsafe {
        SetProcessMitigationPolicy(
            PROCESS_MITIGATION_POLICY(ProcessRedirectionTrustPolicy.0),
            (&enforce as *const u32).cast(),
            std::mem::size_of::<u32>(),
        )
        .is_ok()
    }
}

/// Vérifie si Windows refuse le chemin à cause de `ProcessRedirectionTrustPolicy` (erreur 448).
pub fn is_behind_untrusted_junction(path: &Path) -> bool {
    match std::fs::symlink_metadata(path) {
        Ok(_) => false,
        Err(e) => e.raw_os_error() == Some(win32::ERROR_UNTRUSTED_MOUNT_POINT_CODE),
    }
}

/// Ouvre un fichier ou dossier sans utiliser les associations modifiables quand Sector est élevé.
pub fn open_with_shell(path: &str) {
    if is_process_elevated() {
        let is_dir = Path::new(path).is_dir();
        let exe = if is_dir {
            let windir = std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".to_string());
            Path::new(&windir).join("explorer.exe")
        } else {
            let windir = std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".to_string());
            Path::new(&windir).join("System32").join("notepad.exe")
        };
        let _ = Command::new(exe).arg(path).spawn();
        return;
    }
    let op = win32::wide("open");
    let target = win32::wide(path);
    // SAFETY: Les pointeurs UTF-16 restent valides pendant ShellExecuteW.
    unsafe {
        let _ = windows::Win32::UI::Shell::ShellExecuteW(
            None,
            win32::pcwstr(&op),
            win32::pcwstr(&target),
            windows::core::PCWSTR::null(),
            windows::core::PCWSTR::null(),
            windows::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL,
        );
    }
}
