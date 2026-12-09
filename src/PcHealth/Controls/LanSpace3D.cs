using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PcHealth.Core;

namespace PcHealth.Controls;

/// <summary>
/// The home network as a 3D scene. The router is the core in the middle: a glass orb inside a turning cage of light
/// (an icosahedron with sparks running along its edges), under a beam of light, with a lens streak.
/// Every device floats around it as a glowing glass orb above a glossy floor that mirrors it. The orbs are
/// lit by the router from its side, grouped by kind (each kind has a colored arc with a name tag on the floor),
/// and joined to the router by curved links whose color runs from the router's to the device's, carrying packets
/// of light both ways. Offline devices are dim, dashed ghosts on an outer ring. A heartbeat wave runs over the floor
/// every few seconds and each device it passes lights up; this PC has a locator ripple under it.
/// While a scan runs, a radar sweeps the floor, sonar waves run out and a progress arc fills the platform's edge;
/// each device that answers flies out of the router with a flash. When the view opens, the floor powers up from
/// the middle while the camera swoops in. Labels move to a free side of their orb so they do not cover each other.
/// Drawn with a small perspective projection. The sky and the floor look the same from every side, so they are kept
/// as one picture that is only redrawn when the camera tilts or zooms: turning costs little. Soft lights are drawn
/// as squares filled with a round gradient (the corners are clear), which costs far less than drawing ellipses.
/// Drag to turn (it keeps turning a little when let go) and tilt, wheel to zoom, arrow keys and +/- too,
/// click a device for its details (the camera turns to it), double-click empty space to go back to the start view.
/// </summary>
public sealed class LanSpace3D : FrameworkElement
{
    // world sizes: the platform is FloorR across from the middle; devices float in two lanes, offline ones further out
    private const double FloorR = 6.0, RouterY = 1.25, BeamTop = 4.6, WaveSpeed = 3.4;
    private const double LaneIn = 3.2, LaneOut = 3.8, OffR = 4.6, SectorR = 5.0, TickR = 5.3, EdgeR = 5.72;
    private const double Pitch0 = 0.6, Dist0 = 11.5, Yaw0 = -0.6, RevealTime = 1.5, BeatEvery = 3.6;

    private sealed class Node
    {
        public LanDevice Dev = null!;
        public double X, Y, Z;          // where it is drawn now (eases toward the target)
        public double Tx, Ty, Tz;       // where it belongs
        public double Phase;            // for the hover bob, the halo pulse and the packets
        public double Appear;           // 0 → 1 while it flies out of the router (below 0: still waiting its turn)
        public double Flash;            // 1 → 0 after it answered a scan
        public double Hot;              // 0 → 1 while pointed at or selected
        public double Beat;             // 1 → 0 after the heartbeat wave passed under it
        public bool WasOnline, IsNew;
        // worked out each frame
        public (double X, double Y, double Z) V;
        public Point P;
        public double S, Size, Fog, Bob;
        public Point Screen;            // last drawn centre on screen (for clicks)
        public double Radius;           // last drawn radius on screen
        // the label: the side of the orb it sits on (below, above, right, left) and where it is drawn now (it glides)
        public int Slot = -1;
        public Vector LabelAt;
        public double LabelA, LabelW, LabelH, LabelSize;
        public bool LabelSet, LabelOn, Plate;
        public string Name = "", Sub = "";
        public int Style;
    }

    private sealed class Mote { public double R, A, Y, Speed, Size, Tw; }
    private sealed record Wave(double Start, int Kind); // 0 = scanning, 1 = the scan finished, 2 = heartbeat
    private sealed record Sector(string Name, Color Color, double A0, double A1, int Online, int Total);

    private readonly Dictionary<string, Node> _nodes = new();
    private readonly List<Mote> _motes = new();
    private readonly (double X, double Y, double Z, int G, double Size)[] _stars;
    private readonly List<Wave> _waves = new();
    private List<Sector> _sectors = new();
    private double _yaw = Yaw0, _pitch = Pitch0, _dist = Dist0;
    private double _yawTarget = Yaw0, _pitchTarget = Pitch0, _distTarget = Dist0;
    private double? _distBeforeFocus;
    private Point? _dragFrom;
    private bool _dragged;
    private double _spin, _spinV;
    private long _lastMoveMs;
    private DateTime _lastInput = DateTime.MinValue;
    private double _clock, _intro = 99, _sweep, _lastWave = -9, _lastBeat = -9, _dt = FrameStep;
    private bool _wasScanning, _running, _populated;
    private string? _hover, _selected;
    private readonly Typeface _ui, _uiBold, _icon;
    private readonly bool _light = Ui.Light;
    private double _dpi = 1;
    private readonly Random _rnd = new(5);
    private double _meteorAt = -99, _meteorNext = 6;
    private Point _meteorFrom;
    private Vector _meteorDir;

    /// <summary>The device shown in the details. Clearing it zooms back out if a click on a device had zoomed in.</summary>
    public string? Selected
    {
        get => _selected;
        set
        {
            if (value == _selected) return;
            if (value == null && _distBeforeFocus is double d) { _distTarget = d; _distBeforeFocus = null; }
            _selected = value;
        }
    }
    /// <summary>A scan is running: radar, sonar waves and a progress arc.</summary>
    public bool Scanning { get; set; }
    /// <summary>How far the running scan is (0 to 1).</summary>
    public double Progress { get; set; }
    /// <summary>The network shown in the corner, e.g. 192.168.0.0/24.</summary>
    public string Subnet { get; set; } = "";
    public event Action<string>? DeviceClicked;
    /// <summary>A click on empty space (not a drag): closes the details.</summary>
    public event Action? EmptyClicked;

    // each kind of device gets a slice of the circle; the second item names the kind whose color the slice wears
    private static readonly (string Name, string ColorOf, string[] Types)[] Groups =
    {
        ("パソコン", "パソコン", new[] { "このPC", "パソコン", "ノートPC", "NAS" }),
        ("スマホ・タブレット", "スマートフォン", new[] { "スマートフォン", "タブレット", "iPhone / iPad", "スマホ・タブレット (推定)", "Apple 製品" }),
        ("テレビ・ゲーム", "テレビ", new[] { "テレビ", "メディア機器", "ゲーム機", "スマートスピーカー" }),
        ("家電・カメラ・プリンター", "スマート家電", new[] { "スマート家電", "カメラ", "プリンター" }),
        ("ネットワーク機器", "ネットワーク機器", new[] { "ネットワーク機器" }),
        ("不明", "不明", new[] { "不明" }),
    };

    // the router's cage: the 12 corners and 30 edges of an icosahedron
    private static readonly (double X, double Y, double Z)[] IcoV;
    private static readonly (int A, int B)[] IcoE;

    static LanSpace3D()
    {
        double f = (1 + Math.Sqrt(5)) / 2;
        var v = new (double X, double Y, double Z)[]
        {
            (-1, f, 0), (1, f, 0), (-1, -f, 0), (1, -f, 0), (0, -1, f), (0, 1, f),
            (0, -1, -f), (0, 1, -f), (f, 0, -1), (f, 0, 1), (-f, 0, -1), (-f, 0, 1),
        };
        var edges = new List<(int, int)>();
        for (int i = 0; i < v.Length; i++)
            for (int j = i + 1; j < v.Length; j++)
            {
                double dx = v[i].X - v[j].X, dy = v[i].Y - v[j].Y, dz = v[i].Z - v[j].Z;
                if (Math.Abs(Math.Sqrt(dx * dx + dy * dy + dz * dz) - 2) < 0.01) edges.Add((i, j));
            }
        double len = Math.Sqrt(1 + f * f);
        IcoV = v.Select(p => (p.X / len, p.Y / len, p.Z / len)).ToArray();
        IcoE = edges.ToArray();
    }

