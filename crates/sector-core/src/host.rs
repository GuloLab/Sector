use crate::hotkeys::Hotkey;
use std::collections::HashSet;
use std::sync::LazyLock;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum HostOs {
    Windows,
    MacOS,
    Linux,
}

pub struct Host;

impl Host {
    pub fn current() -> HostOs {
        if cfg!(target_os = "windows") {
            HostOs::Windows
        } else if cfg!(target_os = "macos") {
            HostOs::MacOS
        } else {
            HostOs::Linux
        }
    }

    /// Nom affiché de la touche enregistrée sous le nom « Win ».
    pub fn win_key(os: Option<HostOs>) -> &'static str {
        match os.unwrap_or_else(Self::current) {
            HostOs::MacOS => "Cmd",
            HostOs::Linux => "Super",
            HostOs::Windows => "Win",
        }
    }
}

/// Raccourcis réservés par le système, dans la forme enregistrée (« Win » = ⌘ sur macOS, Super sur Linux).
pub struct ReservedShortcuts;

fn parse_set(combos: &[&str]) -> HashSet<Hotkey> {
    combos.iter().filter_map(|c| Hotkey::parse(Some(c))).collect()
}

static MACOS: LazyLock<HashSet<Hotkey>> = LazyLock::new(|| {
    parse_set(&[
        "Win+Tab", "Shift+Win+Tab", "Win+Space", "Ctrl+Win+Space", "Alt+Win+Escape",
        "Ctrl+Win+Q", "Ctrl+Win+F", "Shift+Win+3", "Shift+Win+4", "Shift+Win+5",
        "Ctrl+Left", "Ctrl+Right", "Ctrl+Up", "Ctrl+Down",
    ])
});

static LINUX: LazyLock<HashSet<Hotkey>> = LazyLock::new(|| {
    let mut s = parse_set(&[
        "Alt+Tab", "Shift+Alt+Tab", "Win+Tab", "Shift+Win+Tab", "Ctrl+Alt+Tab",
        "Ctrl+Alt+Delete", "Alt+F4", "Win+L",
    ]);
    for n in 1..=12 {
        if let Some(hk) = Hotkey::parse(Some(&format!("Ctrl+Alt+F{n}"))) {
            s.insert(hk);
        }
    }
    s
});

impl ReservedShortcuts {
    pub fn contains(h: Hotkey, os: Option<HostOs>) -> bool {
        match os.unwrap_or_else(Host::current) {
            HostOs::MacOS => MACOS.contains(&h),
            HostOs::Linux => LINUX.contains(&h),
            HostOs::Windows => Hotkey::is_known_windows_shortcut(h),
        }
    }
}
