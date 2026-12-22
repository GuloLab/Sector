<#
.SYNOPSIS
  Compile, teste et publie SplitScreen en un exécutable autonome (win-x64, sans runtime .NET à installer).
.PARAMETER SkipTests
  Ne pas lancer les tests unitaires.
.PARAMETER Smoke
  Lancer aussi les tests sur bureau réel dans une VM invisible (Bac à sable Windows, ~1 min 30) : rien ne gêne le PC.
.PARAMETER Release
  Préparer une version à publier dans ce dossier, sans toucher à .\publish : le zip au nom attendu par la mise à jour
  automatique, et son empreinte. Refusé si la version, le journal ou le dépôt ne sont pas prêts.
.EXAMPLE
  .\scripts\build.ps1            # tests + publication dans .\publish\SplitScreen.exe
#>
param([switch]$SkipTests, [switch]$Smoke, [string]$Release)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $out = Join-Path $root 'publish'
    if ($Release) {
        $versions = @(foreach ($p in 'App', 'Desktop') { ([xml](Get-Content "src/SplitScreen.$p/SplitScreen.$p.csproj")).SelectSingleNode('//Version').InnerText } ) | Select-Object -Unique
        if (@($versions).Count -ne 1) { throw "Versions différentes entre Windows et Linux : $versions" }
        $title = Get-Content CHANGELOG.md -Encoding UTF8 | Where-Object { $_ -like '## *' } | Select-Object -First 1
        if ($title -notlike "## $versions — *") { throw "CHANGELOG.md commence par « $title », pas par la version $versions" }
        if (git tag -l "v$versions") { throw "L'étiquette v$versions existe déjà : changez de version" }
        if (git status --porcelain --untracked-files=no) { throw 'Modifications non commitées : l''exécutable porte le numéro du commit' }
        $out = (New-Item -ItemType Directory -Force (Join-Path $Release 'app')).FullName
    }
    elseif (Get-Process SplitScreen -ErrorAction SilentlyContinue) {
        Write-Warning 'SplitScreen est en cours d''exécution : fermez-le (menu Quitter ou « SplitScreen.exe --exit ») avant de publier.'
    }
    if (-not $SkipTests) {
        foreach ($projet in 'Core', 'Engine', 'App') {
            dotnet test "tests/SplitScreen.$projet.Tests" -c Release --nologo -v q
            if ($LASTEXITCODE -ne 0) { throw "Tests unitaires en échec ($projet)" }
        }
    }
    dotnet publish src/SplitScreen.App -c Release -r win-x64 --self-contained true -o $out --nologo -v q `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw 'Publication en échec' }
    $exe = Join-Path $out 'SplitScreen.exe'
    Write-Host ("Publié : {0} ({1:N1} Mo)" -f $exe, ((Get-Item $exe).Length / 1MB))
    if ($Release) {
        $zip = Join-Path $Release "SplitScreen-$versions-win-x64-portable.zip" # nom exigé par Updates.PackageOf
        Compress-Archive -Path $exe -DestinationPath $zip -Force
        Write-Host ("Zip : {0}`nVersion : {1}`nSHA256 : {2}" -f $zip, (Get-Item $exe).VersionInfo.ProductVersion, (Get-FileHash $zip -Algorithm SHA256).Hash)
    }
    if ($Smoke) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-vm.ps1') -Exe $exe
        if ($LASTEXITCODE -ne 0) { throw 'Tests sur bureau réel en échec' }
    }
}
finally { Pop-Location }
