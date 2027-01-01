use crate::windows::win32;
use sector_core::RectI;
use sector_engine::MonitorState;
use std::collections::{HashMap, HashSet};
use windows::Win32::Foundation::{COLORREF, HWND, LPARAM, LRESULT, RECT, WPARAM};
use windows::Win32::Graphics::Gdi::{
    CreateCompatibleDC, CreateDIBSection, CreateFontW, DeleteDC, DeleteObject, DrawTextW,
    SelectObject, SetBkMode, SetTextColor, BITMAPINFO, BITMAPINFOHEADER, BI_RGB, CLIP_DEFAULT_PRECIS,
    DEFAULT_CHARSET, DEFAULT_QUALITY, DIB_RGB_COLORS, DT_CENTER, DT_SINGLELINE, DT_VCENTER,
    FF_DONTCARE, FW_BOLD, FW_NORMAL, OUT_DEFAULT_PRECIS, TRANSPARENT,
};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, KillTimer, RegisterClassW, SetTimer,
    SetWindowPos, ShowWindow, HWND_TOPMOST, SWP_NOACTIVATE, SWP_SHOWWINDOW, SW_HIDE,
    WM_MOUSEACTIVATE, WM_TIMER, WNDCLASSW, WS_EX_LAYERED, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW,
    WS_EX_TOPMOST, WS_EX_TRANSPARENT, WS_POPUP, MA_NOACTIVATE,
};

const OVERLAY_CLASS: &str = "Sector.OverlayClass";
const TIMER_FLASH: usize = 0x5101;
const TIMER_OSD: usize = 0x5102;

fn ensure_overlay_class() {
    static INIT: std::sync::Once = std::sync::Once::new();
    INIT.call_once(|| {
        unsafe extern "system" fn wnd_proc(
            hwnd: HWND,
            msg: u32,
            wparam: WPARAM,
            lparam: LPARAM,
        ) -> LRESULT {
            if msg == WM_MOUSEACTIVATE {
                return LRESULT(MA_NOACTIVATE as isize);
            }
            if msg == WM_TIMER {
                // SAFETY: Cache la fenêtre à l'expiration de son minuteur one-shot.
                unsafe {
                    let _ = KillTimer(Some(hwnd), wparam.0);
                    let _ = ShowWindow(hwnd, SW_HIDE);
                }
                return LRESULT(0);
            }
            // SAFETY: Procédure par défaut Win32.
            unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
        }
        let cls = win32::wide(OVERLAY_CLASS);
        // SAFETY: Enregistre la classe de superposition une seule fois.
        unsafe {
            let hinst = GetModuleHandleW(None).unwrap_or_default();
            let wc = WNDCLASSW {
                lpfnWndProc: Some(wnd_proc),
                hInstance: hinst.into(),
                lpszClassName: win32::pcwstr(&cls),
                ..Default::default()
            };
            RegisterClassW(&wc);
        }
    });
}

fn create_overlay_window() -> isize {
    ensure_overlay_class();
    let cls = win32::wide(OVERLAY_CLASS);
    let empty = win32::wide("");
    // SAFETY: Crée une fenêtre layered topmost transparente aux clics et sans activation.
    unsafe {
        let hinst = GetModuleHandleW(None).unwrap_or_default();
        CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE,
            win32::pcwstr(&cls),
            win32::pcwstr(&empty),
            WS_POPUP,
            0,
            0,
            1,
            1,
            None,
            None,
            Some(hinst.into()),
            None,
        )
        .map(|h| h.0 as isize)
        .unwrap_or(0)
    }
}

fn show_hwnd(hwnd: isize, r: RectI) {
    // SAFETY: Affiche sans activer en haut de l'ordre Z.
    unsafe {
        let _ = SetWindowPos(
            win32::hwnd(hwnd),
            Some(HWND_TOPMOST),
            r.left,
            r.top,
            r.width().max(1),
            r.height().max(1),
            SWP_NOACTIVATE | SWP_SHOWWINDOW,
        );
    }
}

fn hide_hwnd(hwnd: isize) {
    // SAFETY: Cache une fenêtre de superposition.
    unsafe {
        let _ = ShowWindow(win32::hwnd(hwnd), SW_HIDE);
    }
}

fn destroy_hwnd(hwnd: isize) {
    if hwnd != 0 {
        // SAFETY: Détruit une fenêtre appartenant à ce processus.
        unsafe {
            let _ = DestroyWindow(win32::hwnd(hwnd));
        }
    }
}

/// Surface RGBA non pré-multipliée, rendue avec texte GDI et convertie en BGRA pré-multiplié.
struct Canvas {
    w: i32,
    h: i32,
    /// BGRA pré-multiplié (top-down) directement compatible `UpdateLayeredWindow`.
    bgra: Vec<u8>,
}

