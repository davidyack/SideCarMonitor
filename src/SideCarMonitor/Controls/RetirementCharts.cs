using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace SideCarMonitor.Controls;

/// <summary>
/// Charts for the retirement view, drawn with XAML shapes on a Canvas (no chart library): a success gauge, stacked
/// bars with lines, a fan chart, a heat map, line curves and horizontal bars. Sizes are in design units × the kiosk's
/// UI scale. Every chart takes a formatter for its dollar axis so wealth charts can mask their labels while still
/// drawing their shape. Colours are chosen for the dark kiosk background (each ≥ 3:1 against it) and every series has
/// a text legend; tapping a bar or cell shows its numbers.
/// </summary>
internal static class RetirementCharts
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    private static double Font(string key) => Res<double>(key);
    internal static double Scale => Font("FontBody") / 14.0;

    public static Color C(string hex) => Color.FromArgb(255, Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));
    public static SolidColorBrush B(string hex, double opacity = 1) => new(C(hex)) { Opacity = opacity };

    // Series colours (dark background).
    public const string SsPrimary = "#4C9AFF", SsSpouse = "#9CC3FF", Pension = "#2DD4BF", Work = "#A1A1AA", Rmd = "#F59E0B",
        Taxable = "#34D399", PreTax = "#FB923C", Roth = "#C084FC", Cash = "#94A3B8", Conversion = "#F472B6", Tax = "#F87171", Spend = "#FFFFFF",
        Good = "#22C55E", Mid = "#EAB308", Bad = "#EF4444";

    public static string SuccessColor(double s) => s >= 0.85 ? Good : s >= 0.70 ? Mid : Bad;

    public static TextBlock Label(string text, double size, string? color = null, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = color is null ? Res<Brush>("MutedText") : B(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    /// <summary>A value at <paramref name="i"/>, or 0 past the end / for NaN and infinity (charts must never get either).</summary>
    private static double At(double[]? a, int i) => a is not null && i >= 0 && i < a.Length && double.IsFinite(a[i]) ? a[i] : 0;

    /// <summary>A finite point (a NaN or infinite coordinate in a Polyline / Polygon breaks WinUI layout).</summary>
    private static Point Pt(double x, double y) => new(double.IsFinite(x) ? Math.Clamp(x, -100_000, 100_000) : 0, double.IsFinite(y) ? Math.Clamp(y, -100_000, 100_000) : 0);

    /// <summary>A ring gauge: the success probability as an arc, the confidence band as a thinner arc outside it.</summary>
    public static FrameworkElement Gauge(double success, double low, double high, double size, string caption)
    {
        success = double.IsFinite(success) ? Math.Clamp(success, 0, 1) : 0;
        low = double.IsFinite(low) ? Math.Clamp(low, 0, 1) : success;
        high = double.IsFinite(high) ? Math.Clamp(high, 0, 1) : success;
        var canvas = new Canvas { Width = size, Height = size };
        var stroke = size * 0.11;
        var r = (size - stroke) / 2 - size * 0.04;
        var c = new Point(size / 2, size / 2);
        canvas.Children.Add(Arc(c, r, 0, 1, stroke, B("#2A3139")));
        canvas.Children.Add(Arc(c, r, 0, Math.Clamp(success, 0.0001, 0.9999), stroke, B(SuccessColor(success))));
        var bandR = r + stroke * 0.5 + size * 0.03;
        if (high > low) canvas.Children.Add(Arc(c, bandR, Math.Clamp(low, 0, 1), Math.Clamp(high, 0, 1), size * 0.025, B("#E5E7EB", 0.6)));
        var pct = new TextBlock { Text = $"{success * 100:0}%", FontSize = size * 0.22, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White) };
        pct.Measure(new Size(size, size));
        Canvas.SetLeft(pct, (size - pct.DesiredSize.Width) / 2);
        Canvas.SetTop(pct, size / 2 - pct.DesiredSize.Height * 0.62);
        canvas.Children.Add(pct);
        var cap = new TextBlock { Text = caption, FontSize = size * 0.075, Foreground = Res<Brush>("MutedText"), TextAlignment = TextAlignment.Center, Width = size * 0.6, TextWrapping = TextWrapping.Wrap };
        cap.Measure(new Size(size * 0.6, size));
        Canvas.SetLeft(cap, size * 0.2);
        Canvas.SetTop(cap, size / 2 + pct.DesiredSize.Height * 0.32);
        canvas.Children.Add(cap);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(canvas, $"Probability of success {success:P0}, range {low:P0} to {high:P0}");
        return canvas;
    }

    private static Microsoft.UI.Xaml.Shapes.Path Arc(Point c, double r, double from, double to, double thickness, Brush brush)
    {
        // 0 at the top, clockwise.
        Point P(double f) { var a = f * 2 * Math.PI - Math.PI / 2; return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }
        if (to - from >= 0.9999) { from = 0; to = 0.99999; }
        var fig = new PathFigure { StartPoint = P(from), IsClosed = false };
        fig.Segments.Add(new ArcSegment { Point = P(to), Size = new Size(r, r), SweepDirection = SweepDirection.Clockwise, IsLargeArc = to - from > 0.5 });
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        return new Microsoft.UI.Xaml.Shapes.Path { Data = geo, Stroke = brush, StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    }

    public sealed record Series(string Name, string Color, double[] Values);

    /// <summary>
    /// Stacked bars by year with optional lines (e.g. spending and tax) on the same axis. <paramref name="onTap"/> gets the
    /// bar index. Wide data scrolls sideways inside its own ScrollViewer.
    /// </summary>
    public static FrameworkElement StackedBars(string[] labels, IReadOnlyList<Series> stacks, IReadOnlyList<Series> lines, double height,
        Func<double, string> axis, Action<int>? onTap = null, double barWidth = 0)
    {
        var s = Scale;
        barWidth = barWidth > 0 ? barWidth : 14 * s;
        var gap = barWidth * 0.35;
        var left = 46 * s;
        var bottom = 18 * s;
        var n = labels.Length;
        var width = left + n * (barWidth + gap) + 10 * s;
        var max = Math.Max(1, Enumerable.Range(0, n).Select(i => Math.Max(stacks.Sum(x => Math.Max(0, At(x.Values, i))), lines.Count == 0 ? 0 : lines.Max(l => At(l.Values, i)))).DefaultIfEmpty(1).Max());
        max = Nice(max);
        var plotH = height - bottom - 6 * s;
        var canvas = new Canvas { Width = width, Height = height, Background = new SolidColorBrush(Colors.Transparent) };
        AxisLines(canvas, left, width, plotH, max, axis, s);
        for (var i = 0; i < n; i++)
        {
            var x = left + i * (barWidth + gap) + gap / 2;
            double acc = 0;
            foreach (var st in stacks)
            {
                var v = Math.Max(0, At(st.Values, i));
                if (v <= 0) continue;
                var h = v / max * plotH;
                var rect = new Rectangle { Width = barWidth, Height = Math.Max(1, h), Fill = B(st.Color) };
                Canvas.SetLeft(rect, x);
                Canvas.SetTop(rect, 4 * s + plotH - acc / max * plotH - h);
                canvas.Children.Add(rect);
                acc += v;
            }
            if (onTap is not null)
            {
                var hit = new Rectangle { Width = barWidth + gap, Height = plotH, Fill = new SolidColorBrush(Colors.Transparent) };
                var idx = i;
                hit.Tapped += (_, _) => { try { onTap(idx); } catch { /* a tap must never take the kiosk down */ } };
                Canvas.SetLeft(hit, x - gap / 2);
                Canvas.SetTop(hit, 4 * s);
                canvas.Children.Add(hit);
            }
            if (i % Math.Max(1, (int)Math.Ceiling(n / 12.0)) == 0)
            {
                var t = Label(labels[i], 9 * s);
                Canvas.SetLeft(t, x - 2 * s);
                Canvas.SetTop(t, height - bottom + 2 * s);
                canvas.Children.Add(t);
            }
        }
        foreach (var l in lines)
        {
            var pl = new Polyline { Stroke = B(l.Color), StrokeThickness = 2 * s, IsHitTestVisible = false };
            if (l.Color == Tax) pl.StrokeDashArray = [3, 2];
            for (var i = 0; i < n; i++)
                pl.Points.Add(Pt(left + i * (barWidth + gap) + gap / 2 + barWidth / 2, 4 * s + plotH - At(l.Values, i) / max * plotH));
            canvas.Children.Add(pl);
        }
        return new ScrollViewer { Content = canvas, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    /// <summary>Fan chart: shaded p10-p90 and p25-p75 bands with the median line; the axis formatter may mask values.</summary>
    public static FrameworkElement Fan(int[] ages, double[] p10, double[] p25, double[] p50, double[] p75, double[] p90, double width, double height,
        Func<double, string> axis, double[]? compare = null)
    {
        var s = Scale;
        var left = 46 * s; var bottom = 18 * s; var plotH = height - bottom - 6 * s; var plotW = width - left - 8 * s;
        var n = ages.Length;
        var canvas = new Canvas { Width = width, Height = height };
        if (n < 2) return canvas;
        var max = Nice(Math.Max(1, p90.Concat(compare ?? []).Where(double.IsFinite).DefaultIfEmpty(1).Max()));
        AxisLines(canvas, left, width, plotH, max, axis, s);
        double X(int i) => left + i * plotW / (n - 1);
        double Y(double v) => 4 * s + plotH - Math.Clamp(v, 0, max) / max * plotH;
        double[] Fit(double[] a) => Enumerable.Range(0, n).Select(i => At(a, i)).ToArray();
        canvas.Children.Add(Band(Fit(p10), Fit(p90), X, Y, B(SsPrimary, 0.18)));
        canvas.Children.Add(Band(Fit(p25), Fit(p75), X, Y, B(SsPrimary, 0.32)));
        var med = new Polyline { Stroke = B(SsPrimary), StrokeThickness = 2.5 * s };
        for (var i = 0; i < Math.Min(n, p50.Length); i++) med.Points.Add(Pt(X(i), Y(At(p50, i))));
        canvas.Children.Add(med);
        if (compare is { Length: > 1 })
        {
            var cmp = new Polyline { Stroke = B(Conversion), StrokeThickness = 2 * s, StrokeDashArray = [4, 2] };
            for (var i = 0; i < Math.Min(n, compare.Length); i++) cmp.Points.Add(Pt(X(i), Y(At(compare, i))));
            canvas.Children.Add(cmp);
        }
        for (var i = 0; i < n; i += Math.Max(1, n / 8))
        {
            var t = Label(ages[i].ToString(Us), 9 * s);
            Canvas.SetLeft(t, X(i) - 4 * s);
            Canvas.SetTop(t, height - bottom + 2 * s);
            canvas.Children.Add(t);
        }
        return canvas;
    }

    private static Polygon Band(double[] lo, double[] hi, Func<int, double> x, Func<double, double> y, Brush fill)
    {
        var poly = new Polygon { Fill = fill };
        for (var i = 0; i < hi.Length; i++) poly.Points.Add(Pt(x(i), y(At(hi, i))));
        for (var i = lo.Length - 1; i >= 0; i--) poly.Points.Add(Pt(x(i), y(At(lo, i))));
        return poly;
    }

    private static void AxisLines(Canvas canvas, double left, double width, double plotH, double max, Func<double, string> axis, double s)
    {
        for (var k = 0; k <= 4; k++)
        {
            var v = max * k / 4;
            var y = 4 * s + plotH - plotH * k / 4;
            canvas.Children.Add(new Line { X1 = left, X2 = width - 4 * s, Y1 = y, Y2 = y, Stroke = B("#FFFFFF", k == 0 ? 0.35 : 0.1), StrokeThickness = 1 });
            var t = Label(axis(v), 9 * s);
            t.Measure(new Size(left, 40 * s));
            Canvas.SetLeft(t, left - t.DesiredSize.Width - 3 * s);
            Canvas.SetTop(t, y - t.DesiredSize.Height / 2);
            canvas.Children.Add(t);
        }
    }

    /// <summary>Simple lines (e.g. cumulative Social Security by claiming age) with a legend.</summary>
    public static FrameworkElement Lines(int[] xs, IReadOnlyList<Series> series, double width, double height, Func<double, string> axis,
        IReadOnlyList<(double X, string Label, string Color)>? markers = null)
    {
        var s = Scale;
        var left = 46 * s; var bottom = 18 * s; var plotH = height - bottom - 6 * s; var plotW = width - left - 8 * s;
        var canvas = new Canvas { Width = width, Height = height };
        if (xs.Length < 2) return canvas;
        var max = Nice(Math.Max(1, series.Select(x => x.Values.Where(double.IsFinite).DefaultIfEmpty(0).Max()).DefaultIfEmpty(1).Max()));
        AxisLines(canvas, left, width, plotH, max, axis, s);
        double X(int i) => left + i * plotW / (xs.Length - 1);
        foreach (var se in series)
        {
            var pl = new Polyline { Stroke = B(se.Color), StrokeThickness = 2.5 * s };
            for (var i = 0; i < Math.Min(xs.Length, se.Values.Length); i++) pl.Points.Add(Pt(X(i), 4 * s + plotH - At(se.Values, i) / max * plotH));
            canvas.Children.Add(pl);
        }
        // Crossover markers (e.g. break-even ages): a dashed vertical line and a label at a decimal x.
        foreach (var (mx, ml, mc) in markers ?? [])
        {
            if (!double.IsFinite(mx) || mx < xs[0] || mx > xs[^1]) continue;
            var x = left + (mx - xs[0]) * plotW / (xs.Length - 1);
            canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = 4 * s, Y2 = 4 * s + plotH, Stroke = B(mc), StrokeThickness = 1.5 * s, StrokeDashArray = new DoubleCollection { 3, 3 } });
            var t = Label(ml, 10 * s, mc, bold: true);
            Canvas.SetLeft(t, x + 3 * s);
            Canvas.SetTop(t, 4 * s + (markers!.ToList().FindIndex(m => m.X == mx) % 3) * 14 * s);
            canvas.Children.Add(t);
        }
        for (var i = 0; i < xs.Length; i += Math.Max(1, xs.Length / 8))
        {
            var t = Label(xs[i].ToString(Us), 9 * s);
            Canvas.SetLeft(t, X(i) - 4 * s);
            Canvas.SetTop(t, height - bottom + 2 * s);
            canvas.Children.Add(t);
        }
        return canvas;
    }

    /// <summary>A heat map grid (rows × columns) with a colour from a value; tap a cell for its details.</summary>
    public static FrameworkElement Heat(string[] rowLabels, string[] colLabels, double[,] values, Func<double, string> color, Func<int, int, string> text,
        double cell, Action<int, int>? onTap = null, (int R, int C)? mark = null, (int R, int C)? best = null)
    {
        var s = Scale;
        var g = new Grid { ColumnSpacing = 2, RowSpacing = 2 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (var _ in colLabels) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cell) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var _ in rowLabels) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(cell * 0.7) });
        for (var c = 0; c < colLabels.Length; c++)
        {
            var t = Label(colLabels[c], 10 * s); t.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(t, c + 1); g.Children.Add(t);
        }
        for (var r = 0; r < rowLabels.Length; r++)
        {
            var t = Label(rowLabels[r], 10 * s); t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 4 * s, 0);
            Grid.SetRow(t, r + 1); g.Children.Add(t);
            for (var c = 0; c < colLabels.Length; c++)
            {
                var isMark = mark is { } m && m.R == r && m.C == c;
                var isBest = best is { } b && b.R == r && b.C == c;
                var cellB = new Border
                {
                    Background = B(color(values[r, c])), CornerRadius = new CornerRadius(2 * s),
                    BorderBrush = new SolidColorBrush(Colors.White), BorderThickness = new Thickness(isMark ? 2 * s : isBest ? 1.5 * s : 0),
                    Child = new TextBlock { Text = text(r, c), FontSize = 9 * s, Foreground = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = isBest ? FontWeights.Bold : FontWeights.Normal },
                };
                var (rr, cc) = (r, c);
                if (onTap is not null) cellB.Tapped += (_, _) => { try { onTap(rr, cc); } catch { /* never crash on a tap */ } };
                Grid.SetRow(cellB, r + 1); Grid.SetColumn(cellB, c + 1);
                g.Children.Add(cellB);
            }
        }
        return g;
    }

    /// <summary>A horizontal stacked bar of shares (e.g. Roth / pre-tax / taxable / HSA / cash) with a legend.</summary>
    public static FrameworkElement ShareBar(IReadOnlyList<(string Label, string Color, double Pct, string Detail)> parts, double height)
    {
        var s = Scale;
        var panel = new StackPanel { Spacing = 4 * s };
        var bar = new Grid { Height = height, CornerRadius = new CornerRadius(3 * s) };
        var total = Math.Max(0.0001, parts.Where(p => double.IsFinite(p.Pct) && p.Pct > 0).Sum(p => p.Pct));
        var col = 0;
        foreach (var p in parts.Where(p => double.IsFinite(p.Pct) && p.Pct > 0)) // GridLength(NaN / infinity) throws
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(p.Pct / total, GridUnitType.Star) });
            var r = new Rectangle { Fill = B(p.Color) };
            ToolTipService.SetToolTip(r, $"{p.Label}: {p.Pct:0.#}% · {p.Detail}");
            Grid.SetColumn(r, col++);
            bar.Children.Add(r);
        }
        panel.Children.Add(bar);
        var legend = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 150 * s };
        foreach (var p in parts)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 * s };
            row.Children.Add(new Rectangle { Width = 9 * s, Height = 9 * s, Fill = B(p.Color), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(Label($"{p.Label} {p.Pct:0}% · {p.Detail}", 10.5 * s, "#E5E7EB"));
            legend.Children.Add(row);
        }
        panel.Children.Add(legend);
        return panel;
    }

    /// <summary>A legend row of colour chips.</summary>
    public static FrameworkElement Legend(IEnumerable<(string Name, string Color)> items, bool dashedLast = false)
    {
        var s = Scale;
        var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 118 * s };
        foreach (var (name, color) in items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 * s, Margin = new Thickness(0, 0, 6 * s, 2 * s) };
            row.Children.Add(new Rectangle { Width = 10 * s, Height = color is Tax or Spend ? 2.5 * s : 10 * s, Fill = B(color), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(Label(name, 10.5 * s, "#E5E7EB"));
            wrap.Children.Add(row);
        }
        return wrap;
    }

    /// <summary>Rounds an axis maximum up to 1, 2, 2.5 or 5 × a power of ten.</summary>
    public static double Nice(double v)
    {
        if (!double.IsFinite(v) || v <= 0) return 1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (m * p >= v) return m * p;
        return 10 * p;
    }

    /// <summary>"$1.2M", "$350k", "$900".</summary>
    public static string Short(double v)
    {
        var a = Math.Abs(v);
        var s = a >= 1e6 ? $"${a / 1e6:0.#}M" : a >= 1e3 ? $"${a / 1e3:0}k" : $"${a:0}";
        return v < 0 ? "-" + s : s;
    }
}
