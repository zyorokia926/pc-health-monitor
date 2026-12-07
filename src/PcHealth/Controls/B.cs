using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PcHealth.Core;

namespace PcHealth.Controls;

/// <summary>Small builders so pages can be laid out in code with the app's styles.</summary>
public static class B
{
    public static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    public static Style S(string key) => Res<Style>(key);
    public static Brush Br(string key) => Res<Brush>(key);

    public static TextBlock T(string text, string style = "Body", double? size = null, Brush? fg = null, bool bold = false, bool wrap = false)
    {
        var t = new TextBlock { Text = Loc.T(text), Style = S(style) };
        if (size != null) t.FontSize = size.Value;
        if (fg != null) t.Foreground = fg;
        if (bold) t.FontWeight = FontWeights.SemiBold;
        t.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        if (!wrap) t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    public static TextBlock Icon(string glyph, double size = 16, Brush? fg = null)
    {
        var t = new TextBlock { Text = glyph, Style = S("Icon"), FontSize = size };
        if (fg != null) t.Foreground = fg;
        return t;
    }

    public static Border Card(UIElement child, double pad = 16)
    {
        var b = new Border { Style = S("CardBorder"), Child = child, Padding = new Thickness(pad) };
        return b;
    }

    public static StackPanel V(params UIElement?[] kids) => Stack(Orientation.Vertical, kids);
    public static StackPanel H(params UIElement?[] kids) => Stack(Orientation.Horizontal, kids);

    private static StackPanel Stack(Orientation o, UIElement?[] kids)
    {
        var s = new StackPanel { Orientation = o };
        foreach (var k in kids) if (k != null) s.Children.Add(k);
        return s;
    }

    /// <summary>Grid with columns like "Auto,*,120"; children fill the columns in order.</summary>
    public static Grid Cols(string spec, params UIElement?[] kids)
    {
        var g = new Grid();
        foreach (var part in spec.Split(',')) g.ColumnDefinitions.Add(new ColumnDefinition { Width = Len(part.Trim()) });
        int i = 0;
        foreach (var k in kids)
        {
            if (k != null)
            {
                Grid.SetColumn(k, i);
                g.Children.Add(k);
            }
            i++;
        }
        return g;
    }

    public static Grid Rows(string spec, params UIElement?[] kids)
    {
        var g = new Grid();
        foreach (var part in spec.Split(',')) g.RowDefinitions.Add(new RowDefinition { Height = Len(part.Trim()) });
        int i = 0;
        foreach (var k in kids)
        {
            if (k != null)
            {
                Grid.SetRow(k, i);
                g.Children.Add(k);
            }
            i++;
        }
        return g;
    }

    private static GridLength Len(string s) =>
        s == "Auto" ? GridLength.Auto : s.EndsWith('*') ? new GridLength(s.Length == 1 ? 1 : double.Parse(s[..^1]), GridUnitType.Star) : new GridLength(double.Parse(s));

    public static UniformGrid Uniform(int columns, params UIElement[] kids)
    {
        var g = new UniformGrid { Columns = columns };
        foreach (var k in kids) g.Children.Add(k);
        return g;
    }

    public static Button Btn(string text, Action onClick, string style = "Btn", string? glyph = null)
    {
        text = Loc.T(text);
        var content = glyph == null ? (object)text : H(Icon(glyph, 13, null).With(t => t.Margin = new Thickness(0, 0, 8, 0)), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = content, Style = S(style) };
        System.Windows.Automation.AutomationProperties.SetName(b, text); // screen readers and UI tests
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Border Pill(string text, Brush fg, double size = 11.5)
    {
        var c = fg is SolidColorBrush sc ? sc.Color : Colors.Gray;
        return new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 2, 10, 3),
            Background = new SolidColorBrush(Color.FromArgb(38, c.R, c.G, c.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, c.R, c.G, c.B)),
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = Loc.T(text), Foreground = fg, FontSize = size, FontWeight = FontWeights.SemiBold },
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static T With<T>(this T e, Action<T> set)
    {
        set(e);
        return e;
    }

    public static T Margin<T>(this T e, double l, double t, double r, double b) where T : FrameworkElement
    {
        e.Margin = new Thickness(l, t, r, b);
        return e;
    }

    public static UIElement Margin(this UIElement e, double l, double t, double r, double b)
    {
        if (e is FrameworkElement f) f.Margin = new Thickness(l, t, r, b);
        return e;
    }

    /// <summary>The app icon frame closest to the wanted pixel size (the .ico holds 16–256 px PNG frames).</summary>
    public static ImageSource? AppIcon(int px)
    {
        try
        {
            using var s = typeof(B).Assembly.GetManifestResourceStream("app.ico");
            if (s == null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            byte[] ico = ms.ToArray();
            // ICONDIR: 6 bytes, then 16-byte entries {w, h, …, size @8, offset @12}; our frames are PNG data
            int count = BitConverter.ToUInt16(ico, 4), best = -1, bestDiff = int.MaxValue;
            for (int i = 0; i < count; i++)
            {
                int w = ico[6 + i * 16];
                if (w == 0) w = 256;
                int diff = Math.Abs(w - px);
                if (diff < bestDiff) { bestDiff = diff; best = i; }
            }
            if (best < 0) return null;
            int size = BitConverter.ToInt32(ico, 6 + best * 16 + 8), offset = BitConverter.ToInt32(ico, 6 + best * 16 + 12);
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(ico, offset, size);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception) { return null; }
    }

    public static Border Divider() => new() { Height = 1, Background = Br("Edge"), Margin = new Thickness(0, 10, 0, 10) };

    /// <summary>One issue / advice row: colored icon, title, detail.</summary>
    public static UIElement IssueRow(Level level, string title, string detail)
    {
        var icon = Icon(Ui.LevelGlyph(level), 15, Ui.LevelBrush(level)).With(t => { t.VerticalAlignment = VerticalAlignment.Top; t.Margin = new Thickness(0, 2, 12, 0); });
        var body = V(T(title, "Body", 13, bold: true, wrap: true));
        if (!string.IsNullOrEmpty(detail)) body.Children.Add(T(detail, "Label", 12, wrap: true).Margin(0, 3, 0, 0));
        var g = Cols("Auto,*", icon, body);
        var c = Ui.LevelColor(level);
        return new Border
        {
            Child = g,
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Color.FromArgb(20, c.R, c.G, c.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, c.R, c.G, c.B)),
            BorderThickness = new Thickness(1),
        };
    }

    /// <summary>Label on the left, value on the right; for spec tables.</summary>
    private static readonly System.Text.RegularExpressions.Regex Technical = new(@"^(?=.*\d)[0-9A-Fa-f:.\-/, x\n\[\]]+$");

    /// <summary>Addresses, versions and IDs ("192.168.1.1", "10.0.26300", "00-1A-2B-…") are set in the mono font.</summary>
    public static bool LooksTechnical(string value)
    {
        value = value.Trim();
        if (value.Length is < 3 or > 400 || !Technical.IsMatch(value)) return false;
        // only real addresses, versions and IDs, not plain numbers like "16 / 24" or dates
        return TechShape.IsMatch(value);
    }

    private static readonly System.Text.RegularExpressions.Regex TechShape = new(
        @"\d+\.\d+\.\d+|[0-9A-Fa-f]{0,4}:[0-9A-Fa-f]{0,4}:|([0-9A-Fa-f]{2}-){3}|^[0-9A-Fa-f]{8,}$|^0x[0-9A-Fa-f]+$");

    public static UIElement KV(string key, string value, Brush? valueBrush = null)
    {
        var vt = T(value, "Body", 12.5, valueBrush).With(t => { t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; });
        if (LooksTechnical(value)) { vt.FontFamily = Res<FontFamily>("MonoFont"); vt.FontSize = 12; }
        var g = Cols("150,*", T(key, "Label", 12), vt);
        g.Margin = new Thickness(0, 3, 0, 3);
        return g;
    }

    public static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Padding = new Thickness(0, 0, 6, 0),
    };
}

