use crate::config::AppConfig;
use crate::i18n;
use chrono::NaiveDate;
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::fmt;
use std::fs::{self, File, OpenOptions};
use std::io::{self, Cursor, Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::time::Duration;

#[derive(Debug, Clone)]
pub struct UpdateError(pub String);

impl fmt::Display for UpdateError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.0)
    }
}

impl std::error::Error for UpdateError {}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Package {
    pub address: String,
    pub size: usize,
    pub sha256: String,
}

pub struct Updates;

impl Updates {
    pub const PAGE: &'static str = "https://github.com/GuloLab/Sector/releases";
    pub const API: &'static str = "https://api.github.com/repos/GuloLab/Sector/releases";
    const MAX_ANSWER: usize = 1 << 20;
    const MAX_PACKAGE: usize = 200 << 20;

    pub fn page_of(version: Option<&str>) -> String {
        match version.filter(|v| Self::is_version(v)) {
            Some(v) => format!("{}/tag/v{v}", Self::PAGE),
            None => format!("{}/latest", Self::PAGE),
        }
    }

    pub fn is_version(text: &str) -> bool {
        let mut parts = text.split('.');
        let Some(a) = parts.next() else { return false };
        let Some(b) = parts.next() else { return false };
        let Some(c) = parts.next() else { return false };
        parts.next().is_none()
            && [a, b, c]
                .iter()
                .all(|p| !p.is_empty() && p.len() <= 4 && p.bytes().all(|x| x.is_ascii_digit()))
    }

    pub fn is_newer(version: Option<&str>, current: &str) -> bool {
        let Some(v) = version else { return false };
        if !Self::is_version(v) || !Self::is_version(current) {
            return false;
        }
        parse_triple(v) > parse_triple(current)
    }

    pub fn newer_json(json: &str, current: &str) -> Result<Option<String>, UpdateError> {
        let val: Value = serde_json::from_str(json).map_err(|e| {
            UpdateError(i18n::f(
                "GitHub n'a pas répondu ({0}). Vérifiez la connexion, ou réessayez plus tard.",
                &[&e],
            ))
        })?;
        let tag = val.get("tag_name").and_then(Value::as_str).unwrap_or("");
        if is_published(&val)
            && let Some(ver) = tag.strip_prefix('v')
            && Self::is_newer(Some(ver), current)
        {
            Ok(Some(ver.to_string()))
        } else {
            Ok(None)
        }
    }

    pub fn package_of(json: &str, version: &str) -> Result<Option<Package>, UpdateError> {
        let val: Value = serde_json::from_str(json).map_err(|e| {
            UpdateError(i18n::f(
                "GitHub n'a pas répondu ({0}). Vérifiez la connexion, ou réessayez plus tard.",
                &[&e],
            ))
        })?;
        let tag = format!("v{version}");
        let file = format!("Sector-{version}-win-x64-portable.zip");
        if !Self::is_version(version)
            || val.get("tag_name").and_then(Value::as_str) != Some(tag.as_str())
            || !is_published(&val)
        {
            return Ok(None);
        }
        if let Some(assets) = val.get("assets").and_then(Value::as_array) {
            for asset in assets {
                if asset.get("name").and_then(Value::as_str) != Some(file.as_str()) {
                    continue;
                }
                let size = asset.get("size").and_then(Value::as_u64).unwrap_or(0) as usize;
                let digest = asset.get("digest").and_then(Value::as_str).unwrap_or("");
                if size > 0 && size <= Self::MAX_PACKAGE && is_sha256_digest(digest) {
                    return Ok(Some(Package {
                        address: format!("{}/download/{tag}/{file}", Self::PAGE),
                        size,
                        sha256: digest[7..].to_string(),
                    }));
                }
                return Ok(None);
            }
        }
        Ok(None)
    }

    pub fn newer(current: &str) -> Result<Option<String>, UpdateError> {
        let agent = http_agent();
        let body = get_string(&agent, &format!("{}/latest", Self::API), Self::MAX_ANSWER)?;
        Self::newer_json(&body, current)
    }

