use chrono::Local;
use std::fs::{self, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, RwLock};

const MAX_BYTES: u64 = 1024 * 1024;
const KEEP: usize = 3;

struct LogState {
    dir: String,
    path: Option<PathBuf>,
}

static STATE: RwLock<Option<LogState>> = RwLock::new(None);
static GATE: Mutex<()> = Mutex::new(());
static VERBOSE: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);

pub struct Log;

impl Log {
    pub fn init(directory: impl Into<String>) {
        let dir = directory.into();
        let _ = fs::create_dir_all(&dir);
        let path = Path::new(&dir).join("sector.log");
        let mut guard = STATE.write().unwrap_or_else(|e| e.into_inner());
        *guard = Some(LogState { dir, path: Some(path) });
    }

    pub fn set_verbose(v: bool) {
        VERBOSE.store(v, std::sync::atomic::Ordering::Relaxed);
    }

    pub fn verbose() -> bool {
        VERBOSE.load(std::sync::atomic::Ordering::Relaxed)
    }

    pub fn directory() -> String {
        STATE
            .read()
            .unwrap_or_else(|e| e.into_inner())
            .as_ref()
            .map(|s| s.dir.clone())
            .unwrap_or_default()
    }

    pub fn info(msg: &str) {
        write_line("INFO", msg);
    }

    pub fn warn(msg: &str) {
        write_line("WARN", msg);
    }

    pub fn error(msg: &str) {
        write_line("ERR ", msg);
    }

    pub fn debug(msg: &str) {
        if Self::verbose() {
            write_line("DBG ", msg);
        }
    }
}

fn write_line(level: &str, msg: &str) {
    let path = {
        let guard = STATE.read().unwrap_or_else(|e| e.into_inner());
        guard.as_ref().and_then(|s| s.path.clone())
    };
    let Some(path) = path else { return };
    let _lock = GATE.lock().unwrap_or_else(|e| e.into_inner());
    rotate(&path);
    if let Ok(mut file) = OpenOptions::new().create(true).append(true).open(&path) {
        let now = Local::now().format("%Y-%m-%d %H:%M:%S%.3f");
        let _ = writeln!(file, "{now} {level} {msg}");
    }
}

fn rotate(path: &Path) {
    let Ok(meta) = fs::metadata(path) else { return };
    if meta.len() < MAX_BYTES {
        return;
    }
    for i in (1..KEEP).rev() {
        let src = if i == 1 {
            path.to_path_buf()
        } else {
            PathBuf::from(format!("{}.{}", path.display(), i - 1))
        };
        let dst = PathBuf::from(format!("{}.{}", path.display(), i));
        if src.exists() {
            let _ = fs::rename(&src, &dst);
        }
    }
}
