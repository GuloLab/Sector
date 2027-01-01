use crate::hotkey_manager::HotkeyManager;
use crate::log::Log;
use crate::platform::{AppHost, Platform, PlatformFeatures};
use crate::zone_engine::{MonitorState, ZoneEngine};
use sector_core::{
    DefaultHotkeys, Hotkey, HotkeyAction, HotkeyConflicts, HotkeyLabels, LayoutDefinition,
    LayoutOps, MaximizeMode, NormRect, RuleLogic, RuleMatcher, Snapshot, SnapshotOps,
    WallpaperLogic, WallpaperProfile, WallpaperSurface, WallpaperTrigger, WindowFilter, WindowRule,
};
use std::path::Path;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct OpenWindow {
    pub handle: isize,
    pub process: String,
    pub class_name: String,
    pub title: String,
}

impl std::fmt::Display for OpenWindow {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        if self.title.chars().count() > 70 {
            let cut: String = self.title.chars().take(70).collect();
            write!(f, "{} — {cut}…", self.process)
        } else {
            write!(f, "{} — {}", self.process, self.title)
        }
    }
}

pub struct AppCommands;

impl AppCommands {
    fn commit(engine: &mut ZoneEngine, platform: &mut impl Platform, host: &mut impl AppHost) {
        host.save_config(&engine.config);
        engine.raise_state_changed(platform);
    }

    fn commit_wallpaper_keys(
        engine: &mut ZoneEngine,
        hotkeys: &mut HotkeyManager,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
    ) {
        host.save_config(&engine.config);
        hotkeys.register_all(platform, &engine.config);
        engine.raise_state_changed(platform);
    }

    pub fn set_paused(engine: &mut ZoneEngine, platform: &mut impl Platform, paused: bool) {
        engine.set_paused(paused, platform);
    }

    pub fn set_maximize_mode(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        mode: MaximizeMode,
    ) {
        if engine.config.maximize_mode == mode {
            return;
        }
        engine.config.maximize_mode = mode;
        host.save_config(&engine.config);
        engine.apply_config_change(platform);
    }

    pub fn show_caption_button_for(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        process: &str,
    ) {
        engine
            .config
            .caption_button_hidden_for
            .retain(|p| !p.eq_ignore_ascii_case(process));
        Self::commit(engine, platform, host);
    }

    pub fn maximize_modes(platform: &impl Platform) -> Vec<(MaximizeMode, String)> {
        if platform.features().contains(PlatformFeatures::CAPTION_BUTTON) {
            vec![
                (
                    MaximizeMode::Button,
                    sector_core::l::t("Agrandir = écran entier ; bouton « Agrandir dans la zone » ajouté à côté"),
                ),
                (
                    MaximizeMode::Native,
                    sector_core::l::t("Agrandir = dans la zone (sans bouton supplémentaire)"),
                ),
                (
                    MaximizeMode::Off,
                    sector_core::l::t("Agrandir = écran entier (sans bouton supplémentaire)"),
                ),
            ]
        } else {
            vec![
                (MaximizeMode::Button, sector_core::l::t("Agrandir = écran entier")),
                (MaximizeMode::Native, sector_core::l::t("Agrandir = dans la zone")),
            ]
        }
    }

    pub fn set_gap(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        gap: i32,
    ) {
        let g = gap.clamp(0, 100);
        if engine.config.gap == g {
            return;
        }
        engine.config.gap = g;
        host.save_config(&engine.config);
        engine.apply_config_change(platform);
    }

    pub fn set_drag_modifier(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        key: &str,
    ) {
        engine.config.drag_modifier = key.to_string();
        Self::commit(engine, platform, host);
    }

    pub fn set_fullscreen_in_zone(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        on: bool,
    ) {
        engine.config.fullscreen_in_zone = on;
        Self::commit(engine, platform, host);
    }

    pub fn set_resnap_on_display_change(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        on: bool,
    ) {
        engine.config.resnap_on_display_change = on;
        Self::commit(engine, platform, host);
    }

    pub fn set_start_minimized(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        on: bool,
    ) {
        engine.config.start_minimized = on;
        Self::commit(engine, platform, host);
    }

    pub fn set_check_updates(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        on: bool,
    ) {
        engine.config.check_updates = on;
        Self::commit(engine, platform, host);
    }