impl Canvas {
    fn new(w: i32, h: i32) -> Self {
        Self {
            w: w.max(1),
            h: h.max(1),
            bgra: vec![0u8; (w.max(1) as usize) * (h.max(1) as usize) * 4],
        }
    }

    fn blend_pixel(&mut self, x: i32, y: i32, r: u8, g: u8, b: u8, a: u8) {
        if x < 0 || y < 0 || x >= self.w || y >= self.h || a == 0 {
            return;
        }
        let idx = ((y * self.w + x) as usize) * 4;
        let sa = a as u32;
        let inv = 255 - sa;
        let db = self.bgra[idx] as u32;
        let dg = self.bgra[idx + 1] as u32;
        let dr = self.bgra[idx + 2] as u32;
        let da = self.bgra[idx + 3] as u32;
        self.bgra[idx] = ((b as u32 * sa + db * inv + 127) / 255) as u8;
        self.bgra[idx + 1] = ((g as u32 * sa + dg * inv + 127) / 255) as u8;
        self.bgra[idx + 2] = ((r as u32 * sa + dr * inv + 127) / 255) as u8;
        self.bgra[idx + 3] = (sa + (da * inv + 127) / 255).min(255) as u8;
    }

    fn fill_rect(&mut self, l: i32, t: i32, r: i32, b: i32, color: (u8, u8, u8, u8)) {
        let l = l.max(0);
        let t = t.max(0);
        let r = r.min(self.w);
        let b = b.min(self.h);
        let (cr, cg, cb, ca) = color;
        for y in t..b {
            for x in l..r {
                self.blend_pixel(x, y, cr, cg, cb, ca);
            }
        }
    }

    fn stroke_rect(&mut self, l: i32, t: i32, r: i32, b: i32, thick: i32, color: (u8, u8, u8, u8)) {
        let th = thick.max(1);
        self.fill_rect(l, t, r, t + th, color);
        self.fill_rect(l, b - th, r, b, color);
        self.fill_rect(l, t + th, l + th, b - th, color);
        self.fill_rect(r - th, t + th, r, b - th, color);
    }

    /// Dessine du texte blanc centré dans le rectangle en préservant un canal alpha lissé.
    #[allow(clippy::too_many_arguments)]
    fn draw_text_centered(&mut self, l: i32, t: i32, r: i32, b: i32, text: &str, px: i32, bold: bool) {
        let rw = r - l;
        let rh = b - t;
        if rw <= 2 || rh <= 2 || text.is_empty() {
            return;
        }
        let face = win32::wide("Segoe UI");
        let text_w = win32::wide(text);
        // SAFETY: Rendu du texte blanc sur fond noir dans un DIB 32-bit temporaire pour extraire l'alpha.
        unsafe {
            let hdc = CreateCompatibleDC(None);
            if hdc.is_invalid() {
                return;
            }
            let bmi = BITMAPINFO {
                bmiHeader: BITMAPINFOHEADER {
                    biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                    biWidth: rw,
                    biHeight: -rh,
                    biPlanes: 1,
                    biBitCount: 32,
                    biCompression: BI_RGB.0,
                    ..Default::default()
                },
                ..Default::default()
            };
            let mut bits: *mut core::ffi::c_void = std::ptr::null_mut();
            let Ok(dib) = CreateDIBSection(Some(hdc), &bmi, DIB_RGB_COLORS, &mut bits, None, 0)
            else {
                let _ = DeleteDC(hdc);
                return;
            };
            let old_bmp = SelectObject(hdc, dib.into());
            let font = CreateFontW(
                -px.max(8),
                0,
                0,
                0,
                if bold { FW_BOLD.0 } else { FW_NORMAL.0 } as i32,
                0,
                0,
                0,
                DEFAULT_CHARSET,
                OUT_DEFAULT_PRECIS,
                CLIP_DEFAULT_PRECIS,
                DEFAULT_QUALITY,
                FF_DONTCARE.0 as u32,
                win32::pcwstr(&face),
            );
            let old_font = SelectObject(hdc, font.into());
            let _ = SetBkMode(hdc, TRANSPARENT);
            let _ = SetTextColor(hdc, COLORREF(0x00FF_FFFF));
            let mut rc = RECT {
                left: 0,
                top: 0,
                right: rw,
                bottom: rh,
            };
            let mut tw = text_w;
            let len = tw.len().saturating_sub(1);
            DrawTextW(
                hdc,
                &mut tw[..len],
                &mut rc,
                DT_CENTER | DT_VCENTER | DT_SINGLELINE,
            );
            let mask = std::slice::from_raw_parts(bits.cast::<u8>(), (rw as usize) * (rh as usize) * 4);
            for y in 0..rh {
                for x in 0..rw {
                    let mi = ((y * rw + x) as usize) * 4;
                    let cov = mask[mi].max(mask[mi + 1]).max(mask[mi + 2]);
                    if cov > 0 {
                        self.blend_pixel(l + x, t + y, 255, 255, 255, cov);
                    }
                }
            }
            SelectObject(hdc, old_font);
            let _ = DeleteObject(font.into());
            SelectObject(hdc, old_bmp);
            let _ = DeleteObject(dib.into());
            let _ = DeleteDC(hdc);
        }
    }
}

