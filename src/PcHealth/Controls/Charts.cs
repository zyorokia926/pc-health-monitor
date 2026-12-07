using System.Windows;
using System.Windows.Media;
using PcHealth.Core;

namespace PcHealth.Controls;

/// <summary>
/// Scrolling area chart with a gradient fill. Each new sample does not jump in:
/// the drawn series slides left over the time until the next sample is expected,
/// driven by a WPF animation, so the line moves smoothly at the screen's frame rate.
/// </summary>
/// <summary>Average, highest and lowest of the samples a chart shows (indexes are into the whole array).</summary>
public readonly record struct ChartStats(double Avg, double Max, double Min, int Count, int MaxAt, int MinAt);

public sealed class LineChart : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = Dp<double[]?>(nameof(Values), null);
    public static readonly DependencyProperty Values2Property = Dp<double[]?>(nameof(Values2), null);
    public static readonly DependencyProperty MaxProperty = Dp(nameof(Max), 100.0);
    public static readonly DependencyProperty CapacityProperty = Dp(nameof(Capacity), 60);
    public static readonly DependencyProperty ColorProperty = Dp(nameof(Color), Color.FromRgb(0x22, 0xD3, 0xEE));
    public static readonly DependencyProperty Color2Property = Dp(nameof(Color2), Color.FromRgb(0xF4, 0x72, 0xB6));
    public static readonly DependencyProperty ShowGridProperty = Dp(nameof(ShowGrid), true);
    public static readonly DependencyProperty ThicknessProperty = Dp(nameof(Thickness), 1.6);
    public static readonly DependencyProperty FillOpacityProperty = Dp(nameof(FillOpacity), 0.45);
    public static readonly DependencyProperty AutoFloorProperty = Dp(nameof(AutoFloor), 1024.0);
    public static readonly DependencyProperty SmoothProperty = Dp(nameof(Smooth), true);
    public static readonly DependencyProperty ShowStatsProperty = Dp(nameof(ShowStats), false);

    /// <summary>Draws a dashed average line and marks the highest and lowest points of the first line.</summary>
    public bool ShowStats { get => (bool)GetValue(ShowStatsProperty); set => SetValue(ShowStatsProperty, value); }
    /// <summary>When set, the average line and the marks carry small value labels.</summary>
    public Func<double, string>? StatFormat { get; set; }
    /// <summary>Leave 0 out of the average, highest and lowest (sensors that read 0 when they have no value).</summary>
    public bool StatsSkipZero { get; set; }
    /// <summary>Raised when the drawn data changes (new values or a new window size).</summary>
    public event Action<LineChart>? DataChanged;

    /// <summary>Average, highest and lowest of the last <paramref name="cap"/> values, leaving gaps (NaN) out.</summary>
    public static ChartStats? StatsOf(double[]? v, int cap, bool skipZero = false)
    {
        if (v is not { Length: > 0 }) return null;
        int n = Math.Min(v.Length, Math.Max(cap, 1)), start = v.Length - n;
        double sum = 0, max = double.MinValue, min = double.MaxValue;
        int count = 0, maxAt = -1, minAt = -1;
        for (int i = start; i < v.Length; i++)
        {
            double x = v[i];
            if (double.IsNaN(x) || double.IsInfinity(x) || (skipZero && x <= 0)) continue;
            sum += x;
            count++;
            if (x > max) { max = x; maxAt = i; }
            if (x < min) { min = x; minAt = i; }
        }
        return count == 0 ? null : new ChartStats(sum / count, max, min, count, maxAt, minAt);
    }

    /// <summary>Stats of the first (or second) line over the visible window.</summary>
    public ChartStats? Stats(bool second = false) => StatsOf(second ? Values2 : Values, Capacity, StatsSkipZero);

    /// <summary>Smallest scale top when scaling to the data.</summary>
    public double AutoFloor { get => (double)GetValue(AutoFloorProperty); set => SetValue(AutoFloorProperty, value); }

    private static DependencyProperty Dp<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(LineChart), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    public double[]? Values { get => (double[]?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public double[]? Values2 { get => (double[]?)GetValue(Values2Property); set => SetValue(Values2Property, value); }
    /// <summary>Top of the scale. 0 or less = scale to the data.</summary>
    public double Max { get => (double)GetValue(MaxProperty); set => SetValue(MaxProperty, value); }
    public int Capacity { get => (int)GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }
    public Color Color { get => (Color)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }
    public Color Color2 { get => (Color)GetValue(Color2Property); set => SetValue(Color2Property, value); }
    public bool ShowGrid { get => (bool)GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public double FillOpacity { get => (double)GetValue(FillOpacityProperty); set => SetValue(FillOpacityProperty, value); }
    /// <summary>Slide smoothly between samples (on by default).</summary>
    public bool Smooth { get => (bool)GetValue(SmoothProperty); set => SetValue(SmoothProperty, value); }

    /// <summary>The scale top for the current data (for axis labels).</summary>
    public double UsedMax
    {
        get
        {
            double max = Max;
            if (max > 0) return max;
            double m = 0;
            foreach (var arr in new[] { Values, Values2 })
                if (arr != null)
                    foreach (var x in arr)
                        if (!double.IsNaN(x) && !double.IsInfinity(x) && x > m) m = x;
            return NiceMax(Math.Max(m * 1.1, AutoFloor));
        }
    }

    private static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Ui.GridC), 1));

    private static Pen Frozen(Pen p) { p.Freeze(); return p; }

    // the series and the end dot live in child visuals so they can be moved by
    // composition-thread animations without redrawing every frame
    private readonly DrawingVisual _series = new();
    private readonly DrawingVisual _dot1 = new(), _dot2 = new();
    private readonly DrawingVisual _avg = new();
    private readonly TranslateTransform _avgSlide = new();
    private double _avgY = double.NaN;
    private readonly TranslateTransform _slide = new();
    private readonly TranslateTransform _dot1Slide = new(), _dot2Slide = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private double _lastSample = -1;     // seconds on _clock when the last new sample arrived
    private double _interval = 1.0;      // smoothed time between samples
    private bool _newSample;
    private bool _skipSlide = true;
    private double _lastDotY = double.NaN, _lastDot2Y = double.NaN;

    public LineChart()
    {
        ClipToBounds = true;
        _series.Transform = _slide;
        _dot1.Transform = _dot1Slide;
        _dot2.Transform = _dot2Slide;
        _avg.Transform = _avgSlide;
        AddVisualChild(_series);
        AddVisualChild(_avg);
        AddVisualChild(_dot2);
        AddVisualChild(_dot1);
    }

    protected override int VisualChildrenCount => 4;
    protected override Visual GetVisualChild(int index) => index switch { 0 => _series, 1 => _avg, 2 => _dot2, _ => _dot1 };

    public static double NiceMax(double v)
    {
        if (v <= 0) return 1;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 1.25, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10 })
            if (v <= m * mag) return m * mag;
        return 10 * mag;
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ValuesProperty || e.Property == Values2Property)
        {
            if (!ReferenceEquals(e.OldValue, e.NewValue)) { _newSample = true; DataChanged?.Invoke(this); }
        }
        else if (e.Property == CapacityProperty && !Equals(e.OldValue, e.NewValue)) { _skipSlide = true; DataChanged?.Invoke(this); }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        _skipSlide = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (ShowGrid)
        {
            for (int i = 1; i < 4; i++)
            {
                double y = Math.Round(h * i / 4) + 0.5;
                dc.DrawLine(GridPen, new Point(0, y), new Point(w, y));
            }
            for (int i = 1; i < 6; i++)
            {
                double x = Math.Round(w * i / 6) + 0.5;
                dc.DrawLine(GridPen, new Point(x, 0), new Point(x, h));
            }
        }
        double max = UsedMax;
        int cap = Math.Max(Capacity, 2);
        double step = w / (cap - 1);

        // the right end of each line, before and after this sample
        double? y1 = EndY(Values, max, h), y2 = EndY(Values2, max, h);

        var st = ShowStats ? Stats() : null;
        using (var sc = _series.RenderOpen())
        {
            if (Values2 != null) DrawSeries(sc, Values2, Color2, max, w, h, step, cap);
            if (Values != null) DrawSeries(sc, Values, Color, max, w, h, step, cap);
            if (st is { Count: >= 2 } ms && Values != null) DrawMarks(sc, Values, ms, max, w, h, step, cap);
        }
        bool resetAvg = _skipSlide || double.IsNaN(_avgY);
        using (var ac = _avg.RenderOpen())
        {
            if (st is { Count: >= 2 } avs)
            {
                double ay = Y(avs.Avg, max, h);
                // the line covers only the part of the chart that has data (a fresh chart fills from the right)
                double x0 = Math.Max(0, w - (Math.Min(Values!.Length, cap) - 1) * step);
                ac.DrawLine(AvgPen(Color), new Point(x0, 0.5), new Point(w, 0.5));
                if (StatFormat != null) DrawTag(ac, Loc.T("平均") + " " + StatFormat(avs.Avg), new Point(x0 + 6, 0), ay >= 18, Color, alignLeft: true);
                if (resetAvg || Glide.Off)
                {
                    _avgSlide.BeginAnimation(TranslateTransform.YProperty, null);
                    _avgSlide.Y = ay;
                }
                else if (Math.Abs(ay - _avgY) > 0.2)
                {
                    var anim = new System.Windows.Media.Animation.DoubleAnimation(ay, TimeSpan.FromSeconds(0.45)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut } };
                    _avgSlide.BeginAnimation(TranslateTransform.YProperty, anim, System.Windows.Media.Animation.HandoffBehavior.SnapshotAndReplace);
                }
                _avgY = ay;
            }
            else _avgY = double.NaN;
        }

        bool slide = false;
        double duration = 0;
        if (_newSample)
        {
            _newSample = false;
            double now = _clock.Elapsed.TotalSeconds;
            if (_lastSample >= 0)
            {
                double dt = now - _lastSample;
                if (dt is > 0.15 and < 5)
                {
                    _interval = _interval * 0.7 + dt * 0.3;
                    slide = Smooth && !_skipSlide && !Glide.Off;
                }
            }
            _lastSample = now;
            duration = Math.Clamp(_interval, 0.2, 5);
        }
        _skipSlide = false;

        // where the end dots appear right now (they may be mid-animation)
        double prev1 = double.IsNaN(_lastDotY) ? (y1 ?? 0) : _lastDotY + _dot1Slide.Y;
        double prev2 = double.IsNaN(_lastDot2Y) ? (y2 ?? 0) : _lastDot2Y + _dot2Slide.Y;
        using (var dd = _dot2.RenderOpen())
            if (y2 is double b) DrawDot(dd, Color2, new Point(w, b));
        using (var dd = _dot1.RenderOpen())
            if (y1 is double a) DrawDot(dd, Color, new Point(w, a));

        if (slide)
        {
            // keep the series exactly where it is on screen, then let it travel one step left
            double from = Math.Clamp(_slide.X + step, 0, step * 2);
            var anim = new System.Windows.Media.Animation.DoubleAnimation(from, 0, TimeSpan.FromSeconds(duration));
            _slide.BeginAnimation(TranslateTransform.XProperty, anim, System.Windows.Media.Animation.HandoffBehavior.SnapshotAndReplace);
            SlideDot(_dot1Slide, y1, prev1, duration);
            SlideDot(_dot2Slide, y2, prev2, duration);
        }
        else if (_lastSample < 0 || duration > 0 || double.IsNaN(_lastDotY))
        {
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _dot1Slide.BeginAnimation(TranslateTransform.YProperty, null);
            _dot2Slide.BeginAnimation(TranslateTransform.YProperty, null);
            _slide.X = 0;
            _dot1Slide.Y = _dot2Slide.Y = 0;
        }
        if (y1 is double c) _lastDotY = c;
        if (y2 is double d) _lastDot2Y = d;
    }

    private static void SlideDot(TranslateTransform t, double? y, double prev, double duration)
    {
        if (y is not double now) return;
        var anim = new System.Windows.Media.Animation.DoubleAnimation(prev - now, 0, TimeSpan.FromSeconds(duration));
        t.BeginAnimation(TranslateTransform.YProperty, anim, System.Windows.Media.Animation.HandoffBehavior.SnapshotAndReplace);
    }

    private static double Y(double v, double max, double h) => h - Math.Clamp(v / max, 0, 1) * (h - 2) - 1;

    private static double? EndY(double[]? v, double max, double h) =>
        v is { Length: > 0 } && !double.IsNaN(v[^1]) && !double.IsInfinity(v[^1]) ? Y(v[^1], max, h) : null;

    private static readonly Dictionary<Color, Pen> AvgPens = new();

    private static Pen AvgPen(Color c)
    {
        if (AvgPens.TryGetValue(c, out var p)) return p;
        p = new Pen(new SolidColorBrush(Color.FromArgb(Ui.Light ? (byte)200 : (byte)170, c.R, c.G, c.B)), 1.1) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0), DashCap = PenLineCap.Flat };
        p.Freeze();
        AvgPens[c] = p;
        return p;
    }

    private static readonly Typeface TagFace = new(new FontFamily("Segoe UI Variable Small, Segoe UI, Yu Gothic UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush TagBg = Ui.Frozen(new SolidColorBrush(Color.FromArgb(215, Ui.ChartBgC.R, Ui.ChartBgC.G, Ui.ChartBgC.B)));

    /// <summary>A small value label in a rounded box, above or below a point (kept inside the chart).</summary>
    private void DrawTag(DrawingContext dc, string text, Point at, bool above, Color c, bool alignLeft = false)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, TagFace, 10, Ui.InkB, dpi);
        double tw = ft.WidthIncludingTrailingWhitespace + 8, th = ft.Height + 2;
        double x = alignLeft ? Math.Max(1, Math.Min(at.X, ActualWidth - tw - 1)) : Math.Clamp(at.X - tw / 2, 1, Math.Max(1, ActualWidth - tw - 1));
        double y = above ? at.Y - th - 4 : at.Y + 4;
        var box = new Rect(x, y, tw, th);
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(110, c.R, c.G, c.B)), 1);
        edge.Freeze();
        dc.DrawRoundedRectangle(TagBg, edge, box, 4, 4);
        dc.DrawText(ft, new Point(x + 4, y + 1));
    }

    /// <summary>Marks the highest (filled) and lowest (ring) points of the visible window.</summary>
    private void DrawMarks(DrawingContext dc, double[] v, ChartStats st, double max, double w, double h, double step, int cap)
    {
        int n = Math.Min(v.Length, cap), start = v.Length - n;
        Point P(int i) => new(w - (n - 1 - (i - start)) * step, Y(v[i], max, h));
        if (st.MaxAt < start || st.MinAt < start) return;
        Point pMax = P(st.MaxAt), pMin = P(st.MinAt);
        if (Math.Abs(pMax.Y - pMin.Y) < 8) return;   // a flat line: nothing to point at
        var c = Color;
        var ring = new Pen(new SolidColorBrush(Ui.ChartBgC), 1.6);
        ring.Freeze();
        var fill = new SolidColorBrush(c);
        fill.Freeze();
        var stroke = new Pen(fill, 1.6);
        stroke.Freeze();
        dc.DrawEllipse(fill, ring, pMax, 3.6, 3.6);
        dc.DrawEllipse(Ui.ChartBgB, stroke, pMin, 3, 3);
        if (StatFormat == null) return;
        DrawTag(dc, Loc.T("最大") + " " + StatFormat(st.Max), pMax, pMax.Y >= 22, c);
        DrawTag(dc, Loc.T("最小") + " " + StatFormat(st.Min), pMin, pMin.Y > h - 22, c);
    }

    private void DrawSeries(DrawingContext dc, double[] v, Color c, double max, double w, double h, double step, int cap)
    {
        if (v.Length < 2) return;
        int n = Math.Min(v.Length, cap);
        int start = v.Length - n;
        // when the chart is full, one more point off the left edge keeps it filled while sliding
        bool pad = n >= cap;
        var fill = new LinearGradientBrush(Color.FromArgb((byte)(255 * FillOpacity), c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
        fill.Freeze();
        var pen = new Pen(new SolidColorBrush(c), Thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        // gaps (NaN, for example minutes with no record) split the line into pieces
        var area = new StreamGeometry();
        var line = new StreamGeometry();
        var lone = new List<Point>();
        using (var ga = area.Open())
        using (var gl = line.Open())
        {
            var seg = new List<Point>();
            void Flush()
            {
                if (seg.Count >= 2)
                {
                    ga.BeginFigure(new Point(seg[0].X, h), true, true);
                    ga.PolyLineTo(seg, true, true);
                    ga.LineTo(new Point(seg[^1].X, h), true, false);
                    gl.BeginFigure(seg[0], false, false);
                    gl.PolyLineTo(seg, true, true);
                }
                else if (seg.Count == 1) lone.Add(seg[0]);
                seg.Clear();
            }
            for (int i = pad ? -1 : 0; i < n; i++)
            {
                double val = i >= 0 ? v[start + i] : start > 0 ? v[start - 1] : v[start];
                if (double.IsNaN(val) || double.IsInfinity(val)) { Flush(); continue; }
                seg.Add(new Point(w - (n - 1 - i) * step, Y(val, max, h)));
            }
            Flush();
        }
        area.Freeze();
        line.Freeze();
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, pen, line);
        if (lone.Count > 0)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            foreach (var p in lone) dc.DrawEllipse(b, null, p, Thickness, Thickness);
        }
    }

    private void DrawDot(DrawingContext dc, Color c, Point p)
    {
        var glow = new SolidColorBrush(Color.FromArgb(70, c.R, c.G, c.B));
        glow.Freeze();
        dc.DrawEllipse(glow, null, p, Thickness + 4, Thickness + 4);
        dc.DrawEllipse(new SolidColorBrush(c), null, p, Thickness + 1.2, Thickness + 1.2);
    }
}

