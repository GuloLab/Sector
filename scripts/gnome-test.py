#!/usr/bin/env python3
"""Test de bout en bout de Sector sous GNOME (Wayland) : l'exécutable réel, dans un GNOME Shell virtuel invisible.

    scripts/gnome-test.py <dossier ou exécutable Sector> [--shots DOSSIER] [--part placement|glisser|ecrans|repos|arret|installation]

Paquets : gnome-shell (50 ou plus), gnome-text-editor, xwayland, dbus, libglib2.0-bin, python3-dbus. Aucun effet sur le bureau :
session, bus, configuration et dossiers personnels sont temporaires. Une extension propre au test lit l'état du shell et
simule clavier et souris. Code de sortie : nombre d'échecs.
"""
import json, os, shutil, signal, subprocess, sys, tempfile, time
import dbus

args = sys.argv[1:]
shots = args.pop(args.index("--shots") + 1) if "--shots" in args else None
part = args.pop(args.index("--part") + 1) if "--part" in args else None
args = [a for a in args if a not in ("--shots", "--part")]
exe = os.path.abspath(args[0])
exe = os.path.join(exe, "Sector") if os.path.isdir(exe) else exe
source = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "Sector.Desktop", "Gnome")
UUID = "sector@gulolab.fr"

if not part:
    # Chaque partie a sa propre session : elles tournent ensemble.
    names = ("placement", "glisser", "ecrans", "repos", "arret", "installation")
    runs = [subprocess.Popen([sys.executable, "-u", __file__, *sys.argv[1:], "--part", n], stdout=subprocess.PIPE, text=True) for n in names]
    for n, r in zip(names, runs):
        print(f"── {n} ──\n{r.communicate()[0]}", flush=True)
    sys.exit(min(sum(r.returncode for r in runs), 100))

home = tempfile.mkdtemp(prefix="sector-test-")
os.chmod(home, 0o700)
config = os.path.join(home, "config.json")
logs = os.path.join(home, "logs")
shell_log = os.path.join(home, "shell.log")
extensions = os.path.join(home, "data", "gnome-shell", "extensions")
started, failures = [], []


def spawn(*cmd, log=None, **kw):
    out = open(log, "a") if log else subprocess.DEVNULL
    p = subprocess.Popen(cmd, stdout=out, stderr=out, start_new_session=True, **kw)
    started.append(p)
    return p


def wait(cond, seconds=5.0):
    """Première valeur vraie de cond(), et le temps écoulé en ms."""
    t0 = time.perf_counter()
    while True:
        v = cond()
        ms = (time.perf_counter() - t0) * 1000
        if v or ms > seconds * 1000:
            return v, ms
        time.sleep(0.002)


# ── Session GNOME virtuelle ──

for v in ("DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY"):
    os.environ.pop(v, None)
os.environ.update(
    HOME=home, XDG_RUNTIME_DIR=home, XDG_CONFIG_HOME=home + "/config", XDG_DATA_HOME=home + "/data", XDG_CACHE_HOME=home + "/cache",
    LANG="C.UTF-8", XDG_SESSION_TYPE="wayland", XDG_CURRENT_DESKTOP="GNOME", GSETTINGS_BACKEND="keyfile", NO_AT_BRIDGE="1",
    DBUS_SESSION_BUS_ADDRESS=f"unix:path={home}/bus", DBUS_SYSTEM_BUS_ADDRESS=f"unix:path={home}/system")

# Lit l'état du shell et simule les entrées. Propre au test, jamais livrée.
OBSERVER = '''import Clutter from 'gi://Clutter'; import Gio from 'gi://Gio'; import GLib from 'gi://GLib'; import Shell from 'gi://Shell';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
const XML = '<node><interface name="test.Eval"><method name="Eval"><arg type="s" direction="in"/><arg type="s" direction="out"/></method></interface></node>';
export default class { enable() {
  const seat = (global.stage.context?.get_backend() ?? Clutter.get_default_backend()).get_default_seat(), T = () => GLib.get_monotonic_time();
  const kb = seat.create_virtual_device(Clutter.InputDeviceType.KEYBOARD_DEVICE), pt = seat.create_virtual_device(Clutter.InputDeviceType.POINTER_DEVICE);
  const key = (code, down) => kb.notify_key(T(), code, down ? Clutter.KeyState.PRESSED : Clutter.KeyState.RELEASED);
  const env = {Clutter, Gio, GLib, Shell, Main, kb, pt, T, key,
    move: (x, y) => pt.notify_absolute_motion(T(), x, y),
    button: down => pt.notify_button(T(), Clutter.BUTTON_PRIMARY, down ? Clutter.ButtonState.PRESSED : Clutter.ButtonState.RELEASED),
    win: id => global.get_window_actors().map(a => a.meta_window).find(w => String(w.get_id()) === id),
    ext: () => Main.extensionManager.lookup('%s')?.stateObj,
    shot: path => { const f = Gio.File.new_for_path(path).replace(null, false, 0, null);
      new Shell.Screenshot().screenshot(false, f, (o, r) => { o.screenshot_finish(r); f.close(null); }); return true; } };
  this.o = Gio.DBusExportedObject.wrapJSObject(XML, { Eval(code) {
    try { return JSON.stringify(new Function(...Object.keys(env), code)(...Object.values(env)) ?? null); }
    catch (e) { return JSON.stringify({error: String(e)}); } } });
  this.o.export(Gio.DBus.session, '/Test'); } disable() { this.o.unexport(); } }''' % UUID


