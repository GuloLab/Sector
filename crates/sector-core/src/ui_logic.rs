use crate::config::{AppConfig, ConfigStore, RuleAction, Snapshot, SnapshotEntry, WindowRule};
use crate::geometry::RectI;
use crate::host::{Host, HostOs, ReservedShortcuts};
use crate::hotkeys::{DefaultHotkeys, Hotkey, HotkeyAction, KeyModifiers};
use crate::i18n;
use crate::layouts::{LayoutDefinition, NormRect};
use serde::{Deserialize, Serialize};
use std::collections::HashSet;
use unicode_normalization::UnicodeNormalization;

pub struct HotkeyLabels;

impl HotkeyLabels {
    pub fn for_action(a: HotkeyAction) -> String {
        if let Some(i) = a.zone_index() {
            return i18n::f("Envoyer dans la zone {0}", &[&(i + 1)]);
        }
        match a {
            HotkeyAction::ZoomWindow => i18n::t("Fenêtre active : écran entier ↔ sa zone"),
            HotkeyAction::ToggleZones => i18n::t("Écran entier ↔ zones (écran actif)"),
            HotkeyAction::MoveLeft => i18n::t("Envoyer dans la zone de gauche"),
            HotkeyAction::MoveUp => i18n::t("Envoyer dans la zone du haut"),
            HotkeyAction::MoveRight => i18n::t("Envoyer dans la zone de droite"),
            HotkeyAction::MoveDown => i18n::t("Envoyer dans la zone du bas"),
            HotkeyAction::SwapStart => i18n::t("Échanger avec une zone voisine (puis flèche)"),
            HotkeyAction::NextLayout => i18n::t("Disposition suivante"),
            HotkeyAction::PreviousLayout => i18n::t("Disposition précédente"),
            HotkeyAction::CycleStack => i18n::t("Fenêtre suivante de la zone"),
            HotkeyAction::ShowZones => i18n::t("Afficher les zones et leurs numéros"),
            HotkeyAction::MaximizeInZone => i18n::t("Fenêtre active : agrandir dans sa zone ↔ taille libre"),
            _ => format!("{a:?}"),
        }
    }

    pub const ESSENTIALS: &[HotkeyAction] = &[
        HotkeyAction::ShowZones,
        HotkeyAction::ZoomWindow,
        HotkeyAction::ToggleZones,
        HotkeyAction::NextLayout,
    ];

    pub fn groups() -> [String; 3] {
        [
            i18n::t("Fenêtre active"),
            i18n::t("Déplacer la fenêtre"),
            i18n::t("Zones et dispositions"),
        ]
    }

    pub fn group_of(a: HotkeyAction) -> String {
        let g = Self::groups();
        match a {
            HotkeyAction::ZoomWindow | HotkeyAction::MaximizeInZone | HotkeyAction::CycleStack => g[0].clone(),
            HotkeyAction::ToggleZones
            | HotkeyAction::ShowZones
            | HotkeyAction::NextLayout
            | HotkeyAction::PreviousLayout => g[2].clone(),
            _ => g[1].clone(),
        }
    }

    pub fn display(combo: &str, os: Option<HostOs>) -> String {
        combo
            .split('+')
            .map(|p| if p == "Win" { Host::win_key(os) } else { p })
            .collect::<Vec<_>>()
            .join("+")
    }

    pub fn key_caps(combo: &str, os: Option<HostOs>) -> Vec<String> {
        if combo.trim().is_empty() {
            return Vec::new();
        }
        let mut parts: Vec<&str> = combo
            .split('+')
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .collect();
        let mut result = Vec::new();
        if parts.len() > 3 && parts[..3].join("+").eq_ignore_ascii_case(DefaultHotkeys::MOD) {
            result.push("Mod".to_string());
            parts.drain(..3);
        }
        for p in parts {
            let label = match p {
                "Left" => "←".to_string(),
                "Right" => "→".to_string(),
                "Up" => "↑".to_string(),
                "Down" => "↓".to_string(),
                "Enter" => i18n::t("Entrée"),
                "Space" => i18n::t("Espace"),
                "PageDown" => "Pg↓".to_string(),
                "PageUp" => "Pg↑".to_string(),
                "Shift" => i18n::t("Maj"),
                "Escape" => i18n::t("Échap"),
                "Delete" => i18n::t("Suppr"),
                "Win" => Host::win_key(os).to_string(),
                other => other.to_string(),
            };
            result.push(label);
        }
        result
    }
}

pub struct Startup;

impl Startup {
    pub const ARGUMENT: &'static str = "--startup";

