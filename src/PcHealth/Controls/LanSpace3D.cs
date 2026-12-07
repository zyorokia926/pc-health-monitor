using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PcHealth.Core;

namespace PcHealth.Controls;

/// <summary>
/// The home network as a 3D space: the router stands in the middle, every device floats around it
/// on a floor of rings, grouped by kind (computers, phones, TV and games, home gadgets…).
/// Online devices hover and get pulses of "data" from the router; offline ones sit dim on an
/// outer ring. Drawn with a small perspective projection, so nearer things are bigger and brighter.
/// Drag to turn (left/right) and tilt (up/down), wheel to zoom, click a device for its details.
/// </summary>
public sealed class LanSpace3D : FrameworkElement
{
    private sealed class Node
    {
        public LanDevice Dev = null!;
        public double X, Y, Z;          // where it is drawn now (eases toward the target)
        public double Tx, Ty, Tz;       // where it belongs
        public double Phase;            // for the hover bob and the data pulses
        public Point Screen;            // last drawn centre on screen
        public double Radius;           // last drawn radius on screen
    }

    private readonly Dictionary<string, Node> _nodes = new();
    private double _yaw = -0.6, _pitch = 0.55, _dist = 12.5;
    private double _yawTarget = -0.6, _pitchTarget = 0.55, _distTarget = 12.5;
    private Point? _dragFrom;
    private bool _dragged;
    private DateTime _lastInput = DateTime.MinValue, _lastFrame = DateTime.Now;
    private string? _hover;
    private bool _running;
    private readonly Typeface _ui, _icon;

    public string? Selected { get; set; }
    public event Action<string>? DeviceClicked;
    /// <summary>A click on empty space (not a drag): closes the details.</summary>
    public event Action? EmptyClicked;

    private static readonly (string Name, string[] Types)[] Groups =
    {
        ("パソコン", new[] { "このPC", "パソコン", "ノートPC", "NAS" }),
        ("スマホ・タブレット", new[] { "スマートフォン", "タブレット", "iPhone / iPad", "スマホ・タブレット (推定)", "Apple 製品" }),
        ("テレビ・ゲーム", new[] { "テレビ", "メディア機器", "ゲーム機", "スマートスピーカー" }),
        ("家電・カメラ・プリンター", new[] { "スマート家電", "カメラ", "プリンター" }),
        ("ネットワーク機器", new[] { "ネットワーク機器" }),
        ("不明", new[] { "不明" }),
    };

