using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PcHealth.Core;

namespace PcHealth.Controls;

/// <summary>
/// Average, highest and lowest of what a chart shows, as a small table under the chart. It follows
/// the chart by itself: when the chart gets new data the numbers count to their new values.
/// The marks in the header match the chart (dashed line = average, dot = highest, ring = lowest).
/// </summary>
public sealed class StatStrip : Border
{
    private readonly Grid _grid = new();
    private readonly List<(TextBlock Avg, TextBlock Max, TextBlock Min)> _rows = new();
    private readonly TextBlock _span;
    private readonly Func<double, string> _format;
    private LineChart? _chart;
    private Func<int, string>? _spanText;

    /// <summary>"last 60 seconds" style text for a window of <paramref name="n"/> one-second samples.</summary>
    public static string Recent(int n) => n <= 0 ? "" : Loc.English
        ? (n < 120 ? $"last {n} s" : $"last {n / 60} min")
        : (n < 120 ? $"直近 {n} 秒" : $"直近 {n / 60} 分");

    public StatStrip(Func<double, string> format, params (string Prefix, Color Color)[] series)
    {
        _format = format;
        if (series.Length == 0) series = new[] { ("", Colors.Transparent) };
        Margin = new Thickness(0, 10, 0, 0);
        Padding = new Thickness(0, 7, 0, 0);
        BorderBrush = B.Br("Edge");
        BorderThickness = new Thickness(0, 1, 0, 0);
        Child = _grid;
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star), GridLength.Auto })
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        for (int r = 0; r <= series.Length; r++) _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var dim = B.Br("Dim");
        Put(Head(AvgMark(dim), "平均"), 0, 1);
        Put(Head(new Ellipse { Width = 6, Height = 6, Fill = dim }, "最大"), 0, 2);
        Put(Head(new Ellipse { Width = 6, Height = 6, Stroke = dim, StrokeThickness = 1.3 }, "最小"), 0, 3);
        _span = B.T("", "Caption").With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.Foreground = B.Br("Faint"); t.Margin = new Thickness(8, 0, 0, 0); });
        Put(_span, 0, 4);

        for (int i = 0; i < series.Length; i++)
        {
            var (prefix, color) = series[i];
            if (prefix.Length > 0)
            {
                var dot = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(color), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
                Put(B.H(dot, B.T(prefix, "Caption").With(t => t.VerticalAlignment = VerticalAlignment.Center)).Margin(0, 2, 12, 0), i + 1, 0);
            }
            TextBlock V() => new TextBlock { Text = "—", Style = B.S("Stat"), Margin = new Thickness(0, 2, 6, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            var row = (V(), V(), V());
            Put(row.Item1, i + 1, 1);
            Put(row.Item2, i + 1, 2);
            Put(row.Item3, i + 1, 3);
            _rows.Add(row);
        }
    }

    private static UIElement AvgMark(Brush b) => new Line { X1 = 0, X2 = 11, Y1 = 0, Y2 = 0, Stroke = b, StrokeThickness = 1.4, StrokeDashArray = new DoubleCollection { 2.2, 1.6 }, VerticalAlignment = VerticalAlignment.Center };

    private static UIElement Head(UIElement mark, string text)
    {
        if (mark is FrameworkElement f) { f.Margin = new Thickness(0, 0, 5, 0); f.VerticalAlignment = VerticalAlignment.Center; }
        return B.H(mark, B.T(text, "Caption").With(t => t.VerticalAlignment = VerticalAlignment.Center));
    }

    private void Put(UIElement e, int row, int col)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        _grid.Children.Add(e);
    }

    /// <summary>Follows a chart: rows are its first and (if given) second line.</summary>
    public StatStrip Track(LineChart chart, Func<int, string>? span = null)
    {
        _chart = chart;
        _spanText = span;
        chart.DataChanged += _ => Refresh();
        Refresh();
        return this;
    }

    /// <summary>Follows a bar chart (one row).</summary>
    public StatStrip Track(BarChart chart, Func<int, string>? span = null)
    {
        chart.DataChanged += c =>
        {
            Set(0, c.Stats());
            if (span != null) _span.Text = span(c.Count);
        };
        Set(0, chart.Stats());
        return this;
    }

    public void Refresh()
    {
        if (_chart == null) return;
        for (int i = 0; i < _rows.Count; i++) Set(i, _chart.Stats(i == 1));
        if (_spanText != null) _span.Text = _spanText(Math.Min(_chart.Capacity, (_chart.Values?.Length ?? 0)));
    }

    public void SetSpan(string text) => _span.Text = Loc.T(text);

    public void Set(int row, ChartStats? st)
    {
        if (row >= _rows.Count) return;
        var (a, mx, mn) = _rows[row];
        if (st is not { } s)
        {
            Glide.Text(a, "—");
            Glide.Text(mx, "—");
            Glide.Text(mn, "—");
            return;
        }
        Glide.Text(a, _format(s.Avg));
        Glide.Text(mx, _format(s.Max));
        Glide.Text(mn, _format(s.Min));
    }
}