def write_extension(uuid, files):
    os.makedirs(os.path.join(extensions, uuid), exist_ok=True)
    for name, text in files.items():
        with open(os.path.join(extensions, uuid, name), "w") as f:
            f.write(text)


def install_ours():
    write_extension(UUID, {n: open(os.path.join(source, n)).read() for n in ("extension.js", "metadata.json")})


def settings(enabled, layout="us"):
    os.makedirs(home + "/config/glib-2.0/settings", exist_ok=True)
    with open(home + "/config/glib-2.0/settings/keyfile", "w") as f:
        f.write(f"[org/gnome/shell]\nenabled-extensions={enabled!r}\ndisable-user-extensions=false\nwelcome-dialog-last-shown-version='999'\n"
                f"[org/gnome/desktop/input-sources]\nsources=[('xkb', '{layout}')]\n[org/gnome/desktop/interface]\nenable-hot-corners=false\n")


def ev(code):
    """Exécute du JavaScript dans le shell (corps de fonction : « return … »)."""
    r = json.loads(bus.call_blocking("org.gnome.Shell", "/Test", "test.Eval", "Eval", "s", (code,), timeout=10))
    if isinstance(r, dict) and "error" in r:
        raise RuntimeError(f"{r['error']} dans : {code[:120]}")
    return r


def start_shell():
    p = spawn("gnome-shell", "--headless", "--wayland", "--virtual-monitor", "1920x1080", "--virtual-monitor", "1920x1080", log=shell_log)
    wait(lambda: bus.name_has_owner("org.gnome.Shell") and try_ev("return 1") == 1, 30)
    # GNOME ouvre la vue d'ensemble à l'ouverture de session ; la fermer avant la fin du démarrage bloquerait le clavier
    wait(lambda: try_ev("return Main.layoutManager._startingUp") is False, 15)
    try_ev("Main.overview.hide()")
    wait(lambda: try_ev("return Main.overview.visible") is False, 3)
    return p


def try_ev(code):
    try:
        return ev(code)
    except Exception:
        return None


# ── Lecture de l'état et entrées ──

def windows():
    return ev("""const f = global.display.focus_window; return global.display.sort_windows_by_stacking(global.get_window_actors().map(a => a.meta_window)
        .filter(w => !w.is_override_redirect())).map(w => { const r = w.get_frame_rect(); return {id: String(w.get_id()), title: w.get_title() ?? '',
        r: [r.x, r.y, r.x + r.width, r.y + r.height], max: w.is_maximized(), full: w.is_fullscreen(), active: w === f}; })""")


def info(win): return next((w for w in windows() if w["id"] == win), None)
def rect(win): return tuple(info(win)["r"])
def find(text): return next((w["id"] for w in windows() if text in w["title"]), None)
def near(a, b, tol=2): return all(abs(x - y) <= tol for x, y in zip(a, b))
def overlay(): return ev("const o = ext()?._overlay; return o ? o.get_children().length : 0")
def screens(): return ev("""const ws = global.workspace_manager.get_active_workspace(); return Main.layoutManager.monitors.map(m => {
    const a = ws.get_work_area_for_monitor(m.index); return {r: [m.x, m.y, m.x + m.width, m.y + m.height], a: [a.x, a.y, a.x + a.width, a.y + a.height]}; })""")


def activate(win):
    ev(f"Main.activateWindow(win('{win}'))")
    wait(lambda: info(win)["active"], 2)


