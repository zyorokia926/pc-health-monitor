using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PcHealth.Controls;

namespace PcHealth;

/// <summary>
/// The start-up logo laid over the main window: the icon grows in with a glow and a drawing ring, the name
/// rises under it, then the icon flies into the sidebar logo while the cover fades and the usual screen shows.
/// About 1.9 seconds; a click or a key skips it. Every animation is finite, so nothing keeps ticking afterwards.
/// The pages are built behind it while it plays.
/// </summary>
public sealed class SplashOverlay : Grid
{
    private const double IconSize = 96;
    private readonly FrameworkElement _target;
    private readonly Image _icon;
    private readonly Ellipse _halo, _ring;
    private readonly FrameworkElement _title, _sub, _line, _center;
    private readonly ScaleTransform _iconScale = new(0.7, 0.7), _haloScale = new(0.6, 0.6), _lineScale = new(0, 1);
    private readonly TranslateTransform _iconMove = new(), _titleMove = new(0, 12), _subMove = new(0, 10);
    private readonly RotateTransform _ringTurn = new(-90);
    private bool _leaving, _gone;

    public event Action? Finished;

    /// <param name="target">The sidebar logo the icon flies into (hidden until the icon lands).</param>
    public SplashOverlay(FrameworkElement target)
    {
        _target = target;
        Background = B.Br("Bg");
        Focusable = true;
        Cursor = Cursors.AppStarting;

        var glow = Ui.Light ? Ui.VioletC : Ui.CyanC;
        var halo = new RadialGradientBrush();
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(Ui.Light ? (byte)90 : (byte)120, glow.R, glow.G, glow.B), 0));
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(Ui.Light ? (byte)40 : (byte)50, Ui.VioletC.R, Ui.VioletC.G, Ui.VioletC.B), 0.5));
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(0, Ui.VioletC.R, Ui.VioletC.G, Ui.VioletC.B), 1));
        halo.Freeze();
        _halo = new Ellipse { Width = 300, Height = 300, Fill = halo, Opacity = 0, RenderTransform = _haloScale, RenderTransformOrigin = new Point(0.5, 0.5), IsHitTestVisible = false };

        // a ring around the icon that draws itself while it turns (dash length = circumference in stroke widths)
        var ringBrush = new LinearGradientBrush(Ui.CyanC, Ui.VioletC, 45);
        ringBrush.Freeze();
        const double ringD = 140, ringW = 3;
        double dash = Math.PI * (ringD - ringW) / ringW;
        _ring = new Ellipse
        {
            Width = ringD, Height = ringD, Stroke = ringBrush, StrokeThickness = ringW,
            StrokeDashArray = new DoubleCollection { dash, dash }, StrokeDashOffset = dash, StrokeDashCap = PenLineCap.Round,
            RenderTransform = _ringTurn, RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0,
        };

        _icon = new Image
        {
            Width = IconSize, Height = IconSize, Source = B.AppIcon(256), Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { _iconScale, _iconMove } },
        };
        RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);

        var mark = new Grid { Width = 300, Height = 300, HorizontalAlignment = HorizontalAlignment.Center };
        mark.Children.Add(_halo);
        mark.Children.Add(_ring.With(r => { r.HorizontalAlignment = HorizontalAlignment.Center; r.VerticalAlignment = VerticalAlignment.Center; }));
        mark.Children.Add(_icon.With(i => { i.HorizontalAlignment = HorizontalAlignment.Center; i.VerticalAlignment = VerticalAlignment.Center; }));

        _title = B.T("PC健康モニター", "H1", 28).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Opacity = 0; t.RenderTransform = _titleMove; });
        _sub = B.T("System Health Monitor", "Label", 13).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Opacity = 0; t.RenderTransform = _subMove; t.Margin = new Thickness(0, 4, 0, 0); });
        var lineBrush = new LinearGradientBrush(Color.FromArgb(0, Ui.CyanC.R, Ui.CyanC.G, Ui.CyanC.B), Color.FromArgb(0, Ui.VioletC.R, Ui.VioletC.G, Ui.VioletC.B), 0);
        lineBrush.GradientStops.Insert(1, new GradientStop(Ui.CyanC, 0.35));
        lineBrush.GradientStops.Insert(2, new GradientStop(Ui.VioletC, 0.65));
        lineBrush.Freeze();
        _line = new Border { Width = 220, Height = 2, CornerRadius = new CornerRadius(1), Background = lineBrush, Margin = new Thickness(0, 18, 0, 0), RenderTransform = _lineScale, RenderTransformOrigin = new Point(0.5, 0.5) };

        _center = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -60, 0, 0),
            Children = { mark, _title.Margin(0, -70, 0, 0), _sub, _line },
        };
        Children.Add(_center);

        MouseLeftButtonDown += (_, _) => Leave(fast: true);
        KeyDown += (_, _) => Leave(fast: true);
    }

    /// <summary>Starts the show (call once the window has drawn its first frame).</summary>
    public void Play()
    {
        _target.Opacity = 0;
        Focus();
        var smooth = new CubicEase { EasingMode = EasingMode.EaseOut };
        Run(_icon, OpacityProperty, 0, 1, 0, 450, smooth);
        Run(_iconScale, ScaleTransform.ScaleXProperty, 0.7, 1, 0, 700, new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut });
        Run(_iconScale, ScaleTransform.ScaleYProperty, 0.7, 1, 0, 700, new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut });
        Run(_halo, OpacityProperty, 0, 1, 0, 650, smooth);
        Run(_haloScale, ScaleTransform.ScaleXProperty, 0.6, 1, 0, 900, smooth);
        Run(_haloScale, ScaleTransform.ScaleYProperty, 0.6, 1, 0, 900, smooth);
        Run(_ring, OpacityProperty, 0, 0.9, 120, 250, smooth);
        Run(_ring, Shape.StrokeDashOffsetProperty, _ring.StrokeDashOffset, 0, 120, 1000, new CubicEase { EasingMode = EasingMode.EaseInOut });
        Run(_ringTurn, RotateTransform.AngleProperty, -90, 270, 0, 1500, smooth);
        Run(_title, OpacityProperty, 0, 1, 420, 450, smooth);
        Run(_titleMove, TranslateTransform.YProperty, 12, 0, 420, 500, smooth);
        Run(_sub, OpacityProperty, 0, 1, 580, 450, smooth);
        Run(_subMove, TranslateTransform.YProperty, 10, 0, 580, 500, smooth);
        Run(_lineScale, ScaleTransform.ScaleXProperty, 0, 1, 350, 800, smooth);
        Later(1350, () => Leave(fast: false));
    }

    /// <summary>The icon flies into the sidebar logo, everything else fades, then the cover is removed.</summary>
    private void Leave(bool fast)
    {
        if (_leaving) return;
        _leaving = true;
        Cursor = null;
        IsHitTestVisible = false; // the usual screen answers clicks as soon as it starts to show
        double k = fast ? 0.5 : 1;
        int Ms(double ms) => (int)(ms * k);
        var inOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var outE = new CubicEase { EasingMode = EasingMode.EaseOut };
        foreach (var el in new UIElement[] { _title, _sub, _line, _ring, _halo })
            Run(el, OpacityProperty, null, 0, 0, Ms(280), outE);

        // where the sidebar logo sits, relative to the icon's center
        Point? to = null;
        try
        {
            if (_target.IsVisible && _target.ActualWidth > 0)
            {
                var here = _icon.TranslatePoint(new Point(IconSize / 2, IconSize / 2), this);
                var there = _target.TranslatePoint(new Point(_target.ActualWidth / 2, _target.ActualHeight / 2), this);
                // the icon's own transform is still applied by TranslatePoint: take the current move back out
                to = new Point(there.X - here.X + _iconMove.X, there.Y - here.Y + _iconMove.Y);
            }
        }
        catch (InvalidOperationException) { }

        int fly = Ms(560), start = Ms(60);
        if (to is { } d)
        {
            double s = _target.ActualWidth / IconSize;
            Run(_iconMove, TranslateTransform.XProperty, null, d.X, start, fly, inOut);
            Run(_iconMove, TranslateTransform.YProperty, null, d.Y, start, fly, inOut);
            Run(_iconScale, ScaleTransform.ScaleXProperty, null, s, start, fly, inOut);
            Run(_iconScale, ScaleTransform.ScaleYProperty, null, s, start, fly, inOut);
        }
        else Run(_icon, OpacityProperty, null, 0, 0, Ms(300), outE);

        // the cover itself fades (its background goes, the flying icon stays visible on top)
        var bg = ((SolidColorBrush)Background).Color;
        var cover = new SolidColorBrush(bg);
        Background = cover;
        var fade = new ColorAnimation(Color.FromArgb(0, bg.R, bg.G, bg.B), TimeSpan.FromMilliseconds(Ms(480))) { BeginTime = TimeSpan.FromMilliseconds(Ms(140)), EasingFunction = outE };
        Timeline.SetDesiredFrameRate(fade, 60);
        cover.BeginAnimation(SolidColorBrush.ColorProperty, fade);

        Later(start + fly, Finish);
    }

    private void Finish()
    {
        if (_gone) return;
        _gone = true;
        _target.Opacity = 1;
        (Parent as Panel)?.Children.Remove(this);
        Finished?.Invoke();
    }

    private static void Run(IAnimatable el, DependencyProperty p, double? from, double to, int delayMs, int ms, IEasingFunction ease)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(Math.Max(1, ms))) { BeginTime = TimeSpan.FromMilliseconds(delayMs), EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
        if (from is double f) a.From = f;
        // the low-GPU setting caps animations at 20 frames a second; this short show runs smooth anyway
        Timeline.SetDesiredFrameRate(a, 60);
        el.BeginAnimation(p, a, HandoffBehavior.SnapshotAndReplace);
    }

    private void Later(int ms, Action act)
    {
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)) };
        t.Tick += (_, _) => { t.Stop(); act(); };
        t.Start();
    }
}
