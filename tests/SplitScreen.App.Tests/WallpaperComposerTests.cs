using System.Drawing;
using System.Drawing.Imaging;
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
        WallpaperPlan Plan(string id, string file) => new(id, 50, 40, new(0, 0, 50, 40), 50, 40, new() { File = file });
        var problems = WallpaperComposer.Compose([(Plan("1", bad), "x"), (Plan("2", huge), "x"), (Plan("3", "absent.jpg"), "x"), (Plan("4", ""), "x"), (Plan("5", TwoColors(10, 10)), ok)], default);
        Assert.Equal(["1", "2", "3", "4"], problems.Keys.Order());
        Assert.True(File.Exists(ok));
    }

    [Fact]
    public void Webp_lu_par_les_codecs_de_Windows()
    {
        var file = Path.Combine(_dir, "un.webp"); // 1 × 1, sans perte
        File.WriteAllBytes(file, Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA=="));
        using var source = WallpaperComposer.Load(file);
        Assert.Equal((1, 1), (source.Width, source.Height));
    }

    [Fact]
    public void Annulation()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => WallpaperComposer.Compose([(new("1", 5, 5, new(0, 0, 5, 5), 5, 5, new()), "x")], stop.Token));
    }
}
