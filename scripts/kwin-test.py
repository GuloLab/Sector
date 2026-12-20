#!/usr/bin/env python3
"""Test de bout en bout de SplitScreen sous KDE Plasma (Wayland) : l'exécutable réel, dans un KWin virtuel invisible.

    scripts/kwin-test.py <dossier ou exécutable SplitScreen> [--shots DOSSIER] [--part placement|glisser|ecrans|repos|arret]

Paquets : kwin-wayland 6, xwayland, qt6-wayland, libkscreen-bin, konsole, dbus, python3-dbus, python3-gi ; kwin-common et un
pilote OpenGL (même logiciel) pour --shots. Aucun effet sur le bureau : session, configuration et dossiers personnels sont
temporaires. Code de sortie : nombre d'échecs.
"""
import json, os, shutil, signal, socket, struct, subprocess, sys, tempfile, threading, time, zlib
import dbus, dbus.service, dbus.mainloop.glib
from gi.repository import GLib

args = sys.argv[1:]
shots = args.pop(args.index("--shots") + 1) if "--shots" in args else None
part = args.pop(args.index("--part") + 1) if "--part" in args else None
args = [a for a in args if a not in ("--shots", "--part")]
exe = os.path.abspath(args[0])
exe = os.path.join(exe, "SplitScreen") if os.path.isdir(exe) else exe

if not part:
    # Chaque partie a sa propre session : elles tournent ensemble.
    names = ("placement", "glisser", "ecrans", "repos", "arret")
    runs = [subprocess.Popen([sys.executable, "-u", __file__, *sys.argv[1:], "--part", n], stdout=subprocess.PIPE, text=True) for n in names]
    for n, r in zip(names, runs):
        print(f"── {n} ──\n{r.communicate()[0]}", flush=True)
    sys.exit(min(sum(r.returncode for r in runs), 100))

home = tempfile.mkdtemp(prefix="splitscreen-test-")
config = os.path.join(home, "config.json")
logs = os.path.join(home, "logs")
kwin_log = os.path.join(home, "kwin.log")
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
        time.sleep(0.001)


# ── Session Plasma virtuelle ──

for v in ("DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY"):
    os.environ.pop(v, None)
os.environ.update(
    HOME=home, XDG_RUNTIME_DIR=home, XDG_CONFIG_HOME=home, XDG_DATA_HOME=home + "/data", XDG_CACHE_HOME=home + "/cache", LANG="C.UTF-8",
    XDG_SESSION_TYPE="wayland", XDG_CURRENT_DESKTOP="KDE", DBUS_SESSION_BUS_ADDRESS=f"unix:path={home}/bus",
    KWIN_WAYLAND_NO_PERMISSION_CHECKS="1", KWIN_SCREENSHOT_NO_PERMISSION_CHECKS="1", KWIN_COMPOSE="O2" if shots else "Q", QT_FORCE_STDERR_LOGGING="1",
    QT_LOGGING_RULES="kwin_scripting.debug=true;js.debug=true;qml.debug=true")
spawn("dbus-daemon", "--session", "--nofork", "--address=" + os.environ["DBUS_SESSION_BUS_ADDRESS"])
wait(lambda: os.path.exists(home + "/bus"))
bus = dbus.bus.BusConnection(os.environ["DBUS_SESSION_BUS_ADDRESS"])


def start_kwin():
    if os.path.exists(home + "/wayland-ss"):
        os.remove(home + "/wayland-ss")
    # KWin donne l'adresse de son serveur X aux programmes qu'il lance : celui-ci la note.
    helper, address = home + "/address.sh", home + "/address"
    with open(helper, "w") as f:
        f.write(f'#!/bin/sh\necho "$DISPLAY $XAUTHORITY" > {address}\n')
    os.chmod(helper, 0o700)
    p = spawn("kwin_wayland", "--virtual", "--xwayland", "--no-lockscreen", "--no-kactivities", "--width", "1920", "--height", "1080",
              "--output-count", "2", "--socket", "wayland-ss", helper, log=kwin_log)
    found, _ = wait(lambda: os.path.exists(address) and bus.name_has_owner("org.kde.KWin") and open(address).read().split(), 20)
    os.environ["WAYLAND_DISPLAY"] = "wayland-ss"
    os.environ["DISPLAY"], os.environ["XAUTHORITY"] = (found + [""])[:2]
    time.sleep(1)
    return p


