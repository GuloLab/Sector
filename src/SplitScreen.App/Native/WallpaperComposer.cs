using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SplitScreen.Core;

namespace SplitScreen.App.Native;

/// <summary>Image source décodée. En aperçu elle est réduite ; <see cref="Width"/> et <see cref="Height"/> restent celles du fichier.</summary>
internal sealed record SourceImage(Bitmap Bitmap, int Width, int Height) : IDisposable
{
    private int? _dominant;

    /// <summary>Couleur la plus présente (0xRRGGBB).</summary>
    public int Dominant
    {
        get
        {
            if (_dominant is { } known) return known;
            using var small = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small)) g.DrawImage(Bitmap, 0, 0, 64, 64);
            var data = small.LockBits(new Rectangle(0, 0, 64, 64), ImageLockMode.ReadOnly, small.PixelFormat);
            var pixels = new int[64 * 64];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            small.UnlockBits(data);
            return (_dominant = WallpaperLogic.Dominant(pixels)).Value;
        }
    }

    public void Dispose() => Bitmap.Dispose();
}

/// <summary>Compose l'image finale d'un écran (GDI+), exactement à sa taille. Tout le calcul de placement est dans Core.</summary>
internal static class WallpaperComposer
{
    public static IReadOnlyDictionary<string, string> Compose(IReadOnlyList<(WallpaperPlan Plan, string File)> work, CancellationToken stop)
    {
        var problems = new Dictionary<string, string>();
        var writes = new List<(string Id, Task Task)>(); // l'écriture d'une image recouvre la lecture de la suivante
        // Une seule image source en mémoire à la fois : jusqu'à 400 Mo chacune.
        foreach (var group in work.GroupBy(w => w.Plan.Surface.Source == WallpaperSource.Image ? w.Plan.Surface.File : null))
        {
            if (stop.IsCancellationRequested) break;
            try
            {
                using var source = group.Key is null ? null : Load(group.Key);
                foreach (var (plan, file) in group)
                {
                    var image = Draw(plan, source, plan.Width, plan.Height);
                    writes.Add((plan.MonitorId, Task.Run(() => { using (image) image.Save(file, ImageFormat.Png); })));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ExternalException)
            {
                foreach (var (plan, _) in group) problems[plan.MonitorId] = ex.Message;
            }
        }
        foreach (var (id, task) in writes)
            try { task.GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException) { problems[id] = ex.Message; }
        stop.ThrowIfCancellationRequested();
        return problems;
    }

    /// <summary>Lit une image, redressée selon son orientation EXIF.</summary>
    /// <param name="maxSide">Réduit l'image décodée à ce côté (aperçu) ; 0 = taille réelle.</param>
    /// <exception cref="InvalidDataException">Fichier absent, illisible ou trop grand ; le message est destiné à l'utilisateur.</exception>
    public static SourceImage Load(string file, int maxSide = 0)
    {
        if (file.Length == 0) throw new InvalidDataException(L.T("Aucune image choisie."));
        if (!File.Exists(file)) throw new InvalidDataException(L.F("Image introuvable : {0}", file));
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var raw = Open(stream, file);
            if ((long)raw.Width * raw.Height > WallpaperLogic.MaxPixels) throw new InvalidDataException(L.F("Image trop grande : {0}", file));
            if (raw.PropertyIdList.Contains(0x0112))
                raw.RotateFlip(raw.GetPropertyItem(0x0112)?.Value?[0] switch
                {
                    2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone, 4 => RotateFlipType.Rotate180FlipX,
                    5 => RotateFlipType.Rotate90FlipX, 6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX,
                    8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone,
                });
            double s = maxSide > 0 ? Math.Min(1, maxSide / (double)Math.Max(raw.Width, raw.Height)) : 1;
            int w = Math.Max(1, (int)Math.Round(raw.Width * s)), h = Math.Max(1, (int)Math.Round(raw.Height * s));
            // PArgb : le format que GDI+ dessine le plus vite. La copie libère aussi le fichier.
            var bitmap = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bitmap);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = s < 1 ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(raw, new Rectangle(0, 0, w, h), 0, 0, raw.Width, raw.Height, GraphicsUnit.Pixel);
            return new SourceImage(bitmap, raw.Width, raw.Height);
        }
        // GDI+ annonce un format inconnu par ArgumentException, ou même OutOfMemoryException.
        catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or ExternalException)
        {
            throw new InvalidDataException(L.F("Image illisible : {0}", file), ex);
        }
    }

    private static Image Open(Stream stream, string file)
    {
        try { return Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false); } // en-tête seulement
        catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or ExternalException) { return WicImage.Load(file); }
    }

    /// <summary>Dessine la partie de la toile vue par l'écran, à la taille demandée (celle de l'écran, ou d'un aperçu).</summary>
    public static Bitmap Draw(WallpaperPlan plan, SourceImage? source, int width, int height)
    {
        var s = plan.Surface;
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bitmap);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.ScaleTransform((float)(width / plan.View.W), (float)(height / plan.View.H));
        g.TranslateTransform((float)-plan.View.X, (float)-plan.View.Y);
        var canvas = new RectD(0, 0, plan.CanvasWidth, plan.CanvasHeight);

        if (source is null)
        {
            Fill(g, s.Colors, canvas, s.Source == WallpaperSource.Gradient);
            return bitmap;
        }
        var place = WallpaperLogic.Place(s.Fit, source.Width, source.Height, canvas.W, canvas.H);
        switch (s.Backdrop)
        {
            case WallpaperBackdrop.Blur:
                // Une réduction très forte, agrandie, est un flou : inutile de filtrer l'image entière.
                using (var small = new Bitmap(source.Bitmap, 24, Math.Max(1, 24 * source.Height / source.Width)))
                    DrawImage(g, small, WallpaperLogic.Place(WallpaperFit.Fill, source.Width, source.Height, canvas.W, canvas.H));
                break;
            case WallpaperBackdrop.Dominant: g.Clear(Color.FromArgb(255, Color.FromArgb(source.Dominant))); break;
            default: Fill(g, s.BackdropColors, canvas, s.Backdrop == WallpaperBackdrop.Gradient); break;
        }
        if (s.Fit != WallpaperFit.Tile) { DrawImage(g, source.Bitmap, place); return bitmap; }
        // Seulement les carreaux visibles sur cet écran.
        for (double y = Math.Floor(plan.View.Y / place.H) * place.H; y < plan.View.Bottom; y += place.H)
            for (double x = Math.Floor(plan.View.X / place.W) * place.W; x < plan.View.Right; x += place.W)
                DrawImage(g, source.Bitmap, place with { X = x, Y = y });
        return bitmap;
    }

    private static void DrawImage(Graphics g, Bitmap image, RectD to)
    {
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY); // sinon le lissage mêle du transparent au bord de l'image
        PointF[] corners = [new((float)to.X, (float)to.Y), new((float)to.Right, (float)to.Y), new((float)to.X, (float)to.Bottom)];
        g.DrawImage(image, corners, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, edges);
    }

    private static void Fill(Graphics g, WallpaperColors c, RectD canvas, bool gradient)
    {
        Color from = Color.FromArgb(255, Color.FromArgb(WallpaperLogic.Rgb(c.From))), to = Color.FromArgb(255, Color.FromArgb(WallpaperLogic.Rgb(c.To)));
        if (!gradient) { g.Clear(from); return; }
        using var brush = new LinearGradientBrush(new RectangleF(-1, -1, (float)canvas.W + 2, (float)canvas.H + 2), from, to, c.Angle);
        g.FillRectangle(brush, 0, 0, (float)canvas.W, (float)canvas.H);
    }
}
