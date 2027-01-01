use crate::log::Log;
use crate::platform::{DesktopBackground, Platform, TimerId};
use crate::zone_engine::ZoneEngine;
use chrono::{DateTime, Local, NaiveDate, Utc};
use sector_core::{
    MonitorIds, WallpaperCursor, WallpaperFile, WallpaperLogic, WallpaperMoment, WallpaperOnline,
    WallpaperPlan, WallpaperProfile, WallpaperScreen, WallpaperShow, WallpaperSlideshow,
    WallpaperSlot, WallpaperSource, WallpaperSurface,
};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
struct Shown {
    file: String,
    key: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Current {
    file: String,
    since: DateTime<Utc>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Online {
    file: String,
    day: NaiveDate,
    title: String,
    credit: String,
    problem: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
struct State {
    original: Option<DesktopBackground>,
    shown: HashMap<String, Shown>,
    released: bool,
    slots: HashMap<String, Current>,
    cursors: HashMap<String, WallpaperCursor>,
    paused: bool,
    workspace: Option<String>,
    moment: Option<String>,
    online: HashMap<String, Online>,
}

pub struct WallpaperService {
    state_path: PathBuf,
    folder: PathBuf,
    state: State,
    wanted: String,
    settings: String,
    rules: Option<String>,
    last_try: Option<DateTime<Utc>>,
    not_before: Option<DateTime<Utc>>,
    step: i32,
    starting: bool,
    history: HashMap<String, (Vec<String>, usize)>,
    sizes: HashMap<String, (i32, i32)>,
    bad: HashSet<String>,
    told: HashSet<String>,
    retry: HashMap<String, DateTime<Utc>>,
    pub problems: HashMap<String, String>,
    pub pictures_dir: String,
    pub now_override: Option<DateTime<Utc>>,
    stop_flag: Arc<AtomicBool>,
    seed_counter: i32,
}

impl WallpaperService {
    pub fn new(
        engine: &ZoneEngine,
        state_path: impl Into<PathBuf>,
        folder: impl Into<PathBuf>,
    ) -> Self {
        let state_path = state_path.into();
        let folder = folder.into();
        let state: State = fs::read_to_string(&state_path)
            .ok()
            .and_then(|s| serde_json::from_str(&s).ok())
            .unwrap_or_default();
        let settings = Self::settings_key(engine);
        let wanted = if state.original.is_none() {
            String::new()
        } else {
            "?".to_string()
        };
        Self {
            state_path,
            folder,
            state,
            wanted,
            settings,
            rules: None,
            last_try: None,
            not_before: None,
            step: 0,
            starting: true,
            history: HashMap::new(),
            sizes: HashMap::new(),
            bad: HashSet::new(),
            told: HashSet::new(),
            retry: HashMap::new(),
            problems: HashMap::new(),
            pictures_dir: String::new(),
            now_override: None,
            stop_flag: Arc::new(AtomicBool::new(false)),
            seed_counter: 1,
        }
    }

    fn now(&self) -> DateTime<Utc> {
        self.now_override.unwrap_or_else(Utc::now)
    }

    pub fn released(&self) -> bool {
        self.state.released
    }

    pub fn paused(&self) -> bool {
        self.state.paused
    }

    pub fn has_original(&self) -> bool {
        self.state.original.is_some()
    }

    pub fn set_paused(&mut self, paused: bool, engine: &mut ZoneEngine, platform: &mut impl Platform) {
        self.state.paused = paused;
        self.save_state();
        self.arm(engine, platform);
        engine.raise_state_changed(platform);
    }

    fn settings_key(engine: &ZoneEngine) -> String {
        if !engine.config.wallpaper.enabled {
            return String::new();
        }
        serde_json::to_string(&engine.config.wallpaper.active()).unwrap_or_default()
    }

    pub fn screens(engine: &ZoneEngine) -> Vec<WallpaperScreen> {
        let zones = engine
            .config
            .wallpaper
            .active()
            .is_some_and(|p| p.surfaces.iter().any(|s| s.per_zone));
        let mut mons = engine.monitor_states().to_vec();
        mons.sort_by_key(|m| !m.info.is_primary);
        mons.into_iter()
            .map(|m| WallpaperScreen {
                id: m.info.id,
                bounds: m.info.bounds,
                dpi: m.info.dpi,
                mm_width: m.info.mm_width,
                mm_height: m.info.mm_height,
                zones: zones.then_some(m.zones),
            })
            .collect()
    }

    fn wanted_key(engine: &ZoneEngine) -> String {
        if !engine.config.wallpaper.enabled {
            return String::new();
        }
        let s = Self::settings_key(engine);
        let sc = serde_json::to_string(&Self::screens(engine)).unwrap_or_default();
        let ex = engine.config.wallpaper.excluded.join("|");
        format!("{s}{sc}{ex}")
    }

    fn slot_key(profile: &str, slot: &str) -> String {
        format!("{profile}\n{slot}")
    }

    fn ours(&self, file: &str) -> bool {
        let fl = file.to_lowercase();
        let f = self.folder.to_string_lossy().to_lowercase();
        if fl.starts_with(&f) {
            return true;
        }
        if let Some(former) = self
            .folder
            .parent()
            .and_then(|p| p.parent())
            .map(|p| p.join("SplitScreen").join("wallpaper"))
            && fl.starts_with(&former.to_string_lossy().to_lowercase())
        {
            return true;
        }
        false
    }

    fn changed_outside(&self, now: &DesktopBackground) -> bool {
        now.images
            .iter()
            .any(|(id, file)| self.state.shown.contains_key(id) && !self.ours(file))
    }

    pub fn on_state_changed(&mut self, engine: &mut ZoneEngine, platform: &mut impl Platform) -> bool {
        let switched = self.follow(engine, platform, false);
        let want = Self::wanted_key(engine);
        if want == self.wanted {
            return switched;
        }
        self.wanted = want;
        self.stop_flag.store(true, Ordering::Relaxed);
        platform.stop_timer(TimerId::WallpaperDebounce);
        platform.start_timer(TimerId::WallpaperDebounce, 500);
        switched
    }

    pub fn on_snapshot_restored(&mut self, name: &str, engine: &mut ZoneEngine, platform: &mut impl Platform) -> bool {
        if !engine.config.wallpaper.enabled {
            return false;
        }
        self.state.workspace = Some(name.to_string());
        self.follow(engine, platform, true)
    }

    pub fn take_back(&mut self, engine: &mut ZoneEngine, platform: &mut impl Platform) {
        self.state.released = false;
        self.state.shown.clear();
        self.wanted = "?".to_string();
        let _ = self.on_state_changed(engine, platform);
    }

    pub fn step(&mut self, direction: i32, engine: &mut ZoneEngine, platform: &mut impl Platform) {
        if !engine.config.wallpaper.enabled || self.state.released {
            return;
        }
        self.step = direction;
        self.run_now(engine, platform);
    }

    pub fn on_background_changed(&mut self, engine: &mut ZoneEngine, platform: &mut impl Platform) {
        if !engine.config.wallpaper.enabled || self.state.released || self.state.shown.is_empty() {
            return;
        }
        if let Ok(now) = platform.read_background()
            && self.changed_outside(&now)
        {
            self.release(engine, platform);
        }
    }

    pub fn on_conditions_changed(&mut self, engine: &mut ZoneEngine, platform: &mut impl Platform) {
        if !engine.config.wallpaper.enabled {
            return;
        }
        self.follow(engine, platform, false);
        self.arm(engine, platform);
    }

    pub fn on_timer(&mut self, id: TimerId, engine: &mut ZoneEngine, platform: &mut impl Platform) {
        match id {
            TimerId::WallpaperDebounce => {
                platform.stop_timer(TimerId::WallpaperDebounce);
                self.run_now(engine, platform);
            }
            TimerId::WallpaperDue => {
                platform.stop_timer(TimerId::WallpaperDue);
                self.follow(engine, platform, false);
                self.run_now(engine, platform);
            }
            _ => {}
        }
    }

    pub fn apply_online_result(
        &mut self,
        key: &str,
        data: Result<sector_core::OnlineImage, (bool, String)>,
        engine: &mut ZoneEngine,
        platform: &mut impl Platform,
    ) {
        let now = self.now();
        let today = WallpaperOnline::day(now);
        let old = self.state.online.get(key).cloned().unwrap_or(Online {
            file: String::new(),
            day: NaiveDate::from_ymd_opt(1970, 1, 1).expect("epoch"),
            title: String::new(),
            credit: String::new(),
            problem: String::new(),
        });
        let next = match data {
            Ok(img) => {
                let online_dir = self.folder.join("en-ligne");
                let _ = fs::create_dir_all(&online_dir);
                let file = online_dir.join(format!("{}{}", uuid::Uuid::new_v4().simple(), img.extension));
                let _ = fs::write(&file, &img.data);
                let fstr = file.to_string_lossy().to_string();
                if platform.image_size(&fstr).is_some() {
                    Online {
                        file: fstr,
                        day: today,
                        title: img.title,
                        credit: img.credit,
                        problem: String::new(),
                    }
                } else {
                    Online {
                        day: today,
                        problem: sector_core::l::t(
                            "L'image reçue est illisible ou trop grande. Prochain essai demain.",
                        ),
                        ..old
                    }
                }
            }
            Err((answered, msg)) => {
                if !answered {
                    self.retry.insert(key.to_string(), now + chrono::Duration::minutes(30));
                }
                Online {
                    day: if answered { today } else { old.day },
                    problem: msg,
                    ..old
                }
            }
        };
        if engine.config.wallpaper.enabled {
            let mut used: HashSet<String> = engine
                .config
                .wallpaper
                .profiles
                .iter()
                .flat_map(|p| &p.surfaces)
                .filter_map(WallpaperOnline::key_of)
                .collect();
            used.insert(key.to_string());
            self.state.online.retain(|k, _| used.contains(k));
            self.state.online.insert(key.to_string(), next);
            self.save_state();
        }
        self.clean_online();
        self.wanted = "?".to_string();
        let _ = self.on_state_changed(engine, platform);
        engine.raise_state_changed(platform);
    }

    pub fn retry_online(&mut self, surface: &WallpaperSurface, engine: &mut ZoneEngine, platform: &mut impl Platform) {
        let Some(key) = WallpaperOnline::key_of(surface) else {
            return;
        };
        self.retry.remove(&key);
        if let Some(o) = self.state.online.get_mut(&key) {
            o.day = NaiveDate::from_ymd_opt(1970, 1, 1).expect("epoch");
        }
        self.arm(engine, platform);
    }

    pub fn pending_online_fetch(&self, engine: &ZoneEngine, platform: &impl Platform) -> Option<String> {
        if !engine.config.wallpaper.enabled || self.state.released || platform.background_locked() {
            return None;
        }
        let profile = engine.config.wallpaper.active()?;
        let now = self.now();
        let today = WallpaperOnline::day(now);
        for (surf, _) in WallpaperLogic::slots(profile, &Self::screens(engine)) {
            if let Some(key) = WallpaperOnline::key_of(&surf) {
                let due = match self.state.online.get(&key) {
                    Some(o) if o.day >= today => WallpaperOnline::next_day(now),
                    _ => self.retry.get(&key).copied().unwrap_or(now),
                };
                if due <= now {
                    return Some(key);
                }
            }
        }
        None
    }

    pub fn file_of(&self, engine: &ZoneEngine, surface: &WallpaperSurface, slot: &WallpaperSlot) -> Option<String> {
        if WallpaperOnline::is_online(surface) {
            return self.online_file(surface);
        }
        if !WallpaperLogic::rotates(surface, slot) {
            let f = WallpaperLogic::fixed(surface, slot);
            return (!f.is_empty()).then_some(f);
        }
        let active_name = engine
            .config
            .wallpaper
            .active()
            .map(|p| p.name.as_str())
            .unwrap_or("");
        let c = self.state.slots.get(&Self::slot_key(active_name, &slot.id))?;
        WallpaperShow::belongs(surface, &c.file, &self.pictures_dir).then(|| c.file.clone())
    }

    fn online_file(&self, s: &WallpaperSurface) -> Option<String> {
        let key = WallpaperOnline::key_of(s)?;
        let o = self.state.online.get(&key)?;
        (!o.file.is_empty() && Path::new(&o.file).exists()).then(|| o.file.clone())
    }

    pub fn online_status(&self, s: &WallpaperSurface) -> (String, String, String) {
        let Some(key) = WallpaperOnline::key_of(s) else {
            return (String::new(), String::new(), String::new());
        };
        match self.state.online.get(&key) {
            Some(o) => (o.title.clone(), o.credit.clone(), o.problem.clone()),
            None => (String::new(), String::new(), String::new()),
        }
    }

    fn release(&mut self, engine: &mut ZoneEngine, platform: &mut impl Platform) {
        Log::info("Fond d'écran changé hors de Sector : il n'y touche plus.");
        self.state.released = true;
        self.save_state();
        engine.raise_state_changed(platform);
    }

    fn follow(&mut self, engine: &mut ZoneEngine, platform: &mut impl Platform, restored: bool) -> bool {
        if !engine.config.wallpaper.enabled || engine.config.wallpaper.triggers.is_empty() {
            self.rules = None;
            return false;
        }
        let displays = MonitorIds::set_key(engine.monitor_states().iter().map(|m| m.info.id.as_str()));
        let dark = platform.conditions().dark_theme;
        let local_time = self.now().with_timezone(&Local).time();
        let moment = WallpaperMoment {
            displays,
            dark,
            time: local_time,
            workspace: self.state.workspace.clone(),
        };
        let rules = serde_json::to_string(&engine.config.wallpaper.triggers).unwrap_or_default();
        let sig = WallpaperShow::signature(&engine.config.wallpaper.triggers, &moment);
        let changed = restored
            || self
                .state
                .moment
                .as_deref()
                .is_some_and(|before| before != sig && (self.rules.is_none() || self.rules.as_deref() == Some(&rules)));
        self.rules = Some(rules);
        if self.state.moment.as_deref() != Some(&sig) {
            self.state.moment = Some(sig);
            self.save_state();
        }
        if !changed || self.state.released {
            return false;
        }
        let Some(chosen) = WallpaperShow::choose(&engine.config.wallpaper.triggers, &moment).map(ToString::to_string) else {
            return false;
        };
        if engine.config.wallpaper.active().map(|p| p.name.as_str()) == Some(chosen.as_str())
            || engine.config.wallpaper.profiles.iter().all(|p| p.name != chosen)
        {
            return false;
        }
        engine.config.wallpaper.active_profile = chosen.clone();
        self.settings = Self::settings_key(engine);
        Log::info(&format!("Fond d'écran : profil « {chosen} » choisi par un déclencheur."));
        engine.raise_config_changed();
        engine.raise_state_changed(platform);
        true
    }

    pub fn run_now(&mut self, engine: &mut ZoneEngine, platform: &mut impl Platform) {
        self.stop_flag = Arc::new(AtomicBool::new(false));
        let stop = self.stop_flag.clone();
        if engine.config.wallpaper.enabled {
            if let Err(e) = self.apply(engine, platform, &stop) {
                Log::error(&format!("Fond d'écran : {e}"));
                self.not_before = Some(self.now() + chrono::Duration::minutes(1));
                self.problems = HashMap::from([(String::new(), e)]);
            }
        } else if let Some(original) = self.state.original.clone() {
            self.restore(platform, original);
        }
        self.arm(engine, platform);
        engine.raise_state_changed(platform);
    }

    fn apply(&mut self, engine: &mut ZoneEngine, platform: &mut impl Platform, stop: &AtomicBool) -> Result<(), String> {
        if platform.background_locked() {
            Log::warn("Fond d'écran verrouillé par une stratégie Windows.");
            return Ok(());
        }
        let cur_settings = Self::settings_key(engine);
        let by_user = cur_settings != self.settings;
        if self.state.released && !by_user {
            return Ok(());
        }
        self.last_try = Some(self.now());
        let now_bg = platform.read_background()?;
        if !by_user && self.changed_outside(&now_bg) {
            self.release(engine, platform);
            return Ok(());
        }
        let screens = Self::screens(engine);
        if self.state.original.is_none() {
            let kept = self.keep(&now_bg);
            self.state.original = Some(kept);
            self.save_state();
        }
        if engine.config.wallpaper.active().is_none_or(|p| p.surfaces.is_empty()) {
            let images: Vec<(String, String)> = screens
                .iter()
                .map(|s| (s.id.clone(), now_bg.images.get(&s.id).cloned().unwrap_or_default()))
                .collect();
            let start = WallpaperLogic::from_current(&images, now_bg.fit, now_bg.span, now_bg.color);
            engine.config.wallpaper.profiles.retain(|p| !p.surfaces.is_empty());
            engine.config.wallpaper.active_profile = start.name.clone();
            engine.config.wallpaper.profiles.push(start);
            self.wanted = Self::wanted_key(engine);
            engine.raise_config_changed();
        }
        let profile: WallpaperProfile = engine.config.wallpaper.active().cloned().unwrap_or_default();
        let excluded: HashSet<String> = engine
            .config
            .wallpaper
            .excluded
            .iter()
            .map(|s| s.to_lowercase())
            .collect();
        let step = std::mem::take(&mut self.step);
        let starting = std::mem::replace(&mut self.starting, false);
        let time = self.now();
        let cond = platform.conditions();
        let full = platform.exclusive_fullscreen_running();
        let paused = self.state.paused;
        let suspended = |s: &WallpaperSlideshow| {
            paused
                || (s.pause_battery && cond.on_battery)
                || (s.pause_locked && cond.locked)
                || (s.pause_fullscreen && full)
        };
        let valid_prefixes: Vec<String> = engine
            .config
            .wallpaper
            .profiles
            .iter()
            .map(|p| format!("{}\n", p.name))
            .collect();
        let mut slots: HashMap<String, Current> = self
            .state
            .slots
            .iter()
            .filter(|(k, _)| valid_prefixes.iter().any(|p| k.starts_with(p)))
            .map(|(k, v)| (k.clone(), v.clone()))
            .collect();
        let mut cursors: HashMap<String, WallpaperCursor> = self
            .state
            .cursors
            .iter()
            .filter(|(k, _)| valid_prefixes.iter().any(|p| k.starts_with(p)))
            .map(|(k, v)| (k.clone(), v.clone()))
            .collect();
        let _ = self.choose(
            platform,
            &profile,
            &screens,
            &mut slots,
            &mut cursors,
            &excluded,
            step,
            starting,
            &suspended,
            time,
        );
        self.state.slots = slots.clone();
        self.state.cursors = cursors.clone();

        let _ = fs::create_dir_all(&self.folder);
        let before = self.state.shown.clone();
        let mut shown = HashMap::new();
        let mut problems = HashMap::new();
        let mut waiting = Vec::new();
        let mut ready: HashMap<String, Shown> = HashMap::new();

        for attempt in 0..=5 {
            let mut rotating = HashSet::new();
            let plans = WallpaperLogic::plan(&profile, &screens, |s, slot| {
                if WallpaperOnline::is_online(s) {
                    return self.online_file(s);
                }
                if !WallpaperLogic::rotates(s, slot) {
                    return Some(WallpaperLogic::fixed(s, slot));
                }
                let c = slots.get(&Self::slot_key(&profile.name, &slot.id))?;
                if !WallpaperShow::belongs(s, &c.file, &self.pictures_dir)
                    || self.bad.contains(&c.file.to_lowercase())
                    || excluded.contains(&c.file.to_lowercase())
                    || !Path::new(&c.file).exists()
                {
                    return None;
                }
                rotating.insert(c.file.to_lowercase());
                Some(c.file.clone())
            });
            problems.clear();
            waiting.clear();
            for s in &screens {
                if WallpaperLogic::surface_of(&profile, &s.id).is_some()
                    && plans.iter().all(|p| p.monitor_id != s.id)
                {
                    if let Some(surf) = WallpaperLogic::surface_of(&profile, &s.id)
                        && WallpaperOnline::is_online(surf)
                    {
                        let (_, _, prob) = self.online_status(surf);
                        if !prob.is_empty() {
                            problems.insert(s.id.clone(), prob);
                        } else {
                            waiting.push(s.id.clone());
                        }
                    } else {
                        problems.insert(
                            s.id.clone(),
                            sector_core::l::t("Aucune image utilisable dans cette source."),
                        );
                    }
                }
            }
            let mut todo: Vec<(WallpaperPlan, String)> = Vec::new();
            let mut keys: HashMap<String, String> = HashMap::new();
            for p in plans {
                let mut key = serde_json::to_string(&p).unwrap_or_default();
                let mut seen_files = HashSet::new();
                for c in &p.cells {
                    if seen_files.insert(&c.file)
                        && let Ok(meta) = fs::metadata(&c.file)
                        && let Ok(m) = meta.modified()
                        && let Ok(dur) = m.duration_since(std::time::UNIX_EPOCH)
                    {
                        key.push('|');
                        key.push_str(&dur.as_nanos().to_string());
                    }
                }
                keys.insert(p.monitor_id.clone(), key.clone());
                if ready.get(&p.monitor_id).is_some_and(|d| d.key == key) {
                    continue;
                }
                ready.remove(&p.monitor_id);
                if let Some(old) = before.get(&p.monitor_id)
                    && old.key == key
                    && Path::new(&old.file).exists()
                    && now_bg.images.get(&p.monitor_id) == Some(&old.file)
                {
                    shown.insert(p.monitor_id.clone(), old.clone());
                } else {
                    let out_file = self
                        .folder
                        .join(format!("{}.png", uuid::Uuid::new_v4().simple()))
                        .to_string_lossy()
                        .to_string();
                    todo.push((p, out_file));
                }
            }
            let failures = platform.compose_background(&todo, stop);
            if stop.load(Ordering::Relaxed) {
                return Ok(());
            }
            for (p, file) in &todo {
                if let Some(f) = failures.get(&p.monitor_id) {
                    problems.insert(p.monitor_id.clone(), f.reason.clone());
                } else if let Some(k) = keys.get(&p.monitor_id) {
                    ready.insert(
                        p.monitor_id.clone(),
                        Shown {
                            file: file.clone(),
                            key: k.clone(),
                        },
                    );
                }
            }
            let damaged: Vec<String> = failures
                .values()
                .filter(|f| rotating.contains(&f.file.to_lowercase()))
                .map(|f| f.file.clone())
                .collect();
            if damaged.is_empty() || attempt == 5 {
                break;
            }
            for file in damaged {
                if self.bad.insert(file.to_lowercase()) {
                    Log::warn(&format!("Image de fond ignorée : {file}"));
                }
            }
            let _ = self.choose(
                platform,
                &profile,
                &screens,
                &mut slots,
                &mut cursors,
                &excluded,
                0,
                false,
                &|_| true,
                time,
            );
        }

        if !ready.is_empty() {
            let map: HashMap<String, String> = ready
                .iter()
                .map(|(k, v)| (k.clone(), v.file.clone()))
                .collect();
            platform.set_background(&map)?;
        }
        for (id, s) in ready {
            shown.insert(id, s);
        }
        for id in problems.keys().chain(waiting.iter()) {
            if let Some(old) = before.get(id)
                && now_bg.images.get(id).is_some_and(|cur| self.ours(cur))
            {
                shown.insert(id.clone(), old.clone());
            }
        }
        self.state.slots = slots;
        self.state.cursors = cursors;
        self.problems = problems;
        self.settings = cur_settings;
        self.state.released = false;
        let used: Vec<String> = shown.values().map(|s| s.file.clone()).collect();
        self.state.shown = shown;
        self.save_state();
        self.clean(&used);
        if self.state.shown.is_empty()
            && let Some(first_err) = self.problems.values().next()
        {
            Log::error(&format!("Fond d'écran : {first_err}"));
        } else {
            Log::info(&format!("Fond d'écran : {} écran(s) à jour.", self.state.shown.len()));
        }
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn choose(
        &mut self,
        platform: &impl Platform,
        profile: &WallpaperProfile,
        screens: &[WallpaperScreen],
        slots: &mut HashMap<String, Current>,
        cursors: &mut HashMap<String, WallpaperCursor>,
        excluded: &HashSet<String>,
        step: i32,
        starting: bool,
        suspended: &dyn Fn(&WallpaperSlideshow) -> bool,
        now: DateTime<Utc>,
    ) -> bool {
        let mut changed = false;
        let mut group_order: Vec<usize> = Vec::new();
        let mut groups: Vec<(WallpaperSurface, Vec<WallpaperSlot>)> = Vec::new();
        for (surf, slot) in WallpaperLogic::slots(profile, screens) {
            if !WallpaperLogic::rotates(&surf, &slot) {
                continue;
            }
            if let Some(pos) = groups.iter().position(|(s, _)| s == &surf) {
                groups[pos].1.push(slot);
            } else {
                group_order.push(groups.len());
                groups.push((surf, vec![slot]));
            }
        }
        for idx in group_order {
            let (surface, all) = &groups[idx];
            let k = |s: &WallpaperSlot| Self::slot_key(&profile.name, &s.id);
            let good = |file: &str| {
                !self.bad.contains(&file.to_lowercase())
                    && !excluded.contains(&file.to_lowercase())
                    && Path::new(file).exists()
            };
            let missing: Vec<&WallpaperSlot> = all
                .iter()
                .filter(|s| {
                    slots.get(&k(s)).is_none_or(|c| {
                        !WallpaperShow::belongs(surface, &c.file, &self.pictures_dir) || !good(&c.file)
                    })
                })
                .collect();

            if step != 0 && missing.is_empty() {
                let mut moved_any = false;
                for s in all {
                    let key = k(s);
                    let (files, at) = self.history.get(&key).cloned().unwrap_or_else(|| {
                        let f = slots.get(&key).map(|c| vec![c.file.clone()]).unwrap_or_default();
                        let len = f.len().saturating_sub(1);
                        (f, len)
                    });
                    let next_at = at as isize + step as isize;
                    if next_at >= 0
                        && (next_at as usize) < files.len()
                        && good(&files[next_at as usize])
                        && WallpaperShow::belongs(surface, &files[next_at as usize], &self.pictures_dir)
                    {
                        let target_file = files[next_at as usize].clone();
                        self.history.insert(key.clone(), (files, next_at as usize));
                        if slots.get(&key).map(|c| c.file.as_str()) != Some(&target_file) {
                            changed = true;
                        }
                        slots.insert(key, Current { file: target_file, since: now });
                        moved_any = true;
                    }
                }
                if moved_any || step < 0 {
                    continue;
                }
            }

            let show = &surface.slideshow;
            let any_due = all.iter().any(|s| {
                slots.get(&k(s)).is_some_and(|c| {
                    let since = if c.since > now { now } else { c.since };
                    WallpaperShow::due_local(show, since) <= now
                })
            });
            let turn = step > 0 || (!suspended(show) && ((starting && show.at_start) || any_due));
            let todo: Vec<WallpaperSlot> = if turn {
                all.clone()
            } else {
                missing.into_iter().cloned().collect()
            };
            if todo.is_empty() {
                continue;
            }
            let prefix = format!("{}\n", Self::slot_key(&profile.name, &surface.monitors.join("|")));
            let mut mine: HashMap<String, WallpaperCursor> = cursors
                .iter()
                .filter_map(|(ck, cv)| ck.strip_prefix(&prefix).map(|rest| (rest.to_string(), cv.clone())))
                .collect();
            let current: HashMap<String, String> = all
                .iter()
                .filter_map(|s| slots.get(&k(s)).map(|c| (s.id.clone(), c.file.clone())))
                .collect();
            let pool: Vec<WallpaperFile> = self
                .pool(surface)
                .into_iter()
                .filter(|f| !excluded.contains(&f.path.to_lowercase()))
                .collect();
            let mut seed_counter = self.seed_counter;
            let picked = WallpaperShow::next(
                surface,
                &todo,
                &current,
                &pool,
                &mut mine,
                |f| {
                    if self.bad.contains(&f.to_lowercase()) {
                        return None;
                    }
                    if let Some(&sz) = self.sizes.get(&f.to_lowercase()) {
                        return Some(sz);
                    }
                    if !Path::new(f).exists() {
                        return None;
                    }
                    let sz = platform.image_size(f);
                    if sz.is_none() {
                        if self.told.insert(f.to_lowercase()) {
                            Log::warn(&format!("Image de fond ignorée, illisible ou trop grande : {f}"));
                        }
                        return None;
                    }
                    if self.sizes.len() > 20_000 {
                        self.sizes.clear();
                    }
                    self.sizes.insert(f.to_lowercase(), sz.unwrap());
                    sz
                },
                || {
                    seed_counter = seed_counter.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
                    seed_counter
                },
            );
            self.seed_counter = seed_counter;
            for (mk, mc) in mine {
                cursors.insert(format!("{prefix}{mk}"), mc);
            }
            for s in todo {
                let key = k(&s);
                if let Some(file) = picked.get(&s.id) {
                    let (mut files, at) = self.history.get(&key).cloned().unwrap_or_else(|| {
                        let f = slots.get(&key).map(|c| vec![c.file.clone()]).unwrap_or_default();
                        let len = f.len().saturating_sub(1);
                        (f, len)
                    });
                    files.truncate(at + 1);
                    files.push(file.clone());
                    if files.len() > 50 {
                        let drop_n = files.len() - 50;
                        files.drain(..drop_n);
                    }
                    let new_at = files.len() - 1;
                    self.history.insert(key.clone(), (files, new_at));
                    if slots.get(&key).map(|c| c.file.as_str()) != Some(file.as_str()) {
                        changed = true;
                    }
                    slots.insert(key, Current { file: file.clone(), since: now });
                } else if let Some(c) = slots.get_mut(&key) {
                    c.since = now;
                }
            }
        }
        changed
    }

    fn pool(&self, s: &WallpaperSurface) -> Vec<WallpaperFile> {
        let dated = s.slideshow.order == sector_core::WallpaperOrder::Date;
        let to_wf = |f: String| {
            let date = if dated {
                fs::metadata(&f)
                    .and_then(|m| m.modified())
                    .map(DateTime::<Utc>::from)
                    .unwrap_or(DateTime::<Utc>::UNIX_EPOCH)
            } else {
                DateTime::<Utc>::UNIX_EPOCH
            };
            WallpaperFile { path: f, date }
        };
        if s.source == WallpaperSource::Image {
            return s.files.iter().cloned().map(to_wf).collect();
        }
        let mut seen = HashSet::new();
        let mut out = Vec::new();
        for dir in WallpaperShow::folders_of(s, &self.pictures_dir) {
            let p = Path::new(&dir);
            if p.exists() {
                walk_images(p, s.subfolders, 0, &mut seen, &mut out);
            }
        }
        out.into_iter().map(to_wf).collect()
    }

    fn restore(&mut self, platform: &mut impl Platform, original: DesktopBackground) {
        let mut used: Vec<String> = Vec::new();
        if let Ok(now_bg) = platform.read_background() {
            used = now_bg.images.values().cloned().collect();
            if !self.state.released && !self.changed_outside(&now_bg) {
                let mut back = original.clone();
                let former = self
                    .folder
                    .parent()
                    .and_then(|p| p.parent())
                    .map(|p| p.join("SplitScreen").join("wallpaper"));
                for (k, v) in &original.images {
                    let bkp = self.backup_path(v);
                    let candidates = [
                        PathBuf::from(v),
                        bkp.clone(),
                        former
                            .as_ref()
                            .and_then(|f| bkp.file_name().map(|n| f.join(n)))
                            .unwrap_or_default(),
                    ];
                    if let Some(found) = candidates.into_iter().find(|p| p.exists()) {
                        back.images.insert(k.clone(), found.to_string_lossy().to_string());
                    }
                }
                let _ = platform.restore_background(&back);
                used = back.images.values().cloned().collect();
            }
        }
        self.state = State::default();
        self.settings.clear();
        self.problems.clear();
        let _ = fs::remove_file(&self.state_path);
        self.clean(&used);
        self.clean_online();
        Log::info("Fond d'écran d'origine rétabli.");
    }

    fn arm(&self, engine: &ZoneEngine, platform: &mut impl Platform) {
        platform.stop_timer(TimerId::WallpaperDue);
        if !engine.config.wallpaper.enabled || self.state.released || platform.background_locked() {
            return;
        }
        let Some(profile) = engine.config.wallpaper.active() else {
            return;
        };
        let now = self.now();
        let mut next = WallpaperShow::next_boundary(&engine.config.wallpaper.triggers, now);
        let today = WallpaperOnline::day(now);
        let screens = Self::screens(engine);
        let cond = platform.conditions();
        for (surf, slot) in WallpaperLogic::slots(profile, &screens) {
            if let Some(key) = WallpaperOnline::key_of(&surf) {
                let due = match self.state.online.get(&key) {
                    Some(o) if o.day >= today => WallpaperOnline::next_day(now),
                    _ => self.retry.get(&key).copied().unwrap_or(now),
                };
                if due > now && (next.is_none() || Some(due) < next) {
                    next = Some(due);
                }
            }
            if !WallpaperLogic::rotates(&surf, &slot) {
                continue;
            }
            let show = &surf.slideshow;
            if self.state.paused
                || (show.pause_battery && cond.on_battery)
                || (show.pause_locked && cond.locked)
            {
                continue;
            }
            let since = self
                .state
                .slots
                .get(&Self::slot_key(&profile.name, &slot.id))
                .map(|c| c.since)
                .or(self.last_try)
                .unwrap_or(now);
            let mut due = WallpaperShow::due_local(show, since.min(now));
            if due <= now && show.pause_fullscreen && platform.exclusive_fullscreen_running() {
                due = now + chrono::Duration::minutes(1);
            }
            if next.is_none() || Some(due) < next {
                next = Some(due);
            }
        }
        if let Some(mut at) = next {
            if let Some(nb) = self.not_before
                && at < nb
            {
                at = nb;
            }
            let ms = ((at - now).num_milliseconds() + 1).clamp(50, 24 * 3600 * 1000) as u32;
            platform.start_timer(TimerId::WallpaperDue, ms);
        }
    }

    fn keep(&self, now: &DesktopBackground) -> DesktopBackground {
        let _ = fs::create_dir_all(&self.folder);
        let mut seen = HashSet::new();
        for file in now.images.values() {
            if seen.insert(file) && Path::new(file).exists() {
                let _ = fs::copy(file, self.backup_path(file));
            }
        }
        now.clone()
    }

    fn backup_path(&self, file: &str) -> PathBuf {
        let hash = Sha256::digest(file.as_bytes());
        let hex: String = hash[..8].iter().map(|b| format!("{b:02X}")).collect();
        let ext = Path::new(file)
            .extension()
            .and_then(|e| e.to_str())
            .map(|e| format!(".{e}"))
            .unwrap_or_default();
        self.folder.join(format!("origine-{hex}{ext}"))
    }

    fn clean(&self, used: &[String]) {
        let Ok(entries) = fs::read_dir(&self.folder) else {
            return;
        };
        let keep: HashSet<String> = used.iter().map(|s| s.to_lowercase()).collect();
        for entry in entries.flatten() {
            let path = entry.path();
            let stem = path.file_stem().and_then(|s| s.to_str()).unwrap_or("");
            let is_uuid = stem.len() == 32 && stem.bytes().all(|b| b.is_ascii_hexdigit());
            let ours = is_uuid || (self.state.original.is_none() && stem.starts_with("origine-"));
            if ours && !keep.contains(&path.to_string_lossy().to_lowercase()) {
                let _ = fs::remove_file(&path);
            }
        }
    }

    fn clean_online(&self) {
        let online_dir = self.folder.join("en-ligne");
        let Ok(entries) = fs::read_dir(&online_dir) else {
            return;
        };
        let keep: HashSet<String> = self
            .state
            .online
            .values()
            .map(|o| o.file.to_lowercase())
            .collect();
        for entry in entries.flatten() {
            let path = entry.path();
            let stem = path.file_stem().and_then(|s| s.to_str()).unwrap_or("");
            let is_uuid = stem.len() == 32 && stem.bytes().all(|b| b.is_ascii_hexdigit());
            if is_uuid && !keep.contains(&path.to_string_lossy().to_lowercase()) {
                let _ = fs::remove_file(&path);
            }
        }
    }

    fn save_state(&self) {
        if let Some(dir) = self.state_path.parent() {
            let _ = fs::create_dir_all(dir);
        }
        let tmp = PathBuf::from(format!("{}.tmp", self.state_path.display()));
        if let Ok(json) = serde_json::to_string(&self.state)
            && fs::write(&tmp, json).is_ok()
        {
            let _ = fs::rename(&tmp, &self.state_path);
        }
    }
}

fn walk_images(dir: &Path, recurse: bool, depth: usize, seen: &mut HashSet<String>, out: &mut Vec<String>) {
    if depth > 20 {
        return;
    }
    let Ok(entries) = fs::read_dir(dir) else {
        return;
    };
    for entry in entries.flatten() {
        let path = entry.path();
        let Ok(ft) = entry.file_type() else { continue };
        if ft.is_dir() {
            if recurse {
                walk_images(&path, true, depth + 1, seen, out);
            }
        } else if ft.is_file() {
            let ext = path
                .extension()
                .and_then(|e| e.to_str())
                .map(|e| format!(".{}", e.to_lowercase()))
                .unwrap_or_default();
            if WallpaperShow::EXTENSIONS.contains(&ext.as_str()) {
                let s = path.to_string_lossy().to_string();
                if seen.insert(s.to_lowercase()) {
                    out.push(s);
                }
            }
        }
    }
}