    pub fn at_start(
        config: &mut AppConfig,
        current: &str,
        today: NaiveDate,
        fetch: impl FnOnce(&str) -> Result<Option<String>, UpdateError>,
    ) -> Option<String> {
        if !config.check_updates || config.update_checked == Some(today) {
            return None;
        }
        let newer = fetch(current).ok()?;
        if !config.check_updates {
            return None;
        }
        config.update_checked = Some(today);
        config.update_found = newer.clone();
        newer
    }

    pub fn download(
        version: &str,
        mut percent: impl FnMut(i32),
    ) -> Result<Vec<u8>, UpdateError> {
        if !Self::is_version(version) {
            return Err(UpdateError(i18n::t("Cette version n'a pas de fichier à installer.")));
        }
        let agent = http_agent();
        let meta = get_string(&agent, &format!("{}/tags/v{version}", Self::API), Self::MAX_ANSWER)?;
        let pkg = Self::package_of(&meta, version)?
            .ok_or_else(|| UpdateError(i18n::t("Cette version n'a pas de fichier à installer.")))?;
        let resp = agent
            .get(&pkg.address)
            .header("User-Agent", "Sector")
            .call()
            .map_err(|e| {
                UpdateError(i18n::f(
                    "GitHub n'a pas répondu ({0}). Vérifiez la connexion, ou réessayez plus tard.",
                    &[&e],
                ))
            })?;
        let mut buf = vec![0u8; pkg.size];
        let mut reader = resp.into_body().into_reader();
        let mut done = 0usize;
        let mut shown = -1i32;
        while done < pkg.size {
            let n = reader.read(&mut buf[done..]).map_err(|e| {
                UpdateError(i18n::f(
                    "GitHub n'a pas répondu ({0}). Vérifiez la connexion, ou réessayez plus tard.",
                    &[&e],
                ))
            })?;
            if n == 0 {
                break;
            }
            done += n;
            let now = (done as i64 * 100 / pkg.size as i64) as i32;
            if now != shown {
                shown = now;
                percent(now);
            }
        }
        let expected = decode_hex(&pkg.sha256);
        let actual = Sha256::digest(&buf);
        if done != pkg.size || expected.as_deref() != Some(actual.as_slice()) {
            return Err(UpdateError(i18n::t(
                "Le fichier reçu est incomplet ou abîmé. Rien n'a été installé.",
            )));
        }
        Ok(buf)
    }

    pub fn verify_sha256(data: &[u8], expected_hex: &str) -> bool {
        decode_hex(expected_hex).as_deref() == Some(Sha256::digest(data).as_slice())
    }
}

fn http_agent() -> ureq::Agent {
    ureq::Agent::config_builder()
        .timeout_global(Some(Duration::from_secs(15)))
        .http_status_as_error(true)
        .https_only(true)
        .build()
        .into()
}

fn get_string(agent: &ureq::Agent, url: &str, max_bytes: usize) -> Result<String, UpdateError> {
    let resp = agent
        .get(url)
        .header("User-Agent", "Sector")
        .call()
        .map_err(|e| {
            UpdateError(i18n::f(
                "GitHub n'a pas répondu ({0}). Vérifiez la connexion, ou réessayez plus tard.",
                &[&e],
            ))
        })?;
    let mut buf = Vec::new();
    resp.into_body()
        .into_reader()
        .take(max_bytes as u64)
        .read_to_end(&mut buf)
        .map_err(|e| {
            UpdateError(i18n::f(
                "GitHub n'a pas répondu ({0}). Vérifiez la connexion, ou réessayez plus tard.",
                &[&e],
            ))
        })?;
    String::from_utf8(buf).map_err(|e| {
        UpdateError(i18n::f(
            "GitHub n'a pas répondu ({0}). Vérifiez la connexion, ou réessayez plus tard.",
            &[&e],
        ))
    })
}

fn is_published(val: &Value) -> bool {
    !val.get("draft").and_then(Value::as_bool).unwrap_or(true)
        && !val.get("prerelease").and_then(Value::as_bool).unwrap_or(true)
}

fn is_sha256_digest(s: &str) -> bool {
    s.strip_prefix("sha256:")
        .is_some_and(|hex| hex.len() == 64 && hex.bytes().all(|b| b.is_ascii_hexdigit() && !b.is_ascii_uppercase()))
}

fn parse_triple(v: &str) -> (u32, u32, u32) {
    let mut it = v.split('.').map(|p| p.parse::<u32>().unwrap_or(0));
    (it.next().unwrap_or(0), it.next().unwrap_or(0), it.next().unwrap_or(0))
}

