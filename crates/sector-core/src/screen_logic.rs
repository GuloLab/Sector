use crate::geometry::RectI;

/// Bande réservée au bord du bureau par un panneau X11 (`_NET_WM_STRUT_PARTIAL`), en pixels du bureau entier.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Strut {
    pub left: i32,
    pub right: i32,
    pub top: i32,
    pub bottom: i32,
    pub left_start: i32,
    pub left_end: i32,
    pub right_start: i32,
    pub right_end: i32,
    pub top_start: i32,
    pub top_end: i32,
    pub bottom_start: i32,
    pub bottom_end: i32,
}

impl Strut {
    pub fn work_area(
        screen: RectI,
        root_width: i32,
        root_height: i32,
        struts: impl IntoIterator<Item = Strut>,
    ) -> RectI {
        let mut w = screen;
        for s in struts {
            let row = s.left_start < screen.bottom && s.left_end >= screen.top;
            if s.left > screen.left && s.left < screen.right && row {
                w.left = w.left.max(s.left);
            }
            let row = s.right_start < screen.bottom && s.right_end >= screen.top;
            let right = root_width - s.right;
            if s.right > 0 && right < screen.right && right > screen.left && row {
                w.right = w.right.min(right);
            }
            let column = s.top_start < screen.right && s.top_end >= screen.left;
            if s.top > screen.top && s.top < screen.bottom && column {
                w.top = w.top.max(s.top);
            }
            let column = s.bottom_start < screen.right && s.bottom_end >= screen.left;
            let bottom = root_height - s.bottom;
            if s.bottom > 0 && bottom < screen.bottom && bottom > screen.top && column {
                w.bottom = w.bottom.min(bottom);
            }
        }
        if w.is_empty() { screen } else { w }
    }
}

pub struct Edid;

impl Edid {
    /// « DEL41A8 » : fabricant (3 lettres) et modèle lus dans l'EDID ; vide s'il est absent ou invalide.
    pub fn model(edid: &[u8]) -> String {
        if edid.len() < 12 || edid[0] != 0 || edid[1] != 0xFF || edid[7] != 0 {
            return String::new();
        }
        let m = ((edid[8] as u16) << 8) | edid[9] as u16;
        let name = [
            (b'@' + ((m >> 10) & 31) as u8) as char,
            (b'@' + ((m >> 5) & 31) as u8) as char,
            (b'@' + (m & 31) as u8) as char,
        ];
        if !name.iter().all(|c| c.is_ascii_uppercase()) {
            return String::new();
        }
        format!("{}{}{}{:02X}{:02X}", name[0], name[1], name[2], edid[11], edid[10])
    }

    pub fn size_mm(edid: &[u8]) -> (i32, i32) {
        if Self::model(edid).is_empty() || edid.len() < 23 || edid[21] == 0 || edid[22] == 0 {
            (0, 0)
        } else {
            (edid[21] as i32 * 10, edid[22] as i32 * 10)
        }
    }
}
