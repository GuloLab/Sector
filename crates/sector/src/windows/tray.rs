use crate::windows::message_window::MSG_TRAY;
use crate::windows::win32;
use sector_engine::Log;
use windows::Win32::Foundation::POINT;
use windows::Win32::Graphics::Gdi::{CreateBitmap, DeleteObject};
use windows::Win32::UI::Shell::{
    Shell_NotifyIconW, NIF_ICON, NIF_INFO, NIF_MESSAGE, NIF_TIP, NIIF_ERROR, NIIF_INFO,
    NIIF_WARNING, NIM_ADD, NIM_DELETE, NIM_MODIFY, NOTIFYICONDATAW,
};
use windows::Win32::UI::WindowsAndMessaging::{
    AppendMenuW, CreateIconIndirect, CreatePopupMenu, DestroyIcon, DestroyMenu, GetCursorPos,
    SetForegroundWindow, TrackPopupMenuEx, HICON, ICONINFO, MF_CHECKED, MF_GRAYED, MF_POPUP,
    MF_SEPARATOR, MF_STRING, TPM_BOTTOMALIGN, TPM_LEFTALIGN, TPM_RETURNCMD, TPM_RIGHTBUTTON,
};

#[derive(Debug, Clone, Copy)]
pub enum BalloonIcon {
    Info,
    Warning,
    Error,
}

#[derive(Debug, Clone)]
pub enum MenuItem {
    Label(String),
    Separator,
    Action {
        id: u32,
        text: String,
        checked: bool,
        enabled: bool,
    },
    Submenu {
        text: String,
        items: Vec<MenuItem>,
    },
}

pub struct TrayIcon {
    msg_hwnd: isize,
    active_icon: HICON,
    paused_icon: HICON,
    added: bool,
}

impl TrayIcon {
    pub fn new(msg_hwnd: isize) -> Self {
        let active_icon = draw_icon(true);
        let paused_icon = draw_icon(false);
        let mut tray = Self {
            msg_hwnd,
            active_icon,
            paused_icon,
            added: false,
        };
        tray.add();
        tray
    }

    fn base_nid(&self, icon: HICON, tip: &str) -> NOTIFYICONDATAW {
        let mut nid = NOTIFYICONDATAW {
            cbSize: std::mem::size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: win32::hwnd(self.msg_hwnd),
            uID: 1,
            uFlags: NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage: MSG_TRAY,
            hIcon: icon,
            ..Default::default()
        };
        let tip_w = win32::wide(tip);
        let n = tip_w.len().min(nid.szTip.len());
        nid.szTip[..n].copy_from_slice(&tip_w[..n]);
        nid
    }

    fn add(&mut self) {
        let nid = self.base_nid(self.active_icon, "Sector");
        // SAFETY: Ajout de l'icône de notification Win32.
        let ok = unsafe { Shell_NotifyIconW(NIM_ADD, &nid).as_bool() };
        self.added = ok;
        if !ok {
            Log::warn("Icône de notification non ajoutée.");
        }
    }

    pub fn set_paused(&mut self, paused: bool) {
        if !self.added {
            return;
        }
        let icon = if paused {
            self.paused_icon
        } else {
            self.active_icon
        };
        let tip = if paused {
            sector_core::l::t("Sector (en pause)")
        } else {
            "Sector".to_string()
        };
        let nid = self.base_nid(icon, &tip);
        // SAFETY: Mise à jour de l'icône et de l'info-bulle dans la barre des tâches.
        unsafe {
            let _ = Shell_NotifyIconW(NIM_MODIFY, &nid);
        }
    }

    pub fn balloon(&self, title: &str, text: &str, kind: BalloonIcon) {
        if !self.added {
            return;
        }
        let mut nid = NOTIFYICONDATAW {
            cbSize: std::mem::size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: win32::hwnd(self.msg_hwnd),
            uID: 1,
            uFlags: NIF_INFO,
            dwInfoFlags: match kind {
                BalloonIcon::Info => NIIF_INFO,
                BalloonIcon::Warning => NIIF_WARNING,
                BalloonIcon::Error => NIIF_ERROR,
            },
            ..Default::default()
        };
        let tw = win32::wide(title);
        let nt = tw.len().min(nid.szInfoTitle.len());
        nid.szInfoTitle[..nt].copy_from_slice(&tw[..nt]);
        let mw = win32::wide(text);
        let nm = mw.len().min(nid.szInfo.len());
        nid.szInfo[..nm].copy_from_slice(&mw[..nm]);
        // SAFETY: Affiche une bulle de notification Win32.
        unsafe {
            let _ = Shell_NotifyIconW(NIM_MODIFY, &nid);
        }
    }

    pub fn show_menu(&self, items: &[MenuItem]) -> Option<u32> {
        // SAFETY: Construction, affichage et destruction propre d'un menu popup natif Win32.
        unsafe {
            let menu = build_menu(items)?;
            let mut pt = POINT::default();
            let _ = GetCursorPos(&mut pt);
            let _ = SetForegroundWindow(win32::hwnd(self.msg_hwnd));
            let cmd = TrackPopupMenuEx(
                menu,
                (TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_LEFTALIGN | TPM_BOTTOMALIGN).0,
                pt.x,
                pt.y,
                win32::hwnd(self.msg_hwnd),
                None,
            );
            let _ = DestroyMenu(menu);
            let id = cmd.0 as u32;
            if id != 0 { Some(id) } else { None }
        }
    }
}

