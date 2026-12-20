using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Threading;
using SplitScreen.Core;
using SplitScreen.Desktop.UI;
using SplitScreen.Engine;
using static SplitScreen.Desktop.X11.Xlib;

namespace SplitScreen.Desktop.X11;

/// <summary>
/// Bureau X11, piloté par EWMH. Tout passe par le thread de l'interface ; un second thread ne fait qu'attendre des données
/// sur la connexion (aucune interrogation périodique).
/// <para>Le gestionnaire de fenêtres traite les ordres plus tard : <see cref="SettleDelayMs"/> borne son délai (2 à 10 ms
/// mesurés) et <see cref="Flush"/> corrige le tir quand les bordures changent entre l'ordre et son effet.</para>
/// </summary>
internal sealed unsafe class X11Platform : IPlatform
{
    private sealed class Win
    {
        /// <summary>Dernier état stable : sert de point de départ quand un glisser est détecté après coup.</summary>
        public RectI Rect;
        public bool Maximized, Minimized, Own;
        public RectI? Normal;
        public string Process = "";
        public nint Frame;
    }

    /// <summary>Placement demandé, à confirmer.</summary>
    private sealed class Target(RectI rect, bool visible)
    {
        public RectI Rect => rect;
        /// <summary>Le rectangle vise la partie visible (sans l'ombre dessinée par l'application).</summary>
        public bool Visible => visible;
        public readonly long Deadline = Environment.TickCount64 + SettleMs;
        public int Retries = 3;
    }

    private const int SettleMs = 150;
    private const int User = 2; // source « pagineur » des messages EWMH : pas de prévention du vol de focus

    private readonly nint _display, _root;
    private readonly int _xi, _randr;
    private readonly Overlays _overlays;
    private readonly Dictionary<string, nint> _atoms = new();
    private readonly Dictionary<nint, Win> _wins = new();
    private readonly Dictionary<nint, nint> _frames = new(); // cadre → fenêtre
    private readonly Dictionary<nint, Target> _targets = new();
    private readonly HashSet<nint> _dirty = new();
    private readonly DragDetector _drag = new();
    private readonly IEngineTimer _flush;
    private readonly Dictionary<int, (Hotkey Key, int Code, uint Mods)> _hotkeys = new();
    private readonly HashSet<int> _keysDown = new();
    private readonly AutoResetEvent _drained = new(false);
    private nint _frozen;
    private IReadOnlyList<MonitorInfo> _known = [];
    private bool _started, _pumping, _pumpQueued;
    private volatile bool _disposed;
    private static bool _error;

    public X11Platform(Overlays overlays)
    {
        // Avalonia a déjà posé son gestionnaire d'erreurs (celui de Xlib quitterait à la première fenêtre disparue).
        _display = XOpenDisplay(null);
        if (_display == 0) throw new InvalidOperationException("Serveur X11 injoignable (DISPLAY).");
        _root = XDefaultRootWindow(_display);
        _overlays = overlays;
        _overlays.Pin = PinOverlay;
        _flush = CreateTimer(20, Flush);

        XkbSetDetectableAutoRepeat(_display, 1, out _);
        if (XQueryExtension(_display, "XInputExtension", out _xi, out _, out _) != 0)
        {
            int major = 2, minor = 2; // 2.1 au moins : les événements bruts arrivent aussi quand un autre programme a saisi la souris
            XIQueryVersion(_display, ref major, ref minor);
            int bits = 1 << XI_RawButtonPress | 1 << XI_RawButtonRelease;
            var mask = new XIEventMask { DeviceId = 1 /* XIAllMasterDevices */, MaskLength = 4, Mask = (nint)(&bits) };
            XISelectEvents(_display, _root, ref mask, 1);
        }
        else Log.Warn("XInput 2 absent : le glisser vers une zone ne fonctionnera pas.");
        XSelectInput(_display, _root, PropertyChangeMask | StructureNotifyMask);
        if (XRRQueryExtension(_display, out _randr, out _) != 0) XRRSelectInput(_display, _root, 1 | 2 | 4 | 64);
        SyncClients();
        _known = Monitors();
        string wm = Longs(_root, "_NET_SUPPORTING_WM_CHECK") is [var check, ..] ? Text(check, "_NET_WM_NAME") : "";
        if (wm.Length == 0) Log.Warn("Aucun gestionnaire de fenêtres EWMH détecté : les fenêtres ne pourront pas être placées.");
        else Log.Info($"Gestionnaire de fenêtres : {wm}.");
        new Thread(WaitForData) { IsBackground = true, Name = "X11" }.Start();
    }