    public LanSpace3D()
    {
        ClipToBounds = true;
        // the kept picture is drawn pixel for pixel: no smoothing pass (about half its cost when the CPU draws)
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Hand;
        var ui = B.Res<FontFamily>("UiFont");
        _ui = new Typeface(ui, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _uiBold = new Typeface(ui, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        _icon = new Typeface(B.Res<FontFamily>("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        // a fixed sky: the same stars every time
        var rnd = new Random(11);
        _stars = new (double, double, double, int, double)[190];
        for (int i = 0; i < _stars.Length; i++)
        {
            double u = rnd.NextDouble() * 2 - 1, th = rnd.NextDouble() * Math.PI * 2, rr = Math.Sqrt(1 - u * u);
            _stars[i] = (rr * Math.Cos(th) * 60, u * 60, rr * Math.Sin(th) * 60, rnd.Next(3), 0.6 + Math.Pow(rnd.NextDouble(), 5) * 2.0);
        }
        for (int i = 0; i < 44; i++)
            _motes.Add(new Mote { R = 0.8 + rnd.NextDouble() * 6.4, A = rnd.NextDouble() * Math.PI * 2, Y = 0.2 + rnd.NextDouble() * 4.8, Speed = 0.4 + rnd.NextDouble(), Size = 0.5 + rnd.NextDouble(), Tw = rnd.NextDouble() * 6 });
        IsVisibleChanged += (_, _) => SetRunning(IsVisible);
        Unloaded += (_, _) => SetRunning(false);
        Loaded += (_, _) => SetRunning(IsVisible);
    }

    /// <summary>Frames drawn so far (the --lan-test hook reads it to report frames a second).</summary>
    public static int FramesDrawn;
    private const double FrameStep = 1.0 / 60;
    private double _lastT, _due;

    private void SetRunning(bool on)
    {
        if (on == _running) return;
        _running = on;
        if (on) FlyIn();
        else { _scene = null; _texts.Clear(); } // the kept picture is several MB: let it go while hidden
        // 60 frames a second (OnFrame paces it), also in low-GPU mode: only this view moves that fast.
        // Drawn by the CPU it tops out near 30 frames a second, so in low-GPU mode the window is drawn by the GPU
        // only while this view is on screen, and goes back to the CPU when it is hidden.
        if (Glide.Off)
            RenderOptions.ProcessRenderMode = on ? System.Windows.Interop.RenderMode.Default : System.Windows.Interop.RenderMode.SoftwareOnly;
        if (on) { _lastT = _due = 0; CompositionTarget.Rendering += OnFrame; }
        else CompositionTarget.Rendering -= OnFrame;
    }

    /// <summary>The camera swoops down from high and far when the view opens, while the floor powers up.</summary>
    private void FlyIn()
    {
        _intro = 0;
        _dist = _distTarget * 1.9;
        _pitch = Math.Min(1.3, _pitchTarget + 0.55);
        _yaw = _yawTarget - 1.2;
    }

    /// <summary>Places the devices (call when the list changes). New devices fly out of the router.</summary>
    public void SetDevices(IEnumerable<LanDevice> devices)
    {
        var list = devices.ToList();
        var seen = new HashSet<string>();
        var fresh = list.Where(d => Pages.LanPage.IsRecent(d, list)).Select(d => d.Mac).ToHashSet();
        int order = 0;
        // router in the middle, this PC next to it
        var router = list.FirstOrDefault(d => d.IsGateway);
        var self = list.FirstOrDefault(d => d.IsSelf);
        if (router != null) Place(router, 0, RouterY, 0, seen, order++, false);
        if (self != null) Place(self, 1.55, 0.85, 1.2, seen, order++, false);

        var rest = list.Where(d => !d.IsGateway && !d.IsSelf).ToList();
        var buckets = Groups.Select(g => (g, list: rest.Where(d => g.Types.Contains(d.Type) || (g.Name == "不明" && !Groups.Any(x => x.Types.Contains(d.Type))))
                                             .OrderByDescending(d => d.Online).ThenBy(d => d.Ip, StringComparer.Ordinal).ToList()))
                            .Where(b => b.list.Count > 0).ToList();
        int total = Math.Max(1, buckets.Sum(b => b.list.Count));
        double angle = 0.35;
        var sectors = new List<Sector>();
        foreach (var (g, b) in buckets)
        {
            // each kind gets a slice of the circle, sized by how many devices it has
            double slice = Math.PI * 2 * b.Count / total;
            for (int i = 0; i < b.Count; i++)
            {
                var d = b[i];
                double a = angle + slice * (i + 0.5) / b.Count;
                double r = d.Online ? (i % 2 == 0 ? LaneIn : LaneOut) : OffR;   // stagger crowded slices; offline on the outer ring
                double y = d.Online ? 0.8 + (i % 3) * 0.14 : 0.24;
                Place(d, Math.Cos(a) * r, y, Math.Sin(a) * r, seen, order++, fresh.Contains(d.Mac));
            }
            sectors.Add(new Sector(g.Name, TypeColor(g.ColorOf), angle, angle + slice, b.Count(d => d.Online), b.Count));
            angle += slice;
        }
        _sectors = sectors;
        foreach (var gone in _nodes.Keys.Where(k => !seen.Contains(k)).ToList()) _nodes.Remove(gone);
        if (_nodes.Count > 0) _populated = true;
    }

    private void Place(LanDevice d, double x, double y, double z, HashSet<string> seen, int order, bool isNew)
    {
        seen.Add(d.Mac);
        if (!_nodes.TryGetValue(d.Mac, out var n))
        {
            // the first time they come out one after another; later a newly found device flashes
            var (fx, fy, fz) = d.IsGateway ? (x, y, z) : (0.0, RouterY, 0.0);
            n = new Node
            {
                X = fx, Y = fy, Z = fz,
                Phase = (d.Mac.GetHashCode() & 0xffff) / 65535.0 * Math.PI * 2,
                Appear = _populated ? 0 : -order * 0.08,
                Flash = _populated && d.Online ? 1 : 0,
                WasOnline = d.Online,
            };
            _nodes[d.Mac] = n;
        }
        else
        {
            if (d.Online && !n.WasOnline) n.Flash = 1; // answered (again)
            n.WasOnline = d.Online;
        }
        n.Dev = d;
        n.IsNew = isNew;
        (n.Tx, n.Ty, n.Tz) = (x, y, z);
    }

    // ------------------------------------------------------------ camera and input

    private void Touched()
    {
        _lastInput = DateTime.Now;
        _intro = 99; // a touch takes over from the opening swoop (and the floor finishes powering up)
    }

    private void ResetView()
    {
        _pitchTarget = Pitch0;
        _distTarget = Dist0;
        _distBeforeFocus = null;
        _spin = 0;
        Touched();
    }

    /// <summary>Turns the camera so the device comes to the front, and comes a little closer.</summary>
    private void FocusOn(Node n)
    {
        if (n.Dev.IsGateway) return;
        double want = -Math.PI / 2 - Math.Atan2(n.Tz, n.Tx);
        want += Math.Round((_yawTarget - want) / (Math.PI * 2)) * Math.PI * 2; // the short way round
        _yawTarget = want;
        _spin = 0;
        _distBeforeFocus ??= _distTarget;
        _distTarget = Math.Min(_distTarget, Dist0 * 0.86);
        Touched();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (e.ClickCount == 2 && HitTest(p) == null) { ResetView(); e.Handled = true; return; }
        _dragFrom = p;
        _dragged = false;
        _spin = _spinV = 0;
        _lastMoveMs = Environment.TickCount64;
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
            // how fast it is being turned, so it can keep turning when let go
            long now = Environment.TickCount64;
            double secs = Math.Max(1, now - _lastMoveMs) / 1000.0;
            _spinV = _spinV * 0.4 + dx * 0.008 / secs * 0.6;
            _lastMoveMs = now;
            _dragFrom = p;
            Touched();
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
                if (_nodes.TryGetValue(mac, out var n)) FocusOn(n);
                DeviceClicked?.Invoke(mac);
            }
            else if (Selected != null)
            {
                Selected = null;
                EmptyClicked?.Invoke();
            }
        }
        else if (Environment.TickCount64 - _lastMoveMs < 90) _spin = Math.Clamp(_spinV, -5, 5); // flung: it keeps turning
        _dragFrom = null;
    }

    protected override void OnMouseLeave(MouseEventArgs e) => _hover = null;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        _distTarget = Math.Clamp(_distTarget * (e.Delta > 0 ? 0.9 : 1.1), 6.5, 24);
        _distBeforeFocus = null;
        Touched();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case System.Windows.Input.Key.Left: _yawTarget -= 0.3; break;
            case System.Windows.Input.Key.Right: _yawTarget += 0.3; break;
            case System.Windows.Input.Key.Up: _pitchTarget = Math.Clamp(_pitchTarget - 0.1, 0.12, 1.25); break;
            case System.Windows.Input.Key.Down: _pitchTarget = Math.Clamp(_pitchTarget + 0.1, 0.12, 1.25); break;
            case System.Windows.Input.Key.Add or System.Windows.Input.Key.OemPlus: _distTarget = Math.Clamp(_distTarget * 0.9, 6.5, 24); break;
            case System.Windows.Input.Key.Subtract or System.Windows.Input.Key.OemMinus: _distTarget = Math.Clamp(_distTarget * 1.1, 6.5, 24); break;
            case System.Windows.Input.Key.Home: ResetView(); break;
            default: return;
        }
        _spin = 0;
        Touched();
        e.Handled = true;
    }

    private string? HitTest(Point p)
    {
        // nearest first: the one drawn last wins
        foreach (var n in _nodes.Values.OrderBy(n => n.V.Z))
            if (n.Radius > 0 && (n.Screen - p).Length <= Math.Max(n.Radius, 10) + 4) return n.Dev.Mac;
        return null;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        // 60 frames a second, also on faster screens (120 Hz: every 2nd screen frame, 240 Hz: every 4th).
        // Steps are timed by the screen frame's own time, so they are even (not by when this handler happened to run).
        var now = DateTime.Now;
        double t = e is RenderingEventArgs re ? re.RenderingTime.TotalSeconds : Environment.TickCount64 / 1000.0;
        if (t == _lastT) return;                       // Rendering can fire more than once for one screen frame
        if (_due > 0 && t < _due - 0.003) return;      // not this screen frame
        _due = _due <= 0 || t - _due > FrameStep ? t + FrameStep : _due + FrameStep; // fell behind: start over from now
        double dt = _lastT <= 0 ? FrameStep : Math.Clamp(t - _lastT, 0, 0.1);
        _lastT = t;
        _dt = dt;
        _clock += dt;
        _intro += dt;
        // flung: keeps turning and slows down
        if (_dragFrom == null && Math.Abs(_spin) > 0.01)
        {
            _yawTarget += _spin * dt;
            _spin *= Math.Exp(-dt * 2.4);
            _lastInput = now;
        }
        // turns slowly by itself when nobody touches it (not while a device is shown in the details)
        else if ((now - _lastInput).TotalSeconds > 4 && _dragFrom == null && _intro > 1.5 && _selected == null) _yawTarget += dt * 0.1;
        double k = 1 - Math.Exp(-dt * (_intro < 2.6 ? 1.8 : 8)); // the opening swoop glides in slowly
        _yaw += (_yawTarget - _yaw) * k;
        _pitch += (_pitchTarget - _pitch) * k;
        _dist += (_distTarget - _dist) * k;

        // the heartbeat: a soft wave runs out from the router every few seconds
        if (!Scanning && _intro > 2 && _clock - _lastBeat > BeatEvery) { _waves.Add(new Wave(_clock, 2)); _lastBeat = _clock; }

        double m = 1 - Math.Exp(-dt * 3), hk = 1 - Math.Exp(-dt * 12);
        foreach (var n in _nodes.Values)
        {
            n.Appear = Math.Min(1, n.Appear + dt * 1.4);
            if (n.Appear > 0) { n.X += (n.Tx - n.X) * m; n.Y += (n.Ty - n.Y) * m; n.Z += (n.Tz - n.Z) * m; }
            n.Phase += dt;
            n.Flash = Math.Max(0, n.Flash - dt / 1.6);
            n.Hot += ((n.Dev.Mac == _hover || n.Dev.Mac == _selected ? 1 : 0) - n.Hot) * hk;
            // lit up while the heartbeat passes under it
            double beat = 0, rr = Math.Sqrt(n.X * n.X + n.Z * n.Z);
            foreach (var wv in _waves)
                if (wv.Kind == 2) beat = Math.Max(beat, 1 - Math.Abs((_clock - wv.Start) * WaveSpeed - rr) / 0.5);
            n.Beat = Math.Max(n.Beat - dt * 1.6, beat);
        }
        foreach (var mo in _motes)
        {
            mo.A += dt * 0.035 * mo.Speed;
            mo.Y += dt * 0.07 * mo.Speed;
            if (mo.Y > 5) mo.Y = 0.2;
        }
        _sweep += dt * (Scanning ? 2.6 : 0.45);
        if (Scanning && _clock - _lastWave > 0.8) { _waves.Add(new Wave(_clock, 0)); _lastWave = _clock; }
        if (_wasScanning && !Scanning) _waves.Add(new Wave(_clock, 1)); // finished: one green wave
        _wasScanning = Scanning;
        _waves.RemoveAll(w => (_clock - w.Start) * WaveSpeed > (w.Kind == 2 ? OffR + 0.8 : FloorR));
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
        return new Point(ActualWidth / 2 + v.X * scale, ActualHeight * 0.47 - v.Y * scale);
    }