/// <summary>270° ring gauge with a gradient arc.</summary>
public sealed class RingGauge : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = Dp(nameof(Value), 0.0);
    public static readonly DependencyProperty RingThicknessProperty = Dp(nameof(RingThickness), 10.0);
    public static readonly DependencyProperty StartColorProperty = Dp(nameof(StartColor), Color.FromRgb(0x22, 0xD3, 0xEE));
    public static readonly DependencyProperty EndColorProperty = Dp(nameof(EndColor), Color.FromRgb(0x81, 0x8C, 0xF8));

    private static DependencyProperty Dp<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(RingGauge), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 to 1.</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double RingThickness { get => (double)GetValue(RingThicknessProperty); set => SetValue(RingThicknessProperty, value); }
    public Color StartColor { get => (Color)GetValue(StartColorProperty); set => SetValue(StartColorProperty, value); }
    public Color EndColor { get => (Color)GetValue(EndColorProperty); set => SetValue(EndColorProperty, value); }

    private static readonly Brush TrackBrush = Ui.Frozen(new SolidColorBrush(Ui.TrackC));
    private readonly Glide.Value _v = new();
    private readonly Glide.Tint _c1 = new(), _c2 = new();

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 8) return;
        double shownV = _v.Step(this, Math.Clamp(Value, 0, 1));
        var sc = Glide.Mix(this, _c1, StartColor); var ec = Glide.Mix(this, _c2, EndColor);
        double t = RingThickness;
        double r = (size - t) / 2;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var track = new Pen(TrackBrush, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, track, Arc(c, r, 135, 270));
        double v = shownV;
        if (v <= 0.002) return;
        var brush = new LinearGradientBrush(sc, ec, 0) { StartPoint = new Point(0, 1), EndPoint = new Point(1, 0) };
        var glow = new Pen(new SolidColorBrush(Color.FromArgb(40, ec.R, ec.G, ec.B)), t + 6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var pen = new Pen(brush, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var arc = Arc(c, r, 135, 270 * v);
        dc.DrawGeometry(null, glow, arc);
        dc.DrawGeometry(null, pen, arc);
    }

    private static Geometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        sweepDeg = Math.Min(sweepDeg, 359.9);
        Point P(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(startDeg), false, false);
            ctx.ArcTo(P(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>Rounded horizontal meter with a gradient fill.</summary>
public sealed class BarMeter : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = Dp(nameof(Value), 0.0);
    public static readonly DependencyProperty StartColorProperty = Dp(nameof(StartColor), Color.FromRgb(0x22, 0xD3, 0xEE));
    public static readonly DependencyProperty EndColorProperty = Dp(nameof(EndColor), Color.FromRgb(0x81, 0x8C, 0xF8));

    private static DependencyProperty Dp<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(BarMeter), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Color StartColor { get => (Color)GetValue(StartColorProperty); set => SetValue(StartColorProperty, value); }
    public Color EndColor { get => (Color)GetValue(EndColorProperty); set => SetValue(EndColorProperty, value); }

    private static readonly Brush TrackBrush = Ui.Frozen(new SolidColorBrush(Ui.TrackC));
    private readonly Glide.Value _v = new();
    private readonly Glide.Tint _c1 = new(), _c2 = new();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        double r = h / 2;
        dc.DrawRoundedRectangle(TrackBrush, null, new Rect(0, 0, w, h), r, r);
        double v = _v.Step(this, Math.Clamp(Value, 0, 1));
        var sc = Glide.Mix(this, _c1, StartColor); var ec = Glide.Mix(this, _c2, EndColor);
        if (v <= 0.001) return;
        var brush = new LinearGradientBrush(sc, ec, 0) { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(w, 0) };
        dc.DrawRoundedRectangle(brush, null, new Rect(0, 0, Math.Max(h, w * v), h), r, r);
    }
}

/// <summary>Stacked bar, e.g. memory in use / modified / standby / free.</summary>
public sealed class StackBar : FrameworkElement
{
    private (double Value, Brush Brush)[] _parts = Array.Empty<(double, Brush)>();
    private Glide.Value[] _shown = Array.Empty<Glide.Value>();

    public void SetParts(params (double Value, Brush Brush)[] parts)
    {
        _parts = parts;
        if (_shown.Length != parts.Length) _shown = Enumerable.Range(0, parts.Length).Select(i => i < _shown.Length ? _shown[i] : new Glide.Value()).ToArray();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2) return;
        double total = _parts.Sum(p => Math.Max(0, p.Value));
        if (total <= 0) return;
        var fr = _parts.Select((p, i) => _shown[i].Step(this, Math.Max(0, p.Value) / total)).ToArray();
        double ftotal = fr.Sum();
        if (ftotal <= 0) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 6, 6));
        double x = 0;
        for (int i = 0; i < _parts.Length; i++)
        {
            var b = _parts[i].Brush;
            double pw = w * fr[i] / ftotal;
            dc.DrawRectangle(b, null, new Rect(x, 0, pw, h));
            x += pw;
            if (x < w - 1) dc.DrawRectangle(Brushes.Black, null, new Rect(x - 0.5, 0, 1, h));
        }
        dc.Pop();
    }
}

