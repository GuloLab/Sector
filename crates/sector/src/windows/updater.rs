#![allow(dead_code)]

use crate::windows::win32;
use sector_core::{AppConfig, ExeSwap, Updates};
use sector_engine::Log;
use std::fs::{self, OpenOptions};
use std::io;
use std::path::Path;
use std::process::Command;
use std::time::{Duration, Instant};
use windows::Win32::Foundation::{HANDLE, WAIT_OBJECT_0};
use windows::Win32::System::Threading::{
    CreateEventW, OpenEventW, OpenProcess, SetEvent, TerminateProcess, WaitForSingleObject,
    EVENT_MODIFY_STATE, PROCESS_SYNCHRONIZE, PROCESS_TERMINATE,
};

const READY_NAME: &str = r"Local\Sector.UpdateReady";
const STARTED_NAME: &str = r"Local\Sector.UpdateStarted";
const FORMER_READY_NAME: &str = r"Local\SplitScreen.UpdateReady"; // rétrocompatibilité 1.5.0–1.7.0
const PATIENCE: Duration = Duration::from_secs(60);

pub fn current_version() -> &'static str {
    env!("CARGO_PKG_VERSION")
}

pub fn exe_path() -> String {
    std::env::current_exe()
        .map(|p| p.to_string_lossy().into_owned())
        .unwrap_or_default()
}

pub fn waiting(config: &AppConfig) -> Option<&str> {
    let found = config.update_found.as_deref()?;
    if Updates::is_newer(Some(found), current_version()) {
        Some(found)
    } else {
        None
    }
}

pub fn can_replace() -> bool {
    let exe = exe_path();
    let Some(dir) = Path::new(&exe).parent() else {
        return false;
    };
    if dir.join("Sector.dll").exists() {
        return false;
    }
    let probe = dir.join(format!(".sector-probe-{}", std::process::id()));
    let res = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&probe);
    if res.is_ok() {
        let _ = fs::remove_file(&probe);
        true
    } else {
        false
    }
}

/// Télécharge le zip de la version demandée, extrait `Sector.update.exe` et lance `--apply-update`.
pub fn prepare<F: Fn(i32), R: FnOnce()>(
    version: &str,
    relaunch: &[String],
    percent: F,
    ready: R,
) -> Result<(), String> {
    let url = format!("{}/download/v{version}/Sector-{version}-win-x64-portable.zip", Updates::PAGE);
    let mut resp = ureq::get(&url)
        .header("User-Agent", &format!("Sector/{}", current_version()))
        .call()
        .map_err(|e| format!("Téléchargement impossible : {e}"))?;
    let total: u64 = resp
        .headers()
        .get("content-length")
        .and_then(|v| v.to_str().ok())
        .and_then(|s| s.parse().ok())
        .unwrap_or(0);
    let mut buf = Vec::new();
    let mut reader = resp.body_mut().as_reader();
    let mut chunk = [0u8; 64 * 1024];
    let mut got: u64 = 0;
    use std::io::Read;
    loop {
        let n = reader
            .read(&mut chunk)
            .map_err(|e| format!("Lecture du téléchargement impossible : {e}"))?;
        if n == 0 {
            break;
        }
        buf.extend_from_slice(&chunk[..n]);
        got += n as u64;
        if let Some(pct) = (got * 100).checked_div(total) {
            percent(pct.min(100) as i32);
        }
        if buf.len() > 250 * 1024 * 1024 {
            return Err("Archive de mise à jour trop volumineuse.".to_string());
        }
    }
    ready();
    let exe = exe_path();
    Log::info(&format!("Mise à jour : {} vers {version}", current_version()));
    let _locked = ExeSwap::extract(&buf, Path::new(&exe))
        .map_err(|e| format!("Extraction impossible : {e}"))?;
    let next_path = ExeSwap::next_of(Path::new(&exe));

    let ready_name = win32::wide(READY_NAME);
    // SAFETY: Création d'un événement manuel nommé local.
    let signal = unsafe { CreateEventW(None, true, false, win32::pcwstr(&ready_name)) }
        .map_err(|e| format!("Événement de mise à jour impossible : {e}"))?;

    let mut args = vec![
        "--apply-update".to_string(),
        exe.clone(),
        "--wait".to_string(),
        std::process::id().to_string(),
    ];
    args.extend_from_slice(relaunch);

    let dir = Path::new(&exe).parent().unwrap_or_else(|| Path::new("."));
    let mut child = match Command::new(&next_path).args(&args).current_dir(dir).spawn() {
        Ok(c) => c,
        Err(_) => {
            win32::close_handle(signal);
            let _ = fs::remove_file(&next_path);
            return Err(sector_core::l::t("La nouvelle version n'a pas démarré. Rien n'a été changé."));
        }
    };

    let done = wait_for_event(signal, &mut child);
    win32::close_handle(signal);
    if !done {
        let _ = fs::remove_file(ExeSwap::next_of(Path::new(&exe)));
        return Err(sector_core::l::t("La nouvelle version n'a pas démarré. Rien n'a été changé."));
    }
    Ok(())
}

