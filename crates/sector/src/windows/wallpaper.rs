use crate::windows::{monitors, win32};
use fast_image_resize::images::Image as FirImage;
use fast_image_resize::{PixelType, ResizeAlg, ResizeOptions, Resizer};
use image::{ColorType, DynamicImage, ImageDecoder, ImageReader, RgbaImage};
use rayon::prelude::*;
use sector_core::{
    RectD, WallpaperBackdrop, WallpaperColors, WallpaperFit, WallpaperLogic, WallpaperPlan,
    WallpaperSource, WallpaperSurface,
};
use sector_engine::{ComposeFailure, DesktopBackground};
use std::collections::{HashMap, HashSet};
use std::fs::{self, File};
use std::io::BufWriter;
use std::path::Path;
use std::sync::atomic::{AtomicBool, Ordering};
use windows::core::{GUID, HRESULT, PCWSTR};
use windows::Win32::Graphics::Imaging::{
    CLSID_WICImagingFactory, GUID_WICPixelFormat32bppBGRA, IWICImagingFactory,
    WICBitmapDitherTypeNone, WICBitmapPaletteTypeCustom, WICDecodeMetadataCacheOnDemand,
};
use windows::Win32::System::Com::{
    CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_ALL, CLSCTX_INPROC_SERVER,
    COINIT_APARTMENTTHREADED,
};
use windows::Win32::System::Registry::{
    RegCloseKey, RegEnumKeyExW, RegOpenKeyExW, RegQueryValueExW, HKEY, HKEY_CURRENT_USER,
    HKEY_LOCAL_MACHINE, KEY_READ, REG_DWORD, REG_SZ, REG_VALUE_TYPE,
};
use windows::Win32::UI::Shell::{
    IDesktopWallpaper, IShellItem, IShellItemArray, DESKTOP_WALLPAPER_POSITION,
    DESKTOP_SLIDESHOW_OPTIONS, DesktopWallpaper as DesktopWallpaperClsid,
    SHCreateShellItemArrayFromIDLists, SIGDN_FILESYSPATH,
};
use windows::Win32::UI::WindowsAndMessaging::{
    SystemParametersInfoW, SPIF_SENDCHANGE, SPIF_UPDATEINIFILE, SPI_SETDESKWALLPAPER,
};

const POSITION_FILL: i32 = 4;
const POSITION_SPAN: i32 = 5;

unsafe extern "C" {
    fn ILCreateFromPathW(psz_path: *const u16) -> *mut core::ffi::c_void;
    fn ILFree(pidl: *mut core::ffi::c_void);
}

fn with_desktop_wallpaper<T, F>(f: F) -> Result<T, String>
where
    F: FnOnce(&IDesktopWallpaper) -> Result<T, String>,
{
    // SAFETY: Initialise COM STA si nécessaire, crée IDesktopWallpaper et libère proprement.
    unsafe {
        let co_hr = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
        let did_init = co_hr.is_ok();
        let res = (|| {
            let clsid: GUID = DesktopWallpaperClsid;
            let dw: IDesktopWallpaper = CoCreateInstance(&clsid, None, CLSCTX_ALL)
                .map_err(|e| format!("IDesktopWallpaper : {}", e.message()))?;
            f(&dw)
        })();
        if did_init {
            CoUninitialize();
        }
        res
    }
}

fn screens(dw: &IDesktopWallpaper) -> Vec<(String, String)> {
    let mons = monitors::enumerate();
    let mut list = Vec::new();
    let count = unsafe { dw.GetMonitorDevicePathCount() }.unwrap_or(0);
    for i in 0..count {
        let Ok(path_pw) = (unsafe { dw.GetMonitorDevicePathAt(i) }) else {
            continue;
        };
        let path = unsafe { path_pw.to_string() }.unwrap_or_default();
        unsafe {
            windows::Win32::System::Com::CoTaskMemFree(Some(path_pw.0.cast()));
        }
        if path.is_empty() {
            continue;
        }
        let path_w = win32::wide(&path);
        let Ok(rc) = (unsafe { dw.GetMonitorRECT(win32::pcwstr(&path_w)) }) else {
            continue; // écran débranché
        };
        let r = win32::rect_to_i(rc);
        let norm = sector_core::MonitorIds::normalize(&path);
        let found = mons
            .iter()
            .find(|m| m.bounds == r)
            .or_else(|| mons.iter().find(|m| m.id == norm));
        if let Some(m) = found
            && list.iter().all(|(id, _): &(String, String)| id != &m.id)
        {
            list.push((m.id.clone(), path));
        }
    }
    if list.is_empty() {
        sector_engine::Log::warn(&format!(
            "IDesktopWallpaper : 0 écran apparié (count={count}, mons={})",
            mons.len()
        ));
    }
    list
}

fn colorref_to_rgb(c: u32) -> i32 {
    (((c & 0xFF) << 16) | (c & 0xFF00) | ((c >> 16) & 0xFF)) as i32
}

fn rgb_to_colorref(c: i32) -> u32 {
    let u = c as u32;
    ((u & 0xFF) << 16) | (u & 0xFF00) | ((u >> 16) & 0xFF)
}

pub fn read_background() -> Result<DesktopBackground, String> {
    with_desktop_wallpaper(|dw| {
        let mut images = HashMap::new();
        for (id, path) in screens(dw) {
            let path_w = win32::wide(&path);
            let file = unsafe { dw.GetWallpaper(win32::pcwstr(&path_w)) }
                .ok()
                .map(|pw| {
                    let s = unsafe { pw.to_string() }.unwrap_or_default();
                    unsafe {
                        windows::Win32::System::Com::CoTaskMemFree(Some(pw.0.cast()));
                    }
                    s
                })
                .unwrap_or_default();
            images.insert(id, file);
        }
        let position = unsafe { dw.GetPosition() }
            .map(|p| p.0)
            .unwrap_or(POSITION_FILL);
        let color_ref = unsafe { dw.GetBackgroundColor() }
            .map(|c| c.0)
            .unwrap_or(0);
        let status = unsafe { dw.GetStatus() }.map(|s| s.0).unwrap_or(0);
        let mut slideshow = Vec::new();
        let mut slideshow_options = 0i32;
        let mut slideshow_tick = 0u32;
        if (status & 2) != 0 {
            if let Ok(arr) = unsafe { dw.GetSlideshow() } {
                slideshow = read_shell_item_array(&arr);
            }
            let mut opts = DESKTOP_SLIDESHOW_OPTIONS(0);
            let mut tick = 0u32;
            if unsafe { dw.GetSlideshowOptions(&mut opts, &mut tick) }.is_ok() {
                slideshow_options = opts.0;
                slideshow_tick = tick;
            }
        }
        let fit = match position {
            0 => WallpaperFit::Center,
            1 => WallpaperFit::Tile,
            2 => WallpaperFit::Stretch,
            3 => WallpaperFit::Fit,
            _ => WallpaperFit::Fill,
        };
        Ok(DesktopBackground {
            images,
            position,
            color: colorref_to_rgb(color_ref),
            slideshow,
            slideshow_options,
            slideshow_tick,
            fit,
            span: position == POSITION_SPAN,
            managed: managed_by_windows(),
        })
    })
}

