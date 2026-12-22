<#
.SYNOPSIS
  Vérifie « agrandir dans la zone » sur de vraies applications (Explorateur, Calculatrice UWP, Notepad, Terminal,
  Brave/Chrome/Edge), en mode silencieux : aucune frappe ni mouvement de souris simulés.
.DESCRIPTION
  Pour chaque mode demandé, lance Sector (config temporaire 2×2, marge 0), ouvre chaque application, place sa
  fenêtre dans la zone 1 et vérifie :
  - mode Native : Agrandir → la partie visible couvre exactement la zone 1 ; Chromium : 2e Agrandir et F11 restent
    dans la zone ;
  - mode Button : le bouton « Agrandir dans la zone » est aligné (±2 px) sur le bouton Réduire natif ; clic → zone 1,
    clic → taille libre ; Agrandir natif → écran entier ; clic depuis l'écran entier → zone 1 ; Agrandir puis
    Restaurer → retour dans la zone.
  Agrandir/Restaurer passent par WM_SYSCOMMAND, le clic sur le bouton par des messages postés, et le bouton est
  imposé à la fenêtre de test (message « Sector.CaptionTarget ») : la fenêtre active de l'utilisateur ne change
  pas. Les applications lancées peuvent toutefois se mettre d'elles-mêmes au premier plan à leur ouverture.
  Seules les fenêtres créées par le script sont manipulées ; les navigateurs utilisent un profil temporaire.
.PARAMETER Screen
  Écran des fenêtres de test : -1 = écran principal, sinon index (0, 1…) dans l'ordre d'énumération de Windows.
.EXAMPLE
  .\scripts\app-test.ps1 -Mode Button -Apps notepad.exe -Browsers brave
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\src\Sector.App\bin\Release\net10.0-windows\Sector.exe'),
    [string[]]$Apps = @('explorer.exe', 'calc.exe', 'notepad.exe', 'wt.exe'),
    # Navigateurs Chromium testés avec un profil temporaire (la session de l'utilisateur n'est pas touchée)
    [string[]]$Browsers = @('brave', 'chrome', 'msedge'),
    [ValidateSet('All', 'Native', 'Button')][string]$Mode = 'All',
    [int]$Screen = -1
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class AT {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; public override string ToString() { return "[" + L + "," + T + " " + (R - L) + "x" + (B - T) + "]"; } }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] public struct TBIEX { public int cbSize; public RECT rcTitleBar; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public int[] rgstate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public RECT[] rgrect; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    delegate bool MonProc(IntPtr m, IntPtr dc, ref RECT r, IntPtr d);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonProc p, IntPtr d);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int s);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint f);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, ref TBIEX l, uint flags, uint timeout, out IntPtr res);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static int Pid(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return (int)p; }
    public static List<IntPtr> AppWindows() {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { int c; if (IsWindowVisible(h) && GetWindow(h, 4) == IntPtr.Zero && !(DwmGetWindowAttribute(h, 14, out c, 4) == 0 && c != 0)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static string Cls(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }
    public static string Title(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
    public static RECT Vis(IntPtr h) { RECT r; if (DwmGetWindowAttribute(h, 9, out r, 16) != 0) GetWindowRect(h, out r); return r; }
    public static RECT Win(IntPtr h) { RECT r; GetWindowRect(h, out r); return r; }
    public static bool HasCaption(IntPtr h) { return ((long)GetWindowLongPtr(h, -16) & 0x00C00000) == 0x00C00000; }
    public static RECT WorkArea(int index) {
        var mons = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref RECT r, IntPtr d) => { mons.Add(m); return true; }, IntPtr.Zero);
        IntPtr mon = index >= 0 && index < mons.Count ? mons[index] : MonitorFromPoint(new POINT(), 1);
        var mi = new MONITORINFO(); mi.cbSize = Marshal.SizeOf(mi); GetMonitorInfo(mon, ref mi); return mi.rcWork;
    }
    /// Bouton Réduire selon WM_GETTITLEBARINFOEX (fenêtres classiques) ; largeur nulle si inconnu.
    public static RECT TitleBarMin(IntPtr h) {
        var t = new TBIEX { cbSize = Marshal.SizeOf(typeof(TBIEX)), rgstate = new int[6], rgrect = new RECT[6] };
        IntPtr res;
        if (SendMessageTimeout(h, 0x033F, IntPtr.Zero, ref t, 2, 500, out res) == IntPtr.Zero || (t.rgstate[2] & 0x8000) != 0) return new RECT();
        return t.rgrect[2];
    }
}
'@
[void][AT]::SetProcessDpiAwarenessContext([IntPtr]-4)
[void][AT]::SetThreadDpiAwarenessContext([IntPtr]-4)

# Fenêtre appartenant à l'application lancée (une autre application peut ouvrir une fenêtre pendant le test).
$owners = @{ 'explorer.exe' = 'explorer'; 'calc.exe' = 'ApplicationFrameHost|CalculatorApp'; 'wt.exe' = 'WindowsTerminal|OpenConsole' }
function Test-Owner($hwnd, $name) {
    $proc = (Get-Process -Id ([AT]::Pid($hwnd)) -ErrorAction SilentlyContinue).ProcessName
    $want = $owners[$name]; if (-not $want) { $want = [regex]::Escape([IO.Path]::GetFileNameWithoutExtension($name)) }
    return $proc -match "^($want)$"
}
function Test-Near($a, $b, $tol = 2) { [Math]::Abs($a.L - $b.L) -le $tol -and [Math]::Abs($a.T - $b.T) -le $tol -and [Math]::Abs($a.R - $b.R) -le $tol -and [Math]::Abs($a.B - $b.B) -le $tol }
function Wait-Condition([scriptblock]$Cond, [int]$TimeoutMs = 2000) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $TimeoutMs) { if (& $Cond) { return $sw.ElapsedMilliseconds }; Start-Sleep -Milliseconds 10 }
    return -1
}

