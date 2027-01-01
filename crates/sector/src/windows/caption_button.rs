use crate::windows::message_window::MSG_CAPTION_UNDER;
use crate::windows::win32;
use sector_core::{CaptionAction, CaptionButtonLogic, RectI};
use sector_engine::Log;
use std::cell::RefCell;
use std::sync::{Arc, Mutex};
use windows::Win32::Foundation::{COLORREF, HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows::Win32::Graphics::Gdi::{
    BitBlt, CreateCompatibleBitmap, CreateCompatibleDC, CreateDIBSection, CreateFontW,
    CreateSolidBrush, DeleteDC, DeleteObject, DrawTextW, FillRect, FrameRect, GetDC, GetDIBits,
    ReleaseDC, SelectObject, SetBkMode, SetTextColor, BITMAPINFO, BITMAPINFOHEADER, BI_RGB,
    CLIP_DEFAULT_PRECIS, DEFAULT_CHARSET, DEFAULT_QUALITY, DIB_RGB_COLORS, DT_CALCRECT,
    DT_CENTER, DT_SINGLELINE, DT_VCENTER, FF_DONTCARE, FW_NORMAL, OUT_DEFAULT_PRECIS, SRCCOPY,
    TRANSPARENT,
};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::Input::KeyboardAndMouse::{
    ReleaseCapture, SetCapture, TrackMouseEvent, TME_LEAVE, TRACKMOUSEEVENT,
};
use windows::Win32::UI::WindowsAndMessaging::{
    AppendMenuW, CreatePopupMenu, CreateWindowExW, DefWindowProcW, DestroyMenu, DestroyWindow,
    GetClientRect, GetCursorPos, KillTimer, PostMessageW, RegisterClassW, SetForegroundWindow,
    SetTimer, SetWindowPos, SetWindowTextW, ShowWindow, TrackPopupMenuEx, HWND_TOPMOST,
    MA_NOACTIVATE, MF_STRING, SWP_NOACTIVATE, SW_HIDE, SW_SHOWNOACTIVATE, TPM_RETURNCMD,
    TPM_RIGHTBUTTON, WM_CAPTURECHANGED, WM_CLOSE, WM_DPICHANGED, WM_LBUTTONDOWN, WM_LBUTTONUP,
    WM_MOUSEACTIVATE, WM_MOUSEMOVE, WM_NULL, WM_PAINT, WM_RBUTTONUP, WM_TIMER, WNDCLASSW,
    WS_EX_LAYERED, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_POPUP,
};

const WM_MOUSELEAVE: u32 = 0x02A3;
const TIMER_TOOLTIP: usize = 1;
const TIP_CLASS: &str = "CaptionTooltip";

pub const WINDOW_TITLE: &str = "Sector.CaptionButton";
const CLASS_NAME: &str = "Sector.CaptionButtonClass";
const CMD_HIDE_APP: u32 = 1001;

#[derive(Clone, Copy)]
struct UnderResult {
    request: i32,
    dark: bool,
    fill: Option<(u8, u8, u8)>,
}

pub enum CaptionUiEvent {
    Clicked(isize),
    HideRequested(String),
    MenuClosed,
}

struct ButtonState {
    hwnd: isize,
    tooltip: isize,
    msg_hwnd: isize,
    target: isize,
    process: String,
    rect: RectI,
    action: CaptionAction,
    wanted: bool,
    visible: bool,
    dark: bool,
    fill: Option<(u8, u8, u8)>,
    hover: bool,
    pressed: bool,
    tracking_leave: bool,
    request: i32,
    pending_under: Arc<Mutex<Option<UnderResult>>>,
    events: Vec<CaptionUiEvent>,
    tooltip_text: Vec<u16>,
    tooltip_shown: bool,
    tooltip_armed: bool,
}

thread_local! {
    static STATE: RefCell<Option<ButtonState>> = const { RefCell::new(None) };
}

fn with_state<R>(f: impl FnOnce(&mut ButtonState) -> R) -> Option<R> {
    STATE.with(|s| {
        let mut borrow = s.borrow_mut();
        borrow.as_mut().map(f)
    })
}

fn icon_font_name() -> &'static str {
    static NAME: std::sync::OnceLock<&'static str> = std::sync::OnceLock::new();
    NAME.get_or_init(|| {
        if has_font("Segoe Fluent Icons") {
            "Segoe Fluent Icons"
        } else if has_font("Segoe MDL2 Assets") {
            "Segoe MDL2 Assets"
        } else {
            "Segoe UI"
        }
    })
}