def free(win, x, y, width, height):
    """Fenêtre libre, à la souris : hors de toute zone pour Sector."""
    ev(f"const w = win('{win}'); if (w.is_fullscreen()) w.unmake_fullscreen(); w.unmaximize(); w.move_resize_frame(true, {x}, {y}, {width}, {height})")
    wait(lambda: near(rect(win), (x, y, x + width, y + height)), 2)
    time.sleep(0.4)
    return rect(win)


CTRL, ALT, META, SHIFT, F11, NUM, CAPS = 29, 56, 125, 42, 87, 69, 58
KEYS = {"1": 2, "2": 3, "3": 4, "4": 5, "Left": 105, "Return": 28, "space": 57, "m": 50, "z": 44, "Tab": 15}


def combo(*codes):
    ev(f"const c = {list(codes)}; for (const k of c) key(k, true); for (const k of c.reverse()) key(k, false)")
    time.sleep(0.05)


def mod(name): combo(CTRL, ALT, META, KEYS[name])


def drag(win, x1, y1, *modifiers, drop=True, name=None):
    l, t, r, _ = rect(win)
    x, y = l + (r - l) // 4, t + 14  # barre de titre, entre les boutons et le titre (bouton chez Text Editor)
    for dx in (-6, 0):  # survol : la décoration doit voir le pointeur avant le clic
        ev(f"move({x + dx}, {y})")
        time.sleep(0.08)
    ev("button(true)")
    time.sleep(0.1)
    for dx in (4, 8, 12):  # seuil de glisser
        ev(f"move({x + dx}, {y})")
        time.sleep(0.03)
    x += 12
    for i in range(1, 13):
        if i == 4:
            for m in modifiers:
                ev(f"key({m}, true)")
        ev(f"move({x + (x1 - x) * i // 12}, {y + (y1 - y) * i // 12})")
        time.sleep(0.03)
    time.sleep(0.3)
    if name:
        shot(name)
    if not drop:
        return
    ev("button(false)")
    time.sleep(0.05)
    for m in modifiers:
        ev(f"key({m}, false)")


def shot(name):
    if shots:
        os.makedirs(shots, exist_ok=True)
        ev(f"return shot({json.dumps(os.path.abspath(os.path.join(shots, f'gnome-{name}.png')))})")
        time.sleep(0.5)


# ── Vérifications ──

def check(name, ok, detail=""):
    print(("OK     " if ok else "ÉCHEC  ") + name + (f"  [{detail}]" if detail != "" else ""), flush=True)
    if not ok:
        failures.append(name)


# Les machines de GitHub sont lentes et partagées : seuils plus larges là-bas, stricts dans test-linux.ps1.
CI = os.environ.get("CI") == "true"
IDLE = 1.0 if CI else 0.5


def check_rect(name, win, want, limit=100.0, tol=2):
    limit *= 3 if CI else 1
    ok, ms = wait(lambda: near(rect(win), want, tol), 1.5)
    time.sleep(0.3)  # la position doit aussi tenir
    now = rect(win)
    check(name, bool(ok) and near(now, want, tol) and ms <= limit, f"{ms:.0f} ms, {now}, voulu {tuple(want)}")


# ── Sector ──

GAP = 8


def zones(left, top, right, bottom):
    """Disposition « 4 quarts » avec la marge du test."""
    cx, cy, h = (left + right) // 2, (top + bottom) // 2, GAP // 2
    xs, ys = ((left + GAP, cx - h), (cx + h, right - GAP)), ((top + GAP, cy - h), (cy + h, bottom - GAP))
    return [(l, t, r_, b) for t, b in ys for l, r_ in xs]


def write_config(**extra):
    with open(config, "w") as f:
        json.dump({"version": 2, "language": "fr", "gap": GAP, "defaultLayoutId": "grid2x2", "rules": [
            {"process": "Sector", "titleContains": "Avec règle", "action": "Zone", "monitor": 1, "zones": [3]}], **extra}, f)


def x11_env(): return dict(os.environ, DISPLAY=ev("return GLib.getenv('DISPLAY')"), XAUTHORITY=ev("return GLib.getenv('XAUTHORITY')"))
def run(*extra): return spawn(exe, "--config", config, "--log-dir", logs, "--verbose", *extra, log=home + "/app.log", env=x11_env())
def log_text(): return "".join(open(os.path.join(logs, f), encoding="utf-8-sig").read() for f in sorted(os.listdir(logs))) if os.path.isdir(logs) else ""


def start_app(*extra):
    n = log_text().count("Moteur démarré")
    p = run(*extra)
    ok, ms = wait(lambda: log_text().count("Moteur démarré") > n, 20)
    time.sleep(0.7)
    return p, ok, ms


