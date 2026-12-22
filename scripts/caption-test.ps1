<#
.SYNOPSIS
  Rémanences du bouton « Agrandir dans la zone » : resté seul, mal placé, pavé de couleur, survol, infobulle ou menu figés.
.DESCRIPTION
  Change réellement de fenêtre active, au clavier et à la souris : refuse de tourner ailleurs que dans le bac à sable de
  test-vm.ps1. Une sonde relève environ chaque milliseconde le bouton et la fenêtre active ; sont comptés :
    orphelin : bouton visible sans fenêtre active à qui l'attribuer ;
    décalé   : bouton visible à plus de 2 px de sa place sur la fenêtre active.
.PARAMETER Exe
  Sector.exe autonome.
#>
param($Exe)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Ce test ne tourne que dans le bac à sable : lancez scripts\test-vm.ps1.' }
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.Drawing; using System.Runtime.InteropServices; using System.Text; using System.Threading; using System.Windows.Forms;
public static class CT {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; public override string ToString() { return "[" + L + "," + T + " " + (R - L) + "x" + (B - T) + "]"; } }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; [FieldOffset(8)] public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] struct TBIEX { public int cbSize; public RECT rcTitleBar; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public int[] rgstate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public RECT[] rgrect; }
    [StructLayout(LayoutKind.Sequential)] struct ANIM { public int cb, on; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int s);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern IntPtr SendTitle(IntPtr h, int m, IntPtr w, ref TBIEX t);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")] static extern IntPtr SendSetting(IntPtr h, int m, IntPtr w, string l, uint f, uint ms, out IntPtr r);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiAnim(uint a, uint p, ref ANIM v, uint f);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiBool(uint a, uint p, out int v, uint f);
    [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);

    public static void Dpi() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
    public static RECT Win(IntPtr h) { RECT r; GetWindowRect(h, out r); return r; }
    public static RECT Vis(IntPtr h) { RECT r; if (DwmGetWindowAttribute(h, 9, out r, 16) != 0) GetWindowRect(h, out r); return r; }
    public static bool Shown(IntPtr h) { int c; return IsWindowVisible(h) && !IsIconic(h) && !(DwmGetWindowAttribute(h, 14, out c, 4) == 0 && c != 0); }
    public static string Name(IntPtr h) { var c = new StringBuilder(256); GetClassName(h, c, 256); var t = new StringBuilder(256); GetWindowText(h, t, 256); return c + " « " + t + " »"; }
    public static IntPtr At(int x, int y) { var p = new POINT(); p.X = x; p.Y = y; return WindowFromPoint(p); }
    public static string Animations() { var a = new ANIM(); a.cb = 8; SpiAnim(0x48, 8, ref a, 0); int c; SpiBool(0x1042, 0, out c, 0); return "fenêtres=" + a.on + " contenu=" + c; }
    public static void EnableAnimations() { var a = new ANIM(); a.cb = 8; a.on = 1; SpiAnim(0x49, 8, ref a, 2); }
    public static void Theme() { IntPtr r; SendSetting(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, "ImmersiveColorSet", 2, 1000, out r); }
    /// Bouton Réduire de Windows.
    public static RECT MinButton(IntPtr h) { var t = new TBIEX(); t.cbSize = Marshal.SizeOf(typeof(TBIEX)); t.rgstate = new int[6]; t.rgrect = new RECT[6]; SendTitle(h, 0x33F, IntPtr.Zero, ref t); return t.rgrect[2]; }

    static INPUT Key(ushort vk, bool up) { var i = new INPUT(); i.type = 1; i.ki.wVk = vk; i.ki.dwFlags = (up ? 2u : 0u) | (vk == 0x5B || (vk >= 0x25 && vk <= 0x28) ? 1u : 0u); return i; }
    public static void Chord(params ushort[] vks) {
        foreach (var v in vks) { SendInput(1, new[] { Key(v, false) }, Marshal.SizeOf(typeof(INPUT))); Thread.Sleep(15); }
        for (int k = vks.Length - 1; k >= 0; k--) { SendInput(1, new[] { Key(vks[k], true) }, Marshal.SizeOf(typeof(INPUT))); Thread.Sleep(15); }
    }
    public static void Move(int x, int y) { SetCursorPos(x, y); var a = new INPUT(); a.mi.dwFlags = 1; a.mi.dx = 1; SendInput(1, new[] { a }, Marshal.SizeOf(typeof(INPUT))); }
    public static void Mouse(uint flags) { var a = new INPUT(); a.mi.dwFlags = flags; SendInput(1, new[] { a }, Marshal.SizeOf(typeof(INPUT))); }
    public static void Click(int x, int y, bool right) { Move(x, y); Thread.Sleep(60); Mouse(right ? 8u : 2u); Thread.Sleep(40); Mouse(right ? 16u : 4u); }
    public static bool Activate(IntPtr h) { keybd_event(0, 0, 0, IntPtr.Zero); SetForegroundWindow(h); for (int i = 0; i < 50 && GetForegroundWindow() != h; i++) Thread.Sleep(10); return GetForegroundWindow() == h; }

    /// Fenêtre ordinaire dans son propre thread ; topmost : posée sans être activée.
    public static Form Open(string title, int x, int y, int w, int h, bool topmost, bool rtl) {
        Form f = null; var ready = new ManualResetEvent(false);
        var t = new Thread(delegate() {
            Dpi(); f = new Quiet(topmost); f.Text = title; f.StartPosition = FormStartPosition.Manual; f.AutoScaleMode = AutoScaleMode.None; f.SetBounds(x, y, w, h);
            if (rtl) { f.RightToLeft = RightToLeft.Yes; f.RightToLeftLayout = true; }
            f.Shown += delegate { ready.Set(); }; Application.Run(f); });
        t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start(); ready.WaitOne(5000); return f;
    }
    sealed class Quiet : Form { readonly bool q; public Quiet(bool q) { this.q = q; TopMost = q; } protected override bool ShowWithoutActivation { get { return q; } } }
    public static IntPtr Hwnd(Form f) { return (IntPtr)f.Invoke(new Func<IntPtr>(delegate { return f.Handle; })); }
    public static IntPtr Dialog(Form f) { return (IntPtr)f.Invoke(new Func<IntPtr>(delegate { var d = new Form(); d.Text = "Dialogue"; d.MaximizeBox = false; d.StartPosition = FormStartPosition.Manual; d.SetBounds(f.Left + 40, f.Top + 120, 260, 160); d.Show(f); return d.Handle; })); }
    public static void Close(Form f) { f.BeginInvoke(new Action(delegate { f.Close(); })); }

    /// Fenêtres de Sector ouvertes à côté du bouton : infobulle, menu.
    public static string Popups(int pid) {
        var l = new List<string>();
        EnumWindows(delegate(IntPtr h, IntPtr p) { int o; GetWindowThreadProcessId(h, out o); var n = Name(h); if (o == pid && Shown(h) && n.IndexOf("Sector") < 0 && Win(h).R > Win(h).L) l.Add(n + " " + Win(h)); return true; }, IntPtr.Zero);
        return string.Join(" | ", l.ToArray());
    }
    public static string Dump(int pid) { var l = new List<string>(); EnumWindows(delegate(IntPtr h, IntPtr p) { int o; GetWindowThreadProcessId(h, out o); if (o == pid || Known.Contains(h)) l.Add(Name(h) + " " + Win(h) + " visible=" + IsWindowVisible(h) + " montrée=" + Shown(h)); return true; }, IntPtr.Zero); return string.Join("\n", l.ToArray()); }
    public static Color[] Pixels(int x, int y, int w, int h) {
        using (var b = new Bitmap(w, h)) { using (var g = Graphics.FromImage(b)) g.CopyFromScreen(x, y, 0, 0, b.Size); var c = new Color[w * h]; for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) c[j * w + i] = b.GetPixel(i, j); return c; }
    }
    static int Diff(Color a, Color b) { return Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B))); }
    /// Écart maximal entre les bords gauche du bouton et la barre juste à côté, ligne par ligne (hors glyphe, centré).
    public static int Patch(RECT r) { int w = 12, h = r.B - r.T, max = 0; var p = Pixels(r.L - 6, r.T, w, h); for (int j = 1; j < h - 1; j++) max = Math.Max(max, Diff(p[j * w + 3], p[j * w + 8])); return max; }
    /// Contraste du glyphe : écart maximal au fond dans le bouton.
    public static int Ink(RECT r) { int w = r.R - r.L, h = r.B - r.T, max = 0; var p = Pixels(r.L, r.T, w, h); foreach (var c in p) max = Math.Max(max, Diff(c, p[w * (h / 2) + 3])); return max; }
    public static void Save(RECT r, int margin, string file) { using (var b = new Bitmap(r.R - r.L + 2 * margin, r.B - r.T + margin)) { using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.L - margin, r.T, 0, 0, b.Size); b.Save(file); } }
    /// Durée pendant laquelle l'image d'une zone change encore (animation de DWM).
    public static long Settle(RECT r, int ms) { var sw = Stopwatch.StartNew(); long last = 0; string prev = null; while (sw.ElapsedMilliseconds < ms) { var s = string.Join(",", Array.ConvertAll(Pixels(r.L, r.T, r.R - r.L, 4), delegate(Color c) { return c.ToArgb().ToString(); })); if (prev != null && s != prev) last = sw.ElapsedMilliseconds; prev = s; } return last; }

    // ── Sonde ──
    public static readonly HashSet<IntPtr> Known = new HashSet<IntPtr>();
    public static int Dx, Dy; // place du bouton par rapport au coin haut droit visible
    public static long Orphan, Shifted, Appear, LastBad; public static string Detail;
    static volatile bool _run; static Thread _probe;
    public static IntPtr Button() { var b = FindWindow(null, "Sector.CaptionButton"); return b != IntPtr.Zero && IsWindowVisible(b) ? b : IntPtr.Zero; }
    /// 0 : rien à redire ; 1 : orphelin ; 2 : décalé ; 3 : absent d'une fenêtre qui devrait l'avoir.
    public static int State(out string why) {
        why = ""; var f = GetForegroundWindow(); var b = Button(); bool ok = Known.Contains(f) && Shown(f);
        if (b == IntPtr.Zero) return ok ? 3 : 0;
        var r = Win(b);
        if (!ok) { why = "actif : " + Name(f) + ", bouton " + r; return 1; }
        var v = Vis(f); if (Math.Abs(v.R - r.R - Dx) <= 2 && Math.Abs(r.T - v.T - Dy) <= 2) return 0;
        why = "fenêtre " + v + ", bouton " + r; return 2;
    }
    delegate void EventProc(IntPtr k, uint e, IntPtr h, int o, int c, uint t, uint ms);
    static EventProc _focus; public static int Focused;
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint a, uint b, IntPtr m, EventProc p, uint pid, uint tid, uint f);
    /// Compte les prises de focus du bouton, qui ne doit jamais l'avoir.
    public static void WatchFocus() {
        var t = new Thread(delegate() { _focus = delegate(IntPtr k, uint e, IntPtr h, int o, int c, uint th, uint ms) { if (h != IntPtr.Zero && h == FindWindow(null, "Sector.CaptionButton")) Focused++; };
            SetWinEventHook(3, 3, IntPtr.Zero, _focus, 0, 0, 0); SetWinEventHook(0x8005, 0x8005, IntPtr.Zero, _focus, 0, 0, 0); Application.Run(); });
        t.IsBackground = true; t.Start();
    }
    public static bool InPlace() { string w; return Button() != IntPtr.Zero && State(out w) == 0; }
    public static void Start() {
        Orphan = Shifted = LastBad = 0; Appear = -1; Detail = ""; _run = true; timeBeginPeriod(1);
        _probe = new Thread(delegate() {
            Dpi(); var sw = Stopwatch.StartNew(); int prev = 0; long since = 0; RECT pv = new RECT(); long moved = 0;
            while (_run) {
                string why; int s = State(out why); long now = sw.ElapsedMilliseconds;
                var v = Vis(GetForegroundWindow()); if (v.ToString() != pv.ToString()) { pv = v; moved = now; Appear = -1; }
                if (s == 0 && Appear < 0 && Button() != IntPtr.Zero) Appear = now - moved;
                if (s != prev) { prev = s; since = now; }
                if (s == 1 || s == 2) { LastBad = now; long d = now - since + 1; if (s == 1 && d > Orphan) { Orphan = d; Detail = why; } if (s == 2 && d > Shifted) { Shifted = d; Detail = why; } }
                Thread.Sleep(1);
            } });
        _probe.Priority = ThreadPriority.AboveNormal; _probe.IsBackground = true; _probe.Start();
    }
    public static int Stop() { _run = false; _probe.Join(); string why; int s = State(out why); if (why != "") Detail = "à la fin : " + why; return s; }
}
'@
[CT]::Dpi(); [CT]::WatchFocus()
$script:fails = 0
function Test-Ok([bool]$ok, $what) { if ($ok) { "OK     $what" } else { "ÉCHEC  $what"; $script:fails++ } }
$end = @('en place', 'ORPHELIN', 'DÉCALÉ', 'ABSENT')
# Joue une action sous la sonde ; 50 ms au plus sans être à sa place, et état final juste. -limit : cas que Windows n'annonce pas.
function Test-Case($name, [scriptblock]$action, $ms = 900, $limit = 50) {
    [CT]::Start(); Start-Sleep -Milliseconds 50
    try { & $action | Out-Null } catch { "       ($name : $($_.Exception.Message))" }
    Start-Sleep -Milliseconds $ms; $s = [CT]::Stop()
    $ok = [CT]::Orphan -le $limit -and [CT]::Shifted -le 50 -and $s -eq 0
    Test-Ok $ok ("{0,-46} orphelin {1,5} ms, décalé {2,5} ms, revenu {3,5} ms après la fenêtre ; fin : {4}{5}" -f $name, [CT]::Orphan, [CT]::Shifted, [CT]::Appear, $end[$s], $(if ($ok) { '' } else { " ; $([CT]::Detail)" }))
}
# Active une fenêtre et attend son bouton. S'il manque, le compte puis bouge la fenêtre d'un pixel pour continuer.
$script:missing = 0
function Set-Active($h) {
    [void][CT]::ShowWindow($h, 8)
    if (-not [CT]::Activate($h)) { "       activation refusée : $([CT]::Name($h))" }
    foreach ($i in 1..35) { Start-Sleep -Milliseconds 20; if ($i -ge 5 -and [CT]::InPlace()) { break } }
    if ([CT]::Known.Contains($h) -and [CT]::Button() -eq [IntPtr]::Zero) {
        $script:missing++; $v = [CT]::Win($h)
        foreach ($d in 1, 0) { [void][CT]::SetWindowPos($h, [IntPtr]::Zero, $v.L + $d, $v.T, 0, 0, 0x15); Start-Sleep -Milliseconds 200 }
    }
}
function Set-Rect($h, $x, $y, $w, $height) { [void][CT]::SetWindowPos($h, [IntPtr]::Zero, $x, $y, $w, $height, 0x14) }
function Get-Center { $r = [CT]::Win([CT]::Button()); @([int](($r.L + $r.R) / 2), [int](($r.T + $r.B) / 2)) }
function Clear-Pointer { [CT]::Move(5, 700); Start-Sleep -Milliseconds 100 }
function Set-Light([int]$on) { foreach ($n in 'AppsUseLightTheme', 'SystemUsesLightTheme') { Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' $n $on -Type DWord }; [CT]::Theme() }

$work = Join-Path $env:TEMP 'caption'; New-Item -ItemType Directory -Force $work | Out-Null
'{ "version": 2, "gap": 0, "language": "fr", "defaultLayoutId": "grid2x2", "maximizeMode": "Button" }' | Set-Content -Encoding UTF8 "$work\config.json"
"Animations de Windows au départ : $([CT]::Animations())"; [CT]::EnableAnimations(); "Animations pendant le test : $([CT]::Animations())"
$app = Start-Process $Exe -ArgumentList '--config', "$work\config.json", '--log-dir', $work, '--verbose' -PassThru
Start-Sleep -Milliseconds 2000
if ($app.HasExited) { throw 'Sector ne démarre pas' }
$fa = [CT]::Open('Fenêtre A', 100, 100, 700, 400, $false, $false); $a = [CT]::Hwnd($fa)
$fb = [CT]::Open('Fenêtre B', 260, 220, 640, 380, $false, $false); $b = [CT]::Hwnd($fb)
[void][CT]::Known.Add($a); [void][CT]::Known.Add($b)
$v = [CT]::Vis($a); $m = [CT]::MinButton($a); [CT]::Dx = $v.R - $m.L; [CT]::Dy = 1 # place attendue : contre le bouton Réduire de Windows
Clear-Pointer; Set-Active $b; Start-Sleep -Milliseconds 800; Set-Active $a; $script:missing = 0 # le premier affichage est plus lent
if ([CT]::Button() -eq [IntPtr]::Zero) { Get-Content "$work\sector.log" -Encoding UTF8; [CT]::Dump($app.Id); throw "Bouton absent de la fenêtre A ; premier plan $([CT]::Name([CT]::GetForegroundWindow()))" }
$r = [CT]::Win([CT]::Button())
Test-Ok ([Math]::Abs($r.R - $m.L) -le 2) "position : bouton $r, Réduire $m"

'-- Fenêtre active'
Test-Case 'passer à la fenêtre B' { [CT]::Activate($b) }
Test-Case 'Alt+Tab' { [CT]::Chord(0x12, 0x09) }
Set-Active $a
Test-Case 'cliquer sur le bureau' { [CT]::Click(5, 600, $false) } -limit 150
Set-Active $a
Test-Case 'menu Démarrer' { [CT]::Chord([UInt16]0x5B) } 1500
[CT]::Chord([UInt16]0x1B); Start-Sleep -Milliseconds 500; Set-Active $a
Test-Case 'vue des tâches (Win+Tab)' { [CT]::Chord(0x5B, 0x09) } 1500
[CT]::Chord([UInt16]0x1B); Start-Sleep -Milliseconds 800; Set-Active $a
Test-Case 'boîte de dialogue de la fenêtre' { $script:d = [CT]::Dialog($fa); [CT]::Activate($d) }
[void][CT]::PostMessage($d, 0x10, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Milliseconds 300; Set-Active $a
Test-Case 'fenêtre de Sector' { Start-Process $Exe '--ui' -Wait } 1500
$main = (Get-Process -Id $app.Id).MainWindowHandle
"       premier plan : $([CT]::Name([CT]::GetForegroundWindow()))"
Test-Case 'fermer la fenêtre de Sector' { [CT]::PostMessage($main, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) }

'-- Disparition'
foreach ($seul in $false, $true) {
    $de = if ($seul) { 'seule' } else { 'devant B' }
    if ($seul) { [void][CT]::ShowWindow($b, 0) }
    Set-Active $a
    Test-Case "réduire, $de" { [CT]::PostMessage($a, 0x112, [IntPtr]0xF020, [IntPtr]::Zero) }
    Test-Case "restaurer, $de" { [CT]::PostMessage($a, 0x112, [IntPtr]0xF120, [IntPtr]::Zero); Start-Sleep -Milliseconds 100; [CT]::Activate($a) }
    Set-Active $a
    Test-Case "masquer, $de" { [CT]::ShowWindow($a, 0) }
    Set-Active $a
}
Test-Case 'Win+D' { [CT]::Chord(0x5B, 0x44) } 1500
Test-Case 'Win+D, retour' { [CT]::Chord(0x5B, 0x44) } 1500
[void][CT]::ShowWindow($b, 8); [void][CT]::ShowWindow($a, 9); Set-Active $a
Test-Case 'nouveau bureau virtuel' { [CT]::Chord(0x5B, 0x11, 0x44) } 2000
Test-Case 'bureau virtuel précédent' { [CT]::Chord(0x5B, 0x11, 0x25) } 2000
Set-Active $a
$fc = [CT]::Open('Fenêtre C', 200, 150, 600, 300, $false, $false); $c = [CT]::Hwnd($fc); [void][CT]::Known.Add($c); Set-Active $c
Test-Case 'fermer' { [CT]::Close($fc) }
$tw = Start-Process $Exe '--test-window', 'CT-ARRET' -PassThru; Start-Sleep -Milliseconds 2000
$t = [CT]::FindWindow([NullString]::Value, 'CT-ARRET'); [void][CT]::Known.Add($t); Set-Active $t
Test-Case 'arrêt brutal du processus' { $tw.Kill() }

'-- Géométrie'
Set-Active $a
Test-Case 'déplacée par son application' { Set-Rect $a 160 140 700 400 }
Test-Case 'déplacée en continu (40 pas)' { foreach ($i in 1..40) { Set-Rect $a (160 + 4 * $i) 140 700 400; Start-Sleep -Milliseconds 8 } }
Test-Case 'redimensionnée' { Set-Rect $a 160 140 620 360 }
Test-Case 'glissée à la souris' { $v = [CT]::Vis($a); [CT]::Move($v.L + 120, $v.T + 12); Start-Sleep -Milliseconds 60; [CT]::Mouse(2); foreach ($i in 1..20) { [CT]::Move($v.L + 120 + 6 * $i, $v.T + 12 + 3 * $i); Start-Sleep -Milliseconds 15 }; [CT]::Mouse(4) }
Clear-Pointer
$wa = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
$corner = New-Object CT+RECT; $corner.L = $wa.Right - 330; $corner.T = $wa.Top + 6; $corner.R = $wa.Right - 190; $corner.B = $wa.Top + 10
[void][CT]::PostMessage($a, 0x112, [IntPtr]0xF030, [IntPtr]::Zero); "       animation d'agrandissement visible pendant $([CT]::Settle($corner, 700)) ms"
[void][CT]::PostMessage($a, 0x112, [IntPtr]0xF120, [IntPtr]::Zero); Start-Sleep -Milliseconds 800
Test-Case 'Agrandir' { [CT]::PostMessage($a, 0x112, [IntPtr]0xF030, [IntPtr]::Zero) }
Test-Case 'Restaurer' { [CT]::PostMessage($a, 0x112, [IntPtr]0xF120, [IntPtr]::Zero) }
Test-Case 'Win+gauche' { [CT]::Chord(0x5B, 0x25) }
[CT]::Chord([UInt16]0x1B); Start-Sleep -Milliseconds 300; Set-Active $a; Set-Rect $a 260 200 620 360; Start-Sleep -Milliseconds 700
$before = [CT]::Vis($a)
function Invoke-Click { $p = Get-Center; $from = "$([CT]::Vis($a))"; [CT]::Click($p[0], $p[1], $false); $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt 1000 -and "$([CT]::Vis($a))" -eq $from) { Start-Sleep -Milliseconds 2 }; $script:click = $sw.ElapsedMilliseconds }
Test-Case 'clic sur le bouton : zone' { Invoke-Click }
# Indicatif : dans la VM, SetWindowPos attend parfois jusqu'à 460 ms, même sans Sector.
"       effet du clic en $script:click ms"
$zone = [CT]::Vis($a); Test-Ok ($zone.L -eq $wa.Left -and $zone.T -eq $wa.Top -and [CT]::GetForegroundWindow() -eq $a) "  agrandie dans sa zone $zone, toujours active"
Test-Case 'second clic : taille libre' { Invoke-Click }
"       effet du clic en $script:click ms"
Test-Ok ([CT]::Vis($a).ToString() -eq $before.ToString()) "  taille rendue $([CT]::Vis($a))"

'-- Survol, infobulle, menu, empilement'
Set-Active $a; $r = [CT]::Win([CT]::Button()); $p = Get-Center
[CT]::Move($p[0], $p[1]); Start-Sleep -Milliseconds 1200
Test-Ok ([CT]::Popups($app.Id) -ne '') "infobulle au survol [$([CT]::Popups($app.Id))]"
Test-Case 'changer de fenêtre, infobulle ouverte' { [CT]::Activate($b) }
Test-Ok ([CT]::Popups($app.Id) -eq '') "infobulle fermée avec le bouton [$([CT]::Popups($app.Id))]"
Clear-Pointer; Set-Active $a; [CT]::Move($p[0], $p[1]); Start-Sleep -Milliseconds 150; Set-Rect $a 200 260 620 360; Start-Sleep -Milliseconds 900
Test-Ok ([CT]::Patch([CT]::Win([CT]::Button())) -le 3) "survol effacé après un déplacement [écart $([CT]::Patch([CT]::Win([CT]::Button())))]"
Clear-Pointer; $p = Get-Center; [CT]::Move($p[0], $p[1]); Start-Sleep -Milliseconds 60; [CT]::Mouse(2); Start-Sleep -Milliseconds 60; Clear-Pointer; [CT]::Mouse(4); Start-Sleep -Milliseconds 500
Test-Ok ([CT]::Vis($a).L -ne $wa.Left -and [CT]::Patch([CT]::Win([CT]::Button())) -le 3) 'appui relâché dehors : rien ne se passe, aspect normal'
foreach ($how in 'clic ailleurs', 'Échap') {
    Set-Active $a; $p = Get-Center; [CT]::Click($p[0], $p[1], $true); Start-Sleep -Milliseconds 500
    $open = [CT]::Popups($app.Id)
    if ($how -eq 'Échap') { [CT]::Chord([UInt16]0x1B) } else { $v = [CT]::Vis($a); [CT]::Click($v.L + 100, $v.T + 200, $false) }
    Start-Sleep -Milliseconds 700; $left = [CT]::Popups($app.Id); Clear-Pointer; Start-Sleep -Milliseconds 300
    Test-Ok ($open -ne '' -and $left -notmatch 'Window\.20808') "menu : ouvert au clic droit, fermé par $how [$open → $left]"
    Test-Ok ([CT]::GetForegroundWindow() -eq $a -and [CT]::Button() -ne [IntPtr]::Zero) "  fenêtre A de nouveau active, avec son bouton [$([CT]::Name([CT]::GetForegroundWindow()))]"
    if ($left -match 'Window\.20808') { [CT]::Chord([UInt16]0x1B); Set-Active $b }
}
Set-Active $a; $p = Get-Center
$ft = [CT]::Open('Toujours visible', ($p[0] - 80), ($p[1] - 40), 200, 120, $true, $false); $top = [CT]::Hwnd($ft); Start-Sleep -Milliseconds 300
Set-Active $b; Set-Active $a
Test-Ok ([CT]::At($p[0], $p[1]) -ne [CT]::Button()) "couvert par une fenêtre toujours visible [$([CT]::Name([CT]::At($p[0], $p[1])))]"
[CT]::Close($ft)

'-- Couleur'
Set-Active $a; Clear-Pointer
$explorer = [IntPtr]::Zero; Start-Process explorer.exe 'C:\Windows'
foreach ($i in 1..40) { Start-Sleep -Milliseconds 250; $explorer = [CT]::FindWindow('CabinetWClass', [NullString]::Value); if ($explorer -ne [IntPtr]::Zero) { break } }
if ($explorer -ne [IntPtr]::Zero) { Start-Sleep -Milliseconds 1500; Set-Rect $explorer 120 90 800 480; [void][CT]::Known.Add($explorer) }
foreach ($w in @(@('Fenêtre A', $a), @('Explorateur', $explorer))) {
    if ($w[1] -eq [IntPtr]::Zero) { "       $($w[0]) introuvable : non vérifié"; continue }
    Set-Active $w[1]
    foreach ($light in 1, 0, 1) {
        Set-Light $light; Start-Sleep -Milliseconds 2000
        $name = "$($w[0]), thème $(('sombre', 'clair')[$light])"
        if ([CT]::Button() -eq [IntPtr]::Zero) { Test-Ok $false "$name : bouton absent, premier plan $([CT]::Name([CT]::GetForegroundWindow()))"; continue }
        $r = [CT]::Win([CT]::Button()); [CT]::Save($r, 60, "C:\out\caption-$($w[0] -replace '\W')-$light.png")
        Test-Ok ([CT]::Patch($r) -le 3 -and [CT]::Ink($r) -ge 90) "$name : écart avec la barre $([CT]::Patch($r)), contraste du glyphe $([CT]::Ink($r))"
    }
}

'-- Droite à gauche'
$fr = [CT]::Open('نافذة', 200, 160, 640, 360, $false, $true); $rtl = [CT]::Hwnd($fr); Set-Active $rtl
$m = [CT]::MinButton($rtl); $r = [CT]::Win([CT]::Button())
Test-Ok ([Math]::Abs($r.L - $m.R) -le 2) "boutons natifs à gauche : bouton $r, Réduire $m, fenêtre $([CT]::Vis($rtl))"
[CT]::Close($fr); Start-Sleep -Milliseconds 300

Test-Ok ([CT]::Focused -eq 0) "le bouton n'a jamais pris le focus ($([CT]::Focused) fois)"
Test-Ok ($script:missing -eq 0) "bouton revenu à chaque activation ($script:missing manque(s))"

'-- Coût'
# Windows compte par pas de 15,6 ms : sur 5 s, deux pas dus au hasard suffisaient à échouer.
Set-Active $a; $app.Refresh(); $cpu = $app.TotalProcessorTime; Start-Sleep -Seconds 20; $app.Refresh()
$idle = ($app.TotalProcessorTime - $cpu).TotalMilliseconds
Test-Ok ($idle -le 80) "processeur au repos, bouton affiché : $idle ms en 20 s"
$cpu = $app.TotalProcessorTime; foreach ($i in 1..300) { Set-Rect $a (100 + $i) 140 620 360; Start-Sleep -Milliseconds 8 }; $app.Refresh()
"       processeur pendant 300 déplacements : $(($app.TotalProcessorTime - $cpu).TotalMilliseconds) ms"
Start-Process $Exe '--exit' -Wait; Start-Sleep -Milliseconds 800; if (-not $app.HasExited) { $app.Kill() }
[CT]::Close($fa); [CT]::Close($fb)
Select-String "$work\sector.log" -Pattern ' ERR ' -SimpleMatch -Encoding UTF8 | ForEach-Object { Test-Ok $false $_.Line }
"$($script:fails) échec(s)"; exit [int]($script:fails -gt 0)
