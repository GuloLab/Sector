use sector_core::KeyModifiers;
use sector_engine::Log;
use std::collections::{HashMap, VecDeque};
use std::ffi::{c_char, c_int, c_void, CString};
use std::os::unix::io::AsRawFd;
use std::os::unix::net::UnixStream;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicI64, AtomicU32, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{SystemTime, UNIX_EPOCH};

const WL_DISPLAY: u32 = 1;
const WL_REGISTRY: u32 = 2;
const KEYSTATE_PRESSED: u32 = 3;
const RELEASE_GRACE_MS: i64 = 100;

fn now_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

struct XkbFns {
    context_new: unsafe extern "C" fn(c_int) -> *mut c_void,
    context_unref: unsafe extern "C" fn(*mut c_void),
    keymap_new_from_string:
        unsafe extern "C" fn(*mut c_void, *const c_char, c_int, c_int) -> *mut c_void,
    keymap_unref: unsafe extern "C" fn(*mut c_void),
    keymap_num_layouts: unsafe extern "C" fn(*mut c_void) -> u32,
    keymap_key_get_syms_by_level:
        unsafe extern "C" fn(*mut c_void, u32, u32, u32, *mut *const u32) -> c_int,
    keysym_to_utf32: unsafe extern "C" fn(u32) -> u32,
}

unsafe fn load_xkb() -> Option<XkbFns> {
    let lib_name = CString::new("libxkbcommon.so.0").ok()?;
    // SAFETY: dlopen standard POSIX ; la bibliothèque reste chargée pour la durée du processus.
    let handle = unsafe { libc::dlopen(lib_name.as_ptr(), libc::RTLD_LAZY | libc::RTLD_LOCAL) };
    if handle.is_null() {
        return None;
    }
    macro_rules! sym {
        ($name:expr, $ty:ty) => {{
            let cname = CString::new($name).ok()?;
            // SAFETY: dlsym sur handle valide retourné par dlopen.
            let p = unsafe { libc::dlsym(handle, cname.as_ptr()) };
            if p.is_null() {
                return None;
            }
            // SAFETY: Signature conforme à libxkbcommon ABI.
            unsafe { std::mem::transmute::<*mut c_void, $ty>(p) }
        }};
    }
    Some(XkbFns {
        context_new: sym!("xkb_context_new", unsafe extern "C" fn(c_int) -> *mut c_void),
        context_unref: sym!("xkb_context_unref", unsafe extern "C" fn(*mut c_void)),
        keymap_new_from_string: sym!(
            "xkb_keymap_new_from_string",
            unsafe extern "C" fn(*mut c_void, *const c_char, c_int, c_int) -> *mut c_void
        ),
        keymap_unref: sym!("xkb_keymap_unref", unsafe extern "C" fn(*mut c_void)),
        keymap_num_layouts: sym!("xkb_keymap_num_layouts", unsafe extern "C" fn(*mut c_void) -> u32),
        keymap_key_get_syms_by_level: sym!(
            "xkb_keymap_key_get_syms_by_level",
            unsafe extern "C" fn(*mut c_void, u32, u32, u32, *mut *const u32) -> c_int
        ),
        keysym_to_utf32: sym!("xkb_keysym_to_utf32", unsafe extern "C" fn(u32) -> u32),
    })
}

