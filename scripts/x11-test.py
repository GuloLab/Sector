#!/usr/bin/env python3
"""Test de bout en bout de SplitScreen sous Linux : l'exécutable réel, dans un serveur X invisible (Xvfb).

    scripts/x11-test.py <dossier ou exécutable SplitScreen> [openbox|xfwm4|metacity|marco] [--shots DOSSIER]

Paquets : xvfb, dbus, python3-xlib, x11-xserver-utils et le gestionnaire de fenêtres (openbox par défaut). Aucun effet sur le
bureau : serveur X, configuration et dossiers personnels sont temporaires. Code de sortie : nombre d'échecs.
"""
import json, os, shutil, signal, subprocess, sys, tempfile, time
from Xlib import X, XK, display
from Xlib.ext import xtest
from Xlib.protocol import event

args = sys.argv[1:]
shots = args.pop(args.index("--shots") + 1) if "--shots" in args else None
args = [a for a in args if a != "--shots"]
exe = os.path.abspath(args[0])
exe = os.path.join(exe, "SplitScreen") if os.path.isdir(exe) else exe
wm_name = args[1] if len(args) > 1 else "openbox"

home = tempfile.mkdtemp(prefix="splitscreen-test-")
config = os.path.join(home, "config.json")
logs = os.path.join(home, "logs")
started, failures = [], []


def spawn(*cmd, **kw):
    p = subprocess.Popen(cmd, stdout=subprocess.DEVNULL, stderr=kw.pop("stderr", subprocess.DEVNULL), start_new_session=True, **kw)
    started.append(p)
    return p


# ── Serveur X et gestionnaire de fenêtres ──

# Numéro tiré du processus : « -displayfd » échoue sous WSL, où /tmp/.X11-unix est en lecture seule.
DISPLAY = f":{100 + os.getpid() % 9000}"
spawn("Xvfb", DISPLAY, "-screen", "0", "1920x1080x24", "-nolisten", "tcp")
for v in ("WAYLAND_DISPLAY", "XDG_SESSION_TYPE", "XAUTHORITY"):
    os.environ.pop(v, None)
os.environ.update(DISPLAY=DISPLAY, HOME=home, XDG_CONFIG_HOME=home, XDG_DATA_HOME=home, XDG_RUNTIME_DIR=home, LANG="C.UTF-8")
for _ in range(50):
    time.sleep(0.1)
    try:
        d = display.Display(DISPLAY)
        break
    except Exception:
        pass
# Bus D-Bus privé : xfwm4 ne démarre pas sans lui.
os.environ["DBUS_SESSION_BUS_ADDRESS"] = f"unix:path={home}/bus"
spawn("dbus-daemon", "--session", "--nofork", "--address=" + os.environ["DBUS_SESSION_BUS_ADDRESS"])
for _ in range(50):
    if os.path.exists(home + "/bus"):
        break
    time.sleep(0.1)
spawn(wm_name)
root = d.screen().root


def atom(n): return d.intern_atom(n)


def prop(win, n):
    try:
        p = win.get_full_property(atom(n), X.AnyPropertyType)
        return list(p.value) if p else None
    except Exception:
        return None


def wait(cond, seconds=5.0):
    """Première valeur vraie de cond(), et le temps écoulé en ms."""
    t0 = time.perf_counter()
    while True:
        v = cond()
        ms = (time.perf_counter() - t0) * 1000
        if v or ms > seconds * 1000:
            return v, ms
        time.sleep(0.001)


def clients(): return [d.create_resource_object("window", i) for i in prop(root, "_NET_CLIENT_LIST") or []]


def title(win):
    try:
        p = win.get_full_property(atom("_NET_WM_NAME"), X.AnyPropertyType)
        return p.value.decode() if p else ""
    except Exception:
        return ""


def find(text): return next((c for c in clients() if text in title(c)), None)


def rect(win):
    """Partie visible : cadre du gestionnaire compris, ombre de l'application exclue."""
    g = win.get_geometry()
    t = root.translate_coords(win, 0, 0)
    f = prop(win, "_NET_FRAME_EXTENTS") or [0] * 4
    s = prop(win, "_GTK_FRAME_EXTENTS") or [0] * 4
    return (t.x - f[0] + s[0], t.y - f[2] + s[2], t.x + g.width + f[1] - s[1], t.y + g.height + f[3] - s[3])


def near(a, b, tol=2): return all(abs(x - y) <= tol for x, y in zip(a, b))


def send(win, kind, *data):
    data = (list(data) + [0] * 5)[:5]
    e = event.ClientMessage(window=win, client_type=atom(kind), data=(32, [v & 0xFFFFFFFF for v in data]))
    root.send_event(e, event_mask=X.SubstructureRedirectMask | X.SubstructureNotifyMask)
    d.flush()


