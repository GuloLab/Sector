use crate::log::Log;
use crate::platform::{Platform, PlatformFeatures};
use sector_core::{AppConfig, Direction, Host, HostOs, Hotkey, HotkeyAction, HotkeyLabels, KeyModifiers, ReservedShortcuts};
use std::collections::{BTreeMap, HashMap};

const SNAPSHOT_BASE: i32 = 1000;
const WALLPAPER_BASE: i32 = 1500;
const SWAP_BASE: i32 = 900;
const PROBE_ID: i32 = 1999;

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum HotkeyResolution {
    Action(HotkeyAction),
    Snapshot(String),
    Wallpaper(String),
    SwapDir(Direction),
    SwapCancel,
    None,
}

#[derive(Debug, Default)]
pub struct HotkeyManager {
    actions: HashMap<i32, HotkeyAction>,
    snapshots: HashMap<i32, (Hotkey, String)>,
    wallpapers: HashMap<i32, (Hotkey, String)>,
    registered: Vec<i32>,
    swap_ids: Vec<i32>,
    pub effective: BTreeMap<HotkeyAction, String>,
    pub problems: BTreeMap<HotkeyAction, String>,
    pub snapshot_problems: HashMap<String, String>,
    pub wallpaper_problems: HashMap<String, String>,
    pub suspended: bool,
}

impl HotkeyManager {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn suspend(&mut self, platform: &mut impl Platform) {
        self.unregister_all(platform, true);
        self.suspended = true;
    }

    pub fn is_available(&self, platform: &mut impl Platform, hk: Hotkey) -> bool {
        let text = hk.to_string();
        if !self.suspended
            && (self.effective.values().any(|v| v == &text)
                || self.snapshots.values().any(|(k, _)| *k == hk)
                || self.wallpapers.values().any(|(k, _)| *k == hk))
        {
            return true;
        }
        let ok = platform.register_hotkey(PROBE_ID, hk);
        if ok {
            platform.unregister_hotkey(PROBE_ID);
        }
        ok
    }

    pub fn register_all(&mut self, platform: &mut impl Platform, cfg: &AppConfig) -> Vec<String> {
        self.unregister_all(platform, false);
        self.suspended = false;
        let mut problems = Vec::new();
        let mut id = 1;
        for (&action, text) in &cfg.hotkeys {
            if text.is_empty() {
                continue;
            }
            let Some(hk) = Hotkey::parse(Some(text)) else {
                continue;
            };
            if ReservedShortcuts::contains(hk, None) {
                let windows = Host::current() == HostOs::Windows;
                problems.push(if windows {
                    sector_core::l::f(
                        "{0} : « {1} » est un raccourci de Windows.",
                        &[&HotkeyLabels::for_action(action), &hk.label(None)],
                    )
                } else {
                    sector_core::l::f(
                        "{0} : « {1} » est un raccourci du système.",
                        &[&HotkeyLabels::for_action(action), &hk.label(None)],
                    )
                });
                self.problems.insert(
                    action,
                    if windows {
                        sector_core::l::t("réservé par Windows")
                    } else {
                        sector_core::l::t("réservé par le système")
                    },
                );
            }
            if self.try_register(platform, id, hk) {
                self.actions.insert(id, action);
                self.effective.insert(action, hk.to_string());
            } else {
                let fb = hk.fallback();
                if fb != hk && self.try_register(platform, id, fb) {
                    self.actions.insert(id, action);
                    self.effective.insert(action, fb.to_string());
                    problems.push(sector_core::l::f(
                        "{0} : « {1} » déjà pris, remplacé par « {2} ».",
                        &[&HotkeyLabels::for_action(action), &hk.label(None), &fb.label(None)],
                    ));
                    self.problems.insert(
                        action,
                        sector_core::l::f("déjà pris : remplacé par {0}", &[&fb.label(None)]),
                    );
                } else {
                    problems.push(sector_core::l::f(
                        "{0} : « {1} » déjà pris par une autre application (désactivé).",
                        &[&HotkeyLabels::for_action(action), &hk.label(None)],
                    ));
                    self.problems
                        .insert(action, sector_core::l::t("déjà pris par une autre application"));
                }
            }
            id += 1;
        }
        let mut sid = SNAPSHOT_BASE;
        for s in &cfg.snapshots {
            if let Some(hk) = Hotkey::parse(s.hotkey.as_deref()) {
                if self.try_register(platform, sid, hk) {
                    self.snapshots.insert(sid, (hk, s.name.clone()));
                } else {
                    problems.push(sector_core::l::f(
                        "Instantané « {0} » : « {1} » déjà pris.",
                        &[&s.name, &hk.label(None)],
                    ));
                    self.snapshot_problems.insert(
                        s.name.to_lowercase(),
                        sector_core::l::t("déjà pris par une autre application"),
                    );
                }
                sid += 1;
            }
        }
        if cfg.wallpaper.enabled && platform.features().contains(PlatformFeatures::WALLPAPER) {
            let mut wid = WALLPAPER_BASE;
            let entries: Vec<(String, Option<&str>)> = std::iter::once((String::new(), cfg.wallpaper.next_hotkey.as_deref()))
                .chain(cfg.wallpaper.profiles.iter().map(|p| (p.name.clone(), p.hotkey.as_deref())))
                .collect();
            for (name, text) in entries {
                if let Some(hk) = Hotkey::parse(text) {
                    if self.try_register(platform, wid, hk) {
                        self.wallpapers.insert(wid, (hk, name));
                    } else {
                        problems.push(sector_core::l::f(
                            "Fond d'écran : « {0} » déjà pris.",
                            &[&hk.label(None)],
                        ));
                        self.wallpaper_problems.insert(
                            name.to_lowercase(),
                            sector_core::l::t("déjà pris par une autre application"),
                        );
                    }
                    wid += 1;
                }
            }
        }
        for p in &problems {
            Log::warn(&format!("Raccourci : {p}"));
        }
        if Log::verbose() {
            let summary = self
                .actions
                .iter()
                .map(|(k, a)| format!("{a:?}={k}"))
                .collect::<Vec<_>>()
                .join(" ");
            Log::debug(&format!("Identifiants des raccourcis : {summary} SwapLeft={SWAP_BASE}"));
        }
        problems
    }