pub fn set_background(files: &HashMap<String, String>) -> Result<(), String> {
    let err_msg = |e: &windows::core::Error| format!("SetWallpaper : {}", e.message());
    with_desktop_wallpaper(|dw| {
        let cur_pos = unsafe { dw.GetPosition() }
            .map(|p| p.0)
            .unwrap_or(POSITION_FILL);
        if cur_pos != POSITION_FILL {
            unsafe {
                let _ = dw.SetPosition(DESKTOP_WALLPAPER_POSITION(POSITION_FILL));
            }
        }
        let sc = screens(dw);
        for (id, path) in sc {
            if let Some(file) = files.get(&id) {
                let pw = win32::wide(&path);
                let fw = win32::wide(file);
                unsafe {
                    dw.SetWallpaper(win32::pcwstr(&pw), win32::pcwstr(&fw))
                        .map_err(|e| err_msg(&e))?;
                }
            }
        }
        Ok(())
    })
}

pub fn restore_background(original: &DesktopBackground) -> Result<(), String> {
    with_desktop_wallpaper(|dw| {
        unsafe {
            let _ = dw.SetBackgroundColor(windows::Win32::Foundation::COLORREF(rgb_to_colorref(
                original.color,
            )));
            let _ = dw.SetPosition(DESKTOP_WALLPAPER_POSITION(original.position));
        }
        let mut unique_files = Vec::new();
        let mut seen = HashSet::new();
        for f in original.images.values() {
            if !f.is_empty() && Path::new(f).exists() && seen.insert(f.to_lowercase()) {
                unique_files.push(f.clone());
            }
        }
        if !original.slideshow.is_empty()
            && original.slideshow.iter().all(|p| Path::new(p).exists())
        {
            if let Ok(arr) = build_shell_item_array(&original.slideshow) {
                unsafe {
                    let _ = dw.SetSlideshow(&arr);
                    let _ = dw.SetSlideshowOptions(
                        DESKTOP_SLIDESHOW_OPTIONS(original.slideshow_options),
                        original.slideshow_tick,
                    );
                }
            }
        } else if unique_files.is_empty() {
            let empty = win32::wide("");
            unsafe {
                let _ = SystemParametersInfoW(
                    SPI_SETDESKWALLPAPER,
                    0,
                    Some(empty.as_ptr() as *mut core::ffi::c_void),
                    SPIF_UPDATEINIFILE | SPIF_SENDCHANGE,
                );
            }
        } else if unique_files.len() == 1 {
            let fw = win32::wide(&unique_files[0]);
            unsafe {
                let _ = dw.SetWallpaper(PCWSTR::null(), win32::pcwstr(&fw));
            }
        } else {
            for (id, path) in screens(dw) {
                let chosen = original
                    .images
                    .get(&id)
                    .filter(|f| !f.is_empty() && Path::new(f).exists())
                    .unwrap_or(&unique_files[0]);
                let pw = win32::wide(&path);
                let fw = win32::wide(chosen);
                unsafe {
                    let _ = dw.SetWallpaper(win32::pcwstr(&pw), win32::pcwstr(&fw));
                }
            }
        }
        Ok(())
    })
}

fn read_shell_item_array(arr: &IShellItemArray) -> Vec<String> {
    let mut out = Vec::new();
    let count = unsafe { arr.GetCount() }.unwrap_or(0);
    for i in 0..count {
        let Ok(item): Result<IShellItem, _> = (unsafe { arr.GetItemAt(i) }) else {
            continue;
        };
        if let Ok(pw) = unsafe { item.GetDisplayName(SIGDN_FILESYSPATH) } {
            let s = unsafe { pw.to_string() }.unwrap_or_default();
            unsafe {
                windows::Win32::System::Com::CoTaskMemFree(Some(pw.0.cast()));
            }
            if !s.is_empty() {
                out.push(s);
            }
        }
    }
    out
}

fn build_shell_item_array(paths: &[String]) -> Result<IShellItemArray, String> {
    let mut pidls = Vec::with_capacity(paths.len());
    for p in paths {
        let w = win32::wide(p);
        let pidl = unsafe { ILCreateFromPathW(w.as_ptr()) };
        if !pidl.is_null() {
            pidls.push(pidl as *const windows::Win32::UI::Shell::Common::ITEMIDLIST);
        }
    }
    if pidls.is_empty() {
        return Err("Aucun chemin valide pour le diaporama.".to_string());
    }
    let res = unsafe { SHCreateShellItemArrayFromIDLists(&pidls) }
        .map_err(|e| format!("SHCreateShellItemArrayFromIDLists : {}", e.message()));
    for p in pidls {
        unsafe {
            ILFree(p as *mut core::ffi::c_void);
        }
    }
    res
}

pub fn background_locked() -> bool {
    const POL: &str = r"Software\Microsoft\Windows\CurrentVersion\Policies\";
    for root in [HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE] {
        if reg_dword(root, &format!("{POL}ActiveDesktop"), "NoChangingWallPaper")
            .is_some_and(|v| v != 0)
        {
            return true;
        }
        if reg_string(root, &format!("{POL}System"), "Wallpaper").is_some_and(|s| !s.is_empty()) {
            return true;
        }
    }
    reg_string(
        HKEY_LOCAL_MACHINE,
        r"SOFTWARE\Microsoft\Windows\CurrentVersion\PersonalizationCSP",
        "DesktopImagePath",
    )
    .is_some_and(|s| !s.is_empty())
}

fn managed_by_windows() -> bool {
    if reg_dword(
        HKEY_CURRENT_USER,
        r"Software\Microsoft\Windows\CurrentVersion\DesktopSpotlight\Settings",
        "EnabledState",
    )
    .is_some_and(|v| v != 0)
    {
        return true;
    }
    let subkey = win32::wide(
        r"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops",
    );
    let mut distinct = HashSet::new();
    // SAFETY: Énumération read-only des sous-clés VirtualDesktops.
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(
            HKEY_CURRENT_USER,
            win32::pcwstr(&subkey),
            Some(0),
            KEY_READ,
            &mut hkey,
        )
        .is_err()
        {
            return false;
        }
        let mut idx = 0u32;
        loop {
            let mut name_buf = [0u16; 256];
            let mut name_len = name_buf.len() as u32;
            let st = RegEnumKeyExW(
                hkey,
                idx,
                Some(win32::pwstr(&mut name_buf)),
                &mut name_len,
                None,
                None,
                None,
                None,
            );
            if st.is_err() {
                break;
            }
            let sub = String::from_utf16_lossy(&name_buf[..name_len as usize]);
            if let Some(wp) = reg_string(
                HKEY_CURRENT_USER,
                &format!(
                    r"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops\{sub}"
                ),
                "Wallpaper",
            ) && !wp.is_empty()
            {
                distinct.insert(wp.to_lowercase());
            }
            idx += 1;
        }
        let _ = RegCloseKey(hkey);
    }
    distinct.len() > 1
}

