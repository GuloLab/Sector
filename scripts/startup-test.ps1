<#
.SYNOPSIS
  Fenêtre au lancement : ouverte par l'utilisateur, fermée au démarrage avec Windows ou en administrateur.
.DESCRIPTION
  Utilise les réglages par défaut, la clé Run, une tâche planifiée et Program Files : refuse de tourner ailleurs que dans
  le bac à sable de test-vm.ps1.
.PARAMETER Exe
  SplitScreen.exe autonome.
#>
param($Exe)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Ce test ne tourne que dans le bac à sable : lancez scripts\test-vm.ps1.' }
$script:fails = 0
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'; $task = 'SplitScreen (administrateur)'
$log = "$env:LOCALAPPDATA\SplitScreen\logs\splitscreen.log"; $config = "$env:APPDATA\SplitScreen\config.json"
function Test-Ok($ok, $what) { if ($ok) { "OK     $what" } else { "ÉCHEC  $what"; $script:fails++ } }
function Wait-Until([scriptblock]$cond, $sec = 10) { foreach ($i in 1..($sec * 5)) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 200 }; $false }
function Stop-App { Get-Process SplitScreen* | Stop-Process -Force; Start-Sleep -Milliseconds 500 }
function Get-Starts { if (Test-Path $log) { @(Select-String $log -Pattern 'Moteur démarré' -Encoding UTF8).Count } else { 0 } }
function Get-Title { (Get-Process SplitScreen | Where-Object MainWindowTitle -Like 'SplitScreen*' | Select-Object -First 1).MainWindowTitle }
# Démarre, attend le moteur, puis laisse à la fenêtre le temps de s'ouvrir ; vrai si elle est là.
function Test-Window([scriptblock]$start) {
    $before = Get-Starts; & $start
    if (-not (Wait-Until { (Get-Starts) -gt $before } 20)) { throw 'SplitScreen ne démarre pas' }
    Wait-Until { Get-Title } 4
}

Stop-App; Remove-Item "$env:APPDATA\SplitScreen" -Recurse -Force -ErrorAction SilentlyContinue
$dir = "$env:ProgramFiles\SplitScreen"; New-Item -ItemType Directory -Force $dir | Out-Null
$app = "$dir\SplitScreen.exe"; Copy-Item $Exe $app

Test-Ok (Test-Window { Start-Process $app }) "premier lancement : la fenêtre s'ouvre [$(Get-Title)]"
Stop-App
Set-ItemProperty $run SplitScreen "`"$app`"" # inscription d'une version antérieure
Test-Ok (Test-Window { Start-Process $app }) "lancement suivant : la fenêtre s'ouvre"
$value = (Get-ItemProperty $run).SplitScreen
Test-Ok ($value -eq "`"$app`" --startup") "ancienne inscription mise à jour [$value]"
Stop-App
Test-Ok (-not (Test-Window { Start-Process $app $value.Substring($app.Length + 3) })) 'démarrage avec Windows : pas de fenêtre'
Start-Process $app '--startup' -Wait
Test-Ok (-not (Get-Title)) 'second démarrage automatique : toujours pas de fenêtre'
Start-Process $app -Wait
Test-Ok (Wait-Until { Get-Title } 5) "relancé par l'utilisateur : la fenêtre s'ouvre"
Stop-App

[IO.File]::WriteAllText($config, '{"version":2,"language":"fr","startMinimized":false}')
Test-Ok (Test-Window { Start-Process $app '--startup' }) "réglage désactivé : la fenêtre s'ouvre au démarrage"
Stop-App
Remove-Item $config

$p = Start-Process $app '--install-admin-task' -PassThru -Wait
Test-Ok ($p.ExitCode -eq 0) "tâche d'administrateur créée [code $($p.ExitCode)]"
Test-Ok (-not (Test-Window { Start-ScheduledTask $task })) "démarrage en administrateur : pas de fenêtre"
Test-Ok ((Select-String $log -Pattern 'admin=(True|False)' -Encoding UTF8 | Select-Object -Last 1).Matches[0].Value -eq 'admin=True') 'démarrage en administrateur : droits obtenus'
Stop-App
Set-ScheduledTask $task -Action (New-ScheduledTaskAction -Execute $app) | Out-Null # tâche d'une version antérieure
Start-Process $app '--startup'
Test-Ok (Wait-Until { (Get-ScheduledTask $task).Actions[0].Arguments -eq '--startup' } 30) 'ancienne tâche mise à jour'
Stop-App
if ($script:fails -and (Test-Path $log)) { Get-Content $log -Encoding UTF8 -Tail 20 }
exit $script:fails
