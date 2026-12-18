using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using PcHealth.Controls;
using PcHealth.Core;
using PcHealth.Pages;

namespace PcHealth;

public interface IPage
{
    string Title { get; }
    string Subtitle { get; }
    /// <summary>Every sample (about once a second) while the page is shown.</summary>
    void OnTick();
    /// <summary>When slow data (events, Defender, LAN scan) changes.</summary>
    void OnSlow();
}

public sealed class MainWindow : Window
{
    private readonly Border _host = new();
    private readonly TextBlock _title, _subtitle;
    private readonly Dictionary<string, IPage> _pages = new();
    private readonly List<(string Key, RadioButton Button)> _nav = new();
    private IPage? _current;
    private readonly RingGauge _miniRing;
    private readonly TextBlock _miniScore, _miniLabel, _bellCount;
    private readonly Border _bellBadge;
    private readonly Button _widgetBtn;

    private static readonly (string Key, string Glyph, string Name)[] Nav =
    {
        ("overview", "", "概要"),
        ("processes", "", "プロセス"),
        ("performance", "", "パフォーマンス"),
        ("power", "", "電力・電気代"),
        ("history", "", "記録"),
        ("hardware", "", "ハードウェア"),
        ("fans", "", "ファン"),
        ("cleanup", "", "掃除・容量"),
        ("tidy", "", "整理"),
        ("network","", "ネットワーク"),
        ("nettools", "", "回線・安全"),
        ("netwatch", "", "回線の見張り"),
        ("lan","", "つながっている機器"),
        ("startup", "", "スタートアップ"),
        ("health", "", "健康チェック"),
        ("checkup", "", "点検"),
        ("diag", "", "診断"),
        ("security", "", "セキュリティ"),
        ("automation", "", "自動化"),
        ("records", "", "レポート"),
        ("devices", "", "周辺機器・測定"),
        ("multipc", "", "ほかの PC"),
        ("sensors","", "センサー・詳細"),
        ("settings", "", "設定"),
    };

    /// <summary>Page keys in sidebar order (used by the screenshot test hook).</summary>
    public static IEnumerable<string> PageKeys => Nav.Select(n => n.Key);

