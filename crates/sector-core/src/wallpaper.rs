use crate::config::ConfigStore;
use crate::geometry::{RectD, RectI};
use crate::hotkeys::Hotkey;
use crate::i18n;
use crate::wallpaper_online::WallpaperOnline;
use crate::wallpaper_show::{WallpaperShow, WallpaperTrigger};
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet, VecDeque};

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
pub enum WallpaperFit {
    #[default]
    Fill,
    Fit,
    Stretch,
    Center,
    Tile,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
pub enum WallpaperSource {
    #[default]
    Image,
    Folder,
    Color,
    Gradient,
    Web,
    Nasa,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
pub enum WallpaperBackdrop {
    #[default]
    Dominant,
    Color,
    Gradient,
    Blur,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
pub enum WallpaperTone {
    #[default]
    Normal,
    Gray,
    Sepia,
    Invert,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
pub enum WallpaperOrder {
    #[default]
    Random,
    Name,
    Date,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WallpaperColors {
    pub from: String,
    pub to: String,
    pub angle: i32,
}

impl Default for WallpaperColors {
    fn default() -> Self {
        Self {
            from: "#1F3A5F".to_string(),
            to: "#0B1320".to_string(),
            angle: 90,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WallpaperFraming {
    pub zoom: i32,
    pub x: i32,
    pub y: i32,
    pub rotate: i32,
    pub flip_x: bool,
    pub flip_y: bool,
}

impl Default for WallpaperFraming {
    fn default() -> Self {
        Self {
            zoom: 100,
            x: 0,
            y: 0,
            rotate: 0,
            flip_x: false,
            flip_y: false,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WallpaperAdjust {
    pub tone: WallpaperTone,
    pub brightness: i32,
    pub contrast: i32,
    pub saturation: i32,
    pub tint: String,
    pub tint_strength: i32,
    pub blur: i32,
    pub darken: i32,
}

impl Default for WallpaperAdjust {
    fn default() -> Self {
        Self {
            tone: WallpaperTone::Normal,
            brightness: 0,
            contrast: 0,
            saturation: 0,
            tint: "#3366CC".to_string(),
            tint_strength: 0,
            blur: 0,
            darken: 0,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WallpaperSlideshow {
    pub minutes: i32,
    pub at: String,
    pub at_start: bool,
    pub order: WallpaperOrder,
    pub match_orientation: bool,
    pub min_width: i32,
    pub pause_fullscreen: bool,
    pub pause_battery: bool,
    pub pause_locked: bool,
}

impl WallpaperSlideshow {
    pub const MAX_MINUTES: i32 = 30 * 24 * 60;
}

impl Default for WallpaperSlideshow {
    fn default() -> Self {
        Self {
            minutes: 30,
            at: String::new(),
            at_start: false,
            order: WallpaperOrder::Random,
            match_orientation: true,
            min_width: 0,
            pause_fullscreen: true,
            pause_battery: true,
            pause_locked: true,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WallpaperSurface {
    pub monitors: Vec<String>,
    pub per_zone: bool,
    pub source: WallpaperSource,
    pub files: Vec<String>,
    pub folders: Vec<String>,
    pub subfolders: bool,
    pub address: String,
    pub slideshow: WallpaperSlideshow,
    pub colors: WallpaperColors,
    pub fit: WallpaperFit,
    pub backdrop: WallpaperBackdrop,
    pub backdrop_colors: WallpaperColors,
    pub framing: WallpaperFraming,
    pub adjust: WallpaperAdjust,
    pub bezel_mm: f64,
    pub physical_size: bool,
}

impl Default for WallpaperSurface {
    fn default() -> Self {
        Self {
            monitors: Vec::new(),
            per_zone: false,
            source: WallpaperSource::Image,
            files: Vec::new(),
            folders: Vec::new(),
            subfolders: true,
            address: String::new(),
            slideshow: WallpaperSlideshow::default(),
            colors: WallpaperColors::default(),
            fit: WallpaperFit::Fill,
            backdrop: WallpaperBackdrop::Dominant,
            backdrop_colors: WallpaperColors::default(),
            framing: WallpaperFraming::default(),
            adjust: WallpaperAdjust::default(),
            bezel_mm: 0.0,
            physical_size: false,
        }
    }
}

impl WallpaperSurface {
    pub fn file(&self) -> &str {
        self.files.first().map(String::as_str).unwrap_or("")
    }

    pub fn set_file(&mut self, value: impl Into<String>) {
        let s = value.into();
        self.files = if s.is_empty() { Vec::new() } else { vec![s] };
    }

    pub fn for_monitors(&self, monitors: Vec<String>) -> Self {
        let mut copy = self.clone();
        copy.monitors = monitors;
        copy
    }

    pub fn look(&self) -> Self {
        let mut copy = self.for_monitors(Vec::new());
        copy.files.clear();
        copy.folders.clear();
        copy.address.clear();
        copy.slideshow = WallpaperSlideshow::default();
        copy
    }
}

#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WallpaperProfile {
    pub name: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hotkey: Option<String>,
    pub surfaces: Vec<WallpaperSurface>,
}

#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WallpaperConfig {
    pub enabled: bool,
    pub active_profile: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub next_hotkey: Option<String>,
    pub profiles: Vec<WallpaperProfile>,
    pub triggers: Vec<WallpaperTrigger>,
    pub excluded: Vec<String>,
}

impl WallpaperConfig {
    pub fn active(&self) -> Option<&WallpaperProfile> {
        self.profiles
            .iter()
            .find(|p| p.name == self.active_profile)
            .or_else(|| self.profiles.first())
    }

    pub fn active_mut(&mut self) -> Option<&mut WallpaperProfile> {
        let active_name = self.active_profile.clone();
        if let Some(pos) = self.profiles.iter().position(|p| p.name == active_name) {
            self.profiles.get_mut(pos)
        } else {
            self.profiles.first_mut()
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WallpaperScreen {
    pub id: String,
    pub bounds: RectI,
    pub dpi: i32,
    pub mm_width: i32,
    pub mm_height: i32,
    pub zones: Option<Vec<RectI>>,
}

#[derive(Debug, Clone, PartialEq)]
pub struct WallpaperSlot {
    pub id: String,
    pub area: RectD,
    pub index: usize,
    pub count: usize,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WallpaperCell {
    pub area: RectD,
    pub file: String,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WallpaperPlan {
    pub monitor_id: String,
    pub width: i32,
    pub height: i32,
    pub view: RectD,
    pub canvas_width: f64,
    pub canvas_height: f64,
    pub surface: WallpaperSurface,
    pub cells: Vec<WallpaperCell>,
}

pub struct WallpaperLogic;

pub fn is_hex_color(s: &str) -> bool {
    let bytes = s.as_bytes();
    bytes.len() == 7 && bytes[0] == b'#' && bytes[1..].iter().all(u8::is_ascii_hexdigit)
}

fn is_local_windows_path(s: &str) -> bool {
    let b = s.as_bytes();
    b.len() >= 3 && b[0].is_ascii_alphabetic() && b[1] == b':' && b[2] == b'\\'
}

impl WallpaperLogic {
    pub const MAX_PIXELS: i64 = 100_000_000;

    pub fn rgb(color: &str) -> i32 {
        if is_hex_color(color) {
            i32::from_str_radix(&color[1..], 16).unwrap_or(0)
        } else {
            0
        }
    }

    pub fn normalize(cfg: &mut WallpaperConfig, warnings: &mut Vec<String>) {
        cfg.excluded = clean_paths(&cfg.excluded);
        cfg.next_hotkey = Hotkey::parse(cfg.next_hotkey.as_deref()).map(|h| h.to_string());
        let mut names = HashSet::new();
        cfg.profiles.retain_mut(|p| {
            let low = p.name.to_lowercase();
            if !names.insert(low) {
                warnings.push(i18n::f(
                    "Profil de fond d'écran « {0} » en double : ignoré.",
                    &[&p.name],
                ));
                return false;
            }
            p.hotkey = Hotkey::parse(p.hotkey.as_deref()).map(|h| h.to_string());
            let mut seen = HashSet::new();
            let mut others = false;
            let mut kept_surfaces = Vec::new();
            for mut s in std::mem::take(&mut p.surfaces) {
                let was_others = s.monitors.is_empty();
                let before = s.monitors.len();
                s.monitors.retain(|m| !m.trim().is_empty() && seen.insert(m.clone()));
                if s.monitors.len() != before || (was_others && others) {
                    warnings.push(i18n::f(
                        "Fond d'écran « {0} » : un écran était cité deux fois.",
                        &[&p.name],
                    ));
                }
                if s.monitors.is_empty() && (!was_others || others) {
                    continue;
                }
                others |= was_others;
                s.files = clean_paths(&s.files);
                s.folders = clean_paths(&s.folders);
                s.address = WallpaperOnline::address(&s.address).unwrap_or_default();
                clean_colors(&mut s.colors);
                clean_colors(&mut s.backdrop_colors);
                s.bezel_mm = if s.bezel_mm.is_finite() {
                    s.bezel_mm.clamp(0.0, 200.0)
                } else {
                    0.0
                };
                clean_slideshow(&mut s.slideshow);
                clean_framing(&mut s.framing);
                clean_adjust(&mut s.adjust);
                kept_surfaces.push(s);
            }
            p.surfaces = kept_surfaces;
            true
        });
        let valid_profiles: Vec<String> = cfg.profiles.iter().map(|p| p.name.clone()).collect();
        cfg.triggers.retain(|t| {
            let ok = valid_profiles.contains(&t.profile) && WallpaperShow::is_valid(t);
            if !ok {
                warnings.push(i18n::t("Déclencheur de fond d'écran invalide : ignoré."));
            }
            ok
        });
    }

    pub fn export(profile: &WallpaperProfile) -> String {
        let copy = WallpaperProfile {
            name: profile.name.clone(),
            hotkey: None,
            surfaces: profile
                .surfaces
                .iter()
                .map(|s| {
                    let mut c = s.clone();
                    c.address.clear();
                    c
                })
                .collect(),
        };
        serde_json::to_string_pretty(&copy).unwrap_or_default()
    }

    pub fn import(json: &str) -> Option<WallpaperProfile> {
        if json.len() > 1_000_000 {
            return None;
        }
        let cleaned = ConfigStore::strip_jsonc(json);
        let mut profile: WallpaperProfile = serde_json::from_str(&cleaned).ok()?;
        if profile.surfaces.is_empty() || profile.surfaces.len() > 100 {
            return None;
        }
        profile.hotkey = None;
        let trimmed = profile.name.trim();
        profile.name = if trimmed.is_empty() {
            "1".to_string()
        } else {
            trimmed.chars().take(60).collect()
        };
        let mut wrapper = WallpaperConfig {
            profiles: vec![profile],
            ..Default::default()
        };
        Self::normalize(&mut wrapper, &mut Vec::new());
        let mut profile = wrapper.profiles.into_iter().next()?;
        for s in &mut profile.surfaces {
            s.files.retain(|f| is_local_windows_path(f));
            s.folders.retain(|f| is_local_windows_path(f));
            if WallpaperOnline::is_online(s) {
                s.source = WallpaperSource::Image;
                s.files.clear();
            }
            s.address.clear();
        }
        (!profile.surfaces.is_empty()).then_some(profile)
    }

    pub fn free_name(cfg: &WallpaperConfig, name: &str) -> String {
        let taken = |n: &str| cfg.profiles.iter().any(|p| p.name.eq_ignore_ascii_case(n));
        if !taken(name) {
            return name.to_string();
        }
        for i in 2.. {
            let cand = format!("{name} {i}");
            if !taken(&cand) {
                return cand;
            }
        }
        unreachable!()
    }

    pub fn surface_of<'a>(profile: &'a WallpaperProfile, monitor_id: &str) -> Option<&'a WallpaperSurface> {
        profile
            .surfaces
            .iter()
            .find(|s| s.monitors.iter().any(|m| m == monitor_id))
            .or_else(|| profile.surfaces.iter().find(|s| s.monitors.is_empty()))
    }

    pub fn assign(
        profile: &mut WallpaperProfile,
        chosen: &[String],
        present: &[String],
        model: &WallpaperSurface,
        extend: bool,
    ) {
        if chosen.is_empty() {
            return;
        }
        let base = model.for_monitors(Vec::new());
        profile.surfaces.retain_mut(|s| {
            if s.monitors.is_empty() {
                return true;
            }
            s.monitors.retain(|m| !chosen.contains(m));
            !s.monitors.is_empty()
        });
        if extend && chosen.len() > 1 {
            profile.surfaces.push(base.for_monitors(chosen.to_vec()));
        } else if present.iter().all(|p| chosen.contains(p)) {
            profile.surfaces.retain(|s| !s.monitors.is_empty());
            profile.surfaces.push(base);
        } else {
            for id in chosen {
                profile.surfaces.push(base.for_monitors(vec![id.clone()]));
            }
        }
    }

    pub fn from_current(images: &[(String, String)], fit: WallpaperFit, span: bool, color: i32) -> WallpaperProfile {
        let rgb = format!("#{:06X}", color & 0xFFFFFF);
        let make = |file: &str, ids: Vec<String>| -> WallpaperSurface {
            let mut s = WallpaperSurface {
                monitors: ids,
                fit,
                source: if file.is_empty() {
                    WallpaperSource::Color
                } else {
                    WallpaperSource::Image
                },
                colors: WallpaperColors {
                    from: rgb.clone(),
                    ..Default::default()
                },
                backdrop: WallpaperBackdrop::Color,
                backdrop_colors: WallpaperColors {
                    from: rgb.clone(),
                    ..Default::default()
                },
                ..Default::default()
            };
            s.set_file(file);
            s
        };
        let main = images.first().map(|(_, f)| f.as_str()).unwrap_or("");
        let mut profile = WallpaperProfile {
            name: "1".to_string(),
            hotkey: None,
            surfaces: vec![make(main, Vec::new())],
        };
        if span && images.len() > 1 {
            profile
                .surfaces
                .push(make(main, images.iter().map(|(id, _)| id.clone()).collect()));
        } else {
            for (id, file) in images {
                if file != main {
                    profile.surfaces.push(make(file, vec![id.clone()]));
                }
            }
        }
        profile
    }

    pub fn has_image(s: &WallpaperSurface) -> bool {
        !matches!(s.source, WallpaperSource::Color | WallpaperSource::Gradient)
    }

    pub fn slots(profile: &WallpaperProfile, screens: &[WallpaperScreen]) -> Vec<(WallpaperSurface, WallpaperSlot)> {
        let mut out = Vec::new();
        for (surface, members) in groups(profile, screens) {
            if !Self::has_image(surface) {
                continue;
            }
            let (w, h, _) = Self::canvas(&members, surface.physical_size, surface.bezel_mm);
            for slot in slots_of(surface, &members, w, h) {
                out.push((surface.clone(), slot));
            }
        }
        out
    }

    pub fn rotates(s: &WallpaperSurface, slot: &WallpaperSlot) -> bool {
        s.source == WallpaperSource::Folder
            || (s.source == WallpaperSource::Image
                && s.files.len() > if s.per_zone { slot.count } else { 1 })
    }

    pub fn fixed(s: &WallpaperSurface, slot: &WallpaperSlot) -> String {
        if s.source != WallpaperSource::Image || s.files.is_empty() {
            return String::new();
        }
        let idx = if s.per_zone { slot.index % s.files.len() } else { 0 };
        s.files[idx].clone()
    }

    pub fn plan(
        profile: &WallpaperProfile,
        screens: &[WallpaperScreen],
        mut image: impl FnMut(&WallpaperSurface, &WallpaperSlot) -> Option<String>,
    ) -> Vec<WallpaperPlan> {
        let mut plans = Vec::new();
        for (surface, members) in groups(profile, screens) {
            let (width, height, views) = Self::canvas(&members, surface.physical_size, surface.bezel_mm);
            let mut cells = Vec::new();
            if Self::has_image(surface) {
                let mut missing = false;
                for slot in slots_of(surface, &members, width, height) {
                    match image(surface, &slot) {
                        Some(file) => cells.push(WallpaperCell { area: slot.area, file }),
                        None => {
                            missing = true;
                            break;
                        }
                    }
                }
                if missing {
                    continue;
                }
            }
            let look = surface.look();
            for (m, view) in members.iter().zip(views) {
                plans.push(WallpaperPlan {
                    monitor_id: m.id.clone(),
                    width: m.bounds.width(),
                    height: m.bounds.height(),
                    view,
                    canvas_width: width,
                    canvas_height: height,
                    surface: look.clone(),
                    cells: cells.clone(),
                });
            }
        }
        plans
    }

    pub fn knows_physical_size(screens: &[WallpaperScreen]) -> bool {
        screens.iter().all(|s| s.mm_width > 0 && s.mm_height > 0)
    }

    pub fn canvas(screens: &[WallpaperScreen], physical: bool, bezel_mm: f64) -> (f64, f64, Vec<RectD>) {
        if screens.is_empty() {
            return (0.0, 0.0, Vec::new());
        }
        let phys = physical && Self::knows_physical_size(screens);
        let unit = density(&screens[0]);
        let bezel = bezel_mm * unit;
        let scale: Vec<f64> = screens
            .iter()
            .map(|s| if phys { unit / density(s) } else { 1.0 })
            .collect();
        let mut views: Vec<Option<RectD>> = vec![None; screens.len()];
        let at = |i: usize, x: f64, y: f64| {
            RectD::new(
                x,
                y,
                screens[i].bounds.width() as f64 * scale[i],
                screens[i].bounds.height() as f64 * scale[i],
            )
        };
        views[0] = Some(at(0, 0.0, 0.0));
        let mut queue = VecDeque::from([0usize]);
        while let Some(c) = queue.pop_front() {
            let a = screens[c].bounds;
            let va = views[c].expect("queued view exists");
            for i in 0..screens.len() {
                if views[i].is_some() {
                    continue;
                }
                let b = screens[i].bounds;
                let top = a.top.max(b.top);
                let bottom = a.bottom.min(b.bottom);
                let left = a.left.max(b.left);
                let right = a.right.min(b.right);
                let mid_y = (top + bottom) as f64 / 2.0;
                let mid_x = (left + right) as f64 / 2.0;
                let y = va.y + (mid_y - a.top as f64) * scale[c] - (mid_y - b.top as f64) * scale[i];
                let x = va.x + (mid_x - a.left as f64) * scale[c] - (mid_x - b.left as f64) * scale[i];
                if b.left == a.right && bottom > top {
                    views[i] = Some(at(i, va.right() + bezel, y));
                } else if b.right == a.left && bottom > top {
                    views[i] = Some(at(i, va.x - bezel - b.width() as f64 * scale[i], y));
                } else if b.top == a.bottom && right > left {
                    views[i] = Some(at(i, x, va.bottom() + bezel));
                } else if b.bottom == a.top && right > left {
                    views[i] = Some(at(i, x, va.y - bezel - b.height() as f64 * scale[i]));
                } else {
                    continue;
                }
                queue.push_back(i);
            }
        }
        for i in 0..screens.len() {
            if views[i].is_none() {
                views[i] = Some(at(
                    i,
                    (screens[i].bounds.left - screens[0].bounds.left) as f64,
                    (screens[i].bounds.top - screens[0].bounds.top) as f64,
                ));
            }
        }
        let resolved: Vec<RectD> = views.into_iter().map(|v| v.unwrap_or_default()).collect();
        let min_x = resolved.iter().map(|v| v.x).fold(f64::INFINITY, f64::min);
        let min_y = resolved.iter().map(|v| v.y).fold(f64::INFINITY, f64::min);
        let max_r = resolved.iter().map(|v| v.right()).fold(f64::NEG_INFINITY, f64::max);
        let max_b = resolved.iter().map(|v| v.bottom()).fold(f64::NEG_INFINITY, f64::max);
        let shifted = resolved
            .into_iter()
            .map(|v| RectD::new(v.x - min_x, v.y - min_y, v.w, v.h))
            .collect();
        (max_r - min_x, max_b - min_y, shifted)
    }

    pub fn place(
        fit: WallpaperFit,
        image_width: f64,
        image_height: f64,
        width: f64,
        height: f64,
        framing: Option<&WallpaperFraming>,
    ) -> RectD {
        let def = WallpaperFraming::default();
        let f = framing.unwrap_or(&def);
        let zoom = f.zoom as f64 / 100.0;
        let dx = width * f.x as f64 / 100.0;
        let dy = height * f.y as f64 / 100.0;
        if fit == WallpaperFit::Tile {
            return RectD::new(dx, dy, image_width * zoom, image_height * zoom);
        }
        let angle = (f.rotate as f64).to_radians();
        let cos = angle.cos().abs();
        let sin = angle.sin().abs();
        let (mut w, mut h) = if fit == WallpaperFit::Stretch {
            if sin > cos { (height, width) } else { (width, height) }
        } else {
            let s = match fit {
                WallpaperFit::Fill => ((width * cos + height * sin) / image_width)
                    .max((width * sin + height * cos) / image_height),
                WallpaperFit::Fit => (width / (image_width * cos + image_height * sin))
                    .min(height / (image_width * sin + image_height * cos)),
                _ => 1.0,
            };
            (image_width * s, image_height * s)
        };
        w *= zoom;
        h *= zoom;
        RectD::new((width - w) / 2.0 + dx, (height - h) / 2.0 + dy, w, h)
    }

    pub fn matrix(a: &WallpaperAdjust) -> Option<[[f32; 5]; 5]> {
        const R: f64 = 0.299;
        const G: f64 = 0.587;
        const B: f64 = 0.114;
        let mut m = linear(1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0);
        let mut neutral = true;
        let mut then = |next: [[f64; 5]; 5]| {
            let mut result = [[0.0f64; 5]; 5];
            for i in 0..5 {
                for j in 0..5 {
                    for k in 0..5 {
                        result[i][j] += m[i][k] * next[k][j];
                    }
                }
            }
            m = result;
            neutral = false;
        };
        let saturate_mat = |s: f64| {
            linear(
                R * (1.0 - s) + s,
                R * (1.0 - s),
                R * (1.0 - s),
                G * (1.0 - s),
                G * (1.0 - s) + s,
                G * (1.0 - s),
                B * (1.0 - s),
                B * (1.0 - s),
                B * (1.0 - s) + s,
                0.0,
                0.0,
                0.0,
            )
        };
        if a.tone == WallpaperTone::Gray {
            then(saturate_mat(0.0));
        }
        if a.tone == WallpaperTone::Sepia {
            then(linear(
                0.393, 0.349, 0.272, 0.769, 0.686, 0.534, 0.189, 0.168, 0.131, 0.0, 0.0, 0.0,
            ));
        }
        if a.tone == WallpaperTone::Invert {
            then(linear(-1.0, 0.0, 0.0, 0.0, -1.0, 0.0, 0.0, 0.0, -1.0, 1.0, 1.0, 1.0));
        }
        if a.saturation != 0 {
            then(saturate_mat(1.0 + a.saturation as f64 / 100.0));
        }
        if a.contrast != 0 {
            let c = 1.0 + a.contrast as f64 / if a.contrast > 0 { 50.0 } else { 100.0 };
            let t = (1.0 - c) / 2.0;
            then(linear(c, 0.0, 0.0, 0.0, c, 0.0, 0.0, 0.0, c, t, t, t));
        }
        if a.brightness != 0 {
            let b = a.brightness as f64 / 100.0;
            then(linear(1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, b, b, b));
        }
        if a.tint_strength > 0 {
            let rgb = Self::rgb(&a.tint);
            let s = a.tint_strength as f64 / 100.0;
            let r = ((rgb >> 16) & 255) as f64 / 255.0 * s;
            let g = ((rgb >> 8) & 255) as f64 / 255.0 * s;
            let b = (rgb & 255) as f64 / 255.0 * s;
            let k = 1.0 - s;
            then(linear(
                R * r + k,
                R * g,
                R * b,
                G * r,
                G * g + k,
                G * b,
                B * r,
                B * g,
                B * b + k,
                0.0,
                0.0,
                0.0,
            ));
        }
        if neutral {
            None
        } else {
            let mut out = [[0.0f32; 5]; 5];
            for i in 0..5 {
                for j in 0..5 {
                    out[i][j] = m[i][j] as f32;
                }
            }
            Some(out)
        }
    }

    pub fn adjust(m: Option<&[[f32; 5]; 5]>, rgb: i32) -> i32 {
        let Some(m) = m else { return rgb };
        let r = ((rgb >> 16) & 255) as f64 / 255.0;
        let g = ((rgb >> 8) & 255) as f64 / 255.0;
        let b = (rgb & 255) as f64 / 255.0;
        let to = |j: usize| -> i32 {
            ((r * m[0][j] as f64 + g * m[1][j] as f64 + b * m[2][j] as f64 + m[4][j] as f64)
                .clamp(0.0, 1.0)
                * 255.0)
                .round() as i32
        };
        (to(0) << 16) | (to(1) << 8) | to(2)
    }

    pub fn blur_width(blur: i32, drawn_width: f64) -> i32 {
        let b = blur as f64 / 100.0;
        (drawn_width / (1.0 + b * b * (drawn_width / 24.0 - 1.0).max(0.0))).max(24.0) as i32
    }

    pub fn dominant(pixels: &[i32]) -> i32 {
        let mut sums: HashMap<i32, (i32, i32, i32, i32)> = HashMap::new();
        for &p in pixels {
            if ((p >> 24) & 255) < 128 {
                continue;
            }
            let r = (p >> 16) & 255;
            let g = (p >> 8) & 255;
            let b = p & 255;
            let key = ((r >> 5) << 6) | ((g >> 5) << 3) | (b >> 5);
            let e = sums.entry(key).or_insert((0, 0, 0, 0));
            e.0 += 1;
            e.1 += r;
            e.2 += g;
            e.3 += b;
        }
        sums.values()
            .max_by_key(|s| s.0)
            .map(|m| ((m.1 / m.0) << 16) | ((m.2 / m.0) << 8) | (m.3 / m.0))
            .unwrap_or(0)
    }
}

fn groups<'a>(
    profile: &'a WallpaperProfile,
    screens: &'a [WallpaperScreen],
) -> Vec<(&'a WallpaperSurface, Vec<WallpaperScreen>)> {
    let mut out: Vec<(&'a WallpaperSurface, Vec<WallpaperScreen>)> = Vec::new();
    let mut by_ptr: HashMap<*const WallpaperSurface, usize> = HashMap::new();
    for s in screens {
        let Some(surf) = WallpaperLogic::surface_of(profile, &s.id) else {
            continue;
        };
        if surf.monitors.len() > 1 && !surf.per_zone {
            let key = surf as *const WallpaperSurface;
            if let Some(&idx) = by_ptr.get(&key) {
                out[idx].1.push(s.clone());
            } else {
                by_ptr.insert(key, out.len());
                out.push((surf, vec![s.clone()]));
            }
        } else {
            out.push((surf, vec![s.clone()]));
        }
    }
    out
}

fn slots_of(surface: &WallpaperSurface, members: &[WallpaperScreen], width: f64, height: f64) -> Vec<WallpaperSlot> {
    let id = &members[0].id;
    if !surface.per_zone {
        let slot_id = if surface.monitors.len() > 1 {
            surface.monitors.join("|")
        } else {
            id.clone()
        };
        return vec![WallpaperSlot {
            id: slot_id,
            area: RectD::new(0.0, 0.0, width, height),
            index: 0,
            count: 1,
        }];
    }
    let o = members[0].bounds;
    let fallback = vec![o];
    let zones = members[0]
        .zones
        .as_deref()
        .filter(|z| !z.is_empty())
        .unwrap_or(&fallback);
    zones
        .iter()
        .enumerate()
        .map(|(i, r)| WallpaperSlot {
            id: format!("{id}#{i}"),
            area: RectD::new(
                (r.left - o.left) as f64,
                (r.top - o.top) as f64,
                r.width() as f64,
                r.height() as f64,
            ),
            index: i,
            count: zones.len(),
        })
        .collect()
}

fn density(s: &WallpaperScreen) -> f64 {
    if s.mm_width <= 0 || s.mm_height <= 0 {
        return s.dpi as f64 / 25.4;
    }
    let turned = (s.bounds.width() > s.bounds.height()) != (s.mm_width > s.mm_height);
    let mm = if turned { s.mm_height } else { s.mm_width };
    s.bounds.width() as f64 / mm as f64
}

#[allow(clippy::too_many_arguments)]
fn linear(
    rr: f64, rg: f64, rb: f64, gr: f64, gg: f64, gb: f64, br: f64, bg: f64, bb: f64, tr: f64, tg: f64, tb: f64,
) -> [[f64; 5]; 5] {
    [
        [rr, rg, rb, 0.0, 0.0],
        [gr, gg, gb, 0.0, 0.0],
        [br, bg, bb, 0.0, 0.0],
        [0.0, 0.0, 0.0, 1.0, 0.0],
        [tr, tg, tb, 0.0, 1.0],
    ]
}

fn clean_paths(paths: &[String]) -> Vec<String> {
    let mut seen = HashSet::new();
    paths
        .iter()
        .filter(|p| !p.trim().is_empty() && seen.insert(p.to_lowercase()))
        .cloned()
        .collect()
}

fn clean_slideshow(s: &mut WallpaperSlideshow) {
    s.minutes = s.minutes.clamp(1, WallpaperSlideshow::MAX_MINUTES);
    if WallpaperShow::time(&s.at).is_none() {
        s.at.clear();
    }
    s.min_width = s.min_width.clamp(0, 20000);
}

fn clean_framing(f: &mut WallpaperFraming) {
    f.zoom = f.zoom.clamp(100, 400);
    f.x = f.x.clamp(-100, 100);
    f.y = f.y.clamp(-100, 100);
    f.rotate = f.rotate.rem_euclid(360);
}

fn clean_adjust(a: &mut WallpaperAdjust) {
    a.brightness = a.brightness.clamp(-100, 100);
    a.contrast = a.contrast.clamp(-100, 100);
    a.saturation = a.saturation.clamp(-100, 100);
    a.tint_strength = a.tint_strength.clamp(0, 100);
    a.blur = a.blur.clamp(0, 100);
    a.darken = a.darken.clamp(0, 80);
    if !is_hex_color(&a.tint) {
        a.tint = WallpaperAdjust::default().tint;
    }
}

fn clean_colors(c: &mut WallpaperColors) {
    let def = WallpaperColors::default();
    if !is_hex_color(&c.from) {
        c.from = def.from;
    }
    if !is_hex_color(&c.to) {
        c.to = def.to;
    }
    c.angle = c.angle.rem_euclid(360);
}
