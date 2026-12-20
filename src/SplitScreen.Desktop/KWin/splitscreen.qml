// Script KWin de SplitScreen. Il montre à l'application l'état du bureau, exécute ses ordres et dessine ses superpositions.
// Aucune règle de zone ici : toutes les décisions sont prises par le moteur.
// Chargé au démarrage de SplitScreen, il se retire seul quand l'application s'arrête ou disparaît.
import QtQuick
import QtQuick.Window
import org.kde.kwin as KWin

Item {
    id: root

    readonly property string service: "@SERVICE@" // nom D-Bus unique de l'application qui a chargé ce script
    readonly property var ws: KWin.Workspace
    property var wins: ({})    // identifiant → fenêtre
    property var dirty: ({})   // fenêtres à décrire
    property var gone: []
    property var held: ({})    // agrandies ou en plein écran, limitées à une zone par SplitScreen
    property string moving: "" // fenêtre déplacée ou redimensionnée à la souris
    property string screens: ""
    property bool queued: false
    property var links: ({})   // connexions à défaire au retrait : elles survivraient au script

    // ── Vers l'application : l'état, jamais d'interprétation ──

    KWin.DBusCall { id: state; service: root.service; path: "/KWin"; dbusInterface: "fr.gulolab.SplitScreen"; method: "State" }

    function box(r) { return [r.x, r.y, r.width, r.height].map(Math.round) }

    function describe(id) {
        const w = wins[id]
        return {
            i: id, r: box(w.frameGeometry), c: String(w.resourceClass), n: String(w.resourceName), t: w.caption, p: w.pid,
            max: w.maximizeMode === 3, min: w.minimized, full: w.fullScreen, hung: w.unresponsive,
            app: w.normalWindow && !w.transient && !w.skipTaskbar, grow: w.maximizable,
            here: w.onAllDesktops || w.desktops.includes(ws.currentDesktop)
        }
    }

    function describeScreens() {
        return JSON.stringify(ws.screens.map(s => ({
            n: s.name, m: s.model, r: box(s.geometry), p: ws.screenOrder.indexOf(s),
            a: box(ws.clientArea(ws.MaximizeArea, s, ws.currentDesktop))
        })))
    }

    function flush(extra) {
        queued = false
        const now = describeScreens()
        const s = Object.assign({
            w: Object.keys(dirty).filter(id => wins[id]).map(describe), d: gone,
            a: ws.activeWindow ? String(ws.activeWindow.internalId) : "", m: moving,
            c: [ws.cursorPos.x, ws.cursorPos.y].map(Math.round),
            o: ws.stackingOrder.map(w => String(w.internalId)).filter(id => wins[id]),
            s: now === screens ? null : JSON.parse(now)
        }, extra || {})
        screens = now
        dirty = {}
        gone = []
        state.arguments = [JSON.stringify(s)]
        state.call()
    }

    function later() { if (!queued) { queued = true; Qt.callLater(() => { if (queued) flush() }) } }
    function link(id, signals, f) { links[id] = (links[id] || []).concat(signals.map(s => { s.connect(f); return () => s.disconnect(f) })) }
    function changed(id) { dirty[id] = true; later() }

    function add(w) {
        if (!w.managed || String(w.resourceClass) === "") return // superpositions de KWin, les nôtres comprises
        const id = String(w.internalId)
        wins[id] = w
        const touch = () => { if (wins[id]) changed(id) }
        link(id, [w.frameGeometryChanged, w.maximizedChanged, w.fullScreenChanged, w.minimizedChanged, w.captionChanged,
                  w.desktopsChanged, w.windowClassChanged, w.skipTaskbarChanged, w.unresponsiveChanged], touch)
        // Le début part aussitôt : l'application doit voir la fenêtre telle qu'elle était avant de bouger.
        link(id, [w.interactiveMoveResizeStarted], () => { moving = id; dirty[id] = true; flush() })
        // KWin montre sa propre tuile sous Maj+glisser : un seul aperçu à la fois, le nôtre.
        link(id, [w.interactiveMoveResizeStepped], () => Qt.callLater(() => { if (zones.length > 0) ws.hideOutline() }))
        link(id, [w.interactiveMoveResizeFinished], () => { moving = ""; touch() })
        changed(id)
    }

    function remove(w) {
        const id = String(w.internalId)
        if (!wins[id]) return
        delete wins[id]
        delete held[id]
        delete links[id]
        if (moving === id) moving = ""
        gone.push(id)
        later()
    }

    Component.onCompleted: {
        link("", [ws.windowAdded], add)
        link("", [ws.windowRemoved], remove)
        link("", [ws.windowActivated, ws.screensChanged, ws.screenOrderChanged, ws.virtualScreenGeometryChanged], () => later())
        link("", [ws.currentDesktopChanged], () => { for (const id in wins) dirty[id] = true; later() })
        for (const w of ws.stackingOrder) add(w)
        flush()
        next.call()
    }

    // ── Depuis l'application ──
    // Un script ne peut pas être appelé : il demande ses ordres, et la réponse n'arrive que quand il y en a.

    KWin.DBusCall {
        id: next
        service: root.service; path: "/KWin"; dbusInterface: "fr.gulolab.SplitScreen"; method: "Next"
        property bool failed: false
        onFinished: r => { failed = false; if (root.run(r[0])) call() }
        // Un premier échec peut être un délai dépassé. Un second : l'application a disparu, ou ne répond plus.
        onFailed: {
            if (failed) { root.release(); root.leave() }
            else { failed = true; call() }
        }
    }

    function run(text) {
        for (const c of text ? JSON.parse(text) : []) {
            if (c.op === "bye") { flush({ bye: true }); leave(); return false }
            try { execute(c, wins[c.i]) } catch (e) { console.warn("SplitScreen :", c.op, e) }
        }
        return true
    }

    function untile(w) {
        if (w.tile && w.tile.unmanage) w.tile.unmanage(w)
        else if (w.tile) w.tile = null // KWin avant 6.4
    }

    /// Maj+glisser et les bords de l'écran rangent aussi la fenêtre dans une « tuile » de KWin, parfois juste après nous.
    function put(w, rect) {
        if (w.tile) {
            const again = () => { w.tileChanged.disconnect(again); untile(w); w.frameGeometry = rect }
            w.tileChanged.connect(again)
            untile(w)
        }
        w.frameGeometry = rect
    }

    function execute(c, w) {
        switch (c.op) {
        case "zones": zones = c.s; accent = c.c; return
        case "message": message = c.t; messageArea = c.a; return
        case "stacks": stacks = c.s; accent = c.c; return
        case "key": flush({ k: c.k }); return // raccourci : l'application veut l'état exact avant d'agir
        }
        if (!w) return
        switch (c.op) {
        case "rect":
            if (w.fullScreen || w.maximizeMode !== 0) held[c.i] = true
            put(w, Qt.rect(c.r[0], c.r[1], c.r[2], c.r[3]))
            break
        case "place":
            delete held[c.i]
            if (w.fullScreen) w.fullScreen = false
            if (w.maximizeMode !== 0) w.setMaximize(false, false)
            if (w.minimized) w.minimized = false
            put(w, Qt.rect(c.r[0], c.r[1], c.r[2], c.r[3]))
            break
        case "maximize": w.setMaximize(true, true); break
        case "restore": delete held[c.i]; w.setMaximize(false, false); break
        case "unminimize": w.minimized = false; break
        case "activate": ws.activeWindow = w; break
        }
    }

    /// Arrêt brutal de l'application : une fenêtre agrandie ou en plein écran retrouve tout l'écran.
    function release() {
        for (const id in held) {
            const w = wins[id]
            if (w && w.fullScreen) w.frameGeometry = ws.clientArea(ws.FullScreenArea, w)
            else if (w && w.maximizeMode === 3) w.frameGeometry = ws.clientArea(ws.MaximizeArea, w)
        }
        held = {}
    }

    KWin.DBusCall {
        id: unload
        service: "org.kde.KWin"; path: "/Scripting"; dbusInterface: "org.kde.kwin.Scripting"; method: "unloadScript"
        arguments: ["@PLUGIN@"]
    }

    function leave() {
        for (const id in links) for (const undo of links[id]) undo()
        links = {}
        queued = true // plus rien à envoyer
        zones = []
        stacks = []
        message = ""
        unload.call()
    }

    // ── Superpositions ──

    property var zones: []       // par écran : { r, t: titre, z: [{ r, n: numéro, on, t: texte }] }
    property var stacks: []      // { x, y, n: nombre de fenêtres }
    property string message: ""
    property var messageArea: [0, 0, 0, 0]
    property color accent: "#0067c0"

    component Overlay: Window {
        transientParent: null
        visible: true
        color: "transparent"
        flags: Qt.FramelessWindowHint | Qt.BypassWindowManagerHint | Qt.WindowTransparentForInput | Qt.WindowDoesNotAcceptFocus
    }

    Instantiator {
        model: root.zones.length
        delegate: Overlay {
            id: screen
            required property int index
            readonly property var info: root.zones[index] || { r: [0, 0, 1, 1], t: "", z: [] }
            x: info.r[0]; y: info.r[1]; width: info.r[2]; height: info.r[3]
            Repeater {
                model: screen.info.z.length
                delegate: Rectangle {
                    id: zone
                    required property int index
                    readonly property var info: screen.info.z[index] || { r: [0, 0, 1, 1], n: "", on: false, t: "" }
                    readonly property real side: Math.min(width, height)
                    x: info.r[0] - screen.info.r[0] + 2; y: info.r[1] - screen.info.r[1] + 2
                    width: info.r[2] - 4; height: info.r[3] - 4
                    opacity: 0.82
                    color: info.on ? root.accent : "#1c1e26"
                    border.color: info.on ? "white" : "#96a0b4"
                    border.width: info.on ? 3 : 2
                    Text {
                        id: number
                        anchors.centerIn: parent
                        text: zone.info.n; color: "white"; font.bold: true; font.pixelSize: Math.max(6, zone.side / 4)
                    }
                    Text {
                        anchors.top: number.bottom; anchors.horizontalCenter: parent.horizontalCenter
                        visible: width < zone.width - 8
                        text: zone.info.t; color: "white"; font.pixelSize: Math.max(12, Math.min(22, zone.side / 18))
                    }
                }
            }
            Rectangle {
                visible: screen.info.t !== ""
                anchors.horizontalCenter: parent.horizontalCenter
                y: parent.height * 0.06; width: title.width + 32; height: title.height + 12
                color: "#0a0a0e"; opacity: 0.82
                Text {
                    id: title
                    anchors.centerIn: parent
                    text: screen.info.t; color: "white"; font.bold: true; font.pixelSize: Math.max(16, screen.height / 36)
                }
            }
        }
    }

    Instantiator {
        model: root.message === "" ? 0 : 1
        delegate: Overlay {
            width: line.width + 36; height: line.height + 18
            x: root.messageArea[0] + (root.messageArea[2] - width) / 2
            y: root.messageArea[1] + root.messageArea[3] * 0.82 - height / 2
            Rectangle { anchors.fill: parent; color: "#1c1e26"; opacity: 0.92 }
            Text { id: line; anchors.centerIn: parent; text: root.message; color: "white"; font.bold: true; font.pixelSize: 18 }
        }
    }

    Instantiator {
        model: root.stacks.length
        delegate: Overlay {
            required property int index
            readonly property var info: root.stacks[index] || { x: 0, y: 0, n: 0 }
            x: info.x - 23; y: info.y; width: 46; height: 20
            Rectangle { anchors.fill: parent; color: root.accent; opacity: 0.85 }
            Row { // le symbole « ⧉ » manque à bien des polices
                anchors.centerIn: parent; spacing: 5
                Item {
                    width: 11; height: 11; anchors.verticalCenter: parent.verticalCenter
                    Rectangle { x: 3; width: 8; height: 8; color: "transparent"; border.color: "white" }
                    Rectangle { y: 3; width: 8; height: 8; color: root.accent; border.color: "white" }
                }
                Text { text: info.n; color: "white"; font.bold: true; font.pixelSize: 12 }
            }
        }
    }
}