pub struct OverlayManager {
    windows: HashMap<String, isize>,
    visible: bool,
}

impl Default for OverlayManager {
    fn default() -> Self {
        Self::new()
    }
}

impl OverlayManager {
    pub fn new() -> Self {
        Self {
            windows: HashMap::new(),
            visible: false,
        }
    }

    pub fn visible(&self) -> bool {
        self.visible
    }

    pub fn show(
        &mut self,
        monitors: &[MonitorState],
        highlight_monitor: Option<&str>,
        highlight: &[usize],
        caption: Option<&str>,
    ) {
        let active_ids: HashSet<&str> = monitors.iter().map(|m| m.id()).collect();
        for (id, &hwnd) in &self.windows {
            if !active_ids.contains(id.as_str()) {
                hide_hwnd(hwnd);
            }
        }
        for ms in monitors {
            let hwnd = *self
                .windows
                .entry(ms.id().to_string())
                .or_insert_with(create_overlay_window);
            if hwnd == 0 {
                continue;
            }
            // SAFETY: Annule un éventuel flash précédent.
            unsafe {
                let _ = KillTimer(Some(win32::hwnd(hwnd)), TIMER_FLASH);
            }
            let b = ms.info.bounds;
            let mut canvas = Canvas::new(b.width(), b.height());
            let hi_slice: &[usize] = if highlight_monitor == Some(ms.id()) {
                highlight
            } else {
                &[]
            };
            for (i, z) in ms.zones.iter().enumerate() {
                let rel = z.offset(-b.left, -b.top);
                let l = rel.left + 2;
                let t = rel.top + 2;
                let r = (rel.right - 2).max(l + 1);
                let bt = (rel.bottom - 2).max(t + 1);
                let on = hi_slice.contains(&i);
                if on {
                    canvas.fill_rect(l, t, r, bt, (15, 118, 110, 210));
                    canvas.stroke_rect(l, t, r, bt, 3, (45, 212, 191, 255));
                } else {
                    canvas.fill_rect(l, t, r, bt, (17, 19, 21, 195));
                    canvas.stroke_rect(l, t, r, bt, 2, (100, 116, 139, 220));
                }
                let num_px = ((r - l).min(bt - t) / 4).clamp(24, 140);
                canvas.draw_text_centered(l, t, r, bt, &(i + 1).to_string(), num_px, true);
                if on && hi_slice.first() == Some(&i) {
                    let drop_txt = sector_core::l::t("Relâcher pour placer ici");
                    let mid = (t + bt) / 2;
                    let sub_t = (mid + num_px / 2).min(bt - 28);
                    canvas.draw_text_centered(
                        l + 8,
                        sub_t,
                        r - 8,
                        (sub_t + 32).min(bt),
                        &drop_txt,
                        16,
                        false,
                    );
                }
            }
            let title = caption.or_else(|| {
                if highlight_monitor.is_none() {
                    Some(ms.layout.name.as_str())
                } else {
                    None
                }
            });
            if let Some(txt) = title
                && !txt.is_empty()
            {
                let box_w = ((txt.chars().count() as i32) * 14 + 48).min(b.width() - 40);
                let box_h = 46;
                let bl = (b.width() - box_w) / 2;
                let bt = (b.height() as f32 * 0.06) as i32;
                canvas.fill_rect(bl, bt, bl + box_w, bt + box_h, (17, 19, 21, 235));
                canvas.stroke_rect(bl, bt, bl + box_w, bt + box_h, 1, (20, 184, 166, 255));
                canvas.draw_text_centered(bl, bt, bl + box_w, bt + box_h, txt, 20, true);
            }
            win32::set_layered_bgra(hwnd, b.left, b.top, canvas.w, canvas.h, &canvas.bgra);
            show_hwnd(hwnd, b);
        }
        self.visible = true;
    }