$WM_SYSCOMMAND = 0x0112; $SC_MAXIMIZE = 0xF030; $SC_RESTORE = 0xF120
$captionMsg = [AT]::RegisterWindowMessage('Sector.CaptionTarget')
function Set-CaptionTarget([IntPtr]$hwnd) {
    $mw = [AT]::FindWindow([NullString]::Value, 'Sector.MessageWindow')
    [void][AT]::PostMessage($mw, $captionMsg, $hwnd, [IntPtr]::Zero)
}
function Get-CaptionButton {
    $b = [AT]::FindWindow([NullString]::Value, 'Sector.CaptionButton')
    if ($b -ne [IntPtr]::Zero -and [AT]::IsWindowVisible($b)) { return $b }
    return [IntPtr]::Zero
}
function Invoke-CaptionClick {
    [void](Wait-Condition { (Get-CaptionButton) -ne [IntPtr]::Zero } 1500) # caché tant que la fenêtre bouge
    $b = Get-CaptionButton
    if ($b -eq [IntPtr]::Zero) { return $false }
    $r = [AT]::Win($b)
    $lp = [IntPtr]((([int](($r.B - $r.T) / 2)) -shl 16) -bor [int](($r.R - $r.L) / 2))
    [void][AT]::PostMessage($b, 0x0201, [IntPtr]1, $lp) # WM_LBUTTONDOWN
    Start-Sleep -Milliseconds 40
    [void][AT]::PostMessage($b, 0x0202, [IntPtr]::Zero, $lp) # WM_LBUTTONUP
    return $true
}
# Bouton Réduire natif (référence d'alignement) : WM_GETTITLEBARINFOEX, sinon UI Automation (Chromium, WinUI).
function Get-NativeMinButton([IntPtr]$hwnd) {
    if (-not ([AT]::Cls($hwnd)).StartsWith('Chrome_WidgetWin')) {
        $t = [AT]::TitleBarMin($hwnd)
        if (($t.R - $t.L) -gt 10 -and ($t.B - $t.T) -gt 10) { return $t }
    }
    try {
        $el = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
        $btnCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
        foreach ($btn in $el.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond)) {
            if ("$($btn.Current.Name) $($btn.Current.AutomationId)" -match '^(Réduire|Minimize|Minimiser)|Minimize') {
                $br = $btn.Current.BoundingRectangle
                $r = New-Object AT+RECT
                $r.L = [int]$br.X; $r.T = [int]$br.Y; $r.R = [int]($br.X + $br.Width); $r.B = [int]($br.Y + $br.Height)
                return $r
            }
        }
    } catch { }
    return $null
}