# ── Observateur indépendant : un second script KWin annonce l'état réel des fenêtres ──

state = {"windows": [], "screens": []}


class Observer(dbus.service.Object):
    @dbus.service.method("test.Observer", in_signature="s", out_signature="")
    def State(self, text):
        global state
        state = json.loads(text)


dbus.mainloop.glib.threads_init()
service_bus = dbus.bus.BusConnection(os.environ["DBUS_SESSION_BUS_ADDRESS"], mainloop=dbus.mainloop.glib.DBusGMainLoop())
Observer(service_bus, "/Observer")
threading.Thread(target=GLib.MainLoop().run, daemon=True).start()
OBSERVER = """
const box = r => [r.x, r.y, r.x + r.width, r.y + r.height];
function send(gone) {
    callDBus("%s", "/Observer", "test.Observer", "State", JSON.stringify({
        windows: workspace.stackingOrder.filter(w => w !== gone).map(w => ({id: String(w.internalId), title: w.caption, cls: String(w.resourceClass), pid: w.pid, r: box(w.frameGeometry),
            max: w.maximizeMode === 3, full: w.fullScreen, min: w.minimized, active: w === workspace.activeWindow})),
        screens: workspace.screenOrder.map(s => ({name: s.name, r: box(s.geometry), scale: s.devicePixelRatio}))}));
}
function add(w) {
    for (const s of [w.frameGeometryChanged, w.maximizedChanged, w.fullScreenChanged, w.captionChanged, w.minimizedChanged]) s.connect(() => send());
    send();
}
workspace.stackingOrder.forEach(add);
workspace.windowAdded.connect(add);
workspace.windowRemoved.connect(gone => send(gone));
for (const s of [workspace.windowActivated, workspace.screensChanged, workspace.screenOrderChanged, workspace.virtualScreenGeometryChanged]) s.connect(() => send());
send();
"""
scripts = 0


def js(code, keep=False):
    """Exécute un script dans KWin."""
    global scripts
    scripts += 1
    name, path = f"test{scripts}", f"{home}/test{scripts}.js"
    with open(path, "w") as f:
        f.write(code)
    number = bus.call_blocking("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting", "loadScript", "ss", (path, name))
    bus.call_blocking("org.kde.KWin", f"/Scripting/Script{number}", "org.kde.kwin.Script", "run", "", ())
    if not keep:
        bus.call_blocking("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting", "unloadScript", "s", (name,))


def on(win, code): js(f"const w = workspace.stackingOrder.find(w => String(w.internalId) === '{win}');\n{code}")


def windows(): return [w for w in state["windows"] if w["cls"]]
def info(win): return next((w for w in state["windows"] if w["id"] == win), None)
def rect(win): return tuple(round(v) for v in info(win)["r"])
def find(text): return next((w["id"] for w in windows() if text in w["title"]), None)
def overlays(): return [w for w in state["windows"] if not w["cls"]]
def near(a, b, tol=2): return all(abs(x - y) <= tol for x, y in zip(a, b))


def activate(win):
    on(win, "workspace.activeWindow = w;")
    wait(lambda: info(win)["active"])
    time.sleep(0.1)


def free(win, x, y, width, height):
    """Place la fenêtre hors de toute zone, comme le ferait l'utilisateur."""
    on(win, f"w.fullScreen = false; w.setMaximize(false, false); w.frameGeometry = {{x: {x}, y: {y}, width: {width}, height: {height}}};")
    time.sleep(0.5)
    return rect(win)