    private Point P(double x, double y, double z) => Project(View(x, y, z), out _);
    private Point P((double X, double Y, double Z) w) => Project(View(w.X, w.Y, w.Z), out _);

    /// <summary>Farther = fainter.</summary>
    private double FogAt(double z) => Math.Clamp(1.25 - (z - _dist) * 0.09, 0.35, 1);

    private Point[] Circle(double r, double y, int count, double cx = 0, double cz = 0)
    {
        var pts = new Point[count];
        for (int i = 0; i < count; i++)
        {
            double a = i * Math.PI * 2 / count;
            pts[i] = P(cx + Math.Cos(a) * r, y, cz + Math.Sin(a) * r);
        }
        return pts;
    }

    private Point[] Arc(double r, double a0, double a1)
    {
        int count = Math.Max(3, (int)(Math.Abs(a1 - a0) * 28));
        var pts = new Point[count + 1];
        for (int i = 0; i <= count; i++)
        {
            double a = a0 + (a1 - a0) * i / count;
            pts[i] = P(Math.Cos(a) * r, 0, Math.Sin(a) * r);
        }
        return pts;
    }

    private static (double X, double Y, double Z) Bez((double X, double Y, double Z) a, (double X, double Y, double Z) c, (double X, double Y, double Z) b, double t)
    {
        double u = 1 - t;
        return (u * u * a.X + 2 * u * t * c.X + t * t * b.X, u * u * a.Y + 2 * u * t * c.Y + t * t * b.Y, u * u * a.Z + 2 * u * t * c.Z + t * t * b.Z);
    }

    private static double EaseOutBack(double x)
    {
        x = Math.Clamp(x, 0, 1);
        const double c1 = 1.70158, c3 = c1 + 1;
        return 1 + c3 * Math.Pow(x - 1, 3) + c1 * Math.Pow(x - 1, 2);
    }

    private static double EaseOutCubic(double x) => 1 - Math.Pow(1 - Math.Clamp(x, 0, 1), 3);

