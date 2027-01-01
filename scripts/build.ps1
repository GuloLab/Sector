<#
.SYNOPSIS
  Compile, teste et publie Sector en Rust (exécutable natif autonome win-x64, sans runtime .NET ni CRT externe).
.PARAMETER SkipTests
  Ne pas lancer clippy ni les tests unitaires.
.PARAMETER Installer
  Compiler aussi l'installeur Windows (Inno Setup) dans .\target\installer\ (automatique avec -Release).
.PARAMETER OutDir
  Dossier de sortie hors -Release (par défaut : .\publish). Ne modifie jamais .\publish si un autre dossier est fourni.
.PARAMETER Smoke
  Lancer aussi les tests sur bureau réel dans une VM invisible (Bac à sable Windows) : rien ne gêne le PC.
.PARAMETER Release
  Préparer une version à publier dans ce dossier, sans toucher à .\publish : les deux zips portables
  (Sector et SplitScreen pour la compatibilité 1.5.0–1.7.0), l'installeur Inno Setup et leurs empreintes SHA256.
  Refusé si la version, le journal ou le dépôt ne sont pas prêts.
.EXAMPLE
  .\scripts\build.ps1            # clippy + tests + publication dans .\publish\Sector.exe
  .\scripts\build.ps1 -Installer # idem + Sector-<ver>-win-x64-setup.exe
#>
param(
    [switch]$SkipTests,
    [switch]$Installer,
    [switch]$Smoke,
    [string]$OutDir,
    [string]$Release
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$env:PATH = "$env:USERPROFILE\.cargo\bin;$env:PATH"

function Find-Iscc {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) { return $c }
    }
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

function Get-WorkspaceVersion {
    $cargo = Get-Content (Join-Path $root 'Cargo.toml') -Encoding UTF8
    $inPkg = $false
    foreach ($line in $cargo) {
        if ($line -match '^\s*\[workspace\.package\]\s*$') { $inPkg = $true; continue }
        if ($inPkg -and $line -match '^\s*\[') { break }
        if ($inPkg -and $line -match '^\s*version\s*=\s*"([^"]+)"') { return $Matches[1] }
    }
    throw 'Version introuvable dans Cargo.toml ([workspace.package])'
}

Push-Location $root
try {
    $version = Get-WorkspaceVersion
    $out = if ($OutDir) { (New-Item -ItemType Directory -Force $OutDir).FullName } else { Join-Path $root 'publish' }
    if ($Release) {
        $title = Get-Content CHANGELOG.md -Encoding UTF8 | Where-Object { $_ -like '## *' } | Select-Object -First 1
        if ($title -notlike "## $version — *") { throw "CHANGELOG.md commence par « $title », pas par la version $version" }
        if (git tag -l "v$version") { throw "L'étiquette v$version existe déjà : changez de version" }
        if (git status --porcelain --untracked-files=no) { throw 'Modifications non commitées : l''exécutable porte le numéro du commit' }
        $out = (New-Item -ItemType Directory -Force (Join-Path $Release 'app')).FullName
    }
    elseif (-not $OutDir -and (Get-Process Sector -ErrorAction SilentlyContinue)) {
        Write-Warning 'Sector est en cours d''exécution : fermez-le (menu Quitter ou « Sector.exe --exit ») avant de publier.'
    }

    if (-not $SkipTests) {
        cargo clippy --workspace --all-targets -- -D warnings
        if ($LASTEXITCODE -ne 0) { throw 'Clippy en échec' }
        cargo test --workspace
        if ($LASTEXITCODE -ne 0) { throw 'Tests unitaires en échec' }
    }

    cargo build --release -p sector
    if ($LASTEXITCODE -ne 0) { throw 'Compilation release en échec' }

    $builtExe = Join-Path $root 'target\release\Sector.exe'
    New-Item -ItemType Directory -Force $out | Out-Null
    $exe = Join-Path $out 'Sector.exe'
    Copy-Item $builtExe $exe -Force
    Write-Host ("Publié : {0} ({1:N2} Mio)" -f $exe, ((Get-Item $exe).Length / 1MB))

    $setup = $null
    if ($Installer -or $Release) {
        $iscc = Find-Iscc
        if (-not $iscc) { throw 'Inno Setup (ISCC.exe) introuvable.' }
        $installerDir = if ($Release) { (New-Item -ItemType Directory -Force $Release).FullName } else { (New-Item -ItemType Directory -Force (Join-Path $root 'target\installer')).FullName }
        & $iscc "/DMyAppVersion=$version" "/DMyAppExe=$exe" "/DMyOutputDir=$installerDir" (Join-Path $root 'installer\sector.iss')
        if ($LASTEXITCODE -ne 0) { throw 'Compilation de l''installeur Inno Setup en échec' }
        $setup = Join-Path $installerDir "Sector-$version-win-x64-setup.exe"
        Write-Host ("Installeur : {0} ({1:N2} Mio)`nSHA256 : {2}" -f $setup, ((Get-Item $setup).Length / 1MB), (Get-FileHash $setup -Algorithm SHA256).Hash)
    }

    if ($Release) {
        Write-Host "Version : $((Get-Item $exe).VersionInfo.ProductVersion)"
        # Noms du zip et du fichier exigés par Updates.PackageOf et ExeSwap.Extract ; jusqu'à la 1.7.0, c'était SplitScreen.
        foreach ($name in 'Sector', 'SplitScreen') {
            $file = Join-Path (New-Item -ItemType Directory -Force (Join-Path $Release "zip-$name")) "$name.exe"
            Copy-Item $exe $file -Force
            $zip = Join-Path $Release "$name-$version-win-x64-portable.zip"
            Compress-Archive -Path $file -DestinationPath $zip -Force
            Write-Host ("Zip : {0}`nSHA256 : {1}" -f $zip, (Get-FileHash $zip -Algorithm SHA256).Hash)
        }
    }

    if ($Smoke) {
        $vmArgs = @{ Exe = $exe }
        if ($setup) { $vmArgs.Setup = $setup }
        & (Join-Path $PSScriptRoot 'test-vm.ps1') @vmArgs
        if ($LASTEXITCODE -ne 0) { throw 'Tests sur bureau réel en échec' }
    }
}
finally { Pop-Location }