def opened(*cmd, **kw):
    before = {w["id"] for w in windows()}
    spawn(*cmd, **kw)
    # Une fenêtre pas encore affichée mesure 0 × 0 et ne peut pas devenir active.
    new, _ = wait(lambda: next((w["id"] for w in windows() if w["id"] not in before and w["r"][2] > w["r"][0]), None), 20)
    time.sleep(0.6)
    return new


def cpu_ticks(p):
    f = open(f"/proc/{p.pid}/stat").read().rsplit(")", 1)[1].split()
    return int(f[11]) + int(f[12])


def memory(p):
    v = dict(line.split(":", 1) for line in open(f"/proc/{p.pid}/status") if ":" in line)
    return int(v["VmRSS"].split()[0]) // 1024, int(v["RssAnon"].split()[0]) // 1024


def connected(): return ev("return ext()?._client ?? null") is not None


def monitors_config(scale=None, second=True):
    """Écran de droite mis à l'échelle, débranché ou rebranché (configuration temporaire de Mutter)."""
    dc = dbus.Interface(bus.get_object("org.gnome.Mutter.DisplayConfig", "/org/gnome/Mutter/DisplayConfig"), "org.gnome.Mutter.DisplayConfig")
    serial, monitors, logical, props = dc.GetCurrentState()
    outputs = []
    for m in monitors:
        connector = m[0][0]
        mode = next((md for md in m[1] if md[6].get("is-current")), m[1][0])
        outputs.append((connector, mode[0], [float(s) for s in mode[5]]))
    layout = []
    x = 0
    for i, (connector, mode, scales) in enumerate(outputs):
        if i == 1 and not second:
            continue
        s = 1.0
        if i == 1 and scale:
            s = min(scales, key=lambda v: abs(v - scale))
        layout.append(dbus.Struct((dbus.Int32(x), dbus.Int32(0), dbus.Double(s), dbus.UInt32(0), dbus.Boolean(i == 0),
                                   [dbus.Struct((connector, mode, dbus.Dictionary({}, signature="sv")))]), signature=None))
        x += round(1920 / s) if int(props.get("layout-mode", 1)) == 1 else 1920
    dc.ApplyMonitorsConfig(serial, dbus.UInt32(1), layout, dbus.Dictionary({}, signature="sv"))
    time.sleep(1.8)


def placement(shell, app, a, b, W, Z, Y):
    for win, kind in ((a, "Wayland"), (b, "X11")):
        activate(win)
        free(win, 300, 200, 700, 500)
        for n in (1, 2, 3, 4):
            mod(str(n))
            check_rect(f"{kind} : envoyer dans la zone {n}", win, Z[n - 1])
        mod("Left")
        check_rect(f"{kind} : flèche gauche, zone voisine", win, Z[2])
        origin = free(win, 300, 200, 700, 500)
        mod("m")
        time.sleep(0.5)
        check(f"{kind} : Mod+M, agrandie dans sa zone", any(near(rect(win), q) for q in Z), rect(win))
        mod("m")
        check_rect(f"{kind} : Mod+M, retour exact à la taille libre", win, origin, tol=0)
        mod("2")
        time.sleep(0.5)
        mod("Return")
        ok, ms = wait(lambda: info(win)["max"] and near(rect(win), W), 1.5)
        check(f"{kind} : Mod+Entrée, écran entier", ok, f"{ms:.0f} ms, {rect(win)}")
        time.sleep(0.5)
        mod("Return")
        check_rect(f"{kind} : Mod+Entrée, retour à la zone", win, Z[1], limit=600)

    # Mod+Z : écran entier, puis retour de chacune dans sa zone
    activate(a)
    mod("m")
    time.sleep(0.5)
    activate(b)
    mod("3")
    time.sleep(0.5)
    mod("m")
    time.sleep(0.5)
    mod("z")
    time.sleep(0.8)
    full = [rect(a), rect(b)]
    check("Mod+Z : écran entier", all(q[2] - q[0] > 1800 and q[3] - q[1] > 1000 for q in full), full)
    mod("z")
    time.sleep(0.8)
    check_rect("Mod+Z : A retrouve sa zone", a, Z[1])
    check_rect("Mod+Z : B retrouve sa zone", b, Z[2])

    # Verr Num, Verr Maj, puis clavier AZERTY (disposition changée en cours de route)
    activate(a)
    for lock, k in ((NUM, "4"), (CAPS, "1")):
        combo(lock)
        time.sleep(0.1)
        mod(k)
        check_rect(f"raccourci avec {'Verr Num' if lock == NUM else 'Verr Num et Verr Maj'}", a, Z[int(k) - 1])
    combo(CAPS)
    combo(NUM)
    ev("new Gio.Settings({schema_id: 'org.gnome.desktop.input-sources'}).set_value('sources', new GLib.Variant('a(ss)', [['xkb', 'fr']]))")
    time.sleep(0.8)
    mod("2")
    check_rect("clavier AZERTY : touche 2 (« é »)", a, Z[1])
    ev("new Gio.Settings({schema_id: 'org.gnome.desktop.input-sources'}).set_value('sources', new GLib.Variant('a(ss)', [['xkb', 'us']]))")
    time.sleep(0.8)
    mod("4")
    check_rect("retour au clavier QWERTY", a, Z[3])