# ── Clavier et souris : client Wayland du protocole org_kde_kwin_fake_input ──

class Input:
    def __init__(self):
        self.socket = socket.socket(socket.AF_UNIX)
        self.socket.connect(home + "/wayland-ss")
        self.buffer = b""
        self.send(1, 1, struct.pack("<I", 2))  # wl_display.get_registry
        self.send(1, 0, struct.pack("<I", 3))  # wl_display.sync
        name = None
        while True:
            target, opcode, body = self.read()
            if target == 3:
                break
            if target == 2 and opcode == 0:
                number, size = struct.unpack_from("<II", body)
                if body[8:8 + size - 1] == b"org_kde_kwin_fake_input":
                    name = number
        iface = b"org_kde_kwin_fake_input\0"
        self.send(2, 0, struct.pack("<II", name, len(iface)) + iface + struct.pack("<II", 4, 4))
        text = struct.pack("<I", 5) + b"test\0\0\0\0"
        self.send(4, 0, text + text)  # authenticate
        time.sleep(0.2)

    def send(self, target, opcode, body=b""): self.socket.sendall(struct.pack("<II", target, (8 + len(body)) << 16 | opcode) + body)

    def read(self):
        while len(self.buffer) < 8 or len(self.buffer) < struct.unpack_from("<I", self.buffer, 4)[0] >> 16:
            self.buffer += self.socket.recv(65536)
        target, head = struct.unpack_from("<II", self.buffer)
        body, self.buffer = self.buffer[8:head >> 16], self.buffer[head >> 16:]
        return target, head & 0xFFFF, body

    def move(self, x, y):
        self.send(4, 9, struct.pack("<ii", int(x * 256), int(y * 256)))
        time.sleep(0.03)

    def button(self, down):
        self.send(4, 2, struct.pack("<II", 0x110, int(down)))
        time.sleep(0.03)

    def key(self, code, down): self.send(4, 10, struct.pack("<II", code, int(down)))

    def combo(self, *codes):
        for c in codes:
            self.key(c, True)
        for c in reversed(codes):
            self.key(c, False)


CTRL, SHIFT, ALT, META, NUM, CAPS, F11 = 29, 42, 56, 125, 69, 58, 87
KEYS = {**{str(n): n + 1 for n in range(1, 10)}, "m": 50, "z": 44, "Return": 28, "space": 57, "Left": 105, "Right": 106, "Next": 109}
io = None


def mod(name): io.combo(CTRL, ALT, META, KEYS[name])


# ── Vérifications ──

def check(name, ok, detail=""):
    print(("OK     " if ok else "ÉCHEC  ") + name + (f"  [{detail}]" if detail != "" else ""), flush=True)
    if not ok:
        failures.append(name)


def check_rect(name, win, want, limit=100.0, tol=2):
    ok, ms = wait(lambda: near(rect(win), want, tol), 1.5)
    time.sleep(0.3)  # la position doit aussi tenir
    now = rect(win)
    check(name, bool(ok) and near(now, want, tol) and ms <= limit, f"{ms:.0f} ms, {now}, voulu {tuple(want)}")