fn reg_dword(root: HKEY, subkey: &str, name: &str) -> Option<u32> {
    let sk = win32::wide(subkey);
    let nw = win32::wide(name);
    // SAFETY: Lecture read-only d'un REG_DWORD.
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(root, win32::pcwstr(&sk), Some(0), KEY_READ, &mut hkey).is_err() {
            return None;
        }
        let mut ty = REG_VALUE_TYPE::default();
        let mut val: u32 = 0;
        let mut len: u32 = 4;
        let ok = RegQueryValueExW(
            hkey,
            win32::pcwstr(&nw),
            None,
            Some(&mut ty),
            Some((&mut val as *mut u32).cast()),
            Some(&mut len),
        )
        .is_ok();
        let _ = RegCloseKey(hkey);
        if ok && ty == REG_DWORD {
            Some(val)
        } else {
            None
        }
    }
}

fn reg_string(root: HKEY, subkey: &str, name: &str) -> Option<String> {
    let sk = win32::wide(subkey);
    let nw = win32::wide(name);
    // SAFETY: Lecture read-only d'un REG_SZ.
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(root, win32::pcwstr(&sk), Some(0), KEY_READ, &mut hkey).is_err() {
            return None;
        }
        let mut ty = REG_VALUE_TYPE::default();
        let mut len: u32 = 0;
        if RegQueryValueExW(hkey, win32::pcwstr(&nw), None, Some(&mut ty), None, Some(&mut len))
            .is_err()
            || ty != REG_SZ
            || len == 0
            || len > 4096
        {
            let _ = RegCloseKey(hkey);
            return None;
        }
        let mut buf = vec![0u16; (len as usize).div_ceil(2)];
        let ok = RegQueryValueExW(
            hkey,
            win32::pcwstr(&nw),
            None,
            Some(&mut ty),
            Some(buf.as_mut_ptr().cast()),
            Some(&mut len),
        )
        .is_ok();
        let _ = RegCloseKey(hkey);
        if !ok {
            return None;
        }
        let end = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
        Some(String::from_utf16_lossy(&buf[..end]))
    }
}

// ── Composition SIMD + parallèle ──

pub struct SourceImage {
    pub rgba: RgbaImage,
    pub width: i32,
    pub height: i32,
    dominant: Option<i32>,
}

impl SourceImage {
    pub fn from_rgba(rgba: RgbaImage) -> Self {
        let width = rgba.width() as i32;
        let height = rgba.height() as i32;
        Self {
            rgba,
            width,
            height,
            dominant: None,
        }
    }

    pub fn dominant(&mut self) -> i32 {
        if let Some(d) = self.dominant {
            return d;
        }
        let small = resize_rgba(&self.rgba, 64, 64);
        let pixels: Vec<i32> = small
            .pixels()
            .map(|p| ((p[3] as i32) << 24) | ((p[0] as i32) << 16) | ((p[1] as i32) << 8) | p[2] as i32)
            .collect();
        let d = WallpaperLogic::dominant(&pixels);
        self.dominant = Some(d);
        d
    }
}

pub fn image_size(file: &str) -> Option<(i32, i32)> {
    if file.is_empty() || !Path::new(file).exists() {
        return None;
    }
    if let Ok(reader) = ImageReader::open(file)
        && let Ok(reader) = reader.with_guessed_format()
        && let Ok(mut decoder) = reader.into_decoder()
    {
        let (w, h) = decoder.dimensions();
        let ori = decoder
            .orientation()
            .unwrap_or(image::metadata::Orientation::NoTransforms);
        let swapped = matches!(
            ori,
            image::metadata::Orientation::Rotate90
                | image::metadata::Orientation::Rotate270
                | image::metadata::Orientation::Rotate90FlipH
                | image::metadata::Orientation::Rotate270FlipH
        );
        let (rw, rh) = if swapped { (h as i32, w as i32) } else { (w as i32, h as i32) };
        return if rw > 0 && rh > 0 && (rw as i64) * (rh as i64) <= WallpaperLogic::MAX_PIXELS {
            Some((rw, rh))
        } else {
            None
        };
    }
    let (w, h) = wic_size(file)?;
    if w > 0 && h > 0 && (w as i64) * (h as i64) <= WallpaperLogic::MAX_PIXELS {
        Some((w, h))
    } else {
        None
    }
}

pub fn load_source(file: &str) -> Result<SourceImage, String> {
    if file.is_empty() {
        return Err(sector_core::l::t("Aucune image choisie."));
    }
    if !Path::new(file).exists() {
        return Err(sector_core::l::f("Image introuvable : {0}", &[&file]));
    }
    if let Ok(reader) = ImageReader::open(file)
        && let Ok(reader) = reader.with_guessed_format()
        && let Ok(mut decoder) = reader.into_decoder()
    {
        let (w, h) = decoder.dimensions();
        if (w as i64) * (h as i64) > WallpaperLogic::MAX_PIXELS {
            return Err(sector_core::l::f("Image trop grande : {0}", &[&file]));
        }
        let ori = decoder
            .orientation()
            .unwrap_or(image::metadata::Orientation::NoTransforms);
        if let Ok(mut img) = DynamicImage::from_decoder(decoder) {
            img.apply_orientation(ori);
            return Ok(SourceImage::from_rgba(img.to_rgba8()));
        }
    }
    let rgba = wic_load(file).map_err(|_| sector_core::l::f("Image illisible : {0}", &[&file]))?;
    Ok(SourceImage::from_rgba(rgba))
}

fn wic_size(file: &str) -> Option<(i32, i32)> {
    with_wic_frame(file, |frame| {
        let mut w = 0u32;
        let mut h = 0u32;
        unsafe { frame.GetSize(&mut w, &mut h) }.ok()?;
        Some((w as i32, h as i32))
    })
    .ok()
    .flatten()
}

fn wic_load(file: &str) -> Result<RgbaImage, String> {
    with_wic_frame(file, |frame| {
        let mut w = 0u32;
        let mut h = 0u32;
        unsafe { frame.GetSize(&mut w, &mut h) }.map_err(|e| e.message())?;
        if w == 0 || h == 0 || (w as i64) * (h as i64) > WallpaperLogic::MAX_PIXELS {
            return Err(sector_core::l::f("Image trop grande : {0}", &[&file]));
        }
        let factory: IWICImagingFactory =
            unsafe { CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER) }
                .map_err(|e| e.message())?;
        let converter = unsafe { factory.CreateFormatConverter() }.map_err(|e| e.message())?;
        unsafe {
            converter.Initialize(
                frame,
                &GUID_WICPixelFormat32bppBGRA,
                WICBitmapDitherTypeNone,
                None,
                0.0,
                WICBitmapPaletteTypeCustom,
            )
        }
        .map_err(|e| e.message())?;
        let stride = w * 4;
        let mut bgra = vec![0u8; (stride * h) as usize];
        unsafe { converter.CopyPixels(std::ptr::null(), stride, &mut bgra) }
            .map_err(|e| e.message())?;
        for px in bgra.as_chunks_mut::<4>().0 {
            px.swap(0, 2); // BGRA -> RGBA
        }
        RgbaImage::from_raw(w, h, bgra).ok_or_else(|| "Buffer WIC invalide".to_string())
    })?
}