fn has_font(name: &str) -> bool {
    use windows::Win32::Graphics::Gdi::{EnumFontFamiliesExW, LOGFONTW};
    unsafe extern "system" fn cb(
        _lf: *const LOGFONTW,
        _tm: *const windows::Win32::Graphics::Gdi::TEXTMETRICW,
        _ty: u32,
        lparam: LPARAM,
    ) -> i32 {
        // SAFETY: lparam pointe vers un bool local vivant pendant l'énumération synchrone.
        unsafe {
            *(lparam.0 as *mut bool) = true;
        }
        0
    }
    let mut found = false;
    let mut lf = LOGFONTW::default();
    let w = win32::wide(name);
    for (dst, &src) in lf.lfFaceName.iter_mut().zip(w.iter()) {
        *dst = src;
    }
    // SAFETY: EnumFontFamiliesExW énumère de manière synchrone avec l'écran DC.
    unsafe {
        let hdc = GetDC(None);
        if !hdc.is_invalid() {
            EnumFontFamiliesExW(hdc, &lf, Some(cb), LPARAM(&mut found as *mut bool as isize), 0);
            ReleaseDC(None, hdc);
        }
    }
    found
}

type UnderLook = (bool, Option<(u8, u8, u8)>);

fn look_under(rect: RectI) -> Option<UnderLook> {
    let w = rect.width();
    let h = rect.height();
    if w <= 0 || h <= 0 {
        return None;
    }
    // SAFETY: Capture BitBlt depuis le DC écran dans un DIB 32-bit puis libération systématique.
    let pixels = unsafe {
        let hdc_screen = GetDC(None);
        if hdc_screen.is_invalid() {
            return None;
        }
        let hdc_mem = CreateCompatibleDC(Some(hdc_screen));
        if hdc_mem.is_invalid() {
            ReleaseDC(None, hdc_screen);
            return None;
        }
        let bmp = CreateCompatibleBitmap(hdc_screen, w, h);
        if bmp.is_invalid() {
            let _ = DeleteDC(hdc_mem);
            ReleaseDC(None, hdc_screen);
            return None;
        }
        let old = SelectObject(hdc_mem, bmp.into());
        let blt_ok = BitBlt(
            hdc_mem,
            0,
            0,
            w,
            h,
            Some(hdc_screen),
            rect.left,
            rect.top,
            SRCCOPY,
        )
        .is_ok();
        let mut out = None;
        if blt_ok {
            let mut bmi = BITMAPINFO {
                bmiHeader: BITMAPINFOHEADER {
                    biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                    biWidth: w,
                    biHeight: -h,
                    biPlanes: 1,
                    biBitCount: 32,
                    biCompression: BI_RGB.0,
                    ..Default::default()
                },
                ..Default::default()
            };
            let mut raw = vec![0u8; (w as usize) * (h as usize) * 4];
            let lines = GetDIBits(
                hdc_mem,
                bmp,
                0,
                h as u32,
                Some(raw.as_mut_ptr().cast()),
                &mut bmi,
                DIB_RGB_COLORS,
            );
            if lines > 0 {
                let mut list = Vec::with_capacity((w as usize) * (h as usize));
                for chunk in raw.as_chunks::<4>().0 {
                    list.push((chunk[2], chunk[1], chunk[0])); // BGR -> RGB
                }
                out = Some(list);
            }
        }
        SelectObject(hdc_mem, old);
        let _ = DeleteObject(bmp.into());
        let _ = DeleteDC(hdc_mem);
        ReleaseDC(None, hdc_screen);
        out?
    };
    let (c, busy) = CaptionButtonLogic::backdrop(&pixels);
    let lum = 0.299 * (c.0 as f64) + 0.587 * (c.1 as f64) + 0.114 * (c.2 as f64);
    let dark = lum < 128.0;
    let fill = if busy { Some(c) } else { None };
    Some((dark, fill))
}