/// Exécuté depuis `Sector.update.exe` (`--apply-update <exe> --wait <pid>`).
pub fn apply(exe: &str, pid: u32, relaunch: &[String]) -> i32 {
    let exe_p = Path::new(exe);
    let dir = exe_p.parent().unwrap_or_else(|| Path::new("."));
    // SAFETY: Ouvrir l'ancien processus avant le signal pour éviter la réutilisation de PID.
    let old_h = unsafe { OpenProcess(PROCESS_SYNCHRONIZE, false, pid) };
    let Ok(old_h) = old_h else {
        return 1;
    };
    signal_existing(READY_NAME);
    signal_existing(FORMER_READY_NAME);
    // SAFETY: Attendre jusqu'à 60 s que l'ancien processus se termine.
    let wait_res = unsafe { WaitForSingleObject(old_h, PATIENCE.as_millis() as u32) };
    win32::close_handle(old_h);
    if wait_res != WAIT_OBJECT_0 {
        Log::warn("Mise à jour : Sector ne s'est pas fermé.");
        return 1;
    }

    if !retry_io(|| ExeSwap::apply(exe_p)) {
        let _ = Command::new(exe_p)
            .args(["--update-failed", "--ui"])
            .args(relaunch)
            .current_dir(dir)
            .spawn();
        return 1;
    }

    let started_name = win32::wide(STARTED_NAME);
    // SAFETY: Événement manuel pour confirmer que la nouvelle version répond.
    let Ok(started) = (unsafe { CreateEventW(None, true, false, win32::pcwstr(&started_name)) }) else {
        return 1;
    };
    let mut app = Command::new(exe_p)
        .args(["--updated", "--ui"])
        .args(relaunch)
        .current_dir(dir)
        .spawn()
        .ok();
    let ok = match app.as_mut() {
        Some(child) => wait_for_event(started, child),
        None => false,
    };
    win32::close_handle(started);
    if ok {
        return 0;
    }
    Log::warn("Mise à jour : la nouvelle version n'a pas démarré, retour à l'ancienne.");
    if retry_io(|| ExeSwap::undo(exe_p)) {
        let _ = Command::new(exe_p)
            .args(["--update-failed", "--ui"])
            .args(relaunch)
            .current_dir(dir)
            .spawn();
    }
    1
}

pub fn started() {
    signal_existing(STARTED_NAME);
}

pub fn clean_up() {
    let exe = exe_path();
    std::thread::spawn(move || {
        let path = Path::new(&exe);
        for i in 0..=60 {
            if ExeSwap::clean_up(path) {
                return;
            }
            if i == 60 {
                Log::warn("Mise à jour : des fichiers de l'échange restent à côté de Sector.exe.");
                return;
            }
            std::thread::sleep(Duration::from_millis(500));
        }
    });
}

fn signal_existing(name: &str) {
    let wide = win32::wide(name);
    // SAFETY: Ouvre un événement existant et le signale.
    unsafe {
        if let Ok(h) = OpenEventW(EVENT_MODIFY_STATE, false, win32::pcwstr(&wide)) {
            let _ = SetEvent(h);
            win32::close_handle(h);
        }
    }
}

fn wait_for_event(signal: HANDLE, child: &mut std::process::Child) -> bool {
    let start = Instant::now();
    while start.elapsed() < PATIENCE {
        // SAFETY: Attente bornée de 200 ms sur l'événement.
        let r = unsafe { WaitForSingleObject(signal, 200) };
        if r == WAIT_OBJECT_0 {
            return true;
        }
        if let Ok(Some(status)) = child.try_wait() {
            let final_r = unsafe { WaitForSingleObject(signal, 0) };
            let ok = final_r == WAIT_OBJECT_0;
            if !ok {
                Log::warn(&format!("Mise à jour : processus arrêté trop tôt (code={:?}).", status.code()));
            }
            return ok;
        }
    }
    // SAFETY: Timeout dépassé : arrêt forcé de la version qui ne répond pas.
    unsafe {
        if let Ok(h) = OpenProcess(PROCESS_TERMINATE, false, child.id()) {
            let _ = TerminateProcess(h, 1);
            win32::close_handle(h);
        }
    }
    let _ = child.wait();
    false
}

fn retry_io<F: Fn() -> io::Result<()>>(f: F) -> bool {
    for i in 0..=20 {
        match f() {
            Ok(()) => return true,
            Err(e) => {
                if i == 20 {
                    Log::error(&format!("Mise à jour : échange des fichiers : {e}"));
                    return false;
                }
                std::thread::sleep(Duration::from_millis(500));
            }
        }
    }
    false
}
