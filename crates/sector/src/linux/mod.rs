pub mod autostart;
pub mod dialog;
pub mod gnome;
pub mod kwin;
pub mod script_platform;
pub mod single_instance;
pub mod test_window;
pub mod ui_linux;
pub mod wayland_keys;
pub mod x11;

use crate::linux::gnome::GnomePlatform;
use crate::linux::kwin::KWinPlatform;
use crate::linux::x11::X11Platform;
use sector_core::{l, ConfigStore, DefaultHotkeys, HotkeyLabels, Startup};
use sector_engine::{
    EngineEvent, HotkeyManager, HotkeyResolution, Log, Platform, TimerId, WindowEvent, ZoneEngine,
};
use std::os::unix::io::AsRawFd;
use std::path::{Path, PathBuf};
use std::process::{Child, Command};
use std::sync::atomic::{AtomicI32, Ordering};
use std::time::Instant;

static SIG_WRITE_FD: AtomicI32 = AtomicI32::new(-1);

extern "C" fn on_posix_signal(_sig: libc::c_int) {
    let fd = SIG_WRITE_FD.load(Ordering::Relaxed);
    if fd >= 0 {
        let byte: u8 = 1;
        // SAFETY: `write` sur un tube non-bloquant est async-signal-safe selon POSIX.
        unsafe {
            let _ = libc::write(fd, (&byte as *const u8).cast(), 1);
        }
    }
}

fn create_nonblocking_pipe() -> Result<(i32, i32), String> {
    let mut fds = [0i32; 2];
    // SAFETY: Appel POSIX pipe avec un tableau valide de 2 descripteurs.
    if unsafe { libc::pipe(fds.as_mut_ptr()) } != 0 {
        return Err("Impossible de créer le tube interne.".to_string());
    }
    for &fd in &fds {
        // SAFETY: fcntl sur descripteur valide fraîchement créé.
        unsafe {
            let flags = libc::fcntl(fd, libc::F_GETFL);
            let _ = libc::fcntl(fd, libc::F_SETFL, flags | libc::O_NONBLOCK);
            let fd_flags = libc::fcntl(fd, libc::F_GETFD);
            let _ = libc::fcntl(fd, libc::F_SETFD, fd_flags | libc::FD_CLOEXEC);
        }
    }
    Ok((fds[0], fds[1]))
}

fn drain_pipe(fd: i32) {
    let mut buf = [0u8; 64];
    loop {
        // SAFETY: Lecture non bloquante sur descripteur de tube valide.
        let n = unsafe { libc::read(fd, buf.as_mut_ptr().cast(), buf.len()) };
        if n <= 0 {
            break;
        }
    }
}

fn setup_signal_pipe() -> Result<(i32, i32), String> {
    let (r, w) = create_nonblocking_pipe()?;
    SIG_WRITE_FD.store(w, Ordering::Relaxed);
    // SAFETY: Enregistrement de gestionnaires async-signal-safe.
    unsafe {
        let mut sa: libc::sigaction = std::mem::zeroed();
        sa.sa_sigaction = on_posix_signal as *const () as usize;
        sa.sa_flags = libc::SA_RESTART;
        libc::sigemptyset(&mut sa.sa_mask);
        for sig in [libc::SIGTERM, libc::SIGINT, libc::SIGHUP] {
            libc::sigaction(sig, &sa, std::ptr::null_mut());
        }
    }
    Ok((r, w))
}

struct Options {
    config_path: PathBuf,
    custom_config: bool,
    log_dir: PathBuf,
    verbose: bool,
    startup: bool,
    ui: bool,
    editor: bool,
    exit: bool,
    version: bool,
    test_window: Option<String>,
    ui_window: Option<(String, String, String)>,
}