    pub fn flash(&mut self, monitors: &[MonitorState], duration_ms: u32, caption: Option<&str>) {
        self.show(monitors, None, &[], caption);
        for &hwnd in self.windows.values() {
            if hwnd != 0 {
                // SAFETY: Timer de fermeture automatique du flash.
                unsafe {
                    let _ = SetTimer(Some(win32::hwnd(hwnd)), TIMER_FLASH, duration_ms.max(100), None);
                }
            }
        }
    }

    pub fn hide(&mut self) {
        for &hwnd in self.windows.values() {
            if hwnd != 0 {
                // SAFETY: Arrête le timer flash puis cache la fenêtre.
                unsafe {
                    let _ = KillTimer(Some(win32::hwnd(hwnd)), TIMER_FLASH);
                }
                hide_hwnd(hwnd);
            }
        }
        self.visible = false;
    }
}

impl Drop for OverlayManager {
    fn drop(&mut self) {
        for (_, hwnd) in self.windows.drain() {
            destroy_hwnd(hwnd);
        }
    }
}

pub struct Osd {
    hwnd: isize,
}

impl Default for Osd {
    fn default() -> Self {
        Self::new()
    }
}

impl Osd {
    pub fn new() -> Self {
        Self { hwnd: 0 }
    }

    pub fn show(&mut self, ms: &MonitorState, text: &str) {
        if self.hwnd == 0 {
            self.hwnd = create_overlay_window();
        }
        if self.hwnd == 0 {
            return;
        }
        let dpi = ms.info.dpi.max(96);
        let px = (18 * dpi) / 96;
        let pad = (22 * dpi) / 96;
        let w = ((text.chars().count() as i32) * (px * 6 / 10) + pad * 2)
            .clamp(140, (ms.info.work_area.width() - 40).max(140));
        let h = px + pad * 2;
        let wa = ms.info.work_area;
        let x = wa.left + (wa.width() - w) / 2;
        let y = wa.top + ((wa.height() as f32 * 0.82) as i32) - h / 2;
        let mut canvas = Canvas::new(w, h);
        canvas.fill_rect(0, 0, w, h, (17, 19, 21, 232));
        canvas.stroke_rect(0, 0, w, h, 1, (45, 212, 191, 180));
        canvas.draw_text_centered(0, 0, w, h, text, px, true);
        win32::set_layered_bgra(self.hwnd, x, y, w, h, &canvas.bgra);
        show_hwnd(self.hwnd, RectI::from_xywh(x, y, w, h));
        // SAFETY: Ferme l'OSD après 1,3 s.
        unsafe {
            let _ = SetTimer(Some(win32::hwnd(self.hwnd)), TIMER_OSD, 1300, None);
        }
    }
}

impl Drop for Osd {
    fn drop(&mut self) {
        destroy_hwnd(self.hwnd);
    }
}

pub struct StackBadges {
    windows: HashMap<(String, usize), isize>,
}

impl Default for StackBadges {
    fn default() -> Self {
        Self::new()
    }
}

impl StackBadges {
    pub fn new() -> Self {
        Self {
            windows: HashMap::new(),
        }
    }

    pub fn show(&mut self, stacks: &[(MonitorState, usize, usize)]) {
        let mut seen = HashSet::new();
        for (ms, zone, count) in stacks {
            let Some(z) = ms.zones.get(*zone) else {
                continue;
            };
            let key = (ms.id().to_string(), *zone);
            seen.insert(key.clone());
            let hwnd = *self
                .windows
                .entry(key)
                .or_insert_with(create_overlay_window);
            if hwnd == 0 {
                continue;
            }
            let dpi = ms.info.dpi.max(96);
            let w = (46 * dpi) / 96;
            let h = (20 * dpi) / 96;
            let x = (z.center_x() as i32) - w / 2;
            let y = z.top;
            let mut canvas = Canvas::new(w, h);
            canvas.fill_rect(0, 0, w, h, (15, 118, 110, 220));
            let label = format!("⧉ {count}");
            canvas.draw_text_centered(0, 0, w, h, &label, (12 * dpi) / 96, true);
            win32::set_layered_bgra(hwnd, x, y, w, h, &canvas.bgra);
            show_hwnd(hwnd, RectI::from_xywh(x, y, w, h));
        }
        let stale: Vec<_> = self
            .windows
            .keys()
            .filter(|k| !seen.contains(*k))
            .cloned()
            .collect();
        for k in stale {
            if let Some(h) = self.windows.remove(&k) {
                destroy_hwnd(h);
            }
        }
    }
}

impl Drop for StackBadges {
    fn drop(&mut self) {
        for (_, h) in self.windows.drain() {
            destroy_hwnd(h);
        }
    }
}