$Exe = (Resolve-Path $Exe).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ('sector-apps-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $work | Out-Null

$wa = [AT]::WorkArea($Screen)
$z0 = New-Object AT+RECT
$z0.L = $wa.L; $z0.T = $wa.T
$z0.R = $wa.L + [int][Math]::Round(($wa.R - $wa.L) * 0.5, [MidpointRounding]::AwayFromZero)
$z0.B = $wa.T + [int][Math]::Round(($wa.B - $wa.T) * 0.5, [MidpointRounding]::AwayFromZero)
$rows = @()
$targets = @($Apps | ForEach-Object { @{ Name = $_; Path = $_; Args = $null } })
foreach ($b in $Browsers) {
    $path = (Get-Process $b -ErrorAction SilentlyContinue | Select-Object -First 1).Path
    if (-not $path) { $path = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\$b.exe" -ErrorAction SilentlyContinue).'(default)' }
    if (-not $path) { $rows += [pscustomobject]@{ Application = "$b.exe"; Mode = '—'; OK = '—'; Détail = 'non installé' }; continue }
    $browserArgs = @('--no-first-run', '--no-default-browser-check', '--new-window', 'about:blank')
    # Edge ouvre une boîte d'accueil modale sur un profil neuf (fenêtre désactivée, donc ignorée) : InPrivate l'évite.
    if ($b -eq 'msedge') { $browserArgs = @('--inprivate') + $browserArgs }
    $targets += @{ Name = "$b.exe"; Path = $path; Browser = $b; Args = $browserArgs }
}
$modes = if ($Mode -eq 'All') { @('Native', 'Button') } else { @($Mode) }

function Open-TestWindow($tgt, $runDir) {
    $a = $tgt.Name
    if (-not $tgt.Args -and -not (Get-Command $tgt.Path -ErrorAction SilentlyContinue)) { return @{ Error = 'non installée' } }
    $before = [AT]::AppWindows()
    $pidsBefore = @(Get-Process ([IO.Path]::GetFileNameWithoutExtension($a)) -ErrorAction SilentlyContinue | ForEach-Object Id)
    if ($tgt.Args) {
        $prof = Join-Path $runDir "profil-$($tgt.Browser)"
        Start-Process $tgt.Path -ArgumentList (@("--user-data-dir=`"$prof`"") + $tgt.Args) | Out-Null
    } else { Start-Process $tgt.Path | Out-Null }
    $found = [IntPtr]::Zero
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 8000 -and $found -eq [IntPtr]::Zero) {
        Start-Sleep -Milliseconds 200
        $new = [AT]::AppWindows() | Where-Object { $before -notcontains $_ -and [AT]::Title($_) -ne '' -and (Test-Owner $_ $a) }
        if ($new) { $found = @($new)[0] }
    }
    $pids = @()
    if ($tgt.Args) { $pids = @(Get-Process ([IO.Path]::GetFileNameWithoutExtension($a)) -ErrorAction SilentlyContinue | Where-Object { $pidsBefore -notcontains $_.Id } | ForEach-Object Id) }
    if ($found -eq [IntPtr]::Zero) { return @{ Error = 'fenêtre introuvable'; Pids = $pids } }
    Start-Sleep -Milliseconds 1200 # laisser l'application finir son placement initial
    return @{ Hwnd = $found; Pids = $pids }
}

function Set-FloatingInZone1([IntPtr]$hwnd) {
    [void][AT]::ShowWindow($hwnd, 9)
    [void][AT]::SetWindowPos($hwnd, [IntPtr]::Zero, $wa.L + 80, $wa.T + 80, 900, 500, 0x14) # NOZORDER | NOACTIVATE
    Start-Sleep -Milliseconds 400
    return [AT]::Vis($hwnd)
}

function Test-NativeMode([IntPtr]$hwnd, $isBrowser) {
    [void](Set-FloatingInZone1 $hwnd)
    [void][AT]::PostMessage($hwnd, $WM_SYSCOMMAND, [IntPtr]$SC_MAXIMIZE, [IntPtr]::Zero)
    $ms = Wait-Condition { Test-Near ([AT]::Vis($hwnd)) $z0 }
    Start-Sleep -Milliseconds 500
    $stable = Test-Near ([AT]::Vis($hwnd)) $z0
    $kind = if ([AT]::IsZoomed($hwnd)) { 'agrandie' } else { 'pseudo-agrandie' }
    $detail = "$kind, visible $([AT]::Vis($hwnd)) attendu $z0 en $ms ms, stable=$stable"
    $ok = $ms -ge 0 -and $stable
    if ($kind -eq 'pseudo-agrandie') {
        # Agrandir à nouveau : la fenêtre doit rester dans sa zone.
        [void][AT]::ShowWindow($hwnd, 3); Start-Sleep -Milliseconds 600
        $ok = $ok -and (Test-Near ([AT]::Vis($hwnd)) $z0)
        $detail += " ; 2e Agrandir → $([AT]::Vis($hwnd))"
        if ($isBrowser) {
            # F11 posté (sans clavier réel) : le plein écran doit rester dans la zone.
            [void][AT]::PostMessage($hwnd, 0x0100, [IntPtr]0x7A, [IntPtr]0x00570001)
            [void][AT]::PostMessage($hwnd, 0x0101, [IntPtr]0x7A, [IntPtr]0xC0570001L)
            $entered = (Wait-Condition { -not [AT]::HasCaption($hwnd) } 2500) -ge 0
            if ($entered) {
                Start-Sleep -Milliseconds 800
                $fs = [AT]::Vis($hwnd)
                $ok = $ok -and (Test-Near $fs $z0)
                $detail += " ; F11 → $fs"
                [void][AT]::PostMessage($hwnd, 0x0100, [IntPtr]0x7A, [IntPtr]0x00570001)
                [void][AT]::PostMessage($hwnd, 0x0101, [IntPtr]0x7A, [IntPtr]0xC0570001L)
                Start-Sleep -Milliseconds 800
            } else { $detail += ' ; F11 posté non pris en compte (non vérifié)' }
        }
    }
    return @{ OK = $ok; Detail = $detail }
}

function Test-ButtonMode([IntPtr]$hwnd) {
    $full = $wa
    $normal = Set-FloatingInZone1 $hwnd
    $steps = @()
    Set-CaptionTarget $hwnd
    $appear = Wait-Condition { (Get-CaptionButton) -ne [IntPtr]::Zero } 1500
    if ($appear -lt 0) { Set-CaptionTarget ([IntPtr]::Zero); return @{ OK = $false; Detail = 'bouton absent' } }
    Start-Sleep -Milliseconds 150
    $btn = [AT]::Win((Get-CaptionButton))
    $min = Get-NativeMinButton $hwnd
    $align = $null
    if ($min) {
        $dx = $btn.R - $min.L; $dy = $btn.T - [Math]::Max($min.T, ([AT]::Vis($hwnd)).T)
        $align = [Math]::Abs($dx) -le 2 -and [Math]::Abs($dy) -le 2
        $steps += "bouton $btn en $appear ms, Réduire $min (écart x=$dx y=$dy)"
    } else { $steps += "bouton $btn en $appear ms, Réduire natif introuvable (alignement non mesuré)" }

    [void](Invoke-CaptionClick)
    $zone = (Wait-Condition { (Test-Near ([AT]::Vis($hwnd)) $z0) -and -not [AT]::IsZoomed($hwnd) }) -ge 0
    $steps += "clic → $([AT]::Vis($hwnd)) zone=$zone"
    Start-Sleep -Milliseconds 300
    [void](Invoke-CaptionClick)
    $back = (Wait-Condition { Test-Near ([AT]::Vis($hwnd)) $normal 3 }) -ge 0
    $steps += "clic → $([AT]::Vis($hwnd)) libre=$back"
    Start-Sleep -Milliseconds 300
    [void][AT]::PostMessage($hwnd, $WM_SYSCOMMAND, [IntPtr]$SC_MAXIMIZE, [IntPtr]::Zero)
    $isFull = (Wait-Condition { [AT]::IsZoomed($hwnd) -and (Test-Near ([AT]::Vis($hwnd)) $full) }) -ge 0
    Start-Sleep -Milliseconds 400
    $isFull = $isFull -and (Test-Near ([AT]::Vis($hwnd)) $full)
    $steps += "Agrandir → $([AT]::Vis($hwnd)) écran entier=$isFull"
    [void](Invoke-CaptionClick)
    $fromFull = (Wait-Condition { (Test-Near ([AT]::Vis($hwnd)) $z0) -and -not [AT]::IsZoomed($hwnd) }) -ge 0
    $steps += "clic → $([AT]::Vis($hwnd)) zone=$fromFull"
    Start-Sleep -Milliseconds 300
    [void][AT]::PostMessage($hwnd, $WM_SYSCOMMAND, [IntPtr]$SC_MAXIMIZE, [IntPtr]::Zero)
    [void](Wait-Condition { [AT]::IsZoomed($hwnd) })
    Start-Sleep -Milliseconds 400
    [void][AT]::PostMessage($hwnd, $WM_SYSCOMMAND, [IntPtr]$SC_RESTORE, [IntPtr]::Zero)
    $restored = (Wait-Condition { -not [AT]::IsZoomed($hwnd) -and (Test-Near ([AT]::Vis($hwnd)) $z0) }) -ge 0
    $steps += "Agrandir puis Restaurer → $([AT]::Vis($hwnd)) zone=$restored"
    Set-CaptionTarget ([IntPtr]::Zero)
    $ok = $zone -and $back -and $isFull -and $fromFull -and $restored -and ($align -ne $false)
    return @{ OK = $ok; Detail = ($steps -join ' ; ') }
}

foreach ($m in $modes) {
    $runDir = Join-Path $work $m
    New-Item -ItemType Directory -Force $runDir | Out-Null
    $cfg = Join-Path $runDir 'config.json'
    "{ `"version`": 2, `"gap`": 0, `"defaultLayoutId`": `"grid2x2`", `"maximizeMode`": `"$m`" }" | Set-Content -Encoding UTF8 $cfg
    $app = Start-Process $Exe -ArgumentList @('--config', "`"$cfg`"", '--log-dir', "`"$runDir`"", '--verbose') -PassThru
    Start-Sleep -Milliseconds 1500
    if ($app.HasExited) { throw "Sector ne démarre pas (instance déjà lancée ?)" }
    $browserPids = @()
    try {
        foreach ($tgt in $targets) {
            $o = Open-TestWindow $tgt $runDir
            if ($o.Pids) { $browserPids += $o.Pids }
            if ($o.Error) { $rows += [pscustomobject]@{ Application = $tgt.Name; Mode = $m; OK = $(if ($o.Error -eq 'non installée') { '—' } else { $false }); Détail = $o.Error }; continue }
            $hwnd = $o.Hwnd
            $cls = [AT]::Cls($hwnd)
            $r = if ($m -eq 'Native') { Test-NativeMode $hwnd ([bool]$tgt.Args) } else { Test-ButtonMode $hwnd }
            $rows += [pscustomobject]@{ Application = "$($tgt.Name) ($cls)"; Mode = $m; OK = $r.OK; Détail = $r.Detail }
            [void][AT]::PostMessage($hwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) # WM_CLOSE
            Start-Sleep -Milliseconds 600
        }
    }
    finally {
        $browserPids | ForEach-Object { Stop-Process -Id $_ -Force -ErrorAction SilentlyContinue }
        & $Exe --exit | Out-Null
        Start-Sleep -Milliseconds 800
        if (-not $app.HasExited) { $app.Kill() }
    }
}
$rows | Format-Table -AutoSize -Wrap | Out-String -Width 260 | Write-Host
Write-Host "Journaux : $work"
if ($rows | Where-Object { $_.OK -eq $false }) { exit 1 }
