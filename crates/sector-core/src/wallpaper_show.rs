use crate::wallpaper::{WallpaperOrder, WallpaperSlot, WallpaperSource, WallpaperSurface};
use chrono::{DateTime, Local, NaiveTime, TimeZone, Utc};
use std::collections::HashMap;
use std::path::Path;

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub enum WallpaperWhen {
    #[default]
    Displays,
    Theme,
    Time,
    Workspace,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WallpaperTrigger {
    pub when: WallpaperWhen,
    pub value: String,
    pub profile: String,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WallpaperMoment {
    pub displays: String,
    pub dark: bool,
    pub time: NaiveTime,
    pub workspace: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WallpaperFile {
    pub path: String,
    pub date: DateTime<Utc>,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct WallpaperCursor {
    pub order: WallpaperOrder,
    pub seed: i32,
    pub key: String,
}

pub struct WallpaperShow;

impl WallpaperShow {
    pub const EXTENSIONS: &[&str] = &[
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".avif",
    ];

    fn sort_key(f: &WallpaperFile, index: usize, listed: bool, order: WallpaperOrder, seed: i32) -> String {
        match order {
            WallpaperOrder::Random => format!("{:016x}{}", fnv_mix(&f.path, seed), f.path),
            WallpaperOrder::Date => {
                let inv = i64::MAX.saturating_sub(f.date.timestamp_nanos_opt().unwrap_or(0));
                format!("{inv:019}{}", f.path)
            }
            WallpaperOrder::Name => {
                if listed {
                    format!("{index:09}")
                } else {
                    let name = Path::new(&f.path)
                        .file_name()
                        .and_then(|n| n.to_str())
                        .unwrap_or(&f.path)
                        .to_uppercase();
                    format!("{name}\0{}", f.path)
                }
            }
        }
    }

    pub fn next(
        surface: &WallpaperSurface,
        slots: &[WallpaperSlot],
        current: &HashMap<String, String>,
        pool: &[WallpaperFile],
        cursors: &mut HashMap<String, WallpaperCursor>,
        mut size: impl FnMut(&str) -> Option<(i32, i32)>,
        mut seed: impl FnMut() -> i32,
    ) -> HashMap<String, String> {
        let show = &surface.slideshow;
        let folder = surface.source == WallpaperSource::Folder;
        let mut picked: HashMap<String, String> = HashMap::new();

        // Grouper par orientation en conservant l'ordre d'apparition.
        let mut group_order: Vec<&'static str> = Vec::new();
        let mut groups: HashMap<&'static str, Vec<&WallpaperSlot>> = HashMap::new();
        for slot in slots {
            let key = if !folder || !show.match_orientation {
                ""
            } else if slot.area.w >= slot.area.h {
                "L"
            } else {
                "P"
            };
            if !groups.contains_key(key) {
                group_order.push(key);
            }
            groups.entry(key).or_default().push(slot);
        }

        for shape_key in group_order {
            let shape_slots = &groups[shape_key];
            let sort = |with: i32| -> Vec<(String, String)> {
                let mut v: Vec<(String, String)> = pool
                    .iter()
                    .enumerate()
                    .map(|(i, f)| (Self::sort_key(f, i, !folder, show.order, with), f.path.clone()))
                    .collect();
                v.sort_by(|a, b| a.0.cmp(&b.0));
                v
            };

            let known = cursors
                .get(shape_key)
                .is_some_and(|c| c.order == show.order);
            let mut cursor = if known {
                cursors[shape_key].clone()
            } else {
                WallpaperCursor {
                    order: show.order,
                    seed: seed(),
                    key: String::new(),
                }
            };
            let mut sorted = sort(cursor.seed);
            if !known
                && show.order != WallpaperOrder::Random
                && let Some(from) = current.get(&shape_slots[0].id)
            {
                cursor.key = sorted
                    .iter()
                    .find(|(_, p)| p == from)
                    .map(|(k, _)| k.clone())
                    .unwrap_or_default();
            }
            let mut again = false;

            let fits = |s: (i32, i32)| match shape_key {
                "L" => s.0 >= s.1,
                "P" => s.1 >= s.0,
                _ => true,
            };

            for slot in shape_slots {
                let own = current.get(&slot.id).map(String::as_str);
                let mut try_take = |suits: &dyn Fn(&str, (i32, i32)) -> bool| -> Option<String> {
                    for (k, p) in sorted.iter().filter(|(k, _)| k.as_str() > cursor.key.as_str()) {
                        if let Some(s) = size(p)
                            && (!folder || s.0 >= show.min_width)
                            && suits(p, s)
                        {
                            cursor.key = k.clone();
                            return Some(p.clone());
                        }
                    }
                    if show.order == WallpaperOrder::Random && !again {
                        again = true;
                        cursor.seed = seed();
                        sorted = sort(cursor.seed);
                    }
                    for (k, p) in &sorted {
                        if let Some(s) = size(p)
                            && (!folder || s.0 >= show.min_width)
                            && suits(p, s)
                        {
                            cursor.key = k.clone();
                            return Some(p.clone());
                        }
                    }
                    None
                };

                let chosen = try_take(&|f, s| fits(s) && Some(f) != own && !picked.values().any(|v| v == f))
                    .or_else(|| try_take(&|f, s| fits(s) && Some(f) != own))
                    .or_else(|| try_take(&|_, s| fits(s)))
                    .or_else(|| try_take(&|f, _| Some(f) != own))
                    .or_else(|| try_take(&|_, _| true));

                match chosen {
                    Some(file) => {
                        picked.insert(slot.id.clone(), file);
                    }
                    None => break,
                }
            }
            cursors.insert(shape_key.to_string(), cursor);
        }
        picked
    }

    pub fn belongs(s: &WallpaperSurface, file: &str, pictures: &str) -> bool {
        if s.source == WallpaperSource::Image {
            return s.files.iter().any(|f| f.eq_ignore_ascii_case(file));
        }
        if s.source != WallpaperSource::Folder {
            return false;
        }
        let folder = Path::new(file)
            .parent()
            .and_then(|p| p.to_str())
            .unwrap_or("");
        let sep = std::path::MAIN_SEPARATOR;
        let file_low = file.to_lowercase();
        Self::folders_of(s, pictures).into_iter().any(|f| {
            let trimmed = f.trim_end_matches(['\\', '/']);
            if folder.eq_ignore_ascii_case(trimmed) {
                return true;
            }
            if s.subfolders {
                let prefix = format!("{}{sep}", trimmed.to_lowercase());
                let prefix_alt = format!("{}/", trimmed.to_lowercase());
                return file_low.starts_with(&prefix) || file_low.starts_with(&prefix_alt);
            }
            false
        })
    }

    pub fn folders_of(s: &WallpaperSurface, pictures: &str) -> Vec<String> {
        if s.folders.is_empty() {
            vec![pictures.to_string()]
        } else {
            s.folders.clone()
        }
    }

    pub fn time(text: &str) -> Option<NaiveTime> {
        let b = text.as_bytes();
        if b.len() != 5 || b[2] != b':' {
            return None;
        }
        let h: u32 = text[0..2].parse().ok()?;
        let m: u32 = text[3..5].parse().ok()?;
        NaiveTime::from_hms_opt(h, m, 0)
    }

    pub fn due_local(s: &crate::wallpaper::WallpaperSlideshow, since: DateTime<Utc>) -> DateTime<Utc> {
        match Self::time(&s.at) {
            Some(at) => Self::next_at_local(at, since),
            None => since + chrono::Duration::minutes(s.minutes as i64),
        }
    }

    pub fn next_at_local(at: NaiveTime, after: DateTime<Utc>) -> DateTime<Utc> {
        let start_date = after.with_timezone(&Local).date_naive();
        for offset in 0..=3 {
            let day = start_date + chrono::Duration::days(offset);
            let naive = day.and_time(at);
            let candidate = match Local.from_local_datetime(&naive) {
                chrono::LocalResult::Single(dt) => dt.with_timezone(&Utc),
                chrono::LocalResult::Ambiguous(first, second) => first.min(second).with_timezone(&Utc),
                chrono::LocalResult::None => {
                    // Heure sautée (DST) : décaler d'une heure.
                    let shifted = naive + chrono::Duration::hours(1);
                    match Local.from_local_datetime(&shifted) {
                        chrono::LocalResult::Single(dt) => dt.with_timezone(&Utc),
                        chrono::LocalResult::Ambiguous(first, _) => first.with_timezone(&Utc),
                        chrono::LocalResult::None => continue,
                    }
                }
            };
            if candidate > after {
                return candidate;
            }
        }
        after + chrono::Duration::days(1)
    }

    fn range(value: &str) -> Option<(NaiveTime, NaiveTime)> {
        let (a, b) = value.split_once('-')?;
        let from = Self::time(a)?;
        let to = Self::time(b)?;
        (from != to).then_some((from, to))
    }

    pub fn is_valid(t: &WallpaperTrigger) -> bool {
        match t.when {
            WallpaperWhen::Theme => matches!(t.value.as_str(), "Dark" | "Light"),
            WallpaperWhen::Time => Self::range(&t.value).is_some(),
            WallpaperWhen::Displays | WallpaperWhen::Workspace => !t.value.is_empty(),
        }
    }

    pub fn matches(t: &WallpaperTrigger, m: &WallpaperMoment) -> bool {
        match t.when {
            WallpaperWhen::Displays => t.value == m.displays,
            WallpaperWhen::Theme => t.value == if m.dark { "Dark" } else { "Light" },
            WallpaperWhen::Time => Self::range(&t.value).is_some_and(|(from, to)| {
                if from < to {
                    m.time >= from && m.time < to
                } else {
                    m.time >= from || m.time < to
                }
            }),
            WallpaperWhen::Workspace => m
                .workspace
                .as_deref()
                .is_some_and(|w| t.value.eq_ignore_ascii_case(w)),
        }
    }

    pub fn choose<'a>(triggers: &'a [WallpaperTrigger], m: &WallpaperMoment) -> Option<&'a str> {
        triggers
            .iter()
            .find(|t| Self::matches(t, m))
            .map(|t| t.profile.as_str())
    }

    pub fn signature(triggers: &[WallpaperTrigger], m: &WallpaperMoment) -> String {
        let time_bits: String = triggers
            .iter()
            .filter(|t| t.when == WallpaperWhen::Time)
            .map(|t| if Self::matches(t, m) { '1' } else { '0' })
            .collect();
        format!(
            "{}\n{}\n{}\n{}",
            m.displays,
            m.dark,
            m.workspace.as_deref().unwrap_or(""),
            time_bits
        )
    }

    pub fn next_boundary(triggers: &[WallpaperTrigger], now: DateTime<Utc>) -> Option<DateTime<Utc>> {
        triggers
            .iter()
            .filter(|t| t.when == WallpaperWhen::Time)
            .filter_map(|t| Self::range(&t.value))
            .flat_map(|(from, to)| [from, to])
            .map(|t| Self::next_at_local(t, now))
            .min()
    }
}

fn fnv_mix(text: &str, seed: i32) -> u64 {
    let mut h: u64 = 14_695_981_039_346_656_037 ^ (seed as u32 as u64);
    for ch in text.chars() {
        for up in ch.to_uppercase() {
            h = (h ^ up as u64).wrapping_mul(1_099_511_628_211);
        }
    }
    h = (h ^ (h >> 33)).wrapping_mul(0xff51_afd7_ed55_8ccd);
    (h ^ (h >> 33)).wrapping_mul(0xc4ce_b9fe_1a85_ec53)
}
