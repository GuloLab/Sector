use crate::windows::{win32, window_ops};
use sector_core::{AdminTask, Startup};
use sector_engine::Log;
use std::path::Path;
use windows::core::{BSTR, GUID, Interface};
use windows::Win32::System::Com::{
    CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_INPROC_SERVER,
    COINIT_APARTMENTTHREADED,
};
use windows::Win32::System::Registry::{
    RegCloseKey, RegCreateKeyExW, RegDeleteValueW, RegOpenKeyExW, RegQueryValueExW,
    RegSetValueExW, HKEY, HKEY_CURRENT_USER, KEY_READ, KEY_WRITE, REG_OPTION_NON_VOLATILE,
    REG_SZ, REG_VALUE_TYPE,
};
use windows::Win32::System::TaskScheduler::{
    ITaskService, TaskScheduler, TASK_CREATE_OR_UPDATE, TASK_LOGON_INTERACTIVE_TOKEN,
};
use windows::Win32::System::Variant::VARIANT;
use windows::Win32::UI::Shell::ShellExecuteW;
use windows::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;

const RUN_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";
const NAME: &str = "Sector";
const FORMER_NAME: &str = "SplitScreen";
const TASK_NAME: &str = "Sector (administrateur)";
const FORMER_TASK_NAME: &str = "SplitScreen (administrateur)";
pub const INSTALL_ARGUMENT: &str = "--install-admin-task";

fn exe_path() -> String {
    std::env::current_exe()
        .map(|p| p.to_string_lossy().into_owned())
        .unwrap_or_default()
}

pub fn is_enabled() -> bool {
    let exe = exe_path().to_lowercase();
    if exe.is_empty() {
        return false;
    }
    read_run_value(NAME)
        .map(|v| v.to_lowercase().contains(&exe))
        .unwrap_or(false)
}

pub fn set(enabled: bool) {
    let exe = exe_path();
    let subkey = win32::wide(RUN_KEY);
    // SAFETY: Ouverture/création de la clé HKCU Run et écriture/suppression d'une valeur REG_SZ.
    unsafe {
        let mut hkey = HKEY::default();
        if RegCreateKeyExW(
            HKEY_CURRENT_USER,
            win32::pcwstr(&subkey),
            Some(0),
            None,
            REG_OPTION_NON_VOLATILE,
            KEY_WRITE,
            None,
            &mut hkey,
            None,
        )
        .is_err()
        {
            return;
        }
        if enabled {
            let old = win32::wide(FORMER_NAME);
            let _ = RegDeleteValueW(hkey, win32::pcwstr(&old));
            let name = win32::wide(NAME);
            let val = win32::wide(&format!("\"{exe}\" {}", Startup::ARGUMENT));
            let bytes = std::slice::from_raw_parts(val.as_ptr().cast::<u8>(), val.len() * 2);
            let _ = RegSetValueExW(hkey, win32::pcwstr(&name), Some(0), REG_SZ, Some(bytes));
        } else {
            let name = win32::wide(NAME);
            let _ = RegDeleteValueW(hkey, win32::pcwstr(&name));
        }
        let _ = RegCloseKey(hkey);
    }
}

pub fn refresh() {
    let quoted = format!("\"{}\"", exe_path());
    let matches_old = |name: &str| {
        read_run_value(name)
            .map(|v| v.eq_ignore_ascii_case(&quoted))
            .unwrap_or(false)
    };
    if matches_old(NAME) || matches_old(FORMER_NAME) {
        set(true);
    }
}

