<#
.SYNOPSIS
  Mise à jour réelle de Sector, sans réseau : échange réussi, échange impossible, nouvelle version qui ne démarre pas, et
  passage de SplitScreen 1.7.0 à Sector.
.DESCRIPTION
  Le téléchargement est remplacé par une copie de l'exe en Sector.update.exe ; tout le reste est le vrai code
  (Updater.Apply, AfterUpdate, CleanUp). Écrit dans le registre de la machine et arrête tous les Sector : refuse de
  tourner ailleurs que dans le bac à sable de test-vm.ps1. Durée ≈ 1 min 30.
  Le passage à Sector n'est testé que si le SplitScreen.exe publié en 1.7.0 est posé à côté de l'exe.
.PARAMETER Exe
  Sector.exe autonome, version 1.5.0 ou plus.
#>
param($Exe)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Ce test ne tourne que dans le bac à sable : lancez scripts\test-vm.ps1.' }
$script:fails = 0
$ifeo = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\Sector.exe'
function Test-Ok($ok, $what) { if ($ok) { "OK     $what" } else { "ÉCHEC  $what"; $script:fails++ } }
function New-Case($name) {
    $d = Join-Path $env:TEMP "maj-$name"; New-Item -ItemType Directory -Force $d | Out-Null
    Copy-Item $Exe "$d\Sector.exe"
    '{"version":2,"language":"fr","defaultLayoutId":"grid2x2"}' | Set-Content "$d\c.json" -Encoding UTF8
    $d
}
function Start-Old($d) {
    $p = Start-Process "$d\Sector.exe" "--config `"$d\c.json`" --log-dir `"$d`"" -PassThru
    foreach ($i in 1..100) { Start-Sleep -Milliseconds 100; if ((Test-Path "$d\sector.log") -and (Select-String "$d\sector.log" -Pattern 'Démarrage' -Encoding UTF8 -Quiet)) { break } }
    Start-Sleep -Seconds 2
    $p
}
function Start-Update($d, $old) {
    Copy-Item "$d\Sector.exe" "$d\Sector.update.exe"
    $ready = New-Object Threading.EventWaitHandle($false, 'ManualReset', 'Local\Sector.UpdateReady')
    $lock = [IO.File]::Open("$d\Sector.update.exe", 'Open', 'Read', 'Read')
    $u = Start-Process "$d\Sector.update.exe" "--apply-update `"$d\Sector.exe`" --wait $($old.Id) --config `"$d\c.json`" --log-dir `"$d`"" -PassThru
    $ok = $ready.WaitOne(30000)
    $lock.Dispose(); $ready.Dispose()
    @{ U = $u; Ready = $ok }
}
function Get-App($d, $flag) {
    Get-CimInstance Win32_Process -Filter "Name = 'Sector.exe'" | Where-Object { $_.ExecutablePath -eq "$d\Sector.exe" -and $_.CommandLine -like "*$flag*" }
}
function Wait-Until([scriptblock]$cond, $sec) { foreach ($i in 1..($sec * 4)) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 250 }; $false }
function Stop-App($d) {
    Start-Process "$d\Sector.exe" "--config `"$d\c.json`" --exit" -Wait
    if (-not (Wait-Until { -not (Get-Process Sector* -ErrorAction SilentlyContinue) } 10)) { Get-Process Sector* -ErrorAction SilentlyContinue | Stop-Process -Force }
}
function Show-Log($d) { if ($script:fails) { "    journal $d :"; Get-Content "$d\sector.log" -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -Last 12 | ForEach-Object { "    | $_" } } }
$size = (Get-Item $Exe).Length

# A : mise à jour réussie
$d = New-Case a
$old = Start-Old $d
$r = Start-Update $d $old
Test-Ok $r.Ready 'A : la nouvelle version démarre (fichier tenu ouvert) et se signale'
Start-Process "$d\Sector.exe" "--config `"$d\c.json`" --exit" -Wait # l'ancienne se ferme, comme après PrepareAsync
Test-Ok ($r.U.WaitForExit(90000) -and $r.U.ExitCode -eq 0) "A : l'échange se termine sans erreur [code $($r.U.ExitCode)]"
Test-Ok ($old.HasExited) "A : l'ancienne version est fermée"
Test-Ok ([bool](Get-App $d '--updated')) 'A : Sector.exe relancé avec --updated'
Test-Ok (Wait-Until { -not (Test-Path "$d\Sector.update.exe") -and -not (Test-Path "$d\Sector.previous.exe") } 35) 'A : fichiers de l''échange effacés'
Test-Ok ((Get-Item "$d\Sector.exe").Length -eq $size) 'A : Sector.exe en place et complet'
Show-Log $d
Stop-App $d

# B : échange impossible (fichier de l'ancienne version verrouillé) : l'ancienne reste et se relance
$d = New-Case b
$old = Start-Old $d
$block = [IO.File]::Open("$d\Sector.previous.exe", 'Create', 'ReadWrite', 'None')
$r = Start-Update $d $old
Test-Ok $r.Ready 'B : la nouvelle version démarre et se signale'
Start-Process "$d\Sector.exe" "--config `"$d\c.json`" --exit" -Wait
Test-Ok ($r.U.WaitForExit(60000) -and $r.U.ExitCode -eq 1) "B : l'échange échoue proprement [code $($r.U.ExitCode)]"
Test-Ok ([bool](Get-App $d '--update-failed')) 'B : ancienne version relancée avec --update-failed'
Test-Ok ((Get-Item "$d\Sector.exe").Length -eq $size) 'B : Sector.exe intact'
$block.Dispose()
Test-Ok (Wait-Until { -not (Test-Path "$d\Sector.update.exe") -and -not (Test-Path "$d\Sector.previous.exe") } 35) 'B : fichiers de l''échange effacés une fois libérés'
Show-Log $d
Stop-App $d

# C : la nouvelle version ne démarre pas (Windows lance un autre programme à sa place) : retour à l'ancienne
$d = New-Case c
$old = Start-Old $d
$r = Start-Update $d $old
Test-Ok $r.Ready 'C : la nouvelle version démarre et se signale'
try {
    New-Item $ifeo -Force | Out-Null
    Set-ItemProperty $ifeo Debugger 'C:\Windows\System32\cmd.exe /c exit 3'
    Stop-Process -Id $old.Id -Force
    Test-Ok ($r.U.WaitForExit(60000) -and $r.U.ExitCode -eq 1) "C : échec du démarrage détecté [code $($r.U.ExitCode)]"
}
finally { Remove-Item $ifeo -Force -ErrorAction SilentlyContinue }
Test-Ok ((Test-Path "$d\Sector.exe") -and -not (Test-Path "$d\Sector.previous.exe")) 'C : ancienne version remise à sa place'
Test-Ok (Select-String "$d\sector.log" -Pattern "retour à l'ancienne" -Encoding UTF8 -Quiet) 'C : retour en arrière consigné dans le journal'
Show-Log $d
Get-Process Sector* -ErrorAction SilentlyContinue | Stop-Process -Force

# D : de SplitScreen 1.7.0 à Sector, avec les réglages par défaut, le démarrage avec Windows, la tâche et un fond posé
$former = Join-Path (Split-Path $Exe) 'SplitScreen.exe'
if (Test-Path $former) {
    $d = "$env:ProgramFiles\SplitScreen"; $app = "$d\SplitScreen.exe"; $run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    New-Item -ItemType Directory -Force $d, "$env:APPDATA\SplitScreen" | Out-Null
    Copy-Item $former $app
    Remove-Item "$env:APPDATA\Sector", "$env:LOCALAPPDATA\Sector" -Recurse -Force -ErrorAction SilentlyContinue
    [IO.File]::WriteAllText("$env:APPDATA\SplitScreen\config.json", '{"version":2,"language":"fr","gap":12,"wallpaper":{"enabled":true,"activeProfile":"x","profiles":[{"name":"x","surfaces":[{"source":"Color"}]}]}}')
    $before = "$env:LOCALAPPDATA\SplitScreen\logs\splitscreen.log"; $log = "$env:LOCALAPPDATA\Sector\logs\sector.log"
    New-Item $run -Force -ErrorAction SilentlyContinue | Out-Null
    Set-ItemProperty $run SplitScreen "`"$app`""
    $p = Start-Process $app '--install-admin-task' -PassThru -Wait
    $old = Start-Process $app -PassThru
    Test-Ok ($p.ExitCode -eq 0 -and (Wait-Until { (Test-Path $before) -and (Select-String $before -Pattern "Fond d'écran : 1 écran" -Encoding UTF8 -Quiet) } 40)) 'D : SplitScreen 1.7.0 tourne, tâche créée et fond posé'

    Copy-Item $Exe "$d\SplitScreen.update.exe"
    $ready = New-Object Threading.EventWaitHandle($false, 'ManualReset', 'Local\SplitScreen.UpdateReady') # comme PrepareAsync en 1.7.0
    $u = Start-Process "$d\SplitScreen.update.exe" "--apply-update `"$app`" --wait $($old.Id)" -PassThru
    Test-Ok $ready.WaitOne(30000) "D : Sector répond au signal qu'attend SplitScreen"
    $ready.Dispose()
    Start-Process $app '--exit' -Wait
    Test-Ok ($u.WaitForExit(90000) -and $u.ExitCode -eq 0) "D : l'échange se termine sans erreur [code $($u.ExitCode)]"
    Test-Ok ((Get-Item $app).VersionInfo.ProductName -eq 'Sector' -and (Get-Process SplitScreen -ErrorAction SilentlyContinue)) 'D : Sector tourne à la place de SplitScreen'
    Test-Ok (Wait-Until { -not (Test-Path "$d\SplitScreen.update.exe") -and -not (Test-Path "$d\SplitScreen.previous.exe") } 35) "D : fichiers de l'échange effacés"
    Test-Ok ((Get-Content "$env:APPDATA\Sector\config.json" -Raw -Encoding UTF8 | ConvertFrom-Json).gap -eq 12) 'D : réglages repris'
    $k = Get-ItemProperty $run
    Test-Ok ($k.Sector -eq "`"$app`" --startup" -and -not $k.SplitScreen) "D : démarrage avec Windows repris [$($k.Sector)]"
    Test-Ok (Wait-Until { (Get-ScheduledTask 'Sector (administrateur)' -ErrorAction SilentlyContinue) -and -not (Get-ScheduledTask 'SplitScreen (administrateur)' -ErrorAction SilentlyContinue) } 40) 'D : tâche administrateur reprise sous le nouveau nom'
    Test-Ok ((Select-String $log -Pattern "Fond d'écran : 1 écran" -Encoding UTF8 -Quiet) -and -not (Select-String $log -Pattern 'changé hors de' -Encoding UTF8 -Quiet)) 'D : Sector continue de gérer le fond posé par SplitScreen'
    if ($script:fails) { Get-Content $log -Encoding UTF8 -Tail 25 -ErrorAction SilentlyContinue }
    Get-Process SplitScreen*, Sector* -ErrorAction SilentlyContinue | Stop-Process -Force
}
else { "IGNORÉ D : passage de SplitScreen à Sector, $former absent" }

"mise à jour : $script:fails échec(s)"
exit [int]($script:fails -gt 0)
