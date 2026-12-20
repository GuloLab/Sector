<#
.SYNOPSIS
  Test de fumée de SplitScreen sur le bureau réel : agrandir dans la zone, bascules, déplacements, plein écran.
.DESCRIPTION
  Lance SplitScreen avec une configuration temporaire (2×2, marge 0) et une fenêtre de test, puis vérifie
  les rectangles obtenus. Seule la fenêtre de test est manipulée. Durée ≈ 20 s. Ne pas toucher clavier/souris,
  sauf avec -Silent.
  Prérequis : aucune instance de SplitScreen déjà lancée ; écran principal avec mise à l'échelle quelconque.
.PARAMETER Exe
  Chemin de SplitScreen.exe (par défaut : build Release).
.PARAMETER Silent
  Aucune frappe ni mouvement de souris simulés, et la fenêtre active ne change pas : le PC reste utilisable. Les
  raccourcis sont envoyés par message (WM_HOTKEY) et visent la fenêtre de test ; les processus ouverts sont ignorés par
  l'instance de test. Non couverts : l'arrivée réelle des touches et le glisser avec Maj (il lit la vraie souris).
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\src\SplitScreen.App\bin\Release\net10.0-windows\SplitScreen.exe'),
    [switch]$Silent
)
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SS {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; public override string ToString() { return "[" + L + "," + T + " " + (R - L) + "x" + (B - T) + "]"; } }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; [FieldOffset(8)] public MOUSEINPUT mi; }
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT p, uint f);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    public static void Mouse(int x, int y, uint extra) {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        var i = new INPUT(); i.type = 0;
        i.mi.dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1)); i.mi.dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
        i.mi.dwFlags = 0x0001 | 0x8000 | 0x4000 | extra; // MOVE | ABSOLUTE | VIRTUALDESK
        SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT)));
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern void NotifyWinEvent(uint ev, IntPtr h, int obj, int child);
    public static void KeyState(ushort vk, bool up) { SendInput(1, new[] { Key(vk, up) }, Marshal.SizeOf(typeof(INPUT))); }
    public static void Dpi() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
    public static RECT Win(IntPtr h) { RECT r; GetWindowRect(h, out r); return r; }
    public static RECT Vis(IntPtr h) { RECT r; if (DwmGetWindowAttribute(h, 9, out r, 16) != 0) GetWindowRect(h, out r); return r; }
    public static MONITORINFO Primary() { var p = new POINT(); var mi = new MONITORINFO(); mi.cbSize = Marshal.SizeOf(mi); GetMonitorInfo(MonitorFromPoint(p, 1), ref mi); return mi; }
    static INPUT Key(ushort vk, bool up) { var i = new INPUT(); i.type = 1; i.ki.wVk = vk; i.ki.dwFlags = up ? 2u : 0u; return i; }
    public static void Chord(params ushort[] vks) {
        var list = new System.Collections.Generic.List<INPUT>();
        foreach (var v in vks) list.Add(Key(v, false));
        for (int k = vks.Length - 1; k >= 0; k--) list.Add(Key(vks[k], true));
        SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf(typeof(INPUT)));
    }
    public static void Click(int x, int y) {
        POINT old; GetCursorPos(out old); SetCursorPos(x, y);
        var a = new INPUT(); a.type = 0; a.mi.dwFlags = 2; var b = new INPUT(); b.type = 0; b.mi.dwFlags = 4;
        SendInput(2, new[] { a, b }, Marshal.SizeOf(typeof(INPUT))); System.Threading.Thread.Sleep(80); SetCursorPos(old.X, old.Y);
    }
}
'@
[SS]::Dpi()