    pub fn set_language(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        code: &str,
    ) {
        engine.config.language = code.to_string();
        Self::commit(engine, platform, host);
    }

    // ── Écrans & dispositions ──

    pub fn set_default_layout(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        id: &str,
    ) {
        if engine.config.find_layout(id).is_none() {
            return;
        }
        engine.config.default_layout_id = id.to_string();
        Self::commit(engine, platform, host);
    }

    pub fn duplicate_layout(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        id: &str,
    ) -> Option<LayoutDefinition> {
        let copy = LayoutOps::duplicate(&mut engine.config, id)?;
        Self::commit(engine, platform, host);
        Some(copy)
    }

    pub fn rename_layout(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        id: &str,
        name: &str,
    ) -> bool {
        if !LayoutOps::rename(&mut engine.config, id, name) {
            return false;
        }
        host.save_config(&engine.config);
        engine.apply_config_change(platform);
        true
    }

    pub fn save_layout(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        ms: &MonitorState,
        id: Option<&str>,
        name: &str,
        zones: Vec<NormRect>,
    ) -> (Vec<String>, String) {
        let (errors, new_id) = LayoutOps::save_layout(&mut engine.config, id, name, zones);
        if errors.is_empty() {
            engine.set_layout(platform, ms, &new_id);
            host.save_config(&engine.config);
        }
        (errors, new_id)
    }

    pub fn delete_layout(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        id: &str,
    ) {
        LayoutOps::remove(&mut engine.config, id);
        host.save_config(&engine.config);
        engine.apply_config_change(platform);
    }

    // ── Raccourcis ──

    pub fn hotkey_conflicts_for(
        engine: &ZoneEngine,
        hotkeys: &HotkeyManager,
        platform: &mut impl Platform,
        hk: Hotkey,
        action: Option<HotkeyAction>,
        snapshot: Option<&str>,
        wallpaper: Option<&str>,
    ) -> Vec<String> {
        let mut list = HotkeyConflicts::find(&engine.config, hk, action, snapshot, None, wallpaper);
        let unchanged = if let Some(a) = action {
            Hotkey::parse(engine.config.hotkeys.get(&a).map(String::as_str)) == Some(hk)
        } else if let Some(wp) = wallpaper {
            let cur = Self::wallpaper_hotkey(engine, wp);
            Hotkey::parse(cur.as_deref()) == Some(hk)
        } else if let Some(name) = snapshot {
            engine
                .config
                .snapshots
                .iter()
                .find(|s| s.name == name)
                .and_then(|s| Hotkey::parse(s.hotkey.as_deref()))
                == Some(hk)
        } else {
            false
        };
        if list.is_empty() && !unchanged && !hotkeys.is_available(platform, hk) {
            list.push(sector_core::l::f(
                "« {0} » est déjà utilisé par une autre application.",
                &[&hk.label(None)],
            ));
        }
        list
    }

    pub fn set_hotkey(
        engine: &mut ZoneEngine,
        hotkeys: &mut HotkeyManager,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        action: HotkeyAction,
        text: &str,
    ) {
        engine.config.hotkeys.insert(action, text.to_string());
        Self::commit_wallpaper_keys(engine, hotkeys, platform, host);
    }

    pub fn reset_all_hotkeys(
        engine: &mut ZoneEngine,
        hotkeys: &mut HotkeyManager,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
    ) {
        engine.config.hotkeys = DefaultHotkeys::create();
        Self::commit_wallpaper_keys(engine, hotkeys, platform, host);
    }

    // ── Règles ──

    pub fn open_windows(platform: &impl Platform) -> Vec<OpenWindow> {
        platform
            .windows_z_order()
            .into_iter()
            .filter_map(|h| {
                let f = platform.facts(h);
                if f.process_name.is_empty() || f.title.trim().is_empty() {
                    return None;
                }
                if !WindowFilter::is_manageable(&f, &[]) {
                    return None;
                }
                Some(OpenWindow {
                    handle: h,
                    process: f.process_name,
                    class_name: f.class_name,
                    title: f.title,
                })
            })
            .collect()
    }

    pub fn matching_windows(platform: &impl Platform, rule: &WindowRule) -> Vec<OpenWindow> {
        let rules = [rule.clone()];
        Self::open_windows(platform)
            .into_iter()
            .filter(|w| RuleMatcher::match_rule(&rules, &w.process, &w.class_name, &w.title).is_some())
            .collect()
    }