    pub fn resolve(&self, id: i32) -> HotkeyResolution {
        if let Some(&a) = self.actions.get(&id) {
            return HotkeyResolution::Action(a);
        }
        if let Some((_, name)) = self.snapshots.get(&id) {
            return HotkeyResolution::Snapshot(name.clone());
        }
        if let Some((_, profile)) = self.wallpapers.get(&id) {
            return HotkeyResolution::Wallpaper(profile.clone());
        }
        if (SWAP_BASE..SWAP_BASE + 5).contains(&id) {
            return match id - SWAP_BASE {
                0 => HotkeyResolution::SwapDir(Direction::Left),
                1 => HotkeyResolution::SwapDir(Direction::Up),
                2 => HotkeyResolution::SwapDir(Direction::Right),
                3 => HotkeyResolution::SwapDir(Direction::Down),
                _ => HotkeyResolution::SwapCancel,
            };
        }
        HotkeyResolution::None
    }

    pub fn set_swap_keys(&mut self, platform: &mut impl Platform, on: bool) {
        for id in self.swap_ids.drain(..) {
            platform.unregister_hotkey(id);
        }
        if !on {
            return;
        }
        let vks = [0x25, 0x26, 0x27, 0x28, 0x1B];
        for (i, &vk) in vks.iter().enumerate() {
            let id = SWAP_BASE + i as i32;
            if platform.register_hotkey(id, Hotkey::new(KeyModifiers::NONE, vk)) {
                self.swap_ids.push(id);
            }
        }
    }

    pub fn unregister_all(&mut self, platform: &mut impl Platform, keep_status: bool) {
        for id in self.registered.drain(..) {
            platform.unregister_hotkey(id);
        }
        self.actions.clear();
        if keep_status {
            return;
        }
        self.snapshots.clear();
        self.wallpapers.clear();
        self.wallpaper_problems.clear();
        self.effective.clear();
        self.problems.clear();
        self.snapshot_problems.clear();
    }

    pub fn dispose(&mut self, platform: &mut impl Platform) {
        self.set_swap_keys(platform, false);
        self.unregister_all(platform, false);
    }

    fn try_register(&mut self, platform: &mut impl Platform, id: i32, hk: Hotkey) -> bool {
        let ok = platform.register_hotkey(id, hk);
        if ok {
            self.registered.push(id);
        }
        ok
    }
}
