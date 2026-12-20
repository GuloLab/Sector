using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.Desktop.KWin;

/// <summary>
/// Petit client Wayland, pour les deux informations qu'un script KWin n'a pas : les touches de modification enfoncées
/// (protocole KDE « keystate », qui répond même pendant un glisser) et la disposition du clavier. Il ne voit aucune frappe.
/// </summary>
internal sealed unsafe class WaylandKeys : IDisposable
{
    private const uint Display = 1, Registry = 2;
    private const uint Pressed = 3;
    private const int ReleaseMs = 100;

    private readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly Queue<int> _fds = new();
    private volatile KeyModifiers _down, _recent; // _recent : relâchées il y a moins de ReleaseMs
    private long _releasedAt;
    private volatile bool _hasKeyState;
    // Le protocole impose des numéros d'objets consécutifs, dans l'ordre de création.
    private uint _lastId = Registry, _keyState, _keyboard;

    /// <summary>Signe donné sans Maj par la touche de chaque chiffre (AZERTY : « & » pour 1), en majuscule.</summary>
    public IReadOnlyDictionary<char, IReadOnlyList<int>> DigitSymbols { get; private set; } = new Dictionary<char, IReadOnlyList<int>>();

    /// <summary>Faux : KWin trop ancien pour dire quelles touches sont enfoncées.</summary>
    public bool HasKeyState => _hasKeyState;

    /// <summary>Disposition du clavier reçue ou changée (hors du thread de l'interface).</summary>
    public event Action? LayoutChanged;