    /// <param name="splash">Play the start-up logo (<see cref="SplashOverlay"/>) over the window before the usual screen shows.</param>
    public MainWindow(bool splash = false)
    {
        var s = App.Settings;
        Title = "PC健康モニター";
        Width = s.MainWidth;
        Height = s.MainHeight;
        MinWidth = 1000;
        MinHeight = 660;
        if (s.MainLeft is double l && s.MainTop is double t && IsOnScreen(l, t))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // the move to the secondary monitor is done in pixels once the window handle exists (OnSecondary)
        if (s.OpenOnSecondary && System.Windows.Forms.Screen.AllScreens.Length > 1) WindowStartupLocation = WindowStartupLocation.Manual;
        if (s.MainMaximized) WindowState = WindowState.Maximized;
        Background = B.Br("Bg");
        FontFamily = B.Res<FontFamily>("UiFont");
        Foreground = B.Br("Ink");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Icon = B.AppIcon(32);

        // ---------------- sidebar
        var logo = new Image { Width = 30, Height = 30, Margin = new Thickness(0, 0, 10, 0) };
        logo.Source = B.AppIcon(128);
        var brand = B.H(logo, B.V(B.T("PC健康モニター", "H2", 15), B.T("System Health Monitor", "Label", 10.5)));
        brand.Margin = new Thickness(20, 22, 12, 22);
        _brand = brand;
        _logo = logo;

        var navPanel = new StackPanel();
        foreach (var (key, glyph, name) in Nav)
        {
            var rb = new RadioButton
            {
                Style = B.S("NavButton"),
                GroupName = "nav",
                Content = B.H(B.Icon(glyph, 16).Margin(0, 0, 14, 0), new TextBlock { Text = Loc.T(name), VerticalAlignment = VerticalAlignment.Center }),
            };
            System.Windows.Automation.AutomationProperties.SetName(rb, name);
            rb.Checked += (_, _) => Navigate(key);
            _nav.Add((key, rb));
            navPanel.Children.Add(rb);
        }
        var tools = BuildSearch();
        ApplyViewMode();

        _miniRing = new RingGauge { Width = 46, Height = 46, RingThickness = 5 };
        _miniScore = B.T("—", "Big", 15).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; });
        var ringBox = new Grid { Width = 46, Height = 46 };
        ringBox.Children.Add(_miniRing);
        ringBox.Children.Add(_miniScore);
        _miniLabel = B.T("計測中", "Body", 13, bold: true);
        _miniCard = new Border
        {
            Margin = new Thickness(12, 0, 12, 10),
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(18),
            Background = B.Br("HeroBg"),
            BorderBrush = B.Br("CardEdge"),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = B.Cols("Auto,*", ringBox, B.V(B.T("総合スコア", "Label", 11), _miniLabel).With(v => { v.Margin = new Thickness(12, 0, 0, 0); v.VerticalAlignment = VerticalAlignment.Center; })),
        };
        _miniCard.MouseLeftButtonUp += (_, _) => Select("health");

        var powerCard = BuildPowerCard();

        _widgetBtn = B.Btn("ウィジェットを表示", () => App.Current.ShowWidget(!App.Current.WidgetVisible), "Btn", "");
        _widgetBtn.Margin = new Thickness(12, 0, 12, 14);
        App.Current.WidgetChanged += UpdateWidgetButton;
        UpdateWidgetButton();

        // the sidebar is a floating glass sheet over the backdrop
        var side = new Border
        {
            Background = B.Br("SideBg"),
            BorderBrush = B.Br("CardEdge"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(26),
            Margin = new Thickness(12, 12, 0, 12),
            Child = B.Rows("Auto,Auto,*,Auto,Auto,Auto", brand, tools, new ScrollViewer { Content = navPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, powerCard, _miniCard, _widgetBtn),
        };

        // ---------------- header
        _title = B.T("", "H1", 24);
        _subtitle = B.T("", "Label", 12.5).Margin(0, 2, 0, 0);
        _bellCount = new TextBlock { FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
        _bellBadge = new Border { Background = B.Br("Bad"), CornerRadius = new CornerRadius(8), MinWidth = 16, Height = 16, Padding = new Thickness(4, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -6, 0), Child = _bellCount, Visibility = Visibility.Collapsed };
        var bellGrid = new Grid();
        bellGrid.Children.Add(B.Icon("", 18));
        bellGrid.Children.Add(_bellBadge);
        var bell = new Button { Style = B.S("GhostBtn"), Content = bellGrid, ToolTip = "警告の記録", Padding = new Thickness(10, 8, 10, 8) };
        bell.Click += (_, _) => Select("health");
        _headScore = B.T("", "Body", 12.5, bold: true).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        _headPill = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 12, 6), Margin = new Thickness(0, 0, 8, 0),
            Background = B.Br("HeroBg"), BorderBrush = B.Br("CardEdge"), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed,
            Child = B.H(B.T("総合スコア", "Label", 11.5).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 8, 0); }), _headScore),
        };
        _headPill.MouseLeftButtonUp += (_, _) => Select("health");
        var header = B.Cols("*,Auto,Auto", B.V(_title, _subtitle), _headPill, bell.With(b => b.VerticalAlignment = VerticalAlignment.Center));
        header.Margin = new Thickness(28, 22, 24, 14);

        _host.Margin = new Thickness(28, 0, 16, 16);
        var content = B.Rows("Auto,*", header, _host);

        var root = new Grid();
        root.Children.Add(new GlassBackdrop());
        root.Children.Add(B.Cols("252,*", side, content));
        if (!s.WelcomeDone)
        {
            _welcome = new WelcomeOverlay();
            _welcome.Done += CloseWelcome;
            root.Children.Add(_welcome);
        }
        if (splash)
        {
            var sp = new SplashOverlay(_logo);
            root.Children.Add(sp);
            ContentRendered += (_, _) => sp.Play();
        }
        Content = root;

        SourceInitialized += (_, _) => { TitleBar(); OnSecondary(); };
        // on short windows the sidebar drops its extras, so more of the menu fits without scrolling
        SizeChanged += (_, _) => Compact(ActualHeight < 900);
        Loaded += (_, _) => Select("overview");
        App.Hub.Tick += OnTick;
        App.Hub.SlowUpdated += OnSlow;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            App.Hub.Tick -= OnTick;
            App.Hub.SlowUpdated -= OnSlow;
            App.Current.WidgetChanged -= UpdateWidgetButton;
            App.Hub.Power.Updated -= UpdatePower;
            foreach (var p in _pages.Values) (p as IDisposable)?.Dispose();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F5) _current?.OnSlow();
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key >= Key.D1 && e.Key <= Key.D9 && e.Key - Key.D1 < Nav.Length) Select(Nav[e.Key - Key.D1].Key);
        };
    }

    private WelcomeOverlay? _welcome;
    private readonly Border _miniCard, _headPill;
    private readonly TextBlock _headScore;
    private readonly FrameworkElement _brand, _logo;
    private bool? _compact;

    private void Compact(bool on)
    {
        if (_compact == on) return;
        _compact = on;
        var hide = on ? Visibility.Collapsed : Visibility.Visible;
        _miniCard.Visibility = hide;
        _headPill.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _powerChart.Visibility = hide;
        _powerStats.Visibility = hide;
        _brand.Margin = on ? new Thickness(20, 14, 12, 12) : new Thickness(20, 22, 12, 22);
    }

    public void CloseWelcome()
    {
        if (_welcome == null) return;
        ((Grid)Content).Children.Remove(_welcome);
        _welcome = null;
        App.Settings.WelcomeDone = true;
        App.Settings.Save();
    }

    private static bool IsOnScreen(double l, double t) =>
        l > SystemParameters.VirtualScreenLeft - 50 && t > SystemParameters.VirtualScreenTop - 20 &&
        l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

    // ---------------- live power (updated once a second by Hub.Power)
    private TextBlock _powerValue = null!, _powerParts = null!, _powerToday = null!, _powerStats = null!;
    private LineChart _powerChart = null!;

    private Border BuildPowerCard()
    {
        _powerValue = new TextBlock { Text = "— W", FontFamily = B.Res<FontFamily>("NumFont"), FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = B.Br("Ink") };
        _powerParts = B.T("計測中…", "Label", 10.5);
        _powerToday = B.T("", "Label", 10.5).With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Bottom; t.Margin = new Thickness(0, 0, 0, 4); });
        _powerChart = new LineChart { Height = 24, Color = Ui.YellowC, Color2 = Ui.LimeC, Max = 0, AutoFloor = 100, ShowGrid = false, Thickness = 1.3, Capacity = 60 };
        _powerStats = B.T("", "Caption", 10.5).With(t => t.Margin = new Thickness(0, 0, 0, 2));
        _powerChart.DataChanged += c => _powerStats.Text = c.Stats() is { } st ? $"{Loc.T("平均")} {st.Avg:0}  {Loc.T("最大")} {st.Max:0}  {Loc.T("最小")} {st.Min:0} W" : "";
        var title = B.H(B.Icon("", 12, new SolidColorBrush(Ui.YellowC)).Margin(0, 0, 6, 0), B.T("消費電力 (PC全体・推定)", "Label", 11));
        var card = new Border
        {
            Margin = new Thickness(12, 0, 12, 8),
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(18),
            Background = B.Br("CardFill"),
            BorderBrush = B.Br("CardEdge"),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = "1秒ごとに更新。CPU と GPU は実測 (Windows の電力メーター / NVIDIA)、マザーボード・メモリ・SSD・ファンと電源ユニットのロスは推定です。\n黄色の線: PC 全体 / 緑の線: GPU\n平均・最大・最小は直近 60 秒の PC 全体の値です。",
            Child = B.V(title, B.Cols("*,Auto", _powerValue, _powerToday), _powerChart.Margin(0, 2, 0, 4), _powerStats, _powerParts),
        };
        card.MouseLeftButtonUp += (_, _) => Select("power");
        App.Hub.Power.Updated += UpdatePower;
        return card;
    }

    private void UpdatePower()
    {
        var pm = App.Hub.Power;
        if (pm.Current is not { } p) return;
        Glide.Text(_powerValue, $"{p.Wall:0} W");
        _powerValue.Foreground = p.Wall > 450 ? Ui.BadB : p.Wall > 300 ? Ui.WarnB : B.Br("Ink");
        string cpu = p.Cpu is double c ? $"CPU {c:0}{(p.CpuMeasured ? "" : "?")}" : "CPU —";
        string gpu = p.Gpu is double g ? $"GPU {g:0}{(p.GpuMeasured ? "" : "?")}" : "GPU —";
        _powerParts.Text = $"{cpu} ・ {gpu} ・ 他 {p.Rest + (p.Wall - p.Dc):0} W";
        _powerToday.Text = pm.TodayWh >= 1000 ? $"今日 {pm.TodayWh / 1000:0.00} kWh" : $"今日 {pm.TodayWh:0} Wh";
        _powerChart.Values = pm.Wall.Take(60);
        _powerChart.Values2 = pm.Gpu.Take(60);
    }

    private void UpdateWidgetButton()
    {
        bool on = App.Current.WidgetVisible;
        _widgetBtn.Content = B.H(B.Icon("", 13).Margin(0, 0, 8, 0), new TextBlock { Text = on ? "ウィジェットを隠す" : "ウィジェットを表示", VerticalAlignment = VerticalAlignment.Center });
    }

    /// <summary>
    /// Opens the window on a monitor that is not the primary one (setting "サブモニターで開く"): kept where it was if
    /// that is already a secondary monitor, otherwise centered on the first secondary one. Done in pixels with the
    /// window handle, so monitors with different scaling land right (WPF resizes the window for the new DPI on the way).
    /// </summary>
    private void OnSecondary()
    {
        if (!App.Settings.OpenOnSecondary) return;
        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens.Length < 2) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (!GetWindowRect(hwnd, out var r)) return;
            var here = System.Windows.Forms.Screen.FromRectangle(System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
            if (!here.Primary && here.WorkingArea.Contains(r.Left + 40, r.Top + 20)) return;
            var wa = screens.Where(x => !x.Primary).OrderBy(x => x.Bounds.X).First().WorkingArea;
            const uint NoSize = 0x1, NoZOrder = 0x4, NoActivate = 0x10;
            // first step onto that monitor (the window may be resized for its DPI), then center what it became
            Native.SetWindowPos(hwnd, IntPtr.Zero, wa.Left + 20, wa.Top + 20, 0, 0, NoSize | NoZOrder | NoActivate);
            if (!GetWindowRect(hwnd, out r)) return;
            int w = Math.Min(r.Right - r.Left, wa.Width), h = Math.Min(r.Bottom - r.Top, wa.Height);
            Native.SetWindowPos(hwnd, IntPtr.Zero, wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h, NoZOrder | NoActivate);
        }
        catch (Exception ex) { ErrorLog.Write("secondary monitor", ex); }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect32 { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    /// <summary>The title bar takes the backdrop's base color, so the glass window reads as one piece.</summary>
    private void TitleBar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int on = Ui.Light ? 0 : 1;
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
        var bg = ((SolidColorBrush)B.Br("Bg")).Color;
        int caption = bg.R | bg.G << 8 | bg.B << 16; // COLORREF is 0x00BBGGRR
        Native.DwmSetWindowAttribute(hwnd, 35, ref caption, 4);
        int border = Ui.Light ? 0x00E3DCD3 : 0x00402D23;
        Native.DwmSetWindowAttribute(hwnd, 34, ref border, 4);
    }

    // ---------------- search (feature 54) and the simple view (feature 53)
    private TextBox _search = null!;
    private System.Windows.Controls.Primitives.Popup _searchPop = null!;
    private StackPanel _searchList = null!;
    private Button _modeBtn = null!;

    /// <summary>Pages left out of the simple view.</summary>
    private static readonly HashSet<string> Advanced = new() { "processes", "performance", "history", "hardware", "network", "nettools", "netwatch", "lan", "startup", "automation", "devices", "multipc", "sensors" };

    private UIElement BuildSearch()
    {
        _search = new TextBox { Style = B.S("Field"), FontSize = 13, ToolTip = Loc.T("機能をさがす (Ctrl+F)") };
        System.Windows.Automation.AutomationProperties.SetName(_search, "機能をさがす");
        var hint = B.T("機能をさがす (Ctrl+F)", "Label", 12.5).With(t => { t.IsHitTestVisible = false; t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(12, 0, 0, 0); });
        var box = new Grid();
        box.Children.Add(_search);
        box.Children.Add(hint);
        _searchList = new StackPanel();
        _searchPop = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = box,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = new Border
            {
                Background = B.Br("Bg"),
                BorderBrush = B.Br("CardEdge"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(6),
                MinWidth = 300,
                MaxWidth = 380,
                Child = _searchList,
            },
        };
        _search.TextChanged += (_, _) =>
        {
            hint.Visibility = _search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            ShowSearch();
        };
        _search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && AppSearch.Find(_search.Text).FirstOrDefault() is { } first) { Go(first); e.Handled = true; }
            if (e.Key == Key.Escape) { _search.Text = ""; _searchPop.IsOpen = false; e.Handled = true; }
        };
        _modeBtn = B.Btn("", () =>
        {
            App.Settings.ViewMode = App.Settings.ViewMode == "simple" ? "detail" : "simple";
            App.Settings.Save();
            ApplyViewMode();
        }, "GhostBtn");
        _modeBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _modeBtn.Padding = new Thickness(10, 3, 10, 4);
        _modeBtn.FontSize = 12;
        _modeBtn.Margin = new Thickness(0, 6, 0, 0);
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
        };
        return B.V(box, _modeBtn).Margin(14, 0, 14, 10);
    }

    private void ShowSearch()
    {
        var found = AppSearch.Find(_search.Text);
        _searchList.Children.Clear();
        foreach (var e in found)
        {
            var b = new Button
            {
                Style = B.S("GhostBtn"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = B.V(B.T(e.Title, "Body", 13, bold: true), B.T(Matching(e, _search.Text), "Label", 11, wrap: true)),
                Margin = new Thickness(0, 1, 0, 1),
            };
            b.Click += (_, _) => Go(e);
            _searchList.Children.Add(b);
        }
        if (found.Count == 0 && _search.Text.Trim().Length > 0) _searchList.Children.Add(B.T("見つかりませんでした", "Label", 12).Margin(8, 6, 8, 6));
        _searchPop.IsOpen = _search.Text.Trim().Length > 0;
    }

    /// <summary>The words of an entry that match what was typed, to show why it came up.</summary>
    private static string Matching(SearchEntry e, string text)
    {
        var typed = text.Trim().Split(' ', '　').Where(w => w.Length > 0).ToArray();
        var hits = e.Words.Split(' ').Where(w => typed.Any(t => w.Contains(t, StringComparison.OrdinalIgnoreCase))).Take(5).ToList();
        return hits.Count > 0 ? string.Join(" ・ ", hits) : e.Words.Split(' ').Take(4).Aggregate((a, b) => a + " ・ " + b);
    }

    private void Go(SearchEntry e)
    {
        _searchPop.IsOpen = false;
        _search.Text = "";
        Select(e.Page);
    }

    public void ApplyViewMode()
    {
        bool simple = App.Settings.ViewMode == "simple";
        foreach (var (key, rb) in _nav)
            rb.Visibility = simple && Advanced.Contains(key) && rb.IsChecked != true ? Visibility.Collapsed : Visibility.Visible;
        _modeBtn.Content = B.H(B.Icon(simple ? "" : "", 12).Margin(0, 0, 6, 0), new TextBlock { Text = Loc.T(simple ? "かんたん表示 (すべて出す)" : "くわしい表示 (減らす)"), VerticalAlignment = VerticalAlignment.Center });
        _modeBtn.ToolTip = Loc.T(simple ? "押すと、すべての画面をメニューに出します" : "押すと、よく使う画面だけをメニューに出します");
    }

    public void Select(string key)
    {
        var item = _nav.FirstOrDefault(n => n.Key == key);
        if (item.Button != null) item.Button.IsChecked = true;
    }

    private void Navigate(string key)
    {
        if (!_pages.TryGetValue(key, out var page))
        {
            try { page = CreatePage(key); }
            catch (Exception ex)
            {
                // a page that cannot be built shows what happened (and is not cached, so "もう一度開く" builds it again)
                string name = Nav.FirstOrDefault(n => n.Key == key).Name ?? key;
                ShowPage(new ErrorPage(name, ex, () => { _pages.Remove(key); Navigate(key); }));
                return;
            }
            _pages[key] = page;
        }
        ShowPage(page);
    }

    private IPage CreatePage(string key) => key switch
        {
            "overview" => new OverviewPage(this),
            "processes" => new ProcessesPage(),
            "performance" => new PerformancePage(),
            "power" => new PowerPage(),
            "history" => new HistoryPage(),
            "hardware" => new HardwarePage(),
            "fans" => new FansPage(),
            "cleanup" => new CleanupPage(),
            "network" => new NetworkPage(),
            "nettools" => new NetToolsPage(),
            "lan" => new LanPage(),
            "startup" => new StartupPage(),
            "health" => new HealthPage(),
            "checkup" => new CheckupPage(),
            "sensors" => new SensorsPage(),
            "tidy" => new TidyPage(),
            "netwatch" => new NetWatchPage(),
            "diag" => new DiagPage(),
            "security" => new SecurityPage(),
            "automation" => new AutomationPage(),
            "records" => new RecordsPage(),
            "devices" => new DevicesPage(),
            "multipc" => new MultiPcPage(),
            _ => new SettingsPage(),
        };

    private void ShowPage(IPage page)
    {
        _current = page;
        // a page reached by search stays in the menu while it is open, even in the simple view
        ApplyViewMode();
        _title.Text = Loc.T(page.Title);
        _subtitle.Text = Loc.T(page.Subtitle);
        var el = (FrameworkElement)page;
        _host.Child = el;
        el.Opacity = 0;
        el.RenderTransform = new TranslateTransform(0, 8);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        el.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        try { page.OnSlow(); page.OnTick(); }
        catch (Exception ex) { ErrorLog.Write("page " + page.Title, ex); }
    }

    private void OnTick()
    {
        var v = App.Hub.Verdict;
        _miniRing.Value = v.Score / 100.0;
        var (a, b) = v.Level switch { Level.Bad => (Ui.OrangeC, Ui.BadC), Level.Warn => (Ui.YellowC, Ui.WarnC), _ => (Ui.OkC, Ui.CyanC) };
        _miniRing.StartColor = a;
        _miniRing.EndColor = b;
        _miniScore.Text = v.Score.ToString();
        _miniLabel.Text = v.Label;
        _miniLabel.Foreground = Ui.LevelBrush(v.Level);
        _headScore.Text = $"{v.Score}  {v.Label}";
        _headScore.Foreground = Ui.LevelBrush(v.Level);
        int unread = App.Hub.Alerts.Count(x => !x.IsRead);
        _bellBadge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        _bellCount.Text = unread > 99 ? "99+" : unread.ToString();
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            try { _current?.OnTick(); }
            catch (Exception ex) { ErrorLog.Write("tick " + _current?.Title, ex); }
            if (Loc.English) Loc.Apply(this); // texts the pages set after they were built
        }
    }

    private void OnSlow()
    {
        _current?.OnSlow();
        if (_current != null) _subtitle.Text = Loc.T(_current.Subtitle);
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var s = App.Settings;
        s.MainMaximized = WindowState == WindowState.Maximized;
        var r = RestoreBounds;
        if (!r.IsEmpty)
        {
            s.MainLeft = r.Left;
            s.MainTop = r.Top;
            s.MainWidth = r.Width;
            s.MainHeight = r.Height;
        }
        s.Save();
        if (!s.CloseToTray) Dispatcher.BeginInvoke(() => App.Current.ExitApp());
    }
}