    pub fn add_rule(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        rule: WindowRule,
    ) {
        engine.config.rules.push(rule);
        Self::commit(engine, platform, host);
    }

    pub fn add_ignored_process(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        process: &str,
    ) -> bool {
        let p = RuleLogic::normalize_process(process, None);
        if p.is_empty() || p.contains(['\\', '/', ':']) {
            return false;
        }
        if engine
            .config
            .ignored_processes
            .iter()
            .any(|x| x.eq_ignore_ascii_case(&p))
        {
            return true;
        }
        engine.config.ignored_processes.push(p);
        engine.forget_ignored(platform);
        Self::commit(engine, platform, host);
        true
    }

    pub fn remove_ignored_process(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        process: &str,
    ) {
        engine
            .config
            .ignored_processes
            .retain(|p| !p.eq_ignore_ascii_case(process));
        Self::commit(engine, platform, host);
    }

    // ── Espaces de travail ──

    pub fn save_snapshot(
        engine: &mut ZoneEngine,
        hotkeys: &mut HotkeyManager,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        name: &str,
        hotkey: Option<&str>,
    ) -> Snapshot {
        let mut snap = engine.capture_snapshot(platform, name.trim());
        snap.hotkey = Hotkey::parse(hotkey).map(|h| h.to_string());
        SnapshotOps::add_or_replace(&mut engine.config, snap.clone());
        Self::commit_wallpaper_keys(engine, hotkeys, platform, host);
        engine.show_message(
            platform,
            &sector_core::l::f(
                "Espace « {0} » enregistré ({1} fenêtres)",
                &[&snap.name, &snap.entries.len()],
            ),
        );
        snap
    }

    pub fn delete_snapshot(
        engine: &mut ZoneEngine,
        hotkeys: &mut HotkeyManager,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        name: &str,
    ) {
        engine.config.snapshots.retain(|s| s.name != name);
        Self::commit_wallpaper_keys(engine, hotkeys, platform, host);
    }

    // ── Fonds d'écran ──

    pub fn wallpaper_hotkey(engine: &ZoneEngine, profile: &str) -> Option<String> {
        if profile.is_empty() {
            engine.config.wallpaper.next_hotkey.clone()
        } else {
            engine
                .config
                .wallpaper
                .profiles
                .iter()
                .find(|p| p.name == profile)
                .and_then(|p| p.hotkey.clone())
        }
    }

    pub fn set_wallpaper_enabled(
        engine: &mut ZoneEngine,
        hotkeys: &mut HotkeyManager,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        on: bool,
    ) {
        engine.config.wallpaper.enabled = on;
        Self::commit_wallpaper_keys(engine, hotkeys, platform, host);
    }

    pub fn select_wallpaper_profile(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        name: &str,
    ) {
        if engine.config.wallpaper.profiles.iter().all(|p| p.name != name)
            || engine.config.wallpaper.active().map(|p| p.name.as_str()) == Some(name)
        {
            return;
        }
        engine.config.wallpaper.active_profile = name.to_string();
        Self::commit(engine, platform, host);
    }

    pub fn add_wallpaper_profile(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        profile: WallpaperProfile,
        name: &str,
    ) {
        let free = WallpaperLogic::free_name(&engine.config.wallpaper, name.trim());
        let copy = WallpaperProfile {
            name: free.clone(),
            hotkey: None,
            surfaces: profile.surfaces,
        };
        engine.config.wallpaper.profiles.push(copy);
        engine.config.wallpaper.active_profile = free;
        Self::commit(engine, platform, host);
    }

    pub fn edit_wallpaper_triggers(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        change: impl FnOnce(&mut Vec<WallpaperTrigger>),
    ) {
        change(&mut engine.config.wallpaper.triggers);
        Self::commit(engine, platform, host);
    }