fn parse_options() -> Options {
    let xdg_config = std::env::var_os("XDG_CONFIG_HOME")
        .filter(|s| !s.is_empty())
        .map(PathBuf::from)
        .unwrap_or_else(|| {
            PathBuf::from(std::env::var_os("HOME").unwrap_or_default()).join(".config")
        });
    let xdg_data = std::env::var_os("XDG_DATA_HOME")
        .filter(|s| !s.is_empty())
        .map(PathBuf::from)
        .unwrap_or_else(|| {
            PathBuf::from(std::env::var_os("HOME").unwrap_or_default())
                .join(".local")
                .join("share")
        });

    let mut config_path: Option<PathBuf> = None;
    let mut log_dir: Option<PathBuf> = None;
    let mut verbose = false;
    let mut startup = false;
    let mut ui = false;
    let mut editor = false;
    let mut exit = false;
    let mut version = false;
    let mut test_window = None;
    let mut ui_window = None;

    let args: Vec<String> = std::env::args().skip(1).collect();
    let mut i = 0;
    while i < args.len() {
        match args[i].to_ascii_lowercase().as_str() {
            "--config" if i + 1 < args.len() => {
                i += 1;
                config_path = Some(PathBuf::from(&args[i]));
            }
            "--log-dir" if i + 1 < args.len() => {
                i += 1;
                log_dir = Some(PathBuf::from(&args[i]));
            }
            "--test-window" if i + 1 < args.len() => {
                i += 1;
                test_window = Some(args[i].clone());
            }
            "--ui-window" if i + 3 < args.len() => {
                ui_window = Some((args[i + 1].clone(), args[i + 2].clone(), args[i + 3].clone()));
                i += 3;
            }
            "--verbose" => verbose = true,
            "--startup" => startup = true,
            "--ui" => ui = true,
            "--editor" => editor = true,
            "--exit" => exit = true,
            "--version" => version = true,
            _ => {}
        }
        i += 1;
    }

    let custom_config = config_path.is_some();
    Options {
        config_path: config_path.unwrap_or_else(|| xdg_config.join("Sector").join("config.json")),
        custom_config,
        log_dir: log_dir.unwrap_or_else(|| xdg_data.join("Sector").join("logs")),
        verbose,
        startup,
        ui,
        editor,
        exit,
        version,
        test_window,
        ui_window,
    }
}

pub type DrainedEvents = (Vec<(WindowEvent, isize)>, bool, Vec<i32>, Vec<TimerId>);

enum LinuxBackend {
    X11(Box<X11Platform>),
    KWin(KWinPlatform),
    Gnome(GnomePlatform),
}

impl LinuxBackend {
    fn raw_fd(&self) -> Option<i32> {
        match self {
            LinuxBackend::X11(p) => Some(p.raw_fd()),
            LinuxBackend::KWin(_) | LinuxBackend::Gnome(_) => None,
        }
    }

    fn next_deadline(&self) -> Option<Instant> {
        match self {
            LinuxBackend::X11(p) => p.next_deadline(),
            LinuxBackend::KWin(p) => p.next_deadline(),
            LinuxBackend::Gnome(p) => p.next_deadline(),
        }
    }

    fn drain_events(&mut self) -> DrainedEvents {
        match self {
            LinuxBackend::X11(p) => p.poll_and_drain(),
            LinuxBackend::KWin(p) => p.drain_events(),
            LinuxBackend::Gnome(p) => p.drain_events(),
        }
    }

    fn compositor_gone(&self) -> bool {
        match self {
            LinuxBackend::X11(_) => false,
            LinuxBackend::KWin(p) => p.compositor_gone(),
            LinuxBackend::Gnome(p) => p.compositor_gone(),
        }
    }

    fn shutdown(&mut self) {
        match self {
            LinuxBackend::X11(_) => {}
            LinuxBackend::KWin(p) => p.shutdown(),
            LinuxBackend::Gnome(p) => p.shutdown(),
        }
    }

    fn as_dispatch(&mut self, engine: &mut ZoneEngine, hotkeys: &mut HotkeyManager) {
        match self {
            LinuxBackend::X11(p) => {
                let (w, d, h, t) = p.poll_and_drain();
                dispatch_all(p.as_mut(), engine, hotkeys, w, d, h, t);
            }
            LinuxBackend::KWin(p) => {
                let (w, d, h, t) = p.drain_events();
                dispatch_all(p, engine, hotkeys, w, d, h, t);
            }
            LinuxBackend::Gnome(p) => {
                let (w, d, h, t) = p.drain_events();
                dispatch_all(p, engine, hotkeys, w, d, h, t);
            }
        }
    }
}

