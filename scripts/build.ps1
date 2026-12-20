<#
.SYNOPSIS
  Compile, teste et publie SplitScreen en un exécutable autonome (win-x64, sans runtime .NET à installer).
.PARAMETER SkipTests
  Ne pas lancer les tests unitaires.
.PARAMETER Smoke
  Lancer aussi les tests sur bureau réel dans une VM invisible (Bac à sable Windows, ~1 min 30) : rien ne gêne le PC.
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
        foreach ($projet in 'Core', 'Engine') {
            dotnet test "tests/SplitScreen.$projet.Tests" -c Release --nologo -v q
            if ($LASTEXITCODE -ne 0) { throw "Tests unitaires en échec ($projet)" }
        }
    }
    dotnet publish src/SplitScreen.App -c Release -r win-x64 --self-contained true -o publish --nologo -v q `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw 'Publication en échec' }
    $exe = Join-Path $root 'publish\SplitScreen.exe'
    Write-Host ("Publié : {0} ({1:N1} Mo)" -f $exe, ((Get-Item $exe).Length / 1MB))
    if ($Smoke) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-vm.ps1') -Exe $exe
        if ($LASTEXITCODE -ne 0) { throw 'Tests sur bureau réel en échec' }
    }
}
finally { Pop-Location }
