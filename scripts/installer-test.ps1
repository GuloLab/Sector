<#
.SYNOPSIS
  Teste l'installeur Windows (Inno Setup) dans le Bac à sable Windows : installation silencieuse, raccourcis, registre,
  démarrage réduit, tâche planifiée admin, mise à niveau à chaud et désinstallation propre.
.PARAMETER Setup
  Chemin de Sector-<ver>-win-x64-setup.exe.
#>
param([string]$Setup)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Ce test ne tourne que dans le bac à sable : lancez scripts\test-vm.ps1.' }
if (-not (Test-Path $Setup)) { throw "Installeur introuvable : $Setup" }
$script:fails = 0
function Test-Ok($ok, $what) { if ($ok) { "OK     $what" } else { "ÉCHEC  $what"; $script:fails++ } }
function Wait-Until([scriptblock]$cond, $sec = 10) { foreach ($i in 1..($sec * 5)) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 200 }; $false }

$exe = Join-Path $env:ProgramFiles 'Sector\Sector.exe'
$log = Join-Path $env:LOCALAPPDATA 'Sector\logs\sector.log'
$unins = Join-Path $env:ProgramFiles 'Sector\unins000.exe'
$lnkCommon = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Sector.lnk'
$lnkUser = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Sector.lnk'

Get-Process Sector* -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-Item $log -ErrorAction SilentlyContinue

# 1. Installation silencieuse
$p = Start-Process $Setup -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' -Wait -PassThru
Test-Ok ($p.ExitCode -eq 0) "1 : installation silencieuse [code $($p.ExitCode)]"
Test-Ok (Test-Path $exe) "2 : exécutable installé [$exe]"
if (Test-Path $exe) {
    $prod = (Get-Item $exe).VersionInfo.ProductName
    Test-Ok ($prod -eq 'Sector') "2 : ProductName [$prod]"
}
$hasLnk = (Test-Path $lnkCommon) -or (Test-Path $lnkUser)
Test-Ok $hasLnk "3 : raccourci Menu Démarrer présent"

$uninstKey = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName -eq 'Sector' } | Select-Object -First 1
Test-Ok ([bool]$uninstKey) "4 : entrée de désinstallation dans le registre [$($uninstKey.DisplayName) $($uninstKey.DisplayVersion)]"

# 2. Démarrage réduit et tâche planifiée administrateur
$app = Start-Process $exe -ArgumentList '--startup' -PassThru
Test-Ok (Wait-Until { (Test-Path $log) -and (Select-String $log -Pattern 'Moteur démarré' -Encoding UTF8 -Quiet) } 15) '5 : démarrage réduit journalisé'
Start-Sleep -Seconds 1
$app.Refresh()
Test-Ok (-not $app.HasExited -and $app.MainWindowHandle -eq 0) '5 : aucune fenêtre ouverte avec --startup'

$t = Start-Process $exe -ArgumentList '--install-admin-task' -Wait -PassThru
Test-Ok ($t.ExitCode -eq 0) "5 : tâche planifiée admin créée depuis Program Files [code $($t.ExitCode)]"

# 3. Mise à niveau à chaud (Sector tourne encore)
$u = Start-Process $Setup -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' -Wait -PassThru
Test-Ok ($u.ExitCode -eq 0) "6 : mise à niveau à chaud sans blocage [code $($u.ExitCode)]"
Test-Ok (Test-Path $exe) '6 : exécutable toujours en place après mise à niveau'

# 4. Arrêt propre et désinstallation silencieuse
Start-Process $exe -ArgumentList '--exit' -Wait | Out-Null
Start-Sleep -Milliseconds 800
Get-Process Sector* -ErrorAction SilentlyContinue | Stop-Process -Force
Test-Ok (Test-Path $unins) '7 : unins000.exe présent'
if (Test-Path $unins) {
    $d = Start-Process $unins -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru
    Test-Ok ($d.ExitCode -eq 0) "7 : désinstallation silencieuse [code $($d.ExitCode)]"
    [void](Wait-Until { -not (Test-Path $exe) } 10)
    Test-Ok (-not (Test-Path $exe)) '7 : Program Files\Sector\Sector.exe supprimé'
    Test-Ok (-not ((Test-Path $lnkCommon) -or (Test-Path $lnkUser))) '7 : raccourci Menu Démarrer supprimé'
}

"installeur : $($script:fails) échec(s)"
exit [int]($script:fails -gt 0)
