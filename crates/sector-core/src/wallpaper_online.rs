use crate::i18n;
use crate::wallpaper::{WallpaperSource, WallpaperSurface};
use chrono::{DateTime, NaiveDate, NaiveTime, Utc};
use std::fmt;
use std::io::Read;
use std::time::Duration;

#[derive(Debug, Clone)]
pub struct WallpaperOnlineError {
    pub message: String,
    pub answered: bool,
}

impl WallpaperOnlineError {
    pub fn new(message: impl Into<String>, answered: bool) -> Self {
        Self {
            message: message.into(),
            answered,
        }
    }
}

impl fmt::Display for WallpaperOnlineError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.message)
    }
}

impl std::error::Error for WallpaperOnlineError {}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct OnlineImage {
    pub data: Vec<u8>,
    pub extension: &'static str,
    pub title: String,
    pub credit: String,
}

pub struct WallpaperOnline;

impl WallpaperOnline {
    pub const NASA: &'static str = "nasa";
    pub const NASA_LIST: &'static str =
        "https://science.nasa.gov/wp-json/wp/v2/apod-basic?per_page=7&_fields=title,media_type,copyright,hdurl";
    pub const MAX_IMAGE: usize = 50 << 20;

    pub fn is_online(s: &WallpaperSurface) -> bool {
        matches!(s.source, WallpaperSource::Web | WallpaperSource::Nasa)
    }

    pub fn key_of(s: &WallpaperSurface) -> Option<String> {
        match s.source {
            WallpaperSource::Nasa => Some(Self::NASA.to_string()),
            WallpaperSource::Web => Self::address(&s.address),
            _ => None,
        }
    }

    /// Adresse HTTPS sans identifiants ni mot de passe ; None si invalide.
    pub fn address(text: &str) -> Option<String> {
        let trimmed = text.trim();
        if trimmed.is_empty() || trimmed.len() > 2000 {
            return None;
        }
        let rest = trimmed
            .strip_prefix("https://")
            .or_else(|| {
                (trimmed.len() >= 8 && trimmed[..8].eq_ignore_ascii_case("https://"))
                    .then_some(&trimmed[8..])
            })?;
        let authority = rest.split(['/', '?', '#']).next()?;
        if authority.is_empty() || authority.contains('@') {
            return None;
        }
        let host = authority.split(':').next()?;
        if host.is_empty() || host.chars().any(char::is_whitespace) {
            return None;
        }
        Some(trimmed.to_string())
    }

    pub fn host_of(address: &str) -> &str {
        let rest = address
            .get(8..)
            .unwrap_or(address);
        let authority = rest.split(['/', '?', '#']).next().unwrap_or("");
        authority.split(':').next().unwrap_or("")
    }

    pub fn day(now: DateTime<Utc>) -> NaiveDate {
        (now - chrono::Duration::hours(6)).date_naive()
    }

    pub fn next_day(now: DateTime<Utc>) -> DateTime<Utc> {
        let next = Self::day(now) + chrono::Duration::days(1);
        next.and_time(NaiveTime::from_hms_opt(6, 0, 0).expect("valid time"))
            .and_utc()
    }

    pub fn get(key: &str) -> Result<OnlineImage, WallpaperOnlineError> {
        let agent: ureq::Agent = ureq::Agent::config_builder()
            .timeout_global(Some(Duration::from_secs(120)))
            .max_redirects(5)
            .http_status_as_error(true)
            .https_only(true)
            .build()
            .into();
        if key != Self::NASA {
            let bytes = read_bytes(&agent, key, Self::MAX_IMAGE)?;
            let host = Self::host_of(key).to_string();
            return Self::image(bytes, host, String::new());
        }
        let list_bytes = read_bytes(&agent, Self::NASA_LIST, 2 << 20)?;
        let (addr, title, credit) = Self::latest(&list_bytes)?;
        let bytes = read_bytes(&agent, &addr, Self::MAX_IMAGE)?;
        Self::image(bytes, title, credit)
    }

    pub fn latest(json: &[u8]) -> Result<(String, String, String), WallpaperOnlineError> {
        let parsed: Result<serde_json::Value, _> = serde_json::from_slice(json);
        if let Ok(serde_json::Value::Array(items)) = parsed {
            for item in items {
                let media_type = item.get("media_type").and_then(|v| v.as_str()).unwrap_or("");
                let hdurl = item.get("hdurl").and_then(|v| v.as_str()).unwrap_or("");
                if media_type == "image"
                    && let Some(addr) = Self::address(hdurl)
                    && Self::host_of(&addr).ends_with(".nasa.gov")
                {
                    let title = Self::plain(item.get("title").and_then(|v| v.as_str()).unwrap_or(""));
                    let credit = Self::plain(item.get("copyright").and_then(|v| v.as_str()).unwrap_or(""));
                    return Ok((addr, title, credit));
                }
            }
        }
        Err(WallpaperOnlineError::new(
            i18n::t("La réponse de la NASA ne contient pas d'image. Prochain essai demain."),
            true,
        ))
    }