def activate(win):
    send(win, "_NET_ACTIVE_WINDOW", 2)
    wait(lambda: (prop(root, "_NET_ACTIVE_WINDOW") or [0])[0] == win.id)
    time.sleep(0.1)


def free(win, x, y, width, height):
    """Place la fenêtre hors de toute zone, comme le ferait l'utilisateur."""
    send(win, "_NET_MOVERESIZE_WINDOW", 10 | 0xF << 8 | 2 << 12, x, y, width, height)
    time.sleep(0.4)
    return rect(win)


def maximized(win):
    s = prop(win, "_NET_WM_STATE") or []
    return atom("_NET_WM_STATE_MAXIMIZED_VERT") in s and atom("_NET_WM_STATE_MAXIMIZED_HORZ") in s


def key(name, *mods):
    codes = [d.keysym_to_keycode(XK.string_to_keysym(k)) for k in (*mods, name)]
    for c in codes:
        xtest.fake_input(d, X.KeyPress, c)
    for c in reversed(codes):
        xtest.fake_input(d, X.KeyRelease, c)
    d.sync()


def on_screen(q, width=1920, height=1080):
    """Presque entière à l'écran : la barre de titre reste accessible."""
    return q[0] >= -20 and q[1] >= -5 and q[2] <= width + 20 and q[3] <= height + 20


def mod(name): key(name, "Control_L", "Alt_L", "Super_L")


def mouse(kind, detail=0, x=0, y=0):
    xtest.fake_input(d, kind, detail, x=x, y=y)
    d.sync()
    time.sleep(0.03)


def check(name, ok, detail=""):
    print(("OK     " if ok else "ÉCHEC  ") + name + (f"  [{detail}]" if detail != "" else ""), flush=True)
    if not ok:
        failures.append(name)


def check_rect(name, win, want, limit=100.0, tol=2):
    ok, ms = wait(lambda: near(rect(win), want, tol), 1.5)
    time.sleep(0.25)  # la position doit aussi tenir
    now = rect(win)
    check(name, bool(ok) and near(now, want, tol) and ms <= limit, f"{ms:.0f} ms, {now}, voulu {tuple(want)}")


def shot(name):
    if shots:
        os.makedirs(shots, exist_ok=True)
        subprocess.run(["import", "-window", "root", os.path.join(shots, f"{wm_name}-{name}.png")], check=False)


# ── SplitScreen ──

GAP = 8


def zones(x0=0, y0=0, width=1920, height=1080):
    """Disposition « 4 quarts » avec la marge du test."""
    cx, cy, h = x0 + width // 2, y0 + height // 2, GAP // 2
    xs, ys = ((x0 + GAP, cx - h), (cx + h, x0 + width - GAP)), ((y0 + GAP, cy - h), (cy + h, y0 + height - GAP))
    return [(l, t, r_, b) for t, b in ys for l, r_ in xs]


def write_config(**extra):
    with open(config, "w") as f:
        json.dump({"version": 2, "language": "fr", "gap": GAP, "defaultLayoutId": "grid2x2", "rules": [
            {"process": "SplitScreen", "titleContains": "Avec règle", "action": "Zone", "monitor": 1, "zones": [3]}], **extra}, f)


def run(*extra): return spawn(exe, "--config", config, "--log-dir", logs, "--verbose", *extra)


def log_text(): return "".join(open(os.path.join(logs, f), encoding="utf-8-sig").read() for f in sorted(os.listdir(logs))) if os.path.isdir(logs) else ""


def start_app(*extra):
    n = log_text().count("Moteur démarré")
    p = run(*extra)
    ok, ms = wait(lambda: log_text().count("Moteur démarré") > n, 20)
    time.sleep(0.5)
    return p, ok, ms


def test_window(name):
    spawn(exe, "--test-window", name)
    win, _ = wait(lambda: find(name), 15)
    time.sleep(0.4)
    return win


def cpu_ticks(p):
    f = open(f"/proc/{p.pid}/stat").read().rsplit(")", 1)[1].split()
    return int(f[11]) + int(f[12])


def memory(p):
    v = dict(line.split(":", 1) for line in open(f"/proc/{p.pid}/status") if ":" in line)
    return int(v["VmRSS"].split()[0]) // 1024, int(v["RssAnon"].split()[0]) // 1024