    pub fn opens_window(
        asked: bool,
        at_logon: bool,
        custom_config: bool,
        editor: bool,
        start_minimized: bool,
    ) -> bool {
        asked || (!editor && if at_logon { !start_minimized } else { !custom_config })
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SearchEntry {
    pub text: String,
    pub page: String,
    pub target: String,
}

impl SearchEntry {
    pub fn new(text: impl Into<String>, page: impl Into<String>) -> Self {
        let text = text.into();
        let target = text.clone();
        Self {
            text,
            page: page.into(),
            target,
        }
    }

    pub fn with_target(
        text: impl Into<String>,
        page: impl Into<String>,
        target: impl Into<String>,
    ) -> Self {
        Self {
            text: text.into(),
            page: page.into(),
            target: target.into(),
        }
    }
}

pub struct SettingsSearch;

impl SettingsSearch {
    pub fn find(query: &str, entries: &[SearchEntry]) -> Vec<SearchEntry> {
        let q = Self::fold(query);
        if q.is_empty() {
            return Vec::new();
        }
        let sp = format!(" {q}");
        let ap = format!("'{q}");
        let mut ranked: Vec<(u8, usize, SearchEntry)> = entries
            .iter()
            .filter_map(|e| {
                let f = Self::fold(&e.text);
                let rank = if f.starts_with(&q) {
                    0
                } else if f.contains(&sp) || f.contains(&ap) {
                    1
                } else if f.contains(&q) {
                    2
                } else {
                    return None;
                };
                Some((rank, e.text.chars().count(), e.clone()))
            })
            .collect();
        ranked.sort_by_key(|(rank, len, _)| (*rank, *len));
        ranked.into_iter().map(|(_, _, e)| e).collect()
    }

    pub fn fold(s: &str) -> String {
        let trimmed = s.trim().to_lowercase();
        let mut out = String::with_capacity(trimmed.len());
        for c in trimmed.nfd() {
            if !unicode_normalization::char::is_combining_mark(c) {
                out.push(if c == '’' { '\'' } else { c });
            }
        }
        out
    }
}

pub struct ColorContrast;

impl ColorContrast {
    pub fn ratio(r1: u8, g1: u8, b1: u8, r2: u8, g2: u8, b2: u8) -> f64 {
        let l1 = luminance(r1, g1, b1);
        let l2 = luminance(r2, g2, b2);
        (l1.max(l2) + 0.05) / (l1.min(l2) + 0.05)
    }
}

fn luminance(r: u8, g: u8, b: u8) -> f64 {
    0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b)
}

fn lin(c: u8) -> f64 {
    let s = c as f64 / 255.0;
    if s <= 0.03928 {
        s / 12.92
    } else {
        ((s + 0.055) / 1.055).powf(2.4)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CaptureState {
    Empty,
    Partial,
    Complete,
    Invalid,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct CaptureResult {
    pub state: CaptureState,
    pub hotkey: Option<Hotkey>,
    pub display: String,
    pub error: Option<String>,
}

pub struct HotkeyCapture;

impl HotkeyCapture {
    pub fn is_modifier_key(vk: i32) -> bool {
        matches!(vk, 0x10 | 0x11 | 0x12 | 0x5B | 0x5C | 0xA0..=0xA5)
    }

    pub fn modifiers_text(m: KeyModifiers) -> String {
        let mut parts = Vec::new();
        if m.contains(KeyModifiers::CONTROL) {
            parts.push("Ctrl");
        }
        if m.contains(KeyModifiers::ALT) {
            parts.push("Alt");
        }
        if m.contains(KeyModifiers::SHIFT) {
            parts.push("Shift");
        }
        if m.contains(KeyModifiers::WIN) {
            parts.push("Win");
        }
        parts.join("+")
    }

    pub fn from_keys(mods: KeyModifiers, vk: i32) -> CaptureResult {
        let prefix = Self::modifiers_text(mods);
        if Self::is_modifier_key(vk) {
            return if mods == KeyModifiers::NONE {
                CaptureResult {
                    state: CaptureState::Empty,
                    hotkey: None,
                    display: String::new(),
                    error: None,
                }
            } else {
                CaptureResult {
                    state: CaptureState::Partial,
                    hotkey: None,
                    display: format!("{prefix}+…"),
                    error: None,
                }
            };
        }
        if !Hotkey::is_supported_key(vk) {
            return CaptureResult {
                state: CaptureState::Invalid,
                hotkey: None,
                display: prefix,
                error: Some(i18n::t(
                    "Touche non prise en charge : utilisez une lettre, un chiffre, F1–F24, une flèche, Entrée, Espace, Tab, PgPréc/PgSuiv…",
                )),
            };
        }
        if (mods & !KeyModifiers::SHIFT) == KeyModifiers::NONE {
            return CaptureResult {
                state: CaptureState::Invalid,
                hotkey: None,
                display: if prefix.is_empty() {
                    String::new()
                } else {
                    format!("{prefix}+…")
                },
                error: Some(i18n::f(
                    "Ajoutez Ctrl, Alt ou {0} : une touche seule (ou avec Maj) empêcherait de taper du texte.",
                    &[&Host::win_key(None)],
                )),
            };
        }
        let hk = Hotkey::new(mods, vk);
        CaptureResult {
            state: CaptureState::Complete,
            hotkey: Some(hk),
            display: hk.to_string(),
            error: None,
        }
    }
}

pub struct HotkeyConflicts;

impl HotkeyConflicts {
    pub fn find(
        cfg: &AppConfig,
        hk: Hotkey,
        for_action: Option<HotkeyAction>,
        for_snapshot: Option<&str>,
        os: Option<HostOs>,
        for_wallpaper: Option<&str>,
    ) -> Vec<String> {
        let mut list = Vec::new();
        if ReservedShortcuts::contains(hk, os) {
            let msg = if os.unwrap_or_else(Host::current) == HostOs::Windows {
                i18n::f("« {0} » est un raccourci réservé par Windows.", &[&hk.label(os)])
            } else {
                i18n::f("« {0} » est un raccourci réservé par le système.", &[&hk.label(os)])
            };
            list.push(msg);
        }
        for (&action, text) in &cfg.hotkeys {
            if Some(action) != for_action && Hotkey::parse(Some(text)) == Some(hk) {
                list.push(i18n::f(
                    "« {0} » est déjà utilisé par « {1} ».",
                    &[&hk.label(os), &HotkeyLabels::for_action(action)],
                ));
            }
        }
        for s in &cfg.snapshots {
            if for_snapshot != Some(s.name.as_str())
                && Hotkey::parse(s.hotkey.as_deref()) == Some(hk)
            {
                list.push(i18n::f(
                    "« {0} » est déjà utilisé par l'espace de travail « {1} ».",
                    &[&hk.label(os), &s.name],
                ));
            }
        }
        if for_wallpaper != Some("") && Hotkey::parse(cfg.wallpaper.next_hotkey.as_deref()) == Some(hk) {
            list.push(i18n::f(
                "« {0} » est déjà utilisé par « {1} ».",
                &[&hk.label(os), &i18n::t("Image de fond suivante")],
            ));
        }
        for p in &cfg.wallpaper.profiles {
            if for_wallpaper != Some(p.name.as_str())
                && Hotkey::parse(p.hotkey.as_deref()) == Some(hk)
            {
                list.push(i18n::f(
                    "« {0} » est déjà utilisé par le fond d'écran « {1} ».",
                    &[&hk.label(os), &p.name],
                ));
            }
        }
        list
    }
}

pub struct RuleLogic;

impl RuleLogic {
    pub fn validate(r: &WindowRule) -> Vec<String> {
        let mut errors = Vec::new();
        if r.process.trim().is_empty() {
            errors.push(i18n::f(
                "Indiquez le nom de l'exécutable (ex. {0}).",
                &[&Self::example_process(None)],
            ));
        } else if r.process.contains(['\\', '/', ':']) {
            errors.push(i18n::t("Indiquez le nom de l'exécutable seul, sans chemin."));
        }
        if r.action == RuleAction::Zone {
            if r.monitor < 1 {
                errors.push(i18n::t("Numéro d'écran invalide."));
            }
            if r.zones.is_empty() {
                errors.push(i18n::t("Choisissez au moins une zone."));
            } else if r.zones.iter().any(|&z| z < 1) {
                errors.push(i18n::t("Numéro de zone invalide."));
            }
        }
        errors
    }

    pub fn example_process(os: Option<HostOs>) -> &'static str {
        if os.unwrap_or_else(Host::current) == HostOs::Windows {
            "outlook.exe"
        } else {
            "firefox"
        }
    }

    pub fn describe(r: &WindowRule) -> String {
        let mut who = r.process.clone();
        if let Some(c) = r.class_name.as_deref().filter(|c| !c.is_empty()) {
            who.push_str(&format!(" [{c}]"));
        }
        if let Some(t) = r.title_contains.as_deref().filter(|t| !t.is_empty()) {
            who.push_str(&format!(" « {t} »"));
        }
        if r.action == RuleAction::Ignore {
            return i18n::f("{0} : ignorée", &[&who]);
        }
        let zones = r
            .zones
            .iter()
            .map(ToString::to_string)
            .collect::<Vec<_>>()
            .join("+");
        if r.maximize {
            i18n::f("{0} → écran {1}, zone {2} (agrandie)", &[&who, &r.monitor, &zones])
        } else {
            i18n::f("{0} → écran {1}, zone {2}", &[&who, &r.monitor, &zones])
        }
    }

    pub fn action_text(r: &WindowRule) -> String {
        if r.action == RuleAction::Ignore {
            return i18n::t("Ne jamais gérer");
        }
        let zones = r
            .zones
            .iter()
            .map(ToString::to_string)
            .collect::<Vec<_>>()
            .join("+");
        if r.maximize {
            i18n::f("Écran {0}, zone {1}, agrandie", &[&r.monitor, &zones])
        } else {
            i18n::f("Écran {0}, zone {1}", &[&r.monitor, &zones])
        }
    }

    pub fn normalize_process(text: &str, os: Option<HostOs>) -> String {
        let t = text.trim();
        if t.is_empty() || os.unwrap_or_else(Host::current) != HostOs::Windows {
            return t.to_string();
        }
        if t.len() >= 4 && t[t.len() - 4..].eq_ignore_ascii_case(".exe") {
            t.to_string()
        } else {
            format!("{t}.exe")
        }
    }
}

pub struct LayoutOps;

impl LayoutOps {
    pub fn is_custom(cfg: &AppConfig, id: &str) -> bool {
        cfg.custom_layouts.iter().any(|l| l.id == id)
    }

    pub fn new_id(cfg: &AppConfig) -> String {
        loop {
            let short: String = uuid::Uuid::new_v4().simple().to_string().chars().take(8).collect();
            let id = format!("custom-{short}");
            if cfg.find_layout(&id).is_none() {
                return id;
            }
        }
    }

    pub fn unique_name(wanted: &str, existing: &[String]) -> String {
        let set: HashSet<String> = existing.iter().map(|s| s.to_lowercase()).collect();
        let name = if wanted.trim().is_empty() {
            i18n::t("Ma disposition")
        } else {
            wanted.trim().to_string()
        };
        if !set.contains(&name.to_lowercase()) {
            return name;
        }
        for i in 2.. {
            let cand = format!("{name} ({i})");
            if !set.contains(&cand.to_lowercase()) {
                return cand;
            }
        }
        unreachable!()
    }

    pub fn duplicate(cfg: &mut AppConfig, id: &str) -> Option<LayoutDefinition> {
        let src = cfg.find_layout(id)?;
        let existing: Vec<String> = cfg.all_layouts().into_iter().map(|l| l.name).collect();
        let copy = LayoutDefinition::new(
            Self::new_id(cfg),
            Self::unique_name(&i18n::f("Copie de {0}", &[&src.name]), &existing),
            src.zones,
        );
        cfg.custom_layouts.push(copy.clone());
        Some(copy)
    }

    pub fn rename(cfg: &mut AppConfig, id: &str, name: &str) -> bool {
        let trimmed = name.trim();
        if trimmed.is_empty() {
            return false;
        }
        if let Some(l) = cfg.custom_layouts.iter_mut().find(|l| l.id == id) {
            l.name = trimmed.to_string();
            true
        } else {
            false
        }
    }

    pub fn remove(cfg: &mut AppConfig, id: &str) -> usize {
        let before = cfg.custom_layouts.len();
        cfg.custom_layouts.retain(|l| l.id != id);
        if cfg.custom_layouts.len() == before {
            return 0;
        }
        if cfg.default_layout_id == id {
            cfg.default_layout_id = AppConfig::default().default_layout_id;
        }
        let mut touched = 0;
        for set in cfg.monitor_sets.values_mut() {
            let to_remove: Vec<String> = set
                .iter()
                .filter(|&(_, v)| v == id)
                .map(|(k, _)| k.clone())
                .collect();
            touched += to_remove.len();
            for k in to_remove {
                set.remove(&k);
            }
        }
        touched
    }

    pub fn save_layout(cfg: &mut AppConfig, id: Option<&str>, name: &str, zones: Vec<NormRect>) -> (Vec<String>, String) {
        let id = id.map(ToString::to_string).unwrap_or_else(|| Self::new_id(cfg));
        let layout = LayoutDefinition::new(id.clone(), name, zones);
        let errors = layout.validate();
        if !errors.is_empty() {
            return (errors, id);
        }
        if let Some(pos) = cfg.custom_layouts.iter().position(|l| l.id == id) {
            cfg.custom_layouts[pos] = layout;
        } else {
            cfg.custom_layouts.push(layout);
        }
        (errors, id)
    }
}

pub struct SnapshotOps;

impl SnapshotOps {
    pub fn name_taken(cfg: &AppConfig, name: &str, except: Option<&str>) -> bool {
        let t = name.trim();
        cfg.snapshots
            .iter()
            .any(|s| except != Some(s.name.as_str()) && s.name.eq_ignore_ascii_case(t))
    }

    pub fn add_or_replace(cfg: &mut AppConfig, mut snap: Snapshot) {
        if let Some(pos) = cfg
            .snapshots
            .iter()
            .position(|s| s.name.eq_ignore_ascii_case(&snap.name))
        {
            if snap.hotkey.is_none() {
                snap.hotkey = cfg.snapshots[pos].hotkey.clone();
            }
            cfg.snapshots[pos] = snap;
        } else {
            cfg.snapshots.push(snap);
        }
    }

    pub fn placement(e: &SnapshotEntry) -> String {
        if !e.zones.is_empty() {
            let zones = e
                .zones
                .iter()
                .map(|z| (z + 1).to_string())
                .collect::<Vec<_>>()
                .join("+");
            format!("zone {zones}{}", if e.maximized { ", agrandie" } else { "" })
        } else if e.maximized {
            "agrandie".to_string()
        } else if let Some(r) = e.rect {
            format!("libre {}×{} en {},{}", r.width(), r.height(), r.left, r.top)
        } else {
            "libre".to_string()
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct PreviewTransform {
    pub scale: f64,
    pub offset_x: f64,
    pub offset_y: f64,
}

impl PreviewTransform {
    pub fn apply(&self, r: RectI) -> RectI {
        RectI::new(
            (self.offset_x + r.left as f64 * self.scale).round() as i32,
            (self.offset_y + r.top as f64 * self.scale).round() as i32,
            (self.offset_x + r.right as f64 * self.scale).round() as i32,
            (self.offset_y + r.bottom as f64 * self.scale).round() as i32,
        )
    }

    pub fn unapply(&self, x: f64, y: f64) -> (f64, f64) {
        ((x - self.offset_x) / self.scale, (y - self.offset_y) / self.scale)
    }

    pub fn fit(rects: &[RectI], width: i32, height: i32, padding: i32) -> Self {
        if rects.is_empty() {
            return Self {
                scale: 1.0,
                offset_x: padding as f64,
                offset_y: padding as f64,
            };
        }
        let min_x = rects.iter().map(|r| r.left).min().unwrap_or(0);
        let min_y = rects.iter().map(|r| r.top).min().unwrap_or(0);
        let max_x = rects.iter().map(|r| r.right).max().unwrap_or(1);
        let max_y = rects.iter().map(|r| r.bottom).max().unwrap_or(1);
        let cw = (max_x - min_x).max(1) as f64;
        let ch = (max_y - min_y).max(1) as f64;
        let aw = (width - 2 * padding).max(1) as f64;
        let ah = (height - 2 * padding).max(1) as f64;
        let s = (aw / cw).min(ah / ch);
        Self {
            scale: s,
            offset_x: padding as f64 + (aw - cw * s) / 2.0 - min_x as f64 * s,
            offset_y: padding as f64 + (ah - ch * s) / 2.0 - min_y as f64 * s,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct UiState {
    pub x: i32,
    pub y: i32,
    pub width: i32,
    pub height: i32,
    pub maximized: bool,
    pub page: String,
}

impl Default for UiState {
    fn default() -> Self {
        Self {
            x: 0,
            y: 0,
            width: 0,
            height: 0,
            maximized: false,
            page: "home".to_string(),
        }
    }
}

impl UiState {
    pub fn parse(json: Option<&str>) -> Self {
        let Some(raw) = json.filter(|s| !s.trim().is_empty()) else {
            return Self::default();
        };
        let stripped = ConfigStore::strip_jsonc(raw);
        serde_json::from_str(&stripped).unwrap_or_default()
    }

    pub fn serialize(&self) -> String {
        serde_json::to_string_pretty(self).unwrap_or_default()
    }

    pub fn restorable_bounds(&self, work_areas: &[RectI], min_width: i32, min_height: i32) -> Option<RectI> {
        if self.width < min_width || self.height < min_height {
            return None;
        }
        let r = RectI::from_xywh(self.x, self.y, self.width, self.height);
        for &wa in work_areas {
            let iw = r.right.min(wa.right) - r.left.max(wa.left);
            let ih = r.bottom.min(wa.bottom) - r.top.max(wa.top);
            if iw >= 120 && ih >= 80 {
                return Some(r);
            }
        }
        None
    }
}
