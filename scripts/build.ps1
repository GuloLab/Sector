<#
.SYNOPSIS
  Compile, teste et publie SplitScreen en un exécutable autonome (win-x64, sans runtime .NET à installer).
.PARAMETER SkipTests
  Ne pas lancer les tests unitaires.
.PARAMETER Smoke
  Lancer aussi le test de fumée sur le bureau réel (manipule une fenêtre de test pendant ~25 s).
.EXAMPLE
  .\scripts\build.ps1            # tests + publication dans .\publish\SplitScreen.exe
#>
param([switch]$SkipTests, [switch]$Smoke)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if (Get-Process SplitScreen -ErrorAction SilentlyContinue) {
        Write-Warning 'SplitScreen est en cours d''exécution : fermez-le (menu Quitter ou « SplitScreen.exe --exit ») avant de publier.'
    }
    if (-not $SkipTests) {
        dotnet test tests/SplitScreen.Core.Tests -c Release --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw 'Tests unitaires en échec' }
    }
    dotnet publish src/SplitScreen.App -c Release -r win-x64 --self-contained true -o publish --nologo -v q `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw 'Publication en échec' }
    $exe = Join-Path $root 'publish\SplitScreen.exe'
    Write-Host ("Publié : {0} ({1:N1} Mo)" -f $exe, ((Get-Item $exe).Length / 1MB))
    if ($Smoke) {
        dotnet build src/SplitScreen.App -c Release --nologo -v q
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'smoke-test.ps1') -Exe $exe
        if ($LASTEXITCODE -ne 0) { throw 'Test de fumée en échec' }
    }
}
finally { Pop-Location }