fn with_wic_frame<T, F>(file: &str, f: F) -> Result<T, String>
where
    F: FnOnce(&windows::Win32::Graphics::Imaging::IWICBitmapFrameDecode) -> T,
{
    unsafe {
        let co_hr: HRESULT = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
        let did_init = co_hr.is_ok();
        let res = (|| {
            let factory: IWICImagingFactory =
                CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)
                    .map_err(|e| e.message())?;
            let fw = win32::wide(file);
            let decoder = factory
                .CreateDecoderFromFilename(
                    win32::pcwstr(&fw),
                    None,
                    windows::Win32::Foundation::GENERIC_READ,
                    WICDecodeMetadataCacheOnDemand,
                )
                .map_err(|e| e.message())?;
            let frame = decoder.GetFrame(0).map_err(|e| e.message())?;
            Ok(f(&frame))
        })();
        if did_init {
            CoUninitialize();
        }
        res
    }
}

pub fn compose_background(
    work: &[(WallpaperPlan, String)],
    stop: &AtomicBool,
) -> HashMap<String, ComposeFailure> {
    let mut problems = HashMap::new();
    let mut ordered: Vec<&(WallpaperPlan, String)> = work.iter().collect();
    ordered.sort_by(|a, b| {
        let fa = a.0.cells.first().map(|c| c.file.as_str()).unwrap_or("");
        let fb = b.0.cells.first().map(|c| c.file.as_str()).unwrap_or("");
        fa.to_lowercase().cmp(&fb.to_lowercase())
    });

    // Cache des sources décodées unique pour économiser la RAM.
    let mut cache: Option<(String, SourceImage)> = None;
    let mut rendered: Vec<(String, String, RgbaImage)> = Vec::new();

    for (plan, out_file) in ordered {
        if stop.load(Ordering::Relaxed) {
            break;
        }
        let res = draw_plan(plan, &mut cache);
        match res {
            Ok(img) => rendered.push((plan.monitor_id.clone(), out_file.clone(), img)),
            Err((file, reason)) => {
                problems.insert(plan.monitor_id.clone(), ComposeFailure { file, reason });
            }
        }
    }
    drop(cache);

    // Encodage PNG rapide en parallèle via Rayon.
    let write_errors: Vec<(String, String)> = rendered
        .into_par_iter()
        .filter_map(|(mon_id, out_file, img)| {
            if stop.load(Ordering::Relaxed) {
                return None;
            }
            match save_png_fast(&img, &out_file) {
                Ok(()) => None,
                Err(e) => Some((mon_id, e)),
            }
        })
        .collect();
    for (mon_id, reason) in write_errors {
        problems.insert(
            mon_id,
            ComposeFailure {
                file: String::new(),
                reason,
            },
        );
    }
    problems
}

pub fn save_png_fast(img: &RgbaImage, file: &str) -> Result<(), String> {
    if let Some(parent) = Path::new(file).parent() {
        let _ = fs::create_dir_all(parent);
    }
    let tmp = format!("{file}.tmp");
    let f = File::create(&tmp).map_err(|e| e.to_string())?;
    let w = BufWriter::new(f);
    let mut enc = png::Encoder::new(w, img.width(), img.height());
    enc.set_color(png::ColorType::Rgba);
    enc.set_depth(png::BitDepth::Eight);
    enc.set_compression(png::Compression::Fast);
    enc.set_filter(png::Filter::Sub);
    let mut writer = enc.write_header().map_err(|e| e.to_string())?;
    writer
        .write_image_data(img.as_raw())
        .map_err(|e| e.to_string())?;
    drop(writer);
    fs::rename(&tmp, file).map_err(|e| {
        let _ = fs::remove_file(&tmp);
        e.to_string()
    })
}

fn get_or_load<'a>(
    cache: &'a mut Option<(String, SourceImage)>,
    file: &str,
) -> Result<&'a mut SourceImage, (String, String)> {
    let hit = cache.as_ref().is_some_and(|(k, _)| k == file);
    if !hit {
        let loaded = load_source(file).map_err(|e| (file.to_string(), e))?;
        *cache = Some((file.to_string(), loaded));
    }
    Ok(&mut cache.as_mut().expect("just inserted").1)
}

pub fn draw_plan(
    plan: &WallpaperPlan,
    cache: &mut Option<(String, SourceImage)>,
) -> Result<RgbaImage, (String, String)> {
    let w = plan.width.max(1) as u32;
    let h = plan.height.max(1) as u32;
    let mut out = RgbaImage::new(w, h);
    let s = &plan.surface;
    let matrix = WallpaperLogic::matrix(&s.adjust);
    let scale_x = w as f64 / plan.view.w.max(1.0);
    let scale_y = h as f64 / plan.view.h.max(1.0);

    // Arrière-plan global
    if plan.cells.is_empty() {
        fill_bg(&mut out, &s.colors, s.source == WallpaperSource::Gradient, plan);
    } else if matches!(
        s.backdrop,
        WallpaperBackdrop::Color | WallpaperBackdrop::Gradient
    ) {
        fill_bg(
            &mut out,
            &s.backdrop_colors,
            s.backdrop == WallpaperBackdrop::Gradient,
            plan,
        );
    } else {
        let first_file = plan.cells[0].file.clone();
        let src = get_or_load(cache, &first_file)?;
        draw_behind(&mut out, s, src, &matrix, RectD::new(0.0, 0.0, w as f64, h as f64));
    }

    for cell in &plan.cells {
        let area_px = RectD::new(
            (cell.area.x - plan.view.x) * scale_x,
            (cell.area.y - plan.view.y) * scale_y,
            cell.area.w * scale_x,
            cell.area.h * scale_y,
        );
        let clip_l = area_px.x.floor().max(0.0) as u32;
        let clip_t = area_px.y.floor().max(0.0) as u32;
        let clip_r = (area_px.x + area_px.w).ceil().clamp(0.0, w as f64) as u32;
        let clip_b = (area_px.y + area_px.h).ceil().clamp(0.0, h as f64) as u32;
        if clip_r <= clip_l || clip_b <= clip_t {
            continue;
        }
        let src = get_or_load(cache, &cell.file)?;
        if plan.cells.len() > 1
            && matches!(
                s.backdrop,
                WallpaperBackdrop::Dominant | WallpaperBackdrop::Blur
            )
        {
            draw_behind(&mut out, s, src, &matrix, area_px);
        }
        draw_cell(&mut out, s, src, area_px, (clip_l, clip_t, clip_r, clip_b), &matrix);
    }

    if s.adjust.darken > 0 {
        let keep = ((100 - s.adjust.darken.clamp(0, 100)) as u32 * 255) / 100;
        out.as_mut().par_chunks_exact_mut(4).for_each(|px| {
            px[0] = ((px[0] as u32 * keep + 127) / 255) as u8;
            px[1] = ((px[1] as u32 * keep + 127) / 255) as u8;
            px[2] = ((px[2] as u32 * keep + 127) / 255) as u8;
            px[3] = 255;
        });
    } else {
        out.as_mut().par_chunks_exact_mut(4).for_each(|px| {
            px[3] = 255;
        });
    }
    let _ = ColorType::Rgba8;
    Ok(out)
}