    // ── Connexion ──

    /// <summary>
    /// Connexion à utiliser hors de <see cref="Pump"/>. Un aller-retour peut ranger des événements dans la file de Xlib sans
    /// que le descripteur redevienne lisible : on planifie donc une lecture (qui vide aussi le tampon d'envoi).
    /// </summary>
    private nint D
    {
        get
        {
            if (!_pumping && !_pumpQueued && !_disposed)
            {
                _pumpQueued = true;
                Dispatcher.UIThread.Post(Pump);
            }
            return _display;
        }
    }

    private void WaitForData()
    {
        var fd = new PollFd { Fd = XConnectionNumber(_display), Events = 1 /* POLLIN */ };
        while (!_disposed)
        {
            if (poll(ref fd, 1, -1) < 0)
            {
                if (Marshal.GetLastPInvokeError() == 4 /* EINTR */) continue;
                return;
            }
            Dispatcher.UIThread.Post(Pump);
            if ((fd.Revents & 0x18) != 0) return; // POLLERR, POLLHUP : serveur arrêté, Avalonia termine l'application
            _drained.WaitOne();
        }
    }

    private void Pump()
    {
        _pumpQueued = false;
        if (_disposed || _pumping) return;
        _pumping = true;
        try
        {
            while (XPending(_display) > 0)
            {
                XNextEvent(_display, out var e);
                try { Handle(ref e); }
                catch (Exception ex) { Log.Error("Événement X11", ex); }
            }
        }
        finally
        {
            _pumping = false;
            _drained.Set();
        }
    }

    // ── Lecture des propriétés ──

    private nint Atom(string name)
    {
        if (!_atoms.TryGetValue(name, out var a)) _atoms[name] = a = XInternAtom(D, name, 0);
        return a;
    }

    private byte[]? Property(nint w, string name, out int format)
    {
        if (XGetWindowProperty(D, w, Atom(name), 0, 1 << 16, 0, 0, out var type, out format, out var items, out _, out var data) != 0 || data == 0) return null;
        try { return type == 0 ? null : new ReadOnlySpan<byte>((void*)data, (int)items * (format == 32 ? 8 : format / 8)).ToArray(); } // 32 bits : un long chacun
        finally { XFree(data); }
    }

    private nint[] Longs(nint w, string name) =>
        Property(w, name, out int format) is { } b && format == 32 ? MemoryMarshal.Cast<byte, nint>(b).ToArray() : [];

    private string Text(nint w, string name) =>
        Property(w, name, out int format) is { } b && format == 8 ? Encoding.UTF8.GetString(b) : "";

    private Thickness Extents(nint w, string name) =>
        Longs(w, name) is [var l, var r, var t, var b, ..] ? new((int)l, (int)t, (int)r, (int)b) : default;

    private bool HasState(nint w, params string[] states)
    {
        var current = Longs(w, "_NET_WM_STATE");
        return states.All(s => current.Contains(Atom(s)));
    }

    private static Thickness Negative(Thickness t) => new(-t.Left, -t.Top, -t.Right, -t.Bottom);

    /// <summary>Rectangle de la fenêtre, cadre du gestionnaire compris.</summary>
    private RectI? Outer(nint w)
    {
        if (XGetGeometry(D, w, out _, out _, out _, out uint width, out uint height, out _, out _) == 0) return null;
        if (XTranslateCoordinates(D, w, _root, 0, 0, out int x, out int y, out _) == 0) return null;
        return RectI.FromXYWH(x, y, (int)width, (int)height).Inflate(Extents(w, "_NET_FRAME_EXTENTS"));
    }

    // ── Événements ──

    public event Action<WindowEvent, nint>? WindowChanged;
    public event Action? DisplayChanged;
    public event Action<int>? HotkeyPressed;
    public event Action<nint>? CaptionClicked { add { } remove { } }
    public event Action<string>? CaptionHideRequested { add { } remove { } }

    public void Start() => _started = true;

    private void Raise(WindowEvent ev, nint w)
    {
        if (_started && _wins.GetValueOrDefault(w)?.Own != true) WindowChanged?.Invoke(ev, w);
    }

