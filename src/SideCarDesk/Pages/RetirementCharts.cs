using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace SideCarDesk.Pages;

/// <summary>
/// Charts for the Retirement view, drawn with XAML shapes on a Canvas that redraws when it's resized (no chart
/// package). Colors: the desk app is always dark (App.xaml RequestedTheme="Dark"), so the series use the dark steps of
/// a CVD-checked categorical order (blue, orange, aqua, yellow, magenta, green, violet, red: adjacent pairs separate
/// for color-blind readers and all clear 3:1 on the dark panel); status colors (good / warning / serious) are only for
/// the success gauge and always sit beside a text verdict. Every chart has a legend for 2+ series and a hover tooltip
/// per year column (or cell) with the numbers; text never takes a series color.
/// </summary>
internal static class RetCharts
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    // Categorical, fixed order (dark-mode steps).
    public static readonly SolidColorBrush Blue = Fluent.Hex(0xFF338CED);
    public static readonly SolidColorBrush Orange = Fluent.Hex(0xFFE76624);
    public static readonly SolidColorBrush Aqua = Fluent.Hex(0xFF00A888);
    public static readonly SolidColorBrush Yellow = Fluent.Hex(0xFFD28E05);
    public static readonly SolidColorBrush Magenta = Fluent.Hex(0xFFE24D8B);
    public static readonly SolidColorBrush Green = Fluent.Hex(0xFF0AAC23);
    public static readonly SolidColorBrush Violet = Fluent.Hex(0xFF9887EF);
    public static readonly SolidColorBrush Red = Fluent.Hex(0xFFEB6263);

    // Status (gauge only, always with a label).
    public static readonly SolidColorBrush Good = Fluent.Hex(0xFF0AAC23);
    public static readonly SolidColorBrush Warning = Fluent.Hex(0xFFFBB315);
    public static readonly SolidColorBrush Serious = Fluent.Hex(0xFFF18A59);

    // Recessive structure.
    public static readonly SolidColorBrush Grid = Fluent.Hex(0x1FFFFFFF);
    public static readonly SolidColorBrush Axis = Fluent.Hex(0x40FFFFFF);
    public static readonly SolidColorBrush Track = Fluent.Hex(0xFF2A3038);
    public static readonly SolidColorBrush HoverFill = Fluent.Hex(0x16FFFFFF);
    public static readonly SolidColorBrush Clear = Fluent.Hex(0x01000000); // hit-testable but invisible
    public static readonly SolidColorBrush Ink = Fluent.Hex(0xFFE8ECF0);
    public static readonly SolidColorBrush Ink2 = Fluent.Hex(0xFFAEB8C2);
    public static readonly Color Mid = Color.FromArgb(255, 0x38, 0x38, 0x38);

    public static SolidColorBrush Alpha(SolidColorBrush b, byte a) => new(Color.FromArgb(a, b.Color.R, b.Color.G, b.Color.B));

    public static SolidColorBrush StatusFor(double success) => success >= 0.85 ? Good : success >= 0.70 ? Warning : Serious;

    // ---------------------------------------------------------------- frame

    /// <summary>A canvas that redraws itself at its current width.</summary>
    public sealed class Box : Microsoft.UI.Xaml.Controls.Grid
    {
        private readonly Canvas _c = new();
        private readonly Action<Canvas, double, double> _draw;
        private double _lastW = -1;

        public Box(double height, Action<Canvas, double, double> draw)
        {
            Height = height;
            _draw = draw;
            Children.Add(_c);
            HorizontalAlignment = HorizontalAlignment.Stretch;
            SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _lastW) >= 1) Redraw(); };
        }

        public void Redraw()
        {
            // Runs from SizeChanged (layout): an exception here can't be caught by the page's Draw and would take the
            // app down, so a chart that can't draw shows a note instead.
            try
            {
                _c.Children.Clear();
                _lastW = ActualWidth;
                if (ActualWidth < 60 || !double.IsFinite(ActualWidth) || !double.IsFinite(ActualHeight) || ActualHeight <= 0) return;
                _draw(_c, ActualWidth, ActualHeight);
            }
            catch (Exception ex)
            {
                try
                {
                    _c.Children.Clear();
                    _c.Children.Add(new TextBlock { Text = "Chart unavailable: " + ex.Message, FontSize = 12, Foreground = Ink2 });
                }
                catch { /* nothing more to do */ }
            }
        }
    }

    /// <summary>A finite coordinate (NaN / infinity in a shape's points or size breaks WinUI layout).</summary>
    public static double F(double v, double fallback = 0) => double.IsFinite(v) ? Math.Clamp(v, -100_000, 100_000) : fallback;

    private static Point P(Point p) => new(F(p.X), F(p.Y));

    public static TextBlock Label(Canvas c, string text, double x, double y, double size = 11, Brush? brush = null, TextAlignment align = TextAlignment.Left, bool bold = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, Foreground = brush ?? Ink2, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, IsHitTestVisible = false };
        t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = t.DesiredSize.Width;
        Canvas.SetLeft(t, F(align switch { TextAlignment.Right => x - w, TextAlignment.Center => x - w / 2, _ => x }));
        Canvas.SetTop(t, F(y));
        c.Children.Add(t);
        return t;
    }

    public static Rectangle Rect(Canvas c, double x, double y, double w, double h, Brush fill, double radius = 0)
    {
        var r = new Rectangle { Width = Math.Max(0, F(w)), Height = Math.Max(0, F(h)), Fill = fill, RadiusX = Math.Max(0, F(radius)), RadiusY = Math.Max(0, F(radius)), IsHitTestVisible = false };
        Canvas.SetLeft(r, F(x)); Canvas.SetTop(r, F(y));
        c.Children.Add(r);
        return r;
    }

    public static Line LineTo(Canvas c, double x1, double y1, double x2, double y2, Brush stroke, double thickness = 1, bool dashed = false)
    {
        var l = new Line { X1 = F(x1), Y1 = F(y1), X2 = F(x2), Y2 = F(y2), Stroke = stroke, StrokeThickness = thickness, IsHitTestVisible = false };
        if (dashed) l.StrokeDashArray = [4, 3];
        c.Children.Add(l);
        return l;
    }

    public static Polyline Poly(Canvas c, IEnumerable<Point> pts, Brush stroke, double thickness = 2, bool dashed = false)
    {
        var p = new Polyline { Stroke = stroke, StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
        foreach (var pt in pts) if (double.IsFinite(pt.X) && double.IsFinite(pt.Y)) p.Points.Add(P(pt));
        if (dashed) p.StrokeDashArray = [4, 3];
        c.Children.Add(p);
        return p;
    }

    public static Polygon Area(Canvas c, IList<Point> upper, IList<Point> lower, Brush fill)
    {
        var p = new Polygon { Fill = fill, IsHitTestVisible = false };
        foreach (var pt in upper) p.Points.Add(P(pt));
        for (var i = lower.Count - 1; i >= 0; i--) p.Points.Add(P(lower[i]));
        c.Children.Add(p);
        return p;
    }

    /// <summary>An invisible column over a year with a tooltip; it lights up under the mouse.</summary>
    public static void HoverColumn(Canvas c, double x, double y, double w, double h, string tip)
    {
        var r = new Rectangle { Width = Math.Max(1, F(w, 1)), Height = Math.Max(1, F(h, 1)), Fill = Clear };
        Canvas.SetLeft(r, F(x)); Canvas.SetTop(r, F(y));
        ToolTipService.SetToolTip(r, new ToolTip { Content = new TextBlock { Text = tip, FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 } });
        r.PointerEntered += (_, _) => r.Fill = HoverFill;
        r.PointerExited += (_, _) => r.Fill = Clear;
        c.Children.Add(r);
    }

    /// <summary>A rounded "nice" axis top and its step (about four gridlines).</summary>
    public static (double Max, double Step) Nice(double max, int ticks = 4)
    {
        if (!double.IsFinite(max) || max <= 0) return (1, 0.25);
        var raw = max / ticks;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * mag).First(s => s >= raw);
        return (Math.Ceiling(max / step) * step, step);
    }

    public static string Short(double v)
    {
        var a = Math.Abs(v);
        var s = a >= 1_000_000 ? "$" + (a / 1_000_000).ToString(a >= 10_000_000 ? "0.#" : "0.##", Us) + "M"
            : a >= 1_000 ? "$" + (a / 1_000).ToString(a >= 100_000 ? "0" : "0.#", Us) + "K"
            : "$" + a.ToString("0", Us);
        return v < 0 ? "−" + s : s;
    }

    /// <summary>Gridlines and left-axis labels; returns the y of a value.</summary>
    public static Func<double, double> YAxis(Canvas c, double left, double top, double right, double bottom, double max, Func<double, string> fmt, double min = 0)
    {
        if (!double.IsFinite(min)) min = 0;
        var (niceMax, step) = Nice(max - min);
        if (!(step > 0)) { niceMax = 1; step = 0.25; }
        niceMax += min;
        double Y(double v) => bottom - (v - min) / (niceMax - min) * (bottom - top);
        for (var v = min; v <= niceMax + step / 2; v += step)
        {
            var y = Y(v);
            LineTo(c, left, y, right, y, v == min ? Axis : Grid);
            Label(c, fmt(v), left - 6, y - 8, 11, null, TextAlignment.Right);
        }
        return Y;
    }

    /// <summary>Year labels under a band of columns: every few years, the year plus the primary's age.</summary>
    public static void XLabels(Canvas c, IReadOnlyList<int> years, IReadOnlyList<int>? ages, Func<int, double> xCenter, double y, double plotWidth)
    {
        var n = years.Count;
        if (n == 0) return;
        var every = Math.Max(1, (int)Math.Ceiling(n / Math.Max(1, plotWidth / 70)));
        if (every > 1 && every < 5) every = 5; else if (every > 5) every = (int)Math.Ceiling(every / 5.0) * 5;
        for (var i = 0; i < n; i++)
        {
            if (i % every != 0) continue;
            Label(c, years[i].ToString(Us), xCenter(i), y, 11, null, TextAlignment.Center);
            if (ages is not null && i < ages.Count) Label(c, "age " + ages[i], xCenter(i), y + 13, 10, null, TextAlignment.Center);
        }
    }

    /// <summary>A wrapping legend: swatch (or line) plus label in the text color.</summary>
    public static WrapPanel Legend(IEnumerable<(string Label, Brush Brush, bool IsLine, bool Dashed)> items)
    {
        var w = new WrapPanel { Gap = 14, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (label, brush, isLine, dashed) in items)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (isLine)
            {
                var l = new Line { X1 = 0, Y1 = 7, X2 = 18, Y2 = 7, Stroke = brush, StrokeThickness = 2, VerticalAlignment = VerticalAlignment.Center, Width = 18, Height = 14 };
                if (dashed) l.StrokeDashArray = [3, 2];
                sp.Children.Add(l);
            }
            else sp.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = brush, VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Ink2, VerticalAlignment = VerticalAlignment.Center });
            w.Children.Add(sp);
        }
        return w;
    }

    public static WrapPanel Legend(params (string Label, Brush Brush)[] items) => Legend(items.Select(i => (i.Label, i.Brush, false, false)));

    // ---------------------------------------------------------------- gauge

    /// <summary>The success ring: a 270° arc for the chance of success, a thin outer arc for the confidence band,
    /// ticks at 70% and 85%, and the percentage in the middle.</summary>
    public static Microsoft.UI.Xaml.Controls.Grid Gauge(double success, double low, double high, double size = 220)
    {
        success = double.IsFinite(success) ? Math.Clamp(success, 0, 1) : 0;
        low = double.IsFinite(low) ? Math.Clamp(low, 0, 1) : success;
        high = double.IsFinite(high) ? Math.Clamp(high, 0, 1) : success;
        var g = new Microsoft.UI.Xaml.Controls.Grid { Width = size, Height = size };
        var c = new Canvas { Width = size, Height = size };
        var cx = size / 2; var cy = size / 2; var r = size / 2 - 22;
        Arc(c, cx, cy, r, 0, 1, Track, 16);
        if (high > low) Arc(c, cx, cy, r + 15, Math.Clamp(low, 0, 1), Math.Clamp(high, 0, 1), Ink2, 4);
        if (success > 0.001) Arc(c, cx, cy, r, 0, Math.Clamp(success, 0, 1), StatusFor(success), 16);
        foreach (var t in new[] { 0.70, 0.85 })
        {
            var a = (135 + 270 * t) * Math.PI / 180;
            LineTo(c, cx + (r - 12) * Math.Cos(a), cy + (r - 12) * Math.Sin(a), cx + (r + 9) * Math.Cos(a), cy + (r + 9) * Math.Sin(a), Ink, 2);
        }
        g.Children.Add(c);
        var mid = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        mid.Children.Add(new TextBlock { Text = (success * 100).ToString("0", Us) + "%", FontSize = size * 0.22, FontWeight = FontWeights.SemiBold, FontFamily = Fluent.Display, Foreground = Ink, HorizontalAlignment = HorizontalAlignment.Center });
        mid.Children.Add(new TextBlock { Text = "chance of success", FontSize = 12, Foreground = Ink2, HorizontalAlignment = HorizontalAlignment.Center });
        g.Children.Add(mid);
        ToolTipService.SetToolTip(g, $"Success {success * 100:0}% · band {low * 100:0}–{high * 100:0}% (both return models and sampling)\nTicks: 70% (borderline) and 85% (on track)");
        return g;
    }

    private static void Arc(Canvas c, double cx, double cy, double r, double f0, double f1, Brush stroke, double thickness)
    {
        if (!double.IsFinite(f0) || !double.IsFinite(f1) || f1 - f0 < 0.002) return;
        var a0 = (135 + 270 * f0) * Math.PI / 180;
        var a1 = (135 + 270 * f1) * Math.PI / 180;
        var fig = new PathFigure { StartPoint = new Point(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0)), IsClosed = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1)), Size = new Size(r, r),
            IsLargeArc = (f1 - f0) * 270 > 180, SweepDirection = SweepDirection.Clockwise,
        });
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        c.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geo, Stroke = stroke, StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false,
        });
    }

    // ---------------------------------------------------------------- horizontal share bar

    /// <summary>One horizontal bar split into shares (percent), 2 px gaps, a tooltip per segment.</summary>
    public static Microsoft.UI.Xaml.Controls.Grid ShareBar(IEnumerable<(string Label, double Pct, Brush Brush, string Tip)> parts, double height = 18)
    {
        var g = new Microsoft.UI.Xaml.Controls.Grid { Height = height, ColumnSpacing = 2 };
        var col = 0;
        foreach (var (label, pct, brush, tip) in parts.Where(p => double.IsFinite(p.Pct) && p.Pct > 0.05))
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pct, GridUnitType.Star) });
            var b = new Border { Background = brush, CornerRadius = new CornerRadius(3) };
            ToolTipService.SetToolTip(b, tip);
            Microsoft.UI.Xaml.Controls.Grid.SetColumn(b, col++);
            g.Children.Add(b);
        }
        return g;
    }

    // ---------------------------------------------------------------- stacked bars + lines (by year)

    public sealed record Series(string Label, Brush Brush, double[] Values);
    public sealed record LineSeries(string Label, Brush Brush, double[] Values, bool Dashed = false);

    /// <summary>Stacked bars per year (2 px gaps, small rounded ends) with lines on the same dollar axis, a retirement
    /// marker and a tooltip per year. <paramref name="yFmt"/> formats the axis (return a mask for wealth totals).</summary>
    public static Box StackedBars(IReadOnlyList<int> years, IReadOnlyList<int>? ages, IReadOnlyList<Series> series, IReadOnlyList<LineSeries> lines,
        Func<int, string> tip, Func<double, string> yFmt, int? markYear = null, string markLabel = "Retire", double height = 300, Brush? outline = null, double[]? outlineOnTop = null)
    {
        return new Box(height, (c, w, h) =>
        {
            const double left = 64, right = 12, top = 10;
            var bottom = h - (ages is null ? 22 : 34);
            var n = years.Count;
            if (n == 0) return;
            var max = 0.0;
            for (var i = 0; i < n; i++)
            {
                var stack = series.Sum(s => i < s.Values.Length ? Math.Max(0, s.Values[i]) : 0) + (outlineOnTop is not null && i < outlineOnTop.Length ? Math.Max(0, outlineOnTop[i]) : 0);
                max = Math.Max(max, stack);
                foreach (var l in lines) if (i < l.Values.Length) max = Math.Max(max, l.Values[i]);
            }
            if (!double.IsFinite(max)) max = 1;
            var Y = YAxis(c, left, top, w - right, bottom, max * 1.04, yFmt);
            var slot = (w - left - right) / n;
            var bw = Math.Max(1, slot - 2);
            double X(int i) => left + i * slot + 1;
            double Xc(int i) => left + i * slot + slot / 2;
            for (var i = 0; i < n; i++)
            {
                var y0 = Y(0);
                foreach (var s in series)
                {
                    var v = i < s.Values.Length ? Math.Max(0, s.Values[i]) : 0;
                    if (v <= 0) continue;
                    var y1 = Y(0) - (Y(0) - Y(v)) - (Y(0) - y0);
                    var hgt = y0 - y1;
                    if (hgt >= 3) Rect(c, X(i), y1 + 1, bw, hgt - 2 < 1 ? hgt : hgt - 2, s.Brush, Math.Min(2, bw / 3));
                    else Rect(c, X(i), y1, bw, hgt, s.Brush);
                    y0 = y1;
                }
                if (outlineOnTop is not null && i < outlineOnTop.Length && outlineOnTop[i] > 0)
                {
                    var hgt = Y(0) - Y(outlineOnTop[i]);
                    var r = new Rectangle { Width = bw, Height = Math.Max(1, hgt - 1), Stroke = outline ?? Ink, StrokeThickness = 1.5, StrokeDashArray = [2, 2], IsHitTestVisible = false };
                    Canvas.SetLeft(r, X(i)); Canvas.SetTop(r, y0 - hgt);
                    c.Children.Add(r);
                }
            }
            foreach (var l in lines)
                Poly(c, Enumerable.Range(0, Math.Min(n, l.Values.Length)).Select(i => new Point(Xc(i), Y(l.Values[i]))), l.Brush, 2, l.Dashed);
            if (markYear is { } my && years.ToList().IndexOf(my) is var mi and >= 0)
            {
                LineTo(c, left + mi * slot, top, left + mi * slot, bottom, Ink2, 1, true);
                Label(c, markLabel, left + mi * slot + 4, top, 11, Ink);
            }
            XLabels(c, years, ages, Xc, bottom + 4, w - left - right);
            for (var i = 0; i < n; i++) HoverColumn(c, left + i * slot, top, slot, bottom - top, tip(i));
        });
    }

    // ---------------------------------------------------------------- fan chart

    /// <summary>Percentile bands (10-90 light, 25-75 stronger) and the median; optional comparison lines on top.
    /// The y axis uses <paramref name="yFmt"/> (masked for wealth until revealed); <paramref name="tip"/> per year.</summary>
    public static Box FanChart(IReadOnlyList<int> years, IReadOnlyList<int>? ages, double[] p10, double[] p25, double[] p50, double[] p75, double[] p90,
        Func<double, string> yFmt, Func<int, string> tip, int? markYear = null, IReadOnlyList<LineSeries>? extra = null, double height = 300, Brush? hue = null)
    {
        var color = (SolidColorBrush)(hue ?? Blue);
        return new Box(height, (c, w, h) =>
        {
            const double left = 64, right = 12, top = 10;
            var bottom = h - (ages is null ? 22 : 34);
            var n = years.Count;
            if (n < 2) return;
            var all = p90.Concat(p50).Concat(extra?.SelectMany(e => e.Values) ?? []).Where(double.IsFinite);
            var max = all.DefaultIfEmpty(1).Max();
            var Y = YAxis(c, left, top, w - right, bottom, max * 1.04, yFmt);
            var slot = (w - left - right) / (n - 1);
            double X(int i) => left + i * slot;
            List<Point> Pts(double[] a) => Enumerable.Range(0, Math.Min(n, a.Length)).Select(i => new Point(X(i), Y(Math.Max(0, a[i])))).ToList();
            if (p90.Length > 1 && p10.Length > 1) Area(c, Pts(p90), Pts(p10), Alpha(color, 0x38));
            if (p75.Length > 1 && p25.Length > 1) Area(c, Pts(p75), Pts(p25), Alpha(color, 0x70));
            if (p50.Length > 1) Poly(c, Pts(p50), color, 2.5);
            foreach (var e in extra ?? []) Poly(c, Pts(e.Values), e.Brush, 2, e.Dashed);
            if (markYear is { } my && years.ToList().IndexOf(my) is var mi and >= 0)
            {
                LineTo(c, X(mi), top, X(mi), bottom, Ink2, 1, true);
                Label(c, "Retire", X(mi) + 4, top, 11, Ink);
            }
            XLabels(c, years, ages, X, bottom + 4, w - left - right);
            for (var i = 0; i < n; i++) HoverColumn(c, X(i) - slot / 2, top, slot, bottom - top, tip(i));
        });
    }

    // ---------------------------------------------------------------- line chart (x = numbers)

    /// <summary>Lines over a shared numeric x (ages): break-even curves, glide path. Labels at each line's end.</summary>
    public static Box Lines(IReadOnlyList<(string Label, Brush Brush, double[] X, double[] Y, bool Dashed)> lines, Func<double, string> yFmt, Func<double, string> xFmt,
        Func<double, string>? tipAt = null, double? yMax = null, double height = 260, double xStep = 5, IReadOnlyList<(double X, string Label)>? markers = null)
    {
        return new Box(height, (c, w, h) =>
        {
            const double left = 64, top = 10;
            var right = 70.0;
            var bottom = h - 22;
            var xs = lines.SelectMany(l => l.X).Where(double.IsFinite).ToList();
            if (xs.Count < 2) return;
            double x0 = xs.Min(), x1 = xs.Max();
            if (x1 <= x0) x1 = x0 + 1;
            var max = yMax ?? lines.SelectMany(l => l.Y).Where(double.IsFinite).DefaultIfEmpty(1).Max();
            var Y = YAxis(c, left, top, w - right, bottom, max, yFmt);
            double X(double v) => left + (v - x0) / (x1 - x0) * (w - left - right);
            for (var v = Math.Ceiling(x0 / xStep) * xStep; xStep > 0 && v <= x1; v += xStep) Label(c, xFmt(v), X(v), bottom + 4, 11, null, TextAlignment.Center);
            foreach (var (label, brush, lx, ly, dashed) in lines)
            {
                var k = Math.Min(lx.Length, ly.Length);
                if (k < 1) continue;
                Poly(c, Enumerable.Range(0, k).Select(i => new Point(X(lx[i]), Y(ly[i]))), brush, 2, dashed);
                Label(c, label, X(lx[k - 1]) + 6, Y(ly[k - 1]) - 8, 11, Ink);
            }
            // Crossover markers (break-even ages): dashed verticals with a label.
            var mi = 0;
            foreach (var (mx, ml) in markers ?? [])
            {
                if (!double.IsFinite(mx) || mx < x0 || mx > x1) continue;
                Poly(c, [new Point(X(mx), top), new Point(X(mx), bottom)], Ink2, 1.2, true);
                Label(c, ml, X(mx) + 4, top + 2 + (mi++ % 3) * 14, 11, Ink, TextAlignment.Left, bold: true);
            }
            if (tipAt is not null)
            {
                var steps = (int)Math.Clamp(Math.Round(x1 - x0), 0, 400);
                var sw = (w - left - right) / Math.Max(1, steps);
                for (var i = 0; i <= steps; i++) HoverColumn(c, X(x0 + i) - sw / 2, top, sw, bottom - top, tipAt(x0 + i));
            }
        });
    }

    // ---------------------------------------------------------------- heatmap

    /// <summary>A diverging color for a signed value: blue for better, red for worse, grey at zero.</summary>
    public static SolidColorBrush Diverging(double v, double maxAbs)
    {
        if (!(maxAbs > 0) || !double.IsFinite(maxAbs) || !double.IsFinite(v)) return new SolidColorBrush(Mid);
        var t = Math.Clamp(Math.Abs(v) / maxAbs, 0, 1);
        t = Math.Sqrt(t); // spread the small differences
        var pole = v >= 0 ? Color.FromArgb(255, 0x23, 0x70, 0xCD) : Color.FromArgb(255, 0xC8, 0x3A, 0x3B);
        byte L(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return new SolidColorBrush(Color.FromArgb(255, L(Mid.R, pole.R), L(Mid.G, pole.G), L(Mid.B, pole.B)));
    }
}