fn extract_digit_symbols(keymap_bytes: &[u8]) -> Option<HashMap<char, Vec<i32>>> {
    // SAFETY: Appel de fonctions libxkbcommon vérifiées par load_xkb.
    let fns = unsafe { load_xkb()? };
    let mut nul = keymap_bytes.to_vec();
    if nul.last() != Some(&0) {
        nul.push(0);
    }
    let mut result = HashMap::new();
    // SAFETY: context et keymap sont vérifiés non nuls et toujours libérés avant retour.
    unsafe {
        let ctx = (fns.context_new)(0);
        if ctx.is_null() {
            return None;
        }
        let km = (fns.keymap_new_from_string)(ctx, nul.as_ptr().cast(), 1, 0);
        if !km.is_null() {
            let num_layouts = (fns.keymap_num_layouts)(km);
            for key in 10u32..=19 {
                let digit = char::from_u32(b'0' as u32 + (key - 9) % 10).unwrap_or('0');
                let mut found = Vec::new();
                for layout in 0..num_layouts {
                    let mut syms0: *const u32 = std::ptr::null();
                    let n0 = (fns.keymap_key_get_syms_by_level)(km, key, layout, 0, &mut syms0);
                    let plain = if n0 == 1 && !syms0.is_null() {
                        *syms0
                    } else {
                        0
                    };
                    if plain == 0 || plain == digit as u32 {
                        continue;
                    }
                    let mut syms1: *const u32 = std::ptr::null();
                    let n1 = (fns.keymap_key_get_syms_by_level)(km, key, layout, 1, &mut syms1);
                    let shifted = if n1 == 1 && !syms1.is_null() {
                        *syms1
                    } else {
                        0
                    };
                    if shifted != digit as u32 {
                        continue;
                    }
                    let utf = (fns.keysym_to_utf32)(plain);
                    if (33..0x10000).contains(&utf)
                        && let Some(ch) = char::from_u32(utf)
                    {
                        for up in ch.to_uppercase() {
                            let code = up as i32;
                            if !found.contains(&code) {
                                found.push(code);
                            }
                        }
                    }
                }
                if !found.is_empty() {
                    result.insert(digit, found);
                }
            }
            (fns.keymap_unref)(km);
        }
        (fns.context_unref)(ctx);
    }
    Some(result)
}

fn wl_send(fd: c_int, target: u32, opcode: u16, args: &[u32]) {
    let mut msg = Vec::with_capacity(2 + args.len());
    msg.push(target);
    msg.push((((8 + args.len() * 4) as u32) << 16) | opcode as u32);
    msg.extend_from_slice(args);
    let bytes: Vec<u8> = msg.iter().flat_map(|v| v.to_ne_bytes()).collect();
    // SAFETY: Appel POSIX send sur socket Wayland valide.
    unsafe {
        let _ = libc::send(fd, bytes.as_ptr().cast(), bytes.len(), libc::MSG_NOSIGNAL);
    }
}

fn wl_bind(fd: c_int, last_id: &mut u32, name: u32, iface: &str, version: u32) -> u32 {
    let aligned_len = (iface.len() + 4) & !3;
    let mut text = vec![0u8; aligned_len];
    text[..iface.len()].copy_from_slice(iface.as_bytes());
    let mut args = Vec::with_capacity(4 + aligned_len / 4);
    args.push(name);
    args.push((iface.len() + 1) as u32);
    for c in text.as_chunks::<4>().0 {
        args.push(u32::from_ne_bytes(*c));
    }
    args.push(version);
    *last_id += 1;
    args.push(*last_id);
    wl_send(fd, WL_REGISTRY, 0, &args);
    *last_id
}

fn wl_recv(fd: c_int, buf: &mut [u8], fds_out: &mut VecDeque<c_int>) -> isize {
    let mut iov = libc::iovec {
        iov_base: buf.as_mut_ptr().cast(),
        iov_len: buf.len(),
    };
    let mut ctrl = [0u8; 256];
    let mut hdr = libc::msghdr {
        msg_name: std::ptr::null_mut(),
        msg_namelen: 0,
        msg_iov: &mut iov,
        msg_iovlen: 1,
        msg_control: ctrl.as_mut_ptr().cast(),
        msg_controllen: ctrl.len(),
        msg_flags: 0,
    };
    // SAFETY: Appel POSIX recvmsg avec tampons pile valides.
    let n = unsafe { libc::recvmsg(fd, &mut hdr, libc::MSG_CMSG_CLOEXEC) };
    if n > 0 && hdr.msg_controllen >= std::mem::size_of::<libc::cmsghdr>() {
        let mut at = 0usize;
        let hdr_size = std::mem::size_of::<libc::cmsghdr>();
        while at + hdr_size <= hdr.msg_controllen {
            // SAFETY: Alignement et bornes vérifiées ci-dessus.
            let cmsg = unsafe { std::ptr::read_unaligned(ctrl.as_ptr().add(at).cast::<libc::cmsghdr>()) };
            let len = cmsg.cmsg_len;
            if len < hdr_size || at + len > hdr.msg_controllen {
                break;
            }
            if cmsg.cmsg_level == libc::SOL_SOCKET && cmsg.cmsg_type == libc::SCM_RIGHTS {
                let mut d = hdr_size;
                while d + 4 <= len {
                    let rfd = unsafe {
                        std::ptr::read_unaligned(ctrl.as_ptr().add(at + d).cast::<c_int>())
                    };
                    fds_out.push_back(rfd);
                    d += 4;
                }
            }
            at += (len + 7) & !7;
        }
    }
    n
}

