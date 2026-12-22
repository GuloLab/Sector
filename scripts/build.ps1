<#
.SYNOPSIS
  Compile, teste et publie Sector en un exécutable autonome (win-x64, sans runtime .NET à installer).
.PARAMETER SkipTests
  Ne pas lancer les tests unitaires.
.PARAMETER Smoke
  Lancer aussi les tests sur bureau réel dans une VM invisible (Bac à sable Windows, ~1 min 30) : rien ne gêne le PC.
.PARAMETER Release
  Préparer une version à publier dans ce dossier, sans toucher à .\publish : le zip au nom attendu par la mise à jour
  automatique, le même au nom qu'attendent les versions 1.5.0 à 1.7.0 (SplitScreen), et leurs empreintes. Refusé si la version, le journal ou le dépôt ne sont pas prêts.
.EXAMPLE
  .\scripts\build.ps1            # tests + publication dans .\publish\Sector.exe
#>
param([switch]$SkipTests, [switch]$Smoke, [string]$Release)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $out = Join-Path $root 'publish'
    if ($Release) {
        $versions = @(foreach ($p in 'App', 'Desktop') { ([xml](Get-Content "src/Sector.$p/Sector.$p.csproj")).SelectSingleNode('//Version').InnerText } ) | Select-Object -Unique
        if (@($versions).Count -ne 1) { throw "Versions différentes entre Windows et Linux : $versions" }
        $title = Get-Content CHANGELOG.md -Encoding UTF8 | Where-Object { $_ -like '## *' } | Select-Object -First 1
        if ($title -notlike "## $versions — *") { throw "CHANGELOG.md commence par « $title », pas par la version $versions" }
        if (git tag -l "v$versions") { throw "L'étiquette v$versions existe déjà : changez de version" }
        if (git status --porcelain --untracked-files=no) { throw 'Modifications non commitées : l''exécutable porte le numéro du commit' }
        $out = (New-Item -ItemType Directory -Force (Join-Path $Release 'app')).FullName
    }
    elseif (Get-Process Sector -ErrorAction SilentlyContinue) {
        Write-Warning 'Sector est en cours d''exécution : fermez-le (menu Quitter ou « Sector.exe --exit ») avant de publier.'
    }
    if (-not $SkipTests) {
        foreach ($projet in 'Core', 'Engine', 'App') {
            dotnet test "tests/Sector.$projet.Tests" -c Release --nologo -v q
            if ($LASTEXITCODE -ne 0) { throw "Tests unitaires en échec ($projet)" }
        }
    }
    dotnet publish src/Sector.App -c Release -r win-x64 --self-contained true -o $out --nologo -v q `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw 'Publication en échec' }
    $exe = Join-Path $out 'Sector.exe'
    Write-Host ("Publié : {0} ({1:N1} Mo)" -f $exe, ((Get-Item $exe).Length / 1MB))
    if ($Release) {
        Write-Host "Version : $((Get-Item $exe).VersionInfo.ProductVersion)"
        # Noms du zip et du fichier exigés par Updates.PackageOf et ExeSwap.Extract ; jusqu'à la 1.7.0, c'était SplitScreen.
        foreach ($name in 'Sector', 'SplitScreen') {
            $file = Join-Path (New-Item -ItemType Directory -Force (Join-Path $Release "zip-$name")) "$name.exe"
            Copy-Item $exe $file
            $zip = Join-Path $Release "$name-$versions-win-x64-portable.zip"
            Compress-Archive -Path $file -DestinationPath $zip -Force
            Write-Host ("Zip : {0}`nSHA256 : {1}" -f $zip, (Get-FileHash $zip -Algorithm SHA256).Hash)
        }
    }
    if ($Smoke) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-vm.ps1') -Exe $exe
        if ($LASTEXITCODE -ne 0) { throw 'Tests sur bureau réel en échec' }
    }
}
finally { Pop-Location }
