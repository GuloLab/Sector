<#
.SYNOPSIS
  Mise à jour réelle de SplitScreen, sans réseau : échange réussi, échange impossible, nouvelle version qui ne démarre pas.
.DESCRIPTION
  Le téléchargement est remplacé par une copie de l'exe en SplitScreen.update.exe ; tout le reste est le vrai code
  (Updater.Apply, AfterUpdate, CleanUp). Écrit dans le registre de la machine et arrête tous les SplitScreen : refuse de
  tourner ailleurs que dans le bac à sable de test-vm.ps1. Durée ≈ 30 s.
.PARAMETER Exe
  SplitScreen.exe autonome, version 1.5.0 ou plus.
#>
param($Exe)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Ce test ne tourne que dans le bac à sable : lancez scripts\test-vm.ps1.' }
$script:fails = 0
$ifeo = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\SplitScreen.exe'
function Test-Ok($ok, $what) { if ($ok) { "OK     $what" } else { "ÉCHEC  $what"; $script:fails++ } }
function New-Case($name) {
    $d = Join-Path $env:TEMP "maj-$name"; New-Item -ItemType Directory -Force $d | Out-Null
    Copy-Item $Exe "$d\SplitScreen.exe"
    '{"version":2,"language":"fr","defaultLayoutId":"grid2x2"}' | Set-Content "$d\c.json" -Encoding UTF8
    $d
}
function Start-Old($d) {
    $p = Start-Process "$d\SplitScreen.exe" "--config `"$d\c.json`" --log-dir `"$d`"" -PassThru
    foreach ($i in 1..100) { Start-Sleep -Milliseconds 100; if ((Test-Path "$d\splitscreen.log") -and (Select-String "$d\splitscreen.log" -Pattern 'Démarrage' -Encoding UTF8 -Quiet)) { break } }
    Start-Sleep -Seconds 2
    $p
}
function Start-Update($d, $old) {
    Copy-Item "$d\SplitScreen.exe" "$d\SplitScreen.update.exe"
    $ready = New-Object Threading.EventWaitHandle($false, 'ManualReset', 'Local\SplitScreen.UpdateReady')
    $lock = [IO.File]::Open("$d\SplitScreen.update.exe", 'Open', 'Read', 'Read')
    $u = Start-Process "$d\SplitScreen.update.exe" "--apply-update `"$d\SplitScreen.exe`" --wait $($old.Id) --config `"$d\c.json`" --log-dir `"$d`"" -PassThru
    $ok = $ready.WaitOne(30000)
    $lock.Dispose(); $ready.Dispose()
    @{ U = $u; Ready = $ok }
}
function Get-App($d, $flag) {
    Get-CimInstance Win32_Process -Filter "Name = 'SplitScreen.exe'" | Where-Object { $_.ExecutablePath -eq "$d\SplitScreen.exe" -and $_.CommandLine -like "*$flag*" }
}
function Wait-Until([scriptblock]$cond, $sec) { foreach ($i in 1..($sec * 4)) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 250 }; $false }
function Stop-App($d) {
    Start-Process "$d\SplitScreen.exe" "--config `"$d\c.json`" --exit" -Wait
    if (-not (Wait-Until { -not (Get-Process SplitScreen* -ErrorAction SilentlyContinue) } 10)) { Get-Process SplitScreen* -ErrorAction SilentlyContinue | Stop-Process -Force }
}
function Show-Log($d) { if ($script:fails) { "    journal $d :"; Get-Content "$d\splitscreen.log" -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -Last 12 | ForEach-Object { "    | $_" } } }
$size = (Get-Item $Exe).Length

# A : mise à jour réussie
$d = New-Case a
$old = Start-Old $d
$r = Start-Update $d $old
Test-Ok $r.Ready 'A : la nouvelle version démarre (fichier tenu ouvert) et se signale'
Start-Process "$d\SplitScreen.exe" "--config `"$d\c.json`" --exit" -Wait # l'ancienne se ferme, comme après PrepareAsync
Test-Ok ($r.U.WaitForExit(90000) -and $r.U.ExitCode -eq 0) "A : l'échange se termine sans erreur [code $($r.U.ExitCode)]"
Test-Ok ($old.HasExited) "A : l'ancienne version est fermée"
Test-Ok ([bool](Get-App $d '--updated')) 'A : SplitScreen.exe relancé avec --updated'
Test-Ok (Wait-Until { -not (Test-Path "$d\SplitScreen.update.exe") -and -not (Test-Path "$d\SplitScreen.previous.exe") } 35) 'A : fichiers de l''échange effacés'
Test-Ok ((Get-Item "$d\SplitScreen.exe").Length -eq $size) 'A : SplitScreen.exe en place et complet'
Show-Log $d
Stop-App $d

# B : échange impossible (fichier de l'ancienne version verrouillé) : l'ancienne reste et se relance
$d = New-Case b
$old = Start-Old $d
$block = [IO.File]::Open("$d\SplitScreen.previous.exe", 'Create', 'ReadWrite', 'None')
$r = Start-Update $d $old
Test-Ok $r.Ready 'B : la nouvelle version démarre et se signale'
Start-Process "$d\SplitScreen.exe" "--config `"$d\c.json`" --exit" -Wait
Test-Ok ($r.U.WaitForExit(60000) -and $r.U.ExitCode -eq 1) "B : l'échange échoue proprement [code $($r.U.ExitCode)]"
Test-Ok ([bool](Get-App $d '--update-failed')) 'B : ancienne version relancée avec --update-failed'
Test-Ok ((Get-Item "$d\SplitScreen.exe").Length -eq $size) 'B : SplitScreen.exe intact'
$block.Dispose()
Test-Ok (Wait-Until { -not (Test-Path "$d\SplitScreen.update.exe") -and -not (Test-Path "$d\SplitScreen.previous.exe") } 35) 'B : fichiers de l''échange effacés une fois libérés'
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
Test-Ok ((Test-Path "$d\SplitScreen.exe") -and -not (Test-Path "$d\SplitScreen.previous.exe")) 'C : ancienne version remise à sa place'
Test-Ok (Select-String "$d\splitscreen.log" -Pattern "retour à l'ancienne" -Encoding UTF8 -Quiet) 'C : retour en arrière consigné dans le journal'
Show-Log $d
Get-Process SplitScreen* -ErrorAction SilentlyContinue | Stop-Process -Force

"mise à jour : $script:fails échec(s)"
exit [int]($script:fails -gt 0)