    pub fn edit_wallpaper(
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
        host: &mut impl AppHost,
        screens: &[String],
        extend: bool,
        mut change: impl FnMut(&mut WallpaperSurface),
    ) {
        if screens.is_empty() {
            return;
        }
        let present: Vec<String> = engine
            .monitor_states()
            .iter()
            .map(|m| m.info.id.clone())
            .collect();
        let Some(profile) = engine.config.wallpaper.active_mut() else {
            return;
        };
        let mut models = Vec::with_capacity(screens.len());
        for id in screens {
            let mut m = WallpaperLogic::surface_of(profile, id)
                .cloned()
                .unwrap_or_default()
                .for_monitors(Vec::new());
            change(&mut m);
            models.push((id.clone(), m));
        }
        let all_same = models
            .iter()
            .map(|(_, m)| serde_json::to_string(m).unwrap_or_default())
            .collect::<std::collections::HashSet<_>>()
            .len()
            == 1;
        if extend || all_same {
            let first = models[0].1.clone();
            WallpaperLogic::assign(profile, screens, &present, &first, extend);
        } else {
            for (id, m) in models {
                WallpaperLogic::assign(profile, &[id], &present, &m, false);
            }
        }
        Self::commit(engine, platform, host);
    }

    pub fn open_config_file(host: &mut impl AppHost, config: &sector_core::AppConfig) {
        let path = host.config_path().to_string();
        if !Path::new(&path).exists() {
            host.save_config(config);
        }
        host.open_path(&path);
    }

    pub fn open_logs(host: &mut impl AppHost) {
        let dir = Log::directory();
        host.open_path(&dir);
    }

    pub fn help_text(engine: &ZoneEngine, hotkeys: &HotkeyManager, platform: &impl Platform) -> String {
        let k = |a: HotkeyAction| -> String {
            match hotkeys.effective.get(&a) {
                Some(s) if !s.is_empty() => HotkeyLabels::display(s, None),
                _ => sector_core::l::t("(désactivé)"),
            }
        };
        let mut s = String::new();
        s.push_str(&sector_core::l::f("{0}\tfenêtre active : écran entier ↔ sa zone\n", &[&k(HotkeyAction::ZoomWindow)]));
        s.push_str(&sector_core::l::f("{0}\técran entier ↔ zones (tout l'écran)\n", &[&k(HotkeyAction::ToggleZones)]));
        s.push_str(&sector_core::l::f("{0} / Up / Right / Down\tenvoyer dans la zone voisine\n", &[&k(HotkeyAction::MoveLeft)]));
        s.push_str(&sector_core::l::f("{0} … 9\tenvoyer dans la zone n°\n", &[&k(HotkeyAction::SendToZone1)]));
        s.push_str(&sector_core::l::f("{0} puis flèche\téchanger avec la zone voisine\n", &[&k(HotkeyAction::SwapStart)]));
        s.push_str(&sector_core::l::f("{0} / PageUp\tdisposition suivante / précédente\n", &[&k(HotkeyAction::NextLayout)]));
        s.push_str(&sector_core::l::f("{0}\tfenêtre suivante de la zone\n", &[&k(HotkeyAction::CycleStack)]));
        s.push_str(&sector_core::l::f("{0}\tafficher les zones et leurs numéros\n", &[&k(HotkeyAction::ShowZones)]));
        s.push_str(&sector_core::l::f("{0}\tfenêtre active : agrandir dans sa zone ↔ taille libre\n\n", &[&k(HotkeyAction::MaximizeInZone)]));
        s.push_str(&sector_core::l::f("Glisser une fenêtre en maintenant {0} : déposer dans une zone\n", &[&engine.config.drag_modifier]));
        s.push_str(&sector_core::l::f("{0}+Ctrl pendant le glisser : étendre sur plusieurs zones\n", &[&engine.config.drag_modifier]));
        let has_cap = platform.features().contains(PlatformFeatures::CAPTION_BUTTON);
        match engine.config.maximize_mode {
            MaximizeMode::Native if !has_cap => {
                s.push_str(&sector_core::l::t("Agrandir (bouton, double-clic) : la fenêtre remplit seulement sa zone.\n"));
            }
            MaximizeMode::Button if has_cap => {
                s.push_str(&sector_core::l::t("Bouton à gauche de Réduire : agrandir dans la zone ; Agrandir (bouton, double-clic, Win+↑) : écran entier.\n"));
            }
            MaximizeMode::Native => {
                s.push_str(&sector_core::l::t("Agrandir (bouton, double-clic, Win+↑) : la fenêtre remplit seulement sa zone.\n"));
            }
            _ => {}
        }
        if engine.config.fullscreen_in_zone && platform.features().contains(PlatformFeatures::FULLSCREEN_IN_ZONE) {
            s.push_str(&sector_core::l::t("F11 (plein écran) : la fenêtre remplit seulement sa zone."));
        }
        s
    }
}