    private void Handle(ref XEvent e)
    {
        switch (e.Type)
        {
            case ConfigureNotify when e.Window == _root: // écrans virtuels de XRandR : seul signal envoyé
                OnDisplays();
                break;
            case ConfigureNotify:
                Changed(_frames.GetValueOrDefault(e.Window, e.Window));
                break;
            case ReparentNotify:
                if (_wins.TryGetValue(e.Subject, out var win)) { WatchFrame(e.Subject, win); Changed(e.Subject); }
                break;
            case PropertyNotify when e.Window == _root:
                if (e.Atom == Atom("_NET_CLIENT_LIST")) SyncClients();
                else if (e.Atom == Atom("_NET_ACTIVE_WINDOW")) OnActivated();
                else if (e.Atom == Atom("_NET_WORKAREA")) OnDisplays();
                else if (e.Atom == Atom("_NET_CURRENT_DESKTOP")) { _overlays.ShowStacks([]); OnActivated(); }
                break;
            case PropertyNotify:
                if (e.Atom == Atom("_NET_WM_STATE") || e.Atom == Atom("_NET_FRAME_EXTENTS") || e.Atom == Atom("_GTK_FRAME_EXTENTS")) Changed(e.Window);
                else if (e.Atom == Atom("_NET_WM_STRUT_PARTIAL") || e.Atom == Atom("_NET_WM_STRUT")) OnDisplays();
                break;
            case KeyPress:
                if (_keysDown.Add(e.KeyCode)) OnKey(e.KeyCode, e.State); // une fois par appui, sans la répétition automatique
                break;
            case KeyRelease:
                _keysDown.Remove(e.KeyCode);
                break;
            case MappingNotify:
                XRefreshKeyboardMapping(ref e);
                RegrabAll();
                break;
            case GenericEvent when e.Extension == _xi:
                if (e.EvType == XI_RawButtonPress) { var (x, y) = Cursor(); _drag.Press(x, y); }
                else if (e.EvType == XI_RawButtonRelease) OnRelease();
                break;
            default:
                if (_randr != 0 && (e.Type == _randr || e.Type == _randr + 1)) OnDisplays();
                break;
        }
    }

    /// <summary>Dernière fenêtre active d'une autre application : ouvrir le menu de l'icône peut prendre le focus.</summary>
    public nint LastActive { get; private set; }

    private void OnActivated()
    {
        var w = Foreground();
        if (!_wins.TryGetValue(w, out var win)) return;
        if (!win.Own) LastActive = w;
        Raise(WindowEvent.Activated, w);
    }

    /// <summary>Écrans ou panneaux changés ; ignoré si rien n'a réellement bougé (les gestionnaires réécrivent leurs propriétés).</summary>
    private void OnDisplays()
    {
        var now = Monitors();
        if (now.SequenceEqual(_known)) return;
        _known = now;
        DisplayChanged?.Invoke();
    }

    private void SyncClients()
    {
        var now = Longs(_root, "_NET_CLIENT_LIST");
        bool panels = false;
        foreach (var gone in _wins.Keys.Except(now).ToList())
        {
            _wins.Remove(gone, out var win);
            _frames.Remove(win!.Frame);
            _targets.Remove(gone);
            _dirty.Remove(gone);
            _drag.Forget(gone);
            if (LastActive == gone) LastActive = 0;
            if (!win.Own) Raise(WindowEvent.Destroyed, gone);
            panels = true;
        }
        foreach (var w in now)
        {
            if (_wins.ContainsKey(w)) continue;
            XSelectInput(D, w, PropertyChangeMask | StructureNotifyMask);
            int pid = Longs(w, "_NET_WM_PID") is [var p, ..] ? (int)p : 0;
            var win = _wins[w] = new Win { Process = ProcessName(w, pid), Own = pid == Environment.ProcessId };
            WatchFrame(w, win);
            Update(w, win);
            Raise(WindowEvent.Shown, w);
            panels |= StrutOf(w) is not null;
        }
        if (_started && panels) OnDisplays(); // un panneau ouvert ou fermé change la zone de travail
    }

