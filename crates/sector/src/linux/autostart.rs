use sector_core::Startup;
use sector_engine::Log;
use std::fs;
use std::path::PathBuf;

pub fn process_name(pid: u32) -> Option<String> {
    if pid == 0 {
        return None;
    }
    if let Ok(target) = fs::read_link(format!("/proc/{pid}/exe"))
        && let Some(name) = target.file_name().and_then(|n| n.to_str())
    {
        return Some(name.replace(" (deleted)", ""));
    }
    fs::read_to_string(format!("/proc/{pid}/comm"))
        .ok()
        .map(|s| s.trim().to_string())
        .filter(|s| !s.is_empty())
}

fn autostart_path() -> PathBuf {
    let config_home = std::env::var_os("XDG_CONFIG_HOME")
        .filter(|s| !s.is_empty())
        .map(PathBuf::from)
        .unwrap_or_else(|| {
            let home = std::env::var_os("HOME").unwrap_or_default();
            PathBuf::from(home).join(".config")
        });
    config_home.join("autostart").join("sector.desktop")
}

fn entry_content(arguments: &str) -> Option<String> {
    let exe_path = std::env::current_exe().ok()?;
    let mut escaped = String::new();
    for ch in exe_path.to_string_lossy().chars() {
        match ch {
            '"' | '`' | '$' => {
                escaped.push_str(r"\\");
                escaped.push(ch);
            }
            '\\' => escaped.push_str(r"\\\\"),
            '%' => escaped.push_str("%%"),
            _ => escaped.push(ch),
        }
    }
    Some(format!(
        "[Desktop Entry]\nType=Application\nName=Sector\nExec=\"{escaped}\"{arguments}\nTerminal=false\nX-GNOME-Autostart-enabled=true\n"
    ))
}

fn legacy_entry_content() -> Option<String> {
    let exe_path = std::env::current_exe().ok()?;
    let mut escaped = String::new();
    for ch in exe_path.to_string_lossy().chars() {
        match ch {
            '"' | '`' | '$' => {
                escaped.push_str(r"\\");
                escaped.push(ch);
            }
            '\\' => escaped.push_str(r"\\\\"),
            '%' => escaped.push_str("%%"),
            _ => escaped.push(ch),
        }
    }
    Some(format!(
        "[Desktop Entry]\nType=Application\nName=Sector\nExec=\"{escaped}\"\nTerminal=false\n"
    ))
}

pub fn is_enabled() -> bool {
    autostart_path().exists()
}

pub fn set_enabled(enabled: bool) {
    let path = autostart_path();
    if !enabled {
        let _ = fs::remove_file(&path);
        return;
    }
    if let Some(parent) = path.parent()
        && let Err(e) = fs::create_dir_all(parent)
    {
        Log::warn(&format!("Démarrage automatique : {e}"));
        return;
    }
    let arg = format!(" {}", Startup::ARGUMENT);
    if let Some(content) = entry_content(&arg)
        && let Err(e) = fs::write(&path, content)
    {
        Log::warn(&format!("Démarrage automatique : {e}"));
    }
}

pub fn refresh() {
    let path = autostart_path();
    if !path.exists() {
        return;
    }
    if let (Ok(current), Some(legacy)) = (fs::read_to_string(&path), legacy_entry_content())
        && current == legacy
    {
        set_enabled(true);
    }
}
