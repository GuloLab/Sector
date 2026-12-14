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
    public event Action? OpenRequested;
    /// <summary>Test silencieux : fenêtre imposée au bouton de légende (wParam = handle, 0 = premier plan).</summary>
    public event Action<nint>? CaptionTargetRequested;

    private const string Caption = "SplitScreen.MessageWindow";
    private static readonly int ExitMessage = Win32.RegisterWindowMessage("SplitScreen.Exit");
    private static readonly int EditorMessage = Win32.RegisterWindowMessage("SplitScreen.Editor");
    private static readonly int OpenMessage = Win32.RegisterWindowMessage("SplitScreen.Open");
    private static readonly int CaptionTargetMessage = Win32.RegisterWindowMessage("SplitScreen.CaptionTarget");

    /// <summary>Demande à l'instance en cours de se fermer proprement (--exit).</summary>
    public static bool PostExit() => Post(ExitMessage);

    /// <summary>Demande à l'instance en cours d'ouvrir l'éditeur de disposition (--editor).</summary>
    public static bool PostEditor() => Post(EditorMessage);

    public enum OpenResult { Opened, NotRunning, Blocked }

    /// <summary>
    /// Demande à l'instance en cours d'ouvrir sa fenêtre principale (relance de l'exe, --ui).
    /// <see cref="OpenResult.Blocked"/> : Windows a refusé le message (instance plus privilégiée d'une ancienne version).
    /// </summary>
    public static OpenResult PostOpen()
    {
        nint h = Win32.FindWindow(null, Caption);
        if (h == 0 || OpenMessage == 0) return OpenResult.NotRunning;
        // Le processus lancé par l'utilisateur a le droit de premier plan : il le cède à l'instance existante.
        Win32.GetWindowThreadProcessId(h, out uint pid);
        Win32.AllowSetForegroundWindow(pid);
        if (Win32.PostMessage(h, OpenMessage, 0, 0)) return OpenResult.Opened;
        return System.Runtime.InteropServices.Marshal.GetLastWin32Error() == 5 ? OpenResult.Blocked : OpenResult.NotRunning;
    }

    private static bool Post(int msg)
    {
        nint h = Win32.FindWindow(null, Caption);
        return h != 0 && msg != 0 && Win32.PostMessage(h, msg, 0, 0);
    }

    public MessageWindow()
    {
        CreateHandle(new CreateParams { Caption = Caption, ExStyle = 0x80 /* WS_EX_TOOLWINDOW */ });
        // Lancé en administrateur : Windows (UIPI) bloque les messages des processus normaux. Seul « ouvrir la
        // fenêtre » est autorisé (aucune donnée, aucune action) pour que relancer l'exe fonctionne encore ;
        // quitter, l'éditeur et les messages de test restent réservés aux processus de même niveau.
        if (OpenMessage != 0 && WindowOps.IsProcessElevated() && !Win32.ChangeWindowMessageFilterEx(Handle, OpenMessage, Win32.MSGFLT_ALLOW, 0))
            Log.Warn($"Filtre de messages : {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == ExitMessage && ExitMessage != 0) { ExitRequested?.Invoke(); return; }
        if (m.Msg == EditorMessage && EditorMessage != 0) { EditorRequested?.Invoke(); return; }
        if (m.Msg == OpenMessage && OpenMessage != 0) { OpenRequested?.Invoke(); return; }
        if (m.Msg == CaptionTargetMessage && CaptionTargetMessage != 0) { CaptionTargetRequested?.Invoke(m.WParam); return; }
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

    /// <summary>Problème d'enregistrement par action (repli, déjà pris, réservé par Windows).</summary>
    public Dictionary<HotkeyAction, string> Problems { get; } = new();

    /// <summary>Raccourcis d'espaces de travail refusés (nom de l'espace → message).</summary>
    public Dictionary<string, string> SnapshotProblems { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raccourcis libérés le temps d'une capture dans la fenêtre principale.</summary>
    public bool Suspended { get; private set; }

    /// <summary>Libère tous les raccourcis (capture d'une combinaison : sinon elle déclencherait l'action).</summary>
    public void Suspend()
    {
        UnregisterAll(keepStatus: true);
        Suspended = true;
    }

    /// <summary>
    /// La combinaison est-elle libre auprès de Windows ? Essai réel de RegisterHotKey, aussitôt annulé.
    /// Une combinaison déjà tenue par SplitScreen est considérée libre (les doublons internes sont vérifiés par Core).
    /// </summary>
    public bool IsAvailable(Hotkey hk)
    {
        var text = hk.ToString();
        if (!Suspended && (Effective.ContainsValue(text) || _snapshots.Values.Any(s => Hotkey.Parse(s.Hotkey) == hk))) return true;
        const int probe = 1999;
        bool ok = Win32.RegisterHotKey(_hwnd, probe, (uint)hk.Modifiers | Win32.MOD_NOREPEAT, (uint)hk.VirtualKey);
        if (ok) Win32.UnregisterHotKey(_hwnd, probe);
        return ok;
    }

    /// <summary>Enregistre tous les raccourcis ; renvoie la liste des problèmes à signaler.</summary>
    public List<string> RegisterAll(AppConfig cfg)
    {
        UnregisterAll(keepStatus: false);
        Suspended = false;
        var problems = new List<string>();
        int id = 1;
        foreach (var (action, text) in cfg.Hotkeys.OrderBy(k => k.Key))
        {
            if (string.IsNullOrEmpty(text) || Hotkey.Parse(text) is not { } hk) continue;
            if (Hotkey.IsKnownWindowsShortcut(hk))
            {
                problems.Add(L.F("{0} : « {1} » est un raccourci de Windows.", HotkeyLabels.For(action), hk));
                Problems[action] = L.T("réservé par Windows");
            }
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
                    problems.Add(L.F("{0} : « {1} » déjà pris, remplacé par « {2} ».", HotkeyLabels.For(action), hk, fb));
                    Problems[action] = L.F("déjà pris : remplacé par {0}", fb);
                }
                else
                {
                    problems.Add(L.F("{0} : « {1} » déjà pris par une autre application (désactivé).", HotkeyLabels.For(action), hk));
                    Problems[action] = L.T("déjà pris par une autre application");
                }
            }
            id++;
        }
        int sid = SnapshotBase;
        foreach (var s in cfg.Snapshots)
        {
            if (string.IsNullOrEmpty(s.Hotkey) || Hotkey.Parse(s.Hotkey) is not { } hk) continue;
            if (TryRegister(sid, hk)) _snapshots[sid] = s;
            else
            {
                problems.Add(L.F("Instantané « {0} » : « {1} » déjà pris.", s.Name, hk));
                SnapshotProblems[s.Name] = L.T("déjà pris par une autre application");
            }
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

    private void UnregisterAll(bool keepStatus)
    {
        foreach (var id in _registered) Win32.UnregisterHotKey(_hwnd, id);
        _registered.Clear();
        _actions.Clear();
        if (keepStatus) return; // Suspend : l'état affiché reste celui d'avant la capture
        _snapshots.Clear();
        Effective.Clear();
        Problems.Clear();
        SnapshotProblems.Clear();
    }

    public void Dispose()
    {
        SetSwapKeys(false);
        UnregisterAll(keepStatus: false);
    }
}