def main():
    ok, _ = wait(lambda: prop(root, "_NET_SUPPORTING_WM_CHECK"), 10)
    if not ok:
        return check("gestionnaire de fenêtres démarré", False)
    time.sleep(0.5)
    Z = zones()
    write_config()
    app, ok, ms = start_app()
    check("démarrage", ok and app.poll() is None, f"{ms:.0f} ms")
    if not ok:
        return
    a, b = test_window("Fenêtre A"), test_window("Fenêtre B")

    # Placement
    activate(a)
    origin = free(a, 300, 200, 700, 500)
    for n in (1, 2, 3, 4):
        mod(str(n))
        check_rect(f"envoyer dans la zone {n}", a, Z[n - 1])
    mod("Left")
    check_rect("flèche gauche : zone voisine", a, Z[2])

    # Agrandir dans la zone et retour exact
    free(a, 300, 200, 700, 500)
    mod("m")
    time.sleep(0.4)
    z = rect(a)
    check("Mod+M : agrandie dans sa zone", any(near(z, q) for q in Z), z)
    mod("m")
    check_rect("Mod+M : retour exact à la taille libre", a, origin, tol=0)

    # Écran entier et retour
    mod("2")
    time.sleep(0.4)
    mod("Return")
    ok, ms = wait(lambda: maximized(a), 1)
    check("Mod+Entrée : écran entier", ok, f"{ms:.0f} ms")
    time.sleep(0.4)
    mod("Return")
    check_rect("Mod+Entrée : retour à la zone", a, Z[1])
    mod("m")  # seules les fenêtres agrandies dans leur zone suivent Mod+Z
    time.sleep(0.4)
    activate(b)
    mod("3")
    time.sleep(0.4)
    mod("m")
    time.sleep(0.4)
    mod("z")
    time.sleep(0.6)
    full = [rect(a), rect(b)]
    check("Mod+Z : écran entier", all(q[2] - q[0] > 1800 and q[3] - q[1] > 1000 for q in full), full)
    shot("ecran-entier")
    mod("z")
    time.sleep(0.5)
    check_rect("Mod+Z : A retrouve sa zone", a, Z[1])
    check_rect("Mod+Z : B retrouve sa zone", b, Z[2])

    # Verr Num, Verr Maj
    activate(a)
    for lock in (("Num_Lock",), ("Caps_Lock",), ("Num_Lock",)):  # Num, Num+Maj, Maj
        key(*lock)
        time.sleep(0.1)
    key("Num_Lock")
    time.sleep(0.1)
    mod("4")
    check_rect("raccourci avec Verr Num et Verr Maj", a, Z[3])
    key("Num_Lock")
    key("Caps_Lock")

    # Zones affichées sans voler le focus
    active = prop(root, "_NET_ACTIVE_WINDOW")
    mod("space")
    time.sleep(0.5)
    shot("zones")
    check("Mod+Espace : focus conservé", prop(root, "_NET_ACTIVE_WINDOW") == active)
    time.sleep(1.5)

    # Glisser avec Maj
    l, t, rr, _ = rect(a)
    x, y = (l + rr) // 2, t + 8
    shift = d.keysym_to_keycode(XK.XK_Shift_L)

    def drag(x1, y1, with_shift):
        """Maj est enfoncée après le début du glisser : openbox ignore un glisser commencé avec Maj."""
        mouse(X.MotionNotify, x=x, y=y)
        mouse(X.ButtonPress, 1)
        for i in range(1, 13):
            if with_shift and i == 4:
                xtest.fake_input(d, X.KeyPress, shift)
            if with_shift and i == 8:
                mouse(X.ButtonPress, 4)
                mouse(X.ButtonRelease, 4)
            mouse(X.MotionNotify, x=x + (x1 - x) * i // 12, y=y + (y1 - y) * i // 12)
        time.sleep(0.2)
        if with_shift:
            shot("glisser")
        mouse(X.ButtonRelease, 1)
        if with_shift:
            xtest.fake_input(d, X.KeyRelease, shift)
        d.sync()

    drag(500, 300, True)
    check_rect("Maj+glisser : déposée dans la zone 1", a, Z[0], limit=400)
    free(a, *origin[:2], 700, 500)
    origin = rect(a)
    mod("m")
    time.sleep(0.4)
    l, t, rr, _ = rect(a)
    x, y = (l + rr) // 2, t + 8
    drag(1000, 400, False)
    time.sleep(0.5)
    now = rect(a)
    check("glisser hors de la zone : taille libre retrouvée", near((now[2] - now[0], now[3] - now[1]), (origin[2] - origin[0], origin[3] - origin[1])), now)

    # Règle, disposition suivante
    c = test_window("Avec règle")
    check_rect("règle : nouvelle fenêtre dans la zone 3", c, Z[2], limit=1500)
    activate(c)
    send(c, "_NET_CLOSE_WINDOW")

    # Écran débranché puis rebranché (deux moniteurs virtuels)
    out = subprocess.run(["xrandr"], capture_output=True, text=True).stdout
    output = next((line.split()[0] for line in out.splitlines() if " connected" in line), "none")
    activate(a)

    def two():
        subprocess.run(["xrandr", "--setmonitor", "GAUCHE", "1200/300x1080/270+0+0", output], check=True, capture_output=True)
        subprocess.run(["xrandr", "--setmonitor", "DROITE", "720/180x1080/270+1200+0", "none"], check=True, capture_output=True)
        time.sleep(1.5)

    def one():
        for m in ("DROITE", "GAUCHE"):
            subprocess.run(["xrandr", "--delmonitor", m], check=True, capture_output=True)
        time.sleep(1.5)

    two()
    right = zones(1200, 0, 720, 1080)
    activate(b)
    free(b, 1250, 200, 400, 400)
    mod("4")
    check_rect("deux écrans : zone 4 de l'écran de droite", b, right[3])
    one()
    now = rect(b)
    check("écran débranché : fenêtre visible", on_screen(now), now)
    two()
    check_rect("écran rebranché : fenêtre replacée", b, right[3], limit=1500)
    one()

    # Repos : aucun réveil périodique
    t0 = cpu_ticks(app)
    time.sleep(10)
    cpu = (cpu_ticks(app) - t0) / os.sysconf("SC_CLK_TCK") / 10 * 100
    rss, private = memory(app)
    check("repos : moins de 0,5 % de processeur", cpu < 0.5, f"{cpu:.2f} %, mémoire {rss} Mo dont {private} Mo privés")

    # Relancer SplitScreen ouvre la fenêtre principale de l'instance existante
    second = run("--ui")
    ok, ms = wait(lambda: find("SplitScreen — "), 10)
    check("relance : la fenêtre principale s'ouvre", bool(ok), f"{ms:.0f} ms, lancement compris")
    check("relance : une seule instance", second.wait(10) == 0)
    time.sleep(0.5)
    main_window = find("SplitScreen — ")
    if main_window:
        for n in range(6):
            activate(main_window)
            key(str(n + 1), "Control_L")
            time.sleep(0.5)
            shot(f"page{n + 1}")
        check("pages : toutes ouvertes", log_text().count(" : prête en") >= 6)
        rss, private = memory(app)
        send(main_window, "_NET_CLOSE_WINDOW")
        wait(lambda: find("SplitScreen — ") is None)
        time.sleep(1.5)
        print(f"       mémoire : {rss} Mo dont {private} Mo privés fenêtre ouverte, {'%d dont %d' % memory(app)} refermée")

    check("démarrage de session, déjà lancé : pas de fenêtre", run("--startup").wait(10) == 0 and find("SplitScreen — ") is None)

    # Arrêt propre, puis brutal : aucune fenêtre perdue
    activate(a)
    origin = free(a, 300, 200, 700, 500)
    mod("m")
    time.sleep(0.4)
    quit_ = run("--exit")
    check("--exit : arrêt propre", quit_.wait(10) == 0 and app.wait(10) == 0, f"code {app.returncode}")
    time.sleep(0.5)
    check("arrêt : fenêtres toujours là", find("Fenêtre A") is not None and find("Fenêtre B") is not None, rect(a))
    write_config(maximizeMode="Native")
    app, ok, _ = start_app()
    activate(a)
    free(a, 300, 200, 700, 500)
    send(a, "_NET_WM_STATE", 1, atom("_NET_WM_STATE_MAXIMIZED_VERT"), atom("_NET_WM_STATE_MAXIMIZED_HORZ"), 2)
    ok, ms = wait(lambda: any(near(rect(a), q) for q in Z), 1.5)
    time.sleep(0.4)
    check("mode « dans la zone » : Agrandir remplit la zone", any(near(rect(a), q) for q in Z), f"{ms:.0f} ms, {rect(a)}")
    os.kill(app.pid, signal.SIGKILL)
    app.wait()
    time.sleep(0.5)
    visible = [rect(q) for q in (a, b)]
    check("arrêt brutal : fenêtres intactes", all(map(on_screen, visible)), visible)
    app, ok, _ = start_app()
    activate(a)
    mod("1")
    check_rect("relance après un arrêt brutal", a, Z[0])
    app.terminate()
    check("fin de session (SIGTERM) : arrêt propre", app.wait(10) == 0, f"code {app.returncode}")

    errors = [line for line in log_text().splitlines() if " ERR" in line or "Exception" in line]
    check("journal sans erreur", not errors, " | ".join(errors[:5]))


try:
    main()
except Exception as e:
    import traceback
    traceback.print_exc()
    failures.append(str(e))
finally:
    if failures or shots:
        with open(os.path.join(shots or tempfile.gettempdir(), f"splitscreen-x11-{wm_name}.log"), "w") as f:
            f.write(log_text())
        print("journal :", f.name)
    for p in reversed(started):
        if p.poll() is None:
            p.terminate()
    time.sleep(0.5)
    for p in started:
        if p.poll() is None:
            p.kill()
    shutil.rmtree(home, ignore_errors=True)
print(f"{wm_name} : {len(failures)} échec(s)" + "".join("\n  - " + f for f in failures))
sys.exit(len(failures))