$results = New-Object System.Collections.Generic.List[object]
function Near($a, $b, $tol = 2) { [Math]::Abs($a.L - $b.L) -le $tol -and [Math]::Abs($a.T - $b.T) -le $tol -and [Math]::Abs($a.R - $b.R) -le $tol -and [Math]::Abs($a.B - $b.B) -le $tol }
function New-Rect($l, $t, $r, $b) { $x = New-Object SS+RECT; $x.L = $l; $x.T = $t; $x.R = $r; $x.B = $b; $x }
function WaitFor([scriptblock]$cond, [int]$timeoutMs = 1500) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) { if ($h -and [SS]::GetForegroundWindow() -eq $h -and -not $script:stolen) { $script:stolen = $name }; if (& $cond) { return $sw.ElapsedMilliseconds } ; Start-Sleep -Milliseconds 5 }
    return -1
}
function Check($name, [scriptblock]$cond, $expected, [scriptblock]$actual, [int]$timeoutMs = 1500) {
    $ms = WaitFor $cond $timeoutMs
    $ok = $ms -ge 0
    $results.Add([pscustomobject]@{ Test = $name; OK = $ok; 'Délai (ms)' = $(if ($ok) { $ms } else { '-' }); Attendu = "$expected"; Obtenu = "$(& $actual)" })
}
# Actions des touches utilisées, pour -Silent (identifiants lus dans le journal de l'instance de test)
$actions = @{ 0x5A = 'ToggleZones'; 0x0D = 'ZoomWindow'; 0x27 = 'MoveRight'; 0x31 = 'SendToZone1'; 0x53 = 'SwapStart' }
function Post-App([int]$msg, [IntPtr]$wParam) {
    $mw = [SS]::FindWindow([NullString]::Value, 'SplitScreen.MessageWindow')
    if (-not [SS]::PostMessage($mw, $msg, $wParam, [IntPtr]::Zero)) { throw 'Message refusé par SplitScreen' }
}
function Hotkey([UInt16[]]$keys) {
    if (-not $Silent) { [SS]::Chord(@([UInt16]0x11, [UInt16]0x12, [UInt16]0x5B) + $keys); return } # Ctrl+Alt+Win+…
    $id = $ids[$actions[[int]$keys[0]]]
    if (-not $id) { throw "Raccourci non enregistré : $($actions[[int]$keys[0]])" }
    Post-App 0x0312 ([IntPtr]$id) # WM_HOTKEY
}
function Set-Maximized([bool]$on) {
    if ($Silent) { [void][SS]::PostMessage($h, 0x0112, [IntPtr]$(if ($on) { 0xF030 } else { 0xF120 }), [IntPtr]::Zero) } # WM_SYSCOMMAND
    else { [void][SS]::ShowWindow($h, $(if ($on) { 3 } else { 9 })) }
}
function EnsureForeground($h) {
    if ($Silent) { return $true } # la cible des raccourcis est imposée, le focus reste à l'utilisateur
    if ([SS]::GetForegroundWindow() -eq $h) { return $true }
    [void][SS]::SetForegroundWindow($h); Start-Sleep -Milliseconds 150
    if ([SS]::GetForegroundWindow() -eq $h) { return $true }
    $v = [SS]::Vis($h); [SS]::Click([int](($v.L + $v.R) / 2), [int](($v.T + $v.B) / 2)); Start-Sleep -Milliseconds 200
    return [SS]::GetForegroundWindow() -eq $h
}