/// <summary>A metric tile: title, big value, sub text and a chart.</summary>
public sealed class Tile : Border
{
    public readonly TextBlock Title, Value, Sub, Right;
    public readonly LineChart Chart;
    public readonly PieChart Pie = new() { Width = 112, Height = 112 };
    public readonly StackPanel Legend = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly Grid _pieBox;
    private readonly Button _toggle;
    private readonly StackPanel _body;
    /// <summary>Average / highest / lowest under the chart (shown in the line and the pie view).</summary>
    public StatStrip? Stats { get; private set; }
    public bool IsPie { get; private set; }
    /// <summary>Raised when the user switches between the line and the pie view.</summary>
    public event Action<Tile>? Toggled;

    public Tile(string title, Color color, Color? color2 = null, double chartHeight = 70, double max = 100, string? glyph = null)
    {
        Style = B.S("CardBorder");
        Padding = new Thickness(16, 14, 16, 12);
        Margin = new Thickness(0, 0, 12, 12);
        Title = B.T(title, "H2", 13).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Foreground = B.Br("Dim"); });
        Right = B.T("", "Caption", 11).With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; });
        Value = B.T("—", "Big", 28, new SolidColorBrush(color));
        Sub = B.T("", "Label", 11.5);
        Chart = new LineChart { Height = chartHeight, Color = color, Max = max, Margin = new Thickness(0, 10, 0, 0) };
        if (color2 != null) Chart.Color2 = color2.Value;
        _pieBox = B.Cols("Auto,*", Pie, Legend);
        _pieBox.Margin = new Thickness(0, 8, 0, 0);
        _pieBox.Visibility = Visibility.Collapsed;
        _toggle = new Button { Style = B.S("GhostBtn"), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(8, -4, -6, 0), Focusable = true };
        _toggle.Click += (_, e) => { SetPie(!IsPie); Toggled?.Invoke(this); e.Handled = true; };
        SetPie(false);
        // a small tinted badge with the part's icon in front of the title
        UIElement head = Title;
        if (glyph != null)
        {
            var badge = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 9, 0),
                Background = new SolidColorBrush(Color.FromArgb(Ui.Light ? (byte)30 : (byte)36, color.R, color.G, color.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(70, color.R, color.G, color.B)), BorderThickness = new Thickness(1),
                Child = B.Icon(glyph, 12.5, new SolidColorBrush(color)).With(t => t.HorizontalAlignment = HorizontalAlignment.Center),
            };
            head = B.H(badge, Title);
        }
        _body = B.V(B.Cols("*,Auto,Auto", head, Right, _toggle), Value.Margin(0, 6, 0, 0), Sub, Chart, _pieBox);
        Child = _body;
    }

    /// <summary>Adds the average / highest / lowest row; it follows the tile's chart.</summary>
    public Tile WithStats(Func<double, string> format, Func<int, string>? span, params (string Prefix, Color Color)[] series)
    {
        Chart.ShowStats = true;
        Stats = new StatStrip(format, series).Track(Chart, span);
        _body.Children.Add(Stats);
        return this;
    }

    public void SetPie(bool pie)
    {
        IsPie = pie;
        Chart.Visibility = pie ? Visibility.Collapsed : Visibility.Visible;
        _pieBox.Visibility = pie ? Visibility.Visible : Visibility.Collapsed;
        string tip = Loc.T(pie ? "線グラフで見る" : "円グラフで見る");
        _toggle.Content = B.Icon(pie ? "" : "", 13);
        _toggle.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(_toggle, $"{Title.Text}を{tip}");
    }

    /// <summary>Fills the pie and its legend: up to 5 named rows with their share.</summary>
    public void SetPie(IList<PieChart.Slice> slices, string center, string centerSub, Func<PieChart.Slice, string> valueText, IList<(string Label, string Value, Color Color)>? extra = null)
    {
        Pie.Center = center;
        Pie.CenterSub = centerSub;
        Pie.SetSlices(slices);
        var shown = Pie.Slices.ToList();
        var texts = shown.Select(valueText).ToList();
        // extra rows (for example receive / send) look like slices but are not drawn in the ring
        foreach (var (label, value, color) in extra ?? Array.Empty<(string, string, Color)>())
        {
            shown.Add(new PieChart.Slice(label, 0, color));
            texts.Add(value);
        }
        int rows = Math.Min(5, shown.Count);
        while (Legend.Children.Count < rows) Legend.Children.Add(LegendRow());
        while (Legend.Children.Count > rows) Legend.Children.RemoveAt(Legend.Children.Count - 1);
        for (int i = 0; i < Legend.Children.Count; i++)
        {
            var row = (Grid)Legend.Children[i];
            var sl = shown[i];
            var dotB = (Border)row.Children[0];
            bool empty = sl.Color == Ui.TrackC;
            dotB.Background = empty ? Brushes.Transparent : new LinearGradientBrush(Ui.Blend(sl.Color, Colors.White, 0.38), sl.Color, 45);
            dotB.BorderBrush = empty ? Ui.DimB : null;
            dotB.BorderThickness = new Thickness(empty ? 1.2 : 0);
            ((TextBlock)row.Children[2]).Foreground = empty ? Ui.DimB : B.Br("Ink");
            ((TextBlock)row.Children[1]).Text = sl.Label;
            Glide.Text((TextBlock)row.Children[2], texts[i]);
        }
    }

    private static Grid LegendRow()
    {
        var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = B.T("", "Label", 12).With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; });
        var val = B.T("", "Stat", 13).With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.Margin = new Thickness(8, 0, 0, 0); });
        var g = B.Cols("Auto,*,Auto", dot, name, val);
        g.Margin = new Thickness(0, 3, 0, 3);
        return g;
    }
}
