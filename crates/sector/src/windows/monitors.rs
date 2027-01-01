use crate::windows::win32;
use sector_core::{Edid, MonitorIds};
use sector_engine::MonitorInfo;
use std::collections::HashSet;
use windows::core::BOOL;
use windows::Win32::Foundation::{LPARAM, POINT, RECT};
use windows::Win32::Graphics::Gdi::{
    EnumDisplayDevicesW, EnumDisplayMonitors, GetMonitorInfoW, MonitorFromPoint,
    MonitorFromWindow, DISPLAY_DEVICEW, HDC, HMONITOR, MONITORINFO, MONITORINFOEXW,
    MONITOR_DEFAULTTONEAREST,
};
use windows::Win32::System::Registry::{
    RegCloseKey, RegOpenKeyExW, RegQueryValueExW, HKEY, HKEY_LOCAL_MACHINE, KEY_READ, REG_BINARY,
    REG_VALUE_TYPE,
};
use windows::Win32::UI::HiDpi::{GetDpiForMonitor, MDT_EFFECTIVE_DPI};

const EDD_GET_DEVICE_INTERFACE_NAME: u32 = 1;
const MONITORINFOF_PRIMARY: u32 = 1;

pub fn enumerate() -> Vec<MonitorInfo> {
    let mut list: Vec<MonitorInfo> = Vec::new();
    unsafe extern "system" fn proc(
        hmon: HMONITOR,
        _hdc: HDC,
        _rc: *mut RECT,
        data: LPARAM,
    ) -> BOOL {
        // SAFETY: data pointe vers le Vec vivant pendant EnumDisplayMonitors.
        let list = unsafe { &mut *(data.0 as *mut Vec<MonitorInfo>) };
        if let Some(info) = describe(hmon) {
            list.push(info);
        }
        BOOL(1)
    }
    // SAFETY: list vit sur la pile pendant l'énumération synchrone.
    unsafe {
        let _ = EnumDisplayMonitors(
            None,
            None,
            Some(proc),
            LPARAM(&mut list as *mut Vec<MonitorInfo> as isize),
        );
    }
    list.sort_by(|a, b| {
        b.is_primary
            .cmp(&a.is_primary)
            .then_with(|| a.bounds.left.cmp(&b.bounds.left))
            .then_with(|| a.bounds.top.cmp(&b.bounds.top))
    });
    let mut seen = HashSet::new();
    for (i, m) in list.iter_mut().enumerate() {
        if !seen.insert(m.id.clone()) {
            let unique = format!("{}@{}", m.id, m.device_name);
            seen.insert(unique.clone());
            m.id = unique;
        }
        m.number = (i + 1) as i32;
    }
    list
}

fn describe(hmon: HMONITOR) -> Option<MonitorInfo> {
    let mut mi = MONITORINFOEXW {
        monitorInfo: MONITORINFO {
            cbSize: std::mem::size_of::<MONITORINFOEXW>() as u32,
            ..Default::default()
        },
        ..Default::default()
    };
    // SAFETY: mi est dimensionné avec sizeof(MONITORINFOEXW).
    unsafe {
        if !GetMonitorInfoW(hmon, (&mut mi as *mut MONITORINFOEXW).cast()).as_bool() {
            return None;
        }
    }
    let mut dpi_x: u32 = 96;
    let mut dpi_y: u32 = 96;
    // SAFETY: Lecture DPI effectif du moniteur.
    let dpi = unsafe {
        if GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, &mut dpi_x, &mut dpi_y).is_ok() {
            dpi_x as i32
        } else {
            96
        }
    };
    let dev_len = mi
        .szDevice
        .iter()
        .position(|&c| c == 0)
        .unwrap_or(mi.szDevice.len());
    let device_name = String::from_utf16_lossy(&mi.szDevice[..dev_len]);
    let mut id = device_name.clone();
    let mut dd = DISPLAY_DEVICEW {
        cb: std::mem::size_of::<DISPLAY_DEVICEW>() as u32,
        ..Default::default()
    };
    let dev_w = win32::wide(&device_name);
    // SAFETY: dev_w est UTF-16 nul-terminated et dd.cb est renseigné.
    unsafe {
        if EnumDisplayDevicesW(
            win32::pcwstr(&dev_w),
            0,
            &mut dd,
            EDD_GET_DEVICE_INTERFACE_NAME,
        )
        .as_bool()
        {
            let id_len = dd
                .DeviceID
                .iter()
                .position(|&c| c == 0)
                .unwrap_or(dd.DeviceID.len());
            if id_len > 0 {
                let raw_id = String::from_utf16_lossy(&dd.DeviceID[..id_len]);
                id = MonitorIds::normalize(&raw_id);
            }
        }
    }
    let (mm_width, mm_height) = Edid::size_mm(&read_edid(&id));
    Some(MonitorInfo {
        handle: hmon.0 as isize,
        id,
        device_name,
        bounds: win32::rect_to_i(mi.monitorInfo.rcMonitor),
        work_area: win32::rect_to_i(mi.monitorInfo.rcWork),
        dpi,
        is_primary: (mi.monitorInfo.dwFlags & MONITORINFOF_PRIMARY) != 0,
        number: 1,
        mm_width,
        mm_height,
    })
}

fn read_edid(id: &str) -> Vec<u8> {
    let subkey = format!(
        r"SYSTEM\CurrentControlSet\Enum\DISPLAY\{}\Device Parameters",
        id.replace('#', "\\")
    );
    let subkey_w = win32::wide(&subkey);
    let name_w = win32::wide("EDID");
    // SAFETY: Lecture binaire read-only de la clé EDID si accessible.
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(HKEY_LOCAL_MACHINE, win32::pcwstr(&subkey_w), Some(0), KEY_READ, &mut hkey)
            .is_err()
        {
            return Vec::new();
        }
        let mut ty = REG_VALUE_TYPE::default();
        let mut len: u32 = 0;
        let query = RegQueryValueExW(
            hkey,
            win32::pcwstr(&name_w),
            None,
            Some(&mut ty),
            None,
            Some(&mut len),
        );
        if query.is_err() || ty != REG_BINARY || len == 0 || len > 4096 {
            let _ = RegCloseKey(hkey);
            return Vec::new();
        }
        let mut data = vec![0u8; len as usize];
        let ok = RegQueryValueExW(
            hkey,
            win32::pcwstr(&name_w),
            None,
            Some(&mut ty),
            Some(data.as_mut_ptr()),
            Some(&mut len),
        )
        .is_ok();
        let _ = RegCloseKey(hkey);
        if ok {
            data.truncate(len as usize);
            data
        } else {
            Vec::new()
        }
    }
}

pub fn from_window(hwnd: isize) -> isize {
    // SAFETY: MonitorFromWindow retourne le moniteur le plus proche.
    unsafe { MonitorFromWindow(win32::hwnd(hwnd), MONITOR_DEFAULTTONEAREST).0 as isize }
}

pub fn from_cursor() -> isize {
    let mut p = POINT::default();
    // SAFETY: p est initialisé sur la pile.
    unsafe {
        let _ = windows::Win32::UI::WindowsAndMessaging::GetCursorPos(&mut p);
        MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST).0 as isize
    }
}
