use std::fs::{self, File, OpenOptions};
use std::io::{self, BufRead, BufReader, Write};
use std::os::unix::io::AsRawFd;
use std::os::unix::net::{UnixListener, UnixStream};
use std::path::{Path, PathBuf};
use std::time::Duration;

pub struct InstanceLock {
    _file: File,
    sock_path: PathBuf,
}

impl InstanceLock {
    pub fn sock_path(&self) -> &Path {
        &self.sock_path
    }
}

impl Drop for InstanceLock {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.sock_path);
    }
}

pub fn base_path() -> PathBuf {
    let dir = match std::env::var_os("XDG_RUNTIME_DIR") {
        Some(d) if !d.is_empty() && Path::new(&d).is_dir() => PathBuf::from(d),
        _ => {
            let base = std::env::var_os("XDG_DATA_HOME")
                .filter(|s| !s.is_empty())
                .map(PathBuf::from)
                .unwrap_or_else(|| {
                    let home = std::env::var_os("HOME").unwrap_or_default();
                    PathBuf::from(home).join(".local").join("share")
                });
            let d = base.join("Sector");
            let _ = fs::create_dir_all(&d);
            d
        }
    };
    let display: String = std::env::var("DISPLAY")
        .unwrap_or_default()
        .chars()
        .filter(|c| c.is_ascii_alphanumeric())
        .collect();
    dir.join(format!("sector-{display}"))
}

pub fn acquire() -> Option<InstanceLock> {
    let base = base_path();
    let lock_path = PathBuf::from(format!("{}.lock", base.display()));
    let sock_path = PathBuf::from(format!("{}.sock", base.display()));
    let file = OpenOptions::new()
        .create(true)
        .read(true)
        .write(true)
        .truncate(false)
        .open(&lock_path)
        .ok()?;
    // SAFETY: Appel POSIX flock sur un descripteur valide détenu par `file`.
    let rc = unsafe { libc::flock(file.as_raw_fd(), libc::LOCK_EX | libc::LOCK_NB) };
    if rc != 0 {
        return None;
    }
    Some(InstanceLock {
        _file: file,
        sock_path,
    })
}

pub fn send(command: &str) -> bool {
    let sock_path = PathBuf::from(format!("{}.sock", base_path().display()));
    if !sock_path.exists() {
        return false;
    }
    let Ok(mut stream) = UnixStream::connect(&sock_path) else {
        return false;
    };
    let _ = stream.set_write_timeout(Some(Duration::from_secs(2)));
    writeln!(stream, "{command}").is_ok() && stream.flush().is_ok()
}

pub fn send_to(sock_path: &Path, command: &str) -> bool {
    let Ok(mut stream) = UnixStream::connect(sock_path) else {
        return false;
    };
    let _ = stream.set_write_timeout(Some(Duration::from_secs(2)));
    writeln!(stream, "{command}").is_ok() && stream.flush().is_ok()
}

pub fn bind_listener(sock_path: &Path) -> io::Result<UnixListener> {
    let _ = fs::remove_file(sock_path);
    let listener = UnixListener::bind(sock_path)?;
    listener.set_nonblocking(true)?;
    Ok(listener)
}

pub fn accept_commands(listener: &UnixListener) -> Vec<String> {
    let mut cmds = Vec::new();
    loop {
        match listener.accept() {
            Ok((stream, _)) => {
                let _ = stream.set_read_timeout(Some(Duration::from_millis(500)));
                let mut reader = BufReader::new(stream);
                let mut line = String::new();
                if reader.read_line(&mut line).is_ok() {
                    let trimmed = line.trim().to_string();
                    if !trimmed.is_empty() {
                        cmds.push(trimmed);
                    }
                }
            }
            Err(e) if e.kind() == io::ErrorKind::WouldBlock => break,
            Err(_) => break,
        }
    }
    cmds
}
