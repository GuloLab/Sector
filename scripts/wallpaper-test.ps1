<#
.SYNOPSIS
  Fonds d'écran réels : activer, composer, changer d'image, céder devant un changement extérieur, rétablir l'état d'origine.
.DESCRIPTION
  Change le fond d'écran et arrête tous les SplitScreen : refuse de tourner ailleurs que dans le bac à sable de
  test-vm.ps1, qui n'a qu'un écran. Durée ≈ 2 min, dont une au plus à attendre l'heure du diaporama.
.PARAMETER Exe
  SplitScreen.exe autonome.
#>
param($Exe)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Ce test ne tourne que dans le bac à sable : lancez scripts\test-vm.ps1.' }
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDesktopWallpaper {
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string m, [MarshalAs(UnmanagedType.LPWStr)] string f);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string m);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint i);
    uint GetMonitorDevicePathCount(); long GetMonitorRECT();
    void SetBackgroundColor(uint c); uint GetBackgroundColor(); void SetPosition(int p); int GetPosition();
    void SetSlideshow([MarshalAs(UnmanagedType.IUnknown)] object items); [return: MarshalAs(UnmanagedType.IUnknown)] object GetSlideshow();
    void SetSlideshowOptions(int o, uint t); void GetSlideshowOptions(out int o, out uint t); void Advance(); int GetStatus();
}
public static class Desk {
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHCreateItemFromParsingName(string p, IntPtr c, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    [DllImport("shell32.dll", PreserveSig = false)] static extern void SHCreateShellItemArrayFromShellItem([MarshalAs(UnmanagedType.IUnknown)] object i, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfo(int a, int p, string v, int f);
    static IDesktopWallpaper D() { return (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"))); }
    public static void Set(string f, int position) { var d = D(); d.SetWallpaper(d.GetMonitorDevicePathAt(0), f); d.SetPosition(position); } // dans cet ordre : quitter « Windows à la une » remet la position
    public static string Get() { var d = D(); return d.GetWallpaper(d.GetMonitorDevicePathAt(0)); }
    public static int Position() { return D().GetPosition(); }
    public static uint Color() { return D().GetBackgroundColor(); }
    public static void Solid(uint c) { D().SetBackgroundColor(c); SystemParametersInfo(0x14, 0, "", 3); }
    public static void SetColor(uint c) { D().SetBackgroundColor(c); }
    public static void Slideshow(string folder, uint tick) {
        Guid a = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), b = new Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"); object i, r;
        SHCreateItemFromParsingName(folder, IntPtr.Zero, ref a, out i); SHCreateShellItemArrayFromShellItem(i, ref b, out r); D().SetSlideshow(r); D().SetSlideshowOptions(1, tick); }
    public static string SlideshowState() { int o; uint t; D().GetSlideshowOptions(out o, out t); return D().GetStatus() + "/" + o + "/" + t; }
}
'@
$script:fails = 0
$screen = [Windows.Forms.Screen]::PrimaryScreen.Bounds
$d = Join-Path $env:TEMP 'fonds'; New-Item -ItemType Directory -Force "$d\diapo" | Out-Null
$log = "$d\logs\splitscreen.log"
function Test-Ok($ok, $what) { if ($ok) { "OK     $what" } else { "ÉCHEC  $what"; $script:fails++ } }
function Wait-Until([scriptblock]$cond, $sec = 10) { foreach ($i in 1..($sec * 5)) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 200 }; $false }
function New-Photo($path, $left, $right) {
    $b = New-Object Drawing.Bitmap 1200, 400; $g = [Drawing.Graphics]::FromImage($b)
    $g.Clear($right); $g.FillRectangle((New-Object Drawing.SolidBrush $left), 0, 0, 600, 400); $g.Dispose(); $b.Save($path); $b.Dispose()
}
# Trois points du bureau : tout en haut, puis à gauche et à droite du milieu ; jamais sur la limite entre deux couleurs.
function Get-Desktop {
    $out = foreach ($p in @(0.3, 0.02), @(0.4, 0.5), @(0.8, 0.5)) {
        $b = New-Object Drawing.Bitmap 1, 1; $g = [Drawing.Graphics]::FromImage($b)
        $g.CopyFromScreen([int]($screen.Width * $p[0]), [int]($screen.Height * $p[1]), 0, 0, $b.Size); $g.Dispose()
        '{0:X6}' -f ($b.GetPixel(0, 0).ToArgb() -band 0xFFFFFF); $b.Dispose()
    }
    $out -join ' '
}
function Wait-Desktop($expected) { $script:seen = ''; [void](Wait-Until { $script:seen = Get-Desktop; $script:seen -eq $expected } 6); $script:seen -eq $expected }
function Get-Done { if (Test-Path $log) { @(Select-String $log -Pattern "Fond d'écran : 1 écran|Fond d'écran d'origine rétabli" -Encoding UTF8).Count } else { 0 } }
function Start-App([scriptblock]$edit) {
    $c = Get-Content "$d\config.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    & $edit $c
    [IO.File]::WriteAllText("$d\config.json", ($c | ConvertTo-Json -Depth 20))
    $before = Get-Done
    $script:app = Start-Process $Exe "--config `"$d\config.json`" --log-dir `"$d\logs`"" -PassThru
    if (-not (Wait-Until { (Get-Done) -gt $before } 25)) { "ÉCHEC  aucune mise à jour du fond en 25 s"; $script:fails++ }
}
# Processeur consommé en 5 s sans rien faire, et mémoire propre au processus.
function Get-Rest {
    Start-Sleep -Seconds 3; $script:app.Refresh(); $before = $script:app.TotalProcessorTime
    Start-Sleep -Seconds 5; $script:app.Refresh()
    [pscustomobject]@{ Cpu = [int]($script:app.TotalProcessorTime - $before).TotalMilliseconds; Memory = [int]($script:app.PrivateMemorySize64 / 1MB) }
}
function Stop-App {
    Start-Process $Exe "--config `"$d\config.json`" --exit" -Wait
    if (-not $script:app.WaitForExit(8000)) { $script:app.Kill() }
}

Get-Process SplitScreen* -ErrorAction SilentlyContinue | Stop-Process -Force
(New-Object -ComObject Shell.Application).MinimizeAll()
[IO.File]::WriteAllText("$d\config.json", '{"version":2,"language":"fr","wallpaper":{"enabled":false}}')
$red = [Drawing.Color]::FromArgb(200, 30, 40); $blue = [Drawing.Color]::FromArgb(20, 60, 180); $gold = [Drawing.Color]::FromArgb(210, 170, 20)
New-Photo "$d\photo.png" $red $blue; New-Photo "$d\autre.png" $gold $gold; Copy-Item "$d\photo.png", "$d\autre.png" "$d\diapo"

# A : image « Ajuster » sur fond vert ; activer ne doit rien changer à l'écran
[Desk]::SetColor(0x00339944); [Desk]::Set("$d\photo.png", 3)
$fitted = '449933 C81E28 143CB4'
Test-Ok (Wait-Desktop $fitted) "A : préparation, image entière sur fond vert [$seen]"
Start-App { param($c) $c.wallpaper.enabled = $true }
Test-Ok ([Desk]::Get() -like "$d\wallpaper\*.png") "A : Windows affiche l'image composée [$([Desk]::Get())]"
$b = [Drawing.Image]::FromFile([Desk]::Get()); $size = $b.Size; $b.Dispose()
Test-Ok ($size -eq $screen.Size) "A : image à la taille de l'écran [$size]"
Start-Sleep -Seconds 2
Test-Ok (Wait-Desktop $fitted) "A : l'écran n'a pas changé [$seen]"
Stop-App
Test-Ok ([Desk]::Get() -like "$d\wallpaper\*.png") "A : le fond reste après la fermeture"

# B : autre ajustement
Start-App { param($c) $c.wallpaper.profiles[0].surfaces[0].fit = 'Stretch' }
Test-Ok (Wait-Desktop 'C81E28 C81E28 143CB4') "B : image étirée sur tout l'écran [$seen]"
Test-Ok (@(Get-ChildItem "$d\wallpaper" -Filter *.png | Where-Object Name -NotLike 'origine-*').Count -eq 1) "B : l'ancienne image composée est effacée"
Stop-App

# C : désactiver, l'image d'origine ayant été effacée entre-temps
Remove-Item "$d\photo.png"
Start-App { param($c) $c.wallpaper.enabled = $false }
Test-Ok (Wait-Desktop $fitted) "C : fond d'origine rétabli malgré le fichier effacé [$seen]"
Test-Ok ([Desk]::Position() -eq 3 -and [Desk]::Color() -eq 0x00339944) "C : position et couleur rétablies"
Test-Ok (-not (Test-Path "$d\wallpaper-state.json")) "C : plus rien à rétablir"
$idle = Get-Rest
Stop-App

# D : changement extérieur, puis désactivation
New-Photo "$d\photo.png" $red $blue # effacée en C, encore utilisée par le profil
Start-App { param($c) $c.wallpaper.enabled = $true }
[Desk]::Set("$d\autre.png", 4)
Test-Ok (Wait-Until { Select-String $log -Pattern 'changé hors de SplitScreen' -Encoding UTF8 -Quiet } 5) "D : le changement extérieur est remarqué"
Stop-App
Start-App { param($c) $c.wallpaper.enabled = $false }
Test-Ok ([Desk]::Get() -eq "$d\autre.png") "D : l'image choisie dans Windows est gardée [$([Desk]::Get())]"
Stop-App

# E : diaporama de Windows, dont l'état change environ 0,3 s après l'appel
[Desk]::Slideshow("$d\diapo", 600000); Start-Sleep -Seconds 1
$show = [Desk]::SlideshowState()
Start-App { param($c) $c.wallpaper.enabled = $true }
Test-Ok (Wait-Until { [Desk]::SlideshowState() -like '1/*' } 3) "E : le diaporama est suspendu [$([Desk]::SlideshowState())]"
Stop-App
Start-App { param($c) $c.wallpaper.enabled = $false }
Test-Ok (Wait-Until { [Desk]::SlideshowState() -eq $show } 3) "E : diaporama rétabli [$([Desk]::SlideshowState())]"
Stop-App

# F : couleur unie
[Desk]::Solid(0x00804020)
Test-Ok (Wait-Desktop '204080 204080 204080') "F : préparation, couleur unie [$seen]"
Start-App { param($c) $c.wallpaper.enabled = $true; $c.wallpaper.profiles = @() }
Test-Ok (Wait-Desktop '204080 204080 204080') "F : la couleur est reprise [$seen]"
Stop-App
Start-App { param($c) $c.wallpaper.enabled = $false }
Test-Ok ((Wait-Desktop '204080 204080 204080') -and [Desk]::Get() -eq '') "F : couleur unie rétablie, sans image [$seen] [$([Desk]::Get())]"
Stop-App

# G : diaporama ; une image de plus à chaque démarrage, puis à l'heure dite
Start-App {
    param($c)
    $c.wallpaper = @{ enabled = $true; activeProfile = 'x'; profiles = @(@{ name = 'x'; surfaces = @(@{
        source = 'Image'; files = @("$d\photo.png", "$d\autre.png"); fit = 'Stretch'; perZone = $false; adjust = @{ darken = 0 }; slideshow = @{ order = 'Name'; at = ''; atStart = $true; pauseBattery = $false } }) }) }
}
Test-Ok (Wait-Desktop 'C81E28 C81E28 143CB4') "G : première image [$seen]"
Stop-App
$soon = (Get-Date).AddSeconds(75)
Start-App { param($c) $c.wallpaper.profiles[0].surfaces[0].slideshow.at = $soon.ToString('HH:mm') }
Test-Ok (Wait-Desktop 'D2AA14 D2AA14 D2AA14') "G : image suivante au démarrage [$seen]"
Test-Ok (Wait-Until { (Get-Desktop) -eq 'C81E28 C81E28 143CB4' } 90) "G : image changée à l'heure dite, revenue au début de la liste"
Test-Ok ((Get-Date).ToString('HH:mm') -eq $soon.ToString('HH:mm')) "G : pas avant l'heure"
Stop-App

# H : une image par zone, assombrie ; les zones sont deux colonnes
Start-App {
    param($c)
    $s = $c.wallpaper.profiles[0].surfaces[0]; $s.slideshow.atStart = $false; $s.slideshow.at = ''; $s.perZone = $true; $s.adjust.darken = 50
    $c.gap = 0; $c.defaultLayoutId = 'cols2'; $c.monitorSets = @{}
}
Test-Ok (Wait-Desktop '0A1E5A 0A1E5A 69550A') "H : une image par zone, assombrie [$seen]"
$rest = Get-Rest
Test-Ok ($rest.Cpu -lt 50) "H : au repos, $($rest.Cpu) ms de processeur en 5 s ; $($rest.Memory) Mo, contre $($idle.Memory) Mo fonction désactivée"
Stop-App

# I : image de la NASA, sans réseau : le fond reste, l'application aussi
$before = Get-Desktop
Start-App { param($c) $s = $c.wallpaper.profiles[0].surfaces[0]; $s.source = 'Nasa'; $s.perZone = $false; $s.adjust.darken = 0 }
Test-Ok (Wait-Until { Select-String $log -Pattern 'Image en ligne : ' -Encoding UTF8 -Quiet } 30) "I : l'échec du téléchargement est noté"
Start-Sleep -Seconds 2
Test-Ok ((Get-Desktop) -eq $before -and -not $script:app.HasExited) "I : sans réseau, le fond reste [$(Get-Desktop)]"
Stop-App

if ($script:fails) { '    journal :'; Get-Content $log -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -Last 40 | ForEach-Object { "    | $_" } }
"fonds d'écran : $script:fails échec(s)"
exit [int]($script:fails -gt 0)
