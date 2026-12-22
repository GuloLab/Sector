using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SplitScreen.App.Native;
using SplitScreen.Core;

namespace SplitScreen.App.Tests;

/// <summary>Composition réelle vers des fichiers temporaires : le fond d'écran du PC n'est jamais touché.</summary>
public sealed class WallpaperComposerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("splitscreen-composition-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly WallpaperScreen A = new("A", new(-400, 0, 0, 300), 96), B = new("B", new(0, 0, 500, 300), 96);

    /// <summary>Moitié gauche rouge, moitié droite bleue.</summary>
    private string TwoColors(int w, int h, string name = "deux.png", ImageFormat? format = null, Action<Bitmap>? more = null)
    {
        using var b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(b)) { g.Clear(Color.Blue); g.FillRectangle(Brushes.Red, 0, 0, w / 2, h); }
        more?.Invoke(b);
        var path = Path.Combine(_dir, name);
        b.Save(path, format ?? ImageFormat.Png);
        return path;
    }

    private Dictionary<string, Bitmap> Compose(WallpaperSurface s, params WallpaperScreen[] screens)
    {
        var work = WallpaperLogic.Plan(new() { Surfaces = { s } }, screens).Select(p => (p, Path.Combine(_dir, $"{Guid.NewGuid():N}.png"))).ToList();
        Assert.Empty(WallpaperComposer.Compose(work, default));
        return work.ToDictionary(w => w.p.MonitorId, w => { using var file = new Bitmap(w.Item2); return new Bitmap(file); });
    }

    private static void Pixel(Color expected, Bitmap b, int x, int y)
    {
        var c = b.GetPixel(x, y);
        Assert.True(Math.Abs(c.R - expected.R) <= 2 && Math.Abs(c.G - expected.G) <= 2 && Math.Abs(c.B - expected.B) <= 2, $"({x},{y}) : {c} au lieu de {expected}");
    }

    [Fact]
    public void Une_image_par_ecran_a_la_taille_exacte()
    {
        var r = Compose(new() { File = TwoColors(1000, 600) }, A, B);
        Assert.Equal(new Size(400, 300), r["A"].Size);
        Assert.Equal(new Size(500, 300), r["B"].Size);
        foreach (var (_, b) in r) { Pixel(Color.Red, b, 0, 0); Pixel(Color.Red, b, 5, 299); Pixel(Color.Blue, b, b.Width - 1, b.Height - 1); }
    }

    [Fact]
    public void Etendue_se_raccorde_au_pixel()
    {
        var r = Compose(new() { Monitors = ["A", "B"], File = TwoColors(900, 300) }, A, B); // limite à x = 450
        Pixel(Color.Red, r["A"], 399, 150);
        Pixel(Color.Red, r["B"], 48, 150);
        Pixel(Color.Blue, r["B"], 52, 150);
    }

    [Fact]
    public void Image_entiere_sur_fond_choisi_dominant_ou_flou()
    {
        var file = TwoColors(100, 300);
        var s = new WallpaperSurface { File = file, Fit = WallpaperFit.Fit, Backdrop = WallpaperBackdrop.Color, BackdropColors = new() { From = "#00FF00" } };
        using (var b = Compose(s, B)["B"]) { Pixel(Color.Lime, b, 198, 150); Pixel(Color.Red, b, 202, 150); Pixel(Color.Blue, b, 297, 150); Pixel(Color.Lime, b, 302, 150); }
        s.Backdrop = WallpaperBackdrop.Dominant;
        using (var b = Compose(s, B)["B"]) Assert.Contains(b.GetPixel(10, 10).ToArgb(), new[] { Color.Red.ToArgb(), Color.Blue.ToArgb() });
        s.Backdrop = WallpaperBackdrop.Blur;
        using (var b = Compose(s, B)["B"]) { Pixel(Color.Red, b, 2, 150); Pixel(Color.Blue, b, 497, 150); }
    }

    [Fact]
    public void Mosaique_repetee_depuis_le_coin()
    {
        using var b = Compose(new() { File = TwoColors(100, 100), Fit = WallpaperFit.Tile }, B)["B"];
        foreach (int x in new[] { 0, 100, 400 }) { Pixel(Color.Red, b, x + 25, 250); Pixel(Color.Blue, b, x + 75, 250); }
    }

    [Fact]
    public void Couleur_et_degrade()
    {
        using (var b = Compose(new() { Source = WallpaperSource.Color, Colors = new() { From = "#336699" } }, B)["B"]) Pixel(Color.FromArgb(0x33, 0x66, 0x99), b, 250, 150);
        using var g = Compose(new() { Source = WallpaperSource.Gradient, Colors = new() { From = "#000000", To = "#FFFFFF", Angle = 0 } }, B)["B"];
        Assert.True(g.GetPixel(1, 150).R < 5 && g.GetPixel(498, 150).R > 250 && Math.Abs(g.GetPixel(250, 10).R - 127) < 6);
    }

    [Fact]
    public void Orientation_exif_respectee()
    {
        // Orientation 6 : à tourner d'un quart de tour à droite ; la gauche (rouge) passe en haut.
        var file = TwoColors(200, 100, "tel.jpg", ImageFormat.Jpeg, b =>
        {
            var p = (PropertyItem)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PropertyItem));
            (p.Id, p.Type, p.Len, p.Value) = (0x0112, 3, 2, [6, 0]);
            b.SetPropertyItem(p);
        });
        using var source = WallpaperComposer.Load(file);
        Assert.Equal((100, 200), (source.Width, source.Height));
        Assert.True(source.Bitmap.GetPixel(50, 20) is { R: > 200, B: < 60 } && source.Bitmap.GetPixel(50, 180) is { B: > 200, R: < 60 });
        using var small = WallpaperComposer.Load(file, 50);
        Assert.Equal((50, 200), (small.Bitmap.Height, small.Height));
        Assert.Equal((100, 200), WallpaperComposer.Size(file));
    }

    [Fact]
    public void Fichier_absent_illisible_ou_trop_grand_ne_bloque_pas_les_autres()
    {
        var bad = Path.Combine(_dir, "faux.jpg");
        File.WriteAllText(bad, "pas une image");
        var huge = Path.Combine(_dir, "enorme.bmp"); // en-tête seul : 20000 × 20000
        using (var w = new BinaryWriter(File.Create(huge)))
        {
            w.Write("BM"u8); w.Write(1200000054); w.Write(0); w.Write(54); w.Write(40); w.Write(20000); w.Write(20000);
            w.Write((short)1); w.Write((short)24); w.Write(0); w.Write(1200000000); w.Write(0L); w.Write(0L);
        }
        var ok = Path.Combine(_dir, "ok.png");
        WallpaperPlan Plan(string id, string file) => new(id, 50, 40, new(0, 0, 50, 40), 50, 40, new(), [new(new(0, 0, 50, 40), file)]);
        var problems = WallpaperComposer.Compose([(Plan("1", bad), "x"), (Plan("2", huge), "x"), (Plan("3", "absent.jpg"), "x"), (Plan("4", ""), "x"), (Plan("5", TwoColors(10, 10)), ok)], default);
        Assert.Equal(["1", "2", "3", "4"], problems.Keys.Order());
        Assert.Equal(bad, problems["1"].File);
        Assert.Equal([null, null, null, (10, 10)], new[] { bad, huge, "absent.jpg", TwoColors(10, 10) }.Select(WallpaperComposer.Size));
        Assert.True(File.Exists(ok));
    }

    [Fact]
    public void Webp_lu_par_les_codecs_de_Windows()
    {
        var file = Path.Combine(_dir, "un.webp"); // 1 × 1, sans perte
        File.WriteAllBytes(file, Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA=="));
        SourceImage source;
        try { source = WallpaperComposer.Load(file); }
        // Windows Server (intégration continue) n'a pas l'extension WebP : le refus propre suffit.
        catch (InvalidDataException e) when (e.InnerException is COMException { HResult: unchecked((int)0x88982F8B) }) { return; }
        using (source) Assert.Equal((1, 1), (source.Width, source.Height));
        Assert.Equal((1, 1), WallpaperComposer.Size(file));
    }

    [Fact]
    public void Cadrage_zoom_decalage_miroir_rotation()
    {
        var file = TwoColors(500, 300);
        Bitmap With(Action<WallpaperFraming> f, WallpaperFit fit = WallpaperFit.Fill) { var s = new WallpaperSurface { File = file, Fit = fit }; f(s.Framing); return Compose(s, B)["B"]; }
        using (var b = With(f => f.X = 20)) { Pixel(Color.Red, b, 348, 150); Pixel(Color.Blue, b, 352, 150); }
        using (var b = With(f => f.FlipX = true)) { Pixel(Color.Blue, b, 5, 150); Pixel(Color.Red, b, 495, 150); }
        using (var b = With(f => f.FlipY = true)) { Pixel(Color.Red, b, 5, 150); Pixel(Color.Blue, b, 495, 150); }
        using (var b = With(f => f.Rotate = 90)) { Pixel(Color.Red, b, 250, 5); Pixel(Color.Blue, b, 250, 295); Pixel(Color.Red, b, 0, 0); } // la gauche passe en haut
        using (var b = With(f => (f.Zoom, f.X) = (200, 50))) { Pixel(Color.Red, b, 0, 150); Pixel(Color.Red, b, 495, 150); }
        using (var b = With(f => f.Rotate = 45)) // plus aucun coin vide
            foreach (var (x, y) in new[] { (0, 0), (499, 0), (0, 299), (499, 299) }) Assert.True(b.GetPixel(x, y) is var c && c.R + c.B > 250);
        using var t = With(f => (f.Zoom, f.FlipX) = (200, true), WallpaperFit.Tile); // carreau de 1000 px, centre de l'écran à x = 250
        Pixel(Color.Red, t, 250, 150);
    }

    [Fact]
    public void Couleurs_flou_et_assombrissement()
    {
        var file = TwoColors(500, 300);
        Bitmap With(Action<WallpaperAdjust> a, WallpaperFit fit = WallpaperFit.Fill) { var s = new WallpaperSurface { File = file, Fit = fit }; a(s.Adjust); return Compose(s, B)["B"]; }
        foreach (var fit in new[] { WallpaperFit.Fill, WallpaperFit.Tile })
        {
            using var gray = With(a => a.Tone = WallpaperTone.Gray, fit);
            Pixel(Color.FromArgb(76, 76, 76), gray, 50, 150); Pixel(Color.FromArgb(29, 29, 29), gray, 450, 150);
        }
        using (var b = With(a => a.Darken = 50)) Pixel(Color.FromArgb(128, 0, 0), b, 50, 150);
        using (var b = With(a => (a.Tint, a.TintStrength) = ("#00FF00", 100))) Pixel(Color.FromArgb(0, 76, 0), b, 50, 150);
        using (var b = With(a => a.Blur = 100)) { Assert.InRange(b.GetPixel(245, 150).B, 60, 195); Pixel(Color.Red, b, 5, 5); Pixel(Color.Blue, b, 495, 295); }
        using (var b = With(a => a.Blur = 10)) Pixel(Color.Red, b, 200, 150);
        // La couleur dominante suit les réglages, une couleur choisie non.
        var s = new WallpaperSurface { File = file, Fit = WallpaperFit.Center, Framing = new() { X = 100 }, Adjust = new() { Tone = WallpaperTone.Invert } };
        using (var b = Compose(s, B)["B"]) Assert.Contains(b.GetPixel(10, 10).ToArgb(), new[] { Color.Cyan.ToArgb(), Color.Yellow.ToArgb() });
        (s.Backdrop, s.BackdropColors.From) = (WallpaperBackdrop.Color, "#336699");
        using (var b = Compose(s, B)["B"]) Pixel(Color.FromArgb(0x33, 0x66, 0x99), b, 10, 10);
    }

    [Theory]
    [InlineData(10), InlineData(40), InlineData(80)]
    public void Flou_sans_lisere_autour_des_contours(int blur)
    {
        var file = TwoColors(1000, 600, more: b =>
        {
            using var g = Graphics.FromImage(b); using var pen = new Pen(Color.White, 12);
            g.Clear(Color.FromArgb(100, 100, 100)); g.DrawLine(pen, 0, 0, 1000, 600);
        });
        using var r = Compose(new() { File = file, Adjust = new() { Blur = blur }, Framing = new() { Zoom = 150, Rotate = 20 } }, B)["B"];
        int darkest = Enumerable.Range(0, 500 * 300).Min(i => (int)r.GetPixel(i % 500, i / 500).R);
        Assert.InRange(darkest, 97, 100);
    }

    [Fact]
    public void Une_image_par_zone_marge_comprise()
    {
        RectI[] zones = [new(10, 10, 245, 290), new(255, 10, 490, 290)];
        string one = TwoColors(100, 100, "1.png"), two = TwoColors(100, 100, "2.png", more: b => { using var g = Graphics.FromImage(b); g.Clear(Color.Lime); });
        var s = new WallpaperSurface { PerZone = true, Files = [one, two], Fit = WallpaperFit.Stretch, Backdrop = WallpaperBackdrop.Color, BackdropColors = new() { From = "#000000" } };
        using var b = Compose(s, B with { Zones = zones })["B"];
        foreach (var (x, y, c) in new[] { (9, 150, Color.Black), (10, 150, Color.Red), (244, 150, Color.Blue), (245, 150, Color.Black), (254, 150, Color.Black), (255, 10, Color.Lime), (489, 289, Color.Lime), (490, 150, Color.Black), (300, 9, Color.Black) })
            Pixel(c, b, x, y);
    }

    [Fact]
    public void Mosaique_d_une_image_minuscule_reste_rapide()
    {
        var s = new WallpaperSurface { File = TwoColors(2, 1), Fit = WallpaperFit.Tile };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var b = Compose(s, new WallpaperScreen("K", new(0, 0, 3840, 2160), 96))["K"];
        Assert.True(clock.ElapsedMilliseconds < 5000, $"{clock.ElapsedMilliseconds} ms");
        Pixel(Color.Red, b, 3838, 2159); Pixel(Color.Blue, b, 3839, 0);
    }

    [Fact]
    public void Annulation()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => WallpaperComposer.Compose([(new("1", 5, 5, new(0, 0, 5, 5), 5, 5, new(), []), "x")], stop.Token));
    }
}