pub fn decode_hex(s: &str) -> Option<Vec<u8>> {
    if !s.len().is_multiple_of(2) {
        return None;
    }
    let mut out = Vec::with_capacity(s.len() / 2);
    for chunk in s.as_bytes().as_chunks::<2>().0 {
        let pair = std::str::from_utf8(chunk).ok()?;
        out.push(u8::from_str_radix(pair, 16).ok()?);
    }
    Some(out)
}

pub struct ExeSwap;

impl ExeSwap {
    pub const ENTRY: &'static str = "Sector.exe";
    const MAX_EXE: u64 = 400 << 20;

    pub fn next_of(exe: &Path) -> PathBuf {
        exe.with_extension("update.exe")
    }

    pub fn previous_of(exe: &Path) -> PathBuf {
        exe.with_extension("previous.exe")
    }

    fn ready_of(exe: &Path) -> PathBuf {
        exe.with_extension("ready.exe")
    }

    /// Extrait `Sector.exe` (et rien d'autre) depuis le zip en mémoire, vérifie son empreinte,
    /// et retourne le fichier ouvert en lecture pour empêcher son remplacement avant exécution.
    pub fn extract(zip_bytes: &[u8], exe: &Path) -> Result<File, UpdateError> {
        let damaged = || {
            UpdateError(i18n::t(
                "Le fichier reçu est incomplet ou abîmé. Rien n'a été installé.",
            ))
        };
        let mut archive = zip::ZipArchive::new(Cursor::new(zip_bytes)).map_err(|_| damaged())?;
        if archive.len() != 1 {
            return Err(damaged());
        }
        let mut entry = archive.by_index(0).map_err(|_| damaged())?;
        let entry_name = entry.name().map_err(|_| damaged())?;
        if entry_name.as_ref() != Self::ENTRY || entry.size() == 0 || entry.size() > Self::MAX_EXE {
            return Err(damaged());
        }
        let next_path = Self::next_of(exe);
        let written_hash = {
            let mut target = OpenOptions::new()
                .create(true)
                .truncate(true)
                .read(true)
                .write(true)
                .open(&next_path)
                .map_err(|e| UpdateError(e.to_string()))?;
            let mut hasher = Sha256::new();
            let mut buf = [0u8; 65536];
            let mut total = 0u64;
            loop {
                let n = entry.read(&mut buf).map_err(|_| damaged())?;
                if n == 0 {
                    break;
                }
                total += n as u64;
                if total > Self::MAX_EXE {
                    return Err(damaged());
                }
                target.write_all(&buf[..n]).map_err(|e| UpdateError(e.to_string()))?;
                hasher.update(&buf[..n]);
            }
            target.flush().map_err(|e| UpdateError(e.to_string()))?;
            hasher.finalize()
        };
        let mut file = File::open(&next_path).map_err(|e| UpdateError(e.to_string()))?;
        let mut verify_hasher = Sha256::new();
        let mut buf = [0u8; 65536];
        loop {
            let n = file.read(&mut buf).map_err(|_| damaged())?;
            if n == 0 {
                break;
            }
            verify_hasher.update(&buf[..n]);
        }
        file.seek(SeekFrom::Start(0)).map_err(|e| UpdateError(e.to_string()))?;
        if verify_hasher.finalize() == written_hash {
            Ok(file)
        } else {
            Err(damaged())
        }
    }

    pub fn apply(exe: &Path) -> io::Result<()> {
        let ready = Self::ready_of(exe);
        let prev = Self::previous_of(exe);
        fs::copy(Self::next_of(exe), &ready)?;
        fs::rename(exe, &prev)?;
        if let Err(e) = fs::rename(&ready, exe) {
            let _ = Self::undo(exe);
            return Err(e);
        }
        Ok(())
    }

    pub fn undo(exe: &Path) -> io::Result<()> {
        fs::rename(Self::previous_of(exe), exe)
    }

    pub fn clean_up(exe: &Path) -> bool {
        let mut ok = true;
        for p in [Self::next_of(exe), Self::ready_of(exe), Self::previous_of(exe)] {
            if p.exists() && fs::remove_file(&p).is_err() {
                ok = false;
            }
        }
        ok
    }
}