    public LanSpace3D()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Hand;
        _ui = new Typeface(B.Res<FontFamily>("UiFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _icon = new Typeface(B.Res<FontFamily>("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        IsVisibleChanged += (_, _) => SetRunning(IsVisible);
        Unloaded += (_, _) => SetRunning(false);
        Loaded += (_, _) => SetRunning(IsVisible);
    }

    private System.Windows.Threading.DispatcherTimer? _lowGpuTimer;

    private void SetRunning(bool on)
    {
        if (on == _running) return;
        _running = on;
        if (Glide.Off)
        {
            // low-GPU mode: 20 frames a second from a timer instead of one every screen frame
            if (_lowGpuTimer == null)
            {
                _lowGpuTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
                _lowGpuTimer.Tick += OnFrame;
            }
            if (on) { _lastFrame = DateTime.Now; _lowGpuTimer.Start(); } else _lowGpuTimer.Stop();
            return;
        }
        if (on) { _lastFrame = DateTime.Now; CompositionTarget.Rendering += OnFrame; }
        else CompositionTarget.Rendering -= OnFrame;
    }

    /// <summary>Places the devices (call when the list changes). New devices fly in from below.</summary>
    public void SetDevices(IEnumerable<LanDevice> devices)
    {
        var list = devices.ToList();
        var seen = new HashSet<string>();
        // router in the middle, this PC next to it
        var router = list.FirstOrDefault(d => d.IsGateway);
        var self = list.FirstOrDefault(d => d.IsSelf);
        if (router != null) Place(router, 0, 1.25, 0, seen);
        if (self != null) Place(self, 1.25, 0.8, 0.9, seen);

        var rest = list.Where(d => !d.IsGateway && !d.IsSelf).ToList();
        // each kind gets a slice of the circle, sized by how many devices it has
        var buckets = Groups.Select(g => rest.Where(d => g.Types.Contains(d.Type) || (g.Name == "不明" && !Groups.Any(x => x.Types.Contains(d.Type))))
                                             .OrderByDescending(d => d.Online).ThenBy(d => d.Ip, StringComparer.Ordinal).ToList())
                            .Where(b => b.Count > 0).ToList();
        int total = Math.Max(1, buckets.Sum(b => b.Count));
        double angle = 0.35;
        foreach (var b in buckets)
        {
            double slice = Math.PI * 2 * b.Count / total;
            for (int i = 0; i < b.Count; i++)
            {
                var d = b[i];
                double a = angle + slice * (i + 0.5) / b.Count;
                double r = d.Online ? 3.1 + (i % 2) * 0.55 : 4.6;   // stagger crowded slices; offline on the outer ring
                double y = d.Online ? 0.75 + (i % 3) * 0.12 : 0.18;
                Place(d, Math.Cos(a) * r, y, Math.Sin(a) * r, seen);
            }
            angle += slice;
        }
        foreach (var gone in _nodes.Keys.Where(k => !seen.Contains(k)).ToList()) _nodes.Remove(gone);
    }

    private void Place(LanDevice d, double x, double y, double z, HashSet<string> seen)
    {
        seen.Add(d.Mac);
        if (!_nodes.TryGetValue(d.Mac, out var n))
        {
            n = new Node { X = x, Y = -1.5, Z = z, Phase = (d.Mac.GetHashCode() & 0xffff) / 65535.0 * Math.PI * 2 };
            _nodes[d.Mac] = n;
        }
        n.Dev = d;
        (n.Tx, n.Ty, n.Tz) = (x, y, z);
    }

    // ------------------------------------------------------------ camera and input

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragFrom = e.GetPosition(this);
        _dragged = false;
        CaptureMouse();
        Focus();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_dragFrom is Point from && e.LeftButton == MouseButtonState.Pressed)
        {
            var dx = p.X - from.X; var dy = p.Y - from.Y;
            if (Math.Abs(dx) + Math.Abs(dy) > 3) _dragged = true;
            _yawTarget += dx * 0.008;
            _pitchTarget = Math.Clamp(_pitchTarget + dy * 0.005, 0.12, 1.25);
            _dragFrom = p;
            _lastInput = DateTime.Now;
        }
        else _hover = HitTest(p);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        if (!_dragged)
        {
            if (HitTest(e.GetPosition(this)) is string mac)
            {
                Selected = mac;
                DeviceClicked?.Invoke(mac);
            }
            else if (Selected != null)
            {
                Selected = null;
                EmptyClicked?.Invoke();
            }
        }
        _dragFrom = null;
    }

    protected override void OnMouseLeave(MouseEventArgs e) => _hover = null;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        _distTarget = Math.Clamp(_distTarget * (e.Delta > 0 ? 0.9 : 1.1), 6.5, 24);
        _lastInput = DateTime.Now;
        e.Handled = true;
    }

    private string? HitTest(Point p)
    {
        // nearest first: the one drawn last wins
        foreach (var n in _nodes.Values.OrderBy(n => Depth(n)))
            if ((n.Screen - p).Length <= Math.Max(n.Radius, 10) + 4) return n.Dev.Mac;
        return null;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        double dt = Math.Clamp((now - _lastFrame).TotalSeconds, 0, 0.1);
        _lastFrame = now;
        // turns slowly by itself when nobody touches it
        if ((now - _lastInput).TotalSeconds > 4 && _dragFrom == null) _yawTarget += dt * 0.12;
        double k = 1 - Math.Exp(-dt * 8);
        _yaw += (_yawTarget - _yaw) * k;
        _pitch += (_pitchTarget - _pitch) * k;
        _dist += (_distTarget - _dist) * k;
        double m = 1 - Math.Exp(-dt * 3);
        foreach (var n in _nodes.Values)
        {
            n.X += (n.Tx - n.X) * m; n.Y += (n.Ty - n.Y) * m; n.Z += (n.Tz - n.Z) * m;
            n.Phase += dt;
        }
        InvalidateVisual();
    }

    // ------------------------------------------------------------ projection

    private (double X, double Y, double Z) View(double x, double y, double z)
    {
        double cy = Math.Cos(_yaw), sy = Math.Sin(_yaw);
        double x1 = x * cy - z * sy, z1 = x * sy + z * cy;
        double cp = Math.Cos(_pitch), sp = Math.Sin(_pitch);
        // camera above the floor looking down: far points rise on screen, high points come nearer
        double y2 = y * cp + z1 * sp, z2 = z1 * cp - y * sp;
        return (x1, y2, z2 + _dist);
    }

    private Point Project((double X, double Y, double Z) v, out double scale)
    {
        double f = Math.Min(ActualWidth * 0.8, ActualHeight * 1.3) * 0.9;
        double z = Math.Max(0.5, v.Z);
        scale = f / z;
        return new Point(ActualWidth / 2 + v.X * scale, ActualHeight * 0.5 - v.Y * scale);
    }

    private Point P(double x, double y, double z) => Project(View(x, y, z), out _);
    private double Depth(Node n) => View(n.X, n.Y, n.Z).Z;

    // ------------------------------------------------------------ drawing

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 10 || h < 10) return;
        bool light = Ui.Light;
        var bg = new RadialGradientBrush(light ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x16, 0x1E, 0x33), light ? Color.FromRgb(0xE6, 0xEB, 0xF3) : Color.FromRgb(0x07, 0x0A, 0x12))
        { Center = new Point(0.5, 0.62), GradientOrigin = new Point(0.5, 0.62), RadiusX = 0.75, RadiusY = 0.85 };
        dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, w, h), 12, 12);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double t = (DateTime.Now - DateTime.Today).TotalSeconds;

        // floor: rings and spokes, fading with distance
        var gridColor = light ? Color.FromRgb(0x7A, 0x8A, 0xA6) : Color.FromRgb(0x38, 0x5C, 0x8A);
        foreach (var r in new[] { 1.0, 2.0, 3.1, 3.65, 4.6, 5.6 })
        {
            Point? prev = null; double prevZ = 0;
            for (int i = 0; i <= 96; i++)
            {
                double a = i / 96.0 * Math.PI * 2;
                var v = View(Math.Cos(a) * r, 0, Math.Sin(a) * r);
                var p = Project(v, out _);
                if (prev is Point q)
                {
                    byte alpha = (byte)Math.Clamp(150 - (v.Z + prevZ) / 2 * 8 + (r == 4.6 ? -30 : 0), 12, 150);
                    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(alpha, gridColor.R, gridColor.G, gridColor.B)), r == 3.1 ? 1.3 : 0.8), q, p);
                }
                prev = p; prevZ = v.Z;
            }
        }
        for (int i = 0; i < 12; i++)
        {
            double a = i / 12.0 * Math.PI * 2;
            var v = View(Math.Cos(a) * 5.6, 0, Math.Sin(a) * 5.6);
            byte alpha = (byte)Math.Clamp(90 - v.Z * 5, 8, 90);
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(alpha, gridColor.R, gridColor.G, gridColor.B)), 0.6), P(0, 0, 0), Project(v, out _));
        }

        var router = _nodes.Values.FirstOrDefault(n => n.Dev.IsGateway);
        // links router → device (behind everything else); online links carry moving pulses
        foreach (var n in _nodes.Values.OrderByDescending(Depth))
        {
            if (n.Dev.IsGateway || router == null) continue;
            var c = Pages.LanPage.TypeColor(n.Dev.Type);
            double bob = n.Dev.Online ? Math.Sin(n.Phase * 1.3) * 0.06 : 0;
            var a = P(router.X, router.Y, router.Z);
            var b = P(n.X, n.Y + bob, n.Z);
            byte la = (byte)(n.Dev.Online ? 110 : 35);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(la, c.R, c.G, c.B)), n.Dev.Online ? 1.4 : 1) { DashStyle = n.Dev.Online ? null : DashStyles.Dash };
            dc.DrawLine(pen, a, b);
            if (n.Dev.Online)
                for (int k = 0; k < 2; k++)
                {
                    double f = (t * 0.45 + n.Phase * 0.1 + k * 0.5) % 1.0;
                    var q = new Point(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(200 * Math.Sin(f * Math.PI)), c.R, c.G, c.B)), null, q, 2.6, 2.6);
                }
        }

        // devices, far to near
        foreach (var n in _nodes.Values.OrderByDescending(Depth))
        {
            var d = n.Dev;
            var c = Pages.LanPage.TypeColor(d.Type);
            double bob = d.Online ? Math.Sin(n.Phase * 1.3) * 0.06 : 0;
            var v = View(n.X, n.Y + bob, n.Z);
            var p = Project(v, out double s);
            double fog = Math.Clamp(1.25 - (v.Z - _dist) * 0.09, 0.35, 1);   // farther = fainter
            double dim = d.Online ? 1 : 0.4;
            double size = (d.IsGateway ? 0.42 : d.IsSelf ? 0.34 : 0.27) * s;
            bool hot = _hover == d.Mac || Selected == d.Mac;
            n.Screen = p; n.Radius = size;

            // shadow on the floor and the stem down to it
            var floor = P(n.X, 0, n.Z);
            var fs = View(n.X, 0, n.Z);
            Project(fs, out double s0);
            dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb((byte)(90 * fog * dim), c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B)), null, floor, size * 1.4, size * 1.4 * Math.Sin(_pitch) * 0.9 + 1);
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb((byte)(70 * fog * dim), c.R, c.G, c.B)), 1) { DashStyle = DashStyles.Dot }, floor, p);

            // glow, orb, ring
            if (d.Online)
            {
                double pulse = 1 + 0.12 * Math.Sin(n.Phase * 2.2);
                dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb((byte)(110 * fog), c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B)), null, p, size * 2.1 * pulse, size * 2.1 * pulse);
            }
            var orb = new RadialGradientBrush(Ui.Blend(c, Colors.White, 0.45), Ui.Blend(c, light ? Colors.White : Color.FromRgb(0x05, 0x08, 0x10), 0.55))
            { GradientOrigin = new Point(0.35, 0.3), Center = new Point(0.45, 0.4), RadiusX = 0.7, RadiusY = 0.7, Opacity = fog * (d.Online ? 1 : 0.45) };
            dc.DrawEllipse(orb, new Pen(new SolidColorBrush(Color.FromArgb((byte)(hot ? 255 : 120 * fog), 255, 255, 255)), hot ? 2.2 : 0.8), p, size, size);
            if (Selected == d.Mac)
                dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(220, c.R, c.G, c.B)), 2) { DashStyle = new DashStyle(new[] { 3.0, 3.0 }, t * 6) }, p, size + 6, size + 6);

            // icon in the orb
            var icon = new FormattedText(d.Glyph, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _icon, Math.Max(8, size * 0.95),
                new SolidColorBrush(Color.FromArgb((byte)(255 * fog * (d.Online ? 1 : 0.6)), 255, 255, 255)), dpi);
            dc.DrawText(icon, new Point(p.X - icon.Width / 2, p.Y - icon.Height / 2));

            // name, and the address underneath
            double fsz = Math.Clamp(s * 0.13, 9, 15) * (hot ? 1.1 : 1);
            var ink = light ? Color.FromRgb(0x1A, 0x22, 0x30) : Color.FromRgb(0xE6, 0xED, 0xF3);
            var name = new FormattedText(Shorten(d.DisplayName, hot ? 40 : 18), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _ui, fsz,
                new SolidColorBrush(Color.FromArgb((byte)(255 * fog * (d.Online ? 1 : 0.65)), ink.R, ink.G, ink.B)), dpi) { TextAlignment = TextAlignment.Center };
            if (hot || d.IsGateway || d.IsSelf) name.SetFontWeight(FontWeights.SemiBold);
            double ly = p.Y + size + 5;
            if (hot)
            {
                var plate = new Rect(p.X - name.Width / 2 - 8, ly - 3, name.Width + 16, name.Height + fsz * 1.2 + 8);
                dc.DrawRoundedRectangle(new SolidColorBrush(light ? Color.FromArgb(230, 255, 255, 255) : Color.FromArgb(210, 0x0E, 0x14, 0x22)), new Pen(new SolidColorBrush(Color.FromArgb(150, c.R, c.G, c.B)), 1), plate, 6, 6);
            }
            dc.DrawText(name, new Point(p.X, ly));
            if (hot || fog > 0.6)
            {
                string sub = d.Online ? (d.PingMs is double ms ? $"{d.Ip}  ・  {ms:0} ms" : d.Ip) : $"{d.Ip}  ・  {Loc.T("オフライン")}";
                if (hot) sub = $"{Loc.T(d.Type)}  ・  " + sub;
                var subText = new FormattedText(sub, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _ui, fsz * 0.8,
                    new SolidColorBrush(Color.FromArgb((byte)(180 * fog * dim + (hot ? 60 : 0)), c.R, c.G, c.B)), dpi) { TextAlignment = TextAlignment.Center };
                dc.DrawText(subText, new Point(p.X, ly + name.Height));
            }
        }

        // legend of kinds, bottom left
        double lx = 14, lyy = h - 14;
        var kinds = _nodes.Values.GroupBy(n => n.Dev.Type).OrderByDescending(g => g.Count()).Take(7).Reverse();
        foreach (var g in kinds)
        {
            var c = Pages.LanPage.TypeColor(g.Key);
            var txt = new FormattedText($"{Loc.T(g.Key)}  {g.Count(n => n.Dev.Online)}/{g.Count()}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _ui, 11.5,
                new SolidColorBrush(light ? Color.FromRgb(0x3A, 0x46, 0x58) : Color.FromRgb(0xB8, 0xC4, 0xD4)), dpi);
            lyy -= 18;
            dc.DrawEllipse(new SolidColorBrush(c), null, new Point(lx + 5, lyy + 8), 4.5, 4.5);
            dc.DrawText(txt, new Point(lx + 16, lyy));
        }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
