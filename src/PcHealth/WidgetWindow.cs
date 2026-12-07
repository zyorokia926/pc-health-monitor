using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth;

/// <summary>
/// Desktop widget: a translucent panel that sits on the desktop (behind windows, and stays
/// visible on "show desktop") or always on top. Drag to move; right-click for options.
/// Several can be open at once; each shows the rows chosen in its <see cref="WidgetConfig"/>.
/// </summary>
public sealed class WidgetWindow : Window
{
    public WidgetConfig Config { get; }
    private readonly bool _compact, _desktopLayer;
    private readonly HashSet<string> _items;
    private readonly RingGauge _scoreRing = new() { Width = 44, Height = 44, RingThickness = 5 };
    private readonly TextBlock _score = B.T("—", "Big", 14), _label = B.T("計測中", "Body", 13, bold: true), _clock = B.T("", "Label", 11);
    private readonly TextBlock? _bigClock, _bigDate;
    private readonly List<(string Key, RingGauge Ring, TextBlock Value, TextBlock Sub)> _rings = new();
    private readonly List<(string Key, BarMeter Bar, TextBlock Value)> _bars = new();
    private readonly List<(string Key, TextBlock Value)> _rows = new();
    private readonly LineChart _net = new() { Height = 34, Max = 0, Color = Ui.SkyC, Color2 = Ui.PinkC, ShowGrid = false, Thickness = 1.3, FillOpacity = 0.35 };
    private readonly TextBlock _netText = B.T("", "Label", 11.5), _temps = B.T("", "Label", 11.5), _top = B.T("", "Label", 11.5), _alert = B.T("", "Body", 11.5);
    private readonly Border _alertBox;
    private readonly StackPanel _buttons;
    private DateTime _lastSave;

    private static readonly string[] Gauges = { "cpu", "mem", "gpu", "disk" };