fn fill_bg(out: &mut RgbaImage, c: &WallpaperColors, gradient: bool, plan: &WallpaperPlan) {
    let from = WallpaperLogic::rgb(&c.from);
    let to = WallpaperLogic::rgb(&c.to);
    let (fr, fg, fb) = (((from >> 16) & 0xFF) as f64, ((from >> 8) & 0xFF) as f64, (from & 0xFF) as f64);
    if !gradient {
        let px = [fr as u8, fg as u8, fb as u8, 255];
        out.as_mut().par_chunks_exact_mut(4).for_each(|p| p.copy_from_slice(&px));
        return;
    }
    let (tr, tg, tb) = (((to >> 16) & 0xFF) as f64, ((to >> 8) & 0xFF) as f64, (to & 0xFF) as f64);
    let rad = (c.angle as f64).to_radians();
    let dx = rad.cos();
    let dy = rad.sin();
    let w = out.width() as f64;
    let h = out.height() as f64;
    let cw = plan.canvas_width.max(1.0);
    let ch = plan.canvas_height.max(1.0);
    let half_span = (cw * dx.abs() + ch * dy.abs()) / 2.0;
    let cx = cw / 2.0;
    let cy = ch / 2.0;
    let row_stride = out.width() as usize * 4;
    let sx = plan.view.w / w.max(1.0);
    let sy = plan.view.h / h.max(1.0);
    out.as_mut()
        .par_chunks_exact_mut(row_stride)
        .enumerate()
        .for_each(|(y, row)| {
            let py = plan.view.y + y as f64 * sy - cy;
            for (x, p) in row.as_chunks_mut::<4>().0.iter_mut().enumerate() {
                let px = plan.view.x + x as f64 * sx - cx;
                let t = if half_span > 0.0 {
                    ((px * dx + py * dy) / (2.0 * half_span) + 0.5).clamp(0.0, 1.0)
                } else {
                    0.0
                };
                p[0] = (fr + (tr - fr) * t).round() as u8;
                p[1] = (fg + (tg - fg) * t).round() as u8;
                p[2] = (fb + (tb - fb) * t).round() as u8;
                p[3] = 255;
            }
        });
}

fn draw_behind(
    out: &mut RgbaImage,
    s: &WallpaperSurface,
    src: &mut SourceImage,
    matrix: &Option<[[f32; 5]; 5]>,
    area: RectD,
) {
    let cl = area.x.floor().max(0.0) as u32;
    let ct = area.y.floor().max(0.0) as u32;
    let cr = (area.x + area.w).ceil().clamp(0.0, out.width() as f64) as u32;
    let cb = (area.y + area.h).ceil().clamp(0.0, out.height() as f64) as u32;
    if s.backdrop == WallpaperBackdrop::Blur {
        let small = shrink_and_soften(&src.rgba, 24);
        let to = WallpaperLogic::place(
            WallpaperFit::Fill,
            src.width as f64,
            src.height as f64,
            area.w,
            area.h,
            None,
        );
        let tw = to.w.round().max(1.0) as u32;
        let th = to.h.round().max(1.0) as u32;
        let mut up = resize_rgba(&small, tw, th);
        if let Some(m) = matrix {
            apply_matrix(&mut up, m);
        }
        blit_clipped(
            out,
            &up,
            (area.x + to.x).round() as i32,
            (area.y + to.y).round() as i32,
            (cl, ct, cr, cb),
        );
        return;
    }
    let dom = src.dominant();
    let adj = WallpaperLogic::adjust(matrix.as_ref(), dom);
    let px = [
        ((adj >> 16) & 0xFF) as u8,
        ((adj >> 8) & 0xFF) as u8,
        (adj & 0xFF) as u8,
        255,
    ];
    let w = out.width() as usize;
    let raw = out.as_mut();
    for y in ct..cb {
        let row = &mut raw[(y as usize * w * 4)..];
        for x in cl..cr {
            let idx = x as usize * 4;
            row[idx..idx + 4].copy_from_slice(&px);
        }
    }
}

fn draw_cell(
    out: &mut RgbaImage,
    s: &WallpaperSurface,
    src: &SourceImage,
    area: RectD,
    clip: (u32, u32, u32, u32),
    matrix: &Option<[[f32; 5]; 5]>,
) {
    let f = &s.framing;
    let place = WallpaperLogic::place(
        s.fit,
        src.width as f64,
        src.height as f64,
        area.w,
        area.h,
        Some(f),
    );
    let blur_w = if s.adjust.blur > 0 {
        let bw = WallpaperLogic::blur_width(s.adjust.blur, place.w);
        if bw < src.rgba.width() as i32 {
            Some(bw)
        } else {
            None
        }
    } else {
        None
    };

    let tw = place.w.round().max(1.0) as u32;
    let th = place.h.round().max(1.0) as u32;
    let mut img = if let Some(bw) = blur_w {
        let small = shrink_and_soften(&src.rgba, bw);
        resize_rgba(&small, tw, th)
    } else {
        resize_rgba(&src.rgba, tw, th)
    };

    if f.flip_x {
        image::imageops::flip_horizontal_in_place(&mut img);
    }
    if f.flip_y {
        image::imageops::flip_vertical_in_place(&mut img);
    }
    if let Some(m) = matrix {
        apply_matrix(&mut img, m);
    }

    if s.fit == WallpaperFit::Tile {
        let ox = (area.x + place.x).round() as i32;
        let oy = (area.y + place.y).round() as i32;
        let iw = img.width() as i32;
        let ih = img.height() as i32;
        let (cl, ct, cr, cb) = clip;
        let out_w = out.width() as usize;
        let src_raw = img.as_raw();
        let dst_raw = out.as_mut();
        for y in ct..cb {
            let sy = (y as i32 - oy).rem_euclid(ih) as usize;
            for x in cl..cr {
                let sx = (x as i32 - ox).rem_euclid(iw) as usize;
                let si = (sy * iw as usize + sx) * 4;
                let di = (y as usize * out_w + x as usize) * 4;
                dst_raw[di..di + 4].copy_from_slice(&src_raw[si..si + 4]);
            }
        }
        return;
    }

    if f.rotate == 0 {
        blit_clipped(
            out,
            &img,
            (area.x + place.x).round() as i32,
            (area.y + place.y).round() as i32,
            clip,
        );
    } else {
        blit_rotated(
            out,
            &img,
            area.x + place.x + place.w / 2.0,
            area.y + place.y + place.h / 2.0,
            f.rotate as f64,
            clip,
        );
    }
}

fn blit_clipped(dst: &mut RgbaImage, src: &RgbaImage, ox: i32, oy: i32, clip: (u32, u32, u32, u32)) {
    let (cl, ct, cr, cb) = clip;
    let sw = src.width() as i32;
    let sh = src.height() as i32;
    let x0 = cl.max(ox.max(0) as u32);
    let y0 = ct.max(oy.max(0) as u32);
    let x1 = cr.min((ox + sw).max(0) as u32).min(dst.width());
    let y1 = cb.min((oy + sh).max(0) as u32).min(dst.height());
    if x1 <= x0 || y1 <= y0 {
        return;
    }
    let copy_len = (x1 - x0) as usize * 4;
    let dw = dst.width() as usize * 4;
    let sw_bytes = src.width() as usize * 4;
    let sraw = src.as_raw();
    let draw = dst.as_mut();
    for y in y0..y1 {
        let sy = (y as i32 - oy) as usize;
        let sx = (x0 as i32 - ox) as usize;
        let di = y as usize * dw + x0 as usize * 4;
        let si = sy * sw_bytes + sx * 4;
        draw[di..di + copy_len].copy_from_slice(&sraw[si..si + copy_len]);
    }
}