fn render_state(s: &ButtonState) {
    let w = s.rect.width();
    let h = s.rect.height();
    if w <= 0 || h <= 0 {
        return;
    }
    let mut bgra = vec![0u8; (w as usize) * (h as usize) * 4];
    let base_px = if let Some((r, g, b)) = s.fill {
        win32::pack_bgra_premul(r, g, b, 255)
    } else {
        // Alpha 1/255 : invisible à l'œil mais capte les événements souris.
        [0, 0, 0, 1]
    };
    for chunk in bgra.as_chunks_mut::<4>().0 {
        chunk.copy_from_slice(&base_px);
    }

    let ink_rgb: u8 = if s.dark { 255 } else { 0 };
    if s.hover || s.pressed {
        let opacity = if s.pressed {
            if s.dark { 0.0419 } else { 0.0241 }
        } else if s.dark {
            0.0605
        } else {
            0.0373
        };
        let sa = (255.0 * opacity) as u32;
        let inv = 255 - sa;
        for chunk in bgra.as_chunks_mut::<4>().0 {
            let db = chunk[0] as u32;
            let dg = chunk[1] as u32;
            let dr = chunk[2] as u32;
            let da = chunk[3] as u32;
            let src_p = ink_rgb as u32 * sa;
            chunk[0] = ((src_p + db * inv + 127) / 255) as u8;
            chunk[1] = ((src_p + dg * inv + 127) / 255) as u8;
            chunk[2] = ((src_p + dr * inv + 127) / 255) as u8;
            chunk[3] = (sa + (da * inv + 127) / 255).min(255) as u8;
        }
    }

    let scale = w as f64 / CaptionButtonLogic::BUTTON_WIDTH_96 as f64;
    let glyph = if s.action == CaptionAction::RestoreFloating {
        "\u{E923}"
    } else {
        "\u{E922}"
    };
    let em = (10.0 * scale).round().max(8.0) as i32;
    let ink_opacity = if s.pressed {
        if s.dark { 0.786 } else { 0.606 }
    } else if s.dark {
        1.0
    } else {
        0.896
    };

    // Rendu du glyphe blanc sur fond noir dans un DIB 32-bit temporaire pour récupérer la couverture exacte.
    let mut glyph_mask = vec![0u8; (w as usize) * (h as usize)];
    let face = win32::wide(icon_font_name());
    let mut glyph_w = win32::wide(glyph);
    // SAFETY: Rendu GDI local sur DIB 32-bit puis nettoyage complet.
    unsafe {
        let hdc = CreateCompatibleDC(None);
        if !hdc.is_invalid() {
            let bmi = BITMAPINFO {
                bmiHeader: BITMAPINFOHEADER {
                    biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                    biWidth: w,
                    biHeight: -h,
                    biPlanes: 1,
                    biBitCount: 32,
                    biCompression: BI_RGB.0,
                    ..Default::default()
                },
                ..Default::default()
            };
            let mut bits: *mut core::ffi::c_void = std::ptr::null_mut();
            if let Ok(dib) = CreateDIBSection(Some(hdc), &bmi, DIB_RGB_COLORS, &mut bits, None, 0) {
                let old_bmp = SelectObject(hdc, dib.into());
                let font = CreateFontW(
                    -em,
                    0,
                    0,
                    0,
                    FW_NORMAL.0 as i32,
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
                    right: w,
                    bottom: h,
                };
                let glyph_len = glyph_w.len().saturating_sub(1);
                DrawTextW(
                    hdc,
                    &mut glyph_w[..glyph_len],
                    &mut rc,
                    DT_CENTER | DT_VCENTER | DT_SINGLELINE,
                );
                let raw = std::slice::from_raw_parts(
                    bits.cast::<u8>(),
                    (w as usize) * (h as usize) * 4,
                );
                for (i, ch) in raw.as_chunks::<4>().0.iter().enumerate() {
                    glyph_mask[i] = ch[0].max(ch[1]).max(ch[2]);
                }
                SelectObject(hdc, old_font);
                let _ = DeleteObject(font.into());
                SelectObject(hdc, old_bmp);
                let _ = DeleteObject(dib.into());
            }
            let _ = DeleteDC(hdc);
        }
    }

    // Pour « Agrandir dans la zone », ajouter la croix centrale à l'intérieur du carré.
    if s.action != CaptionAction::RestoreFloating {
        let mut min_x = w;
        let mut max_x = -1;
        let mut min_y = h;
        let mut max_y = -1;
        for y in 0..h {
            for x in 0..w {
                if glyph_mask[(y * w + x) as usize] >= 96 {
                    min_x = min_x.min(x);
                    max_x = max_x.max(x);
                    min_y = min_y.min(y);
                    max_y = max_y.max(y);
                }
            }
        }
        if max_x > min_x + 3 && max_y > min_y + 3 {
            let stroke = (scale.round() as i32).max(1);
            let sq_w = max_x - min_x + 1;
            let sq_h = max_y - min_y + 1;
            let cx = min_x + (sq_w - stroke) / 2;
            let cy = min_y + (sq_h - stroke) / 2;
            for y in (min_y + stroke)..=(max_y - stroke) {
                for x in cx..(cx + stroke) {
                    if x >= 0 && x < w && y >= 0 && y < h {
                        glyph_mask[(y * w + x) as usize] = 255;
                    }
                }
            }
            for y in cy..(cy + stroke) {
                for x in (min_x + stroke)..=(max_x - stroke) {
                    if x >= 0 && x < w && y >= 0 && y < h {
                        glyph_mask[(y * w + x) as usize] = 255;
                    }
                }
            }
        }
    }

    for (i, &cov) in glyph_mask.iter().enumerate() {
        if cov == 0 {
            continue;
        }
        let sa = (cov as f64 * ink_opacity) as u32;
        if sa == 0 {
            continue;
        }
        let inv = 255 - sa;
        let idx = i * 4;
        let src_p = ink_rgb as u32 * sa;
        bgra[idx] = ((src_p + bgra[idx] as u32 * inv + 127) / 255) as u8;
        bgra[idx + 1] = ((src_p + bgra[idx + 1] as u32 * inv + 127) / 255) as u8;
        bgra[idx + 2] = ((src_p + bgra[idx + 2] as u32 * inv + 127) / 255) as u8;
        bgra[idx + 3] = (sa + (bgra[idx + 3] as u32 * inv + 127) / 255).min(255) as u8;
    }

    if !win32::set_layered_bgra(s.hwnd, s.rect.left, s.rect.top, w, h, &bgra) {
        let err = unsafe { windows::Win32::Foundation::GetLastError().0 };
        Log::warn(&format!("Bouton de légende non dessiné : {err}"));
    }
}