    public WidgetWindow(WidgetConfig cfg)
    {
        Config = cfg;
        InitInk();
        _compact = cfg.Size == "compact";
        _desktopLayer = cfg.Layer != "top";
        _items = cfg.Items.ToHashSet();
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Topmost = !_desktopLayer;
        Title = "PC健康モニター ウィジェット";
        FontFamily = B.Res<FontFamily>("UiFont");
        Foreground = B.Br("Ink");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Opacity = Math.Clamp(cfg.Opacity, 0.3, 1);

        var wa = SystemParameters.WorkArea;
        double width = _compact ? 232 : 304;
        int index = App.Settings.Widgets.IndexOf(cfg);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = cfg.Left is double l && l > SystemParameters.VirtualScreenLeft - 50 && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 60 ? l : wa.Right - width - 24 - Math.Max(0, index) * (width + 8);
        Top = cfg.Top is double t && t > SystemParameters.VirtualScreenTop - 20 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60 ? t : wa.Top + 24;

        var openBtn = SmallButton("\uE8A7", "PC健康モニターを開く", () => App.Current.ShowMain());
        var hideBtn = SmallButton("\uE711", "このウィジェットを隠す", () => App.Current.HideWidget(Config));
        _buttons = B.H(openBtn, hideBtn);
        _buttons.Opacity = 0.55; // always findable, brighter on hover
        _buttons.VerticalAlignment = VerticalAlignment.Top;

        var body = new StackPanel();
        // header: the health score, or a big clock, or just a title
        if (_items.Contains("score"))
        {
            _score.HorizontalAlignment = HorizontalAlignment.Center;
            _score.VerticalAlignment = VerticalAlignment.Center;
            var ringBox = new Grid { Width = 44, Height = 44 };
            ringBox.Children.Add(_scoreRing);
            ringBox.Children.Add(_score);
            var text = B.V(B.T("PC の健康", "Label", 11), _label);
            if (_items.Contains("clock")) text.Children.Add(_clock);
            text.Margin = new Thickness(10, 0, 0, 0);
            text.VerticalAlignment = VerticalAlignment.Center;
            body.Children.Add(B.Cols("Auto,*,Auto", ringBox, text, _buttons));
        }
        else if (_items.Contains("clock"))
        {
            _bigClock = B.T("", "Big", _compact ? 30 : 38);
            _bigDate = B.T("", "Label", 12);
            body.Children.Add(B.Cols("*,Auto", B.V(_bigClock, _bigDate), _buttons));
        }
        else body.Children.Add(B.Cols("*,Auto", B.T("PC健康モニター", "Label", 11).With(x => x.VerticalAlignment = VerticalAlignment.Center), _buttons));

        var gauges = Gauges.Where(_items.Contains).ToList();
        if (_compact)
        {
            foreach (var key in gauges)
            {
                var (name, c1, c2) = Metric(key);
                var bar = new BarMeter { Height = 5, StartColor = c1, EndColor = c2, Margin = new Thickness(0, 4, 0, 0) };
                var value = B.T("—", "Body", 12, bold: true).With(x => x.HorizontalAlignment = HorizontalAlignment.Right);
                _bars.Add((key, bar, value));
                body.Children.Add(B.V(B.Cols("*,Auto", B.T(name, "Label", 11.5), value), bar).Margin(0, 9, 0, 0));
            }
            if (_items.Contains("net")) body.Children.Add(_netText.Margin(0, 10, 0, 0));
        }
        else
        {
            if (gauges.Count > 0)
            {
                var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = Math.Max(gauges.Count, 3), Margin = new Thickness(0, 14, 0, 0) };
                foreach (var key in gauges)
                {
                    var (name, c1, c2) = Metric(key);
                    var ring = new RingGauge { Width = 58, Height = 58, RingThickness = 6, StartColor = c1, EndColor = c2 };
                    var value = B.T("—", "Body", 13, bold: true).With(x => { x.HorizontalAlignment = HorizontalAlignment.Center; x.VerticalAlignment = VerticalAlignment.Center; });
                    var box = new Grid { Width = 58, Height = 58 };
                    box.Children.Add(ring);
                    box.Children.Add(value);
                    var sub = B.T("", "Label", 10).With(x => x.HorizontalAlignment = HorizontalAlignment.Center);
                    _rings.Add((key, ring, value, sub));
                    grid.Children.Add(B.V(box, B.T(name, "Label", 11).With(x => x.HorizontalAlignment = HorizontalAlignment.Center).Margin(0, 2, 0, 0), sub));
                }
                body.Children.Add(grid);
            }
            if (_items.Contains("net"))
            {
                var netBox = new Border { Child = _net, CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = Ui.ChartWellB, Margin = new Thickness(0, 4, 0, 0) };
                var netStats = B.T("", "Caption", 10).With(x => x.Margin = new Thickness(0, 3, 0, 0));
                _net.DataChanged += c => netStats.Text = c.Stats() is { } st ? $"↓ {Loc.T("平均")} {Fmt.Bits(st.Avg)}  {Loc.T("最大")} {Fmt.Bits(st.Max)}  {Loc.T("最小")} {Fmt.Bits(st.Min)}" : "";
                body.Children.Add(B.V(B.Cols("Auto,*", B.T("ネット", "Label", 11).Margin(0, 0, 8, 0), _netText.With(x => x.HorizontalAlignment = HorizontalAlignment.Right)), netBox, netStats).Margin(0, 12, 0, 0));
            }
        }
        // one-line rows
        foreach (var (key, name) in new[] { ("power", "消費電力"), ("cost", "今日の電気代"), ("fps", "フレームレート") })
        {
            if (!_items.Contains(key)) continue;
            var value = B.T("—", "Body", 12.5, bold: true).With(x => x.HorizontalAlignment = HorizontalAlignment.Right);
            _rows.Add((key, value));
            body.Children.Add(B.Cols("*,Auto", B.T(name, "Label", 11.5), value).Margin(0, 8, 0, 0));
        }
        if (_items.Contains("temp")) body.Children.Add(_temps.Margin(0, 10, 0, 0));
        if (!_compact && _items.Contains("cpu")) body.Children.Add(_top.Margin(0, 3, 0, 0));

