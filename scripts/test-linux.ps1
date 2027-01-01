<#
.SYNOPSIS
  Lance les tests Linux de l'intégration continue sur ce PC, dans WSL : X11 (openbox, xfwm4), KDE Plasma 6 et GNOME.
.DESCRIPTION
  L'application réelle tourne dans des sessions graphiques invisibles : rien ne s'affiche et rien ne gêne le PC.
  Prérequis : la distribution WSL « SplitScreen-L1 », qui contient des Ubuntu plus récents, installés par debootstrap :
  /opt/resolute (26.04 : X11, KWin 6, GNOME 50) et, facultatif, /opt/stonking (26.10 : GNOME 51). Pour les recréer :
  debootstrap --variant=minbase --components=main,universe resolute /opt/resolute http://archive.ubuntu.com/ubuntu
  puis, dedans, apt-get install avec les paquets de .github/workflows/ci.yml, plus python3 et libicu-dev.
.PARAMETER Only
  Tests à lancer : x11-openbox, x11-xfwm4, kwin, gnome, gnome51 (tous par défaut).
.PARAMETER Out
  Dossier des journaux (par défaut : un dossier temporaire).
.EXAMPLE
  .\scripts\test-linux.ps1 -Only x11-openbox,gnome
#>
param(
    [ValidateSet('x11-openbox', 'x11-xfwm4', 'kwin', 'gnome', 'gnome51')]
    [string[]]$Only = @('x11-openbox', 'x11-xfwm4', 'kwin', 'gnome', 'gnome51'),
    [string]$Exe,
    [string]$Out = (Join-Path ([IO.Path]::GetTempPath()) ('sector-linux-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)))
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$env:WSL_UTF8 = '1'
if ((wsl.exe -l -q) -notcontains 'SplitScreen-L1') { throw 'Distribution WSL « SplitScreen-L1 » absente (voir Get-Help).' }
$null = New-Item -ItemType Directory -Force $Out
$Out = (Resolve-Path $Out).ProviderPath
$appDir = New-Item -ItemType Directory -Force (Join-Path $Out 'app')
if ($Exe) {
    Copy-Item $Exe (Join-Path $appDir 'Sector') -Force
} else {
    $env:CARGO_TARGET_DIR = '/tmp/sector-linux-target'
    wsl.exe -d SplitScreen-L1 -- env CARGO_TARGET_DIR=/tmp/sector-linux-target cargo build --release -p sector --manifest-path ((wsl.exe -d SplitScreen-L1 -- wslpath $root.Replace('\', '/')) + '/Cargo.toml')
    if ($LASTEXITCODE -ne 0) { throw 'Compilation Linux Rust en échec' }
    wsl.exe -d SplitScreen-L1 -- cp /tmp/sector-linux-target/release/Sector ((wsl.exe -d SplitScreen-L1 -- wslpath $appDir.FullName.Replace('\', '/')) + '/Sector')
    if ($LASTEXITCODE -ne 0) { throw 'Copie du binaire Linux en échec' }
}

# Lancé par « unshare -m » : les montages disparaissent avec lui, même interrompu.
$bash = @'
repo=$(wslpath "$1"); out=$(wslpath "$2"); shift 2
prepare() {
  [ -x $1/usr/bin/python3 ] || return 1
  mount -t proc proc $1/proc; mount -t sysfs sys $1/sys; mount --rbind /dev $1/dev
  mount -t tmpfs tmp $1/tmp; mkdir -p $1/mnt/repo; mount --bind "$repo" $1/mnt/repo
  app=$(mktemp -d $1/opt/essai-XXXXXX); cp -r "$out/app/." $app; chmod +x $app/Sector
}
launch() { # nom, système, script, arguments
  local name=$1 app=$2 in=$3; shift 3
  timeout 300 chroot $in python3 -u /mnt/repo/scripts/$1 ${app#$in} "${@:2}" > "$out/$name.txt" 2>&1; echo $? > "$out/$name.code"
}
for t in "$@"; do case $t in gnome51) new=1;; *) lts=1;; esac; done
if [ "$lts" ]; then prepare /opt/resolute && a=$app || { echo '/opt/resolute absent (voir Get-Help).'; exit 1; }; fi
if [ "$new" ]; then prepare /opt/stonking && b=$app || echo 'gnome51 ignoré : /opt/stonking absent.'; fi
trap 'rm -rf $a $b' EXIT
for t in "$@"; do
  case $t in
    x11-*) launch $t $a /opt/resolute x11-test.py ${t#x11-} & ;;
    kwin) launch $t $a /opt/resolute kwin-test.py & ;;
    gnome) launch $t $a /opt/resolute gnome-test.py & ;;
    gnome51) [ "$b" ] && launch $t $b /opt/stonking gnome-test.py & ;;
  esac
done
wait
'@
$script = Join-Path $Out 'tests.sh'
[IO.File]::WriteAllText($script, $bash.Replace("`r", ''))
$linux = { param($path) (wsl.exe -d SplitScreen-L1 -- wslpath $path.Replace('\', '/')) }
wsl.exe -d SplitScreen-L1 -u root -- unshare -m bash (& $linux $script) $root.Replace('\', '/') $Out.Replace('\', '/') @Only
$ready = $LASTEXITCODE -eq 0
Remove-Item (Join-Path $Out 'app') -Recurse -Force

$failed = 0
foreach ($test in $Only) {
    $log = Join-Path $Out "$test.txt"
    if (-not (Test-Path $log)) { continue }
    $lines = Get-Content $log -Encoding UTF8
    $code = [int](Get-Content (Join-Path $Out "$test.code"))
    '{0,-12} {1} : {2} contrôles réussis' -f $test, $(if ($code) { "ÉCHEC (code $code)" } else { 'OK' }), @($lines -match '^OK').Count
    if ($code) { $failed++; 
        $why = @($lines -cmatch '^ÉCHEC|^\w*(Error|Exception)\b')
        if (-not $why) { $why = $lines | Select-Object -Last 20 }
        $why | ForEach-Object { "    $_" }
    }
}
"Journaux : $Out"
if (-not $ready -or $failed) { exit 1 }
