use sector_core::l;
use x11rb::connection::Connection;
use x11rb::protocol::xproto::{
    AtomEnum, ChangeGCAux, ConnectionExt, CreateGCAux, CreateWindowAux, EventMask, Gcontext,
    PropMode, Rectangle, WindowClass,
};
use x11rb::protocol::Event;
use x11rb::rust_connection::RustConnection;
use x11rb::wrapper::ConnectionExt as WrapperConnectionExt;

const BTN_W: i16 = 96;
const BTN_H: i16 = 32;
const WIN_W: u16 = 480;
const WIN_H: u16 = 180;

fn ascii_fallback(s: &str) -> String {
    s.chars()
        .map(|c| match c {
            'é' | 'è' | 'ê' | 'ë' => 'e',
            'É' | 'È' | 'Ê' | 'Ë' => 'E',
            'à' | 'â' | 'ä' => 'a',
            'À' | 'Â' | 'Ä' => 'A',
            'î' | 'ï' => 'i',
            'ô' | 'ö' => 'o',
            'ù' | 'û' | 'ü' => 'u',
            'ç' => 'c',
            '—' | '–' => '-',
            '«' | '»' => '"',
            '’' => '\'',
            c if c.is_ascii() => c,
            _ => ' ',
        })
        .collect()
}

fn wrap_lines(text: &str, max_chars: usize) -> Vec<String> {
    let mut lines = Vec::new();
    let mut cur = String::new();
    for word in text.split_whitespace() {
        if !cur.is_empty() && cur.len() + 1 + word.len() > max_chars {
            lines.push(std::mem::take(&mut cur));
        }
        if !cur.is_empty() {
            cur.push(' ');
        }
        cur.push_str(word);
    }
    if !cur.is_empty() {
        lines.push(cur);
    }
    lines
}

fn button_rects(is_confirm: bool) -> Vec<Rectangle> {
    let y = (WIN_H as i16) - BTN_H - 20;
    if is_confirm {
        let no_x = (WIN_W as i16) - BTN_W - 24;
        let yes_x = no_x - BTN_W - 12;
        vec![
            Rectangle {
                x: yes_x,
                y,
                width: BTN_W as u16,
                height: BTN_H as u16,
            },
            Rectangle {
                x: no_x,
                y,
                width: BTN_W as u16,
                height: BTN_H as u16,
            },
        ]
    } else {
        let ok_x = (WIN_W as i16) - BTN_W - 24;
        vec![Rectangle {
            x: ok_x,
            y,
            width: BTN_W as u16,
            height: BTN_H as u16,
        }]
    }
}

fn draw(
    conn: &RustConnection,
    win: u32,
    gc: Gcontext,
    lines: &[String],
    labels: &[String],
    buttons: &[Rectangle],
    selected: usize,
) {
    let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(0x00F8FAFC));
    let _ = conn.poly_fill_rectangle(
        win,
        gc,
        &[Rectangle {
            x: 0,
            y: 0,
            width: WIN_W,
            height: WIN_H,
        }],
    );

    let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(0x000F766E));
    let _ = conn.poly_fill_rectangle(
        win,
        gc,
        &[Rectangle {
            x: 0,
            y: 0,
            width: WIN_W,
            height: 4,
        }],
    );

    let _ = conn.change_gc(
        gc,
        &ChangeGCAux::new()
            .foreground(0x000F172A)
            .background(0x00F8FAFC),
    );
    for (i, line) in lines.iter().take(5).enumerate() {
        let s = ascii_fallback(line);
        let _ = conn.image_text8(win, gc, 24, 38 + (i as i16) * 20, s.as_bytes());
    }

    for (i, rect) in buttons.iter().enumerate() {
        let active = i == selected;
        let bg = if active { 0x000F766E } else { 0x00FFFFFF };
        let fg = if active { 0x00FFFFFF } else { 0x000F172A };
        let bd = if active { 0x000F766E } else { 0x0094A3B8 };
        let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(bg));
        let _ = conn.poly_fill_rectangle(win, gc, &[*rect]);
        let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(bd));
        let _ = conn.poly_rectangle(win, gc, &[*rect]);
        let _ = conn.change_gc(gc, &ChangeGCAux::new().foreground(fg).background(bg));
        if let Some(lbl) = labels.get(i) {
            let s = ascii_fallback(lbl);
            let tx = rect.x + ((rect.width as i16) - (s.len() as i16) * 6) / 2;
            let ty = rect.y + 21;
            let _ = conn.image_text8(win, gc, tx, ty, s.as_bytes());
        }
    }
    let _ = conn.flush();
}