/// <summary>Vertical bar chart with labels under the bars and a value tip on hover.</summary>
public sealed class BarChart : FrameworkElement
{
    private double[] _values = Array.Empty<double>();
    private string[] _labels = Array.Empty<string>();
    private string[] _tips = Array.Empty<string>();
    private int _hover = -1;
    public Color Color { get; set; } = Ui.YellowC;
    /// <summary>Bar drawn in a stronger color (for example "today"); -1 = none.</summary>
    public int Highlight { get; set; } = -1;
    /// <summary>Show a label under every n-th bar.</summary>
    public int LabelEvery { get; set; } = 1;
    public Func<double, string> Format { get; set; } = v => v.ToString("0");
    /// <summary>Dashed average line (bars at 0 are left out); pair it with a StatStrip for the numbers.</summary>
    public bool ShowStats { get; set; }
    /// <summary>Leave the highlighted bar out of the stats (a period still in progress, like this hour).</summary>
    public bool StatsSkipHighlight { get; set; }
    public event Action<BarChart>? DataChanged;
    public int Count => _values.Length;

    public ChartStats? Stats()
    {
        var v = _values.Select((x, i) => StatsSkipHighlight && i == Highlight ? double.NaN : x).ToArray();
        return LineChart.StatsOf(v, v.Length, skipZero: true);
    }

