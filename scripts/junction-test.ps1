<#
.SYNOPSIS
  Dossier piégé : lancé en administrateur, SplitScreen ne suit pas une jonction créée sans droits d'administrateur.
.DESCRIPTION
  Change le fond d'écran et écrit dans Program Files : refuse de tourner ailleurs que dans le bac à sable de test-vm.ps1.
.PARAMETER Exe
  SplitScreen.exe autonome.
#>
param($Exe)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Ce test ne tourne que dans le bac à sable : lancez scripts\test-vm.ps1.' }
$script:fails = 0
$d = Join-Path $env:TEMP 'jonction'; New-Item -ItemType Directory -Force $d | Out-Null
$log = "$d\logs\splitscreen.log"
function Test-Ok($ok, $what) { if ($ok) { "OK     $what" } else { "ÉCHEC  $what"; $script:fails++ } }
function Wait-Until([scriptblock]$cond, $sec = 10) { foreach ($i in 1..($sec * 5)) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 200 }; $false }
# Comme un programme ordinaire : jeton sans le groupe Administrateurs.
function Invoke-Basic($command) { & runas.exe /trustlevel:0x20000 $command | Out-Null }
function New-Junction($link, $target) {
    Set-Content "$d\lien.cmd" "@whoami /groups > `"$d\groupes.txt`"`r`n@mklink /J `"$link`" `"$target`"" -Encoding Default
    Invoke-Basic "cmd.exe /c $d\lien.cmd"
    if (-not (Wait-Until { Test-Path $link })) { throw "Jonction non créée : $link" }
}
function Start-App($config = "$d\config.json") {
    Remove-Item $log -ErrorAction SilentlyContinue
    $script:app = Start-Process $Exe "--config `"$config`" --log-dir `"$d\logs`" --verbose" -PassThru
}
function Stop-App { Get-Process SplitScreen* | Stop-Process -Force; Start-Sleep -Milliseconds 500 }
function Test-Log($pattern) { (Test-Path $log) -and (Select-String $log -Pattern $pattern -Encoding UTF8 -Quiet) }
$settled = "Fond d'écran : 1 écran|ERR  Fond d'écran"
function Set-Config($path) { [IO.File]::WriteAllText($path, '{"version":2,"language":"fr","wallpaper":{"enabled":true}}') }

Stop-App

# A : le dossier des fonds d'écran mène à un dossier protégé contenant un fichier au nom attendu
$protected = Join-Path $env:ProgramFiles 'Protege'; New-Item -ItemType Directory -Force $protected | Out-Null
$victim = Join-Path $protected ([Guid]::NewGuid().ToString('N') + '.png'); Set-Content $victim 'à garder'
Set-Config "$d\config.json"
New-Junction "$d\wallpaper" $protected
Test-Ok (Test-Path "$d\wallpaper\$(Split-Path $victim -Leaf)") 'A : préparation, la jonction mène au dossier protégé'
Set-Content "$d\ecrire.cmd" "@echo x > `"$protected\ecrit.txt`"`r`n@echo fini > `"$d\ecrire.txt`"" -Encoding Default
Invoke-Basic "cmd.exe /c $d\ecrire.cmd"; [void](Wait-Until { Test-Path "$d\ecrire.txt" })
Test-Ok ((Test-Path "$d\ecrire.txt") -and -not (Test-Path "$protected\ecrit.txt")) 'A : préparation, le créateur de la jonction ne peut pas écrire dans ce dossier'
Start-App
Test-Ok (Wait-Until { Test-Log $settled } 25) 'A : SplitScreen a essayé de changer le fond'
Start-Sleep -Seconds 1
Test-Ok (Test-Log 'admin=True') 'A : SplitScreen est en administrateur'
Test-Ok (Test-Path $victim) 'A : le fichier protégé est toujours là'
Test-Ok (@(Get-ChildItem $protected).Count -eq 1) "A : rien n'est écrit dans le dossier protégé [$((Get-ChildItem $protected).Name -join ', ')]"
Test-Ok (-not $app.HasExited) 'A : SplitScreen tourne toujours'
Stop-App

# B : même jonction créée par un administrateur : elle est suivie
[IO.Directory]::Delete("$d\wallpaper"); Remove-Item "$d\wallpaper-state.json" -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$d\autre" | Out-Null
cmd.exe /c mklink /J "$d\wallpaper" "$d\autre" | Out-Null
Start-App
Test-Ok ((Wait-Until { Test-Log $settled } 25) -and (Get-ChildItem "$d\autre" -Filter *.png)) "B : une jonction d'administrateur est suivie"
Stop-App

# C : le dossier des réglages passe par une jonction ordinaire
New-Item -ItemType Directory -Force "$d\vrai" | Out-Null; Set-Config "$d\vrai\config.json"
$before = Get-Content "$d\vrai\config.json" -Raw
New-Junction "$d\reglages" "$d\vrai"
Start-App "$d\reglages\config.json"
Test-Ok (Wait-Until { $app.Refresh(); $app.HasExited -or $app.MainWindowHandle -ne 0 } 15) 'C : SplitScreen répond'
Test-Ok (-not $app.HasExited -and $app.MainWindowTitle -eq 'SplitScreen' -and -not (Test-Path $log)) "C : un message explique l'arrêt [$($app.MainWindowTitle)]"
[void]$app.CloseMainWindow()
Test-Ok ($app.WaitForExit(5000) -and $app.ExitCode -eq 3) 'C : SplitScreen se ferme ensuite'
Test-Ok ((Get-Content "$d\vrai\config.json" -Raw) -eq $before -and @(Get-ChildItem "$d\vrai").Count -eq 1) 'C : les réglages sont intacts'
Stop-App

# D : sans droits d'administrateur, rien ne change
Remove-Item $log -ErrorAction SilentlyContinue
Invoke-Basic "$Exe --config $d\reglages\config.json --log-dir $d\logs"
Test-Ok ((Wait-Until { Test-Log $settled } 25) -and (Test-Log 'admin=False')) "D : sans droits d'administrateur, la jonction est suivie"
Stop-App

Test-Ok (-not (Test-Path "$env:TEMP\.net")) "l'exe n'extrait aucune bibliothèque dans un dossier modifiable"
Test-Ok (-not (Select-String "$d\groupes.txt" -Pattern 'S-1-5-32-544' | Where-Object Line -NotMatch 'deny|refus')) 'les jonctions A et C ont été créées sans droits'
if ($script:fails) { "$($script:fails) échec(s)"; if (Test-Path $log) { Get-Content $log -Encoding UTF8 -Tail 15 } }
exit $script:fails
