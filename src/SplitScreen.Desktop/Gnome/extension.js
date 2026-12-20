// Extension GNOME Shell de SplitScreen. Elle montre à l'application l'état du bureau, exécute ses ordres et dessine ses
// superpositions. Aucune règle de zone ici : toutes les décisions sont prises par l'application.
// Elle ne sert que l'application qui tient le nom D-Bus fr.gulolab.SplitScreen, et rend tout dès qu'il disparaît.
import Clutter from 'gi://Clutter';
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import Meta from 'gi://Meta';
import Shell from 'gi://Shell';
import St from 'gi://St';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';

const NAME = 'fr.gulolab.SplitScreen';
const XML = `<node><interface name="${NAME}">
    <method name="Hello"><arg type="s" direction="out"/></method>
    <method name="Run"><arg type="s" direction="in"/></method>
    <method name="Grab"><arg type="i" direction="in"/><arg type="s" direction="in"/><arg type="u" direction="in"/><arg type="b" direction="out"/></method>
    <method name="Ungrab"><arg type="i" direction="in"/></method>
</interface></node>`;
const WINDOW_SIGNALS = ['position-changed', 'size-changed', 'notify::maximized-horizontally', 'notify::maximized-vertically',
    'notify::fullscreen', 'notify::minimized', 'notify::title', 'notify::wm-class', 'notify::skip-taskbar', 'workspace-changed'];

const box = r => [r.x, r.y, r.width, r.height];

export default class SplitScreenExtension extends Extension {
    enable() {
        this._client = null;
        this._overlay = null;
        this._object = Gio.DBusExportedObject.wrapJSObject(XML, this);
        this._object.export(Gio.DBus.session, '/fr/gulolab/SplitScreen');
        // Aussi au retour du verrouillage de l'écran, qui désactive les extensions : l'application reprend sans rien faire.
        this._watch = Gio.bus_watch_name_on_connection(Gio.DBus.session, NAME, Gio.BusNameWatcherFlags.NONE,
            (connection, name, owner) => this._start(owner), () => this._stop());
    }

    disable() {
        Gio.bus_unwatch_name(this._watch);
        this._stop();
        this._object.unexport();
        this._object = null;
    }

    // ── Vers l'application : l'état, jamais d'interprétation ──

    _start(client) {
        this._stop();
        this._client = client;
        this._wins = new Map(); // identifiant → { w, ids }
        this._dirty = new Set();
        this._gone = [];
        this._moving = '';
        this._screens = '';
        this._queued = 0;
        this._tick = 0;
        this._grabs = new Map(); // numéro du raccourci → action de Mutter
        this._zones = [];
        this._stacks = [];
        this._message = '';
        this._messageArea = [0, 0, 0, 0];
        this._accent = '#0067c0';
        this._signals = [];
        const on = (object, signal, f) => this._signals.push([object, object.connect(signal, f)]);
        on(global.display, 'window-created', (d, w) => this._add(w));
        on(global.display, 'notify::focus-window', () => this._later());
        on(global.display, 'restacked', () => this._later());
        on(global.display, 'workareas-changed', () => this._later());
        on(global.display, 'grab-op-begin', (d, w) => this._begin(w));
        on(global.display, 'grab-op-end', () => this._end());
        on(global.display, 'accelerator-activated', (d, action) => {
            for (const [id, a] of this._grabs)
                if (a === action) this._flush({k: id});
        });
        on(Main.layoutManager, 'monitors-changed', () => this._later());
        on(global.workspace_manager, 'active-workspace-changed', () => {
            for (const id of this._wins.keys()) this._dirty.add(id);
            this._later();
        });
        for (const actor of global.get_window_actors()) this._add(actor.meta_window);
        this._flush({all: true});
    }

    _stop() {
        if (!this._client) return;
        for (const id of [...this._grabs.keys()]) this._ungrab(id);
        for (const [object, id] of this._signals) object.disconnect(id);
        for (const {w, ids} of this._wins.values()) for (const id of ids) w.disconnect(id);
        if (this._queued) GLib.source_remove(this._queued);
        if (this._tick) GLib.source_remove(this._tick);
        this._overlay?.destroy();
        this._overlay = null;
        this._client = this._wins = this._signals = this._grabs = null;
    }

    _describe(id) {
        const w = this._wins.get(id).w;
        return {
            i: id, r: box(w.get_frame_rect()), c: w.get_wm_class() ?? '', n: w.get_wm_class_instance() ?? '', t: w.get_title() ?? '',
            p: w.get_pid(), max: w.is_maximized(), min: w.minimized, full: w.is_fullscreen(),
            hung: false, // ponytail: Mutter ne publie pas l'état « ne répond pas » ; le suivre si le moteur en a besoin ici
            app: w.get_window_type() === Meta.WindowType.NORMAL && !w.get_transient_for() && !w.is_skip_taskbar(),
            grow: w.can_maximize(), here: w.located_on_workspace(global.workspace_manager.get_active_workspace()),
        };
    }

