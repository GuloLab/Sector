use x11rb::connection::Connection;
use x11rb::protocol::xproto::{
    AtomEnum, ChangeWindowAttributesAux, ConnectionExt, CreateWindowAux, EventMask, PropMode,
    WindowClass,
};
use x11rb::protocol::Event;
use x11rb::rust_connection::RustConnection;
use x11rb::wrapper::ConnectionExt as WrapperConnectionExt;

pub fn run(title: &str) -> i32 {
    let Ok((conn, screen_num)) = RustConnection::connect(None) else {
        eprintln!("Impossible de se connecter au serveur X11.");
        return 1;
    };
    let screen = &conn.setup().roots[screen_num];
    let root = screen.root;

    let Ok(win) = conn.generate_id() else {
        return 1;
    };
    let values = CreateWindowAux::new()
        .background_pixel(0x00F4F6F8)
        .event_mask(EventMask::EXPOSURE | EventMask::STRUCTURE_NOTIFY);
    if conn
        .create_window(
            screen.root_depth,
            win,
            root,
            200,
            200,
            640,
            420,
            0,
            WindowClass::INPUT_OUTPUT,
            screen.root_visual,
            &values,
        )
        .is_err()
    {
        return 1;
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
    let wm_normal_hints = atom("WM_NORMAL_HINTS");

    let _ = conn.change_property8(PropMode::REPLACE, win, AtomEnum::WM_NAME, AtomEnum::STRING, title.as_bytes());
    let _ = conn.change_property8(PropMode::REPLACE, win, net_wm_name, utf8, title.as_bytes());
    let _ = conn.change_property8(PropMode::REPLACE, win, AtomEnum::WM_CLASS, AtomEnum::STRING, b"Sector\0Sector\0");
    let _ = conn.change_property32(PropMode::REPLACE, win, net_wm_pid, AtomEnum::CARDINAL, &[std::process::id()]);
    let _ = conn.change_property32(PropMode::REPLACE, win, net_wm_type, AtomEnum::ATOM, &[net_wm_type_normal]);
    let _ = conn.change_property32(PropMode::REPLACE, win, wm_protocols, AtomEnum::ATOM, &[wm_delete]);

    // XSizeHints: USPosition | USSize
    let mut hints = [0i32; 18];
    hints[0] = (1 << 0) | (1 << 1);
    hints[1] = 200;
    hints[2] = 200;
    hints[3] = 640;
    hints[4] = 420;
    let hints_u32: Vec<u32> = hints.iter().map(|&v| v as u32).collect();
    let _ = conn.change_property32(
        PropMode::REPLACE,
        win,
        wm_normal_hints,
        AtomEnum::WM_SIZE_HINTS,
        &hints_u32,
    );

    let _ = conn.change_window_attributes(win, &ChangeWindowAttributesAux::new().event_mask(EventMask::EXPOSURE | EventMask::STRUCTURE_NOTIFY));
    let _ = conn.map_window(win);
    let _ = conn.flush();

    loop {
        match conn.wait_for_event() {
            Ok(Event::ClientMessage(ev)) => {
                if ev.window == win && ev.type_ == wm_protocols && ev.data.as_data32()[0] == wm_delete {
                    break;
                }
            }
            Ok(Event::DestroyNotify(ev)) if ev.window == win => break,
            Ok(_) => {}
            Err(_) => break,
        }
    }
    0
}
