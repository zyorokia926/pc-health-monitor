using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>SSD life, blue screens, boot time, driver/BIOS updates, frame rate and the admin helper.</summary>
public sealed class HardwarePage : UserControl, IPage
{
    public string Title => "ハードウェア";
    public string Subtitle => "SSD の寿命・ブルースクリーン・起動時間・ドライバーと BIOS の更新・フレームレート";

    private readonly StackPanel _helper = new(), _ssd = new(), _crash = new(), _boot = new(), _updates = new(), _fpsList = new();
    private readonly TextBlock _fpsBig = B.T("—", "Big", 34, new SolidColorBrush(Ui.LimeC));
    private readonly TextBlock _fpsSub = B.T("", "Label", 12, wrap: true);
    private readonly BarChart _bootBars = new() { Height = 150, Color = Ui.SkyC, ShowStats = true };
    private readonly CheckBox _perfLog = new() { Style = B.S("Switch"), IsChecked = true };
    private bool _busy;

    public HardwarePage()
    {
        _perfLog.Content = B.V(B.T("FPS を測れるようにする", "Body", 13), B.T("このユーザーを「Performance Log Users」に追加します。サインインし直すと有効になります", "Label", 11.5, wrap: true));
        System.Windows.Automation.AutomationProperties.SetName(_perfLog, "FPS を測れるようにする");

        var helperCard = B.Card(B.V(B.T("管理者ヘルパー", "H2"),
            B.T("SSD の温度と寿命、起動を遅くしているアプリ、ブルースクリーンの記録は、Windows が管理者にしか見せません。ヘルパーを入れると、1分ごとに読み取り専用で取り出します (導入と削除のときだけ管理者の許可を求めます)。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8),
            _helper)).Margin(0, 0, 12, 12);
        var ssdCard = B.Card(B.V(B.T("SSD の寿命", "H2"), _ssd.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        var crashCard = B.Card(B.V(B.T("ブルースクリーン・突然の電源断 (半年間)", "H2"), _crash.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        var bootStats = new StatStrip(v => _bootBars.Format(v)).Track(_bootBars, n => Loc.English ? $"last {n} starts" : $"直近 {n} 回の起動");
        bootStats.Margin = new Thickness(0, 4, 0, 10);
        var bootCard = B.Card(B.V(B.T("Windows の起動時間", "H2"), _bootBars.Margin(0, 8, 0, 4), bootStats, _boot)).Margin(0, 0, 12, 12);
        var updCard = B.Card(B.V(B.T("ドライバーと BIOS の更新", "H2"),
            B.T("押したときだけ NVIDIA と ASUS のサイトに問い合わせます。", "Label", 11.5).Margin(0, 4, 0, 8), _updates)).Margin(0, 0, 12, 12);

        var overlay = new CheckBox { Style = B.S("Switch"), IsChecked = App.Settings.FpsOverlay, Content = B.V(B.T("画面の左上に FPS を出す", "Body", 13), B.T("ゲームの上に小さく表示します (クリックは下のゲームに通ります)", "Label", 11.5, wrap: true)) };
        System.Windows.Automation.AutomationProperties.SetName(overlay, "画面の左上に FPS を出す");
        RoutedEventHandler ov = (_, _) => { App.Settings.FpsOverlay = overlay.IsChecked == true; App.Settings.Save(); FpsOverlay.Apply(); };
        overlay.Checked += ov; overlay.Unchecked += ov;
        var fpsCard = B.Card(B.V(B.T("フレームレート (FPS)", "H2"),
            B.Cols("Auto,*", _fpsBig, _fpsSub.With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(14, 0, 0, 0); })).Margin(0, 6, 0, 6),
            _fpsList, overlay.Margin(0, 8, 0, 0),
            B.T("DirectX 9〜12 のゲームを数えます (Vulkan・OpenGL は対象外)。", "Label", 11, wrap: true).Margin(0, 6, 0, 0))).Margin(0, 0, 12, 12);

        Content = B.Scroll(B.Cols("*,*", B.V(helperCard, ssdCard, updCard), B.V(fpsCard, bootCard, crashCard)));
        Load();
    }

    private void Load()
    {
        LoadHelper();
        LoadSsd();
        LoadCrashes();
        LoadBoot();
        LoadUpdates();
    }

    private void LoadHelper()
    {
        _helper.Children.Clear();
        int v = Helper.InstalledVersion;
        var when = Hardware.HelperDataTime(Helper.SsdFile);
        string state = v == 0 ? "入っていません" : v < Helper.Version ? $"旧版 (v{v}) が入っています。更新するとディスクのエラー回数・反応の遅さ・復元ポイントも取れます" : "入っています (最新版)";
        _helper.Children.Add(B.KV("状態", state, v >= Helper.Version ? Ui.OkB : Ui.WarnB));
        if (when != null) _helper.Children.Add(B.KV("最後に読み取った時刻", when.Value.ToString("M/d H:mm:ss")));
        _helper.Children.Add(_perfLog.Margin(0, 6, 0, 6));
        var msg = B.T("", "Label", 12, wrap: true);
        var install = B.Btn(v == 0 ? "管理者ヘルパーを入れる" : "管理者ヘルパーを更新する", async () =>
        {
            if (_busy) return;
            _busy = true;
            msg.Text = "Windows の確認画面で「はい」を押してください…";
            msg.Foreground = B.Br("Dim");
            var (ok, m) = await Helper.Install(_perfLog.IsChecked == true);
            _busy = false;
            msg.Text = m;
            msg.Foreground = ok ? Ui.OkB : Ui.WarnB;
            if (ok) { await Task.Delay(1500); Load(); _helper.Children.Add(B.T(m, "Label", 12, Ui.OkB, wrap: true)); }
        }, "PrimaryBtn", "\uE7EF");
        var remove = B.Btn("削除する", async () =>
        {
            if (_busy || Helper.InstalledVersion == 0) return;
            if (MessageBox.Show("管理者ヘルパーを削除しますか？\nSSD の温度・寿命、起動時間、ブルースクリーンの詳しい記録が取れなくなります。", "PC健康モニター", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _busy = true;
            var (ok, m) = await Helper.Uninstall();
            _busy = false;
            Load();
            _helper.Children.Add(B.T(m, "Label", 12, ok ? Ui.OkB : Ui.WarnB, wrap: true));
        }, "GhostBtn", "\uE74D");
        _helper.Children.Add(B.H(install, remove.Margin(8, 0, 0, 0)));
        _helper.Children.Add(msg.Margin(0, 8, 0, 0));
    }

    private void LoadSsd()
    {
        _ssd.Children.Clear();
        var lives = Hardware.SsdLives();
        if (lives.Count == 0)
        {
            _ssd.Children.Add(B.T("管理者ヘルパーを入れると、SSD の使用量 (寿命の減り具合) が分かります。", "Label", 12, wrap: true));
            return;
        }
        foreach (var l in lives)
        {
            double left = l.Wear is double w ? 100 - w : double.NaN;
            var (a, b) = l.Level switch { Level.Bad => (Ui.OrangeC, Ui.BadC), Level.Warn => (Ui.YellowC, Ui.WarnC), _ => (Ui.OkC, Ui.CyanC) };
            var meter = new BarMeter { Height = 8, Value = double.IsNaN(left) ? 0 : left / 100, StartColor = a, EndColor = b, Margin = new Thickness(0, 6, 0, 4) };
            string facts = (l.Wear is double ww ? $"寿命の残り {100 - ww:0}%" : "寿命の情報なし")
                + (l.Hours is double h ? $" ・ 通電 {h:#,0} 時間" : "")
                + (string.IsNullOrEmpty(l.Health) ? "" : $" ・ Windows の判定: {(l.Health == "Healthy" ? "正常" : l.Health)}");
            _ssd.Children.Add(B.V(B.T(l.Name, "Body", 13, bold: true), meter, B.T(facts, "Label", 12), B.T(l.Verdict, "Body", 12.5, Ui.LevelBrush(l.Level), wrap: true).Margin(0, 2, 0, 0)).Margin(0, 0, 0, 14));
        }
    }

    private void LoadCrashes()
    {
        _crash.Children.Clear();
        var list = Hardware.Crashes();
        var dumps = Hardware.Dumps();
        if (list.Count == 0)
            _crash.Children.Add(B.IssueRow(Level.Ok, "この半年、ブルースクリーンも突然の電源断もありません", ""));
        var ja = new CultureInfo("ja-JP");
        foreach (var c in list.Take(12))
        {
            var level = c.Kind.StartsWith("ブルー") ? Level.Bad : Level.Warn;
            string detail = $"{c.Time.ToString("yyyy/M/d (ddd) H:mm", ja)}" + (c.Code != "—" ? $" ・ 停止コード {c.Code}" : "") + $"\n{c.Meaning}"
                + (c.Driver != null ? $"\n原因と思われるドライバー: {c.Driver}" : c.Kind.StartsWith("ブルー") ? "\n原因のドライバー名は Windows の記録に残っていません。停止コードから種類を判断してください" : "");
            _crash.Children.Add(B.IssueRow(level, c.Kind, detail));
        }
        if (dumps.Count > 0)
            _crash.Children.Add(B.T($"メモリダンプ ({dumps.Count} 件): " + string.Join("、", dumps.Take(5).Select(d => d.Time.ToString("M/d H:mm"))) + "  (C:\\Windows\\Minidump)", "Label", 11.5, wrap: true).Margin(0, 4, 0, 0));
    }

    private void LoadBoot()
    {
        _boot.Children.Clear();
        var (boots, slow) = Hardware.Boots();
        var ja = new CultureInfo("ja-JP");
        if (boots.Count > 0)
        {
            var b = boots.Take(10).Reverse().ToList();
            _bootBars.Format = v => $"{v:0.0} 秒";
            _bootBars.SetData(b.Select(x => x.BootSec).ToArray(), b.Select(x => x.Time.ToString("M/d")).ToArray(),
                b.Select(x => $"{x.Time.ToString("M/d H:mm", ja)}  起動 {x.BootSec:0.0} 秒 (デスクトップまで {x.MainSec:0.0} 秒 + その後 {x.PostSec:0.0} 秒)").ToArray());
            _bootBars.Highlight = b.Count - 1;
            var last = boots[0];
            _boot.Children.Add(B.T($"前回の起動: {last.BootSec:0.0} 秒 (電源オンからデスクトップまで {last.MainSec:0.0} 秒、その後落ち着くまで {last.PostSec:0.0} 秒)", "Body", 12.5, wrap: true));
            var since = boots.Count > 1 ? boots[Math.Min(4, boots.Count - 1)].Time.AddMinutes(-1) : DateTime.MinValue;
            var top = slow.Where(s => s.Time >= since && s.DegradeMs > 0).GroupBy(s => s.Name).Select(g => g.OrderByDescending(x => x.DegradeMs).First()).OrderByDescending(s => s.DegradeMs).Take(8).ToList();
            _boot.Children.Add(B.T("起動を遅くしているもの (最近の起動から)", "Body", 13, bold: true).Margin(0, 10, 0, 4));
            if (top.Count == 0) _boot.Children.Add(B.T("Windows は遅くしているものを記録していません", "Label", 12));
            foreach (var s in top)
                _boot.Children.Add(B.Cols("*,Auto", B.T($"{s.Name}  ({s.Kind})", "Body", 12.5), B.T($"+{s.DegradeMs / 1000:0.0} 秒", "Body", 12.5, Ui.WarnB)).Margin(0, 2, 0, 2));
        }
        else
        {
            var basic = Hardware.BootsFromSystemLog();
            _bootBars.Visibility = basic.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (basic.Count > 0)
            {
                var b = basic.Take(10).Reverse().ToList();
                _bootBars.Format = v => $"{v:0} 秒";
                _bootBars.SetData(b.Select(x => x.Seconds).ToArray(), b.Select(x => x.Start.ToString("M/d")).ToArray(),
                    b.Select(x => $"{x.Start.ToString("M/d H:mm", ja)}  Windows 開始からサインインまで {x.Seconds:0} 秒").ToArray());
                _bootBars.Highlight = b.Count - 1;
                _boot.Children.Add(B.T("Windows が動き始めてからサインインするまでの時間です (パスワード入力の待ち時間を含みます)。", "Label", 11.5, wrap: true));
            }
            _boot.Children.Add(B.T("正確な起動時間と、起動を遅くしているアプリの名前は、管理者ヘルパーを入れると表示されます。", "Label", 11.5, wrap: true).Margin(0, 6, 0, 0));
        }
        _boot.Children.Add(B.Btn("スタートアップのアプリを見る", () => (Window.GetWindow(this) as MainWindow)?.Select("startup"), "GhostBtn", "\uE7E8").Margin(0, 8, 0, 0));
    }

    private bool _updatesHaveStatic;

    private void LoadUpdates()
    {
        _updates.Children.Clear();
        var st = App.Hub.Static;
        _updatesHaveStatic = st != null;
        var (maker, product, bios) = Hardware.BoardInfo();
        _updates.Children.Add(UpdateRow("GPU ドライバー", $"{st?.GpuName ?? "GPU"}  ・  入っている版 {(st != null ? Hardware.NvidiaVersion(st.GpuDriver) : "—")}",
            () => Hardware.CheckNvidia(st?.GpuName ?? "", st?.GpuDriver ?? "")));
        _updates.Children.Add(UpdateRow("BIOS", $"{maker} {product}  ・  入っている版 {bios}", Hardware.CheckBios));
    }

    private UIElement UpdateRow(string title, string sub, Func<Task<Hardware.UpdateInfo>> check)
    {
        var result = new StackPanel();
        var panel = B.V(B.Cols("*,Auto", B.V(B.T(title, "Body", 13, bold: true), B.T(sub, "Label", 12, wrap: true)), new Button()), result);
        var btn = B.Btn("最新版を確認", async () =>
        {
            result.Children.Clear();
            result.Children.Add(B.T("問い合わせています…", "Label", 12));
            try
            {
                var u = await check();
                result.Children.Clear();
                var level = u.Newer == true ? Level.Warn : u.Newer == false ? Level.Ok : Level.Info;
                string detail = (u.Latest != null ? $"最新版 {u.Latest}" + (string.IsNullOrEmpty(u.Date) ? "" : $" ({u.Date})") + $" ・ 入っている版 {u.Installed}\n" : "") + u.Note;
                result.Children.Add(B.IssueRow(level, u.Newer == true ? "新しい版があります" : u.Newer == false ? "最新です" : "確認できません", detail));
                if (u.Url != null) result.Children.Add(B.Btn("ダウンロードのページを開く", () => Process.Start(new ProcessStartInfo(u.Url) { UseShellExecute = true }), "GhostBtn", "\uE8A7"));
            }
            catch (Exception ex)
            {
                result.Children.Clear();
                result.Children.Add(B.IssueRow(Level.Info, "確認できませんでした", "インターネットにつながっているか確かめてください (" + ex.GetType().Name + ")"));
            }
        }, "Btn", "\uE72C");
        var g = (Grid)panel.Children[0];
        g.Children.RemoveAt(1);
        Grid.SetColumn(btn, 1);
        btn.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(btn);
        return panel.Margin(0, 0, 0, 14);
    }

    public void OnTick()
    {
        var fps = App.Hub.Fps;
        if (!App.Settings.FpsEnabled) { _fpsBig.Text = "—"; _fpsSub.Text = "設定でオフになっています"; return; }
        if (!fps.Running)
        {
            _fpsBig.Text = "—";
            _fpsSub.Text = fps.Problem ?? "準備中…";
            return;
        }
        var fg = fps.Foreground();
        var procs = App.Hub.Last?.Processes.ToDictionary(p => p.Pid) ?? new();
        if (fg is { } f)
        {
            _fpsBig.Text = $"{f.Fps:0}";
            _fpsSub.Text = $"いま前に出ている「{(procs.TryGetValue(f.Pid, out var p) ? Recorder.AppName(p) : "PID " + f.Pid)}」のフレームレート";
        }
        else
        {
            _fpsBig.Text = "—";
            _fpsSub.Text = "前に出ているアプリは DirectX で描画していません (ゲームを起動すると表示されます)";
        }
        _fpsList.Children.Clear();
        foreach (var (pid, rate) in fps.Rates.Where(r => r.Value >= 1).OrderByDescending(r => r.Value).Take(6))
            _fpsList.Children.Add(B.Cols("*,Auto", B.T(procs.TryGetValue(pid, out var p) ? Recorder.AppName(p) : $"PID {pid}", "Body", 12.5), B.T($"{rate:0} FPS", "Body", 12.5, Ui.OkB)).Margin(0, 2, 0, 2));
    }

    public void OnSlow()
    {
        if (_busy) return;
        LoadHelper();
        LoadSsd();
        LoadCrashes();
        LoadBoot();
        if (!_updatesHaveStatic && App.Hub.Static != null) LoadUpdates();
    }
}

/// <summary>A tiny always-on-top FPS counter in the top-left corner; clicks pass through it.</summary>
public sealed class FpsOverlay : Window
{
    private static FpsOverlay? _instance;
    private readonly TextBlock _text = new() { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Ui.LimeC), FontFamily = new FontFamily("Consolas") };

    public static void Apply()
    {
        if (App.Settings.FpsOverlay && _instance == null) { _instance = new FpsOverlay(); _instance.Show(); }
        else if (!App.Settings.FpsOverlay && _instance != null) { _instance.Close(); _instance = null; }
    }

    private FpsOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Left = SystemParameters.WorkArea.Left + 8;
        Top = SystemParameters.WorkArea.Top + 8;
        Title = "PC健康モニター FPS";
        Content = new Border { Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 4), Child = _text };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            int ex = GetWindowLong(h, -20);
            SetWindowLong(h, -20, ex | 0x20 /*transparent*/ | 0x80 /*tool window*/ | 0x08000000 /*no activate*/);
        };
        App.Hub.Power.Updated += Update;
        Closed += (_, _) => App.Hub.Power.Updated -= Update;
        Update();
    }

    private void Update()
    {
        var fps = App.Hub.Fps;
        var f = fps.Running ? fps.Foreground() : null;
        _text.Text = f is { } x ? $"FPS {x.Fps:0}" : fps.Running ? "FPS —" : "FPS (許可なし)";
        Topmost = false;
        Topmost = true;
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
}
