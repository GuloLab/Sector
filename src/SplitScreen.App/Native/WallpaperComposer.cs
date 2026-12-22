using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SplitScreen.Core;
using SplitScreen.Engine;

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
    public static IReadOnlyDictionary<string, ComposeFailure> Compose(IReadOnlyList<(WallpaperPlan Plan, string File)> work, CancellationToken stop)
    {
        var problems = new Dictionary<string, ComposeFailure>();
        var writes = new List<(string Id, Task Task)>(); // l'écriture d'une image recouvre la lecture de la suivante
        // Une seule image source en mémoire à la fois, jusqu'à 400 Mo. Décoder la suivante en parallèle ne gagne rien : GDI+ sérialise.
        SourceImage? held = null;
        string wanted = "", loaded = "";
        SourceImage One(string file)
        {
            wanted = file;
            if (held is not null && loaded == file) return held;
            held?.Dispose();
            held = null;
            held = Load(file);
            loaded = file;
            return held;
        }
        foreach (var (plan, file) in work.OrderBy(w => w.Plan.Cells.FirstOrDefault()?.File, StringComparer.OrdinalIgnoreCase))
        {
            if (stop.IsCancellationRequested) break;
            wanted = "";
            try
            {
                var image = Draw(plan, One, plan.Width, plan.Height);
                writes.Add((plan.MonitorId, Task.Run(() => { using (image) image.Save(file, ImageFormat.Png); })));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ExternalException)
            {
                problems[plan.MonitorId] = new(wanted, ex.Message);
            }
        }
        held?.Dispose();
        foreach (var (id, task) in writes)
            try { task.GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException) { problems[id] = new("", ex.Message); }
        stop.ThrowIfCancellationRequested();
        return problems;
    }

    /// <summary>Taille affichée, lue dans l'en-tête ; null si le fichier est absent, illisible ou trop grand.</summary>
    public static (int Width, int Height)? Size(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int w, h;
            try
            {
                using var raw = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
                (w, h) = Orientation(raw) >= 5 ? (raw.Height, raw.Width) : (raw.Width, raw.Height);
            }
            catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or ExternalException) { (w, h) = WicImage.Size(file); }
            return w > 0 && h > 0 && (long)w * h <= WallpaperLogic.MaxPixels ? (w, h) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException) { return null; }
    }

    private static int Orientation(Image image) => image.PropertyIdList.Contains(0x0112) ? image.GetPropertyItem(0x0112)?.Value?[0] ?? 1 : 1;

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
            if (Orientation(raw) is > 1 and var turned)
                raw.RotateFlip(turned switch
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
    /// <param name="load">Donne une image source ; elle peut libérer la précédente.</param>
    public static Bitmap Draw(WallpaperPlan plan, Func<string, SourceImage> load, int width, int height)
    {
        var s = plan.Surface;
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        try
        {
            using var g = Graphics.FromImage(bitmap);
            using var colors = new ImageAttributes();
            colors.SetWrapMode(WrapMode.TileFlipXY); // sinon le lissage mêle du transparent au bord de l'image
            var matrix = WallpaperLogic.Matrix(s.Adjust);
            if (matrix is not null) colors.SetColorMatrix(new ColorMatrix(matrix));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.ScaleTransform((float)(width / plan.View.W), (float)(height / plan.View.H));
            g.TranslateTransform((float)-plan.View.X, (float)-plan.View.Y);
            var canvas = new RectD(0, 0, plan.CanvasWidth, plan.CanvasHeight);

            if (plan.Cells.Count == 0) Fill(g, s.Colors, canvas, s.Source == WallpaperSource.Gradient);
            else if (s.Backdrop is WallpaperBackdrop.Color or WallpaperBackdrop.Gradient) Fill(g, s.BackdropColors, canvas, s.Backdrop == WallpaperBackdrop.Gradient);
            else Behind(g, s, load(plan.Cells[0].File), canvas, matrix, colors); // entre les zones aussi
            foreach (var cell in plan.Cells)
            {
                var source = load(cell.File);
                var state = g.Save();
                if (plan.Cells.Count > 1)
                {
                    g.SetClip(new RectangleF((float)cell.Area.X, (float)cell.Area.Y, (float)cell.Area.W, (float)cell.Area.H));
                    if (s.Backdrop is WallpaperBackdrop.Dominant or WallpaperBackdrop.Blur) Behind(g, s, source, cell.Area, matrix, colors);
                }
                DrawCell(g, s, source, cell.Area, matrix, colors);
                g.Restore(state);
            }
            if (s.Adjust.Darken > 0)
            {
                using var shade = new SolidBrush(Color.FromArgb(s.Adjust.Darken * 255 / 100, Color.Black));
                g.ResetTransform();
                g.FillRectangle(shade, 0, 0, width, height);
            }
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    /// <summary>Remplit une partie de la toile avec la couleur dominante de l'image, ou avec l'image floutée.</summary>
    private static void Behind(Graphics g, WallpaperSurface s, SourceImage source, RectD area, float[][]? matrix, ImageAttributes colors)
    {
        if (s.Backdrop == WallpaperBackdrop.Blur)
        {
            using var small = Shrink(source, 24);
            var to = WallpaperLogic.Place(WallpaperFit.Fill, source.Width, source.Height, area.W, area.H);
            DrawImage(g, small, to with { X = to.X + area.X, Y = to.Y + area.Y }, colors);
            return;
        }
        using var fill = new SolidBrush(Color.FromArgb(255, Color.FromArgb(WallpaperLogic.Adjust(matrix, source.Dominant))));
        g.FillRectangle(fill, (float)area.X - 1, (float)area.Y - 1, (float)area.W + 2, (float)area.H + 2);
    }

    private static void DrawCell(Graphics g, WallpaperSurface s, SourceImage source, RectD area, float[][]? matrix, ImageAttributes colors)
    {
        var f = s.Framing;
        var place = WallpaperLogic.Place(s.Fit, source.Width, source.Height, area.W, area.H, f);
        using var blurred = s.Adjust.Blur > 0 && WallpaperLogic.BlurWidth(s.Adjust.Blur, place.W) is var w && w < source.Bitmap.Width ? Shrink(source, w) : null;
        var image = blurred ?? source.Bitmap;
        bool tile = s.Fit == WallpaperFit.Tile;
        double cx = area.X + (tile ? area.W / 2 : place.X + place.W / 2), cy = area.Y + (tile ? area.H / 2 : place.Y + place.H / 2);
        if (f.Rotate != 0 || f.FlipX || f.FlipY) // autour du centre
        {
            g.TranslateTransform((float)cx, (float)cy);
            g.RotateTransform(f.Rotate);
            g.ScaleTransform(f.FlipX ? -1 : 1, f.FlipY ? -1 : 1);
            g.TranslateTransform((float)-cx, (float)-cy);
        }
        var at = place with { X = area.X + place.X, Y = area.Y + place.Y };
        // Réduire en tournant ou en recolorant : le lissage bicubique y est deux fois plus lent, sans différence visible.
        if ((f.Rotate != 0 || matrix is not null) && place.W <= image.Width) g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        if (!tile) { DrawImage(g, image, at, colors); return; }
        using var repeat = new ImageAttributes();
        repeat.SetWrapMode(WrapMode.Tile);
        if (matrix is not null) repeat.SetColorMatrix(new ColorMatrix(matrix));
        using var brush = new TextureBrush(image, new RectangleF(0, 0, image.Width, image.Height), repeat);
        brush.TranslateTransform((float)at.X, (float)at.Y);
        brush.ScaleTransform((float)(at.W / image.Width), (float)(at.H / image.Height));
        g.FillRectangle(brush, g.VisibleClipBounds);
    }

    /// <summary>Copie réduite et lissée : agrandie, elle est floue. Bien plus rapide que filtrer l'image entière.</summary>
    private static Bitmap Shrink(SourceImage source, int width)
    {
        width = Math.Min(Math.Max(width, Math.Min(2 * width, 2560)), source.Bitmap.Width); // plus fine que le flou voulu : Soften fait le reste ; bornée, car il coûte cher en grand
        var small = new Bitmap(width, Math.Max(1, (int)Math.Round((double)width * source.Height / source.Width)), PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(small))
        {
            using var edges = new ImageAttributes();
            edges.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            DrawImage(g, source.Bitmap, new(0, 0, small.Width, small.Height), edges);
        }
        Soften(small);
        return small;
    }

    /// <summary>Lissage 1-2-1, deux fois dans chaque sens. Sans lui, l'agrandissement borde les contours d'un liseré et les crante.</summary>
    private static void Soften(Bitmap b)
    {
        int w = b.Width, h = b.Height;
        int[] from = new int[w * h], to = new int[w * h];
        var data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
        try
        {
            Marshal.Copy(data.Scan0, from, 0, from.Length);
            foreach (bool across in new[] { true, true, false, false })
            {
                var (source, target) = (from, to);
                Parallel.For(0, h, y =>
                {
                    for (int x = 0, i = y * w; x < w; x++, i++)
                        target[i] = across
                            ? Mix(source[x == 0 ? i : i - 1], source[i], source[x == w - 1 ? i : i + 1])
                            : Mix(source[y == 0 ? i : i - w], source[i], source[y == h - 1 ? i : i + w]);
                });
                (from, to) = (to, from);
            }
            Marshal.Copy(from, 0, data.Scan0, from.Length);
        }
        finally { b.UnlockBits(data); }

        // (a + 2b + c) / 4 arrondi, deux composantes à la fois.
        static int Mix(int a, int b, int c)
        {
            const int two = 0x00FF00FF;
            int low = ((a & two) + 2 * (b & two) + (c & two) + 0x00020002) >> 2 & two;
            int high = ((a >> 8 & two) + 2 * (b >> 8 & two) + (c >> 8 & two) + 0x00020002) >> 2 & two;
            return high << 8 | low;
        }
    }

    private static void DrawImage(Graphics g, Bitmap image, RectD to, ImageAttributes attributes)
    {
        PointF[] corners = [new((float)to.X, (float)to.Y), new((float)to.Right, (float)to.Y), new((float)to.X, (float)to.Bottom)];
        g.DrawImage(image, corners, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, attributes);
    }

    private static void Fill(Graphics g, WallpaperColors c, RectD canvas, bool gradient)
    {
        Color from = Color.FromArgb(255, Color.FromArgb(WallpaperLogic.Rgb(c.From))), to = Color.FromArgb(255, Color.FromArgb(WallpaperLogic.Rgb(c.To)));
        if (!gradient) { g.Clear(from); return; }
        using var brush = new LinearGradientBrush(new RectangleF(-1, -1, (float)canvas.W + 2, (float)canvas.H + 2), from, to, c.Angle);
        g.FillRectangle(brush, 0, 0, (float)canvas.W, (float)canvas.H);
    }
}
