using SplitScreen.App.Native;
using SplitScreen.Core;

namespace SplitScreen.App.Engine;

/// <summary>
/// Fenêtre cachée de premier niveau (et non « message-only ») : elle reçoit les raccourcis et les diffusions
/// système (WM_DISPLAYCHANGE, WM_SETTINGCHANGE).
/// </summary>
internal sealed class MessageWindow : NativeWindow, IDisposable
{
    public event Action<int>? Hotkey;
    public event Action? DisplayChanged;
    public event Action? ExitRequested;
    public event Action? EditorRequested;

    private const string Caption = "SplitScreen.MessageWindow";
    private static readonly int ExitMessage = Win32.RegisterWindowMessage("SplitScreen.Exit");
    private static readonly int EditorMessage = Win32.RegisterWindowMessage("SplitScreen.Editor");

    /// <summary>Demande à l'instance en cours de se fermer proprement (--exit).</summary>
    public static bool PostExit() => Post(ExitMessage);

    /// <summary>Demande à l'instance en cours d'ouvrir l'éditeur de disposition (--editor).</summary>
    public static bool PostEditor() => Post(EditorMessage);

    private static bool Post(int msg)
    {
        nint h = Win32.FindWindow(null, Caption);
        return h != 0 && msg != 0 && Win32.PostMessage(h, msg, 0, 0);
    }

    public MessageWindow()
    {
        CreateHandle(new CreateParams { Caption = Caption, ExStyle = 0x80 /* WS_EX_TOOLWINDOW */ });
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == ExitMessage && ExitMessage != 0) { ExitRequested?.Invoke(); return; }
        if (m.Msg == EditorMessage && EditorMessage != 0) { EditorRequested?.Invoke(); return; }
        switch (m.Msg)
        {
            case Win32.WM_HOTKEY:
                Hotkey?.Invoke((int)m.WParam);
                break;
            case Win32.WM_DISPLAYCHANGE:
                DisplayChanged?.Invoke();
                break;
            case Win32.WM_SETTINGCHANGE when (int)m.WParam == Win32.SPI_SETWORKAREA:
                DisplayChanged?.Invoke();
                break;
        }
        base.WndProc(ref m);
    }

    public void Dispose() => DestroyHandle();
}

/// <summary>Enregistrement des raccourcis globaux (RegisterHotKey), avec repli en cas de conflit.</summary>
internal sealed class HotkeyManager : IDisposable
{
    private const int SnapshotBase = 1000;
    private const int SwapBase = 900;
    private readonly nint _hwnd;
    private readonly Dictionary<int, HotkeyAction> _actions = new();
    private readonly Dictionary<int, Snapshot> _snapshots = new();
    private readonly List<int> _registered = new();
    private readonly List<int> _swapIds = new();

    public HotkeyManager(nint hwnd) => _hwnd = hwnd;

    /// <summary>Raccourcis effectivement actifs (action → texte), pour l'aide et le menu.</summary>
    public Dictionary<HotkeyAction, string> Effective { get; } = new();

    /// <summary>Enregistre tous les raccourcis ; renvoie la liste des problèmes à signaler.</summary>
    public List<string> RegisterAll(AppConfig cfg)
    {
        UnregisterAll();
        var problems = new List<string>();
        int id = 1;
        foreach (var (action, text) in cfg.Hotkeys.OrderBy(k => k.Key))
        {
            if (string.IsNullOrEmpty(text) || Hotkey.Parse(text) is not { } hk) continue;
            if (Hotkey.IsKnownWindowsShortcut(hk))
                problems.Add($"{action} : « {hk} » est un raccourci de Windows.");
            if (TryRegister(id, hk))
            {
                _actions[id] = action;
                Effective[action] = hk.ToString();
            }
            else
            {
                var fb = hk.Fallback();
                if (fb != hk && TryRegister(id, fb))
                {
                    _actions[id] = action;
                    Effective[action] = fb.ToString();
                    problems.Add($"{action} : « {hk} » déjà pris, remplacé par « {fb} ».");
                }
                else problems.Add($"{action} : « {hk} » déjà pris par une autre application (désactivé).");
            }
            id++;
        }
        int sid = SnapshotBase;
        foreach (var s in cfg.Snapshots)
        {
            if (string.IsNullOrEmpty(s.Hotkey) || Hotkey.Parse(s.Hotkey) is not { } hk) continue;
            if (TryRegister(sid, hk)) _snapshots[sid] = s;
            else problems.Add($"Instantané « {s.Name} » : « {hk} » déjà pris.");
            sid++;
        }
        foreach (var p in problems) Log.Warn("Raccourci : " + p);
        return problems;
    }

    private bool TryRegister(int id, Hotkey hk)
    {
        bool ok = Win32.RegisterHotKey(_hwnd, id, (uint)hk.Modifiers | Win32.MOD_NOREPEAT, (uint)hk.VirtualKey);
        if (ok) _registered.Add(id);
        return ok;
    }

    /// <summary>Résout un identifiant WM_HOTKEY.</summary>
    public (HotkeyAction? Action, Snapshot? Snapshot, Direction? SwapDir, bool SwapCancel) Resolve(int id)
    {
        if (_actions.TryGetValue(id, out var a)) return (a, null, null, false);
        if (_snapshots.TryGetValue(id, out var s)) return (null, s, null, false);
        if (id >= SwapBase && id < SwapBase + 5)
            return id == SwapBase + 4 ? (null, null, null, true) : (null, null, (Direction)(id - SwapBase), false);
        return (null, null, null, false);
    }

    /// <summary>Flèches seules (et Échap) pendant le mode échange ; toujours libérées ensuite.</summary>
    public void SetSwapKeys(bool on)
    {
        foreach (var id in _swapIds) Win32.UnregisterHotKey(_hwnd, id);
        _swapIds.Clear();
        if (!on) return;
        int[] vks = [0x25, 0x26, 0x27, 0x28, Win32.VK_ESCAPE]; // ordre = Direction.Left, Up, Right, Down, puis Échap
        for (int i = 0; i < vks.Length; i++)
            if (Win32.RegisterHotKey(_hwnd, SwapBase + i, Win32.MOD_NOREPEAT, (uint)vks[i])) _swapIds.Add(SwapBase + i);
    }

    private void UnregisterAll()
    {
        foreach (var id in _registered) Win32.UnregisterHotKey(_hwnd, id);
        _registered.Clear();
        _actions.Clear();
        _snapshots.Clear();
        Effective.Clear();
    }

    public void Dispose()
    {
        SetSwapKeys(false);
        UnregisterAll();
    }
}