fn show_dialog(text: &str, labels: Vec<String>, initial: usize, is_confirm: bool) -> bool {
    let Ok((conn, screen_num)) = RustConnection::connect(None) else {
        return false;
    };
    let screen = &conn.setup().roots[screen_num];
    let root = screen.root;
    let Ok(win) = conn.generate_id() else {
        return false;
    };
    let Ok(gc) = conn.generate_id() else {
        return false;
    };

    let x = ((screen.width_in_pixels as i32 - WIN_W as i32) / 2).max(0) as i16;
    let y = ((screen.height_in_pixels as i32 - WIN_H as i32) / 2).max(0) as i16;
    let values = CreateWindowAux::new()
        .background_pixel(0x00F8FAFC)
        .event_mask(
            EventMask::EXPOSURE
                | EventMask::KEY_PRESS
                | EventMask::BUTTON_PRESS
                | EventMask::STRUCTURE_NOTIFY,
        );
    if conn
        .create_window(
            screen.root_depth,
            win,
            root,
            x,
            y,
            WIN_W,
            WIN_H,
            0,
            WindowClass::INPUT_OUTPUT,
            screen.root_visual,
            &values,
        )
        .is_err()
    {
        return false;
    }
    if conn.create_gc(gc, win, &CreateGCAux::new()).is_err() {
        return false;
    }

    let atom = |name: &str| {
        conn.intern_atom(false, name.as_bytes())
            .ok()
            .and_then(|c| c.reply().ok())
            .map(|r| r.atom)
            .unwrap_or(0)
    };
    let utf8 = atom("UTF8_STRING");
    let net_wm_name = atom("_NET_WM_NAME");
    let net_wm_pid = atom("_NET_WM_PID");
    let net_wm_type = atom("_NET_WM_WINDOW_TYPE");
    let net_wm_type_normal = atom("_NET_WM_WINDOW_TYPE_NORMAL");
    let wm_protocols = atom("WM_PROTOCOLS");
    let wm_delete = atom("WM_DELETE_WINDOW");

    let title = "Sector";
    let _ = conn.change_property8(
        PropMode::REPLACE,
        win,
        AtomEnum::WM_NAME,
        AtomEnum::STRING,
        title.as_bytes(),
    );
    let _ = conn.change_property8(
        PropMode::REPLACE,
        win,
        net_wm_name,
        utf8,
        title.as_bytes(),
    );
    let _ = conn.change_property8(
        PropMode::REPLACE,
        win,
        AtomEnum::WM_CLASS,
        AtomEnum::STRING,
        b"sector\0Sector\0",
    );
    let _ = conn.change_property32(
        PropMode::REPLACE,
        win,
        net_wm_pid,
        AtomEnum::CARDINAL,
        &[std::process::id()],
    );
    let _ = conn.change_property32(
        PropMode::REPLACE,
        win,
        net_wm_type,
        AtomEnum::ATOM,
        &[net_wm_type_normal],
    );
    let _ = conn.change_property32(
        PropMode::REPLACE,
        win,
        wm_protocols,
        AtomEnum::ATOM,
        &[wm_delete],
    );

    let min_kc = conn.setup().min_keycode;
    let max_kc = conn.setup().max_keycode;
    let mapping = conn
        .get_keyboard_mapping(min_kc, max_kc.saturating_sub(min_kc).saturating_add(1))
        .ok()
        .and_then(|c| c.reply().ok());
    let keycode_sym = |kc: u8| -> u32 {
        let Some(ref m) = mapping else {
            return 0;
        };
        if kc < min_kc {
            return 0;
        }
        let per = m.keysyms_per_keycode as usize;
        let idx = (kc - min_kc) as usize * per;
        m.keysyms.get(idx).copied().unwrap_or(0)
    };

    let lines = wrap_lines(text, 70);
    let buttons = button_rects(is_confirm);
    let mut selected = initial.min(buttons.len().saturating_sub(1));

    let _ = conn.map_window(win);
    draw(&conn, win, gc, &lines, &labels, &buttons, selected);

    let result = loop {
        match conn.wait_for_event() {
            Ok(Event::Expose(ev)) if ev.window == win && ev.count == 0 => {
                draw(&conn, win, gc, &lines, &labels, &buttons, selected);
            }
            Ok(Event::ButtonPress(ev)) if ev.event == win => {
                for (i, rect) in buttons.iter().enumerate() {
                    if ev.event_x >= rect.x
                        && ev.event_x < rect.x + rect.width as i16
                        && ev.event_y >= rect.y
                        && ev.event_y < rect.y + rect.height as i16
                    {
                        break_loop_check(i, is_confirm);
                        let ok = i == 0;
                        let _ = conn.destroy_window(win);
                        let _ = conn.flush();
                        return ok;
                    }
                }
            }
            Ok(Event::KeyPress(ev)) if ev.event == win => {
                let sym = keycode_sym(ev.detail);
                match sym {
                    // Tab, ISO_Left_Tab, Left, Right
                    0xFF09 | 0xFE20 | 0xFF51 | 0xFF53 => {
                        if buttons.len() > 1 {
                            selected = (selected + 1) % buttons.len();
                            draw(&conn, win, gc, &lines, &labels, &buttons, selected);
                        }
                    }
                    // Return, KP_Enter, Space
                    0xFF0D | 0xFF8D | 0x0020 => {
                        break selected == 0;
                    }
                    // Escape
                    0xFF1B => {
                        break false;
                    }
                    _ => {}
                }
            }
            Ok(Event::ClientMessage(ev)) => {
                if ev.window == win
                    && ev.type_ == wm_protocols
                    && ev.data.as_data32()[0] == wm_delete
                {
                    break false;
                }
            }
            Ok(Event::DestroyNotify(ev)) if ev.window == win => break false,
            Ok(_) => {}
            Err(_) => break false,
        }
    };

    let _ = conn.destroy_window(win);
    let _ = conn.flush();
    result
}

#[inline]
fn break_loop_check(_idx: usize, _is_confirm: bool) {}

pub fn confirm(text: &str) -> bool {
    // Focus initial sur « Annuler » (index 1) : Shift+Tab puis Entrée choisit « Oui ».
    show_dialog(text, vec![l::t("Oui"), l::t("Annuler")], 1, true)
}

pub fn info(text: &str) {
    let _ = show_dialog(text, vec!["OK".to_string()], 0, false);
}