def glisser(shell, app, a, b, W, Z, Y):
    # Zones affichées sans voler le focus
    activate(a)
    mod("space")
    ok, ms = wait(lambda: overlay() >= 8, 1)
    time.sleep(0.3)
    shot("zones")
    check("Mod+Espace : zones affichées sur les deux écrans", ok, f"{ms:.0f} ms, {overlay()} éléments")
    check("Mod+Espace : focus conservé", info(a)["active"], ev("return global.display.focus_window?.get_title() ?? 'aucun'"))
    ok, _ = wait(lambda: overlay() == 0, 4)
    check("zones effacées", ok)

    # Glisser, pour les deux sortes de fenêtres (barre de titre dessinée par l'application ou par GNOME)
    for win, kind in ((a, "Wayland"), (b, "X11")):
        activate(win)
        free(win, 300, 200, 700, 500)
        x, y = (Z[0][0] + Z[0][2]) // 2, (Z[0][1] + Z[0][3]) // 2
        drag(win, x, y, SHIFT, name=f"glisser-{kind}")
        check_rect(f"{kind} : Maj+glisser, déposée dans la zone 1", win, Z[0], limit=400)
        free(win, 300, 200, 700, 500)
        drag(win, Y[1][0] + 200, Y[1][1] + 200, SHIFT)
        check_rect(f"{kind} : Maj+glisser vers l'autre écran", win, Y[1], limit=400)
    activate(a)
    free(a, 40, 200, 700, 500)
    drag(a, 1400, 300, SHIFT, CTRL)
    time.sleep(0.6)
    check_rect("Maj+Ctrl+glisser : zones 1 et 2 réunies", a, (*Z[0][:2], *Z[1][2:]), limit=400)
    free(a, 300, 200, 700, 500)
    mod("m")
    time.sleep(0.5)
    drag(a, 1000, 500)
    time.sleep(0.6)
    now = rect(a)
    check("glisser hors de la zone : taille libre retrouvée", near((now[2] - now[0], now[3] - now[1]), (700, 500)), now)
    free(a, 300, 200, 700, 500)
    drag(a, 900, 600)
    time.sleep(0.5)
    check("glisser sans Maj : aucune zone", overlay() == 0 and not any(near(rect(a), q) for q in Z), rect(a))

    # Plein écran : GNOME le garde sur l'écran entier (pas de « plein écran dans la zone »)
    mod("1")
    time.sleep(0.5)
    combo(F11)
    ok, ms = wait(lambda: info(a)["full"], 2)
    time.sleep(0.5)
    check("F11 : plein écran sur l'écran entier", info(a)["full"] and near(rect(a), (0, 0, 1920, 1080)), f"{ms:.0f} ms, {rect(a)}")
    combo(F11)
    wait(lambda: not info(a)["full"], 2)
    check_rect("F11 : retour à la zone", a, Z[0], limit=800)