fn dispatch_all(
    platform: &mut impl Platform,
    engine: &mut ZoneEngine,
    hotkeys: &mut HotkeyManager,
    win_events: Vec<(WindowEvent, isize)>,
    display_changed: bool,
    hotkeys_pressed: Vec<i32>,
    timers_fired: Vec<TimerId>,
) {
    if display_changed {
        engine.on_display_changed(platform);
    }
    for (ev, hwnd) in win_events {
        engine.on_window_event(platform, ev, hwnd);
    }
    for id in hotkeys_pressed {
        match hotkeys.resolve(id) {
            HotkeyResolution::Action(a) => engine.on_hotkey(platform, a),
            HotkeyResolution::Snapshot(name) => {
                if !engine.paused()
                    && let Some(snap) = engine
                        .config
                        .snapshots
                        .iter()
                        .find(|s| s.name.eq_ignore_ascii_case(&name))
                        .cloned()
                {
                    engine.restore_snapshot(platform, &snap);
                }
            }
            HotkeyResolution::SwapDir(dir) => engine.on_swap_arrow(platform, Some(dir)),
            HotkeyResolution::SwapCancel => engine.on_swap_arrow(platform, None),
            HotkeyResolution::Wallpaper(_) | HotkeyResolution::None => {}
        }
    }
    for tid in timers_fired {
        engine.on_timer(tid, platform);
    }
}

fn notify(title: &str, text: &str, backend: &mut LinuxBackend, engine: &ZoneEngine) {
    let ok = Command::new("notify-send")
        .args(["--app-name=Sector", "--", title, text])
        .spawn()
        .is_ok();
    if !ok
        && let Some(primary) = engine.primary()
    {
        let line = text.lines().next().unwrap_or(text);
        match backend {
            LinuxBackend::X11(p) => p.show_message(primary, line),
            LinuxBackend::KWin(p) => p.show_message(primary, line),
            LinuxBackend::Gnome(p) => p.show_message(primary, line),
        }
    }
}

fn spawn_ui(child: &mut Option<Child>, config_path: &Path, log_dir: &Path, page: &str) {
    if let Some(c) = child.as_mut() {
        match c.try_wait() {
            Ok(None) => return,
            _ => *child = None,
        }
    }
    if let Ok(exe) = std::env::current_exe() {
        match Command::new(exe)
            .args([
                "--ui-window",
                &config_path.to_string_lossy(),
                &log_dir.to_string_lossy(),
                page,
            ])
            .spawn()
        {
            Ok(c) => *child = Some(c),
            Err(e) => Log::warn(&format!("Impossible d'ouvrir la fenêtre UI : {e}")),
        }
    }
}

fn connect_backend(wakeup_fd: i32) -> Result<Option<LinuxBackend>, String> {
    if std::env::var("XDG_SESSION_TYPE").as_deref() == Ok("wayland") {
        let desktop = std::env::var("XDG_CURRENT_DESKTOP").unwrap_or_default();
        if desktop.split(':').any(|d| d.eq_ignore_ascii_case("KDE")) {
            return KWinPlatform::connect(wakeup_fd).map(|p| Some(LinuxBackend::KWin(p)));
        }
        if desktop.split(':').any(|d| d.eq_ignore_ascii_case("GNOME")) {
            return GnomePlatform::connect(wakeup_fd).map(|opt| opt.map(LinuxBackend::Gnome));
        }
        return Err("Session Wayland non prise en charge (KDE Plasma 6 et GNOME uniquement).".to_string());
    }
    X11Platform::connect().map(|p| Some(LinuxBackend::X11(Box::new(p))))
}

