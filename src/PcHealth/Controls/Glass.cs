using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace PcHealth.Controls;

/// <summary>
/// The softly lit, colorful backdrop the glass sheets float on (Liquid Glass needs something behind the glass).
/// WPF cannot blur what lies behind an element, so the backdrop is already "frosted": large radial color pools
/// that fade to nothing. It is drawn once per size and cached as a bitmap, so it costs nothing while the app runs.
/// </summary>
public sealed class GlassBackdrop : FrameworkElement
{
    public GlassBackdrop()
    {
        IsHitTestVisible = false;
        CacheMode = new BitmapCache();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        bool light = Ui.Light;
        dc.DrawRectangle(B.Br("Bg"), null, new Rect(0, 0, w, h));
        double m = Math.Max(w, h);
        // light pools: pastel washes; dark pools: deep glows
        // kept soft so the text on the glass stays easy to read
        byte k(double a) => (byte)Math.Round(a * (light ? 0.5 : 0.6));
        Pool(dc, w * 0.08, h * 0.05, m * 0.55, Ui.CyanC, k(110));
        Pool(dc, w * 0.92, h * 0.30, m * 0.50, Ui.VioletC, k(120));
        Pool(dc, w * 0.30, h * 1.02, m * 0.55, Ui.PinkC, k(80));
        Pool(dc, w * 0.78, h * 0.98, m * 0.45, Ui.SkyC, k(85));
        Pool(dc, w * 0.50, h * 0.45, m * 0.35, Ui.EmeraldC, k(38));
        // a faint diagonal light from the top-left, the same direction as the glass rims
        var sweep = new LinearGradientBrush(Color.FromArgb(light ? (byte)90 : (byte)10, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), new Point(0, 0), new Point(0.6, 0.6));
        dc.DrawRectangle(sweep, null, new Rect(0, 0, w, h));
    }

    private static void Pool(DrawingContext dc, double cx, double cy, double r, Color c, byte a)
    {
        var b = new RadialGradientBrush { GradientOrigin = new Point(0.5, 0.5) };
        b.GradientStops.Add(new GradientStop(Color.FromArgb(a, c.R, c.G, c.B), 0));
        b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a * 0.45), c.R, c.G, c.B), 0.45));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1));
        b.Freeze();
        dc.DrawEllipse(b, null, new Point(cx, cy), r, r);
    }
}

/// <summary>Glass surfaces built in code, matching the CardBorder style.</summary>
public static class Glass
{
    /// <summary>A glass sheet: thin tint, specular rim, large rounded corners.</summary>
    public static void Apply(System.Windows.Controls.Border b, double radius = 22)
    {
        b.Background = B.Br("CardFill");
        b.BorderBrush = B.Br("CardEdge");
        b.BorderThickness = new Thickness(1);
        b.CornerRadius = new CornerRadius(radius);
    }

    /// <summary>The soft drop shadow of the site's light cards (the dark theme does without, as on the site).</summary>
    public static Effect? Shadow(bool light) => light
        ? new DropShadowEffect { BlurRadius = 36, ShadowDepth = 12, Direction = 270, Opacity = 0.10, Color = Colors.Black, RenderingBias = RenderingBias.Performance }
        : null;
}