    private static readonly Brush LabelBrush = Ui.Frozen(new SolidColorBrush(Color.FromRgb(0x8B, 0x98, 0xA9)));
    private static readonly Pen GridPen = Ui.Frozen(new Pen(new SolidColorBrush(Ui.GridC), 1));

    public BarChart()
    {
        MouseMove += (_, e) => { int i = IndexAt(e.GetPosition(this).X); if (i != _hover) { _hover = i; InvalidateVisual(); } };
        MouseLeave += (_, _) => { _hover = -1; InvalidateVisual(); };
    }

    public void SetData(double[] values, string[] labels, string[]? tips = null)
    {
        _values = values;
        _labels = labels;
        _tips = tips ?? labels.Select((l, i) => $"{l}  {Format(values[i])}").ToArray();
        InvalidateVisual();
        DataChanged?.Invoke(this);
    }

    private int IndexAt(double x)
    {
        if (_values.Length == 0 || ActualWidth <= 0) return -1;
        int i = (int)(x / (ActualWidth / _values.Length));
        return i >= 0 && i < _values.Length ? i : -1;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (_values.Length == 0 || w < 10 || h < 30) return;
        double labelH = 18, top = 18, plotH = h - labelH - top;
        double max = LineChart.NiceMax(Math.Max(_values.Max() * 1.05, 0.001));
        for (int g = 0; g <= 4; g++)
        {
            double y = Math.Round(top + plotH * g / 4) + 0.5;
            dc.DrawLine(GridPen, new Point(0, y), new Point(w, y));
        }
        double slot = w / _values.Length, bw = Math.Max(2, slot * 0.68);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface("Segoe UI");
        for (int i = 0; i < _values.Length; i++)
        {
            double v = Math.Max(0, _values[i]);
            double bh = plotH * v / max;
            double x = i * slot + (slot - bw) / 2;
            var c = Color;
            byte a = (byte)(i == Highlight || i == _hover ? 255 : 170);
            var brush = new LinearGradientBrush(Color.FromArgb(a, c.R, c.G, c.B), Color.FromArgb((byte)(a * 0.55), c.R, c.G, c.B), 90);
            brush.Freeze();
            if (bh > 0.5) dc.DrawRoundedRectangle(brush, null, new Rect(x, top + plotH - bh, bw, bh), Math.Min(3, bw / 3), Math.Min(3, bw / 3));
            if (i < _labels.Length && (i % Math.Max(1, LabelEvery) == 0 || i == _values.Length - 1))
            {
                var ft = new FormattedText(_labels[i], System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 10.5, LabelBrush, dpi);
                dc.DrawText(ft, new Point(i * slot + slot / 2 - ft.Width / 2, h - labelH + 3));
            }
        }
        int show = _hover >= 0 ? _hover : Highlight;
        if (show >= 0 && show < _values.Length)
        {
            string text = show < _tips.Length ? _tips[show] : Format(_values[show]);
            var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 11.5, Ui.InkB, dpi);
            double x = Math.Clamp(show * slot + slot / 2 - ft.Width / 2, 0, Math.Max(0, w - ft.Width));
            dc.DrawText(ft, new Point(x, 0));
        }
        else
        {
            // the highest bar (the scale top is rounded up, so it is not the same thing)
            var real = _values.Where(x => x > 0 && !double.IsNaN(x)).ToArray();
            if (real.Length > 0 && !ShowStats)
            {
                var ft = new FormattedText($"{Loc.T("最大")} {Format(real.Max())}", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 10.5, LabelBrush, dpi);
                dc.DrawText(ft, new Point(Math.Max(0, w - ft.Width), 0));
            }
        }
        if (ShowStats && Stats() is { } st)
        {
            double ay = Math.Round(top + plotH - plotH * st.Avg / max) + 0.5;
            var dash = new Pen(new SolidColorBrush(Color.FromArgb(200, Color.R, Color.G, Color.B)), 1.1) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
            dash.Freeze();
            dc.DrawLine(dash, new Point(0, ay), new Point(w, ay));
            var ft = new FormattedText($"{Loc.T("平均")} {Format(st.Avg)}", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 10, Ui.InkB, dpi);
            var box = new Rect(2, ay - ft.Height - 5, ft.WidthIncludingTrailingWhitespace + 8, ft.Height + 2);
            if (box.Top < top) box.Y = ay + 3;
            dc.DrawRoundedRectangle(Ui.ChartBgB, new Pen(dash.Brush, 1), box, 4, 4);
            dc.DrawText(ft, new Point(box.X + 4, box.Y + 1));
        }
    }
}