    private static bool Inside(Point[] poly, Point p)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) && p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)
                inside = !inside;
        return inside;
    }

    private static Rect Bounds(Point[] pts)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var p in pts) { x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); }
        return new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
    }

    private static StreamGeometry Lines(Point[] pts, bool closed, bool filled = false)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(pts[0], filled, closed);
            c.PolyLineTo(pts[1..], true, true);
        }
        g.Freeze();
        return g;
    }

    private static double Overlap(Rect a, Rect b)
    {
        var r = Rect.Intersect(a, b);
        return r.IsEmpty ? 0 : r.Width * r.Height / 100.0;
    }

    // ------------------------------------------------------------ brushes, pens and texts are made once and reused

    private readonly Dictionary<(uint, int, int), Brush> _brushes = new();
    private readonly Dictionary<(uint, int, int), Pen> _pens = new();
    private readonly Dictionary<(string, int, uint, int), FormattedText> _texts = new();

    private static uint Key(Color c) => (uint)(c.R << 16 | c.G << 8 | c.B);
    private static int Q(double a) => (int)Math.Round(Math.Clamp(a, 0, 1) * 48);

    private Brush Cached(int kind, Color c, double a, Func<Color, double, Brush> make)
    {
        var key = (Key(c), kind, Q(a));
        if (!_brushes.TryGetValue(key, out var b))
        {
            b = make(c, Q(a) / 48.0);
            b.Freeze();
            _brushes[key] = b;
        }
        return b;
    }

    private static Color A(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    private Brush Solid(Color c, double a) => Cached(0, c, a, (c, a) => new SolidColorBrush(A(c, a)));

    /// <summary>Soft light: bright in the middle, fading out like a bloom.</summary>
    private Brush Glow(Color c, double a) => Cached(1, c, a, (c, a) => new RadialGradientBrush(new GradientStopCollection
    {
        new(A(c, a), 0), new(A(c, a * 0.55), 0.2), new(A(c, a * 0.16), 0.55), new(A(c, 0), 1),
    }));

    /// <summary>
    /// A soft light. Drawn as a square: the round gradient is clear outside its circle, so it looks the same as an
    /// ellipse, and a square is far cheaper to draw than an ellipse every frame.
    /// </summary>
    private void DrawGlow(DrawingContext dc, Color c, double a, Point p, double rx, double ry)
    {
        if (a < 0.011 || rx < 0.3 || ry < 0.1) return;
        dc.DrawRectangle(Glow(c, a), null, new Rect(p.X - rx, p.Y - ry, rx * 2, ry * 2));
    }

    /// <summary>A glass orb lit from the upper left: white-hot highlight, the device's color, a deep edge.</summary>
    private Brush Body(Color c, double a) => Cached(2, c, a, (c, a) =>
    {
        var deep = _light ? Ui.Blend(c, Color.FromRgb(0x24, 0x30, 0x44), 0.42) : Ui.Blend(c, Color.FromRgb(0x02, 0x05, 0x0C), 0.74);
        return new RadialGradientBrush(new GradientStopCollection
        {
            new(Ui.Blend(c, Colors.White, 0.8), 0), new(Ui.Blend(c, Colors.White, 0.25), 0.26), new(c, 0.56), new(Ui.Blend(c, deep, 0.6), 0.84), new(deep, 1),
        }) { GradientOrigin = new Point(0.34, 0.28), Center = new Point(0.44, 0.4), RadiusX = 0.68, RadiusY = 0.68, Opacity = a };
    });

    /// <summary>The thin bright edge of glass, lit from behind.</summary>
    private Brush Rim(Color c, double a) => Cached(3, c, a, (c, a) =>
    {
        var lit = Ui.Blend(c, Colors.White, 0.5);
        return new RadialGradientBrush(new GradientStopCollection
        {
            new(A(lit, 0), 0), new(A(lit, 0), 0.74), new(A(lit, 0.85), 0.95), new(A(c, 0.3), 1),
        }) { Opacity = a };
    });

    /// <summary>The router's light on the side of an orb that faces it (one of 24 directions).</summary>
    private Brush RouterLight(int dir, double a)
    {
        var col = Ui.Blend(TypeColor("ルーター"), Colors.White, 0.3);
        return Cached(100 + dir, col, a, (c, a) =>
        {
            double ang = dir / 24.0 * Math.PI * 2, dx = Math.Cos(ang), dy = Math.Sin(ang);
            return new LinearGradientBrush(new GradientStopCollection { new(A(c, a), 0), new(A(c, a * 0.45), 0.26), new(A(c, 0), 0.6) },
                new Point(0.5 + 0.5 * dx, 0.5 + 0.5 * dy), new Point(0.5 - 0.5 * dx, 0.5 - 0.5 * dy));
        });
    }

    private Pen PenOf(Color c, double a, double thick, bool dashed = false)
    {
        int t10 = (int)Math.Round(thick * 10);
        var key = (Key(c), Q(a), dashed ? -t10 : t10);
        if (!_pens.TryGetValue(key, out var p))
        {
            p = new Pen(Solid(c, a), t10 / 10.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            if (dashed) p.DashStyle = new DashStyle(new[] { 2.5, 3.0 }, 0);
            p.Freeze();
            _pens[key] = p;
        }
        return p;
    }

    private static Pen Stroke(Brush b, double thick)
    {
        var p = new Pen(b, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }

    private const int Bold = 1, Center = 2, IconFont = 4;

    private FormattedText Text(string s, double size, Color c, double a, int style = 0)
    {
        int sz = (int)Math.Round(size * 4);
        var key = (s, sz, Key(c) | (uint)Q(a) << 24, style);
        if (_texts.TryGetValue(key, out var t)) return t;
        if (_texts.Count > 900) _texts.Clear();
        t = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            (style & IconFont) != 0 ? _icon : (style & Bold) != 0 ? _uiBold : _ui, sz / 4.0, Solid(c, a), _dpi)
        { TextAlignment = (style & Center) != 0 ? TextAlignment.Center : TextAlignment.Left };
        _texts[key] = t;
        return t;
    }

    private static Brush Depthwise(Color c, double a, Rect floor)
    {
        // far (top of the floor) fades, near (bottom) is brightest
        var b = new LinearGradientBrush(new GradientStopCollection { new(A(c, a * 0.12), 0), new(A(c, a * 0.5), 0.45), new(A(c, a), 1) })
        { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, floor.Top), EndPoint = new Point(0, floor.Bottom) };
        b.Freeze();
        return b;
    }

    // ------------------------------------------------------------ colors

    private Color FloorLine => _light ? Color.FromRgb(0x5E, 0x74, 0x96) : Color.FromRgb(0x4F, 0x8C, 0xD6);
    private Color Accent => _light ? Ui.SkyC : Ui.CyanC;
    private Color Ink => _light ? Color.FromRgb(0x1A, 0x22, 0x30) : Color.FromRgb(0xEE, 0xF3, 0xF8);
    private Color Faint => _light ? Color.FromRgb(0x4A, 0x58, 0x6C) : Color.FromRgb(0xA9, 0xB8, 0xCC);
    private Color PanelC => _light ? Colors.White : Color.FromRgb(0x07, 0x0D, 0x1A);
    private Color RouterC => TypeColor("ルーター");

    // ------------------------------------------------------------ the kept picture: sky and floor

    private BitmapSource? _scene;
    private (int W, int H, double Pitch, double Dist, double Dpi) _sceneKey, _pendingKey;
    private int _stable;

    /// <summary>Draws the sky and the floor: from the kept picture when the camera has not tilted or zoomed, else directly.</summary>
    private void DrawScene(DrawingContext dc, double w, double h)
    {
        if (_intro < RevealTime) { DrawBackdrop(dc, w, h, EaseOutCubic(_intro / RevealTime)); return; } // the floor powers up
        var key = ((int)w, (int)h, Math.Round(_pitch, 3), Math.Round(_dist, 2), _dpi);
        if (_scene != null && key == _sceneKey) { dc.DrawImage(_scene, new Rect(0, 0, w, h)); return; }
        _stable = key == _pendingKey ? _stable + 1 : 0;
        _pendingKey = key;
        if (_stable < 2) { DrawBackdrop(dc, w, h, 1); return; } // still moving: no point keeping it
        var dv = new DrawingVisual();
        using (var c = dv.RenderOpen()) DrawBackdrop(c, w, h, 1);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(w * _dpi), (int)Math.Ceiling(h * _dpi), 96 * _dpi, 96 * _dpi, PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        _scene = bmp;
        _sceneKey = key;
        dc.DrawImage(bmp, new Rect(0, 0, w, h));
    }

    private void DrawBackdrop(DrawingContext dc, double w, double h, double reveal)
    {
        var rect = new Rect(0, 0, w, h);
        dc.PushClip(new RectangleGeometry(rect, 12, 12));
        // deep sky with faint clouds of color
        var top = _light ? Color.FromRgb(0xF8, 0xFA, 0xFD) : Color.FromRgb(0x0B, 0x12, 0x24);
        var bottom = _light ? Color.FromRgb(0xDF, 0xE6, 0xF0) : Color.FromRgb(0x02, 0x04, 0x0A);
        dc.DrawRectangle(new LinearGradientBrush(top, bottom, 90), null, rect);
        DrawGlow(dc, _light ? Ui.SkyC : Color.FromRgb(0x0E, 0x74, 0x90), _light ? 0.10 : 0.26, new Point(w * 0.2, h * 0.25), w * 0.55, h * 0.6);
        DrawGlow(dc, _light ? Ui.VioletC : Color.FromRgb(0x5B, 0x21, 0xB6), _light ? 0.07 : 0.22, new Point(w * 0.84, h * 0.16), w * 0.5, h * 0.55);
        DrawGlow(dc, _light ? Ui.PinkC : Color.FromRgb(0x1D, 0x4E, 0xD8), _light ? 0.04 : 0.16, new Point(w * 0.66, h * 0.95), w * 0.6, h * 0.66);
        var o = P(0, 0, 0);
        var rim = Circle(FloorR, 0, 120);
        var bb = Bounds(rim);
        // light along the horizon, behind the far edge of the platform
        DrawGlow(dc, Accent, _light ? 0.08 : 0.16, new Point(o.X, bb.Top + bb.Height * 0.06), bb.Width * 0.7, bb.Height * 0.2);
        DrawGlow(dc, Ui.Blend(Accent, Colors.White, 0.3), _light ? 0.05 : 0.1, new Point(o.X, bb.Top + bb.Height * 0.04), bb.Width * 0.45, bb.Height * 0.05);

        // while the view opens, the floor powers up from the middle out
        if (reveal < 1) dc.PushClip(Lines(Circle(Math.Max(0.05, FloorR * reveal), 0, 96), true, true));
        // a wide glow under the platform
        DrawGlow(dc, Accent, _light ? 0.10 : 0.14, o, bb.Width * 0.75, bb.Height * 0.95);

        // the glossy floor: lit in the middle, fading into the dark at its edge
        var rel = new Point((o.X - bb.X) / bb.Width, (o.Y - bb.Y) / bb.Height);
        var disc = new RadialGradientBrush(_light
            ? new GradientStopCollection { new(A(Colors.White, 0.95), 0), new(A(Color.FromRgb(0xE4, 0xEB, 0xF4), 0.85), 0.55), new(A(Color.FromRgb(0xD0, 0xDA, 0xE8), 0.5), 0.85), new(A(Color.FromRgb(0xD0, 0xDA, 0xE8), 0), 1) }
            : new GradientStopCollection { new(A(Color.FromRgb(0x14, 0x3A, 0x5C), 0.78), 0), new(A(Color.FromRgb(0x08, 0x18, 0x2C), 0.86), 0.35), new(A(Color.FromRgb(0x03, 0x08, 0x12), 0.86), 0.8), new(A(Color.FromRgb(0x03, 0x08, 0x12), 0), 1) })
        { Center = rel, GradientOrigin = rel, RadiusX = 0.5, RadiusY = 0.5 };
        dc.DrawGeometry(disc, null, Lines(rim, true, true));

        // fine rings every half step (round, so the kept picture looks right from every side)
        var fine = new StreamGeometry();
        using (var c = fine.Open())
            for (double r = 1.25; r < FloorR - 0.4; r += 0.5)
            {
                var pts = Circle(r, 0, 96);
                c.BeginFigure(pts[0], false, true); c.PolyLineTo(pts[1..], true, true);
            }
        fine.Freeze();
        dc.DrawGeometry(null, new Pen(Depthwise(FloorLine, _light ? 0.16 : 0.12, bb), 0.6), fine);

        // lanes where the devices float: online (inner) and offline (outer)
        foreach (var (r0, r1, a) in new[] { (LaneIn - 0.35, LaneOut + 0.4, _light ? 0.05 : 0.04), (OffR - 0.28, OffR + 0.28, _light ? 0.03 : 0.025) })
        {
            var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
            using (var c = g.Open())
            {
                var outer = Circle(r1, 0, 96); var inner = Circle(r0, 0, 96);
                c.BeginFigure(outer[0], true, true); c.PolyLineTo(outer[1..], false, false);
                c.BeginFigure(inner[0], true, true); c.PolyLineTo(inner[1..], false, false);
            }
            g.Freeze();
            dc.DrawGeometry(Depthwise(Accent, a * 4, bb), null, g);
        }

        // rings that glow
        var major = new StreamGeometry();
        using (var c = major.Open())
            foreach (var r in new[] { 1.0, 2.0, LaneOut + 0.4, SectorR })
            {
                var pts = Circle(r, 0, 120);
                c.BeginFigure(pts[0], false, true); c.PolyLineTo(pts[1..], true, true);
            }
        major.Freeze();
        dc.DrawGeometry(null, new Pen(Depthwise(FloorLine, _light ? 0.12 : 0.14, bb), 4), major);
        dc.DrawGeometry(null, new Pen(Depthwise(FloorLine, _light ? 0.45 : 0.5, bb), 0.9), major);
        // the platform's lit edge
        var edge = Lines(Circle(EdgeR, 0, 120), true);
        dc.DrawGeometry(null, new Pen(Depthwise(Accent, _light ? 0.25 : 0.34, bb), 6), edge);
        dc.DrawGeometry(null, new Pen(Depthwise(Ui.Blend(Accent, Colors.White, 0.45), _light ? 0.7 : 0.9, bb), 1.2), edge);

        // a lit emblem under the router
        var pad = Bounds(Circle(1.3, 0, 48));
        DrawGlow(dc, RouterC, _light ? 0.25 : 0.4, o, pad.Width * 0.5, pad.Height * 0.5);
        foreach (var r in new[] { 0.32, 0.5 })
            dc.DrawGeometry(null, PenOf(Ui.Blend(RouterC, Colors.White, 0.3), _light ? 0.5 : 0.6, 1), Lines(Circle(r, 0, 48), true));

        if (reveal < 1)
        {
            dc.Pop();
            // the bright front of the power-up
            var front = Lines(Circle(Math.Max(0.05, FloorR * reveal), 0, 96), true);
            double fa = Math.Sin(reveal * Math.PI) * (_light ? 0.7 : 1);
            dc.DrawGeometry(null, PenOf(Accent, 0.25 * fa, 9), front);
            dc.DrawGeometry(null, PenOf(Ui.Blend(Accent, Colors.White, 0.5), 0.9 * fa, 1.6), front);
        }

        // darker corners
        var vignette = new RadialGradientBrush(new GradientStopCollection
        {
            new(A(Colors.Black, 0), 0.55), new(A(_light ? Color.FromRgb(0x33, 0x41, 0x55) : Colors.Black, _light ? 0.12 : 0.55), 1),
        }) { RadiusX = 0.75, RadiusY = 0.78 };
        dc.DrawRectangle(vignette, null, rect);
        dc.Pop();
    }

    // ------------------------------------------------------------ drawing, each frame

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 10 || h < 10) return;
        FramesDrawn++;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (dpi != _dpi) { _dpi = dpi; _texts.Clear(); }

        DrawScene(dc, w, h);
        var rim = Circle(FloorR, 0, 72);
        var bb = Bounds(rim);
        DrawStars(dc, w, h, rim);
        DrawMeteor(dc, w, h);

        foreach (var n in _nodes.Values)
        {
            n.Bob = n.Dev.Online ? Math.Sin(n.Phase * 1.3) * 0.06 : 0;
            n.V = View(n.X, n.Y + n.Bob, n.Z);
            n.P = Project(n.V, out n.S);
            n.Fog = FogAt(n.V.Z);
            double appear = n.Appear <= 0 ? 0 : EaseOutBack(n.Appear);
            n.Size = (n.Dev.IsGateway ? 0.5 : n.Dev.IsSelf ? 0.4 : 0.34) * n.S * appear * (1 + 0.12 * n.Hot);
            if (n.Appear <= 0) n.Radius = 0;
        }
        var order = _nodes.Values.Where(n => n.Appear > 0).OrderByDescending(n => n.V.Z).ToList();
        var router = order.FirstOrDefault(n => n.Dev.IsGateway);

        DrawFloorLive(dc, bb, order);
        DrawReflections(dc, order, router);
        DrawPools(dc, order, router);
        DrawLinks(dc, order, router);
        DrawMotes(dc, near: false);
        foreach (var n in order)
        {
            if (n == router)
            {
                var c3 = (n.X, n.Y + n.Bob, n.Z);
                DrawBeam(dc, n, mirror: false);
                DrawCage(dc, n, front: false);
                DrawTiltRing(dc, c3, n.V.Z, 1.12 * EaseOutBack(n.Appear), 1.08, 1 - _clock * 0.6, RingC, n.Fog, false, -1.6);
                DrawOrb(dc, n, null);
                DrawCage(dc, n, front: true);
                DrawTiltRing(dc, c3, n.V.Z, 1.12 * EaseOutBack(n.Appear), 1.08, 1 - _clock * 0.6, RingC, n.Fog, true, -1.6);
                DrawFlare(dc, n);
            }
            else DrawOrb(dc, n, router?.P);
        }
        LayoutLabels(order);
        foreach (var n in order) DrawLabel(dc, n);
        DrawMotes(dc, near: true);
        DrawHud(dc, w, h);
    }

    private Color RingC => Ui.Blend(RouterC, Colors.White, 0.25);
    private Pen? _spokePen;
    private Rect _spokeBB;

    private void DrawStars(DrawingContext dc, double w, double h, Point[] rim)
    {
        if (_light) return;
        var geos = new StreamGeometry[3];
        var ctx = new StreamGeometryContext[3];
        for (int g = 0; g < 3; g++) { geos[g] = new StreamGeometry(); ctx[g] = geos[g].Open(); }
        foreach (var s in _stars)
        {
            var v = View(s.X, s.Y, s.Z);
            if (v.Z < 1) continue;
            var p = Project(v, out _);
            if (p.X < 0 || p.Y < 0 || p.X > w || p.Y > h || Inside(rim, p)) continue; // behind the floor
            double r = s.Size / 2;
            var c = ctx[s.G];
            c.BeginFigure(new Point(p.X - r, p.Y - r), true, true);
            c.PolyLineTo(new[] { new Point(p.X + r, p.Y - r), new Point(p.X + r, p.Y + r), new Point(p.X - r, p.Y + r) }, false, false);
        }
        var starC = Color.FromRgb(0xD8, 0xE6, 0xFF);
        for (int g = 0; g < 3; g++)
        {
            ctx[g].Close();
            double a = 0.42 + 0.3 * Math.Sin(_clock * (0.6 + g * 0.45) + g * 2.1);
            dc.DrawGeometry(Solid(starC, a), null, geos[g]);
        }
    }

    /// <summary>Now and then a shooting star crosses the sky (dark theme).</summary>
    private void DrawMeteor(DrawingContext dc, double w, double h)
    {
        if (_light) return;
        if (_clock >= _meteorNext)
        {
            _meteorAt = _clock;
            _meteorFrom = new Point(w * (0.15 + 0.7 * _rnd.NextDouble()), h * (0.03 + 0.16 * _rnd.NextDouble()));
            double ang = (_rnd.NextDouble() < 0.5 ? 0.32 : Math.PI - 0.32) + (_rnd.NextDouble() - 0.5) * 0.25;
            _meteorDir = new Vector(Math.Cos(ang), Math.Sin(ang));
            _meteorNext = _clock + 7 + _rnd.NextDouble() * 10;
        }
        double t = _clock - _meteorAt;
        if (t < 0 || t > 0.9) return;
        double env = Math.Sin(t / 0.9 * Math.PI);
        var head = _meteorFrom + _meteorDir * (t * 460);
        var tail = head - _meteorDir * (50 + 130 * env);
        var br = new LinearGradientBrush(A(Color.FromRgb(0x9F, 0xD8, 0xFF), 0), A(Colors.White, 0.9 * env), 0)
        { MappingMode = BrushMappingMode.Absolute, StartPoint = tail, EndPoint = head };
        br.Freeze();
        dc.DrawLine(Stroke(br, 1.5), tail, head);
        DrawGlow(dc, Color.FromRgb(0xCF, 0xEC, 0xFF), 0.8 * env, head, 6, 6);
    }

    /// <summary>
    /// The moving parts of the floor: spokes and dial ticks (they turn with it), the colored arcs of each kind with
    /// their name tags, the radar, the scan's progress, sonar and heartbeat waves, ripples and this PC's locator.
    /// </summary>
    private void DrawFloorLive(DrawingContext dc, Rect bb, List<Node> order)
    {
        var o = P(0, 0, 0);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            for (int i = 0; i < 12; i++)
            {
                double a = i / 12.0 * Math.PI * 2;
                c.BeginFigure(P(Math.Cos(a) * 0.9, 0, Math.Sin(a) * 0.9), false, false);
                c.LineTo(P(Math.Cos(a) * (SectorR - 0.15), 0, Math.Sin(a) * (SectorR - 0.15)), true, false);
            }
            for (int i = 0; i < 120; i++)
            {
                double a = i / 120.0 * Math.PI * 2, r1 = i % 10 == 0 ? TickR + 0.3 : TickR + 0.14;
                c.BeginFigure(P(Math.Cos(a) * TickR, 0, Math.Sin(a) * TickR), false, false);
                c.LineTo(P(Math.Cos(a) * r1, 0, Math.Sin(a) * r1), true, false);
            }
        }
        g.Freeze();
        if (_spokePen == null || bb != _spokeBB) { _spokePen = Stroke(Depthwise(FloorLine, _light ? 0.32 : 0.28, bb), 0.6); _spokeBB = bb; }
        dc.DrawGeometry(null, _spokePen, g);

        // each kind's slice: a colored arc on the ring, in pieces that fade with distance
        foreach (var s in _sectors)
        {
            double span = s.A1 - s.A0;
            if (span < 0.06) continue;
            double gap = Math.Min(0.07, span * 0.2), a0 = s.A0 + gap, a1 = s.A1 - gap;
            int pieces = Math.Max(1, (int)Math.Ceiling((a1 - a0) / 0.75));
            var lit = Ui.Blend(s.Color, Colors.White, 0.15);
            for (int i = 0; i < pieces; i++)
            {
                double p0 = a0 + (a1 - a0) * i / pieces, p1 = a0 + (a1 - a0) * (i + 1) / pieces, mid = (p0 + p1) / 2;
                double fog = Math.Pow(FogAt(View(Math.Cos(mid) * SectorR, 0, Math.Sin(mid) * SectorR).Z), 1.6);
                var geo = Lines(Arc(SectorR, p0, p1), false);
                dc.DrawGeometry(null, PenOf(s.Color, (_light ? 0.16 : 0.2) * fog, 6), geo);
                dc.DrawGeometry(null, PenOf(lit, (_light ? 0.8 : 0.95) * fog, 2), geo);
            }
        }

        // radar: a fading wedge that turns, fast while a scan runs
        double strength = (Scanning ? 0.2 : 0.05) * (_light ? 0.7 : 1);
        const double span2 = 1.1;
        int slices = Scanning ? 12 : 4;
        for (int i = 0; i < slices; i++)
        {
            double a0 = _sweep - (i + 1) * span2 / slices, a1 = _sweep - i * span2 / slices;
            var pts = new Point[6];
            pts[0] = o;
            for (int j = 0; j <= 4; j++) { double a = a0 + (a1 - a0) * j / 4; pts[j + 1] = P(Math.Cos(a) * SectorR, 0, Math.Sin(a) * SectorR); }
            dc.DrawGeometry(Solid(Accent, strength * Math.Pow(1 - i / (double)slices, 2) * (Scanning ? 1 : 1.6)), null, Lines(pts, true, true));
        }
        dc.DrawLine(PenOf(Ui.Blend(Accent, Colors.White, 0.3), Math.Min(1, strength * 3.5), 1.3), o, P(Math.Cos(_sweep) * SectorR, 0, Math.Sin(_sweep) * SectorR));

        // how far the scan is: an arc fills the platform's edge, with a bright head
        if (Scanning && Progress > 0.005)
        {
            double a1 = -Math.PI / 2 + Math.PI * 2 * Math.Min(1, Progress);
            var arc = Lines(Arc(EdgeR, -Math.PI / 2, a1), false);
            dc.DrawGeometry(null, PenOf(Accent, _light ? 0.25 : 0.3, 8), arc);
            dc.DrawGeometry(null, PenOf(Ui.Blend(Accent, Colors.White, 0.5), 1, 2.2), arc);
            var head = P(Math.Cos(a1) * EdgeR, 0, Math.Sin(a1) * EdgeR);
            DrawGlow(dc, Ui.Blend(Accent, Colors.White, 0.4), 0.95, head, 16, 16);
        }

        // sonar waves from the router while scanning, a green one when it is done, a soft heartbeat otherwise
        foreach (var wv in _waves)
        {
            double r = (_clock - wv.Start) * WaveSpeed;
            if (r < 0.1) continue;
            if (wv.Kind == 2)
            {
                double ba = 0.5 * Math.Pow(Math.Max(0, 1 - r / (OffR + 0.8)), 1.4) * Math.Min(1, r * 2) * (_light ? 0.7 : 1);
                var beat = Lines(Circle(r, 0, 96), true);
                dc.DrawGeometry(null, PenOf(RouterC, ba * 0.22, 6), beat);
                dc.DrawGeometry(null, PenOf(Ui.Blend(RouterC, Colors.White, 0.35), ba, 1.1), beat);
                continue;
            }
            double a = (wv.Kind == 1 ? 0.85 : 0.6) * Math.Pow(1 - r / FloorR, 1.3) * (_light ? 0.8 : 1);
            var col = wv.Kind == 1 ? Ui.OkC : Accent;
            var ring = Lines(Circle(r, 0, 96), true);
            dc.DrawGeometry(null, PenOf(col, a * 0.22, 7), ring);
            dc.DrawGeometry(null, PenOf(Ui.Blend(col, Colors.White, 0.35), a, wv.Kind == 1 ? 2.2 : 1.6), ring);
        }
        // a ripple on the floor under each device that has just answered, and the "you are here" ripple under this PC
        foreach (var n in order)
        {
            if (n.Flash > 0)
            {
                double f = 1 - n.Flash;
                dc.DrawGeometry(null, PenOf(TypeColor(n.Dev.Type), n.Flash * 0.8, 1.5), Lines(Circle(0.25 + f * 1.4, 0, 48, n.X, n.Z), true));
            }
            if (n.Dev.IsSelf)
                for (int k = 0; k < 2; k++)
                {
                    double ph = (_clock / 2.4 + k * 0.5) % 1.0;
                    dc.DrawGeometry(null, PenOf(TypeColor("このPC"), Math.Pow(1 - ph, 1.5) * 0.75 * n.Fog, 1.3), Lines(Circle(0.22 + ph * 0.85, 0, 40, n.X, n.Z), true));
                }
        }

        // name tags of the kinds, on their arcs
        _tags.Clear();
        foreach (var s in _sectors)
        {
            if (s.A1 - s.A0 < 0.06) continue;
            double mid = (s.A0 + s.A1) / 2;
            var v = View(Math.Cos(mid) * SectorR, 0, Math.Sin(mid) * SectorR);
            var at = Project(v, out _);
            double fog = FogAt(v.Z);
            var t = Text($"{Loc.T(s.Name)}  {s.Online}/{s.Total}", 10.5, Ui.Blend(s.Color, Ink, _light ? 0.45 : 0.4), Math.Min(1, fog * 1.05), Center);
            var box = new Rect(at.X - t.Width / 2 - 8, at.Y - t.Height / 2 - 1.5, t.Width + 16, t.Height + 3);
            dc.DrawRoundedRectangle(Solid(PanelC, (_light ? 0.88 : 0.8) * fog), PenOf(s.Color, 0.6 * fog, 1), box, box.Height / 2, box.Height / 2);
            dc.DrawText(t, new Point(at.X, at.Y - t.Height / 2));
            _tags.Add(box);
        }
    }

    private void DrawReflections(DrawingContext dc, List<Node> order, Node? router)
    {
        if (router != null) DrawBeam(dc, router, mirror: true);
        foreach (var n in order)
        {
            var mv = View(n.X, -(n.Y + n.Bob), n.Z);
            var mp = Project(mv, out double ms);
            double size = n.S > 0 ? n.Size / n.S * ms : 0;
            if (size < 0.5) continue;
            var c = Tint(n);
            double a = (_light ? 0.2 : 0.42) * n.Fog * Math.Exp(-n.Y * 0.3) * (n.Dev.Online ? 1 : 0.4);
            DrawGlow(dc, c, a, mp, size * 1.9, size * 1.9);
            DrawGlow(dc, Ui.Blend(c, Colors.White, 0.4), a * 0.8, mp, size * 0.75, size * 0.75);
        }
    }

    /// <summary>
    /// Light (dark theme) or shadow (light theme) on the floor under each device, the thin stem to it,
    /// and a faint trace on the floor from the router to it, like its shadow on a map.
    /// </summary>
    private void DrawPools(DrawingContext dc, List<Node> order, Node? router)
    {
        double squash = Math.Max(0.15, Math.Sin(_pitch)) * 0.85;
        var ro = router != null ? P(router.X, 0, router.Z) : P(0, 0, 0);
        foreach (var n in order)
        {
            var f = P(n.X, 0, n.Z);
            var c = Tint(n);
            double rx = n.Size * 1.8;
            if (_light) DrawGlow(dc, Color.FromRgb(0x1E, 0x29, 0x3B), 0.22 * n.Fog, f, rx * 0.8, rx * 0.8 * squash);
            else if (n.Dev.Online) DrawGlow(dc, c, 0.4 * n.Fog * (1 + 0.8 * n.Beat), f, rx, rx * squash);
            if (n.Dev.IsGateway) continue;
            if (n.Dev.Online) dc.DrawLine(PenOf(c, (_light ? 0.14 : 0.12) * n.Fog, 1), ro, f);
            dc.DrawLine(PenOf(c, (n.Dev.Online ? 0.3 : 0.12) * n.Fog, 1), f, new Point(n.P.X, n.P.Y + n.Size * 0.9));
        }
    }

    /// <summary>
    /// Curved links from the router, their color running from the router's to the device's; online ones carry
    /// packets of light both ways (faster for a quick answer). A device that has just answered lights its link up.
    /// </summary>
    private void DrawLinks(DrawingContext dc, List<Node> order, Node? router)
    {
        (double X, double Y, double Z) a3 = router != null ? (router.X, router.Y + router.Bob, router.Z) : (0, RouterY, 0);
        var rc = RouterC;
        var pts = new Point[20];
        foreach (var n in order)
        {
            if (n.Dev.IsGateway) continue;
            (double X, double Y, double Z) b3 = (n.X, n.Y + n.Bob, n.Z);
            double len = Math.Sqrt((b3.X - a3.X) * (b3.X - a3.X) + (b3.Z - a3.Z) * (b3.Z - a3.Z));
            (double X, double Y, double Z) c3 = ((a3.X + b3.X) / 2, Math.Max(a3.Y, b3.Y) + 0.35 + len * 0.1, (a3.Z + b3.Z) / 2);
            for (int i = 0; i < pts.Length; i++) pts[i] = P(Bez(a3, c3, b3, i / (double)(pts.Length - 1)));
            var geo = Lines(pts, false);
            var c = Tint(n);
            double fog = n.Fog * Math.Min(1, n.Appear * 1.5);
            if (!n.Dev.Online)
            {
                dc.DrawGeometry(null, PenOf(c, 0.22 * fog, 1, dashed: true), geo);
                continue;
            }
            double lift = Math.Min(1, n.Hot + n.Flash * 1.5);
            dc.DrawGeometry(null, PenOf(c, (0.08 + 0.14 * lift) * fog, 5 + 2.5 * lift), geo);
            double ca = Math.Min(1, (0.6 + 0.4 * lift) * fog);
            dc.DrawGeometry(null, LinkPen(c, ca, pts[0], pts[^1], 1.2 + 0.9 * lift), geo);

            double speed = 0.32 + 0.3 * (1 - Math.Min(100, n.Dev.PingMs ?? 60) / 100);
            for (int k = 0; k < 2; k++)
            {
                double f = (_clock * speed * (k == 0 ? 1 : 0.8) + n.Phase * 0.13 + k * 0.5) % 1.0;
                double env = Math.Sin(f * Math.PI);
                var pc = k == 0 ? c : Ui.Blend(rc, c, 0.35); // the one going out wears the device's color, the answer the router's
                for (int j = 4; j >= 0; j--)
                {
                    double tf = f - j * 0.028;
                    if (tf < 0) continue;
                    var w = Bez(a3, c3, b3, k == 0 ? tf : 1 - tf); // one goes out to the device, one comes back
                    var p = Project(View(w.X, w.Y, w.Z), out double s);
                    double r = Math.Clamp(s * 0.012, 1.2, 3.4) * (1 - j * 0.16);
                    if (j == 0)
                    {
                        DrawGlow(dc, pc, 0.85 * env * fog, p, r * 3.6, r * 3.6);
                        dc.DrawEllipse(Solid(Ui.Blend(pc, Colors.White, 0.75), env * fog), null, p, r, r);
                    }
                    else dc.DrawEllipse(Solid(pc, 0.5 * env * fog * (1 - j / 5.0)), null, p, r * 0.8, r * 0.8);
                }
            }
        }
    }

    private readonly Dictionary<(uint, int, int, int), Pen> _linkPens = new();

    /// <summary>
    /// The core of a link: router color at the router's end, the device's at its end. The gradient runs corner to
    /// corner across the link's bounds (four ways, by where the router is), so the pens can be kept and reused.
    /// </summary>
    private Pen LinkPen(Color c, double a, Point from, Point to, double thick)
    {
        int corner = (from.X <= to.X ? 0 : 1) | (from.Y <= to.Y ? 0 : 2), t10 = (int)Math.Round(thick * 10);
        var key = (Key(c), Q(a), corner, t10);
        if (_linkPens.TryGetValue(key, out var pen)) return pen;
        double aq = Q(a) / 48.0, sx = corner & 1, sy = (corner & 2) >> 1;
        var grad = new LinearGradientBrush(new GradientStopCollection
        {
            new(A(Ui.Blend(RouterC, Colors.White, 0.2), aq * 0.85), 0), new(A(Ui.Blend(c, Colors.White, 0.2), aq), 0.75),
        }, new Point(sx, sy), new Point(1 - sx, 1 - sy));
        pen = Stroke(grad, t10 / 10.0);
        _linkPens[key] = pen;
        return pen;
    }

    /// <summary>A beam of light rising from the floor through the router (or its mirror image under the floor).</summary>
    private void DrawBeam(DrawingContext dc, Node r, bool mirror)
    {
        var c = RouterC;
        var b0 = P(r.X, 0, r.Z);
        var b1 = P(r.X, mirror ? -BeamTop * 0.5 : BeamTop, r.Z);
        var d = b1 - b0;
        if (d.Length < 2) return;
        d.Normalize();
        var nrm = new Vector(-d.Y, d.X);
        double appear = Math.Clamp(r.Appear, 0, 1);
        double a = (_light ? 0.16 : 0.26) * (mirror ? 0.4 : 1) * appear * (1 + 0.08 * Math.Sin(_clock * 1.7));
        void Quad(double w0, double w1, Color col, double alpha)
        {
            var pts = new[] { b0 + nrm * w0, b1 + nrm * w1, b1 - nrm * w1, b0 - nrm * w0 };
            var br = new LinearGradientBrush(new GradientStopCollection { new(A(col, alpha), 0), new(A(col, alpha * 0.45), 0.3), new(A(col, 0), 1) })
            { MappingMode = BrushMappingMode.Absolute, StartPoint = b0, EndPoint = b1 };
            br.Freeze();
            dc.DrawGeometry(br, null, Lines(pts, true, true));
        }
        Quad(r.Size * 0.75, r.Size * 0.12, c, a);
        Quad(r.Size * 0.14, r.Size * 0.03, Ui.Blend(c, Colors.White, 0.6), Math.Min(1, a * 1.6));
        if (mirror) return;
        // sparks rising up the beam
        for (int i = 0; i < 8; i++)
        {
            double f = (_clock * 0.3 + i / 8.0) % 1.0;
            var p = P(r.X + Math.Sin(i * 1.7 + _clock) * 0.07, r.Y + f * (BeamTop - r.Y), r.Z + Math.Cos(i * 2.3 + _clock) * 0.07);
            DrawGlow(dc, Ui.Blend(c, Colors.White, 0.4), 0.9 * (1 - f) * appear, p, 4, 4);
        }
    }

    /// <summary>
    /// The router's cage: an icosahedron of light turning slowly around it, glowing at the corners, with sparks
    /// running along its edges. The back half is drawn behind the router, the front half in front of it.
    /// </summary>
    private void DrawCage(DrawingContext dc, Node r, bool front)
    {
        double rad = 0.86 * EaseOutBack(r.Appear);
        if (rad < 0.05) return;
        double spin = _clock * 0.22, tilt = 0.42;
        double cs = Math.Cos(spin), sn = Math.Sin(spin), ct = Math.Cos(tilt), st = Math.Sin(tilt);
        double cx = r.X, cy = r.Y + r.Bob, cz = r.Z;
        Span<Point> pts = stackalloc Point[12];
        Span<bool> near = stackalloc bool[12];
        for (int i = 0; i < 12; i++)
        {
            var v = IcoV[i];
            double x1 = v.X * cs - v.Z * sn, z1 = v.X * sn + v.Z * cs;
            double y2 = v.Y * ct - z1 * st, z2 = v.Y * st + z1 * ct;
            var vv = View(cx + x1 * rad, cy + y2 * rad, cz + z2 * rad);
            near[i] = vv.Z < r.V.Z;
            pts[i] = Project(vv, out _);
        }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
            foreach (var (a, b) in IcoE)
            {
                if ((near[a] && near[b]) != front) continue;
                ctx.BeginFigure(pts[a], false, false);
                ctx.LineTo(pts[b], true, false);
            }
        g.Freeze();
        var c = Ui.Blend(RouterC, Colors.White, 0.3);
        double fa = r.Fog * Math.Clamp(r.Appear, 0, 1) * (_light ? 0.8 : 1);
        if (front)
        {
            dc.DrawGeometry(null, PenOf(c, 0.12 * fa, 4), g);
            dc.DrawGeometry(null, PenOf(c, 0.62 * fa, 1.1), g);
        }
        else dc.DrawGeometry(null, PenOf(c, 0.24 * fa, 0.9), g);
        for (int i = 0; i < 12; i++)
        {
            if (near[i] != front) continue;
            DrawGlow(dc, c, (front ? 0.85 : 0.35) * fa, pts[i], front ? 7 : 5, front ? 7 : 5);
            if (front) dc.DrawEllipse(Solid(Colors.White, 0.9 * fa), null, pts[i], 1.4, 1.4);
        }
        // sparks: each runs along one edge, then jumps to another
        for (int k = 0; k < 3; k++)
        {
            double t = _clock * 1.5 + k * 0.37;
            int e = (int)((long)Math.Floor(t) * 7 + k * 11) % IcoE.Length;
            var (a, b) = IcoE[e];
            if ((near[a] && near[b]) != front) continue;
            double f = t - Math.Floor(t);
            var sp = pts[a] + (pts[b] - pts[a]) * f;
            DrawGlow(dc, Ui.Blend(c, Colors.White, 0.5), 0.95 * Math.Sin(f * Math.PI) * fa, sp, 7, 7);
        }
    }

    /// <summary>A thin streak of light across the router, like a lens flare.</summary>
    private void DrawFlare(DrawingContext dc, Node r)
    {
        double a = (_light ? 0.14 : 0.3) * r.Fog * Math.Clamp(r.Appear, 0, 1) * (1 + 0.15 * Math.Sin(_clock * 1.7));
        DrawGlow(dc, Ui.Blend(RouterC, Colors.White, 0.5), a, r.P, r.Size * 7.5, r.Size * 0.2);
        DrawGlow(dc, Colors.White, a * 0.9, r.P, r.Size * 2.8, r.Size * 0.07);
    }

    /// <summary>
    /// A ring tilted around a centre, turning, with a bead running round it. Only the half in front of
    /// (<paramref name="front"/>) or behind the centre is drawn, so it can wrap round an orb.
    /// </summary>
    private void DrawTiltRing(DrawingContext dc, (double X, double Y, double Z) cen, double refZ, double rad, double tilt, double spin, Color c, double fog, bool front, double beadSpeed)
    {
        if (rad < 0.05) return;
        (double X, double Y, double Z) At(double a)
        {
            double x = Math.Cos(a) * rad, z = Math.Sin(a) * rad;
            double y1 = -z * Math.Sin(tilt), z1 = z * Math.Cos(tilt);
            return (cen.X + x * Math.Cos(spin) - z1 * Math.Sin(spin), cen.Y + y1, cen.Z + x * Math.Sin(spin) + z1 * Math.Cos(spin));
        }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            bool open = false;
            for (int j = 0; j <= 72; j++)
            {
                var w = At(j / 72.0 * Math.PI * 2);
                var v = View(w.X, w.Y, w.Z);
                if ((v.Z < refZ) == front)
                {
                    var p = Project(v, out _);
                    if (!open) { ctx.BeginFigure(p, false, false); open = true; } else ctx.LineTo(p, true, true);
                }
                else open = false;
            }
        }
        g.Freeze();
        dc.DrawGeometry(null, PenOf(c, (front ? 0.75 : 0.3) * fog, front ? 1.4 : 1), g);
        var bw = At(_clock * beadSpeed);
        var bv = View(bw.X, bw.Y, bw.Z);
        if ((bv.Z < refZ) == front)
        {
            var bp = Project(bv, out _);
            DrawGlow(dc, c, 0.9 * fog, bp, 6, 6);
            dc.DrawEllipse(Solid(Colors.White, 0.95 * fog), null, bp, 1.5, 1.5);
        }
    }

    /// <summary>Dust drifting in the light: far ones behind the devices, near ones (large and soft, out of focus) in front.</summary>
    private void DrawMotes(DrawingContext dc, bool near)
    {
        var mc = _light ? Ui.SkyC : Color.FromRgb(0xA5, 0xF3, 0xFC);
        foreach (var mo in _motes)
        {
            var v = View(Math.Cos(mo.A) * mo.R, mo.Y, Math.Sin(mo.A) * mo.R);
            if ((v.Z < _dist - 1.5) != near || v.Z < 0.8) continue;
            var p = Project(v, out double s);
            double a = (0.2 + 0.16 * Math.Sin(_clock * 1.3 + mo.Tw)) * Math.Clamp(1.25 - (v.Z - _dist) * 0.09, 0.2, 1) * (_light ? 0.7 : 1) * (near ? 0.6 : 1);
            double r = Math.Clamp(s * 0.028 * mo.Size, 0.8, 10);
            DrawGlow(dc, mc, a, p, r * 2.2, r * 2.2);
        }
    }

    private static Color TypeColor(string type) => Pages.LanPage.TypeColor(type);

    private Color Tint(Node n)
    {
        var c = TypeColor(n.Dev.Type);
        return n.Dev.Online ? c : Ui.Blend(c, Color.FromRgb(0x70, 0x7A, 0x88), 0.5);
    }

    /// <summary>
    /// One device as a glass orb: halo, the body with its icon, the light caught at its bottom, the router's light on
    /// the side that faces it, the glass edge and a sharp glint. Offline ones are faint ghosts with a dashed edge.
    /// </summary>
    private void DrawOrb(DrawingContext dc, Node n, Point? routerAt)
    {
        var d = n.Dev;
        bool on = d.Online;
        var c = Tint(n);
        var p = n.P;
        double size = n.Size, fog = n.Fog;
        n.Screen = p;
        n.Radius = size;
        if (size < 0.6) return;
        bool selected = _selected == d.Mac;
        var c3 = (n.X, n.Y + n.Bob, n.Z);

        // halo, breathing slowly, brighter while the heartbeat passes
        if (on)
        {
            double pulse = 1 + 0.1 * Math.Sin(n.Phase * 2.2) + 0.22 * n.Beat;
            DrawGlow(dc, c, (_light ? 0.32 : 0.5) * fog * (1 + 0.5 * n.Hot + 0.7 * n.Beat), p, size * 2.7 * pulse, size * 2.7 * pulse);
        }
        else DrawGlow(dc, c, 0.1 * fog, p, size * 1.6, size * 1.6);
        // just answered a scan: a burst of light and a ring running out
        if (n.Flash > 0)
        {
            double f = 1 - n.Flash, rr = size * (1.2 + 3.4 * (1 - Math.Pow(1 - f, 3)));
            DrawGlow(dc, Ui.Blend(c, Colors.White, 0.5), 0.8 * n.Flash, p, size * 2.2, size * 2.2);
            dc.DrawEllipse(null, PenOf(Ui.Blend(c, Colors.White, 0.3), 0.9 * n.Flash, 0.8 + 2 * n.Flash), p, rr, rr);
        }
        // the selected one has a ring of its own around it
        if (selected) DrawTiltRing(dc, c3, n.V.Z, 0.62, 1.2, _clock * 0.7, Ui.Blend(c, Colors.White, 0.3), fog, false, 1.9);

        if (on)
        {
            dc.DrawEllipse(Body(c, fog), null, p, size, size);
            var icon = Text(d.Glyph, Math.Max(7, size * 0.92), Colors.White, fog * 0.95, IconFont);
            dc.DrawText(icon, new Point(p.X - icon.Width / 2, p.Y - icon.Height / 2));
            // light gathered at the bottom of the glass
            DrawGlow(dc, Ui.Blend(c, Colors.White, 0.55), (_light ? 0.3 : 0.45) * fog, new Point(p.X + size * 0.08, p.Y + size * 0.52), size * 0.55, size * 0.27);
            // the router's light on the side facing it
            if (routerAt is Point rp)
            {
                var dir = rp - p;
                if (dir.Length > 1)
                {
                    int bucket = ((int)Math.Round(Math.Atan2(dir.Y, dir.X) / (Math.PI * 2) * 24) % 24 + 24) % 24;
                    dc.DrawEllipse(null, Stroke(RouterLight(bucket, fog * (_light ? 0.55 : 0.8) * (1 + 0.25 * n.Beat)), size * 0.17), p, size * 0.9, size * 0.9);
                }
            }
            dc.DrawEllipse(Rim(c, fog), null, p, size, size);
            DrawGlow(dc, Colors.White, 0.7 * fog, new Point(p.X - size * 0.3, p.Y - size * 0.38), size * 0.4, size * 0.26);
            if (size > 7) dc.DrawEllipse(Solid(Colors.White, 0.92 * fog), null, new Point(p.X - size * 0.34, p.Y - size * 0.42), size * 0.075, size * 0.075);
        }
        else
        {
            // a ghost: faint glass, the icon, and a dashed edge that slowly turns
            dc.DrawEllipse(Body(c, fog * 0.35), null, p, size, size);
            var icon = Text(d.Glyph, Math.Max(7, size * 0.92), Colors.White, fog * 0.5, IconFont);
            dc.DrawText(icon, new Point(p.X - icon.Width / 2, p.Y - icon.Height / 2));
            dc.DrawEllipse(null, GhostPen(Ui.Blend(c, Colors.White, 0.25), 0.6 * fog), p, size, size);
        }
        if (n.Hot > 0.02) dc.DrawEllipse(null, PenOf(Colors.White, 0.85 * n.Hot, 1.5), p, size + 1.5, size + 1.5);
        if (selected)
        {
            var sel = new Pen(Solid(c, 0.9), 2) { DashStyle = new DashStyle(new[] { 3.0, 3.0 }, _clock * 6) };
            sel.Freeze();
            dc.DrawEllipse(null, sel, p, size + 7, size + 7);
            DrawTiltRing(dc, c3, n.V.Z, 0.62, 1.2, _clock * 0.7, Ui.Blend(c, Colors.White, 0.3), fog, true, 1.9);
        }
        // found recently: a small tag
        if (n.IsNew && size > 6)
        {
            var t = Text("NEW", 8.5, Color.FromRgb(0x1A, 0x12, 0x02), 1, Bold | Center);
            var box = new Rect(p.X + size * 0.45, p.Y - size - t.Height * 0.3, t.Width + 10, t.Height + 1);
            dc.DrawRoundedRectangle(Solid(Ui.WarnC, (on ? 0.95 : 0.55) * fog), null, box, box.Height / 2, box.Height / 2);
            dc.DrawText(t, new Point(box.X + box.Width / 2, box.Y + 0.5));
        }
    }

    private readonly Dictionary<(uint, int, int), Pen> _ghostPens = new();

    /// <summary>The dashed edge of an offline device, turning slowly (16 steps a turn of the dash, kept).</summary>
    private Pen GhostPen(Color c, double a)
    {
        int step = (int)(_clock * 2.5 / 4.6 * 16) % 16;
        var key = (Key(c), Q(a), step);
        if (_ghostPens.TryGetValue(key, out var pen)) return pen;
        pen = new Pen(Solid(c, a), 1.1) { DashStyle = new DashStyle(new[] { 2.0, 2.6 }, step / 16.0 * 4.6) };
        pen.Freeze();
        _ghostPens[key] = pen;
        return pen;
    }

    // ------------------------------------------------------------ labels

    private readonly List<Rect> _taken = new();
    private readonly List<(Node N, Rect R)> _orbRects = new();
    private readonly Vector[] _cand = new Vector[4];
    private readonly List<Rect> _tags = new();

    /// <summary>
    /// Puts each name on a free side of its orb (below, above, right or left), nearest devices and the one pointed at
    /// first. A label stays on its side while that side is free, so labels do not jump about while the view turns;
    /// when it moves it glides. A label with no free side is drawn faint and without its second line.
    /// </summary>
    private void LayoutLabels(List<Node> order)
    {
        _taken.Clear();
        _taken.AddRange(_tags);
        _orbRects.Clear();
        foreach (var n in order)
            if (n.Size >= 0.6) _orbRects.Add((n, new Rect(n.P.X - n.Size, n.P.Y - n.Size, n.Size * 2, n.Size * 2)));
        double k = 1 - Math.Exp(-_dt * 12);
        var cand = _cand;
        foreach (var n in order.OrderByDescending(n => n.Hot > 0.5).ThenBy(n => n.V.Z))
        {
            var d = n.Dev;
            n.LabelOn = n.Size >= 0.6 && n.Appear > 0.3;
            if (!n.LabelOn) continue;
            bool on = d.Online, hot = n.Hot > 0.5;
            n.LabelSize = Math.Clamp(n.S * 0.13, 10, 15) * (1 + 0.1 * n.Hot);
            n.Style = Center | (hot || d.IsGateway || d.IsSelf ? Bold : 0);
            n.Name = Shorten(d.DisplayName, hot ? 40 : 18);
            string sub = on ? (d.PingMs is double ms ? $"{d.Ip}  ・  {ms:0} ms" : d.Ip) : $"{d.Ip}  ・  {Loc.T("オフライン")}";
            if (hot) sub = $"{Loc.T(d.Type)}  ・  " + sub;
            n.Sub = hot || n.Fog > 0.6 ? sub : "";
            n.Plate = hot;

            double best = 0, clash = 0;
            int pick = 0;
            void Choose()
            {
                var name = Text(n.Name, n.LabelSize, Ink, 1, n.Style);
                double w = name.Width, h = name.Height;
                if (n.Sub.Length > 0) { var st = Text(n.Sub, n.LabelSize * 0.8, Ink, 1, Center); w = Math.Max(w, st.Width); h += st.Height; }
                if (n.Plate) { w += 18; h += 8; }
                n.LabelW = w; n.LabelH = h;
                double s0 = n.Size;
                cand[0] = new Vector(-w / 2, s0 + 5);
                cand[1] = new Vector(-w / 2, -s0 - 5 - h);
                cand[2] = new Vector(s0 + 9, -h / 2);
                cand[3] = new Vector(-s0 - 9 - w, -h / 2);
                best = double.MaxValue;
                for (int i = 0; i < 4; i++)
                {
                    var r = new Rect(n.P + cand[i], new Size(w, h));
                    double hit = 0;
                    foreach (var t in _taken) hit += Overlap(r, t);
                    foreach (var (o, or) in _orbRects) if (o != n) hit += Overlap(r, or) * 1.5;
                    double score = hit + i * 0.6 - (i == n.Slot ? 0.9 : 0); // below first; stay put unless crowded
                    if (score < best) { best = score; pick = i; clash = hit; }
                }
            }
            Choose();
            if (clash > 0.8 && !hot && n.Sub.Length > 0) { n.Sub = ""; Choose(); } // crowded: just the name
            n.Slot = pick;
            if (!n.LabelSet) { n.LabelAt = cand[pick]; n.LabelSet = true; n.LabelA = 1; }
            else n.LabelAt += (cand[pick] - n.LabelAt) * k;
            double want = hot || clash <= 0.8 ? 1 : 0.35;
            n.LabelA += (want - n.LabelA) * k;
            _taken.Add(new Rect(n.P + cand[pick], new Size(n.LabelW, n.LabelH)));
        }
    }

    private void DrawLabel(DrawingContext dc, Node n)
    {
        if (!n.LabelOn) return;
        var d = n.Dev;
        bool on = d.Online;
        var c = Tint(n);
        double fog = n.Fog * n.LabelA * Math.Clamp((n.Appear - 0.3) * 2, 0, 1);
        if (fog < 0.03) return;
        var tl = n.P + n.LabelAt;
        double cx = tl.X + n.LabelW / 2, y = tl.Y;
        if (n.Plate)
        {
            var plate = new Rect(tl.X, tl.Y, n.LabelW, n.LabelH);
            dc.DrawRoundedRectangle(Solid(PanelC, (_light ? 0.92 : 0.84) * n.LabelA), PenOf(c, 0.65 * n.LabelA, 1), plate, 8, 8);
            y += 4;
        }
        var name = Text(n.Name, n.LabelSize, Ink, fog * (on ? 1 : 0.65), n.Style);
        if (!n.Plate) dc.DrawText(Text(n.Name, n.LabelSize, _light ? Colors.White : Colors.Black, fog * (_light ? 0.9 : 0.75), n.Style), new Point(cx + 0.8, y + 1.2)); // shadow, for reading over light
        dc.DrawText(name, new Point(cx, y));
        if (n.Sub.Length > 0)
        {
            var sub = Text(n.Sub, n.LabelSize * 0.8, Ui.Blend(c, _light ? Colors.Black : Colors.White, 0.2), Math.Min(1, 0.8 * fog * (on ? 1 : 0.6) + (n.Plate ? 0.2 : 0)), Center);
            dc.DrawText(sub, new Point(cx, y + name.Height));
        }
    }

    // ------------------------------------------------------------ the panels in the corners

    private Pen? _gaugePen;

    /// <summary>
    /// Top left, on a glass panel: a ring that fills with the share of devices online (or the scan's progress)
    /// around the number online, and what it means. Bottom left: the kinds of devices with their colors.
    /// </summary>
    private void DrawHud(DrawingContext dc, double w, double h)
    {
        int online = _nodes.Values.Count(n => n.Dev.Online), total = _nodes.Count;
        var fill = Solid(PanelC, _light ? 0.74 : 0.6);
        var edge = PenOf(_light ? Color.FromRgb(0x1A, 0x22, 0x30) : Colors.White, _light ? 0.1 : 0.1, 1);

        string head = Scanning ? $"{Loc.T("調べています…")}  {Progress * 100:0}%" : Loc.T("オンライン");
        var t1 = Text(head, 14, Scanning ? Accent : Ink, 0.95, Bold);
        var t2 = Text(Loc.English ? $"{online} of {total} known devices" : $"記録 {total} 台のうち {online} 台", 11.5, Faint, 0.9);
        var t3 = Subnet.Length > 0 ? Text(Subnet, 11, Faint, 0.7) : null;
        const double ring = 24, x = 16, y = 14;
        double tw = Math.Max(t1.Width, Math.Max(t2.Width, t3?.Width ?? 0));
        double th = t1.Height + t2.Height + (t3?.Height ?? 0) + 2;
        var box = new Rect(x, y, 14 + ring * 2 + 14 + tw + 18, Math.Max(ring * 2 + 22, th + 22));
        dc.DrawRoundedRectangle(fill, edge, box, 16, 16);
        var cpt = new Point(x + 14 + ring, y + box.Height / 2);
        dc.DrawEllipse(null, PenOf(Faint, 0.18, 4), cpt, ring, ring);
        double frac = Scanning ? Math.Clamp(Progress, 0, 1) : total == 0 ? 0 : online / (double)total;
        _gaugePen ??= Stroke(new LinearGradientBrush(Accent, Ui.VioletC, 0), 4);
        if (frac >= 0.999) dc.DrawEllipse(null, _gaugePen, cpt, ring, ring);
        else if (frac > 0.005)
        {
            double a0 = -Math.PI / 2, a1 = a0 + Math.PI * 2 * frac;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(cpt.X + Math.Cos(a0) * ring, cpt.Y + Math.Sin(a0) * ring), false, false);
                c.ArcTo(new Point(cpt.X + Math.Cos(a1) * ring, cpt.Y + Math.Sin(a1) * ring), new Size(ring, ring), 0, frac > 0.5, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, _gaugePen, g);
            if (Scanning) DrawGlow(dc, Accent, 0.9, new Point(cpt.X + Math.Cos(a1) * ring, cpt.Y + Math.Sin(a1) * ring), 9, 9);
        }
        var num = Text(online.ToString(), online > 99 ? 15 : 20, Ink, 0.97, Bold | Center);
        dc.DrawText(num, new Point(cpt.X, cpt.Y - num.Height / 2));
        double tx = x + 14 + ring * 2 + 14, ty = y + (box.Height - th) / 2;
        dc.DrawText(t1, new Point(tx, ty));
        dc.DrawText(t2, new Point(tx, ty + t1.Height + 2));
        if (t3 != null) dc.DrawText(t3, new Point(tx, ty + t1.Height + t2.Height + 2));

        // kinds of devices, bottom left
        var rows = new List<(Color C, string Name, int On, int All)>();
        foreach (var kind in new[] { "ルーター", "このPC" })
        {
            var ns = _nodes.Values.Where(n => n.Dev.Type == kind && (kind == "このPC" ? n.Dev.IsSelf : n.Dev.IsGateway)).ToList();
            if (ns.Count > 0) rows.Add((TypeColor(kind), Loc.T(kind), ns.Count(n => n.Dev.Online), ns.Count));
        }
        foreach (var s in _sectors) rows.Add((s.Color, Loc.T(s.Name), s.Online, s.Total));
        if (rows.Count == 0) return;
        var names = rows.Select(r => Text(r.Name, 11.5, Faint, 0.95)).ToList();
        var counts = rows.Select(r => Text($"{r.On}/{r.All}", 11.5, Ink, 0.95, Bold)).ToList();
        double rowH = 20, nameW = names.Max(t => t.Width), countW = counts.Max(t => t.Width);
        var lbox = new Rect(x, h - 16 - (rows.Count * rowH + 16), 12 + 16 + nameW + 16 + countW + 12, rows.Count * rowH + 16);
        if (lbox.Top < box.Bottom + 10) return; // too small a view for both
        dc.DrawRoundedRectangle(fill, edge, lbox, 14, 14);
        for (int i = 0; i < rows.Count; i++)
        {
            double ry = lbox.Y + 8 + i * rowH;
            var dot = new Point(lbox.X + 12 + 5, ry + rowH / 2);
            DrawGlow(dc, rows[i].C, 0.6, dot, 9, 9);
            dc.DrawEllipse(Solid(Ui.Blend(rows[i].C, Colors.White, 0.25), 1), null, dot, 3.6, 3.6);
            dc.DrawText(names[i], new Point(lbox.X + 12 + 16, ry + (rowH - names[i].Height) / 2));
            dc.DrawText(counts[i], new Point(lbox.Right - 12 - counts[i].Width, ry + (rowH - counts[i].Height) / 2));
        }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
