using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Sector.Core;
using Sector.Engine;

namespace Sector.Desktop.UI;

/// <summary>Zones affichées, message bref et pastilles de pile, dessinés en pixels du bureau.</summary>
internal sealed class Overlays : IDisposable
{
    private static readonly IBrush Back = new SolidColorBrush(Color.FromRgb(17, 19, 21)), Dark = new SolidColorBrush(Color.FromRgb(17, 19, 21));
    private static readonly IPen Border = new Pen(new SolidColorBrush(Color.FromRgb(100, 116, 139)), 2), ActiveBorder = new Pen(new SolidColorBrush(Color.FromRgb(45, 212, 191)), 3);

    private readonly Dictionary<string, OverlayWindow> _zones = new();
    private readonly Dictionary<(string, int), OverlayWindow> _badges = new();
    private readonly DispatcherTimer _flash = new(), _osdTimer = new() { Interval = TimeSpan.FromMilliseconds(1300) };
    private OverlayWindow? _osd;

    /// <summary>Fourni par la plateforme : place la fenêtre native (pixels), la découpe, la sort du gestionnaire de fenêtres.</summary>
    public Action<nint, RectI, IReadOnlyList<RectI>> Pin { get; set; } = (_, _, _) => { };

    public Overlays()
    {
        _flash.Tick += (_, _) => HideZones();
        _osdTimer.Tick += (_, _) => { _osdTimer.Stop(); _osd?.Hide(); };
    }

    public bool ZonesVisible => _zones.Values.Any(w => w.IsVisible);

    public void ShowZones(IReadOnlyList<MonitorState> monitors, string? highlightMonitor, IReadOnlyList<int> highlight, string? caption)
    {
        _flash.Stop();
        foreach (var (id, w) in _zones) if (w.IsVisible && monitors.All(m => m.Id != id)) w.Hide();
        foreach (var m in monitors)
        {
            if (!_zones.TryGetValue(m.Id, out var w)) _zones[m.Id] = w = new OverlayWindow(Pin) { Opacity = 0.82 };
            IReadOnlyList<int> on = m.Id == highlightMonitor ? highlight : [];
            string title = caption ?? (highlightMonitor is null ? m.Layout.Name : "");
            string content = $"{m.Info.Bounds}|{string.Join(",", m.Zones)}|{string.Join(",", on)}|{title}";
            if (w.IsVisible && w.Content96 == content) continue; // appelé toutes les 30 ms pendant un glisser
            w.Content96 = content;
            var origin = m.Info.Bounds;
            var rects = m.Zones.Select(z => z.Offset(-origin.Left, -origin.Top)).ToList();
            var label = title.Length == 0 ? null : Line(title, Math.Max(16, origin.Height / 36.0), bold: true);
            RectI box = label is null ? default : RectI.FromXYWH((int)(origin.Width - label.Width) / 2 - 16, (int)(origin.Height * 0.06), (int)label.Width + 32, (int)label.Height + 12);
            w.ShowAt(origin, label is null ? rects : [.. rects, box], g =>
            {
                for (int i = 0; i < rects.Count; i++) DrawZone(g, rects[i], i, on);
                if (label is null) return;
                g.FillRectangle(Dark, ToRect(box));
                g.DrawText(label, new Point(box.Left + 16, box.Top + 6));
            });
        }
    }

    private static void DrawZone(DrawingContext g, RectI z, int index, IReadOnlyList<int> highlight)
    {
        bool on = highlight.Contains(index);
        var r = ToRect(z).Deflate(2);
        g.DrawRectangle(on ? Ui.Accent : Back, on ? ActiveBorder : Border, r);
        double side = Math.Min(r.Width, r.Height);
        var number = Line((index + 1).ToString(), Math.Max(6, side / 4), bold: true);
        double y = r.Top + (r.Height - number.Height) / 2;
        g.DrawText(number, new Point(r.Left + (r.Width - number.Width) / 2, y));
        if (!on || highlight[0] != index) return;
        var drop = Line(L.T("Relâcher pour placer ici"), Math.Clamp(side / 18, 12, 22), bold: false);
        if (drop.Width < r.Width - 8) g.DrawText(drop, new Point(r.Left + (r.Width - drop.Width) / 2, y + number.Height));
    }

    public void FlashZones(IReadOnlyList<MonitorState> monitors, int durationMs, string? caption)
    {
        ShowZones(monitors, null, [], caption);
        _flash.Interval = TimeSpan.FromMilliseconds(durationMs);
        _flash.Start();
    }

