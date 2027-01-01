<#
.SYNOPSIS
  Lance les tests sur bureau réel dans le Bac à sable Windows (VM jetable), sans rien afficher ni gêner l'utilisateur.
.DESCRIPTION
  La fenêtre du bac à sable est ouverte sur un bureau Windows caché : ni fenêtre, ni focus, ni clavier, ni souris sur le
  PC. Dans la VM, smoke-test.ps1 tourne en entier (frappes réelles et glisser avec Maj compris), puis app-test.ps1 avec
  les applications présentes : Explorateur et Edge (absents de la VM : Notepad, Calculatrice, Terminal, Brave, Chrome),
  caption-test.ps1 : le bouton « Agrandir dans la zone »,
  update-test.ps1 : la mise à jour réelle, sans réseau, wallpaper-test.ps1 : les fonds d'écran, junction-test.ps1 : un
  dossier piégé, Sector étant en administrateur, enfin startup-test.ps1 : l'ouverture de la fenêtre au lancement.
  Prérequis : fonctionnalité Windows « Bac à sable Windows » activée, aucun bac à sable déjà ouvert.
.PARAMETER Exe
  Sector.exe autonome (la VM n'a pas .NET), tel que publié par build.ps1.
.PARAMETER Only
  Un seul test, par exemple junction-test.
.PARAMETER Out
  Dossier des résultats (par défaut : un dossier temporaire).
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\publish\Sector.exe'),
    [string]$Setup,
    [string]$Out = (Join-Path ([IO.Path]::GetTempPath()) ('sector-vm-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))),
    [string[]]$Only,
    [int]$TimeoutSec = 540,
    [switch]$Hidden # interne : le script se relance lui-même sur le bureau caché
)
$ErrorActionPreference = 'Stop'
$log = Join-Path $Out 'vm.log'
# caption-test avant les tests qui laissent des notifications : elles prennent le premier plan.
$allTests = @('smoke-test', 'app-test', 'caption-test', 'update-test', 'wallpaper-test', 'junction-test', 'startup-test')
if ($Setup) { $allTests += 'installer-test' }
$Only = @($Only | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$tests = $allTests | Where-Object { -not $Only -or $Only -contains $_ }
if (-not $tests) { throw "Test inconnu : $($Only -join ', ')" }

if ($Hidden) {
    # Tout passe par ce seul processus : si le serveur du bac à sable perd ses clients, il abandonne la VM sans l'arrêter.
    function Write-Log($text) { "{0:HH:mm:ss} {1}" -f (Get-Date), $text | Add-Content $log -Encoding UTF8 }
    function Invoke-Wsb { $ErrorActionPreference = 'Continue'; $r = (& $wsb @args 2>&1 | Out-String).Trim(); Write-Log "wsb $($args[0]) → $LASTEXITCODE $r"; $r }
    $wsb = Join-Path (Get-AppxPackage MicrosoftWindows.WindowsSandbox).InstallLocation 'wsb.exe'
    $id = $null
    try {
        $config = (Get-Content (Join-Path $Out 'config.xml') -Encoding UTF8 | ForEach-Object Trim) -join ''
        $id = [regex]::Match((Invoke-Wsb start --raw --config $config), '[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}').Value
        if (-not $id) { throw 'VM non démarrée' }
        $id | Set-Content (Join-Path $Out 'vm.id')
        # Sans redirection : « connect » ouvre la session et ne rendrait la main qu'à sa fermeture.
        foreach ($i in 1..25) {
            [void](Invoke-Wsb exec --id $id -r System -c 'cmd.exe /c sc query TermService | findstr RUNNING')
            if ($LASTEXITCODE -eq 0) { break }
            Start-Sleep -Seconds 1
        }
        $conn = Start-Process $wsb -ArgumentList "connect --id $id" -PassThru
        $ready = $false
        foreach ($i in 1..80) {
            [void](Invoke-Wsb exec --id $id -r ExistingLogin -c 'cmd.exe /c exit 0')
            if ($LASTEXITCODE -eq 0) { $ready = $true; break }
            if ($i -eq 20 -or $i -eq 40 -or $i -eq 60) {
                $procs = (Get-Process 'WindowsSandboxRemoteSession' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Id)" }) -join ','
                $exitStr = if ($conn.HasExited) { "exited($($conn.ExitCode))" } else { 'running' }
                Write-Log "diag iter=$i conn=$exitStr remoteSession=[$procs]"
                [void](Invoke-Wsb exec --id $id -r System -c 'quser')
                Get-Process 'WindowsSandboxRemoteSession' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                Start-Sleep -Seconds 2
                $conn = Start-Process $wsb -ArgumentList "connect --id $id" -PassThru
            }
            Start-Sleep -Seconds 1
        }
        if (-not $ready) { throw 'Session ExistingLogin indisponible dans la VM' }
        Start-Sleep -Seconds 5 # laisser le bureau de la VM finir de s'ouvrir
        # Dans la VM jetable seulement, par « wsb exec » : Smart App Control y bloque Sector.exe, qui n'est pas signé.
        [void](Invoke-Wsb exec --id $id -r System -c 'cmd.exe /c reg add HKLM\SYSTEM\CurrentControlSet\Control\CI\Policy /v VerifiedAndReputablePolicyState /t REG_DWORD /d 0 /f && CiTool.exe --refresh --json > C:\out\sac.txt 2>&1')
        foreach ($t in $tests) {
            [void](Invoke-Wsb exec --id $id -r ExistingLogin -c "powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\out\$t.ps1")
        }
    }
    catch { Write-Log "ERREUR $_" }
    finally {
        if ($id) { [void](Invoke-Wsb stop --id $id) }
        Get-Process 'WindowsSandboxRemoteSession' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    }
    exit
}

if (-not (Get-AppxPackage MicrosoftWindows.WindowsSandbox)) { throw 'Bac à sable Windows absent : activez-le dans « Fonctionnalités de Windows », puis ouvrez-le une fois.' }
# Le serveur est partagé : ne pas perturber un bac à sable ouvert par l'utilisateur ou par un autre outil.
if (Get-Process 'WindowsSandboxRemoteSession', 'vmmemWindowsSandbox' -ErrorAction SilentlyContinue) { throw 'Un bac à sable est déjà ouvert : attendez sa fermeture.' }
if (-not (Test-Path $Exe)) { throw "Exécutable introuvable : $Exe (lancez d'abord scripts\build.ps1)" }
$Exe = (Resolve-Path $Exe).Path
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path

Add-Type -TypeDefinition @'
using System; using System.ComponentModel; using System.Runtime.InteropServices;
public static class HiddenDesktop {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct STARTUPINFO {
        public int cb; public string reserved, desktop, title; public int x, y, w, h, cw, ch, fill, flags; public short show, cb2; public IntPtr r2, i, o, e; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr process, thread; public int pid, tid; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr sa);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcess(string app, System.Text.StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    public static int Start(string name, string commandLine) {
        if (CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero) == IntPtr.Zero) throw new Win32Exception();
        var si = new STARTUPINFO(); si.cb = Marshal.SizeOf(typeof(STARTUPINFO)); si.desktop = "WinSta0\\" + name;
        PROCESS_INFORMATION pi;
        if (!CreateProcess(null, new System.Text.StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi)) throw new Win32Exception();
        CloseHandle(pi.process); CloseHandle(pi.thread); return pi.pid;
    }
}
'@

# Scripts exécutés dans la VM
$guest = @{
    'smoke-test' = '& C:\scripts\smoke-test.ps1 -Exe C:\app\Sector.exe'
    'app-test'   = '& C:\scripts\app-test.ps1 -Exe C:\app\Sector.exe -Apps explorer.exe -Browsers msedge'
    'update-test' = '& C:\scripts\update-test.ps1 -Exe C:\app\Sector.exe'
    'wallpaper-test' = '& C:\scripts\wallpaper-test.ps1 -Exe C:\app\Sector.exe'
    'junction-test' = '& C:\scripts\junction-test.ps1 -Exe C:\app\Sector.exe'
    'startup-test' = '& C:\scripts\startup-test.ps1 -Exe C:\app\Sector.exe'
    'caption-test' = '& C:\scripts\caption-test.ps1 -Exe C:\app\Sector.exe'
}
$setupMap = ''
if ($Setup) {
    if (-not (Test-Path $Setup)) { throw "Installeur introuvable : $Setup" }
    $Setup = (Resolve-Path $Setup).Path
    $setupName = Split-Path $Setup -Leaf
    $guest['installer-test'] = "& C:\scripts\installer-test.ps1 -Setup C:\setup\$setupName"
}
foreach ($t in $guest.Keys) {
    # Écrit au fil de l'eau : un script interrompu laisse ce qu'il a déjà dit, et son erreur.
    "try { $($guest[$t]) *>&1 | Out-File C:\out\$t.txt -Encoding UTF8 -Width 260 } catch { `$_ | Out-File C:\out\$t.txt -Encoding UTF8 -Append; `$LASTEXITCODE = 1 }`r`n`$LASTEXITCODE | Set-Content C:\out\$t.code" |
        Set-Content (Join-Path $Out "$t.ps1") -Encoding UTF8
}
function Get-Folder([string]$path, [string]$guestPath, [string]$readOnly) {
    "<MappedFolder><HostFolder>$([Security.SecurityElement]::Escape($path))</HostFolder><SandboxFolder>$guestPath</SandboxFolder><ReadOnly>$readOnly</ReadOnly></MappedFolder>"
}
if ($Setup) { $setupMap = Get-Folder (Split-Path $Setup) 'C:\setup' 'true' }
@"
<Configuration>
<VGpu>Disable</VGpu>
<Networking>Disable</Networking>
<ClipboardRedirection>Disable</ClipboardRedirection>
<AudioInput>Disable</AudioInput>
<MappedFolders>
$(Get-Folder (Split-Path $Exe) 'C:\app' 'true')
$(Get-Folder $PSScriptRoot 'C:\scripts' 'true')
$setupMap
$(Get-Folder $Out 'C:\out' 'false')
</MappedFolders>
</Configuration>
"@ | Set-Content (Join-Path $Out 'config.xml') -Encoding UTF8

$sw = [Diagnostics.Stopwatch]::StartNew()
$onlyArg = if ($Only) { " -Only " + ($Only -join ',') } else { '' }
$setupArg = if ($Setup) { " -Setup `"$Setup`"" } else { '' }
$runner = Get-Process -Id ([HiddenDesktop]::Start('SectorTests', "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Hidden -Out `"$Out`"$setupArg$onlyArg"))
if (-not $runner.WaitForExit($TimeoutSec * 1000)) {
    Write-Warning "Interrompu après $TimeoutSec s"
    # Arrêter la VM de ce test, et elle seule.
    $id = Get-Content (Join-Path $Out 'vm.id') -ErrorAction SilentlyContinue
    if ($id) { & (Join-Path (Get-AppxPackage MicrosoftWindows.WindowsSandbox).InstallLocation 'wsb.exe') stop --id $id }
    Stop-Process -Id $runner.Id -Force -ErrorAction SilentlyContinue
}
$ok = $true
foreach ($t in $tests) {
    $code = Get-Content (Join-Path $Out "$t.code") -ErrorAction SilentlyContinue
    if ($code -ne '0') { $ok = $false }
    Write-Host "== $t : $(if ($null -eq $code) { 'aucun résultat' } else { "code $code" })"
    Get-Content (Join-Path $Out "$t.txt") -Encoding UTF8 -ErrorAction SilentlyContinue | Where-Object { $_.Trim() } | Write-Host
}
if (-not $ok) { Get-Content $log -Encoding UTF8 -ErrorAction SilentlyContinue | Write-Host }
Write-Host ("VM : {0:N0} s ; résultats : {1}" -f $sw.Elapsed.TotalSeconds, $Out)
if (-not $ok) { exit 1 }