public static class Ui
{
    public static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    /// <summary>Light theme chosen in the settings (read once at start; switching needs a restart).</summary>
    public static readonly bool Light = App.Settings?.Theme == "light";

    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static readonly Color OkC = C("#34D399"), InfoC = C("#60A5FA"), WarnC = C("#F59E0B"), BadC = C("#EF4444"),
        CyanC = C("#22D3EE"), VioletC = C("#818CF8"), PinkC = C("#F472B6"), LimeC = C("#A3E635"), OrangeC = C("#F97316"),
        YellowC = C("#FACC15"), DimC = C(Light ? "#4F5B6C" : "#A7B3C2"), InkC = C(Light ? "#1A2230" : "#E6EDF3"), SkyC = C("#38BDF8"), EmeraldC = C("#10B981"),
        GridC = C(Light ? "#171A2230" : "#14FFFFFF"), TrackC = C(Light ? "#171A2230" : "#1EFFFFFF"), ChartBgC = C(Light ? "#F2FFFFFF" : "#E6101622"), SelC = C("#3338BDF8"),
        // the glass well charts sit in: a slightly darker (dark theme) or whiter (light theme) pane inside the glass card
        ChartWellC = C(Light ? "#8CFFFFFF" : "#26000000");

    public static readonly Brush ChartBgB = Frozen(new SolidColorBrush(ChartBgC)), SelB = Frozen(new SolidColorBrush(SelC)), ChartWellB = Frozen(new SolidColorBrush(ChartWellC));

