using System.Runtime.InteropServices;

namespace SplitScreen.Desktop.X11;

/// <summary>Xlib, XInput 2, XRandR et XShape : seulement ce que l'adaptateur utilise (64 bits).</summary>
internal static unsafe class Xlib
{
    private const string X11 = "libX11.so.6", Xi = "libXi.so.6", Xrandr = "libXrandr.so.2", Xext = "libXext.so.6";

    // Types d'événements
    public const int KeyPress = 2, KeyRelease = 3, DestroyNotify = 17, ReparentNotify = 21, ConfigureNotify = 22, PropertyNotify = 28,
        ClientMessage = 33, MappingNotify = 34, GenericEvent = 35;
    public const int XI_RawButtonPress = 15, XI_RawButtonRelease = 16;
    // Masques
    public const nint StructureNotifyMask = 1 << 17, SubstructureNotifyMask = 1 << 19, SubstructureRedirectMask = 1 << 20, PropertyChangeMask = 1 << 22;
    public const uint ShiftMask = 1, LockMask = 2, ControlMask = 4, Mod1Mask = 8, Mod2Mask = 16, Mod4Mask = 64;

    [DllImport(X11)] public static extern nint XOpenDisplay(string? name);
    [DllImport(X11)] public static extern int XCloseDisplay(nint d);
    [DllImport(X11)] public static extern nint XDefaultRootWindow(nint d);
    [DllImport(X11)] public static extern int XConnectionNumber(nint d);
    [DllImport(X11)] public static extern int XPending(nint d);
    [DllImport(X11)] public static extern int XNextEvent(nint d, out XEvent e);
    [DllImport(X11)] public static extern int XFlush(nint d);
    [DllImport(X11)] public static extern int XSync(nint d, int discard);
    [DllImport(X11)] public static extern nint XInternAtom(nint d, string name, int onlyIfExists);
    [DllImport(X11)] public static extern nint XGetAtomName(nint d, nint atom);
    [DllImport(X11)] public static extern int XFree(nint p);
    [DllImport(X11)] public static extern int XGetWindowProperty(nint d, nint w, nint atom, nint offset, nint length, int delete, nint type,
        out nint actualType, out int format, out nint items, out nint after, out nint data);
    [DllImport(X11)] public static extern int XSelectInput(nint d, nint w, nint mask);
    [DllImport(X11)] public static extern int XGetGeometry(nint d, nint w, out nint root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);
    [DllImport(X11)] public static extern int XTranslateCoordinates(nint d, nint from, nint to, int x, int y, out int dx, out int dy, out nint child);
    [DllImport(X11)] public static extern int XQueryPointer(nint d, nint w, out nint root, out nint child, out int rx, out int ry, out int wx, out int wy, out uint mask);
    [DllImport(X11)] public static extern int XQueryTree(nint d, nint w, out nint root, out nint parent, out nint children, out uint count);
    [DllImport(X11)] public static extern int XSendEvent(nint d, nint w, int propagate, nint mask, ref XEvent e);
    [DllImport(X11)] public static extern int XMapWindow(nint d, nint w);
    [DllImport(X11)] public static extern int XMoveResizeWindow(nint d, nint w, int x, int y, uint width, uint height);
    [DllImport(X11)] public static extern int XRaiseWindow(nint d, nint w);
    [DllImport(X11)] public static extern int XChangeWindowAttributes(nint d, nint w, nuint mask, ref XSetWindowAttributes a);
    [DllImport(X11)] public static extern byte XKeysymToKeycode(nint d, nint keysym);
    [DllImport(X11)] public static extern int XGrabKey(nint d, int keycode, uint modifiers, nint w, int ownerEvents, int pointerMode, int keyboardMode);
    [DllImport(X11)] public static extern int XUngrabKey(nint d, int keycode, uint modifiers, nint w);
    [DllImport(X11)] public static extern int XRefreshKeyboardMapping(ref XEvent e);
    [DllImport(X11)] public static extern int XkbSetDetectableAutoRepeat(nint d, int on, out int supported);
    [DllImport(X11)] public static extern nint XSetErrorHandler(nint handler);
    [DllImport(X11)] public static extern int XQueryExtension(nint d, string name, out int opcode, out int firstEvent, out int firstError);
    [DllImport(X11)] public static extern int XGetEventData(nint d, ref XEvent cookie);
    [DllImport(X11)] public static extern void XFreeEventData(nint d, ref XEvent cookie);

