use crate::geometry::RectI;
use crate::hotkeys::{DefaultHotkeys, Hotkey, HotkeyAction};
use crate::i18n;
use crate::layouts::{LayoutDefinition, LayoutTemplates};
use crate::wallpaper::{WallpaperConfig, WallpaperLogic};
use chrono::NaiveDate;
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value};
use std::collections::{BTreeMap, HashSet};
use std::fs;
use std::path::Path;

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
pub enum MaximizeMode {
    #[default]
    Button,
    Native,
    Off,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Serialize, Deserialize)]
pub enum RuleAction {
    #[default]
    Zone,
    Ignore,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WindowRule {
    pub process: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub class_name: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub title_contains: Option<String>,
    pub action: RuleAction,
    pub monitor: i32,
    pub zones: Vec<i32>,
    pub maximize: bool,
}

impl Default for WindowRule {
    fn default() -> Self {
        Self {
            process: String::new(),
            class_name: None,
            title_contains: None,
            action: RuleAction::Zone,
            monitor: 1,
            zones: vec![1],
            maximize: false,
        }
    }
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct SnapshotEntry {
    pub process: String,
    pub class_name: String,
    pub title: String,
    pub monitor_id: String,
    pub zones: Vec<usize>,
    pub maximized: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub rect: Option<RectI>,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Snapshot {
    pub name: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hotkey: Option<String>,
    pub entries: Vec<SnapshotEntry>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct AppConfig {
    pub version: i32,
    pub gap: i32,
    pub default_layout_id: String,
    pub language: String,
    pub maximize_mode: MaximizeMode,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub maximize_in_zone: Option<bool>,
    pub caption_button_hidden_for: Vec<String>,
    pub fullscreen_in_zone: bool,
    pub resnap_on_display_change: bool,
    pub start_minimized: bool,
    pub check_updates: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub update_checked: Option<NaiveDate>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub update_found: Option<String>,
    pub drag_modifier: String,
    pub hotkeys: BTreeMap<HotkeyAction, String>,
    pub monitor_sets: BTreeMap<String, BTreeMap<String, String>>,
    pub custom_layouts: Vec<LayoutDefinition>,
    pub ignored_processes: Vec<String>,
    pub rules: Vec<WindowRule>,
    pub snapshots: Vec<Snapshot>,
    pub wallpaper: WallpaperConfig,
}

impl Default for AppConfig {
    fn default() -> Self {
        Self {
            version: Self::CURRENT_VERSION,
            gap: 8,
            default_layout_id: "grid2x2".to_string(),
            language: "auto".to_string(),
            maximize_mode: MaximizeMode::Button,
            maximize_in_zone: None,
            caption_button_hidden_for: Vec::new(),
            fullscreen_in_zone: true,
            resnap_on_display_change: true,
            start_minimized: true,
            check_updates: false,
            update_checked: None,
            update_found: None,
            drag_modifier: "Shift".to_string(),
            hotkeys: DefaultHotkeys::create(),
            monitor_sets: BTreeMap::new(),
            custom_layouts: Vec::new(),
            ignored_processes: Vec::new(),
            rules: Vec::new(),
            snapshots: Vec::new(),
            wallpaper: WallpaperConfig::default(),
        }
    }
}

impl AppConfig {
    pub const CURRENT_VERSION: i32 = 2;

    pub fn find_layout(&self, id: &str) -> Option<LayoutDefinition> {
        self.custom_layouts
            .iter()
            .find(|l| l.id == id)
            .cloned()
            .or_else(|| LayoutTemplates::find(id))
    }

    pub fn all_layouts(&self) -> Vec<LayoutDefinition> {
        let mut all = LayoutTemplates::all();
        all.extend(self.custom_layouts.iter().cloned());
        all
    }

    pub fn layout_id_for(&self, set_key: &str, monitor_id: &str) -> String {
        if let Some(id) = self.monitor_sets.get(set_key).and_then(|m| m.get(monitor_id))
            && self.find_layout(id).is_some()
        {
            return id.clone();
        }
        if self.find_layout(&self.default_layout_id).is_some() {
            self.default_layout_id.clone()
        } else {
            LayoutDefinition::FULL_ID.to_string()
        }
    }

    pub fn set_layout(&mut self, set_key: &str, monitor_id: &str, layout_id: &str) {
        self.monitor_sets
            .entry(set_key.to_string())
            .or_default()
            .insert(monitor_id.to_string(), layout_id.to_string());
    }
}

#[derive(Debug, Clone)]
pub struct LoadResult {
    pub config: AppConfig,
    pub migrated: bool,
    pub warnings: Vec<String>,
    pub error: Option<String>,
}

pub struct ConfigStore;

impl ConfigStore {
    /// Retire les commentaires `//`, `/* */` et les virgules finales (hors chaînes JSON).
    pub fn strip_jsonc(input: &str) -> String {
        let bytes = input.as_bytes();
        let mut out = String::with_capacity(input.len());
        let mut i = 0;
        let mut in_str = false;
        let mut esc = false;
        while i < bytes.len() {
            let b = bytes[i];
            if in_str {
                out.push(input[i..].chars().next().unwrap_or(' '));
                let step = input[i..].chars().next().map_or(1, char::len_utf8);
                if esc {
                    esc = false;
                } else if b == b'\\' {
                    esc = true;
                } else if b == b'"' {
                    in_str = false;
                }
                i += step;
                continue;
            }
            if b == b'"' {
                in_str = true;
                out.push('"');
                i += 1;
            } else if b == b'/' && i + 1 < bytes.len() && bytes[i + 1] == b'/' {
                i += 2;
                while i < bytes.len() && bytes[i] != b'\n' {
                    i += 1;
                }
            } else if b == b'/' && i + 1 < bytes.len() && bytes[i + 1] == b'*' {
                i += 2;
                while i + 1 < bytes.len() && !(bytes[i] == b'*' && bytes[i + 1] == b'/') {
                    i += 1;
                }
                i = (i + 2).min(bytes.len());
            } else {
                let ch = input[i..].chars().next().unwrap_or(' ');
                out.push(ch);
                i += ch.len_utf8();
            }
        }
        // Virgules finales avant '}' ou ']'
        let clean_bytes = out.as_bytes();
        let mut res = String::with_capacity(out.len());
        let mut j = 0;
        in_str = false;
        esc = false;
        while j < clean_bytes.len() {
            let b = clean_bytes[j];
            let ch = out[j..].chars().next().unwrap_or(' ');
            if in_str {
                res.push(ch);
                if esc {
                    esc = false;
                } else if b == b'\\' {
                    esc = true;
                } else if b == b'"' {
                    in_str = false;
                }
                j += ch.len_utf8();
                continue;
            }
            if b == b'"' {
                in_str = true;
                res.push(ch);
                j += 1;
                continue;
            }
            if b == b',' {
                let mut k = j + 1;
                while k < clean_bytes.len() && clean_bytes[k].is_ascii_whitespace() {
                    k += 1;
                }
                if k < clean_bytes.len() && (clean_bytes[k] == b'}' || clean_bytes[k] == b']') {
                    j += 1;
                    continue;
                }
            }
            res.push(ch);
            j += ch.len_utf8();
        }
        res
    }

    pub fn parse(json: Option<&str>) -> LoadResult {
        let mut warnings = Vec::new();
        let Some(raw) = json else {
            return LoadResult {
                config: AppConfig::default(),
                migrated: true,
                warnings,
                error: None,
            };
        };
        let stripped = Self::strip_jsonc(raw);
        let stripped = stripped.strip_prefix('\u{FEFF}').unwrap_or(&stripped);
        let root_val: Value = match serde_json::from_str(stripped) {
            Ok(v) => v,
            Err(e) => {
                let msg = e.to_string();
                warnings.push(i18n::f(
                    "Configuration illisible, valeurs par défaut utilisées : {0}",
                    &[&msg],
                ));
                return LoadResult {
                    config: AppConfig::default(),
                    migrated: true,
                    warnings,
                    error: Some(msg),
                };
            }
        };
        let Some(mut root) = root_val.as_object().cloned() else {
            let msg = "la racine doit être un objet".to_string();
            warnings.push(i18n::f(
                "Configuration illisible, valeurs par défaut utilisées : {0}",
                &[&msg],
            ));
            return LoadResult {
                config: AppConfig::default(),
                migrated: true,
                warnings,
                error: Some(msg),
            };
        };

        let version = match root.get("version") {
            None => 0,
            Some(Value::Number(n)) => n.as_i64().unwrap_or(AppConfig::CURRENT_VERSION as i64) as i32,
            _ => AppConfig::CURRENT_VERSION,
        };

        // Nettoie les null dans les listes et maps avant la désérialisation stricte.
        drop_nulls(&mut root, &mut warnings);

        let mut cfg = read_tolerant(root, &mut warnings);
        let migrated = migrate(&mut cfg, version, &mut warnings);
        normalize(&mut cfg, &mut warnings);
        LoadResult {
            config: cfg,
            migrated,
            warnings,
            error: None,
        }
    }

    pub fn serialize(cfg: &AppConfig) -> String {
        serde_json::to_string_pretty(cfg).unwrap_or_default()
    }

    pub fn load(path: &Path) -> LoadResult {
        if !path.exists() {
            return Self::parse(None);
        }
        let text = match fs::read_to_string(path) {
            Ok(t) => t,
            Err(e) => {
                let msg = e.to_string();
                return LoadResult {
                    config: AppConfig::default(),
                    migrated: true,
                    warnings: vec![i18n::f(
                        "Configuration illisible, valeurs par défaut utilisées : {0}",
                        &[&msg],
                    )],
                    error: Some(msg),
                };
            }
        };
        let mut r = Self::parse(Some(&text));
        if r.warnings.is_empty() {
            return r;
        }
        let bak = Path::new(&format!("{}.bak", path.display())).to_path_buf();
        if r.error.is_some()
            && bak.exists()
            && let Ok(bak_text) = fs::read_to_string(&bak)
        {
            let b = Self::parse(Some(&bak_text));
            if b.error.is_none() {
                let mut warnings = vec![i18n::f(
                    "Configuration illisible, copie de secours utilisée : {0}",
                    &[&r.error.as_deref().unwrap_or("")],
                )];
                warnings.extend(b.warnings);
                r = LoadResult {
                    config: b.config,
                    migrated: true,
                    warnings,
                    error: r.error,
                };
            }
        }
        if let Ok(meta) = fs::metadata(path)
            && let Ok(modified) = meta.modified()
        {
            let dt: chrono::DateTime<chrono::Local> = modified.into();
            let kept = format!("{}.{}.bak", path.display(), dt.format("%Y%m%d-%H%M%S"));
            if fs::copy(path, &kept).is_ok() {
                let name = Path::new(&kept)
                    .file_name()
                    .and_then(|n| n.to_str())
                    .unwrap_or(&kept);
                r.warnings.insert(
                    0,
                    i18n::f("Fichier d'origine conservé : {0}", &[&name]),
                );
            }
        }
        r
    }

    pub fn peek_language(path: &Path) -> Option<String> {
        let text = fs::read_to_string(path).ok()?;
        let stripped = Self::strip_jsonc(&text);
        let val: Value = serde_json::from_str(stripped.strip_prefix('\u{FEFF}').unwrap_or(&stripped)).ok()?;
        val.get("language")?.as_str().map(ToString::to_string)
    }

    pub fn migrate_legacy_config(config_path: &Path, legacy_config_path: &Path) -> bool {
        if config_path.exists() || !legacy_config_path.exists() {
            return false;
        }
        let Some(target_dir) = config_path.parent() else {
            return false;
        };
        let Some(source_dir) = legacy_config_path.parent() else {
            return false;
        };
        if fs::create_dir_all(target_dir).is_err() {
            return false;
        }
        if fs::copy(legacy_config_path, config_path).is_err() {
            return false;
        }
        for extra in ["ui-state.json", "wallpaper-state.json"] {
            let src = source_dir.join(extra);
            let dst = target_dir.join(extra);
            if src.exists() && !dst.exists() {
                let _ = fs::copy(&src, &dst);
            }
        }
        true
    }

    pub fn save(path: &Path, cfg: &AppConfig) -> std::io::Result<()> {
        if let Some(dir) = path.parent() {
            fs::create_dir_all(dir)?;
        }
        let tmp = format!("{}.tmp", path.display());
        let bak = format!("{}.bak", path.display());
        fs::write(&tmp, Self::serialize(cfg))?;
        if path.exists() {
            fs::copy(path, &bak)?;
        }
        fs::rename(&tmp, path)?;
        Ok(())
    }
}

fn accepts_field(name: &str, value: Value) -> bool {
    let mut map = Map::new();
    map.insert(name.to_string(), value);
    serde_json::from_value::<AppConfig>(Value::Object(map)).is_ok()
}

fn drop_nulls(root: &mut Map<String, Value>, warnings: &mut Vec<String>) {
    for key in ["rules", "snapshots", "ignoredProcesses", "captionButtonHiddenFor"] {
        if let Some(Value::Array(arr)) = root.get_mut(key) {
            arr.retain(|v| !v.is_null());
        }
    }
    if let Some(Value::Array(snaps)) = root.get_mut("snapshots") {
        for s in snaps {
            if let Some(Value::Array(entries)) = s.get_mut("entries") {
                entries.retain(|v| !v.is_null());
            }
        }
    }
    if let Some(Value::Object(sets)) = root.get_mut("monitorSets") {
        sets.retain(|_, v| !v.is_null());
    }
    if let Some(Value::Object(hks)) = root.get_mut("hotkeys") {
        for (_, v) in hks.iter_mut() {
            if v.is_null() {
                *v = Value::String(String::new());
            }
        }
    }
    if let Some(Value::Array(layouts)) = root.get_mut("customLayouts") {
        let before = layouts.len();
        layouts.retain(|l| !l.is_null());
        let valid_before = layouts.len();
        layouts.retain(|l| {
            let Some(obj) = l.as_object() else { return false };
            obj.get("id").is_some_and(Value::is_string)
                && obj.get("name").is_some_and(Value::is_string)
                && obj
                    .get("zones")
                    .and_then(Value::as_array)
                    .is_some_and(|zs| zs.iter().all(|z| !z.is_null()))
        });
        let _ = before;
        if layouts.len() != valid_before {
            warnings.push(i18n::f(
                "Réglage non reconnu, ignoré : {0}",
                &[&"customLayouts"],
            ));
        }
    }
}

fn read_tolerant(mut root: Map<String, Value>, warnings: &mut Vec<String>) -> AppConfig {
    if let Ok(cfg) = serde_json::from_value::<AppConfig>(Value::Object(root.clone())) {
        return cfg;
    }
    let keys: Vec<String> = root.keys().cloned().collect();
    for name in keys {
        let Some(value) = root.get(&name).cloned() else {
            continue;
        };
        if accepts_field(&name, value.clone()) {
            continue;
        }
        match value {
            Value::Object(mut map) => {
                let sub_keys: Vec<String> = map.keys().cloned().collect();
                for k in sub_keys {
                    if let Some(child) = map.get(&k).cloned() {
                        let mut probe = Map::new();
                        probe.insert(k.clone(), child);
                        if !accepts_field(&name, Value::Object(probe)) {
                            map.remove(&k);
                            warnings.push(i18n::f(
                                "Réglage non reconnu, ignoré : {0}",
                                &[&format!("{name}.{k}")],
                            ));
                        }
                    }
                }
                let updated = Value::Object(map);
                if accepts_field(&name, updated.clone()) {
                    root.insert(name, updated);
                } else {
                    root.remove(&name);
                    warnings.push(i18n::f("Réglage non reconnu, ignoré : {0}", &[&name]));
                }
            }
            Value::Array(mut list) => {
                let mut i = list.len();
                while i > 0 {
                    i -= 1;
                    if !accepts_field(&name, Value::Array(vec![list[i].clone()])) {
                        list.remove(i);
                        warnings.push(i18n::f(
                            "Réglage non reconnu, ignoré : {0}",
                            &[&format!("{name}[{i}]")],
                        ));
                    }
                }
                let updated = Value::Array(list);
                if accepts_field(&name, updated.clone()) {
                    root.insert(name, updated);
                } else {
                    root.remove(&name);
                    warnings.push(i18n::f("Réglage non reconnu, ignoré : {0}", &[&name]));
                }
            }
            _ => {
                root.remove(&name);
                warnings.push(i18n::f("Réglage non reconnu, ignoré : {0}", &[&name]));
            }
        }
    }
    serde_json::from_value(Value::Object(root)).unwrap_or_default()
}

fn migrate(cfg: &mut AppConfig, from_version: i32, warnings: &mut Vec<String>) -> bool {
    if from_version > AppConfig::CURRENT_VERSION {
        warnings.push(i18n::f(
            "Configuration de version {0} plus récente que l'application ({1}) ; champs inconnus ignorés.",
            &[&from_version, &AppConfig::CURRENT_VERSION],
        ));
        cfg.version = AppConfig::CURRENT_VERSION;
        return true;
    }
    if from_version < 2 {
        cfg.maximize_mode = if cfg.maximize_in_zone == Some(false) {
            MaximizeMode::Off
        } else {
            MaximizeMode::Button
        };
        cfg.maximize_in_zone = None;
        if let Some(mz) = cfg.hotkeys.get(&HotkeyAction::MaximizeInZone).cloned()
            && let Some(mzk) = Hotkey::parse(Some(&mz))
        {
            let taken_action = cfg
                .hotkeys
                .iter()
                .any(|(&k, v)| k != HotkeyAction::MaximizeInZone && Hotkey::parse(Some(v)) == Some(mzk));
            let taken_snap = cfg
                .snapshots
                .iter()
                .any(|s| Hotkey::parse(s.hotkey.as_deref()) == Some(mzk));
            if taken_action || taken_snap {
                cfg.hotkeys.insert(HotkeyAction::MaximizeInZone, String::new());
            }
        }
        cfg.version = 2;
        return true;
    }
    false
}

fn normalize(cfg: &mut AppConfig, warnings: &mut Vec<String>) {
    cfg.gap = cfg.gap.clamp(0, 100);
    let mut used: HashSet<Hotkey> = cfg
        .hotkeys
        .values()
        .filter_map(|v| Hotkey::parse(Some(v)))
        .chain(cfg.snapshots.iter().filter_map(|s| Hotkey::parse(s.hotkey.as_deref())))
        .collect();
    for (action, def) in DefaultHotkeys::create() {
        cfg.hotkeys.entry(action).or_insert_with(|| {
            if let Some(hk) = Hotkey::parse(Some(&def))
                && used.insert(hk)
            {
                def
            } else {
                String::new()
            }
        });
    }
    let actions: Vec<HotkeyAction> = cfg.hotkeys.keys().copied().collect();
    for action in actions {
        let text = cfg.hotkeys[&action].clone();
        if !text.is_empty() && Hotkey::parse(Some(&text)).is_none() {
            warnings.push(i18n::f(
                "Raccourci invalide pour {0} : « {1} » (désactivé).",
                &[&format!("{action:?}"), &text],
            ));
            cfg.hotkeys.insert(action, String::new());
        }
    }
    cfg.maximize_in_zone = None;
    WallpaperLogic::normalize(&mut cfg.wallpaper, warnings);
    if cfg.drag_modifier.trim().is_empty() {
        cfg.drag_modifier = "Shift".to_string();
    }
    cfg.custom_layouts.retain(|l| {
        let errors = l.validate();
        let reserved = LayoutTemplates::find(&l.id).is_some();
        if !errors.is_empty() || reserved {
            let reason = if !errors.is_empty() {
                errors.join(", ")
            } else {
                i18n::t("identifiant réservé")
            };
            warnings.push(i18n::f(
                "Disposition « {0} » ignorée : {1}.",
                &[&l.name, &reason],
            ));
            false
        } else {
            true
        }
    });
    cfg.rules.retain(|r| !r.process.trim().is_empty());
}