    _describeScreens() {
        const lm = Main.layoutManager, ws = global.workspace_manager.get_active_workspace();
        const logical = global.backend.get_monitor_manager().get_logical_monitors?.() ?? [];
        return JSON.stringify(lm.monitors.map(m => {
            const monitor = logical.find(l => l.get_number() === m.index)?.get_monitors()[0];
            return {
                n: monitor?.get_connector() ?? `${m.index}`, m: monitor ? `${monitor.get_vendor()} ${monitor.get_product()}` : null,
                r: [m.x, m.y, m.width, m.height], a: box(ws.get_work_area_for_monitor(m.index)), p: m.index === lm.primaryIndex ? 0 : m.index + 1,
            };
        }));
    }

    _flush(extra) {
        if (this._queued) GLib.source_remove(this._queued);
        this._queued = 0;
        const now = this._describeScreens(), [x, y, mods] = global.get_pointer(), focus = global.display.focus_window;
        const active = focus ? String(focus.get_id()) : '';
        const state = Object.assign({
            w: [...this._dirty].filter(id => this._wins.has(id)).map(id => this._describe(id)), d: this._gone,
            a: this._wins.has(active) ? active : '', m: this._moving, c: [x, y], km: mods,
            o: global.display.sort_windows_by_stacking([...this._wins.values()].map(v => v.w)).map(w => String(w.get_id())),
            s: now === this._screens ? null : JSON.parse(now),
        }, extra);
        this._screens = now;
        this._dirty.clear();
        this._gone = [];
        Gio.DBus.session.call(this._client, '/SplitScreen', NAME, 'State', new GLib.Variant('(s)', [JSON.stringify(state)]), null,
            Gio.DBusCallFlags.NO_AUTO_START, -1, null, (connection, result) => {
                try {
                    connection.call_finish(result);
                } catch {} // application arrêtée : son nom disparaît aussi, et _stop suit
            });
    }

    _later() {
        if (!this._queued) this._queued = GLib.idle_add(GLib.PRIORITY_DEFAULT, () => {
            this._queued = 0;
            this._flush();
            return GLib.SOURCE_REMOVE;
        });
    }

    _changed(id) {
        this._dirty.add(id);
        this._later();
    }

    _add(w) {
        const id = String(w.get_id());
        if (w.is_override_redirect() || this._wins.has(id)) return; // menus et bulles
        const ids = WINDOW_SIGNALS.map(s => w.connect(s, () => this._changed(id)));
        ids.push(w.connect('unmanaged', () => this._remove(id)));
        this._wins.set(id, {w, ids});
        this._changed(id);
    }

    _remove(id) {
        const v = this._wins.get(id);
        if (!v) return;
        for (const s of v.ids) v.w.disconnect(s);
        this._wins.delete(id);
        if (this._moving === id) this._moving = '';
        this._gone.push(id);
        this._later();
    }