    /// <exception cref="SocketException">Compositeur injoignable.</exception>
    public WaylandKeys()
    {
        string name = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 } d ? d : "wayland-0";
        _socket.Connect(new UnixDomainSocketEndPoint(Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "", name)));
        Send(Display, 1, Registry); // wl_display.get_registry
        new Thread(Read) { IsBackground = true, Name = "Wayland" }.Start();
    }

    /// <summary>
    /// Vrai encore un court instant après le relâchement : Maj lâchée en même temps que la souris est souvent annoncée avant
    /// la fin du glisser, qui arrive par un autre canal.
    /// </summary>
    public bool IsDown(KeyModifiers modifier) =>
        (_down & modifier) != 0 || ((_recent & modifier) != 0 && Environment.TickCount64 - Volatile.Read(ref _releasedAt) < ReleaseMs);

    private void Send(uint target, int opcode, params uint[] args)
    {
        uint[] message = [target, (uint)(8 + args.Length * 4) << 16 | (uint)opcode, .. args];
        _socket.Send(MemoryMarshal.AsBytes<uint>(message));
    }

    private uint Bind(uint name, string iface, uint version)
    {
        var text = new byte[(iface.Length + 4) & ~3]; // zéro final compris, aligné sur 4
        Encoding.ASCII.GetBytes(iface, text);
        Send(Registry, 0, [name, (uint)iface.Length + 1, .. MemoryMarshal.Cast<byte, uint>(text), version, ++_lastId]);
        return _lastId;
    }

    private void Read()
    {
        var buffer = new byte[1 << 16]; // un message Wayland tient toujours dans 64 Kio
        int length = 0;
        try
        {
            while (Receive(buffer.AsSpan(length)) is > 0 and var n)
            {
                length += n;
                int at = 0;
                while (length - at >= 8)
                {
                    uint target = BitConverter.ToUInt32(buffer, at), head = BitConverter.ToUInt32(buffer, at + 4);
                    int size = (int)(head >> 16);
                    if (size < 8 || length - at < size) break;
                    Handle(target, (int)(head & 0xFFFF), buffer.AsSpan(at + 8, size - 8));
                    at += size;
                }
                buffer.AsSpan(at, length - at).CopyTo(buffer);
                length -= at;
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        _down = KeyModifiers.None;
    }

    private void Handle(uint from, int opcode, ReadOnlySpan<byte> body)
    {
        var args = MemoryMarshal.Cast<byte, uint>(body);
        switch (from, opcode)
        {
            case (Display, 0): // error : objet, code, texte
                Log.Warn("Wayland : " + Encoding.UTF8.GetString(body[12..]).TrimEnd('\0'));
                break;
            case (Registry, 0): // global : nom, interface, version
                string iface = Encoding.ASCII.GetString(body.Slice(8, (int)args[1] - 1));
                if (iface == "org_kde_kwin_keystate" && args[^1] >= 5) // 5 : Maj, Ctrl, Alt et Super
                {
                    _hasKeyState = true;
                    Send(_keyState = Bind(args[0], iface, 5), 0); // fetchStates
                }
                else if (iface == "wl_seat" && _keyboard == 0)
                {
                    uint seat = Bind(args[0], iface, 1);
                    Send(seat, 1, _keyboard = ++_lastId); // get_keyboard
                }
                break;
            case var _ when from == _keyState && opcode == 0: // stateChanged : touche, état
                var mod = args[0] switch { 3 => KeyModifiers.Alt, 4 => KeyModifiers.Control, 5 => KeyModifiers.Shift, 6 => KeyModifiers.Win, _ => KeyModifiers.None };
                if (args[1] == Pressed) { _down |= mod; break; }
                if ((_down & mod) == 0) break;
                long now = Environment.TickCount64;
                _recent = now - _releasedAt < ReleaseMs ? _recent | mod : mod;
                Volatile.Write(ref _releasedAt, now);
                _down &= ~mod;
                break;
            case var _ when from == _keyboard && opcode == 0: // keymap : format, (descripteur), taille
                if (_fds.TryDequeue(out int fd)) ReadKeymap(fd, (int)args[1]);
                break;
        }
    }

    private void ReadKeymap(int fd, int size)
    {
        var text = new byte[size + 1];
        nint read;
        fixed (byte* p = text) read = pread(fd, p, (nuint)size, 0);
        close(fd);
        if (read != size) return;
        try { DigitSymbols = Symbols(text); }
        catch (DllNotFoundException) { Log.Warn("libxkbcommon absente : Mod+1 à 9 peuvent rester muets sur un clavier AZERTY."); }
        LayoutChanged?.Invoke();
    }

    /// <summary>Touches de la rangée des chiffres qui donnent autre chose sans Maj, pour chaque disposition installée.</summary>
    private static Dictionary<char, IReadOnlyList<int>> Symbols(byte[] keymapText)
    {
        var result = new Dictionary<char, IReadOnlyList<int>>();
        nint context = xkb_context_new(0), keymap = xkb_keymap_new_from_string(context, keymapText, 1, 0);
        if (keymap != 0)
        {
            uint Symbol(uint key, uint layout, uint level) =>
                xkb_keymap_key_get_syms_by_level(keymap, key, layout, level, out uint* symbols) == 1 ? symbols[0] : 0;
            for (uint key = 10; key <= 19; key++) // touches 1 à 9, puis 0
            {
                char digit = (char)('0' + (key - 9) % 10);
                var found = new HashSet<int>();
                for (uint layout = 0; layout < xkb_keymap_num_layouts(keymap); layout++)
                    if (Symbol(key, layout, 0) is not 0 and var plain && plain != digit && Symbol(key, layout, 1) == digit
                        && xkb_keysym_to_utf32(plain) is > 32 and < 0x10000 and var c)
                        found.Add(char.ToUpperInvariant((char)c));
                if (found.Count > 0) result[digit] = [.. found];
            }
            xkb_keymap_unref(keymap);
        }
        xkb_context_unref(context);
        return result;
    }

    public void Dispose() => _socket.Dispose();

    // ── Réception avec descripteurs de fichiers, que Socket ne sait pas lire ──

    [StructLayout(LayoutKind.Sequential)]
    private struct IoVec { public byte* Base; public nuint Length; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsgHdr { public nint Name; public uint NameLength; public IoVec* Iov; public nuint IovLength; public byte* Control; public nuint ControlLength; public int Flags; }

    private int Receive(Span<byte> into)
    {
        const int header = 16; // cmsghdr : taille (8), niveau (4), type (4)
        byte* control = stackalloc byte[256];
        fixed (byte* p = into)
        {
            var iov = new IoVec { Base = p, Length = (nuint)into.Length };
            var message = new MsgHdr { Iov = &iov, IovLength = 1, Control = control, ControlLength = 256 };
            nint n = recvmsg((int)_socket.Handle, &message, 0x40000000 /* MSG_CMSG_CLOEXEC */);
            for (nuint at = 0; n > 0 && at + header < message.ControlLength;)
            {
                nuint size = *(nuint*)(control + at);
                if (size < header) break;
                if (*(int*)(control + at + 8) == 1 && *(int*)(control + at + 12) == 1) // SOL_SOCKET, SCM_RIGHTS
                    for (nuint d = header; d + 4 <= size; d += 4) _fds.Enqueue(*(int*)(control + at + d));
                at += (size + 7) & ~(nuint)7;
            }
            return (int)n;
        }
    }

    [DllImport("libc", SetLastError = true)] private static extern nint recvmsg(int socket, MsgHdr* message, int flags);
    [DllImport("libc")] private static extern nint pread(int fd, byte* buffer, nuint count, nint offset);
    [DllImport("libc")] private static extern int close(int fd);

    private const string Xkb = "libxkbcommon.so.0";
    [DllImport(Xkb)] private static extern nint xkb_context_new(int flags);
    [DllImport(Xkb)] private static extern void xkb_context_unref(nint context);
    [DllImport(Xkb)] private static extern nint xkb_keymap_new_from_string(nint context, byte[] text, int format, int flags);
    [DllImport(Xkb)] private static extern void xkb_keymap_unref(nint keymap);
    [DllImport(Xkb)] private static extern uint xkb_keymap_num_layouts(nint keymap);
    [DllImport(Xkb)] private static extern int xkb_keymap_key_get_syms_by_level(nint keymap, uint key, uint layout, uint level, out uint* symbols);
    [DllImport(Xkb)] private static extern uint xkb_keysym_to_utf32(uint keysym);
}