pub fn run() -> i32 {
    let options = parse_options();
    if options.version {
        println!("Sector {}", env!("CARGO_PKG_VERSION"));
        return 0;
    }
    if options.exit {
        return if single_instance::send("exit") { 0 } else { 1 };
    }
    if let Some(title) = options.test_window {
        return test_window::run(&title);
    }
    if let Some((cfg, log_dir, page)) = options.ui_window {
        return ui_linux::run(&cfg, &log_dir, &page);
    }

    let legacy = if !options.custom_config {
        options
            .config_path
            .parent()
            .and_then(|p| p.parent())
            .map(|root| root.join("SplitScreen").join("config.json"))
    } else {
        None
    };
    let migrated_legacy = legacy
        .as_deref()
        .is_some_and(|l| ConfigStore::migrate_legacy_config(&options.config_path, l));

    let sys_lang = std::env::var("LANG")
        .or_else(|_| std::env::var("LC_ALL"))
        .unwrap_or_else(|_| "fr".to_string());
    let lang_hint = ConfigStore::peek_language(&options.config_path);
    l::init(lang_hint.as_deref(), sys_lang.split(['_', '.', ':']).next().unwrap_or("fr"));

    let Some(lock) = single_instance::acquire() else {
        if options.startup {
            return 0;
        }
        if options.custom_config && !options.ui && !options.editor {
            return 2;
        }
        return if single_instance::send(if options.editor { "editor" } else { "open" }) {
            0
        } else {
            1
        };
    };

    Log::init(options.log_dir.to_string_lossy().into_owned());
    Log::set_verbose(options.verbose);
    Log::info(&format!(
        "Démarrage Sector {} (Linux, config={})",
        env!("CARGO_PKG_VERSION"),
        options.config_path.display()
    ));
    if migrated_legacy {
        Log::info("Réglages migrés depuis l'ancien dossier SplitScreen.");
    }

    let (sig_read_fd, sig_write_fd) = match setup_signal_pipe() {
        Ok(fds) => fds,
        Err(e) => {
            Log::error(&e);
            return 3;
        }
    };

    let listener = match single_instance::bind_listener(lock.sock_path()) {
        Ok(l) => l,
        Err(e) => {
            Log::error(&format!("Socket instance unique : {e}"));
            return 3;
        }
    };

    let (wake_read_fd, wake_write_fd) = match create_nonblocking_pipe() {
        Ok(fds) => fds,
        Err(e) => {
            Log::error(&e);
            return 3;
        }
    };

    let mut backend = match connect_backend(wake_write_fd) {
        Ok(Some(b)) => b,
        Ok(None) => {
            // SAFETY: Fermeture propre des tubes avant sortie attendue (ex: session GNOME à rouvrir).
            unsafe {
                libc::close(wake_read_fd);
                libc::close(wake_write_fd);
                libc::close(sig_read_fd);
                libc::close(sig_write_fd);
            }
            Log::info("Arrêt.");
            return 3;
        }
        Err(e) => {
            Log::error(&e);
            eprintln!("Sector : {e}");
            unsafe {
                libc::close(wake_read_fd);
                libc::close(wake_write_fd);
                libc::close(sig_read_fd);
                libc::close(sig_write_fd);
            }
            return 3;
        }
    };

    let first_run = !options.config_path.exists();
    let loaded = ConfigStore::load(&options.config_path);
    for w in &loaded.warnings {
        Log::warn(&format!("Configuration : {w}"));
    }

    let mut engine = match &backend {
        LinuxBackend::X11(p) => ZoneEngine::new(loaded.config, p.as_ref()),
        LinuxBackend::KWin(p) => ZoneEngine::new(loaded.config, p),
        LinuxBackend::Gnome(p) => ZoneEngine::new(loaded.config, p),
    };
    let mut hotkeys = HotkeyManager::new();
    match &mut backend {
        LinuxBackend::X11(p) => engine.start(p.as_mut()),
        LinuxBackend::KWin(p) => engine.start(p),
        LinuxBackend::Gnome(p) => engine.start(p),
    }

    if loaded.migrated {
        let _ = ConfigStore::save(&options.config_path, &engine.config);
    }

    let problems = match &mut backend {
        LinuxBackend::X11(p) => hotkeys.register_all(p.as_mut(), &engine.config),
        LinuxBackend::KWin(p) => hotkeys.register_all(p, &engine.config),
        LinuxBackend::Gnome(p) => hotkeys.register_all(p, &engine.config),
    };
    if !problems.is_empty() {
        let preview = problems.iter().take(4).cloned().collect::<Vec<_>>().join("\n");
        notify(&l::t("Raccourcis"), &preview, &mut backend, &engine);
    } else if first_run {
        notify(
            &l::t("Sector est actif"),
            &l::f(
                "{0}+Espace : voir les zones · +PgSuiv : changer de disposition · clic droit sur l'icône : menu.",
                &[&HotkeyLabels::display(DefaultHotkeys::MOD, None)],
            ),
            &mut backend,
            &engine,
        );
    }
    autostart::refresh();

    let mut ui_child: Option<Child> = None;
    if options.editor
        || Startup::opens_window(
            options.ui,
            options.startup,
            options.custom_config,
            options.editor,
            engine.config.start_minimized,
        )
    {
        let page = if options.editor { "screens" } else { "home" };
        spawn_ui(&mut ui_child, &options.config_path, &options.log_dir, page);
    }

    let mut exiting = false;
    while !exiting {
        let mut fds = vec![
            libc::pollfd {
                fd: listener.as_raw_fd(),
                events: libc::POLLIN,
                revents: 0,
            },
            libc::pollfd {
                fd: sig_read_fd,
                events: libc::POLLIN,
                revents: 0,
            },
        ];
        let third_fd = backend.raw_fd().unwrap_or(wake_read_fd);
        let is_x11 = backend.raw_fd().is_some();
        fds.push(libc::pollfd {
            fd: third_fd,
            events: libc::POLLIN,
            revents: 0,
        });

        let timeout_ms: i32 = match backend.next_deadline() {
            Some(at) => {
                let rem = at.saturating_duration_since(Instant::now());
                rem.as_millis().min(i32::MAX as u128) as i32
            }
            None => -1,
        };

        // SAFETY: `fds` est un vecteur valide pendant toute la durée de `poll`.
        let rc = unsafe { libc::poll(fds.as_mut_ptr(), fds.len() as libc::nfds_t, timeout_ms) };
        if rc < 0 {
            let err = std::io::Error::last_os_error();
            if err.raw_os_error() == Some(libc::EINTR) {
                continue;
            }
            Log::warn(&format!("poll : {err}"));
            break;
        }

        if fds[1].revents & libc::POLLIN != 0 {
            break;
        }
        if is_x11 && (fds[2].revents & (libc::POLLERR | libc::POLLHUP) != 0) {
            Log::info("Serveur X11 fermé.");
            break;
        }
        if !is_x11 && (fds[2].revents & libc::POLLIN != 0) {
            drain_pipe(wake_read_fd);
        }
        if backend.compositor_gone() {
            Log::info("Compositeur Wayland fermé.");
            break;
        }

        if fds[0].revents & libc::POLLIN != 0 {
            for cmd in single_instance::accept_commands(&listener) {
                match cmd.as_str() {
                    "exit" => {
                        exiting = true;
                    }
                    "open" => spawn_ui(&mut ui_child, &options.config_path, &options.log_dir, "home"),
                    "editor" => spawn_ui(&mut ui_child, &options.config_path, &options.log_dir, "screens"),
                    _ => {}
                }
            }
        }

        if exiting {
            break;
        }

        backend.as_dispatch(&mut engine, &mut hotkeys);
        for ev in engine.drain_events() {
            match ev {
                EngineEvent::Notify(msg) => notify("Sector", &msg, &mut backend, &engine),
                EngineEvent::ConfigChanged => {
                    let _ = ConfigStore::save(&options.config_path, &engine.config);
                }
                EngineEvent::SwapModeChanged(on) => match &mut backend {
                    LinuxBackend::X11(p) => hotkeys.set_swap_keys(p.as_mut(), on),
                    LinuxBackend::KWin(p) => hotkeys.set_swap_keys(p, on),
                    LinuxBackend::Gnome(p) => hotkeys.set_swap_keys(p, on),
                },
                EngineEvent::StateChanged | EngineEvent::SnapshotRestored(_) => {}
            }
        }
    }

    if let Some(mut c) = ui_child.take() {
        let _ = c.kill();
        let _ = c.wait();
    }

    match &mut backend {
        LinuxBackend::X11(p) => {
            engine.set_paused(true, p.as_mut());
            engine.release_windows(p.as_mut());
            hotkeys.dispose(p.as_mut());
        }
        LinuxBackend::KWin(p) => {
            engine.set_paused(true, p);
            engine.release_windows(p);
            hotkeys.dispose(p);
        }
        LinuxBackend::Gnome(p) => {
            engine.set_paused(true, p);
            engine.release_windows(p);
            hotkeys.dispose(p);
        }
    }
    backend.shutdown();
    let _ = backend.drain_events();
    SIG_WRITE_FD.store(-1, Ordering::Relaxed);
    // SAFETY: Fermeture des descripteurs des tubes internes.
    unsafe {
        libc::close(wake_read_fd);
        libc::close(wake_write_fd);
        libc::close(sig_read_fd);
        libc::close(sig_write_fd);
    }
    Log::info("Arrêt.");
    0
}