    public static readonly Brush OkB = Frozen(new SolidColorBrush(OkC)), InfoB = Frozen(new SolidColorBrush(InfoC)),
        WarnB = Frozen(new SolidColorBrush(WarnC)), BadB = Frozen(new SolidColorBrush(BadC)), DimB = Frozen(new SolidColorBrush(DimC)),
        InkB = Frozen(new SolidColorBrush(InkC));

    public static Color LevelColor(Level l) => l switch { Level.Bad => BadC, Level.Warn => WarnC, Level.Info => InfoC, _ => OkC };
    public static Brush LevelBrush(Level l) => l switch { Level.Bad => BadB, Level.Warn => WarnB, Level.Info => InfoB, _ => OkB };
    public static string LevelGlyph(Level l) => l switch { Level.Bad => "", Level.Warn => "", Level.Info => "", _ => "" };

    /// <summary>Gradient colors for a value against warn / bad thresholds.</summary>
    public static (Color Start, Color End) Heat(double v, double warn, double bad) =>
        v >= bad ? (OrangeC, BadC) : v >= warn ? (YellowC, WarnC) : (CyanC, VioletC);

    public static Brush HeatText(double v, double warn, double bad) => v >= bad ? BadB : v >= warn ? WarnB : OkB;

    private static readonly Brush[] CellHeat = Enumerable.Range(0, 21).Select(i =>
    {
        double t = i / 20.0;
        // calm teal for low values, warm amber to red as it climbs
        Color c = t < 0.5 ? Blend(C("#0E7490"), C("#B45309"), t * 2) : Blend(C("#B45309"), C("#B91C1C"), (t - 0.5) * 2);
        return (Brush)Frozen(new SolidColorBrush(Color.FromArgb((byte)(t <= 0.0001 ? 0 : 40 + 150 * t), c.R, c.G, c.B)));
    }).ToArray();

    /// <summary>Background for a table cell: stronger as the value nears its scale.</summary>
    public static Brush Cell(double fraction) => CellHeat[(int)Math.Round(Math.Clamp(fraction, 0, 1) * 20)];

    public static Color Blend(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}

/// <summary>
/// Donut chart. New values do not jump: each slice glides toward its new size every frame,
/// so the pie turns smoothly like the line charts. The center shows a short text.
/// </summary>
public sealed class PieChart : FrameworkElement
{
    public sealed record Slice(string Label, double Value, Color Color);

    private List<Slice> _slices = new();
    private double[] _shown = Array.Empty<double>();
    private double[] _target = Array.Empty<double>();
    private bool _hooked;

    public string Center { get; set; } = "";
    public string CenterSub { get; set; } = "";
    public double Hole { get; set; } = 0.58;

    public PieChart()
    {
        // the frame hook runs only while a slice is still moving: an idle hook would make WPF redraw every screen frame
        Loaded += (_, _) => Hook(IsVisible && Pending);
        Unloaded += (_, _) => Hook(false);
        IsVisibleChanged += (_, _) => Hook(IsVisible && IsLoaded && Pending);
    }

    private bool Pending
    {
        get
        {
            for (int i = 0; i < _shown.Length; i++) if (_shown[i] != _target[i]) return true;
            return false;
        }
    }

    public IReadOnlyList<Slice> Slices => _slices;

    public void SetSlices(IEnumerable<Slice> slices)
    {
        _slices = slices.Where(s => s.Value > 0 && !double.IsNaN(s.Value)).ToList();
        double total = _slices.Sum(s => s.Value);
        var t = _slices.Select(s => total > 0 ? s.Value / total : 0).ToArray();
        var shown = new double[t.Length];
        for (int i = 0; i < t.Length; i++) shown[i] = i < _shown.Length ? _shown[i] : 0;
        _shown = shown;
        _target = t;
        if (Glide.Off) Array.Copy(t, _shown, t.Length);
        else Hook(IsVisible && IsLoaded && Pending);
        InvalidateVisual();
    }

    private void Hook(bool on)
    {
        if (Glide.Off) on = false;
        if (on == _hooked) return;
        _hooked = on;
        if (on) { _lastMs = _clock.Elapsed.TotalMilliseconds; CompositionTarget.Rendering += OnFrame; }
        else CompositionTarget.Rendering -= OnFrame;
    }

    private double _k = 0.14;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private double _lastMs;

    private void OnFrame(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalMilliseconds;
        double dt = Math.Clamp((now - _lastMs) / 1000.0, 0, 0.1);
        _lastMs = now;
        _k = 1 - Math.Exp(-dt * 3.0 / Glide.Settle);
        bool moved = false;
        for (int i = 0; i < _shown.Length; i++)
        {
            double d = _target[i] - _shown[i];
            if (Math.Abs(d) < 0.0005) { if (d != 0) { _shown[i] = _target[i]; moved = true; } continue; }
            _shown[i] += d * _k;
            moved = true;
        }
        if (moved) InvalidateVisual();
        else Hook(false);
    }

    private static readonly Brush TrackBrush = Ui.Frozen(new SolidColorBrush(Ui.TrackC));
    private static readonly Brush TickBrush = Ui.Frozen(new SolidColorBrush(Color.FromArgb(Ui.Light ? (byte)70 : (byte)55, Ui.DimC.R, Ui.DimC.G, Ui.DimC.B)));
    private static readonly Brush FaceBrush = Ui.Frozen(new RadialGradientBrush(
        Color.FromArgb(Ui.Light ? (byte)0 : (byte)40, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)) { GradientOrigin = new Point(0.35, 0.3) });
    private static readonly System.Text.RegularExpressions.Regex NumUnit = new(@"^([\d.,]+)\s*(.*)$");

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 10) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double outer = size / 2;
        double tickLen = Math.Max(2.5, outer * 0.07);
        double t = outer * 0.2;                       // ring thickness
        double rm = outer - tickLen - 3 - t / 2;      // middle of the ring
        double ri = rm - t / 2;