    // Le début part aussitôt : l'application doit voir la fenêtre telle qu'elle était avant de bouger.
    _begin(w) {
        const id = w ? String(w.get_id()) : '';
        if (!this._wins.has(id)) return;
        this._moving = id;
        this._dirty.add(id);
        this._flush();
        // Mutter ne signale pas les touches pendant un geste : pointeur et modificateurs sont lus le temps du geste seulement.
        let last = '';
        this._tick = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 30, () => {
            const now = global.get_pointer().join();
            if (now !== last) {
                last = now;
                this._flush();
            }
            return GLib.SOURCE_CONTINUE;
        });
    }

    _end() {
        if (this._tick) GLib.source_remove(this._tick);
        this._tick = 0;
        if (!this._moving) return;
        this._dirty.add(this._moving);
        this._moving = '';
        this._flush();
    }

    // ── Depuis l'application ──

    _mine(invocation) {
        if (this._client && invocation.get_sender() === this._client) return true;
        invocation.return_dbus_error('org.freedesktop.DBus.Error.AccessDenied', `Only the owner of ${NAME}`);
        return false;
    }

    HelloAsync(params, invocation) {
        invocation.return_value(new GLib.Variant('(s)', [this.metadata['version-name'] ?? '']));
    }

    RunAsync([text], invocation) {
        if (!this._mine(invocation)) return;
        invocation.return_value(null);
        for (const c of text ? JSON.parse(text) : []) {
            if (c.op === 'bye') {
                this._flush({bye: true});
                this._stop();
                return;
            }
            try {
                this._execute(c, this._wins.get(c.i)?.w);
            } catch (e) {
                console.warn(`SplitScreen : ${c.op} ${e}`);
            }
        }
    }

    _execute(c, w) {
        switch (c.op) {
        case 'zones': this._zones = c.s; this._accent = c.c; this._draw(); return;
        case 'message': this._message = c.t; this._messageArea = c.a; this._draw(); return;
        case 'stacks': this._stacks = c.s; this._accent = c.c; this._draw(); return;
        }
        if (!w) return;
        switch (c.op) {
        case 'rect': w.move_resize_frame(true, ...c.r); break;
        case 'place':
            if (w.is_fullscreen()) w.unmake_fullscreen();
            w.unmaximize(); // aussi une fenêtre rangée sur une moitié de l'écran
            if (w.minimized) w.unminimize();
            w.move_resize_frame(true, ...c.r);
            break;
        case 'maximize': w.maximize(); break;
        case 'restore': w.unmaximize(); break;
        case 'unminimize': w.unminimize(); break;
        case 'activate': Main.activateWindow(w); break;
        }
    }

    GrabAsync([id, mods, keysym], invocation) {
        if (!this._mine(invocation)) return;
        this._ungrab(id);
        const key = Clutter.keyval_name(keysym);
        const action = key ? global.display.grab_accelerator(mods + key, Meta.KeyBindingFlags.NONE) : Meta.KeyBindingAction.NONE;
        if (action !== Meta.KeyBindingAction.NONE) {
            Main.wm.allowKeybinding(Meta.external_binding_name_for_action(action), Shell.ActionMode.NORMAL);
            this._grabs.set(id, action);
        }
        invocation.return_value(new GLib.Variant('(b)', [action !== Meta.KeyBindingAction.NONE]));
    }

    UngrabAsync([id], invocation) {
        if (!this._mine(invocation)) return;
        this._ungrab(id);
        invocation.return_value(null);
    }

    _ungrab(id) {
        const action = this._grabs.get(id);
        if (!action) return;
        global.display.ungrab_accelerator(action);
        Main.wm.allowKeybinding(Meta.external_binding_name_for_action(action), Shell.ActionMode.NONE);
        this._grabs.delete(id);
    }

    // ── Superpositions : refaites à chaque changement, rare (le survol d'une autre zone) ──

    _draw() {
        this._overlay?.destroy();
        this._overlay = null;
        if (!this._zones.length && !this._stacks.length && !this._message) return;
        const root = this._overlay = new St.Widget({reactive: false});
        Main.layoutManager.uiGroup.add_child(root);
        const label = (text, px) => new St.Label({text, style: `color: white; font-weight: bold; font-size: ${Math.round(px)}px;`});
        // Contenu centré dans un rectangle de l'écran
        const area = (r, style, children, yAlign = Clutter.ActorAlign.CENTER) => {
            const outer = new St.Widget({x: r[0], y: r[1], width: r[2], height: r[3], style, layout_manager: new Clutter.BinLayout(), clip_to_allocation: true});
            const inner = new St.BoxLayout({orientation: Clutter.Orientation.VERTICAL, x_align: Clutter.ActorAlign.CENTER, y_align: yAlign, x_expand: true, y_expand: true});
            for (const c of children) {
                c.x_align = Clutter.ActorAlign.CENTER;
                inner.add_child(c);
            }
            outer.add_child(inner);
            root.add_child(outer);
            return outer;
        };
        for (const s of this._zones) {
            for (const z of s.z) {
                const side = Math.min(z.r[2], z.r[3]);
                const text = z.t ? [label(z.t, Math.max(12, Math.min(22, side / 18)))] : [];
                area([z.r[0] + 2, z.r[1] + 2, z.r[2] - 4, z.r[3] - 4],
                    `background-color: ${z.on ? this._accent : '#1c1e26'}; border: ${z.on ? 3 : 2}px solid ${z.on ? 'white' : '#96a0b4'};`,
                    [label(z.n, Math.max(6, side / 4)), ...text]).opacity = 209;
            }
            if (s.t) {
                const title = label(s.t, Math.max(16, s.r[3] / 36));
                title.style += ' background-color: #0a0a0e; padding: 6px 16px;';
                area(s.r, `padding-top: ${Math.round(s.r[3] * 0.06)}px;`, [title], Clutter.ActorAlign.START).opacity = 209;
            }
        }
        if (this._message) {
            const line = label(this._message, 18);
            line.style += ' background-color: #1c1e26; padding: 9px 18px;';
            area(this._messageArea, `padding-top: ${Math.max(0, Math.round(this._messageArea[3] * 0.82) - 20)}px;`, [line], Clutter.ActorAlign.START).opacity = 235;
        }
        for (const s of this._stacks) {
            // Deux carrés dessinés : le symbole « ⧉ » manque à bien des polices
            const icon = new St.Widget({width: 11, height: 11, y_align: Clutter.ActorAlign.CENTER});
            icon.add_child(new St.Widget({x: 3, width: 8, height: 8, style: 'border: 1px solid white;'}));
            icon.add_child(new St.Widget({y: 3, width: 8, height: 8, style: `border: 1px solid white; background-color: ${this._accent};`}));
            const row = new St.BoxLayout({style: 'spacing: 5px;'});
            row.add_child(icon);
            row.add_child(label(String(s.n), 12));
            area([s.x - 23, s.y, 46, 20], `background-color: ${this._accent};`, [row]).opacity = 217;
        }
    }
}