fn update_tooltip(s: &mut ButtonState, text: &str) {
    s.tooltip_text = win32::wide(text);
    if s.tooltip != 0 {
        // SAFETY: Met à jour le titre de la fenêtre infobulle.
        unsafe {
            let _ = SetWindowTextW(win32::hwnd(s.tooltip), win32::pcwstr(&s.tooltip_text));
        }
    }
}

fn show_tooltip_now(s: &mut ButtonState) {
    if s.tooltip == 0 || !s.visible || !s.hover || s.tooltip_text.len() <= 1 {
        return;
    }
    let scale = (s.rect.width() as f64 / CaptionButtonLogic::BUTTON_WIDTH_96 as f64).max(1.0);
    let em = (12.0 * scale).round() as i32;
    let pad_x = (8.0 * scale).round() as i32;
    let pad_y = (5.0 * scale).round() as i32;
    let face = win32::wide("Segoe UI");
    let mut text_w = s.tooltip_text.clone();
    let len = text_w.len().saturating_sub(1);
    let mut calc = RECT::default();
    // SAFETY: Mesure le texte avec GDI pour dimensionner exactement l'infobulle.
    unsafe {
        let hdc = GetDC(Some(win32::hwnd(s.tooltip)));
        if !hdc.is_invalid() {
            let font = CreateFontW(
                -em,
                0,
                0,
                0,
                FW_NORMAL.0 as i32,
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
            let old = SelectObject(hdc, font.into());
            DrawTextW(hdc, &mut text_w[..len], &mut calc, DT_CALCRECT | DT_SINGLELINE);
            SelectObject(hdc, old);
            let _ = DeleteObject(font.into());
            ReleaseDC(Some(win32::hwnd(s.tooltip)), hdc);
        }
    }
    let tw = (calc.right - calc.left).max(40) + pad_x * 2;
    let th = (calc.bottom - calc.top).max(16) + pad_y * 2;
    let mut pt = POINT::default();
    unsafe {
        let _ = GetCursorPos(&mut pt);
    }
    let x = pt.x.max(s.rect.left - 8);
    let y = s.rect.bottom + 6;
    // SAFETY: Place et affiche l'infobulle native sans jamais prendre le focus.
    unsafe {
        let _ = SetWindowPos(
            win32::hwnd(s.tooltip),
            Some(HWND_TOPMOST),
            x,
            y,
            tw,
            th,
            SWP_NOACTIVATE,
        );
        let _ = ShowWindow(win32::hwnd(s.tooltip), SW_SHOWNOACTIVATE);
    }
    s.tooltip_shown = true;
}

fn hide_tooltip(s: &mut ButtonState) {
    if s.tooltip_armed {
        s.tooltip_armed = false;
        // SAFETY: Arrête le minuteur de survol.
        unsafe {
            let _ = KillTimer(Some(win32::hwnd(s.hwnd)), TIMER_TOOLTIP);
        }
    }
    if s.tooltip != 0 && s.tooltip_shown {
        s.tooltip_shown = false;
        // SAFETY: Masque l'infobulle.
        unsafe {
            let _ = ShowWindow(win32::hwnd(s.tooltip), SW_HIDE);
        }
    }
}

fn hide_state(s: &mut ButtonState) {
    s.request = s.request.wrapping_add(1);
    s.wanted = false;
    s.hover = false;
    s.pressed = false;
    s.tracking_leave = false;
    hide_tooltip(s);
    if s.visible {
        s.visible = false;
        // SAFETY: Cache le bouton de légende.
        unsafe {
            let _ = ShowWindow(win32::hwnd(s.hwnd), SW_HIDE);
        }
    }
}

unsafe extern "system" fn tip_wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match msg {
        WM_MOUSEACTIVATE => return LRESULT(MA_NOACTIVATE as isize),
        WM_PAINT => {
            use windows::Win32::Graphics::Gdi::{BeginPaint, EndPaint, PAINTSTRUCT};
            let mut ps = PAINTSTRUCT::default();
            // SAFETY: Peinture GDI standard sur la fenêtre infobulle native.
            let hdc = unsafe { BeginPaint(hwnd, &mut ps) };
            let (dark, mut text_w, scale) = with_state(|s| {
                let sc = (s.rect.width() as f64 / CaptionButtonLogic::BUTTON_WIDTH_96 as f64).max(1.0);
                (s.dark, s.tooltip_text.clone(), sc)
            })
            .unwrap_or((true, win32::wide(""), 1.0));
            let mut rc = RECT::default();
            unsafe {
                let _ = GetClientRect(hwnd, &mut rc);
                let bg = if dark { COLORREF(0x002C_2C2C) } else { COLORREF(0x00F9_F9F9) };
                let border = if dark { COLORREF(0x0050_5050) } else { COLORREF(0x00CC_CCCC) };
                let fg = if dark { COLORREF(0x00FF_FFFF) } else { COLORREF(0x001A_1A1A) };
                let brush_bg = CreateSolidBrush(bg);
                let brush_bd = CreateSolidBrush(border);
                FillRect(hdc, &rc, brush_bg);
                FrameRect(hdc, &rc, brush_bd);
                let _ = DeleteObject(brush_bg.into());
                let _ = DeleteObject(brush_bd.into());
                let em = (12.0 * scale).round() as i32;
                let face = win32::wide("Segoe UI");
                let font = CreateFontW(
                    -em,
                    0,
                    0,
                    0,
                    FW_NORMAL.0 as i32,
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
                let old = SelectObject(hdc, font.into());
                let _ = SetBkMode(hdc, TRANSPARENT);
                let _ = SetTextColor(hdc, fg);
                let len = text_w.len().saturating_sub(1);
                if len > 0 {
                    DrawTextW(hdc, &mut text_w[..len], &mut rc, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
                }
                SelectObject(hdc, old);
                let _ = DeleteObject(font.into());
                let _ = EndPaint(hwnd, &ps);
            }
            return LRESULT(0);
        }
        _ => {}
    }
    // SAFETY: Procédure par défaut Win32.
    unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
}

fn show_context_menu() {
    let label = sector_core::l::t("Ne plus afficher ce bouton pour cette application");
    let label_w = win32::wide(&label);
    let (target, process, msg_hwnd) =
        with_state(|s| (s.target, s.process.clone(), s.msg_hwnd)).unwrap_or((0, String::new(), 0));
    if target == 0 || msg_hwnd == 0 {
        return;
    }
    with_state(hide_tooltip);
    let owner = win32::hwnd(msg_hwnd);
    // SAFETY: Utilise la fenêtre de messages cachée comme propriétaire afin que le bouton ne prenne jamais le focus.
    unsafe {
        let Ok(menu) = CreatePopupMenu() else {
            return;
        };
        let _ = AppendMenuW(menu, MF_STRING, CMD_HIDE_APP as usize, win32::pcwstr(&label_w));
        let mut pt = POINT::default();
        let _ = GetCursorPos(&mut pt);
        let _ = SetForegroundWindow(owner);
        let cmd = TrackPopupMenuEx(
            menu,
            (TPM_RIGHTBUTTON | TPM_RETURNCMD).0,
            pt.x,
            pt.y,
            owner,
            None,
        );
        let _ = PostMessageW(Some(owner), WM_NULL, WPARAM(0), LPARAM(0));
        let _ = DestroyMenu(menu);
        let fg = win32::foreground();
        if fg == 0 || fg == msg_hwnd || crate::windows::window_ops::is_own_process(fg) {
            let _ = SetForegroundWindow(win32::hwnd(target));
        }
        with_state(|s| {
            if cmd.0 as u32 == CMD_HIDE_APP && !process.is_empty() {
                s.events.push(CaptionUiEvent::HideRequested(process));
            }
            s.events.push(CaptionUiEvent::MenuClosed);
        });
    }
}

unsafe extern "system" fn wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match msg {
        WM_CLOSE => return LRESULT(0),
        WM_DPICHANGED => return LRESULT(0),
        WM_MOUSEACTIVATE => return LRESULT(MA_NOACTIVATE as isize),
        WM_TIMER if wparam.0 == TIMER_TOOLTIP => {
            with_state(|s| {
                s.tooltip_armed = false;
                // SAFETY: Minuteur ponctuel.
                unsafe {
                    let _ = KillTimer(Some(hwnd), TIMER_TOOLTIP);
                }
                show_tooltip_now(s);
            });
            return LRESULT(0);
        }
        WM_MOUSEMOVE => {
            with_state(|s| {
                if !s.visible {
                    return;
                }
                if !s.tracking_leave {
                    let mut tme = TRACKMOUSEEVENT {
                        cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
                        dwFlags: TME_LEAVE,
                        hwndTrack: hwnd,
                        dwHoverTime: 0,
                    };
                    // SAFETY: tme est correctement initialisé.
                    if unsafe { TrackMouseEvent(&mut tme).is_ok() } {
                        s.tracking_leave = true;
                    }
                }
                if !s.hover {
                    s.hover = true;
                    render_state(s);
                }
                if !s.tooltip_shown && !s.tooltip_armed && !s.pressed {
                    s.tooltip_armed = true;
                    // SAFETY: Délai d'infobulle standard (400 ms).
                    unsafe {
                        let _ = SetTimer(Some(hwnd), TIMER_TOOLTIP, 400, None);
                    }
                }
            });
            return LRESULT(0);
        }
        WM_MOUSELEAVE => {
            with_state(|s| {
                s.tracking_leave = false;
                hide_tooltip(s);
                if !s.pressed && s.hover {
                    s.hover = false;
                    if s.visible {
                        render_state(s);
                    }
                }
            });
            return LRESULT(0);
        }
        WM_CAPTURECHANGED => {
            with_state(|s| {
                if s.pressed || s.hover {
                    s.pressed = false;
                    s.hover = false;
                    if s.visible {
                        render_state(s);
                    }
                }
            });
            return LRESULT(0);
        }
        WM_LBUTTONDOWN => {
            with_state(|s| {
                hide_tooltip(s);
                if s.visible && !s.pressed {
                    s.pressed = true;
                    // SAFETY: Capture la souris pour détecter un relâchement hors du bouton.
                    unsafe {
                        let _ = SetCapture(hwnd);
                    }
                    render_state(s);
                }
            });
            return LRESULT(0);
        }
        WM_LBUTTONUP => {
            let x = (lparam.0 & 0xFFFF) as i16 as i32;
            let y = ((lparam.0 >> 16) & 0xFFFF) as i16 as i32;
            let was_pressed = with_state(|s| {
                if !s.pressed {
                    return false;
                }
                let inside = x >= 0 && y >= 0 && x < s.rect.width() && y < s.rect.height();
                s.pressed = false;
                s.hover = inside;
                if s.visible {
                    render_state(s);
                }
                if inside && s.target != 0 {
                    Log::debug(&format!("Clic bouton de légende sur 0x{:X}", s.target));
                    s.events.push(CaptionUiEvent::Clicked(s.target));
                }
                true
            })
            .unwrap_or(false);
            if was_pressed {
                // SAFETY: Libère la capture après avoir lu `s.pressed` (ReleaseCapture déclenche WM_CAPTURECHANGED de façon synchrone).
                unsafe {
                    let _ = ReleaseCapture();
                }
            }
            return LRESULT(0);
        }
        WM_RBUTTONUP => {
            show_context_menu();
            return LRESULT(0);
        }
        _ => {}
    }
    // SAFETY: Procédure par défaut Win32.
    unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
}

pub struct CaptionButtonOverlay {
    hwnd: isize,
    tooltip: isize,
}

impl CaptionButtonOverlay {
    pub fn new(msg_hwnd: isize) -> Self {
        let cls = win32::wide(CLASS_NAME);
        let tip_cls = win32::wide(TIP_CLASS);
        let title = win32::wide(WINDOW_TITLE);
        // SAFETY: Crée la fenêtre CaptionButton layered non activable et son infobulle native.
        let (hwnd, tooltip) = unsafe {
            let hinst = GetModuleHandleW(None).unwrap_or_default();
            let wc = WNDCLASSW {
                lpfnWndProc: Some(wnd_proc),
                hInstance: hinst.into(),
                lpszClassName: win32::pcwstr(&cls),
                ..Default::default()
            };
            RegisterClassW(&wc);
            let wc_tip = WNDCLASSW {
                lpfnWndProc: Some(tip_wnd_proc),
                hInstance: hinst.into(),
                lpszClassName: win32::pcwstr(&tip_cls),
                ..Default::default()
            };
            RegisterClassW(&wc_tip);

            let h = CreateWindowExW(
                WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_LAYERED,
                win32::pcwstr(&cls),
                win32::pcwstr(&title),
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
            .unwrap_or(0);

            let tip = CreateWindowExW(
                WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                win32::pcwstr(&tip_cls),
                windows::core::PCWSTR::null(),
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
            .map(|t| t.0 as isize)
            .unwrap_or(0);

            (h, tip)
        };
        STATE.with(|s| {
            *s.borrow_mut() = Some(ButtonState {
                hwnd,
                tooltip,
                msg_hwnd,
                target: 0,
                process: String::new(),
                rect: RectI::default(),
                action: CaptionAction::ZoneMaximize,
                wanted: false,
                visible: false,
                dark: true,
                fill: None,
                hover: false,
                pressed: false,
                tracking_leave: false,
                request: 0,
                pending_under: Arc::new(Mutex::new(None)),
                events: Vec::new(),
                tooltip_text: win32::wide(""),
                tooltip_shown: false,
                tooltip_armed: false,
            });
        });
        Self { hwnd, tooltip }
    }

    pub fn target(&self) -> isize {
        STATE
            .with(|s| {
                s.borrow()
                    .as_ref()
                    .filter(|st| st.wanted)
                    .map(|st| st.target)
            })
            .unwrap_or(0)
    }

    pub fn show_for(&self, target: isize, process: &str, rect: RectI, action: CaptionAction) {
        let spawn = with_state(|s| {
            let fresh = !s.wanted || target != s.target || rect != s.rect;
            if !fresh && action == s.action {
                return None;
            }
            if fresh {
                hide_state(s);
            }
            s.target = target;
            s.process = process.to_string();
            s.rect = rect;
            s.action = action;
            s.wanted = true;
            let text = if action == CaptionAction::RestoreFloating {
                sector_core::l::t("Restaurer la taille")
            } else {
                sector_core::l::t("Agrandir dans la zone")
            };
            update_tooltip(s, &text);
            if fresh {
                Some((s.request, rect, s.msg_hwnd, s.pending_under.clone()))
            } else {
                if s.visible {
                    render_state(s);
                }
                None
            }
        })
        .flatten();

        if let Some((request, r, msg_hwnd, pending)) = spawn {
            std::thread::spawn(move || {
                let under = look_under(r);
                let result = under.map(|(dark, fill)| UnderResult {
                    request,
                    dark,
                    fill,
                });
                if let Some(res) = result
                    && let Ok(mut guard) = pending.lock()
                {
                    *guard = Some(res);
                }
                // SAFETY: Notifie le thread principal de manière asynchrone.
                unsafe {
                    let _ = PostMessageW(
                        Some(win32::hwnd(msg_hwnd)),
                        MSG_CAPTION_UNDER,
                        WPARAM(request as usize),
                        LPARAM(0),
                    );
                }
            });
        }
    }

    pub fn on_under_ready(&self, request: i32) {
        with_state(|s| {
            if request != s.request || !s.wanted {
                return;
            }
            if let Ok(mut guard) = s.pending_under.lock()
                && let Some(res) = guard.take()
                && res.request == request
            {
                s.dark = res.dark;
                s.fill = res.fill;
            }
            render_state(s);
            win32::show_just_above(s.hwnd, s.target);
            s.visible = true;
        });
    }

    pub fn hide(&self) {
        with_state(hide_state);
    }

    pub fn drain_events(&self) -> Vec<CaptionUiEvent> {
        with_state(|s| std::mem::take(&mut s.events)).unwrap_or_default()
    }
}

impl Drop for CaptionButtonOverlay {
    fn drop(&mut self) {
        STATE.with(|s| {
            *s.borrow_mut() = None;
        });
        unsafe {
            if self.tooltip != 0 {
                let _ = DestroyWindow(win32::hwnd(self.tooltip));
            }
            if self.hwnd != 0 {
                let _ = DestroyWindow(win32::hwnd(self.hwnd));
            }
        }
    }
}
