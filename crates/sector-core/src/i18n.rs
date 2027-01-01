use std::collections::HashMap;
use std::sync::RwLock;

pub const LANGUAGES: &[&str] = &["fr", "en", "de", "es", "pt", "it", "ru", "ar", "hi", "zh"];

struct LangState {
    code: String,
    current: HashMap<String, String>,
    english: HashMap<String, String>,
}

impl Default for LangState {
    fn default() -> Self {
        Self {
            code: "fr".to_string(),
            current: HashMap::new(),
            english: HashMap::new(),
        }
    }
}

static STATE: RwLock<Option<LangState>> = RwLock::new(None);

fn raw_json(lang: &str) -> Option<&'static str> {
    Some(match lang {
        "en" => include_str!("../../../src/Sector.Core/i18n/en.json"),
        "de" => include_str!("../../../src/Sector.Core/i18n/de.json"),
        "es" => include_str!("../../../src/Sector.Core/i18n/es.json"),
        "pt" => include_str!("../../../src/Sector.Core/i18n/pt.json"),
        "it" => include_str!("../../../src/Sector.Core/i18n/it.json"),
        "ru" => include_str!("../../../src/Sector.Core/i18n/ru.json"),
        "ar" => include_str!("../../../src/Sector.Core/i18n/ar.json"),
        "hi" => include_str!("../../../src/Sector.Core/i18n/hi.json"),
        "zh" => include_str!("../../../src/Sector.Core/i18n/zh.json"),
        _ => return None,
    })
}

pub fn load(language: &str) -> HashMap<String, String> {
    raw_json(language)
        .and_then(|s| serde_json::from_str::<HashMap<String, String>>(s).ok())
        .unwrap_or_default()
}

pub fn language() -> String {
    let guard = STATE.read().unwrap_or_else(|e| e.into_inner());
    guard
        .as_ref()
        .map(|s| s.code.clone())
        .unwrap_or_else(|| "fr".to_string())
}

pub fn right_to_left() -> bool {
    language() == "ar"
}

pub fn resolve(setting: Option<&str>, ui_language: &str) -> String {
    if let Some(s) = setting {
        let trimmed = s.trim().to_ascii_lowercase();
        if LANGUAGES.contains(&trimmed.as_str()) {
            return trimmed;
        }
    }
    let ui = ui_language.to_ascii_lowercase();
    if LANGUAGES.contains(&ui.as_str()) {
        ui
    } else {
        "en".to_string()
    }
}

pub fn use_lang(lang: &str) {
    let code = lang.to_ascii_lowercase();
    let english = if code == "fr" {
        HashMap::new()
    } else {
        load("en")
    };
    let current = if code == "fr" {
        HashMap::new()
    } else if code == "en" {
        english.clone()
    } else {
        load(&code)
    };
    let mut guard = STATE.write().unwrap_or_else(|e| e.into_inner());
    *guard = Some(LangState {
        code,
        current,
        english,
    });
}

pub fn init(setting: Option<&str>, ui_language: &str) {
    use_lang(&resolve(setting, ui_language));
}

/// Traduit une clé française (`fr` → `lang` → `en` → `fr`).
pub fn t(fr: &str) -> String {
    let guard = STATE.read().unwrap_or_else(|e| e.into_inner());
    match guard.as_ref() {
        None => fr.to_string(),
        Some(s) if s.code == "fr" => fr.to_string(),
        Some(s) => s
            .current
            .get(fr)
            .or_else(|| s.english.get(fr))
            .cloned()
            .unwrap_or_else(|| fr.to_string()),
    }
}

/// Traduit puis remplace `{0}`, `{1}`, ...
pub fn f(fr_format: &str, args: &[&dyn std::fmt::Display]) -> String {
    let mut out = t(fr_format);
    for (i, arg) in args.iter().enumerate() {
        let needle = format!("{{{i}}}");
        out = out.replace(&needle, &arg.to_string());
    }
    out
}