        // soft face and scale ticks every 10%
        dc.DrawEllipse(FaceBrush, null, c, ri, ri);
        var tickPen = new Pen(TickBrush, 1.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        for (int i = 0; i < 40; i++)
        {
            double deg = -90 + i * 9, rad = deg * Math.PI / 180;
            double len = i % 10 == 0 ? tickLen : i % 5 == 0 ? tickLen * 0.7 : tickLen * 0.4;
            var p1 = new Point(c.X + outer * Math.Cos(rad), c.Y + outer * Math.Sin(rad));
            var p2 = new Point(c.X + (outer - len) * Math.Cos(rad), c.Y + (outer - len) * Math.Sin(rad));
            dc.DrawLine(tickPen, p1, p2);
        }
        dc.DrawEllipse(null, new Pen(TrackBrush, t), c, rm, rm);

        double sum = _shown.Sum();
        double start = -90;
        int colored = _slices.Count(x => x.Color != Ui.TrackC);
        for (int i = 0; i < _shown.Length; i++)
        {
            double sweep = sum > 1 ? _shown[i] / sum * 360 : _shown[i] * 360;
            var col = _slices[i].Color;
            if (col == Ui.TrackC || sweep < 0.4) { start += sweep; continue; }
            bool round = colored == 1 && sweep < 359;
            // keep round caps inside the slice: shorten by the cap size
            double capDeg = round ? Math.Min(sweep / 2, t / 2 / rm * 180 / Math.PI) : 0;
            double s0 = start + capDeg, sw = Math.Max(0.01, sweep - capDeg * 2 - (colored > 1 ? 1.5 : 0));
            var arc = Arc(c, rm, s0, sw);
            var light = Ui.Blend(col, Colors.White, 0.38);
            var brush = new LinearGradientBrush(light, col, new Point(0, 0), new Point(1, 1));
            var glow = new Pen(new SolidColorBrush(Color.FromArgb(55, col.R, col.G, col.B)), t + 7) { StartLineCap = round ? PenLineCap.Round : PenLineCap.Flat, EndLineCap = round ? PenLineCap.Round : PenLineCap.Flat };
            var pen = new Pen(brush, t) { StartLineCap = round ? PenLineCap.Round : PenLineCap.Flat, EndLineCap = round ? PenLineCap.Round : PenLineCap.Flat };
            dc.DrawGeometry(null, glow, arc);
            dc.DrawGeometry(null, pen, arc);
            if (round)
            {
                // a bright dot where the value ends
                double er = (s0 + sw) * Math.PI / 180;
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), null, new Point(c.X + rm * Math.Cos(er), c.Y + rm * Math.Sin(er)), t * 0.22, t * 0.22);
            }
            start += sweep;
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var bold = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI, Yu Gothic UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        var semi = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI, Yu Gothic UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var normal = new Typeface(new FontFamily("Segoe UI, Yu Gothic UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        if (Center.Length == 0) return;
        var m = NumUnit.Match(Center);
        string num = m.Success ? m.Groups[1].Value : Center, unit = m.Success ? m.Groups[2].Value : "";
        // a percent or °C gauge: the center number follows the arc as it grows and shrinks
        if (m.Success && (unit == "%" || unit == "°C") && _shown.Length == 2 && sum > 0 && _slices[0].Color != Ui.TrackC)
        {
            int dec = num.Contains('.') ? num.Length - num.IndexOf('.') - 1 : 0;
            double shownVal = _shown[0] / (sum > 1 ? sum : 1) * 100;
            num = shownVal.ToString(dec > 0 ? "0." + new string('0', dec) : "0", System.Globalization.CultureInfo.InvariantCulture);
        }
        var ci = System.Globalization.CultureInfo.CurrentUICulture;
        var fnum = new FormattedText(num, ci, FlowDirection.LeftToRight, bold, Math.Max(10, ri * (num.Length > 3 ? 0.5 : 0.62)), Ui.InkB, dpi);
        var funit = new FormattedText(unit, ci, FlowDirection.LeftToRight, semi, Math.Max(8, ri * 0.28), Ui.DimB, dpi);
        double wsum = fnum.WidthIncludingTrailingWhitespace + (unit.Length > 0 ? funit.WidthIncludingTrailingWhitespace + 1 : 0);
        double top = c.Y - fnum.Height / 2 - (CenterSub.Length > 0 ? ri * 0.14 : 0);
        dc.DrawText(fnum, new Point(c.X - wsum / 2, top));
        if (unit.Length > 0) dc.DrawText(funit, new Point(c.X - wsum / 2 + fnum.WidthIncludingTrailingWhitespace + 1, top + fnum.Baseline - funit.Baseline));
        if (CenterSub.Length > 0)
        {
            var fs = new FormattedText(CenterSub, ci, FlowDirection.LeftToRight, normal, Math.Max(8, ri * 0.22), Ui.DimB, dpi) { MaxTextWidth = ri * 1.7, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(fs, new Point(c.X - fs.WidthIncludingTrailingWhitespace / 2, top + fnum.Height * 0.92));
        }
    }

    private static Geometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        sweepDeg = Math.Min(sweepDeg, 359.95);
        Point P(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(startDeg), false, false);
            ctx.ArcTo(P(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        return g;
    }

    private static Geometry Ring(Point c, double r, double ri, double startDeg, double sweepDeg)
    {
        sweepDeg = Math.Min(sweepDeg, 359.99);
        Point P(double rad, double deg) => new(c.X + rad * Math.Cos(deg * Math.PI / 180), c.Y + rad * Math.Sin(deg * Math.PI / 180));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            bool large = sweepDeg > 180;
            ctx.BeginFigure(P(r, startDeg), true, true);
            ctx.ArcTo(P(r, startDeg + sweepDeg), new Size(r, r), 0, large, SweepDirection.Clockwise, true, false);
            ctx.LineTo(P(ri, startDeg + sweepDeg), true, false);
            ctx.ArcTo(P(ri, startDeg), new Size(ri, ri), 0, large, SweepDirection.Counterclockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>
/// Makes every gauge glide instead of jump: a drawn value moves toward its target a little each
/// screen frame (fast at first, then easing in), and one shared frame hook keeps redrawing only
/// the elements that are still moving.
/// </summary>
public static class Glide
{
    /// <summary>Seconds for a value to cover about 95% of the way to its target.</summary>
    public const double Settle = 0.3;

    /// <summary>Low-GPU mode: values jump straight to their targets and nothing redraws every screen frame.</summary>
    public static bool Off { get; set; }

    private static readonly HashSet<UIElement> Moving = new();
    private static bool _hooked;
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>One drawn number that follows its target.</summary>
    public sealed class Value
    {
        private double _shown = double.NaN;
        private double _lastMs;

        public double Step(UIElement owner, double target)
        {
            if (Off) { _shown = target; return target; }
            double now = Clock.Elapsed.TotalMilliseconds;
            if (double.IsNaN(_shown) || double.IsNaN(target) || double.IsInfinity(target)) { _shown = target; _lastMs = now; return target; }
            double dt = Math.Clamp((now - _lastMs) / 1000.0, 0, 0.1);
            _lastMs = now;
            double k = 1 - Math.Exp(-dt * 3.0 / Settle);
            double d = target - _shown;
            double scale = Math.Max(1e-9, Math.Max(Math.Abs(target), Math.Abs(_shown)));
            if (Math.Abs(d) <= scale * 0.0015 + 1e-6) { _shown = target; return target; }
            _shown += d * k;
            Want(owner);
            return _shown;
        }
    }

    /// <summary>A drawn color that blends toward its target (gauges turning yellow or red).</summary>
    public sealed class Tint
    {
        internal readonly Value R = new(), G = new(), B = new();
    }

    public static Color Mix(UIElement owner, Tint t, Color target) => Color.FromRgb(
        (byte)Math.Clamp(Math.Round(t.R.Step(owner, target.R)), 0, 255),
        (byte)Math.Clamp(Math.Round(t.G.Step(owner, target.G)), 0, 255),
        (byte)Math.Clamp(Math.Round(t.B.Step(owner, target.B)), 0, 255));

    private static void Want(UIElement e)
    {
        Moving.Add(e);
        if (!_hooked) { _hooked = true; CompositionTarget.Rendering += OnFrame; }
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        if (Moving.Count == 0) { CompositionTarget.Rendering -= OnFrame; _hooked = false; return; }
        var list = Moving.ToArray();
        Moving.Clear();
        foreach (var el in list)
            if (el.IsVisible) el.InvalidateVisual();
    }

    // ---- numbers in text: "45%" counts up to "52%" instead of jumping

    private sealed class TextState { public double From, To, Shown; public string Pre = "", Post = ""; public int Decimals; public bool Grouped; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Windows.Controls.TextBlock, TextState> Texts = new();
    private static readonly HashSet<System.Windows.Controls.TextBlock> MovingTexts = new();
    private static bool _textHooked;
    private static readonly System.Text.RegularExpressions.Regex Num = new(@"^(\D*?)(-?\d{1,3}(?:,\d{3})+|-?\d+)(\.\d+)?(.*)$", System.Text.RegularExpressions.RegexOptions.Singleline);

    /// <summary>Sets the text; when only the first number changed, the number counts to the new value.</summary>
    public static void Text(System.Windows.Controls.TextBlock tb, string text)
    {
        if (Off) { if (tb.Text != text) tb.Text = text; return; }
        var m = Num.Match(text);
        if (!m.Success) { Texts.Remove(tb); tb.Text = text; return; }
        string pre = m.Groups[1].Value, post = m.Groups[4].Value, ip = m.Groups[2].Value, fp = m.Groups[3].Value;
        double target = double.Parse(ip.Replace(",", "") + fp, System.Globalization.CultureInfo.InvariantCulture);
        int dec = fp.Length > 0 ? fp.Length - 1 : 0;
        bool grouped = ip.Contains(',');
        if (!Texts.TryGetValue(tb, out var st) || st.Pre != pre || st.Post != post || st.Decimals != dec || tb.Text.Length == 0)
        {
            Texts.AddOrUpdate(tb, new TextState { From = target, To = target, Shown = target, Pre = pre, Post = post, Decimals = dec, Grouped = grouped });
            tb.Text = text;
            return;
        }
        if (st.To == target) return;
        st.To = target;
        st.Grouped = grouped;
        MovingTexts.Add(tb);
        if (!_textHooked) { _textHooked = true; CompositionTarget.Rendering += OnTextFrame; }
    }

    private static double _lastText;

    private static void OnTextFrame(object? sender, EventArgs e)
    {
        double now = Clock.Elapsed.TotalMilliseconds;
        double dt = Math.Clamp((now - _lastText) / 1000.0, 0, 0.1);
        _lastText = now;
        double k = 1 - Math.Exp(-dt * 3.0 / Settle);
        foreach (var tb in MovingTexts.ToArray())
        {
            if (!Texts.TryGetValue(tb, out var st)) { MovingTexts.Remove(tb); continue; }
            double d = st.To - st.Shown;
            double step = Math.Pow(10, -st.Decimals);
            if (Math.Abs(d) < step * 0.5) { st.Shown = st.To; MovingTexts.Remove(tb); }
            else st.Shown += d * k;
            string fmt = st.Grouped ? "#,0" : "0";
            if (st.Decimals > 0) fmt += "." + new string('0', st.Decimals);
            tb.Text = st.Pre + st.Shown.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture) + st.Post;
        }
        if (MovingTexts.Count == 0) { CompositionTarget.Rendering -= OnTextFrame; _textHooked = false; }
    }
}