fn blit_rotated(
    dst: &mut RgbaImage,
    src: &RgbaImage,
    cx: f64,
    cy: f64,
    angle_deg: f64,
    clip: (u32, u32, u32, u32),
) {
    let (cl, ct, cr, cb) = clip;
    let rad = (-angle_deg).to_radians();
    let cos = rad.cos();
    let sin = rad.sin();
    let sw = src.width() as f64;
    let sh = src.height() as f64;
    let scx = sw / 2.0;
    let scy = sh / 2.0;
    let out_w = dst.width() as usize;
    let sraw = src.as_raw();
    let draw = dst.as_mut();
    let row_stride = out_w * 4;
    let rows = (cb - ct) as usize;
    draw[(ct as usize * row_stride)..((ct as usize + rows) * row_stride)]
        .par_chunks_exact_mut(row_stride)
        .enumerate()
        .for_each(|(dy, row)| {
            let y = ct + dy as u32;
            let ry = y as f64 - cy;
            for x in cl..cr {
                let rx = x as f64 - cx;
                let sx = rx * cos - ry * sin + scx;
                let sy = rx * sin + ry * cos + scy;
                if sx >= 0.0 && sy >= 0.0 && sx < sw - 1.0 && sy < sh - 1.0 {
                    let ix = sx as usize;
                    let iy = sy as usize;
                    let si = (iy * src.width() as usize + ix) * 4;
                    let di = x as usize * 4;
                    row[di..di + 4].copy_from_slice(&sraw[si..si + 4]);
                }
            }
        });
}

fn resize_rgba(src: &RgbaImage, dst_w: u32, dst_h: u32) -> RgbaImage {
    let dst_w = dst_w.max(1);
    let dst_h = dst_h.max(1);
    if src.width() == dst_w && src.height() == dst_h {
        return src.clone();
    }
    let Ok(fir_src) =
        FirImage::from_vec_u8(src.width(), src.height(), src.as_raw().clone(), PixelType::U8x4)
    else {
        return image::imageops::resize(src, dst_w, dst_h, image::imageops::FilterType::CatmullRom);
    };
    let mut fir_dst = FirImage::new(dst_w, dst_h, PixelType::U8x4);
    let mut resizer = Resizer::new();
    let opts = ResizeOptions::new().resize_alg(ResizeAlg::Convolution(
        fast_image_resize::FilterType::CatmullRom,
    ));
    let _ = resizer.resize(&fir_src, &mut fir_dst, &opts);
    RgbaImage::from_raw(dst_w, dst_h, fir_dst.into_vec()).unwrap_or_else(|| src.clone())
}

fn shrink_and_soften(src: &RgbaImage, width: i32) -> RgbaImage {
    let w = (width.max(width.min(2 * width).min(2560))).min(src.width() as i32).max(1) as u32;
    let h = ((w as f64 * src.height() as f64 / src.width().max(1) as f64).round() as u32).max(1);
    let mut small = resize_rgba(src, w, h);
    let mut buf = small.as_raw().clone();
    let mut tmp = vec![0u8; buf.len()];
    let row_bytes = w as usize * 4;
    for across in [true, true, false, false] {
        if across {
            tmp.par_chunks_exact_mut(row_bytes)
                .enumerate()
                .for_each(|(y, out_row)| {
                    let src_row = &buf[y * row_bytes..(y + 1) * row_bytes];
                    for x in 0..w as usize {
                        let xl = x.saturating_sub(1) * 4;
                        let xm = x * 4;
                        let xr = (x + 1).min(w as usize - 1) * 4;
                        for c in 0..4 {
                            out_row[xm + c] =
                                ((src_row[xl + c] as u16 + 2 * src_row[xm + c] as u16 + src_row[xr + c] as u16 + 2) >> 2)
                                    as u8;
                        }
                    }
                });
        } else {
            tmp.par_chunks_exact_mut(row_bytes)
                .enumerate()
                .for_each(|(y, out_row)| {
                    let yt = y.saturating_sub(1) * row_bytes;
                    let ym = y * row_bytes;
                    let yb = (y + 1).min(h as usize - 1) * row_bytes;
                    for i in 0..row_bytes {
                        out_row[i] = ((buf[yt + i] as u16 + 2 * buf[ym + i] as u16 + buf[yb + i] as u16 + 2) >> 2) as u8;
                    }
                });
        }
        buf.copy_from_slice(&tmp);
    }
    if let Some(res) = RgbaImage::from_raw(w, h, buf) {
        small = res;
    }
    small
}