def shot(name):
    if not shots:
        return
    r, w = os.pipe()
    data = []

    def drain():
        while chunk := os.read(r, 1 << 20):
            data.append(chunk)
    t = threading.Thread(target=drain)
    t.start()
    fd = dbus.types.UnixFd(w)
    os.close(w)
    m = bus.call_blocking("org.kde.KWin", "/org/kde/KWin/ScreenShot2", "org.kde.KWin.ScreenShot2", "CaptureWorkspace", "a{sv}h", ({}, fd), timeout=10)
    del fd
    width, height, stride = int(m["width"]), int(m["height"]), int(m["stride"])
    wait(lambda: sum(map(len, data)) >= stride * height, 10)
    d, rows = b"".join(data), bytearray()
    for y in range(height):
        line, out = d[y * stride:y * stride + width * 4], bytearray(width * 3)
        out[0::3], out[1::3], out[2::3] = line[2::4], line[1::4], line[0::4]
        rows += b"\0" + out

    def chunk(kind, body): return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))
    os.makedirs(shots, exist_ok=True)
    with open(os.path.join(shots, f"kwin-{name}.png"), "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(bytes(rows), 1)) + chunk(b"IEND", b""))


# ── SplitScreen ──

GAP = 8


def zones(left, top, right, bottom):
    """Disposition « 4 quarts » avec la marge du test."""
    cx, cy, h = (left + right) // 2, (top + bottom) // 2, GAP // 2
    xs, ys = ((left + GAP, cx - h), (cx + h, right - GAP)), ((top + GAP, cy - h), (cy + h, bottom - GAP))
    return [(l, t, r_, b) for t, b in ys for l, r_ in xs]


def write_config(**extra):
    with open(config, "w") as f:
        json.dump({"version": 2, "language": "fr", "gap": GAP, "defaultLayoutId": "grid2x2", "rules": [
            {"process": "SplitScreen", "titleContains": "Avec règle", "action": "Zone", "monitor": 1, "zones": [3]}], **extra}, f)


def run(*extra): return spawn(exe, "--config", config, "--log-dir", logs, "--verbose", *extra, log=home + "/app.log")


def log_text(): return "".join(open(os.path.join(logs, f), encoding="utf-8-sig").read() for f in sorted(os.listdir(logs))) if os.path.isdir(logs) else ""


def start_app(*extra):
    n = log_text().count("Moteur démarré")
    p = run(*extra)
    ok, ms = wait(lambda: log_text().count("Moteur démarré") > n, 20)
    time.sleep(0.7)
    return p, ok, ms


def opened(*cmd):
    before = {w["id"] for w in windows()}
    spawn(*cmd)
    new, _ = wait(lambda: next((w["id"] for w in windows() if w["id"] not in before), None), 20)
    time.sleep(0.6)
    return new


def cpu_ticks(p):
    f = open(f"/proc/{p.pid}/stat").read().rsplit(")", 1)[1].split()
    return int(f[11]) + int(f[12])


def memory(p):
    v = dict(line.split(":", 1) for line in open(f"/proc/{p.pid}/status") if ":" in line)
    return int(v["VmRSS"].split()[0]) // 1024, int(v["RssAnon"].split()[0]) // 1024


def loaded(p): return bool(bus.call_blocking("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting", "isScriptLoaded", "s", (f"splitscreen-{p.pid}",)))


def screens(*settings):
    subprocess.run(["kscreen-doctor", *settings], check=False, capture_output=True, timeout=20)
    time.sleep(1.8)


def drag(win, x1, y1, *modifiers, drop=True, name=None):
    l, t, r, _ = rect(win)
    x, y = (l + r) // 2, t + 12
    io.move(x, y)
    io.button(True)
    for i in range(1, 13):
        if i == 4:
            for m in modifiers:
                io.key(m, True)
        io.move(x + (x1 - x) * i / 12, y + (y1 - y) * i / 12)
    time.sleep(0.25)
    if name:
        shot(name)
    if not drop:
        return
    io.button(False)
    for m in modifiers:
        io.key(m, False)


def observe():
    global io
    js(OBSERVER % service_bus.get_unique_name(), keep=True)
    io = Input()


def placement(kwin, app, a, b, left, right, Z, Y):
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
        ok, ms = wait(lambda: info(win)["max"] and near(rect(win), left), 1)
        check(f"{kind} : Mod+Entrée, écran entier", ok, f"{ms:.0f} ms, {rect(win)}")
        time.sleep(0.5)
        mod("Return")
        check_rect(f"{kind} : Mod+Entrée, retour à la zone", win, Z[1])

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
    time.sleep(0.6)
    check_rect("Mod+Z : A retrouve sa zone", a, Z[1])
    check_rect("Mod+Z : B retrouve sa zone", b, Z[2])

    # Verr Num, Verr Maj, puis clavier AZERTY (disposition changée en cours de route)
    activate(a)
    for lock, key in ((NUM, "4"), (CAPS, "1")):
        io.combo(lock)
        time.sleep(0.1)
        mod(key)
        check_rect(f"raccourci avec {'Verr Num' if lock == NUM else 'Verr Num et Verr Maj'}", a, Z[int(key) - 1])
    io.combo(CAPS)
    io.combo(NUM)
    with open(home + "/kxkbrc", "w") as f:
        f.write("[Layout]\nLayoutList=fr\nUse=true\n")
    subprocess.run(["dbus-send", "--session", "--type=signal", "/Layouts", "org.kde.keyboard.reloadConfig"], check=False)
    time.sleep(0.8)
    mod("2")
    check_rect("clavier AZERTY : touche 2 (« é »)", a, Z[1])
    os.remove(home + "/kxkbrc")
    subprocess.run(["dbus-send", "--session", "--type=signal", "/Layouts", "org.kde.keyboard.reloadConfig"], check=False)
    time.sleep(0.8)
    mod("4")
    check_rect("retour au clavier QWERTY", a, Z[3])


def glisser(kwin, app, a, b, left, right, Z, Y):
    # Zones affichées sans voler le focus
    mod("space")
    ok, ms = wait(lambda: len(overlays()) >= 2, 1)
    time.sleep(0.4)
    shot("zones")
    check("Mod+Espace : zones affichées sur les deux écrans", ok, f"{ms:.0f} ms")
    check("Mod+Espace : focus conservé", info(a)["active"])
    ok, _ = wait(lambda: not overlays(), 4)
    check("zones effacées", ok, overlays())

    # Glisser
    x, y = (Z[0][0] + Z[0][2]) // 2, (Z[0][1] + Z[0][3]) // 2
    drag(a, x, y, SHIFT, name="glisser")
    check_rect("Maj+glisser : déposée dans la zone 1", a, Z[0], limit=400)
    free(a, 300, 200, 700, 500)
    drag(a, Y[1][0] + 200, Y[1][1] + 200, SHIFT)
    check_rect("Maj+glisser vers l'autre écran", a, Y[1], limit=400)
    free(a, 20, 200, 700, 500)
    drag(a, 1400, 260, SHIFT, CTRL)
    time.sleep(0.6)
    check_rect("Maj+Ctrl+glisser : zones 1 et 2 réunies", a, (*Z[0][:2], *Z[1][2:]), limit=400)
    free(a, 300, 200, 700, 500)
    mod("m")
    time.sleep(0.5)
    drag(a, 1000, 500)
    time.sleep(0.6)
    now = rect(a)
    check("glisser hors de la zone : taille libre retrouvée", near((now[2] - now[0], now[3] - now[1]), (700, 500)), now)

    # Plein écran limité à la zone
    activate(a)
    mod("1")
    time.sleep(0.5)
    io.combo(F11)
    ok, ms = wait(lambda: info(a)["full"] and near(rect(a), Z[0]), 2)
    time.sleep(0.5)
    shot("plein-ecran")
    check("F11 : plein écran limité à la zone", info(a)["full"] and near(rect(a), Z[0]), f"{ms:.0f} ms, {rect(a)}")
    io.combo(F11)
    ok, ms = wait(lambda: not info(a)["full"], 2)
    time.sleep(0.5)
    check_rect("F11 : retour à la zone", a, Z[0], limit=500)


def ecrans(kwin, app, a, b, left, right, Z, Y):
    # Règle, fenêtres empilées
    c = opened(exe, "--test-window", "Avec règle")
    check_rect("règle : nouvelle fenêtre dans la zone 3", c, Z[2], limit=1500)
    activate(a)
    mod("3")
    time.sleep(1)
    shot("pile")
    on(c, "w.closeWindow();")

    names = [s["name"] for s in state["screens"]]
    # Deux écrans d'échelles différentes, débranché puis rebranché
    screens(f"output.{names[1]}.scale.1.5")
    right = state["screens"][1]["r"]
    check("échelle 150 % : écran de droite en unités logiques", near(right, (1920, 0, 3200, 720)), right)
    Y = zones(*right)
    activate(b)
    free(b, right[0] + 200, 100, 500, 400)
    for n in (1, 4):
        mod(str(n))
        check_rect(f"écran à 150 % : zone {n}", b, Y[n - 1])
    activate(a)
    free(a, right[0] + 200, 100, 500, 400)
    mod("2")
    check_rect("écran à 150 % : application Wayland, zone 2", a, Y[1])
    free(a, 300, 200, 700, 500)
    mod("1")
    time.sleep(0.5)
    screens(f"output.{names[1]}.disable")
    check("écran débranché : un seul écran", len(state["screens"]) == 1, state["screens"])
    now = rect(b)
    check("écran débranché : fenêtre visible", now[0] >= -20 and now[1] >= -5 and now[2] <= 1940 and now[3] <= 1100, now)
    screens(f"output.{names[1]}.enable")
    check_rect("écran rebranché : fenêtre replacée", b, Y[3], limit=1500)
    check_rect("écran rebranché : l'autre n'a pas bougé", a, Z[0])
    screens(f"output.{names[1]}.scale.1")


def repos(kwin, app, a, b, left, right, Z, Y):
    # Attente longue : au-delà du délai de 25 s de D-Bus, le canal fonctionne toujours
    time.sleep(26)
    activate(a)
    mod("4")
    check_rect("après 26 s sans ordre (D-Bus abandonne à 25 s)", a, Z[3])

    # Repos, une fois finie la compilation à la volée de .NET qui suit chaque action : aucun réveil périodique
    time.sleep(5)
    t0 = cpu_ticks(app), cpu_ticks(kwin)
    time.sleep(10)
    cpu, kcpu = ((cpu_ticks(p) - t) / os.sysconf("SC_CLK_TCK") / 10 * 100 for p, t in zip((app, kwin), t0))
    rss, private = memory(app)
    check("repos : moins de 0,5 % de processeur", cpu < 0.5 and kcpu < 0.5, f"{cpu:.2f} %, KWin {kcpu:.2f} %, mémoire {rss} Mo dont {private} Mo privés")

    # Fenêtre principale
    second = run("--ui")
    ok, ms = wait(lambda: find("SplitScreen — "), 10)
    check("relance : la fenêtre principale s'ouvre", bool(ok), f"{ms:.0f} ms, lancement compris")
    check("relance : une seule instance", second.wait(10) == 0)
    time.sleep(1)
    shot("principale")
    if ok:
        on(find("SplitScreen — "), "w.closeWindow();")


def arret(kwin, app, a, b, left, right, Z, Y):
    # Arrêt propre : une fenêtre agrandie ou en plein écran retrouve tout l'écran, rien ne reste dans KWin
    write_config(maximizeMode="Native")
    run("--exit").wait(10)
    check("--exit : arrêt propre", app.wait(10) == 0, f"code {app.returncode}")
    check("arrêt : script retiré de KWin", not loaded(app))
    app, ok, _ = start_app()
    activate(a)
    free(a, 300, 200, 700, 500)
    on(a, "w.setMaximize(true, true);")
    ok, ms = wait(lambda: any(near(rect(a), q) for q in Z), 1.5)
    time.sleep(0.5)
    check("mode « dans la zone » : Agrandir remplit la zone", info(a)["max"] and any(near(rect(a), q) for q in Z), f"{ms:.0f} ms, {rect(a)}")
    activate(b)
    free(b, 1100, 600, 500, 400)
    on(b, "w.fullScreen = true;")
    ok, ms = wait(lambda: info(b)["full"] and any(near(rect(b), q) for q in Z), 1.5)
    time.sleep(0.5)
    check("application X11 : plein écran limité à la zone", info(b)["full"] and any(near(rect(b), q) for q in Z), f"{ms:.0f} ms, {rect(b)}")
    run("--exit").wait(10)
    check("arrêt pendant un agrandissement", app.wait(10) == 0, f"code {app.returncode}")
    time.sleep(0.6)
    check("arrêt : fenêtres rendues à l'écran entier", near(rect(a), left) and near(rect(b), left), (rect(a), rect(b)))

    # Arrêt brutal : le script rend les fenêtres et se retire seul
    on(b, "w.fullScreen = false;")
    free(a, 300, 200, 700, 500)
    app, ok, _ = start_app()
    on(a, "w.setMaximize(true, true);")
    wait(lambda: any(near(rect(a), q) for q in Z), 1.5)
    time.sleep(0.5)
    inside = rect(a)
    app.send_signal(signal.SIGKILL)
    app.wait()
    ok, ms = wait(lambda: near(rect(a), left), 3)
    check("arrêt brutal : fenêtre rendue à l'écran entier", ok and not near(inside, left), f"{ms:.0f} ms, {inside} puis {rect(a)}")
    ok, _ = wait(lambda: not loaded(app), 2)
    check("arrêt brutal : script retiré de KWin", ok)
    free(a, 300, 200, 700, 500)
    app, ok, _ = start_app()
    activate(a)
    mod("1")
    check_rect("relance après un arrêt brutal", a, Z[0])
    app.terminate()
    check("fin de session (SIGTERM) : arrêt propre", app.wait(10) == 0, f"code {app.returncode}")
    def kept():
        with open(home + "/kglobalshortcutsrc") as f:
            ours = f.read().partition("[splitscreen]")[2].partition("\n[")[0].split("\n")
        return [line for line in ours if line and not line.startswith("_k_friendly_name")] + [f for f in os.listdir(home) if f.endswith(".qml")]
    wait(lambda: not kept(), 10)  # KDE écrit ce fichier avec retard
    check("aucun raccourci ni fichier laissé", not kept(), kept())

    # KWin s'arrête net : SplitScreen aussi, sans rester en mémoire
    app, ok, _ = start_app()
    kwin.kill()
    ok, ms = wait(lambda: app.poll() is not None, 10)
    check("arrêt brutal de KWin : SplitScreen s'arrête", ok, f"{ms:.0f} ms, code {app.returncode}")


PARTS = {"placement": placement, "glisser": glisser, "ecrans": ecrans, "repos": repos, "arret": arret}


def session(part):
    """Une session neuve, SplitScreen et deux fenêtres, puis la partie demandée."""
    kwin = start_kwin()
    if not bus.name_has_owner("org.kde.KWin"):
        return check("KWin démarré", False, open(kwin_log).read()[-1500:])
    observe()
    wait(lambda: state["screens"])
    left, right = (s["r"] for s in state["screens"])
    write_config()
    app, ok, ms = start_app()
    check("démarrage", ok and app.poll() is None, f"{ms:.0f} ms")
    if not ok:
        return
    a = opened("konsole")                              # application Wayland
    b = opened(exe, "--test-window", "Fenêtre B")      # application X11, à travers Xwayland
    activate(a)
    PARTS[part](kwin, app, a, b, left, right, zones(*left), zones(*right))
    errors = [line for line in log_text().splitlines() if " ERR" in line or "Exception" in line]
    errors += [line.strip() for line in open(kwin_log) if "splitscreen-" in line and ".qml" in line]
    check("journaux sans erreur", not errors, " | ".join(errors[:5]))



try:
    session(part)
except Exception as e:
    import traceback
    traceback.print_exc()
    failures.append(repr(e))
finally:
    if failures or shots:
        for name, text in (("app", log_text() + (open(home + "/app.log").read() if os.path.exists(home + "/app.log") else "")), ("kwin", open(kwin_log).read() if os.path.exists(kwin_log) else "")):
            with open(os.path.join(shots or tempfile.gettempdir(), f"splitscreen-kwin-{part}-{name}.log"), "w") as f:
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
os._exit(min(len(failures), 100))
