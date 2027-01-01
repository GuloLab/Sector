use crate::host::HostOs;
use crate::ui_logic::HotkeyLabels;
use bitflags::bitflags;
use serde::{Deserialize, Serialize};
use std::fmt;

bitflags! {
    #[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash)]
    pub struct KeyModifiers: u32 {
        const NONE = 0;
        const ALT = 0x1;     // MOD_ALT
        const CONTROL = 0x2; // MOD_CONTROL
        const SHIFT = 0x4;   // MOD_SHIFT
        const WIN = 0x8;     // MOD_WIN
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash, Serialize, Deserialize)]
pub enum HotkeyAction {
    ZoomWindow,
    ToggleZones,
    MoveLeft,
    MoveUp,
    MoveRight,
    MoveDown,
    SendToZone1,
    SendToZone2,
    SendToZone3,
    SendToZone4,
    SendToZone5,
    SendToZone6,
    SendToZone7,
    SendToZone8,
    SendToZone9,
    SwapStart,
    NextLayout,
    PreviousLayout,
    CycleStack,
    ShowZones,
    MaximizeInZone,
}

impl HotkeyAction {
    pub const ALL: &[HotkeyAction] = &[
        HotkeyAction::ZoomWindow,
        HotkeyAction::ToggleZones,
        HotkeyAction::MoveLeft,
        HotkeyAction::MoveUp,
        HotkeyAction::MoveRight,
        HotkeyAction::MoveDown,
        HotkeyAction::SendToZone1,
        HotkeyAction::SendToZone2,
        HotkeyAction::SendToZone3,
        HotkeyAction::SendToZone4,
        HotkeyAction::SendToZone5,
        HotkeyAction::SendToZone6,
        HotkeyAction::SendToZone7,
        HotkeyAction::SendToZone8,
        HotkeyAction::SendToZone9,
        HotkeyAction::SwapStart,
        HotkeyAction::NextLayout,
        HotkeyAction::PreviousLayout,
        HotkeyAction::CycleStack,
        HotkeyAction::ShowZones,
        HotkeyAction::MaximizeInZone,
    ];

    pub const SEND_TO_ZONES: &[HotkeyAction] = &[
        HotkeyAction::SendToZone1,
        HotkeyAction::SendToZone2,
        HotkeyAction::SendToZone3,
        HotkeyAction::SendToZone4,
        HotkeyAction::SendToZone5,
        HotkeyAction::SendToZone6,
        HotkeyAction::SendToZone7,
        HotkeyAction::SendToZone8,
        HotkeyAction::SendToZone9,
    ];

    pub fn zone_index(self) -> Option<usize> {
        Self::SEND_TO_ZONES.iter().position(|&a| a == self)
    }
}

/// Combinaison de touches : modificateurs + code de touche virtuelle Windows.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct Hotkey {
    pub modifiers: KeyModifiers,
    pub virtual_key: i32,
}

fn named_key(name: &str) -> Option<i32> {
    match name.to_lowercase().as_str() {
        "enter" | "entrée" | "return" => Some(0x0D),
        "tab" => Some(0x09),
        "space" | "espace" => Some(0x20),
        "escape" | "esc" | "échap" => Some(0x1B),
        "left" => Some(0x25),
        "up" => Some(0x26),
        "right" => Some(0x27),
        "down" => Some(0x28),
        "pageup" | "pgup" => Some(0x21),
        "pagedown" | "pgdn" => Some(0x22),
        "home" => Some(0x24),
        "end" => Some(0x23),
        "insert" => Some(0x2D),
        "delete" => Some(0x2E),
        "backspace" => Some(0x08),
        _ => None,
    }
}

fn is_named_vk(vk: i32) -> bool {
    matches!(
        vk,
        0x0D | 0x09 | 0x20 | 0x1B | 0x25 | 0x26 | 0x27 | 0x28 | 0x21 | 0x22 | 0x24 | 0x23 | 0x2D | 0x2E | 0x08
    )
}

fn key_from_name(k: &str) -> Option<i32> {
    if let Some(vk) = named_key(k) {
        return Some(vk);
    }
    let mut chars = k.chars();
    if let (Some(c), None) = (chars.next(), chars.next()) {
        let up = c.to_ascii_uppercase();
        if up.is_ascii_uppercase() || up.is_ascii_digit() {
            return Some(up as i32);
        }
    }
    if (k.len() == 2 || k.len() == 3)
        && (k.starts_with('F') || k.starts_with('f'))
        && let Ok(f) = k[1..].parse::<i32>()
        && (1..=24).contains(&f)
    {
        return Some(0x70 + f - 1);
    }
    None
}

fn key_name(vk: i32) -> String {
    match vk {
        0x0D => "Enter".to_string(),
        0x09 => "Tab".to_string(),
        0x20 => "Space".to_string(),
        0x1B => "Escape".to_string(),
        0x25 => "Left".to_string(),
        0x26 => "Up".to_string(),
        0x27 => "Right".to_string(),
        0x28 => "Down".to_string(),
        0x21 => "PageUp".to_string(),
        0x22 => "PageDown".to_string(),
        0x24 => "Home".to_string(),
        0x23 => "End".to_string(),
        0x2D => "Insert".to_string(),
        0x2E => "Delete".to_string(),
        0x08 => "Backspace".to_string(),
        0x70..=0x87 => format!("F{}", vk - 0x70 + 1),
        _ => (vk as u8 as char).to_string(),
    }
}