def ecrans(shell, app, a, b, W, Z, Y):
    # Règle, fenêtres empilées
    c = opened(exe, "--test-window", "Avec règle", env=x11_env())
    check_rect("règle : nouvelle fenêtre dans la zone 3", c, Z[2], limit=1500)
    activate(a)
    mod("3")
    ok, _ = wait(lambda: overlay() > 0, 1.5)
    shot("pile")
    check("deux fenêtres dans une zone : pile signalée", ok)
    ev(f"win('{c}').delete(global.get_current_time())")

    # Deux écrans d'échelles différentes, débranché puis rebranché
    monitors_config(scale=2)
    right = screens()[1]["a"]
    check("échelle 200 % : écran de droite décrit par GNOME", right[2] - right[0] in (960, 1920), right)
    Y = zones(*right)
    activate(b)
    free(b, right[0] + 100, 100, 400, 300)
    for n in (1, 4):
        mod(str(n))
        check_rect(f"écran à 200 % : zone {n}", b, Y[n - 1])
    activate(a)
    free(a, right[0] + 100, 100, 400, 300)
    mod("2")
    check_rect("écran à 200 % : application Wayland, zone 2", a, Y[1])
    free(a, 300, 200, 700, 500)
    mod("1")
    time.sleep(0.5)
    monitors_config(second=False)
    check("écran débranché : un seul écran", len(screens()) == 1, screens())
    now = rect(b)
    check("écran débranché : fenêtre visible", now[0] >= -20 and now[1] >= -5 and now[2] <= 1940 and now[3] <= 1100, now)
    monitors_config(scale=2)
    check_rect("écran rebranché : fenêtre replacée", b, Y[3], limit=1500)
    check_rect("écran rebranché : l'autre n'a pas bougé", a, Z[0])
    monitors_config()


def idle_cpu(*procs):
    """Processeur de chaque processus sur 10 s, une fois finie la compilation à la volée de .NET qui suit chaque action.
    Au-dessus du seuil, deux autres essais, et le plus bas compte : GNOME Shell a des sursauts isolés
    de 50 ms après l'usage d'une fenêtre, puis plus rien ; un réveil périodique, lui, se voit à chaque essai."""
    time.sleep(5)
    best = [float("inf")] * len(procs)
    for _ in range(3):
        t0 = [cpu_ticks(p) for p in procs]
        time.sleep(10)
        best = [min(b, (cpu_ticks(p) - t) / os.sysconf("SC_CLK_TCK") / 10 * 100) for b, p, t in zip(best, procs, t0)]
        if max(best) < IDLE:
            break
    return best


def repos(shell, app, a, b, W, Z, Y):
    # Verrouillage de l'écran : GNOME désactive puis réactive les extensions
    activate(a)
    ev(f"Main.extensionManager.disableExtension('{UUID}')")
    time.sleep(0.5)
    ev(f"Main.extensionManager.enableExtension('{UUID}')")
    ok, ms = wait(connected, 3)
    time.sleep(0.8)
    check("extension relancée : Sector reprend", ok, f"{ms:.0f} ms")
    mod("1")
    check_rect("extension relancée : raccourcis repris", a, Z[0], limit=300)

    # Fenêtre principale
    second = run("--ui")
    ok, ms = wait(lambda: find("Sector — "), 10)
    check("relance : la fenêtre principale s'ouvre", bool(ok), f"{ms:.0f} ms, lancement compris")
    check("relance : une seule instance", second.wait(10) == 0)
    time.sleep(1)
    shot("principale")
    if ok:
        ev(f"win('{find('Sector — ')}').delete(global.get_current_time())")

    # Repos : aucun réveil périodique, ni de Sector ni de son extension (GNOME Shell comparé à lui-même sans Sector)
    activate(a)
    mod("4")
    check_rect("raccourci avant le repos", a, Z[3])
    activate(b)  # sans curseur de texte : celui de Text Editor fait redessiner GNOME Shell pendant 10 s
    cpu, scpu = idle_cpu(app, shell)
    rss, private = memory(app)
    run("--exit").wait(10)
    app.wait(10)
    activate(a)
    activate(b)
    base, = idle_cpu(shell)
    check(f"repos : moins de {IDLE} % de processeur", cpu < IDLE and scpu - base < IDLE,
          f"{cpu:.2f} %, GNOME Shell {scpu:.2f} % ({base:.2f} % sans Sector), mémoire {rss} Mo dont {private} Mo privés")


def released(): return ev("const e = ext(); return !e._client && !e._overlay")