fn read_keymap_fd(fd: c_int, size: usize) -> Option<Vec<u8>> {
    let mut buf = vec![0u8; size];
    // SAFETY: pread sur fd reçu par SCM_RIGHTS puis fermeture systématique.
    let n = unsafe { libc::pread(fd, buf.as_mut_ptr().cast(), size, 0) };
    unsafe {
        libc::close(fd);
    }
    if n != size as isize {
        return None;
    }
    Some(buf)
}

pub struct WaylandKeys {
    down: Arc<AtomicU32>,
    recent: Arc<AtomicU32>,
    released_at: Arc<AtomicI64>,
    has_key_state: Arc<AtomicBool>,
    layout_changed: Arc<AtomicBool>,
    digit_symbols: Arc<Mutex<HashMap<char, Vec<i32>>>>,
    _socket: Option<Arc<UnixStream>>,
}

impl WaylandKeys {
    pub fn connect(wakeup_fd: c_int) -> Result<Self, String> {
        let display = std::env::var("WAYLAND_DISPLAY")
            .ok()
            .filter(|s| !s.is_empty())
            .unwrap_or_else(|| "wayland-0".to_string());
        let runtime = std::env::var("XDG_RUNTIME_DIR")
            .map_err(|_| "XDG_RUNTIME_DIR absent pour WaylandKeys".to_string())?;
        let path = PathBuf::from(runtime).join(display);
        let stream = UnixStream::connect(&path).map_err(|e| format!("Wayland socket : {e}"))?;
        let fd = stream.as_raw_fd();
        let sock = Arc::new(stream);

        let down = Arc::new(AtomicU32::new(0));
        let recent = Arc::new(AtomicU32::new(0));
        let released_at = Arc::new(AtomicI64::new(0));
        let has_key_state = Arc::new(AtomicBool::new(false));
        let layout_changed = Arc::new(AtomicBool::new(false));
        let digit_symbols = Arc::new(Mutex::new(HashMap::new()));

        wl_send(fd, WL_DISPLAY, 1, &[WL_REGISTRY]);

        let s_clone = sock.clone();
        let down_c = down.clone();
        let recent_c = recent.clone();
        let rel_c = released_at.clone();
        let has_c = has_key_state.clone();
        let lc_c = layout_changed.clone();
        let ds_c = digit_symbols.clone();

        std::thread::spawn(move || {
            let rfd = s_clone.as_raw_fd();
            let mut last_id = WL_REGISTRY;
            let mut keystate_id = 0u32;
            let mut keyboard_id = 0u32;
            let mut fds = VecDeque::new();
            let mut buf = vec![0u8; 1 << 16];
            let mut length = 0usize;

            loop {
                let n = wl_recv(rfd, &mut buf[length..], &mut fds);
                if n <= 0 {
                    break;
                }
                length += n as usize;
                let mut at = 0usize;
                while length - at >= 8 {
                    let from = u32::from_ne_bytes(buf[at..at + 4].try_into().unwrap_or([0; 4]));
                    let head = u32::from_ne_bytes(buf[at + 4..at + 8].try_into().unwrap_or([0; 4]));
                    let size = (head >> 16) as usize;
                    let opcode = (head & 0xFFFF) as u16;
                    if size < 8 || length - at < size {
                        break;
                    }
                    let body = &buf[at + 8..at + size];
                    match (from, opcode) {
                        (WL_DISPLAY, 0) if body.len() >= 12 => {
                            let msg = String::from_utf8_lossy(&body[12..])
                                .trim_end_matches('\0')
                                .to_string();
                            Log::warn(&format!("Wayland : {msg}"));
                        }
                        (WL_REGISTRY, 0) if body.len() >= 12 => {
                            let name = u32::from_ne_bytes(body[0..4].try_into().unwrap_or([0; 4]));
                            let slen = u32::from_ne_bytes(body[4..8].try_into().unwrap_or([0; 4]))
                                as usize;
                            if slen > 0 && 8 + slen <= body.len() && body.len() >= 4 {
                                let iface = String::from_utf8_lossy(&body[8..8 + slen - 1]);
                                let ver = u32::from_ne_bytes(
                                    body[body.len() - 4..].try_into().unwrap_or([0; 4]),
                                );
                                if iface == "org_kde_kwin_keystate" && ver >= 5 {
                                    has_c.store(true, Ordering::Relaxed);
                                    keystate_id = wl_bind(rfd, &mut last_id, name, &iface, 5);
                                    wl_send(rfd, keystate_id, 0, &[]);
                                } else if iface == "wl_seat" && keyboard_id == 0 {
                                    let seat = wl_bind(rfd, &mut last_id, name, &iface, 1);
                                    last_id += 1;
                                    keyboard_id = last_id;
                                    wl_send(rfd, seat, 1, &[keyboard_id]);
                                }
                            }
                        }
                        _ if from == keystate_id && opcode == 0 && body.len() >= 8 => {
                            let key = u32::from_ne_bytes(body[0..4].try_into().unwrap_or([0; 4]));
                            let st = u32::from_ne_bytes(body[4..8].try_into().unwrap_or([0; 4]));
                            let mod_bits = match key {
                                3 => KeyModifiers::ALT.bits(),
                                4 => KeyModifiers::CONTROL.bits(),
                                5 => KeyModifiers::SHIFT.bits(),
                                6 => KeyModifiers::WIN.bits(),
                                _ => 0,
                            };
                            if mod_bits != 0 {
                                if st == KEYSTATE_PRESSED {
                                    down_c.fetch_or(mod_bits, Ordering::Relaxed);
                                } else {
                                    let prev = down_c.fetch_and(!mod_bits, Ordering::Relaxed);
                                    if prev & mod_bits != 0 {
                                        let now = now_ms();
                                        let last_rel = rel_c.swap(now, Ordering::Relaxed);
                                        if now - last_rel < RELEASE_GRACE_MS {
                                            recent_c.fetch_or(mod_bits, Ordering::Relaxed);
                                        } else {
                                            recent_c.store(mod_bits, Ordering::Relaxed);
                                        }
                                    }
                                }
                            }
                        }
                        _ if from == keyboard_id && opcode == 0 && body.len() >= 8 => {
                            let size = u32::from_ne_bytes(body[4..8].try_into().unwrap_or([0; 4]))
                                as usize;
                            if let Some(kfd) = fds.pop_front()
                                && let Some(bytes) = read_keymap_fd(kfd, size)
                            {
                                match extract_digit_symbols(&bytes) {
                                    Some(map) => {
                                        if let Ok(mut g) = ds_c.lock() {
                                            *g = map;
                                        }
                                    }
                                    None => {
                                        Log::warn(
                                            "libxkbcommon absente : Mod+1 à 9 peuvent rester muets sur un clavier AZERTY.",
                                        );
                                    }
                                }
                                lc_c.store(true, Ordering::Relaxed);
                                if wakeup_fd >= 0 {
                                    let b: u8 = 1;
                                    // SAFETY: Écriture non bloquante d'un octet dans wakeup_pipe.
                                    unsafe {
                                        let _ = libc::write(
                                            wakeup_fd,
                                            (&b as *const u8).cast(),
                                            1,
                                        );
                                    }
                                }
                            }
                        }
                        _ => {}
                    }
                    at += size;
                }
                if at > 0 {
                    buf.copy_within(at..length, 0);
                    length -= at;
                }
            }
            down_c.store(0, Ordering::Relaxed);
        });

        Ok(Self {
            down,
            recent,
            released_at,
            has_key_state,
            layout_changed,
            digit_symbols,
            _socket: Some(sock),
        })
    }

    pub fn is_down(&self, modifier: KeyModifiers) -> bool {
        let bits = modifier.bits();
        if self.down.load(Ordering::Relaxed) & bits != 0 {
            return true;
        }
        let rec = self.recent.load(Ordering::Relaxed);
        rec & bits != 0 && now_ms() - self.released_at.load(Ordering::Relaxed) < RELEASE_GRACE_MS
    }

    pub fn has_key_state(&self) -> bool {
        self.has_key_state.load(Ordering::Relaxed)
    }

    pub fn digit_symbols(&self) -> HashMap<char, Vec<i32>> {
        self.digit_symbols
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .clone()
    }

    pub fn take_layout_changed(&self) -> bool {
        self.layout_changed.swap(false, Ordering::Relaxed)
    }
}