    /// <summary>
    /// Écoute aussi le cadre ajouté par le gestionnaire : openbox ne déplace que lui pendant un glisser et n'informe la
    /// fenêtre qu'à la fin.
    /// </summary>
    private void WatchFrame(nint w, Win win)
    {
        _frames.Remove(win.Frame);
        win.Frame = 0;
        for (nint c = w; XQueryTree(D, c, out _, out var parent, out var children, out _) != 0; c = parent)
        {
            if (children != 0) XFree(children);
            if (parent != _root && parent != 0) continue;
            if (c == w) return;
            win.Frame = c;
            _frames[c] = w;
            XSelectInput(D, c, StructureNotifyMask);
            return;
        }
    }

    private void Update(nint w, Win win)
    {
        win.Maximized = HasState(w, "_NET_WM_STATE_MAXIMIZED_VERT", "_NET_WM_STATE_MAXIMIZED_HORZ");
        win.Minimized = HasState(w, "_NET_WM_STATE_HIDDEN");
        if (Outer(w) is not { } r) return;
        win.Rect = r;
        if (!win.Maximized && !win.Minimized && !HasState(w, "_NET_WM_STATE_FULLSCREEN")) win.Normal = r;
    }

    /// <summary>
    /// Position ou état d'une fenêtre. Position, bordures et état arrivent en plusieurs événements : on attend qu'ils soient
    /// tous là (<see cref="Flush"/>) avant de prévenir le moteur, sauf pendant un glisser.
    /// </summary>
    private void Changed(nint w)
    {
        if (!_wins.TryGetValue(w, out var win)) return;
        _dirty.Add(w);
        if (!_drag.ButtonDown) { _flush.Start(); return; }
        if (_drag.Window == w) { Raise(WindowEvent.GeometryChanged, w); return; }
        if (_drag.Window != 0 || win.Own || Outer(w) is not { } now || now == win.Rect) return;
        var (x, y) = Cursor();
        if (!_drag.Moved(w, win.Rect, x, y)) return;
        _targets.Remove(w);
        _frozen = w; // le moteur doit voir la fenêtre telle qu'elle était quand le bouton a été enfoncé
        try { Raise(WindowEvent.MoveResizeStarted, w); }
        finally { _frozen = 0; }
        Raise(WindowEvent.GeometryChanged, w);
    }

    private void OnRelease()
    {
        var w = _drag.Release();
        if (w != 0) Raise(WindowEvent.MoveResizeEnded, w);
        if (_dirty.Count > 0) _flush.Start();
    }

    private void Flush()
    {
        _flush.Stop();
        if (_drag.ButtonDown) return; // repris au relâchement
        var changed = _dirty.ToList();
        _dirty.Clear();
        foreach (var w in changed)
        {
            if (!_wins.TryGetValue(w, out var win)) continue;
            if (_targets.TryGetValue(w, out var t))
            {
                var now = t.Visible ? VisibleRect(w) : Outer(w);
                if (Environment.TickCount64 > t.Deadline || now is null || now.Value.NearlyEquals(t.Rect)) _targets.Remove(w);
                else if (t.Retries-- > 0) SendMoveResize(w, t); // bordures changées depuis l'ordre (fenêtre qui n'est plus agrandie)
            }
            bool wasMinimized = win.Minimized;
            Update(w, win);
            Raise(wasMinimized && !win.Minimized ? WindowEvent.Unminimized : WindowEvent.GeometryChanged, w);
        }
    }

    // ── Écrans et entrées ──

    public PlatformFeatures Features => PlatformFeatures.NativeMaximizeInZone;
    public int SettleDelayMs => SettleMs;