def arret(shell, app, a, b, W, Z, Y):
    run("--exit").wait(10)
    check("--exit : arrêt propre", app.wait(10) == 0, f"code {app.returncode}")
    check("arrêt : l'extension a tout rendu", released())

    # Arrêt brutal pendant que les zones sont affichées : l'extension les efface et lâche les raccourcis
    app, ok, _ = start_app()
    activate(a)
    free(a, 300, 200, 700, 500)
    mod("m")
    time.sleep(0.5)
    inside = rect(a)
    mod("space")
    wait(lambda: overlay() > 0, 1)
    app.send_signal(signal.SIGKILL)
    app.wait()
    ok, ms = wait(released, 3)
    check("arrêt brutal : zones effacées, raccourcis lâchés", ok, f"{ms:.0f} ms")
    check("arrêt brutal : la fenêtre reste où elle est", near(rect(a), inside), rect(a))
    app, ok, _ = start_app()
    activate(a)
    mod("1")
    check_rect("relance après un arrêt brutal", a, Z[0])
    app.terminate()
    check("fin de session (SIGTERM) : arrêt propre", app.wait(10) == 0, f"code {app.returncode}")
    check("SIGTERM : l'extension a tout rendu", wait(released, 3)[0])

    # Mode « dans la zone » : Agrandir (bouton, double-clic) remplit seulement la zone, en fenêtre normale (Mutter refuse
    # de changer la taille d'une fenêtre agrandie)
    write_config(maximizeMode="Native")
    app, ok, _ = start_app()
    for win, kind in ((a, "Wayland"), (b, "X11")):
        activate(win)
        free(win, 300, 200, 700, 500)
        ev(f"win('{win}').maximize()")
        ok, ms = wait(lambda: not info(win)["max"] and any(near(rect(win), q) for q in Z), 2)
        check(f"{kind} : mode « dans la zone », Agrandir remplit la zone", ok, f"{ms:.0f} ms, {rect(win)}")
    run("--exit").wait(10)
    app.wait(10)

    # GNOME Shell s'arrête net : Sector aussi (Xwayland disparaît avec lui)
    app, ok, _ = start_app()
    shell.kill()
    ok, ms = wait(lambda: app.poll() is not None, 10)
    check("arrêt brutal de GNOME Shell : Sector s'arrête", ok, f"{ms:.0f} ms, code {app.returncode}")


def dialog(text, keys):
    """Répond à la boîte de dialogue de Sector dont le texte n'est pas lisible ici : titre « Sector »."""
    win, ms = wait(lambda: find("Sector") if any(w["title"] == "Sector" for w in windows()) else None, 15)
    win = next((w["id"] for w in windows() if w["title"] == "Sector"), None)
    check(f"boîte de dialogue : {text}", win is not None, f"{ms:.0f} ms")
    if win:
        activate(win)
        time.sleep(0.4)
        shot("dialogue-" + text.split()[0])
        for k in keys:
            combo(*k)
            time.sleep(0.15)
    return win


def installation():
    """Extension absente, installée sur proposition, active à la session suivante ; puis désactivée, et réactivée."""
    def state(): return try_ev(f"return Main.extensionManager.lookup('{UUID}')?.state")
    settings(["observer@sector.test"])
    shell = start_shell()
    write_config()
    app = run()
    dialog("proposer l'installation", [(SHIFT, KEYS["Tab"]), (KEYS["Return"],)])  # « Oui » ; Entrée seule refuserait
    want = {n: open(os.path.join(source, n)).read() for n in ("extension.js", "metadata.json")}
    def same(): return all(os.path.exists(f := os.path.join(extensions, UUID, n)) and open(f).read() == t for n, t in want.items())
    check("installée dans les extensions de l'utilisateur", wait(same, 5)[0])
    def listed(): return subprocess.run(["gsettings", "get", "org.gnome.shell", "enabled-extensions"], capture_output=True, text=True).stdout.strip()
    wait(lambda: UUID in listed(), 5)  # inscrite juste après la copie des fichiers
    check("inscrite parmi les extensions activées", UUID in listed() and "observer@sector.test" in listed(), listed())
    dialog("fermer et rouvrir la session", [(KEYS["Return"],)])
    check("Sector attend la session suivante", app.wait(10) == 3, f"code {app.returncode}")

    # Session suivante
    shell.terminate()
    shell.wait(10)
    shell = start_shell()
    check("session suivante : extension active", wait(lambda: state() == 1, 5)[0])  # chargée après celle du test
    app, ok, ms = start_app()
    check("session suivante : démarrage", ok, f"{ms:.0f} ms")
    a = opened("gnome-text-editor")
    activate(a)
    Z = zones(*screens()[0]["a"])
    mod("1")
    check_rect("session suivante : raccourci", a, Z[0])
    run("--exit").wait(10)
    app.wait(10)

    # Désactivée par l'utilisateur : Sector propose de la réactiver, sans changer de session
    ev(f"Main.extensionManager.disableExtension('{UUID}')")
    wait(lambda: try_ev(f"return Main.extensionManager.lookup('{UUID}').state") == 2, 3)
    app = run()
    dialog("proposer l'activation", [(SHIFT, KEYS["Tab"]), (KEYS["Return"],)])
    ok, ms = wait(lambda: "Moteur démarré" in log_text().split("Extension GNOME : en marche non, état 2")[-1], 10)
    check("réactivée : démarrage sans nouvelle session", ok, f"{ms:.0f} ms")
    time.sleep(0.7)
    mod("2")
    check_rect("réactivée : raccourci", a, Z[1])
    run("--exit").wait(10)
    app.wait(10)

    # Fichiers abîmés ou d'une autre version : GNOME met l'extension en erreur, Sector propose de la remplacer
    with open(os.path.join(extensions, UUID, "extension.js"), "w") as f:
        f.write('const e = new Error("abimee expres"); e.stack = ""; throw e;')  # sans pile : une seule ligne, ignorée à la fin
    shell.terminate()
    shell.wait(10)
    shell = start_shell()
    check("extension abîmée : en erreur", wait(lambda: state() == 3, 5)[0])
    app = run()
    dialog("proposer la mise à jour", [(SHIFT, KEYS["Tab"]), (KEYS["Return"],)])
    check("extension abîmée : remplacée", wait(same, 5)[0])
    dialog("rouvrir la session après la mise à jour", [(KEYS["Return"],)])
    check("extension remplacée : Sector attend la session suivante", app.wait(10) == 3, f"code {app.returncode}")


