<#
.SYNOPSIS
  Vérifie « agrandir dans la zone » sur de vraies applications (Explorateur, Calculatrice UWP, Notepad, Terminal…).
.DESCRIPTION
  Lance SplitScreen (config temporaire 2×2, marge 0), ouvre chaque application, place sa fenêtre en zone 1,
  l'agrandit, vérifie que la partie visible couvre exactement la zone 1, puis ferme la fenêtre ouverte.
  Seules les fenêtres créées par le script sont manipulées.
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\src\SplitScreen.App\bin\Release\net10.0-windows\SplitScreen.exe'),
    [string[]]$Apps = @('explorer.exe', 'calc.exe', 'notepad.exe', 'wt.exe'),
    # Navigateurs Chromium testés avec un profil temporaire (la session de l'utilisateur n'est pas touchée)
    [string[]]$Browsers = @('brave', 'chrome', 'msedge')
)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class AT {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; public override string ToString() { return "[" + L + "," + T + " " + (R - L) + "x" + (B - T) + "]"; } }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int s);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint f);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static int Pid(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return (int)p; }
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public static void Key(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero); }
    public static List<IntPtr> AppWindows() {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { int c; if (IsWindowVisible(h) && GetWindow(h, 4) == IntPtr.Zero && !(DwmGetWindowAttribute(h, 14, out c, 4) == 0 && c != 0)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static string Cls(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }
    public static string Title(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
    public static RECT Vis(IntPtr h) { RECT r; if (DwmGetWindowAttribute(h, 9, out r, 16) != 0) GetWindowRect(h, out r); return r; }
    public static MONITORINFO Primary() { var mi = new MONITORINFO(); mi.cbSize = Marshal.SizeOf(mi); GetMonitorInfo(MonitorFromPoint(new POINT(), 1), ref mi); return mi; }
}
'@
[void][AT]::SetThreadDpiAwarenessContext([IntPtr]-4)
# Fenêtre appartenant à l'application lancée (une autre application peut ouvrir une fenêtre pendant le test).
$owners = @{ 'explorer.exe' = 'explorer'; 'calc.exe' = 'ApplicationFrameHost|CalculatorApp'; 'wt.exe' = 'WindowsTerminal|OpenConsole' }
function Test-Owner($h, $name) {
    $proc = (Get-Process -Id ([AT]::Pid($h)) -ErrorAction SilentlyContinue).ProcessName
    $want = $owners[$name]; if (-not $want) { $want = [regex]::Escape([IO.Path]::GetFileNameWithoutExtension($name)) }
    return $proc -match "^($want)$"
}
function Near($a, $b, $tol = 2) { [Math]::Abs($a.L - $b.L) -le $tol -and [Math]::Abs($a.T - $b.T) -le $tol -and [Math]::Abs($a.R - $b.R) -le $tol -and [Math]::Abs($a.B - $b.B) -le $tol }

$Exe = (Resolve-Path $Exe).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ('splitscreen-apps-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $work | Out-Null
$cfg = Join-Path $work 'config.json'
'{ "version": 1, "gap": 0, "defaultLayoutId": "grid2x2" }' | Set-Content -Encoding UTF8 $cfg
$app = Start-Process $Exe -ArgumentList @('--config', "`"$cfg`"", '--log-dir', "`"$work`"", '--verbose') -PassThru
Start-Sleep -Milliseconds 1500
if ($app.HasExited) { throw "SplitScreen ne démarre pas (instance déjà lancée ?)" }

$wa = ([AT]::Primary()).rcWork
$z0 = New-Object AT+RECT
$z0.L = $wa.L; $z0.T = $wa.T
$z0.R = $wa.L + [int][Math]::Round(($wa.R - $wa.L) * 0.5, [MidpointRounding]::AwayFromZero)
$z0.B = $wa.T + [int][Math]::Round(($wa.B - $wa.T) * 0.5, [MidpointRounding]::AwayFromZero)
$rows = @()
$targets = @($Apps | ForEach-Object { @{ Name = $_; Path = $_; Args = $null } })
$profiles = @()
foreach ($b in $Browsers) {
    $path = (Get-Process $b -ErrorAction SilentlyContinue | Select-Object -First 1).Path
    if (-not $path) { $path = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\$b.exe" -ErrorAction SilentlyContinue).'(default)' }
    if (-not $path) { $rows += [pscustomobject]@{ Application = "$b.exe"; OK = '—'; Détail = 'non installé' }; continue }
    $prof = Join-Path $work "profil-$b"; $profiles += $prof
    $targets += @{ Name = "$b.exe"; Path = $path; Args = @("--user-data-dir=`"$prof`"", '--no-first-run', '--no-default-browser-check', '--new-window', 'about:blank') }
}
$browserPids = @()
try {
    foreach ($tgt in $targets) {
        $a = $tgt.Name
        if (-not $tgt.Args -and -not (Get-Command $tgt.Path -ErrorAction SilentlyContinue)) { $rows += [pscustomobject]@{ Application = $a; OK = '—'; Détail = 'non installée' }; continue }
        $before = [AT]::AppWindows()
        $pidsBefore = @(Get-Process ([IO.Path]::GetFileNameWithoutExtension($a)) -ErrorAction SilentlyContinue | ForEach-Object Id)
        if ($tgt.Args) { Start-Process $tgt.Path -ArgumentList $tgt.Args | Out-Null } else { Start-Process $tgt.Path | Out-Null }
        $h = [IntPtr]::Zero
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($sw.ElapsedMilliseconds -lt 8000 -and $h -eq [IntPtr]::Zero) {
            Start-Sleep -Milliseconds 200
            $new = [AT]::AppWindows() | Where-Object { $before -notcontains $_ -and [AT]::Title($_) -ne '' -and (Test-Owner $_ $a) }
            if ($new) { $h = @($new)[0] }
        }
        if ($h -eq [IntPtr]::Zero) { $rows += [pscustomobject]@{ Application = $a; OK = $false; Détail = 'fenêtre introuvable' }; continue }
        if ($tgt.Args) { $browserPids += @(Get-Process ([IO.Path]::GetFileNameWithoutExtension($a)) -ErrorAction SilentlyContinue | Where-Object { $pidsBefore -notcontains $_.Id } | ForEach-Object Id) }
        Start-Sleep -Milliseconds 1200 # laisser l'application finir son placement initial
        $cls = [AT]::Cls($h)
        [void][AT]::ShowWindow($h, 9)
        [void][AT]::SetWindowPos($h, [IntPtr]::Zero, $wa.L + 80, $wa.T + 80, 900, 500, 0x14)
        Start-Sleep -Milliseconds 400
        $normal = [AT]::Vis($h)
        [void][AT]::ShowWindow($h, 3)
        $sw.Restart(); $ok = $false
        while ($sw.ElapsedMilliseconds -lt 2000) { if (Near ([AT]::Vis($h)) $z0) { $ok = $true; break }; Start-Sleep -Milliseconds 5 }
        $ms = $sw.ElapsedMilliseconds
        Start-Sleep -Milliseconds 500
        $stable = Near ([AT]::Vis($h)) $z0
        $mode = if ([AT]::IsZoomed($h)) { 'agrandie' } else { 'pseudo-agrandie' }
        $detail = "$mode, visible $([AT]::Vis($h)) attendu $z0 en $ms ms, stable=$stable"
        $back = $true
        if ($mode -eq 'pseudo-agrandie') {
            # Agrandir à nouveau : la fenêtre doit rester dans sa zone.
            [void][AT]::ShowWindow($h, 3); Start-Sleep -Milliseconds 600
            $back = Near ([AT]::Vis($h)) $z0
            $detail += " ; 2e Agrandir → $([AT]::Vis($h)) (attendu $z0)"
            if ($tgt.Args) {
                # Plein écran F11 : doit rester dans la zone (Chromium refuse SetWindowPos sans SWP_NOSENDCHANGING).
                [void][AT]::SetForegroundWindow($h); Start-Sleep -Milliseconds 300
                [AT]::Key(0x7A); Start-Sleep -Milliseconds 1500
                $fs = [AT]::Vis($h)
                $back = $back -and (Near $fs $z0)
                $detail += " ; F11 → $fs"
                [AT]::Key(0x7A); Start-Sleep -Milliseconds 800
            }
        }
        $rows += [pscustomobject]@{ Application = "$a ($cls)"; OK = ($ok -and $stable -and $back); Détail = $detail }
        [void][AT]::PostMessage($h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) # WM_CLOSE
        Start-Sleep -Milliseconds 600
    }
}
finally {
    $browserPids | ForEach-Object { Stop-Process -Id $_ -Force -ErrorAction SilentlyContinue }
    & $Exe --exit | Out-Null
    Start-Sleep -Milliseconds 800
    if (-not $app.HasExited) { $app.Kill() }
}
$rows | Format-Table -AutoSize -Wrap | Out-String -Width 220 | Write-Host
Write-Host "Journal : $(Join-Path $work 'splitscreen.log')"