fn apply_matrix(img: &mut RgbaImage, m: &[[f32; 5]; 5]) {
    img.as_mut().par_chunks_exact_mut(4).for_each(|px| {
        let r = px[0] as f32 / 255.0;
        let g = px[1] as f32 / 255.0;
        let b = px[2] as f32 / 255.0;
        let nr = r * m[0][0] + g * m[1][0] + b * m[2][0] + m[4][0];
        let ng = r * m[0][1] + g * m[1][1] + b * m[2][1] + m[4][1];
        let nb = r * m[0][2] + g * m[1][2] + b * m[2][2] + m[4][2];
        px[0] = (nr.clamp(0.0, 1.0) * 255.0).round() as u8;
        px[1] = (ng.clamp(0.0, 1.0) * 255.0).round() as u8;
        px[2] = (nb.clamp(0.0, 1.0) * 255.0).round() as u8;
    });
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::Rgba;
    use sector_core::{
        RectI, WallpaperAdjust, WallpaperCell, WallpaperFraming, WallpaperProfile,
        WallpaperScreen, WallpaperTone,
    };

    fn temp_dir(name: &str) -> std::path::PathBuf {
        let dir = std::env::temp_dir().join(format!(
            "sector-wp-test-{name}-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map(|d| d.as_nanos())
                .unwrap_or(0)
        ));
        let _ = fs::create_dir_all(&dir);
        dir
    }

    fn two_colors(dir: &Path, w: u32, h: u32, name: &str) -> String {
        let mut img = RgbaImage::new(w, h);
        for y in 0..h {
            for x in 0..w {
                let c = if x < w / 2 {
                    Rgba([255, 0, 0, 255])
                } else {
                    Rgba([0, 0, 255, 255])
                };
                img.put_pixel(x, y, c);
            }
        }
        let path = dir.join(name);
        img.save(&path).expect("save png");
        path.to_string_lossy().into_owned()
    }

    fn compose_map(dir: &Path, s: WallpaperSurface, screens: &[WallpaperScreen]) -> HashMap<String, RgbaImage> {
        let profile = WallpaperProfile {
            name: "p".to_string(),
            surfaces: vec![s],
            ..Default::default()
        };
        let plans = WallpaperLogic::plan(&profile, screens, |surf, slot| {
            if surf.files.is_empty() {
                None
            } else {
                Some(surf.files[slot.index % surf.files.len()].clone())
            }
        });
        let work: Vec<(WallpaperPlan, String)> = plans
            .into_iter()
            .enumerate()
            .map(|(i, p)| {
                let out = dir.join(format!("out-{i}.png")).to_string_lossy().into_owned();
                (p, out)
            })
            .collect();
        let stop = AtomicBool::new(false);
        let problems = compose_background(&work, &stop);
        assert!(problems.is_empty(), "problems: {problems:?}");
        work.into_iter()
            .map(|(p, f)| {
                let img = image::open(&f).expect("open composed").to_rgba8();
                (p.monitor_id, img)
            })
            .collect()
    }

    fn assert_px(expected: [u8; 3], img: &RgbaImage, x: u32, y: u32) {
        let p = img.get_pixel(x, y);
        assert!(
            (p[0] as i32 - expected[0] as i32).abs() <= 4
                && (p[1] as i32 - expected[1] as i32).abs() <= 4
                && (p[2] as i32 - expected[2] as i32).abs() <= 4,
            "({x},{y}): got {:?}, expected {expected:?}",
            p.0
        );
    }

    fn screen_a() -> WallpaperScreen {
        WallpaperScreen {
            id: "A".to_string(),
            bounds: RectI::new(-400, 0, 0, 300),
            dpi: 96,
            mm_width: 0,
            mm_height: 0,
            zones: None,
        }
    }

    fn screen_b() -> WallpaperScreen {
        WallpaperScreen {
            id: "B".to_string(),
            bounds: RectI::new(0, 0, 500, 300),
            dpi: 96,
            mm_width: 0,
            mm_height: 0,
            zones: None,
        }
    }

    #[test]
    fn une_image_par_ecran_a_la_taille_exacte() {
        let dir = temp_dir("exact");
        let file = two_colors(&dir, 1000, 600, "deux.png");
        let s = WallpaperSurface {
            files: vec![file],
            ..Default::default()
        };
        let r = compose_map(&dir, s, &[screen_a(), screen_b()]);
        assert_eq!(r["A"].dimensions(), (400, 300));
        assert_eq!(r["B"].dimensions(), (500, 300));
        for img in r.values() {
            assert_px([255, 0, 0], img, 0, 0);
            assert_px([255, 0, 0], img, 5, 299);
            assert_px([0, 0, 255], img, img.width() - 1, img.height() - 1);
        }
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn etendue_se_raccorde_au_pixel() {
        let dir = temp_dir("span");
        let file = two_colors(&dir, 900, 300, "deux.png");
        let s = WallpaperSurface {
            monitors: vec!["A".to_string(), "B".to_string()],
            files: vec![file],
            ..Default::default()
        };
        let r = compose_map(&dir, s, &[screen_a(), screen_b()]);
        assert_px([255, 0, 0], &r["A"], 399, 150);
        assert_px([255, 0, 0], &r["B"], 48, 150);
        assert_px([0, 0, 255], &r["B"], 52, 150);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn fit_avec_fond_couleur_dominant_ou_flou() {
        let dir = temp_dir("fit");
        let file = two_colors(&dir, 100, 300, "deux.png");
        let mut s = WallpaperSurface {
            files: vec![file],
            fit: WallpaperFit::Fit,
            backdrop: WallpaperBackdrop::Color,
            backdrop_colors: WallpaperColors {
                from: "#00FF00".to_string(),
                ..Default::default()
            },
            ..Default::default()
        };
        let r = compose_map(&dir, s.clone(), &[screen_b()]);
        assert_px([0, 255, 0], &r["B"], 198, 150);
        assert_px([255, 0, 0], &r["B"], 202, 150);
        assert_px([0, 0, 255], &r["B"], 297, 150);
        assert_px([0, 255, 0], &r["B"], 302, 150);

        s.backdrop = WallpaperBackdrop::Dominant;
        let r2 = compose_map(&dir, s.clone(), &[screen_b()]);
        let p = r2["B"].get_pixel(10, 10).0;
        let is_red = p[0] > 245 && p[1] < 5 && p[2] < 5;
        let is_blue = p[2] > 245 && p[0] < 5 && p[1] < 5;
        assert!(is_red || is_blue, "dominant: {p:?}");

        s.backdrop = WallpaperBackdrop::Blur;
        let r3 = compose_map(&dir, s, &[screen_b()]);
        assert_px([255, 0, 0], &r3["B"], 2, 150);
        assert_px([0, 0, 255], &r3["B"], 497, 150);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn mosaique_repetee_depuis_le_coin() {
        let dir = temp_dir("tile");
        let file = two_colors(&dir, 100, 100, "deux.png");
        let s = WallpaperSurface {
            files: vec![file],
            fit: WallpaperFit::Tile,
            ..Default::default()
        };
        let r = compose_map(&dir, s, &[screen_b()]);
        for x in [0, 100, 400] {
            assert_px([255, 0, 0], &r["B"], x + 25, 250);
            assert_px([0, 0, 255], &r["B"], x + 75, 250);
        }
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn couleur_et_degrade() {
        let dir = temp_dir("grad");
        let s1 = WallpaperSurface {
            source: WallpaperSource::Color,
            colors: WallpaperColors {
                from: "#336699".to_string(),
                ..Default::default()
            },
            ..Default::default()
        };
        let r1 = compose_map(&dir, s1, &[screen_b()]);
        assert_px([0x33, 0x66, 0x99], &r1["B"], 250, 150);

        let s2 = WallpaperSurface {
            source: WallpaperSource::Gradient,
            colors: WallpaperColors {
                from: "#000000".to_string(),
                to: "#FFFFFF".to_string(),
                angle: 0,
            },
            ..Default::default()
        };
        let r2 = compose_map(&dir, s2, &[screen_b()]);
        assert!(r2["B"].get_pixel(1, 150)[0] < 5);
        assert!(r2["B"].get_pixel(498, 150)[0] > 250);
        assert!((r2["B"].get_pixel(250, 10)[0] as i32 - 127).abs() < 6);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn fichiers_absents_illisibles_ou_trop_grands_ne_bloquent_pas_les_autres() {
        let dir = temp_dir("bad");
        let bad = dir.join("faux.jpg");
        fs::write(&bad, "pas une image").expect("write bad");
        let ok_src = two_colors(&dir, 10, 10, "src.png");
        let ok_out = dir.join("ok.png").to_string_lossy().into_owned();
        let make = |id: &str, file: String| WallpaperPlan {
            monitor_id: id.to_string(),
            width: 50,
            height: 40,
            view: RectD::new(0.0, 0.0, 50.0, 40.0),
            canvas_width: 50.0,
            canvas_height: 40.0,
            surface: WallpaperSurface::default(),
            cells: vec![WallpaperCell {
                area: RectD::new(0.0, 0.0, 50.0, 40.0),
                file,
            }],
        };
        let work = vec![
            (make("1", bad.to_string_lossy().into_owned()), dir.join("x1.png").to_string_lossy().into_owned()),
            (make("2", "absent.jpg".to_string()), dir.join("x2.png").to_string_lossy().into_owned()),
            (make("3", String::new()), dir.join("x3.png").to_string_lossy().into_owned()),
            (make("4", ok_src), ok_out.clone()),
        ];
        let stop = AtomicBool::new(false);
        let problems = compose_background(&work, &stop);
        let mut keys: Vec<_> = problems.keys().cloned().collect();
        keys.sort();
        assert_eq!(keys, vec!["1", "2", "3"]);
        assert!(Path::new(&ok_out).exists());
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn cadrage_zoom_decalage_miroir_rotation() {
        let dir = temp_dir("frame");
        let file = two_colors(&dir, 500, 300, "deux.png");
        let run = |f: WallpaperFraming, fit: WallpaperFit| {
            let s = WallpaperSurface {
                files: vec![file.clone()],
                fit,
                framing: f,
                ..Default::default()
            };
            compose_map(&dir, s, &[screen_b()])["B"].clone()
        };
        let b1 = run(WallpaperFraming { x: 20, ..Default::default() }, WallpaperFit::Fill);
        assert_px([255, 0, 0], &b1, 348, 150);
        assert_px([0, 0, 255], &b1, 352, 150);

        let b2 = run(WallpaperFraming { flip_x: true, ..Default::default() }, WallpaperFit::Fill);
        assert_px([0, 0, 255], &b2, 5, 150);
        assert_px([255, 0, 0], &b2, 495, 150);

        let b3 = run(WallpaperFraming { rotate: 90, ..Default::default() }, WallpaperFit::Fill);
        assert_px([255, 0, 0], &b3, 250, 5);
        assert_px([0, 0, 255], &b3, 250, 295);

        let b4 = run(WallpaperFraming { zoom: 200, x: 50, ..Default::default() }, WallpaperFit::Fill);
        assert_px([255, 0, 0], &b4, 0, 150);
        assert_px([255, 0, 0], &b4, 495, 150);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn couleurs_flou_et_assombrissement() {
        let dir = temp_dir("adj");
        let file = two_colors(&dir, 500, 300, "deux.png");
        let run = |a: WallpaperAdjust| {
            let s = WallpaperSurface {
                files: vec![file.clone()],
                adjust: a,
                ..Default::default()
            };
            compose_map(&dir, s, &[screen_b()])["B"].clone()
        };
        let gray = run(WallpaperAdjust { tone: WallpaperTone::Gray, ..Default::default() });
        assert_px([76, 76, 76], &gray, 50, 150);
        assert_px([29, 29, 29], &gray, 450, 150);

        let dark = run(WallpaperAdjust { darken: 50, ..Default::default() });
        assert_px([128, 0, 0], &dark, 50, 150);

        let blur = run(WallpaperAdjust { blur: 100, ..Default::default() });
        let mid = blur.get_pixel(245, 150)[2];
        assert!((50..=205).contains(&mid), "blur mid blue={mid}");
        assert_px([255, 0, 0], &blur, 5, 5);
        assert_px([0, 0, 255], &blur, 495, 295);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn une_image_par_zone_marge_comprise() {
        let dir = temp_dir("zones");
        let one = two_colors(&dir, 100, 100, "1.png");
        let two_path = dir.join("2.png");
        RgbaImage::from_pixel(100, 100, Rgba([0, 255, 0, 255]))
            .save(&two_path)
            .expect("save green");
        let two = two_path.to_string_lossy().into_owned();
        let s = WallpaperSurface {
            per_zone: true,
            files: vec![one, two],
            fit: WallpaperFit::Stretch,
            backdrop: WallpaperBackdrop::Color,
            backdrop_colors: WallpaperColors {
                from: "#000000".to_string(),
                ..Default::default()
            },
            ..Default::default()
        };
        let mut sc = screen_b();
        sc.zones = Some(vec![
            RectI::new(10, 10, 245, 290),
            RectI::new(255, 10, 490, 290),
        ]);
        let r = compose_map(&dir, s, &[sc]);
        let img = &r["B"];
        assert_px([0, 0, 0], img, 9, 150);
        assert_px([255, 0, 0], img, 10, 150);
        assert_px([0, 0, 255], img, 244, 150);
        assert_px([0, 0, 0], img, 245, 150);
        assert_px([0, 0, 0], img, 254, 150);
        assert_px([0, 255, 0], img, 255, 10);
        assert_px([0, 255, 0], img, 489, 289);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn annulation_stop_flag() {
        let stop = AtomicBool::new(true);
        let plan = WallpaperPlan {
            monitor_id: "1".to_string(),
            width: 5,
            height: 5,
            view: RectD::new(0.0, 0.0, 5.0, 5.0),
            canvas_width: 5.0,
            canvas_height: 5.0,
            surface: WallpaperSurface::default(),
            cells: Vec::new(),
        };
        let res = compose_background(&[(plan, "unused.png".to_string())], &stop);
        assert!(res.is_empty());
    }

    #[test]
    fn mosaique_minuscule_4k_rapide() {
        let dir = temp_dir("tile4k");
        let file = two_colors(&dir, 2, 1, "tiny.png");
        let s = WallpaperSurface {
            files: vec![file],
            fit: WallpaperFit::Tile,
            ..Default::default()
        };
        let screen_4k = WallpaperScreen {
            id: "K".to_string(),
            bounds: RectI::new(0, 0, 3840, 2160),
            dpi: 96,
            mm_width: 0,
            mm_height: 0,
            zones: None,
        };
        let start = std::time::Instant::now();
        let r = compose_map(&dir, s, &[screen_4k]);
        assert!(start.elapsed().as_secs() < 5, "took {:?}", start.elapsed());
        assert_px([255, 0, 0], &r["K"], 3838, 2159);
        assert_px([0, 0, 255], &r["K"], 3839, 0);
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn flou_sans_lisere_autour_des_contours() {
        let dir = temp_dir("blur_edge");
        let mut img = RgbaImage::from_pixel(1000, 600, Rgba([100, 100, 100, 255]));
        for i in 0..600u32 {
            let x = (i * 1000 / 600).min(999);
            for dx in 0..8u32 {
                if x + dx < 1000 {
                    img.put_pixel(x + dx, i, Rgba([255, 255, 255, 255]));
                }
            }
        }
        let path = dir.join("line.png");
        img.save(&path).expect("save line");
        let file = path.to_string_lossy().into_owned();
        for blur in [10, 40, 80] {
            let s = WallpaperSurface {
                files: vec![file.clone()],
                adjust: WallpaperAdjust { blur, ..Default::default() },
                framing: WallpaperFraming { zoom: 150, rotate: 20, ..Default::default() },
                ..Default::default()
            };
            let r = compose_map(&dir, s, &[screen_b()])["B"].clone();
            let darkest = r.pixels().map(|p| p[0]).min().unwrap_or(0);
            assert!((97..=101).contains(&darkest), "blur={blur} darkest={darkest}");
        }
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn webp_lu_sans_erreur() {
        let dir = temp_dir("webp");
        let bytes = [
            0x52, 0x49, 0x46, 0x46, 0x1A, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50,
            0x56, 0x50, 0x38, 0x4C, 0x0D, 0x00, 0x00, 0x00, 0x2F, 0x00, 0x00, 0x00,
            0x10, 0x07, 0x10, 0x11, 0x11, 0x88, 0x88, 0xFE, 0x07, 0x00,
        ];
        let path = dir.join("un.webp");
        fs::write(&path, bytes).expect("write webp");
        let f = path.to_string_lossy().into_owned();
        assert_eq!(image_size(&f), Some((1, 1)));
        let src = load_source(&f).expect("load webp");
        assert_eq!((src.width, src.height), (1, 1));
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn idesktop_wallpaper_read_only_ok() {
        let bg = read_background().expect("IDesktopWallpaper read_background via CLSCTX_ALL");
        assert!(!bg.images.is_empty(), "expected at least 1 screen in IDesktopWallpaper");
    }
}