if (-not (Test-Path $Exe)) { throw "Exécutable introuvable : $Exe (lancez d'abord scripts\build.ps1)" }
$Exe = (Resolve-Path $Exe).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ("splitscreen-smoke-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $work | Out-Null
$cfg = Join-Path $work 'config.json'
$config = @{ version = 2; gap = 0; defaultLayoutId = 'grid2x2'; maximizeMode = 'Native' }
# L'utilisateur continue à travailler : l'instance de test ne doit toucher à aucune de ses fenêtres.
if ($Silent) { $config.ignoredProcesses = @(Get-Process | Where-Object { $_.ProcessName -ne 'SplitScreen' } | ForEach-Object { $_.ProcessName + '.exe' } | Sort-Object -Unique) }
$config | ConvertTo-Json | Set-Content -Encoding UTF8 $cfg

$app = Start-Process $Exe -ArgumentList @('--config', "`"$cfg`"", '--log-dir', "`"$work`"", '--verbose') -PassThru
Start-Sleep -Milliseconds 1500
if ($app.HasExited) { throw "SplitScreen s'est arrêté (code $($app.ExitCode)) : une instance tourne-t-elle déjà ?" }
$title = 'SS-SMOKE-' + (Get-Random)
$tw = Start-Process $Exe -ArgumentList (@('--test-window', $title) + $(if ($Silent) { '--no-activate' })) -PassThru
$h = [IntPtr]::Zero
Start-Sleep -Milliseconds 1200 # WinForms peut recréer le handle pendant l'affichage
[void](WaitFor { $script:h = [SS]::FindWindow([NullString]::Value, $title); $script:h -ne [IntPtr]::Zero } 5000)
if ($h -eq [IntPtr]::Zero) { & $Exe --exit; if (-not $tw.HasExited) { $tw.Kill() }; throw 'Fenêtre de test introuvable' }

try {
    if ($Silent) {
        $ids = @{}
        $line = Select-String -Path (Join-Path $work 'splitscreen.log') -Encoding UTF8 -Pattern 'Identifiants des raccourcis : (.+)$' | Select-Object -Last 1
        foreach ($pair in $line.Matches[0].Groups[1].Value.Trim() -split ' ') { $n, $v = $pair -split '='; $ids[$n] = [int]$v }
        Post-App ([SS]::RegisterWindowMessage('SplitScreen.CaptionTarget')) $h
    }
    $mi = [SS]::Primary(); $wa = $mi.rcWork; $mb = $mi.rcMonitor
    $waW = $wa.R - $wa.L; $waH = $wa.B - $wa.T
    $mx = $wa.L + [int][Math]::Round($waW * 0.5, [MidpointRounding]::AwayFromZero)
    $my = $wa.T + [int][Math]::Round($waH * 0.5, [MidpointRounding]::AwayFromZero)
    $z0 = New-Rect $wa.L $wa.T $mx $my
    $z1 = New-Rect $mx $wa.T $wa.R $my
    Write-Host "Zone de travail principale $wa ; zone 1 = $z0 ; zone 2 = $z1"

    # État normal dans la zone 1 (en haut à gauche)
    [void][SS]::SetWindowPos($h, [IntPtr]::Zero, $wa.L + 60, $wa.T + 60, 520, 360, 0x14)
    Start-Sleep -Milliseconds 300
    $normal = [SS]::Win($h)

    # F2 : agrandir → remplit seulement la zone
    Set-Maximized $true
    Check 'F2 agrandir → zone 1' { [SS]::IsZoomed($h) -and (Near ([SS]::Vis($h)) $z0) } $z0 { [SS]::Vis($h) }

    $fg = EnsureForeground $h
    if (-not $Silent) { $results.Add([pscustomobject]@{ Test = 'Fenêtre de test au premier plan'; OK = $fg; 'Délai (ms)' = '-'; Attendu = 'oui'; Obtenu = "$fg" }) }
    if ($fg) {
        Hotkey @([UInt16]0x5A) # Z
        Check 'F3 Mod+Z → écran entier' { [SS]::IsZoomed($h) -and (Near ([SS]::Vis($h)) $wa) } $wa { [SS]::Vis($h) }
        Hotkey @([UInt16]0x5A)
        Check 'F3 Mod+Z → retour zone 1' { Near ([SS]::Vis($h)) $z0 } $z0 { [SS]::Vis($h) }

        Hotkey @([UInt16]0x0D) # Entrée
        Check 'F3 Mod+Entrée → écran entier' { Near ([SS]::Vis($h)) $wa } $wa { [SS]::Vis($h) }
        Hotkey @([UInt16]0x0D)
        Check 'F3 Mod+Entrée → retour zone 1' { Near ([SS]::Vis($h)) $z0 } $z0 { [SS]::Vis($h) }

        Hotkey @([UInt16]0x27) # →
        Check 'F4 Mod+→ → zone 2 (agrandie)' { [SS]::IsZoomed($h) -and (Near ([SS]::Vis($h)) $z1) } $z1 { [SS]::Vis($h) }
        Hotkey @([UInt16]0x31) # 1
        Check 'F4 Mod+1 → zone 1' { Near ([SS]::Vis($h)) $z0 } $z0 { [SS]::Vis($h) }
    }

    # Restaurer → taille flottante d'origine
    Set-Maximized $false
    Check 'F2 restaurer → taille d''origine' { -not [SS]::IsZoomed($h) -and (Near ([SS]::Win($h)) $normal) } $normal { [SS]::Win($h) }

    # Plein écran sans bordure → ramené à la zone
    $style = [SS]::GetWindowLongPtr($h, -16).ToInt64()
    [void][SS]::SetWindowLongPtr($h, -16, [IntPtr]($style -band (-bnot 0x00CF0000L)))
    [void][SS]::SetWindowPos($h, [IntPtr]::Zero, $mb.L, $mb.T, $mb.R - $mb.L, $mb.B - $mb.T, 0x34)
    Check 'F2 plein écran sans bordure → zone 1' { Near ([SS]::Win($h)) $z0 } $z0 { [SS]::Win($h) }
    [void][SS]::SetWindowLongPtr($h, -16, [IntPtr]$style)
    [void][SS]::SetWindowPos($h, [IntPtr]::Zero, $normal.L, $normal.T, $normal.R - $normal.L, $normal.B - $normal.T, 0x34)

    if ($fg -and (EnsureForeground $h)) {
        # Échange : Mod+S puis → (fenêtre seule : déplacement vers la zone vide)
        Hotkey @([UInt16]0x53)
        Start-Sleep -Milliseconds 150
        if ($Silent) { Post-App 0x0312 ([IntPtr]($ids['SwapLeft'] + 2)) } else { [SS]::Chord([UInt16]0x27) } # Direction.Right
        Check 'F4 Mod+S puis → → zone 2' { Near ([SS]::Vis($h)) $z1 } $z1 { [SS]::Vis($h) }
        Start-Sleep -Milliseconds 300
        if (-not $Silent) { [SS]::Chord([UInt16]0x27) } # la flèche seule doit être rendue au système après l'échange
    }

    if ($Silent) {
        # Glisser sans Maj de la zone 2 à la zone 1 : événements de début et de fin émis à la place de la souris.
        # La fenêtre doit devenir libre, puis s'agrandir dans la zone où elle a été posée.
        [SS]::NotifyWinEvent(0x000A, $h, 0, 0) # EVENT_SYSTEM_MOVESIZESTART
        foreach ($x in 500, 400, 300) { [void][SS]::SetWindowPos($h, [IntPtr]::Zero, $wa.L + $x, $wa.T + 80, 520, 360, 0x14); Start-Sleep -Milliseconds 50 }
        [SS]::NotifyWinEvent(0x000B, $h, 0, 0) # EVENT_SYSTEM_MOVESIZEEND
        Start-Sleep -Milliseconds 300
        $free = New-Rect ($wa.L + 300) ($wa.T + 80) ($wa.L + 820) ($wa.T + 440)
        Check 'F4 glisser sans Maj → libre' { Near ([SS]::Win($h)) $free } $free { [SS]::Win($h) }
        Start-Sleep -Milliseconds 2100 # sans frappes réelles, le test dépasse 6 placements en 2 s et déclencherait le limiteur
        Set-Maximized $true
        Check 'F4 puis agrandir → zone 1' { [SS]::IsZoomed($h) -and (Near ([SS]::Vis($h)) $z0) } $z0 { [SS]::Vis($h) }
        $results.Add([pscustomobject]@{ Test = 'Focus laissé à l''utilisateur'; OK = (-not $script:stolen); 'Délai (ms)' = '-'; Attendu = 'oui'; Obtenu = $(if ($script:stolen) { "non ($script:stolen)" } else { 'oui' }) })
    }
    # Glisser avec Maj (déposer dans une zone) puis Maj+Ctrl (étirer sur deux zones)
    elseif (EnsureForeground $h) {
        [void][SS]::SetWindowPos($h, [IntPtr]::Zero, $wa.L + 300, $wa.T + 200, 520, 360, 0x14)
        Start-Sleep -Milliseconds 300
        [SS+POINT]$old = New-Object SS+POINT; [void][SS]::GetCursorPos([ref]$old)
        $cx = [int](($z1.L + $z1.R) / 2); $cy = [int](($z1.T + $z1.B) / 2)
        $v = [SS]::Vis($h); $sx = $v.L + 120; $sy = $v.T + 12
        [SS]::Mouse($sx, $sy, 0); Start-Sleep -Milliseconds 100
        [SS]::KeyState(0x10, $false)
        [SS]::Mouse($sx, $sy, 0x0002); Start-Sleep -Milliseconds 120
        for ($k = 1; $k -le 12; $k++) { [SS]::Mouse([int]($sx + ($cx - $sx) * $k / 12), [int]($sy + ($cy - $sy) * $k / 12), 0); Start-Sleep -Milliseconds 25 }
        Start-Sleep -Milliseconds 200
        [SS]::Mouse($cx, $cy, 0x0004); Start-Sleep -Milliseconds 50
        [SS]::KeyState(0x10, $true)
        Check 'F4 glisser + Maj → zone 2' { -not [SS]::IsZoomed($h) -and (Near ([SS]::Vis($h)) $z1) } $z1 { [SS]::Vis($h) }

        $top = New-Rect $z0.L $z0.T $z1.R $z1.B
        $ax = [int](($z0.L + $z0.R) / 2); $ay = [int](($z0.T + $z0.B) / 2)
        $v = [SS]::Vis($h); $sx = $v.L + 120; $sy = $v.T + 12
        [SS]::Mouse($sx, $sy, 0); Start-Sleep -Milliseconds 100
        [SS]::KeyState(0x10, $false)
        [SS]::Mouse($sx, $sy, 0x0002); Start-Sleep -Milliseconds 120
        for ($k = 1; $k -le 12; $k++) { [SS]::Mouse([int]($sx + ($ax - $sx) * $k / 12), [int]($sy + ($ay - $sy) * $k / 12), 0); Start-Sleep -Milliseconds 25 }
        Start-Sleep -Milliseconds 120
        [SS]::KeyState(0x11, $false); Start-Sleep -Milliseconds 120
        for ($k = 1; $k -le 10; $k++) { [SS]::Mouse([int]($ax + ($cx - $ax) * $k / 10), $ay, 0); Start-Sleep -Milliseconds 25 }
        Start-Sleep -Milliseconds 200
        [SS]::Mouse($cx, $ay, 0x0004); Start-Sleep -Milliseconds 50
        [SS]::KeyState(0x11, $true); [SS]::KeyState(0x10, $true)
        Check 'F4 glisser + Maj+Ctrl → zones 1+2' { Near ([SS]::Vis($h)) $top } $top { [SS]::Vis($h) }
        [void][SS]::SetCursorPos($old.X, $old.Y)
    }

    # Ressources au repos
    $app.Refresh(); $cpu0 = $app.TotalProcessorTime; Start-Sleep -Seconds 5; $app.Refresh()
    $cpu = ($app.TotalProcessorTime - $cpu0).TotalMilliseconds / 5000 / [Environment]::ProcessorCount * 100
    $mem = [Math]::Round($app.PrivateMemorySize64 / 1MB, 1)
    $results.Add([pscustomobject]@{ Test = 'CPU au repos'; OK = ($cpu -lt 0.5); 'Délai (ms)' = '-'; Attendu = '< 0,5 %'; Obtenu = ('{0:N3} %' -f $cpu) })
    $results.Add([pscustomobject]@{ Test = 'Mémoire privée'; OK = ($mem -lt 80); 'Délai (ms)' = '-'; Attendu = '< 80 Mo'; Obtenu = "$mem Mo" })
}
finally {
    if (-not $tw.HasExited) { $tw.CloseMainWindow() | Out-Null; Start-Sleep -Milliseconds 300; if (-not $tw.HasExited) { $tw.Kill() } }
    & $Exe --exit | Out-Null
    Start-Sleep -Milliseconds 800
    if (-not $app.HasExited) { $app.Kill() }
}

$results | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
$errors = Select-String -Path (Join-Path $work 'splitscreen.log') -Pattern ' ERR ' -SimpleMatch -ErrorAction SilentlyContinue
if ($errors) { Write-Host "Erreurs dans le journal :"; $errors | ForEach-Object { Write-Host $_.Line } }
Write-Host "Journal : $(Join-Path $work 'splitscreen.log')"
$failed = @($results | Where-Object { -not $_.OK }).Count
if ($failed -gt 0 -or $errors) { Write-Host "ÉCHEC : $failed test(s)"; exit 1 } else { Write-Host 'Tous les tests de fumée sont passés.'; exit 0 }
