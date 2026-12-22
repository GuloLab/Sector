using Microsoft.Win32;
using SplitScreen.Engine;

namespace SplitScreen.App.Native;

/// <summary>
/// Fenêtre cachée de premier niveau (et non « message-only ») : elle reçoit les raccourcis et les diffusions
/// système (WM_DISPLAYCHANGE, WM_SETTINGCHANGE).
/// </summary>
internal sealed class MessageWindow : NativeWindow, IDisposable
{
    public event Action<int>? Hotkey;
    public event Action? DisplayChanged;
    public event Action? BackgroundChanged;
    /// <summary>Thème, alimentation, réveil, heure réglée, session verrouillée ou déverrouillée.</summary>
    public event Action? ConditionsChanged;
    public bool SessionLocked { get; private set; }
    public event Action? ExitRequested;
    public event Action? EditorRequested;
    public event Action? OpenRequested;
    /// <summary>Test silencieux : fenêtre imposée au bouton de légende (wParam = handle, 0 = premier plan).</summary>
    public event Action<nint>? CaptionTargetRequested;

    // IDesktopWallpaper (Paramètres de Windows, autres logiciels) n'envoie aucun message : le Registre, lui, change.
    private const int BackgroundMessage = 0x8001; // WM_APP + 1
    private readonly RegistryKey? _desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
    private readonly AutoResetEvent _desktopChanged = new(false);
    private readonly RegisteredWaitHandle _desktopWait;
    /// <summary>Juste après le changement, Windows peut encore répondre l'ancienne image.</summary>
    private readonly System.Windows.Forms.Timer _background = new() { Interval = 500 };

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
        _background.Tick += (_, _) => { _background.Stop(); BackgroundChanged?.Invoke(); };
        nint window = Handle;
        WatchDesktop();
        _desktopWait = ThreadPool.RegisterWaitForSingleObject(_desktopChanged, (_, _) => { WatchDesktop(); Win32.PostMessage(window, BackgroundMessage, 0, 0); }, null, -1, executeOnlyOnce: false);
        if (!Win32.WTSRegisterSessionNotification(Handle, 0 /* cette session */)) Log.Warn("Verrouillage de la session non suivi.");
        // Lancé en administrateur : Windows (UIPI) bloque les messages des processus normaux. Seul « ouvrir la
        // fenêtre » est autorisé (aucune donnée, aucune action) pour que relancer l'exe fonctionne encore ;
        // quitter, l'éditeur et les messages de test restent réservés aux processus de même niveau.
        if (OpenMessage != 0 && WindowOps.IsProcessElevated() && !Win32.ChangeWindowMessageFilterEx(Handle, OpenMessage, Win32.MSGFLT_ALLOW, 0))
            Log.Warn($"Filtre de messages : {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
    }

    private void WatchDesktop()
    {
        const int lastSet = 4, threadAgnostic = 0x10000000;
        if (_desktop is null || Win32.RegNotifyChangeKeyValue(_desktop.Handle, false, lastSet | threadAgnostic, _desktopChanged.SafeWaitHandle, true) != 0)
            Log.Warn("Changements de fond d'écran faits ailleurs : non suivis.");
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
            case Win32.WM_SETTINGCHANGE when (int)m.WParam == Win32.SPI_SETDESKWALLPAPER:
            case BackgroundMessage:
                _background.Stop();
                _background.Start();
                break;
            case Win32.WM_SETTINGCHANGE when m.LParam != 0 && System.Runtime.InteropServices.Marshal.PtrToStringUni(m.LParam) == "ImmersiveColorSet":
            case Win32.WM_TIMECHANGE:
            case Win32.WM_POWERBROADCAST when (int)m.WParam is 0xA /* secteur ou batterie */ or 0x12 /* réveil */:
                ConditionsChanged?.Invoke();
                break;
            case Win32.WM_WTSSESSION_CHANGE when (int)m.WParam is 7 or 8: // verrouillée, déverrouillée
                SessionLocked = (int)m.WParam == 7;
                ConditionsChanged?.Invoke();
                break;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        using (var done = new ManualResetEvent(false)) if (_desktopWait.Unregister(done)) done.WaitOne(1000);
        _desktop?.Dispose();
        _desktopChanged.Dispose();
        _background.Dispose();
        Win32.WTSUnRegisterSessionNotification(Handle);
        DestroyHandle();
    }
}