    public IReadOnlyList<MonitorInfo> Monitors()
    {
        XGetGeometry(D, _root, out _, out _, out _, out uint rootW, out uint rootH, out _, out _);
        var struts = _wins.Keys.Select(StrutOf).OfType<Strut>().ToList();
        int dpi = Dpi();
        var list = new List<MonitorInfo>();
        var monitors = XRRGetMonitors(D, _root, 1, out int count);
        for (int i = 0; i < count; i++)
        {
            var m = monitors[i];
            var namePtr = XGetAtomName(D, m.Name);
            string name = Marshal.PtrToStringUTF8(namePtr) ?? "";
            XFree(namePtr);
            string model = m.OutputCount > 0 ? Edid.Model(OutputEdid(m.Outputs[0])) : "";
            var bounds = RectI.FromXYWH(m.X, m.Y, m.Width, m.Height);
            list.Add(new MonitorInfo(m.Name, model.Length > 0 ? $"{model}#{name}" : name, name, bounds,
                Strut.WorkArea(bounds, (int)rootW, (int)rootH, struts), dpi, m.Primary != 0));
        }
        if (monitors != null) XRRFreeMonitors(monitors);
        return list.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top)
            .Select((m, i) => m with { Number = i + 1, IsPrimary = i == 0 }).ToList();
    }

    private Strut? StrutOf(nint w)
    {
        int[] v = [.. Longs(w, "_NET_WM_STRUT_PARTIAL").Select(x => (int)x)];
        if (v.Length >= 12) return new(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11]);
        v = [.. Longs(w, "_NET_WM_STRUT").Select(x => (int)x)];
        const int all = short.MaxValue;
        return v.Length >= 4 ? new(v[0], v[1], v[2], v[3], 0, all, 0, all, 0, all, 0, all) : null;
    }

    private byte[] OutputEdid(nint output)
    {
        if (XRRGetOutputProperty(D, output, Atom("EDID"), 0, 32, 0, 0, 0, out _, out int format, out var items, out _, out var data) != 0 || data == 0) return [];
        try { return format == 8 ? new ReadOnlySpan<byte>((void*)data, (int)items).ToArray() : []; }
        finally { XFree(data); }
    }

    /// <summary>Échelle du bureau (ressource Xft.dpi) : X11 n'en connaît qu'une pour tous les écrans.</summary>
    private int Dpi()
    {
        foreach (var line in Text(_root, "RESOURCE_MANAGER").Split('\n'))
            if (line.StartsWith("Xft.dpi:", StringComparison.Ordinal)
                && double.TryParse(line[8..], System.Globalization.CultureInfo.InvariantCulture, out double dpi) && dpi is >= 48 and <= 768)
                return (int)Math.Round(dpi);
        return 96;
    }

    public nint MonitorFromWindow(nint hwnd)
    {
        if (VisibleRect(hwnd) is not { } r) return 0;
        var best = _known.MaxBy(m => m.Bounds.Intersect(r).Area);
        return best is not null && best.Bounds.Intersects(r) ? best.Handle : Nearest((int)r.CenterX, (int)r.CenterY);
    }

    public nint MonitorFromCursor() { var (x, y) = Cursor(); return Nearest(x, y); }

    private nint Nearest(int x, int y) => _known.MinBy(m =>
    {
        double dx = x - Math.Clamp(x, m.Bounds.Left, m.Bounds.Right - 1), dy = y - Math.Clamp(y, m.Bounds.Top, m.Bounds.Bottom - 1);
        return dx * dx + dy * dy;
    })?.Handle ?? 0;

    private uint Pointer(out int x, out int y)
    {
        XQueryPointer(D, _root, out _, out _, out x, out y, out _, out _, out uint mask);
        return mask;
    }

    public (int X, int Y) Cursor() { Pointer(out int x, out int y); return (x, y); }
    public bool IsModifierDown(KeyModifiers modifier) => (Pointer(out _, out _) & Mods(modifier)) != 0;
    public bool ExclusiveFullscreenRunning() => false;

    // ── Fenêtres : lecture ──

    public nint Foreground() => Longs(_root, "_NET_ACTIVE_WINDOW") is [var w, ..] ? w : 0;

    public IReadOnlyList<nint> WindowsZOrder()
    {
        var list = Longs(_root, "_NET_CLIENT_LIST_STACKING"); // de la plus basse à la plus haute
        Array.Reverse(list);
        return list;
    }

    public WindowFacts Facts(nint hwnd)
    {
        if (!_wins.TryGetValue(hwnd, out var win)) return new("", "", "", false, false, false, false, false);
        var names = Text(hwnd, "WM_CLASS").Split('\0');
        var title = Text(hwnd, "_NET_WM_NAME");
        if (title.Length == 0) title = Text(hwnd, "WM_NAME");
        var types = Longs(hwnd, "_NET_WM_WINDOW_TYPE");
        bool normal = types.Length == 0 || types.Contains(Atom("_NET_WM_WINDOW_TYPE_NORMAL"));
        return new(names.Length > 1 ? names[1] : names[0], title, win.Process,
            IsAppWindow: normal && Longs(hwnd, "WM_TRANSIENT_FOR").Length == 0 && !HasState(hwnd, "_NET_WM_STATE_SKIP_TASKBAR"),
            HasCaption: !HasState(hwnd, "_NET_WM_STATE_FULLSCREEN"),
            CanMaximize: true,
            IsVisible: OnCurrentDesktop(hwnd),
            IsOwnProcess: win.Own);
    }

    private bool OnCurrentDesktop(nint w) =>
        Longs(w, "_NET_WM_DESKTOP") is not [var desktop, ..] || (uint)desktop == uint.MaxValue
        || Longs(_root, "_NET_CURRENT_DESKTOP") is not [var current, ..] || desktop == current;

    /// <summary>Exécutable du processus, sinon (Flatpak, autre utilisateur) le nom d'instance de WM_CLASS.</summary>
    private string ProcessName(nint w, int pid)
    {
        try
        {
            if (pid > 0 && File.ResolveLinkTarget($"/proc/{pid}/exe", false) is { } exe)
                return exe.Name.Replace(" (deleted)", ""); // application mise à jour pendant qu'elle tourne
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Text(w, "WM_CLASS").Split('\0')[0];
    }

    public bool Exists(nint hwnd) => _wins.ContainsKey(hwnd);
    public bool IsVisible(nint hwnd) => Exists(hwnd) && OnCurrentDesktop(hwnd);
    public bool IsMinimized(nint hwnd) => Exists(hwnd) && HasState(hwnd, "_NET_WM_STATE_HIDDEN");
    public bool IsMaximized(nint hwnd) => _wins.TryGetValue(hwnd, out var win)
        && (hwnd == _frozen ? win.Maximized : HasState(hwnd, "_NET_WM_STATE_MAXIMIZED_VERT", "_NET_WM_STATE_MAXIMIZED_HORZ"));
    /// <summary>Un ordre à une application bloquée ne retient que le gestionnaire de fenêtres, jamais SplitScreen.</summary>
    public bool IsHung(nint hwnd) => false;
    public RectI? WindowRect(nint hwnd) => !_wins.TryGetValue(hwnd, out var win) ? null : hwnd == _frozen ? win.Rect : Outer(hwnd);
    public RectI? VisibleRect(nint hwnd) => WindowRect(hwnd)?.Inflate(Negative(Extents(hwnd, "_GTK_FRAME_EXTENTS")));
    public RectI? NormalRect(nint hwnd, MonitorInfo? primary) => _wins.GetValueOrDefault(hwnd)?.Normal;
    public Thickness DefaultMaxInset(nint hwnd, int dpi) => default;

    // ── Fenêtres : actions ──

    /// <summary>Message au gestionnaire de fenêtres (EWMH).</summary>
    private void Send(nint w, string type, params ReadOnlySpan<long> data)
    {
        var e = new XEvent { Type = ClientMessage, Window = w, Atom = Atom(type), Format = 32 };
        for (int i = 0; i < data.Length; i++) e.Data[i] = data[i];
        XSendEvent(D, _root, 0, SubstructureRedirectMask | SubstructureNotifyMask, ref e);
        XFlush(_display);
    }

    private void SetState(nint w, bool on, string a, string? b = null) =>
        Send(w, "_NET_WM_STATE", on ? 1 : 0, Atom(a), b is null ? 0 : Atom(b), User);

    private void SendMoveResize(nint w, Target t)
    {
        var outer = t.Visible ? t.Rect.Inflate(Extents(w, "_GTK_FRAME_EXTENTS")) : t.Rect;
        var r = outer.Inflate(Negative(Extents(w, "_NET_FRAME_EXTENTS")));
        // Gravité statique (10) : x et y sont ceux du contenu, quel que soit le cadre. Bits 8 à 11 : x, y, largeur et hauteur fournis.
        Send(w, "_NET_MOVERESIZE_WINDOW", 10 | 0xF << 8 | User << 12, r.Left, r.Top, Math.Max(1, r.Width), Math.Max(1, r.Height));
    }

    private MoveResult Move(nint hwnd, RectI rect, bool visible)
    {
        if (!Exists(hwnd)) return MoveResult.Failed;
        SendMoveResize(hwnd, _targets[hwnd] = new Target(rect, visible));
        return MoveResult.Ok;
    }

    public MoveResult SetRect(nint hwnd, RectI rect, bool force = false) => Move(hwnd, rect, visible: false);

    public MoveResult PlaceVisible(nint hwnd, RectI visible)
    {
        // Agrandie ou en plein écran, une fenêtre ignore tout déplacement : en sortir d'abord.
        if (HasState(hwnd, "_NET_WM_STATE_FULLSCREEN")) SetState(hwnd, false, "_NET_WM_STATE_FULLSCREEN");
        if (HasState(hwnd, "_NET_WM_STATE_MAXIMIZED_VERT") || HasState(hwnd, "_NET_WM_STATE_MAXIMIZED_HORZ")) Restore(hwnd);
        if (IsMinimized(hwnd)) Unminimize(hwnd);
        return Move(hwnd, visible, visible: true);
    }

    public void Maximize(nint hwnd)
    {
        _targets.Remove(hwnd);
        SetState(hwnd, true, "_NET_WM_STATE_MAXIMIZED_VERT", "_NET_WM_STATE_MAXIMIZED_HORZ");
    }

    public void Restore(nint hwnd)
    {
        _targets.Remove(hwnd);
        SetState(hwnd, false, "_NET_WM_STATE_MAXIMIZED_VERT", "_NET_WM_STATE_MAXIMIZED_HORZ");
    }

    public void Unminimize(nint hwnd) => XMapWindow(D, hwnd);
    public void Activate(nint hwnd) => Send(hwnd, "_NET_ACTIVE_WINDOW", User);
    public void SetSeamless(nint hwnd, bool on) { }

    // ── Superpositions ──

    /// <summary>
    /// Place une fenêtre de SplitScreen au pixel près, hors du gestionnaire de fenêtres, transparente aux clics et découpée à
    /// la forme donnée (sans compositeur, un fond transparent serait noir).
    /// </summary>
    private void PinOverlay(nint w, RectI bounds, IReadOnlyList<RectI> shape)
    {
        var a = new XSetWindowAttributes { OverrideRedirect = 1 };
        XChangeWindowAttributes(D, w, 1 << 9 /* CWOverrideRedirect */, ref a);
        XRectangle[] rects = [.. shape.Select(r => new XRectangle { X = (short)r.Left, Y = (short)r.Top, Width = (ushort)r.Width, Height = (ushort)r.Height })];
        XShapeCombineRectangles(D, w, 0 /* ShapeBounding */, 0, 0, rects, rects.Length, 0, 0);
        XShapeCombineRectangles(D, w, 2 /* ShapeInput */, 0, 0, [], 0, 0, 0);
        XMoveResizeWindow(D, w, bounds.Left, bounds.Top, (uint)bounds.Width, (uint)bounds.Height);
        XRaiseWindow(D, w);
        XFlush(_display);
    }

    public bool ZonesVisible => _overlays.ZonesVisible;
    public void ShowZones(IReadOnlyList<MonitorState> monitors, string? highlightMonitor, IReadOnlyList<int> highlight) =>
        _overlays.ShowZones(monitors, highlightMonitor, highlight, null);
    public void FlashZones(IReadOnlyList<MonitorState> monitors, int durationMs, string? caption = null) => _overlays.FlashZones(monitors, durationMs, caption);
    public void HideZones() => _overlays.HideZones();
    public void ShowMessage(MonitorState monitor, string text) => _overlays.ShowMessage(monitor.Info, text);
    public void ShowStacks(IReadOnlyList<(MonitorState Monitor, int Zone, int Count)> stacks) => _overlays.ShowStacks(stacks);
    public nint CaptionTarget => 0;
    public RectI CaptionButtonRect(nint hwnd, WindowFacts facts, RectI visible, int dpi) => default;
    public void ShowCaptionButton(nint hwnd, string process, RectI rect, CaptionAction action) { }
    public void HideCaptionButton() { }

    // ── Services ──

    public IEngineTimer CreateTimer(int intervalMs, Action tick) => new UiTimer(intervalMs, tick);

    // ponytail: Alt = Mod1 et Super = Mod4, comme partout ; lire XGetModifierMapping si un clavier fait exception.
    private static uint Mods(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? ShiftMask : 0) | (m.HasFlag(KeyModifiers.Control) ? ControlMask : 0)
        | (m.HasFlag(KeyModifiers.Alt) ? Mod1Mask : 0) | (m.HasFlag(KeyModifiers.Win) ? Mod4Mask : 0);

    /// <summary>Verr Maj et Verr Num font partie de l'état du clavier : il faut réserver chaque combinaison.</summary>
    private static readonly uint[] Locks = [0, LockMask, Mod2Mask, LockMask | Mod2Mask];

    /// <summary>Touche virtuelle Windows (forme de la configuration) → keysym X11.</summary>
    private static int Keysym(int vk) => vk switch
    {
        >= 'A' and <= 'Z' => vk + 32,
        >= '0' and <= '9' or 0x20 => vk,
        >= 0x70 and <= 0x87 => 0xFFBE + vk - 0x70,
        0x0D => 0xFF0D, 0x09 => 0xFF09, 0x1B => 0xFF1B, 0x08 => 0xFF08,
        0x25 => 0xFF51, 0x26 => 0xFF52, 0x27 => 0xFF53, 0x28 => 0xFF54,
        0x21 => 0xFF55, 0x22 => 0xFF56, 0x23 => 0xFF57, 0x24 => 0xFF50,
        0x2D => 0xFF63, 0x2E => 0xFFFF,
        _ => 0,
    };

    public bool RegisterHotkey(int id, Hotkey hotkey)
    {
        int code = XKeysymToKeycode(D, Keysym(hotkey.VirtualKey));
        uint mods = Mods(hotkey.Modifiers);
        if (code == 0 || _hotkeys.Values.Any(h => h.Code == code && h.Mods == mods)) return false;
        bool ok = Checked(() => { foreach (var l in Locks) XGrabKey(_display, code, mods | l, _root, 1, 1, 1); });
        if (ok) _hotkeys[id] = (hotkey, code, mods);
        else foreach (var l in Locks) XUngrabKey(_display, code, mods | l, _root);
        return ok;
    }

    public void UnregisterHotkey(int id)
    {
        if (!_hotkeys.Remove(id, out var h)) return;
        foreach (var l in Locks) XUngrabKey(D, h.Code, h.Mods | l, _root);
    }

    /// <summary>Disposition du clavier changée : les touches n'ont peut-être plus les mêmes codes.</summary>
    private void RegrabAll()
    {
        var all = _hotkeys.ToList();
        if (all.All(h => XKeysymToKeycode(D, Keysym(h.Value.Key.VirtualKey)) == h.Value.Code)) return;
        foreach (var (id, _) in all) UnregisterHotkey(id);
        foreach (var (id, h) in all)
            if (!RegisterHotkey(id, h.Key)) Log.Warn($"Raccourci {h.Key} perdu après le changement de clavier.");
    }

    private void OnKey(int code, uint state)
    {
        uint mods = state & (ShiftMask | ControlMask | Mod1Mask | Mod4Mask);
        foreach (var (id, h) in _hotkeys)
            if (h.Code == code && h.Mods == mods) { HotkeyPressed?.Invoke(id); return; }
    }

    /// <summary>Exécute des requêtes et attend de savoir si le serveur en a refusé une (combinaison déjà réservée).</summary>
    private bool Checked(Action requests)
    {
        XSync(D, 0);
        _error = false;
        nint previous = XSetErrorHandler((nint)(delegate* unmanaged<nint, nint, int>)&OnError);
        requests();
        XSync(_display, 0);
        XSetErrorHandler(previous);
        return !_error;
    }

    [UnmanagedCallersOnly]
    private static int OnError(nint display, nint e) { _error = true; return 0; }

    private static string AutoStartPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", "splitscreen.desktop");

    public bool AutoStart
    {
        get => File.Exists(AutoStartPath);
        set
        {
            if (!value) { File.Delete(AutoStartPath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(AutoStartPath)!);
            // Chemin protégé selon la norme « Desktop Entry » (guillemets, puis échappement général).
            string exe = string.Concat(Environment.ProcessPath!.Select(ch => ch switch
            {
                '"' or '`' or '$' => @"\\" + ch, '\\' => @"\\\\", '%' => "%%", _ => ch.ToString(),
            }));
            File.WriteAllText(AutoStartPath, $"[Desktop Entry]\nType=Application\nName=SplitScreen\nExec=\"{exe}\"\nTerminal=false\n");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var id in _hotkeys.Keys.ToList()) UnregisterHotkey(id);
        _flush.Dispose();
        XSync(_display, 0);
        _disposed = true; // la connexion se ferme avec le processus : le thread d'attente l'utilise encore
    }

    private sealed class UiTimer : IEngineTimer
    {
        private readonly DispatcherTimer _timer;

        public UiTimer(int intervalMs, Action tick)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(intervalMs) };
            _timer.Tick += (_, _) => tick();
        }

        public void Start() => _timer.Start();
        public void Stop() => _timer.Stop();
        public void Dispose() => _timer.Stop();
    }
}