PARTS = {"placement": placement, "glisser": glisser, "ecrans": ecrans, "repos": repos, "arret": arret}


def session(part):
    """Une session neuve, Sector et deux fenêtres, puis la partie demandée."""
    global bus
    spawn("dbus-daemon", "--session", "--nofork", "--address=" + os.environ["DBUS_SESSION_BUS_ADDRESS"])
    # GNOME Shell refuse de démarrer sans bus système : un bus vide suffit
    spawn("dbus-daemon", "--session", "--nofork", "--address=" + os.environ["DBUS_SYSTEM_BUS_ADDRESS"])
    wait(lambda: os.path.exists(home + "/bus") and os.path.exists(home + "/system"))
    bus = dbus.bus.BusConnection(os.environ["DBUS_SESSION_BUS_ADDRESS"])
    write_extension("observer@sector.test", {"extension.js": OBSERVER, "metadata.json": json.dumps(
        {"uuid": "observer@sector.test", "name": "Test", "description": "Test", "shell-version": ["50", "51", "52"]})})
    if part == "installation":
        return installation()
    install_ours()
    settings(["observer@sector.test", UUID])
    shell = start_shell()
    if try_ev("return 1") != 1:
        return check("GNOME Shell démarré", False, open(shell_log).read()[-1500:])
    write_config()
    app, ok, ms = start_app()
    check("démarrage", ok and app.poll() is None, f"{ms:.0f} ms")
    if not ok:
        return
    a = opened("gnome-text-editor")                               # application Wayland
    b = opened(exe, "--test-window", "Fenêtre B", env=x11_env())  # application X11, à travers Xwayland
    activate(a)
    left, right = screens()
    PARTS[part](shell, app, a, b, left["a"], zones(*left["a"]), zones(*right["a"]))


try:
    session(part)
    errors = [line for line in log_text().splitlines() if " ERR" in line or "Exception" in line]
    errors += [line.strip() for line in open(shell_log) if (UUID in line or "Sector :" in line) and "abimee expres" not in line] if os.path.exists(shell_log) else []
    check("journaux sans erreur", not errors, " | ".join(errors[:5]))
except Exception as e:
    import traceback
    traceback.print_exc()
    failures.append(repr(e))
finally:
    if failures or shots:
        os.makedirs(shots or tempfile.gettempdir(), exist_ok=True)
        for name, text in (("app", log_text() + (open(home + "/app.log").read() if os.path.exists(home + "/app.log") else "")), ("shell", open(shell_log).read() if os.path.exists(shell_log) else "")):
            with open(os.path.join(shots or tempfile.gettempdir(), f"sector-gnome-{part}-{name}.log"), "w") as f:
                f.write(text)
            print("journal :", f.name)
            if failures:  # intégration continue : seule la sortie reste visible
                print("".join(f"    | {line}\n" for line in text.splitlines()[-25:]))
    for p in reversed(started):
        if p.poll() is None:
            p.terminate()
    time.sleep(0.5)
    for p in started:
        if p.poll() is None:
            p.kill()
    shutil.rmtree(home, ignore_errors=True)
print(f"{part} : {len(failures)} échec(s)" + "".join("\n  - " + f for f in failures))
sys.stdout.flush()
sys.exit(min(len(failures), 100))