fn read_run_value(name: &str) -> Option<String> {
    let subkey = win32::wide(RUN_KEY);
    let name_w = win32::wide(name);
    // SAFETY: Lecture read-only d'une valeur REG_SZ dans HKCU Run.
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
            return None;
        }
        let mut ty = REG_VALUE_TYPE::default();
        let mut len: u32 = 0;
        let ok = RegQueryValueExW(
            hkey,
            win32::pcwstr(&name_w),
            None,
            Some(&mut ty),
            None,
            Some(&mut len),
        )
        .is_ok();
        if !ok || ty != REG_SZ || len == 0 || len > 4096 {
            let _ = RegCloseKey(hkey);
            return None;
        }
        let mut buf = vec![0u16; (len as usize).div_ceil(2)];
        let ok2 = RegQueryValueExW(
            hkey,
            win32::pcwstr(&name_w),
            None,
            Some(&mut ty),
            Some(buf.as_mut_ptr().cast::<u8>()),
            Some(&mut len),
        )
        .is_ok();
        let _ = RegCloseKey(hkey);
        if !ok2 {
            return None;
        }
        let end = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
        Some(String::from_utf16_lossy(&buf[..end]))
    }
}

pub fn is_exe_protected() -> bool {
    let exe = exe_path();
    let full = std::fs::canonicalize(&exe)
        .map(|p| {
            let s = p.to_string_lossy().into_owned();
            s.strip_prefix(r"\\?\").unwrap_or(&s).to_string()
        })
        .unwrap_or(exe);
    let pf = std::env::var("ProgramFiles").unwrap_or_else(|_| r"C:\Program Files".to_string());
    let pf86 =
        std::env::var("ProgramFiles(x86)").unwrap_or_else(|_| r"C:\Program Files (x86)".to_string());
    AdminTask::is_protected(&full, &[&pf, &pf86])
}

fn current_user_id() -> String {
    let domain = std::env::var("USERDOMAIN").unwrap_or_default();
    let user = std::env::var("USERNAME").unwrap_or_default();
    if !domain.is_empty() && !user.is_empty() {
        format!("{domain}\\{user}")
    } else {
        user
    }
}

fn with_task_folder<T, F>(f: F) -> windows::core::Result<T>
where
    F: FnOnce(&windows::Win32::System::TaskScheduler::ITaskFolder) -> windows::core::Result<T>,
{
    // SAFETY: Initialise COM STA si nécessaire, crée TaskScheduler, connecte et libère proprement.
    unsafe {
        let co_hr = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
        let did_init = co_hr.is_ok();
        let res = (|| {
            let clsid: GUID = TaskScheduler;
            let service: ITaskService = CoCreateInstance(&clsid, None, CLSCTX_INPROC_SERVER)?;
            let empty = VARIANT::default();
            service.Connect(&empty, &empty, &empty, &empty)?;
            let root = service.GetFolder(&BSTR::from("\\"))?;
            f(&root)
        })();
        if did_init {
            CoUninitialize();
        }
        res
    }
}

pub fn is_elevated_task_installed() -> bool {
    with_task_folder(|folder| {
        // SAFETY: Appel COM GetTask read-only.
        let _task = unsafe { folder.GetTask(&BSTR::from(TASK_NAME))? };
        Ok(true)
    })
    .unwrap_or(false)
}

fn register() -> windows::core::Result<()> {
    let exe = Path::new(&exe_path())
        .canonicalize()
        .map(|p| {
            let s = p.to_string_lossy().into_owned();
            s.strip_prefix(r"\\?\").unwrap_or(&s).to_string()
        })
        .unwrap_or_else(|_| exe_path());
    let xml = AdminTask::xml(&exe, &current_user_id());
    with_task_folder(|folder| {
        let empty = VARIANT::default();
        // SAFETY: RegisterTask via COM Task Scheduler sans fichier temporaire XML.
        unsafe {
            let _ = folder.RegisterTask(
                &BSTR::from(TASK_NAME),
                &BSTR::from(xml.as_str()),
                TASK_CREATE_OR_UPDATE.0,
                &empty,
                &empty,
                TASK_LOGON_INTERACTIVE_TOKEN,
                &empty,
            )?;
        }
        Ok(())
    })
}

pub fn register_as_admin() -> i32 {
    if !is_exe_protected() || !window_ops::is_process_elevated() {
        return win32::ERROR_ACCESS_DENIED_CODE as i32;
    }
    match register() {
        Ok(()) => 0,
        Err(e) => e.code().0,
    }
}

pub fn install_elevated_task() -> bool {
    let code = if window_ops::is_process_elevated() {
        register_as_admin()
    } else {
        let op = win32::wide("runas");
        let exe = win32::wide(&exe_path());
        let args = win32::wide(INSTALL_ARGUMENT);
        // SAFETY: ShellExecuteW avec runas pour lancer --install-admin-task en administrateur.
        let res = unsafe {
            ShellExecuteW(
                None,
                win32::pcwstr(&op),
                win32::pcwstr(&exe),
                win32::pcwstr(&args),
                windows::core::PCWSTR::null(),
                SW_SHOWNORMAL,
            )
        };
        if (res.0 as isize) > 32 {
            // ShellExecuteW ne retourne pas le handle : vérifier si la tâche existe après un bref délai.
            for _ in 0..30 {
                std::thread::sleep(std::time::Duration::from_millis(250));
                if is_elevated_task_installed() {
                    break;
                }
            }
            if is_elevated_task_installed() { 0 } else { -1 }
        } else {
            -1
        }
    };
    Log::info(&format!(
        "Tâche planifiée administrateur : {}",
        if code == 0 {
            "créée".to_string()
        } else {
            format!("échec 0x{:08X}", code as u32)
        }
    ));
    if code == 0 {
        set(false);
    }
    code == 0
}

pub fn remove_elevated_task() {
    match with_task_folder(|folder| {
        // SAFETY: Suppression COM de la tâche planifiée Sector.
        unsafe { folder.DeleteTask(&BSTR::from(TASK_NAME), 0) }
    }) {
        Ok(()) => Log::info("Tâche planifiée administrateur supprimée."),
        Err(e) => Log::warn(&format!("Tâche planifiée administrateur : {}", e.message())),
    }
}

pub fn check_elevated_task() -> bool {
    if !window_ops::is_process_elevated() {
        return false;
    }
    let c1 = check_one(TASK_NAME);
    let c2 = check_one(FORMER_TASK_NAME);
    c1 || c2
}

fn check_one(name: &str) -> bool {
    let exe_full = std::fs::canonicalize(exe_path())
        .map(|p| {
            let s = p.to_string_lossy().into_owned();
            s.strip_prefix(r"\\?\").unwrap_or(&s).to_string()
        })
        .unwrap_or_else(|_| exe_path());
    let needs_update = with_task_folder(|folder| {
        // SAFETY: Inspection de la définition COM de la tâche existante.
        unsafe {
            let task = folder.GetTask(&BSTR::from(name))?;
            let def = task.Definition()?;
            let actions = def.Actions()?;
            let action = actions.get_Item(1)?;
            let exec: windows::Win32::System::TaskScheduler::IExecAction = action.cast()?;
            let mut path_bstr = BSTR::new();
            exec.Path(&mut path_bstr)?;
            let path = path_bstr.to_string();
            if !path.trim_matches('"').eq_ignore_ascii_case(&exe_full) {
                return Ok(None);
            }
            let mut args_bstr = BSTR::new();
            let _ = exec.Arguments(&mut args_bstr);
            let args = args_bstr.to_string();
            let settings = def.Settings()?;
            let mut stop_on_bat = windows::Win32::Foundation::VARIANT_BOOL(0);
            let _ = settings.StopIfGoingOnBatteries(&mut stop_on_bat);
            Ok(Some(
                name != TASK_NAME || stop_on_bat.0 != 0 || args.is_empty(),
            ))
        }
    })
    .ok()
    .flatten();

    match needs_update {
        None => false,
        Some(false) => !is_exe_protected(),
        Some(true) => {
            if register().is_ok() {
                if name != TASK_NAME {
                    let _ = with_task_folder(|folder| unsafe {
                        folder.DeleteTask(&BSTR::from(name), 0)
                    });
                }
                Log::info("Tâche planifiée administrateur mise à jour.");
            }
            !is_exe_protected()
        }
    }
}