    pub fn image(data: Vec<u8>, title: String, credit: String) -> Result<OnlineImage, WallpaperOnlineError> {
        let ext = Self::extension(&data).ok_or_else(|| {
            WallpaperOnlineError::new(
                i18n::t("Cette adresse ne donne pas une image JPEG, PNG ou WebP."),
                true,
            )
        })?;
        Ok(OnlineImage {
            data,
            extension: ext,
            title,
            credit,
        })
    }

    pub fn extension(data: &[u8]) -> Option<&'static str> {
        if data.starts_with(&[0xFF, 0xD8, 0xFF]) {
            Some(".jpg")
        } else if data.starts_with(&[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) {
            Some(".png")
        } else if data.len() > 12 && data.starts_with(b"RIFF") && data[8..].starts_with(b"WEBP") {
            Some(".webp")
        } else {
            None
        }
    }

    pub fn plain(html: &str) -> String {
        let no_tags = strip_tags(html);
        let decoded = decode_html_entities(&no_tags);
        let mut out = String::with_capacity(decoded.len());
        let mut last_space = true;
        for c in decoded.chars() {
            if c.is_whitespace() || is_control_or_format(c) {
                if !last_space {
                    out.push(' ');
                    last_space = true;
                }
            } else {
                out.push(c);
                last_space = false;
            }
        }
        let trimmed = out.trim();
        if trimmed.chars().count() > 150 {
            let cut: String = trimmed.chars().take(150).collect();
            format!("{}…", cut.trim_end())
        } else {
            trimmed.to_string()
        }
    }
}

fn read_bytes(agent: &ureq::Agent, url: &str, max_bytes: usize) -> Result<Vec<u8>, WallpaperOnlineError> {
    let host = WallpaperOnline::host_of(url);
    let resp = agent
        .get(url)
        .header("User-Agent", "Sector")
        .call()
        .map_err(|e| match e {
            ureq::Error::StatusCode(code) => WallpaperOnlineError::new(
                i18n::f(
                    "{0} a refusé la demande (HTTP {1}). Prochain essai demain.",
                    &[&host, &code],
                ),
                true,
            ),
            other => WallpaperOnlineError::new(
                i18n::f(
                    "{0} n'a pas répondu ({1}). Nouvel essai dans une demi-heure.",
                    &[&host, &other],
                ),
                false,
            ),
        })?;
    let mut buf = Vec::new();
    resp.into_body()
        .into_reader()
        .take((max_bytes + 1) as u64)
        .read_to_end(&mut buf)
        .map_err(|e| {
            WallpaperOnlineError::new(
                i18n::f(
                    "{0} n'a pas répondu ({1}). Nouvel essai dans une demi-heure.",
                    &[&host, &e],
                ),
                false,
            )
        })?;
    if buf.len() > max_bytes {
        return Err(WallpaperOnlineError::new(i18n::t("Cette image dépasse 50 Mo."), true));
    }
    Ok(buf)
}

fn is_control_or_format(c: char) -> bool {
    c.is_control()
        || matches!(
            c,
            '\u{00AD}'
                | '\u{061C}'
                | '\u{200B}'..='\u{200F}'
                | '\u{202A}'..='\u{202E}'
                | '\u{2060}'..='\u{2069}'
                | '\u{FEFF}'
        )
}

fn strip_tags(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    let mut in_tag = false;
    for c in input.chars() {
        match c {
            '<' => in_tag = true,
            '>' if in_tag => in_tag = false,
            _ if !in_tag => out.push(c),
            _ => {}
        }
    }
    out
}

fn decode_html_entities(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    let mut rest = input;
    while let Some(amp) = rest.find('&') {
        out.push_str(&rest[..amp]);
        let after = &rest[amp + 1..];
        if let Some(semi) = after.find(';')
            && semi <= 10
        {
            let ent = &after[..semi];
            let decoded = match ent {
                "amp" => Some('&'),
                "lt" => Some('<'),
                "gt" => Some('>'),
                "quot" => Some('"'),
                "apos" | "#39" => Some('\''),
                "nbsp" => Some(' '),
                s if s.starts_with("#x") || s.starts_with("#X") => {
                    u32::from_str_radix(&s[2..], 16).ok().and_then(char::from_u32)
                }
                s if s.starts_with('#') => s[1..].parse::<u32>().ok().and_then(char::from_u32),
                _ => None,
            };
            if let Some(ch) = decoded {
                out.push(ch);
                rest = &after[semi + 1..];
                continue;
            }
        }
        out.push('&');
        rest = after;
    }
    out.push_str(rest);
    out
}