unsafe fn build_menu(items: &[MenuItem]) -> Option<windows::Win32::UI::WindowsAndMessaging::HMENU> {
    let menu = unsafe { CreatePopupMenu().ok()? };
    for item in items {
        match item {
            MenuItem::Separator => unsafe {
                let _ = AppendMenuW(menu, MF_SEPARATOR, 0, windows::core::PCWSTR::null());
            },
            MenuItem::Label(text) => {
                let w = win32::wide(text);
                unsafe {
                    let _ = AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, win32::pcwstr(&w));
                }
            }
            MenuItem::Action {
                id,
                text,
                checked,
                enabled,
            } => {
                let w = win32::wide(text);
                let mut flags = MF_STRING;
                if *checked {
                    flags |= MF_CHECKED;
                }
                if !*enabled {
                    flags |= MF_GRAYED;
                }
                unsafe {
                    let _ = AppendMenuW(menu, flags, *id as usize, win32::pcwstr(&w));
                }
            }
            MenuItem::Submenu { text, items: sub } => {
                if let Some(sub_h) = unsafe { build_menu(sub) } {
                    let w = win32::wide(text);
                    unsafe {
                        let _ = AppendMenuW(
                            menu,
                            MF_POPUP | MF_STRING,
                            sub_h.0 as usize,
                            win32::pcwstr(&w),
                        );
                    }
                }
            }
        }
    }
    Some(menu)
}

impl Drop for TrayIcon {
    fn drop(&mut self) {
        if self.added {
            let nid = NOTIFYICONDATAW {
                cbSize: std::mem::size_of::<NOTIFYICONDATAW>() as u32,
                hWnd: win32::hwnd(self.msg_hwnd),
                uID: 1,
                ..Default::default()
            };
            // SAFETY: Retire l'icône de la barre des tâches.
            unsafe {
                let _ = Shell_NotifyIconW(NIM_DELETE, &nid);
            }
        }
        // SAFETY: Libère les deux HICON créés en mémoire.
        unsafe {
            if !self.active_icon.is_invalid() {
                let _ = DestroyIcon(self.active_icon);
            }
            if !self.paused_icon.is_invalid() {
                let _ = DestroyIcon(self.paused_icon);
            }
        }
    }
}

/// Dessine l'icône Sector 32×32 (deux zones imbriquées sarcelle ou gris en pause).
fn draw_icon(active: bool) -> HICON {
    let size = 32usize;
    let mut bgra = vec![0u8; size * size * 4];
    let top = if active { (15u8, 118u8, 110u8) } else { (142u8, 142u8, 147u8) };
    let bot = if active { (20u8, 184u8, 166u8) } else { (102u8, 102u8, 107u8) };
    for y in 0..size {
        for x in 0..size {
            let in_box = (3..29).contains(&x) && (3..29).contains(&y);
            if !in_box {
                continue;
            }
            // Deux zones L imbriquées inspirées du logo Sector
            let gap = (x == 15 || x == 16) && (3..19).contains(&y)
                || (y == 15 || y == 16) && (13..29).contains(&x);
            if gap {
                continue;
            }
            let is_top = y < 15 || (x < 15 && y < 19);
            let (r, g, b) = if is_top { top } else { bot };
            // Coins légèrement arrondis
            let corner = (x < 6 && y < 6)
                || (x > 25 && y < 6)
                || (x < 6 && y > 25)
                || (x > 25 && y > 25);
            let a = if corner {
                let cx = if x < 6 { 6.0 } else { 25.0 };
                let cy = if y < 6 { 6.0 } else { 25.0 };
                let dist = ((x as f32 - cx).powi(2) + (y as f32 - cy).powi(2)).sqrt();
                if dist > 3.5 { 0u8 } else { 255u8 }
            } else {
                255u8
            };
            let idx = (y * size + x) * 4;
            bgra[idx] = b;
            bgra[idx + 1] = g;
            bgra[idx + 2] = r;
            bgra[idx + 3] = a;
        }
    }
    let mask = vec![0u8; size * size / 8];
    // SAFETY: Création d'un HICON à partir des bitmaps couleur 32-bit et masque 1-bit.
    unsafe {
        let hbm_color = CreateBitmap(size as i32, size as i32, 1, 32, Some(bgra.as_ptr().cast()));
        let hbm_mask = CreateBitmap(size as i32, size as i32, 1, 1, Some(mask.as_ptr().cast()));
        let info = ICONINFO {
            fIcon: true.into(),
            xHotspot: 0,
            yHotspot: 0,
            hbmMask: hbm_mask,
            hbmColor: hbm_color,
        };
        let icon = CreateIconIndirect(&info).unwrap_or_default();
        let _ = DeleteObject(hbm_color.into());
        let _ = DeleteObject(hbm_mask.into());
        icon
    }
}