        _alertBox = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 10, 0, 0), Child = _alert, Visibility = Visibility.Collapsed, Cursor = Cursors.Hand };
        _alertBox.MouseLeftButtonUp += (_, e) => { App.Current.ShowMain(); e.Handled = true; };
        _alert.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(_alertBox);

        var panel = new Border
        {
            Width = width,
            Padding = new Thickness(16, 14, 16, 14),
            // thick glass (it floats over any desktop, so it is less clear than the cards in the main window)
            // with the same specular rim: bright at the top-left, fading along the sides, a soft bounce at the bottom-right
            CornerRadius = new CornerRadius(22),
            Background = Ui.Light
                ? new LinearGradientBrush(Color.FromArgb(235, 0xFF, 0xFF, 0xFF), Color.FromArgb(224, 0xF1, 0xF4, 0xFA), 60)
                : new LinearGradientBrush(Color.FromArgb(222, 0x1E, 0x24, 0x36), Color.FromArgb(214, 0x0C, 0x10, 0x1B), 60),
            BorderBrush = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(Ui.Light ? (byte)255 : (byte)120, 255, 255, 255), 0),
                new(Color.FromArgb(Ui.Light ? (byte)160 : (byte)26, 255, 255, 255), 0.35),
                new(Color.FromArgb(Ui.Light ? (byte)140 : (byte)14, 255, 255, 255), 0.7),
                new(Color.FromArgb(Ui.Light ? (byte)255 : (byte)70, 255, 255, 255), 1),
            }, new Point(0, 0), new Point(1, 1)),
            BorderThickness = new Thickness(1),
            Child = body,
            Margin = new Thickness(14),
            // a blurred shadow re-renders the whole widget off-screen on every update, so low-GPU mode leaves it out
            Effect = Glide.Off ? null : new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = Ui.Light ? 0.2 : 0.45, Color = Colors.Black },
        };
        Content = panel;
        ApplyLook(panel, body);
        if (_ink != null) Foreground = _ink;

        panel.MouseEnter += (_, _) => _buttons.Opacity = 1;
        panel.MouseLeave += (_, _) => _buttons.Opacity = 0.55;
        MouseLeftButtonDown += (_, e) =>
        {
            if (!Config.Locked && e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch (InvalidOperationException) { } }
        };
        MouseDoubleClick += (_, _) => App.Current.ShowMain();
        LocationChanged += (_, _) => SavePosition();
        ContextMenu = BuildMenu();

        SourceInitialized += OnSourceInitialized;
        App.Hub.Tick += OnTick;
        // low-GPU mode: gauges follow the normal once-a-second update instead of five redraws a second
        IsVisibleChanged += (_, _) => { App.Hub.FastTick -= OnFast; if (IsVisible && !Glide.Off) App.Hub.FastTick += OnFast; };
        Closed += (_, _) => { App.Hub.Tick -= OnTick; App.Hub.FastTick -= OnFast; SavePosition(true); };
        Loaded += (_, _) => { OnTick(); Loc.Apply(this); Recolor(this); };
        if (_ink != null) App.Hub.Tick += RecolorTick;
        Closed += (_, _) => App.Hub.Tick -= RecolorTick;
        ContextMenu.Opened += (_, _) => Loc.Apply(ContextMenu);
    }

    private (string Name, Color C1, Color C2) Metric(string key)
    {
        string name = key switch { "cpu" => "CPU", "mem" => "メモリ", "gpu" => "GPU", _ => "ディスク" };
        // one accent for every ring, or each row's own colors
        (Color, Color)? accent = Config.Accent switch
        {
            "cyan" => (Ui.CyanC, Ui.SkyC),
            "violet" => (Ui.VioletC, Ui.PinkC),
            "pink" => (Ui.PinkC, Ui.OrangeC),
            "lime" => (Ui.LimeC, Ui.EmeraldC),
            "orange" => (Ui.OrangeC, Ui.YellowC),
            "mono" => (_ink is SolidColorBrush m ? m.Color : ((SolidColorBrush)B.Br("Ink")).Color, _ink is SolidColorBrush m2 ? m2.Color : ((SolidColorBrush)B.Br("Ink")).Color),
            _ => null,
        };
        if (accent is var (a, b)) return (name, a, b);
        return key switch
        {
            "cpu" => (name, Ui.CyanC, Ui.VioletC),
            "mem" => (name, Ui.VioletC, Ui.PinkC),
            "gpu" => (name, Ui.LimeC, Ui.EmeraldC),
            _ => (name, Ui.PinkC, Ui.OrangeC),
        };
    }

    // ---------------- the panel's look (glass, solid, clear, light, dark)
    private Brush? _ink, _dim;

    private void ApplyLook(Border panel, StackPanel body)
    {
        switch (Config.Look)
        {
            case "solid":
                panel.Background = new SolidColorBrush(Ui.Light ? Color.FromRgb(0xF4, 0xF6, 0xFA) : Color.FromRgb(0x14, 0x19, 0x27));
                panel.BorderBrush = B.Br("CardEdge");
                break;
            case "clear":
                // nothing behind the numbers; a soft halo keeps them readable on any wallpaper
                panel.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
                panel.BorderBrush = null;
                panel.Effect = null;
                if (!Glide.Off) body.Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.9, Color = Ui.Light ? Colors.White : Colors.Black };
                break;
            case "light":
                panel.Background = new LinearGradientBrush(Color.FromArgb(240, 0xFF, 0xFF, 0xFF), Color.FromArgb(232, 0xF1, 0xF4, 0xFA), 60);
                break;
            case "dark":
                panel.Background = new LinearGradientBrush(Color.FromArgb(238, 0x16, 0x1B, 0x29), Color.FromArgb(230, 0x0A, 0x0D, 0x16), 60);
                break;
        }
    }

    /// <summary>Text colors for a panel whose look is the opposite of the theme (decided before the rows are built).</summary>
    private void InitInk()
    {
        if (Config.Look == "light" && !Ui.Light) { _ink = new SolidColorBrush(Color.FromRgb(0x1A, 0x22, 0x30)); _dim = new SolidColorBrush(Color.FromRgb(0x5B, 0x67, 0x78)); }
        if (Config.Look == "dark" && Ui.Light) { _ink = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8)); _dim = new SolidColorBrush(Color.FromRgb(0x9A, 0xA6, 0xB8)); }
    }

    private void RecolorTick() => Recolor(this);

    /// <summary>A light panel in the dark theme (or the reverse) needs the opposite text colors.</summary>
    private void Recolor(DependencyObject root)
    {
        if (_ink == null) return;
        var ink = B.Br("Ink");
        var dim = B.Br("Dim");
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is TextBlock t)
            {
                if (ReferenceEquals(t.Foreground, ink)) t.Foreground = _ink;
                else if (ReferenceEquals(t.Foreground, dim)) t.Foreground = _dim;
            }
            Recolor(child);
        }
    }

    private static Button SmallButton(string glyph, string tip, Action click)
    {
        var b = new Button { Style = B.S("GhostBtn"), Content = B.Icon(glyph, 11), ToolTip = tip, Padding = new Thickness(6, 4, 6, 4), Focusable = false };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private ContextMenu BuildMenu()
    {
        var c = Config;
        var m = new ContextMenu();
        MenuItem Item(string text, Action a, bool check = false)
        {
            var mi = new MenuItem { Header = (check ? "✓ " : "") + Loc.T(text) };
            mi.Click += (_, _) => a();
            return mi;
        }
        void Rebuild() { App.Settings.Save(); App.Current.RebuildWidget(c); }
        m.Items.Add(Item("PC健康モニターを開く", () => App.Current.ShowMain()));
        m.Items.Add(new Separator());
        var items = new MenuItem { Header = "表示する項目" };
        foreach (var (key, name) in WidgetConfig.AllItems)
            items.Items.Add(Item(name, () =>
            {
                if (!c.Items.Remove(key)) c.Items = WidgetConfig.AllItems.Select(x => x.Key).Where(k => k == key || c.Items.Contains(k)).ToList();
                Rebuild();
            }, c.Items.Contains(key)));
        m.Items.Add(items);
        m.Items.Add(Item("デスクトップに置く", () => { c.Layer = "desktop"; Rebuild(); }, _desktopLayer));
        m.Items.Add(Item("常に手前に表示", () => { c.Layer = "top"; Rebuild(); }, !_desktopLayer));
        m.Items.Add(new Separator());
        m.Items.Add(Item("標準の大きさ", () => { c.Size = "full"; Rebuild(); }, !_compact));
        m.Items.Add(Item("コンパクト", () => { c.Size = "compact"; Rebuild(); }, _compact));
        m.Items.Add(Item("位置を固定", () => { c.Locked = !c.Locked; App.Settings.Save(); ContextMenu = BuildMenu(); ContextMenu.Opened += (_, _) => Loc.Apply(ContextMenu); }, c.Locked));
        m.Items.Add(new Separator());
        m.Items.Add(Item("ウィジェットを追加", () => App.Current.AddWidget()));
        m.Items.Add(Item("このウィジェットを隠す", () => App.Current.HideWidget(c)));
        if (App.Settings.Widgets.Count > 1) m.Items.Add(Item("このウィジェットを削除", () => App.Current.RemoveWidget(c)));
        return m;
    }

    private void SavePosition(bool force = false)
    {
        if (!force && DateTime.Now - _lastSave < TimeSpan.FromSeconds(1)) return;
        _lastSave = DateTime.Now;
        Config.Left = Left;
        Config.Top = Top;
        App.Settings.Save();
    }

    // ------------------------------------------------------------ window layering

    private IntPtr _hwnd;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        long ex = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        ex |= Native.WS_EX_TOOLWINDOW;
        ex &= ~Native.WS_EX_APPWINDOW;
        if (Config.ClickThrough) ex |= Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
        if (_desktopLayer)
        {
            // owned by the desktop window: stays visible when "show desktop" (Win+D) is used
            var progman = Native.FindWindow("Progman", null);
            if (progman != IntPtr.Zero) Native.SetWindowLongPtr(_hwnd, Native.GWLP_HWNDPARENT, progman);
            HwndSource.FromHwnd(_hwnd)?.AddHook(KeepAtBottom);
            Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
    }

    private IntPtr KeepAtBottom(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_WINDOWPOSCHANGING)
        {
            var pos = Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
            const uint SWP_NOZORDER = 0x4;
            if ((pos.flags & SWP_NOZORDER) == 0)
            {
                pos.hwndInsertAfter = Native.HWND_BOTTOM;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    // ------------------------------------------------------------ data

    /// <summary>Rings and bars with their numbers; also called five times a second from the fast sampler.</summary>
    private void UpdateGauges(Snapshot s)
    {
        foreach (var (key, ring, value, sub) in _rings)
        {
            var (frac, text, subText, warn) = Value(key, s);
            ring.Value = frac;
            Glide.Text(value, text);
            sub.Text = subText;
            value.Foreground = warn ? Ui.WarnB : Ui.InkB;
        }
        foreach (var (key, bar, value) in _bars)
        {
            var (frac, text, subText, warn) = Value(key, s);
            bar.Value = frac;
            Glide.Text(value, subText.Length > 0 && key == "gpu" ? $"{text}  {subText}" : text);
            value.Foreground = warn ? Ui.WarnB : Ui.InkB;
        }
    }

    private void OnFast(FastSample f)
    {
        if (App.Hub.Last is { } last && IsVisible) UpdateGauges(Hub.WithFast(last, f));
    }

    private void OnTick()
    {
        var hub = App.Hub;
        var s = hub.Last;
        var v = hub.Verdict;
        _scoreRing.Value = v.Score / 100.0;
        (_scoreRing.StartColor, _scoreRing.EndColor) = v.Level switch { Level.Bad => (Ui.OrangeC, Ui.BadC), Level.Warn => (Ui.YellowC, Ui.WarnC), _ => (Ui.OkC, Ui.CyanC) };
        Glide.Text(_score, v.Score.ToString());
        _label.Text = v.Label;
        _label.Foreground = Ui.LevelBrush(v.Level);
        var now = DateTime.Now;
        _clock.Text = now.ToString("M/d (ddd) HH:mm");
        if (_bigClock != null) { _bigClock.Text = now.ToString("HH:mm"); _bigDate!.Text = now.ToString("yyyy年M月d日 (dddd)"); }

        foreach (var (key, value) in _rows) value.Text = Loc.T(RowText(key));
        if (s == null) return;

        UpdateGauges(Hub.WithFast(s, hub.Fast));
        if (_items.Contains("net"))
        {
            if (!_compact)
            {
                _net.Capacity = 60;
                _net.Values = hub.History.NetDown.Take(60);
                _net.Values2 = hub.History.NetUp.Take(60);
            }
            _netText.Text = $"↓ {Fmt.Bits(s.NetDown)}   ↑ {Fmt.Bits(s.NetUp)}";
        }
        if (_items.Contains("temp"))
        {
            var parts = new List<string>();
            if (s.Gpu?.Temp is double gt) parts.Add($"GPU {gt:0}°C");
            if (s.Acpi is double a) parts.Add($"MB {a:0}°C");
            foreach (var d in s.Disks.Where(d => d.Temp != null)) parts.Add($"{d.Letters.Split(' ')[0]} {d.Temp:0}°C");
            _temps.Text = "🌡 " + (parts.Count > 0 ? string.Join("  ・  ", parts) : "温度センサーなし");
        }
        if (!_compact && _items.Contains("cpu"))
        {
            var top = s.Processes.Where(p => p.Pid > 4).OrderByDescending(p => p.Cpu).FirstOrDefault();
            _top.Text = top != null ? $"いちばん重い: {top.Description ?? top.Name}  {top.Cpu:0.0}%" : "";
        }

        var unread = hub.Alerts.Where(x => !x.IsRead).ToList();
        if (unread.Count > 0)
        {
            var worst = unread.OrderByDescending(x => x.Level).First();
            var c = Ui.LevelColor(worst.Level);
            _alertBox.Background = new SolidColorBrush(Color.FromArgb(40, c.R, c.G, c.B));
            _alertBox.BorderBrush = new SolidColorBrush(Color.FromArgb(110, c.R, c.G, c.B));
            _alertBox.BorderThickness = new Thickness(1);
            _alert.Text = unread.Count > 1 ? $"⚠ {worst.Title} ほか {unread.Count - 1} 件" : $"⚠ {worst.Title}";
            _alert.Foreground = new SolidColorBrush(c);
            _alertBox.Visibility = Visibility.Visible;
        }
        else _alertBox.Visibility = Visibility.Collapsed;
    }

    private static string RowText(string key)
    {
        var hub = App.Hub;
        switch (key)
        {
            case "power":
                return hub.Power.Current is { } p ? $"{p.Wall:0} W" : "計測中";
            case "cost":
                double yen = hub.Power.TodayWh / 1000 * App.Settings.PricePerKwh;
                return $"{yen:#,0.0} 円  ({hub.Power.TodayWh / 1000:0.00} kWh)";
            case "fps":
                if (!hub.Fps.Running) return App.Settings.FpsEnabled ? "許可が必要" : "オフ";
                return hub.Fps.Foreground() is { } f ? $"{f.Fps:0} fps" : "— (ゲームなし)";
            default:
                return "";
        }
    }

    private static (double Frac, string Text, string Sub, bool Warn) Value(string key, Snapshot s) => key switch
    {
        "cpu" => (s.Cpu / 100, $"{s.Cpu:0}%", Fmt.Mhz(s.CpuMhz), s.Cpu >= 90),
        "mem" => (s.MemPercent / 100, $"{s.MemPercent:0}%", $"{s.MemUsed / 1073741824.0:0.0} GB", s.MemPercent >= 88),
        "gpu" => ((s.Gpu?.Util ?? 0) / 100, $"{s.Gpu?.Util ?? 0:0}%", s.Gpu is { MemTotal: > 0 } g ? $"VRAM {g.MemUsed / 1073741824.0:0.0} GB" : "", (s.Gpu?.Util ?? 0) >= 95),
        _ => (s.DiskActive / 100, $"{s.DiskActive:0}%", Fmt.Rate(s.DiskRead + s.DiskWrite), s.DiskActive >= 95),
    };
}