    public void HideZones()
    {
        _flash.Stop();
        foreach (var w in _zones.Values) if (w.IsVisible) w.Hide();
    }

    /// <summary>Message bref en bas d'un écran.</summary>
    public void ShowMessage(MonitorInfo monitor, string text)
    {
        _osdTimer.Stop();
        double scale = monitor.Dpi / 96.0;
        var line = Line(text, 18 * scale, bold: true);
        int pad = (int)(18 * scale), width = (int)line.Width + pad * 2, height = (int)line.Height + pad;
        var work = monitor.WorkArea;
        _osd ??= new OverlayWindow(Pin) { Opacity = 0.92 };
        _osd.ShowAt(RectI.FromXYWH(work.Left + (work.Width - width) / 2, work.Top + (int)(work.Height * 0.82) - height / 2, width, height), null, g =>
        {
            g.FillRectangle(Back, new Rect(0, 0, width, height));
            g.DrawText(line, new Point(pad, pad / 2.0));
        });
        _osdTimer.Start();
    }

    /// <summary>Pastilles « ⧉ n » en haut des zones qui contiennent plusieurs fenêtres.</summary>
    public void ShowStacks(IReadOnlyList<(MonitorState Monitor, int Zone, int Count)> stacks)
    {
        foreach (var key in _badges.Keys.Except(stacks.Select(s => (s.Monitor.Id, s.Zone))).ToList())
        {
            _badges.Remove(key, out var gone);
            gone!.Close();
        }
        foreach (var (m, zone, count) in stacks)
        {
            if (!_badges.TryGetValue((m.Id, zone), out var w)) _badges[(m.Id, zone)] = w = new OverlayWindow(Pin) { Opacity = 0.85 };
            double scale = m.Info.Dpi / 96.0;
            int width = (int)(46 * scale), height = (int)(20 * scale);
            var line = Line($"⧉ {count}", 12 * scale, bold: true);
            var z = m.Zones[zone];
            w.ShowAt(RectI.FromXYWH((int)z.CenterX - width / 2, z.Top, width, height), null, g =>
            {
                g.FillRectangle(Ui.Accent, new Rect(0, 0, width, height));
                g.DrawText(line, new Point((width - line.Width) / 2, (height - line.Height) / 2));
            });
        }
    }

    private static FormattedText Line(string text, double size, bool bold) =>
        new(text, CultureInfo.CurrentUICulture, L.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal), size, Brushes.White);

    private static Rect ToRect(RectI r) => new(r.Left, r.Top, r.Width, r.Height);

    public void Dispose()
    {
        _flash.Stop();
        _osdTimer.Stop();
        foreach (var w in _zones.Values.Concat(_badges.Values)) w.Close();
        _osd?.Close();
    }

    /// <summary>Fenêtre jamais activée ni cliquable, dessinée en pixels quelle que soit l'échelle de l'interface.</summary>
    private sealed class OverlayWindow : Window
    {
        private readonly Action<nint, RectI, IReadOnlyList<RectI>> _pin;
        private readonly Surface _surface = new();

        /// <summary>Description de ce qui est affiché, pour ne pas redessiner à l'identique.</summary>
        public string Content96 { get; set; } = "";

        public OverlayWindow(Action<nint, RectI, IReadOnlyList<RectI>> pin)
        {
            _pin = pin;
            Title = "Sector";
            WindowDecorations = WindowDecorations.None;
            ShowActivated = false;
            ShowInTaskbar = false;
            Topmost = true;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = Brushes.Transparent;
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            Content = _surface;
        }

        /// <param name="shape">Parties visibles, relatives à la fenêtre (null = toute la fenêtre).</param>
        public void ShowAt(RectI bounds, IReadOnlyList<RectI>? shape, Action<DrawingContext> paint)
        {
            _surface.Paint = paint;
            shape ??= [new RectI(0, 0, bounds.Width, bounds.Height)];
            void Place()
            {
                Position = new PixelPoint(bounds.Left, bounds.Top);
                Width = bounds.Width / RenderScaling;
                Height = bounds.Height / RenderScaling;
                if (TryGetPlatformHandle()?.Handle is { } h) _pin(h, bounds, shape);
            }
            Place();
            if (!IsVisible) { Show(); Place(); }
            _surface.InvalidateVisual();
        }

        private sealed class Surface : Control
        {
            public Action<DrawingContext> Paint { get; set; } = _ => { };

            public override void Render(DrawingContext g)
            {
                double scale = 1 / (GetTopLevel(this)?.RenderScaling ?? 1);
                using (g.PushTransform(Matrix.CreateScale(scale, scale))) Paint(g);
            }
        }
    }
}