impl Hotkey {
    pub const fn new(modifiers: KeyModifiers, virtual_key: i32) -> Self {
        Self { modifiers, virtual_key }
    }

    pub fn parse(text: Option<&str>) -> Option<Self> {
        let text = text?;
        if text.trim().is_empty() {
            return None;
        }
        let parts: Vec<&str> = text
            .split('+')
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .collect();
        if parts.is_empty() {
            return None;
        }
        let mut mods = KeyModifiers::NONE;
        for part in &parts[..parts.len() - 1] {
            match part.to_lowercase().as_str() {
                "ctrl" | "control" => mods |= KeyModifiers::CONTROL,
                "alt" => mods |= KeyModifiers::ALT,
                "shift" | "maj" => mods |= KeyModifiers::SHIFT,
                "win" | "windows" => mods |= KeyModifiers::WIN,
                _ => return None,
            }
        }
        let vk = key_from_name(parts[parts.len() - 1])?;
        Some(Self { modifiers: mods, virtual_key: vk })
    }

    pub fn is_supported_key(vk: i32) -> bool {
        (b'A' as i32..=b'Z' as i32).contains(&vk)
            || (b'0' as i32..=b'9' as i32).contains(&vk)
            || (0x70..=0x87).contains(&vk)
            || is_named_vk(vk)
    }

    pub fn label(&self, os: Option<HostOs>) -> String {
        HotkeyLabels::display(&self.to_string(), os)
    }

    pub fn is_known_windows_shortcut(h: Hotkey) -> bool {
        let m = h.modifiers;
        if m == (KeyModifiers::CONTROL | KeyModifiers::WIN)
            && matches!(h.virtual_key, 0x25 | 0x27 | 0x0D | 0x44 | 0x46 | 0x4F)
        {
            return true;
        }
        if m == (KeyModifiers::CONTROL | KeyModifiers::ALT | KeyModifiers::SHIFT | KeyModifiers::WIN) {
            return true;
        }
        if h.virtual_key == 0x09 && (m.contains(KeyModifiers::WIN) || m.contains(KeyModifiers::ALT)) {
            return true;
        }
        if m == KeyModifiers::WIN && matches!(h.virtual_key, 0x25..=0x28) {
            return true;
        }
        if m == (KeyModifiers::WIN | KeyModifiers::SHIFT)
            && matches!(h.virtual_key, 0x25..=0x28)
        {
            return true;
        }
        false
    }

    pub fn fallback(&self) -> Self {
        Self {
            modifiers: KeyModifiers::ALT | KeyModifiers::SHIFT | KeyModifiers::WIN,
            virtual_key: self.virtual_key,
        }
    }
}

impl fmt::Display for Hotkey {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        let mut parts = Vec::with_capacity(5);
        if self.modifiers.contains(KeyModifiers::CONTROL) {
            parts.push("Ctrl".to_string());
        }
        if self.modifiers.contains(KeyModifiers::ALT) {
            parts.push("Alt".to_string());
        }
        if self.modifiers.contains(KeyModifiers::SHIFT) {
            parts.push("Shift".to_string());
        }
        if self.modifiers.contains(KeyModifiers::WIN) {
            parts.push("Win".to_string());
        }
        parts.push(key_name(self.virtual_key));
        write!(f, "{}", parts.join("+"))
    }
}

pub struct DefaultHotkeys;

impl DefaultHotkeys {
    pub const MOD: &'static str = "Ctrl+Alt+Win";

    pub fn create() -> std::collections::BTreeMap<HotkeyAction, String> {
        let m = Self::MOD;
        let mut d = std::collections::BTreeMap::new();
        d.insert(HotkeyAction::ZoomWindow, format!("{m}+Enter"));
        d.insert(HotkeyAction::ToggleZones, format!("{m}+Z"));
        d.insert(HotkeyAction::MoveLeft, format!("{m}+Left"));
        d.insert(HotkeyAction::MoveUp, format!("{m}+Up"));
        d.insert(HotkeyAction::MoveRight, format!("{m}+Right"));
        d.insert(HotkeyAction::MoveDown, format!("{m}+Down"));
        d.insert(HotkeyAction::SwapStart, format!("{m}+S"));
        d.insert(HotkeyAction::NextLayout, format!("{m}+PageDown"));
        d.insert(HotkeyAction::PreviousLayout, format!("{m}+PageUp"));
        d.insert(HotkeyAction::CycleStack, format!("{m}+N"));
        d.insert(HotkeyAction::ShowZones, format!("{m}+Space"));
        d.insert(HotkeyAction::MaximizeInZone, format!("{m}+M"));
        for (i, &action) in HotkeyAction::SEND_TO_ZONES.iter().enumerate() {
            d.insert(action, format!("{m}+{}", i + 1));
        }
        d
    }
}