    [DllImport(Xi)] public static extern int XIQueryVersion(nint d, ref int major, ref int minor);
    [DllImport(Xi)] public static extern int XISelectEvents(nint d, nint w, ref XIEventMask mask, int count);

    [DllImport(Xrandr)] public static extern int XRRQueryExtension(nint d, out int eventBase, out int errorBase);
    [DllImport(Xrandr)] public static extern void XRRSelectInput(nint d, nint w, int mask);
    [DllImport(Xrandr)] public static extern XRRMonitorInfo* XRRGetMonitors(nint d, nint w, int activeOnly, out int count);
    [DllImport(Xrandr)] public static extern void XRRFreeMonitors(XRRMonitorInfo* monitors);
    [DllImport(Xrandr)] public static extern int XRRGetOutputProperty(nint d, nint output, nint property, nint offset, nint length, int delete, int pending,
        nint type, out nint actualType, out int format, out nint items, out nint after, out nint data);

    [DllImport(Xext)] public static extern void XShapeCombineRectangles(nint d, nint w, int kind, int x, int y, XRectangle[] rects, int count, int op, int ordering);

    [DllImport("libc", SetLastError = true)] public static extern int poll(ref PollFd fd, nuint count, int timeoutMs);

    [StructLayout(LayoutKind.Sequential)] public struct PollFd { public int Fd; public short Events, Revents; }

    /// <summary>Union XEvent : les champs lus, à leur position dans les structures Xlib.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    public struct XEvent
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(16)] public int SendEvent;
        [FieldOffset(24)] public nint Display;
        /// <summary>Fenêtre qui reçoit l'événement ; la fenêtre concernée pour PropertyNotify et ClientMessage.</summary>
        [FieldOffset(32)] public nint Window;
        // PropertyNotify, ClientMessage
        [FieldOffset(40)] public nint Atom;
        // Configure/Reparent/DestroyNotify
        [FieldOffset(40)] public nint Subject;
        // ClientMessage
        [FieldOffset(48)] public int Format;
        [FieldOffset(56)] public fixed long Data[5];
        // Key
        [FieldOffset(80)] public uint State;
        [FieldOffset(84)] public int KeyCode;
        // Generic
        [FieldOffset(32)] public int Extension;
        [FieldOffset(36)] public int EvType;
        [FieldOffset(48)] public nint Cookie;
    }

    /// <summary>Contenu d'un événement brut d'XInput 2, lu par <see cref="XGetEventData"/>.</summary>
    [StructLayout(LayoutKind.Explicit)]
    public struct XIRawEvent
    {
        /// <summary>Numéro du bouton.</summary>
        [FieldOffset(56)] public int Detail;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XErrorEvent { public int Type; public nint Display; public nint Resource; public nint Serial; public byte Code, Request, Minor; }

    [StructLayout(LayoutKind.Sequential)]
    public struct XSetWindowAttributes
    {
        public nint BackgroundPixmap, BackgroundPixel, BorderPixmap, BorderPixel;
        public int BitGravity, WinGravity, BackingStore;
        public nint BackingPlanes, BackingPixel;
        public int SaveUnder;
        public nint EventMask, DoNotPropagateMask;
        public int OverrideRedirect;
        public nint Colormap, Cursor;
    }

    [StructLayout(LayoutKind.Sequential)] public struct XRectangle { public short X, Y; public ushort Width, Height; }

    [StructLayout(LayoutKind.Sequential)] public struct XIEventMask { public int DeviceId, MaskLength; public nint Mask; }

    [StructLayout(LayoutKind.Sequential)]
    public struct XRRMonitorInfo { public nint Name; public int Primary, Automatic, OutputCount, X, Y, Width, Height, MmWidth, MmHeight; public nint* Outputs; }
}
