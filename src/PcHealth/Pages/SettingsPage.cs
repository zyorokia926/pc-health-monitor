using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

public sealed class SettingsPage : UserControl, IPage
{
    public string Title => "設定";
    public string Subtitle => "起動・ウィジェット・見た目・通知・電気代・更新";

    public SettingsPage()
    {
        var s = App.Settings;
        UIElement Switch(string text, string sub, bool value, Action<bool> set)
        {
            var cb = new CheckBox { Style = B.S("Switch"), IsChecked = value, Content = B.V(B.T(text, "Body", 13.5), B.T(sub, "Label", 11.5, wrap: true)) };
            System.Windows.Automation.AutomationProperties.SetName(cb, text);
            RoutedEventHandler changed = (_, _) => { set(cb.IsChecked == true); s.Save(); };
            cb.Checked += changed; cb.Unchecked += changed; // also fires for keyboard, screen readers and UI automation
            return cb.Margin(0, 8, 0, 8);
        }
        UIElement Choice<T>(string text, (string Label, T Value)[] options, T current, Action<T> set)
        {
            var row = B.H();
            string group = Guid.NewGuid().ToString();
            foreach (var (label, value) in options)
            {
                var rb = new RadioButton { Style = B.S("Chip"), Content = Loc.T(label), GroupName = group, IsChecked = Equals(value, current) };
                rb.Checked += (_, _) => { set(value); s.Save(); };
                row.Children.Add(rb);
            }
            return B.V(B.T(text, "Body", 13.5), row.Margin(0, 8, 0, 0)).Margin(0, 10, 0, 10);
        }

        var start = B.Card(B.V(
            B.T("起動", "H2"),
            Switch("Windows の起動時に開始する", "サインインすると自動で起動し、通知領域 (タスクバー右下) に常駐します", Settings.StartsWithWindows, v => Settings.StartsWithWindows = v),
            Switch("起動時はウィンドウを開かない", "ウィジェットと通知領域のアイコンだけで起動します", s.StartMinimized, v => s.StartMinimized = v),
            Switch("起動時にロゴを表示する", "起動したときにロゴの動きを約2秒見せてから、いつもの画面に移ります (クリックで飛ばせます)", s.Splash, v => s.Splash = v),
            Switch("サブモニターで開く", "モニターが2台以上あるとき、ウィンドウをメインではない方の画面に開きます", s.OpenOnSecondary, v => s.OpenOnSecondary = v),
            Switch("× で閉じても通知領域に残す", "オフにすると、ウィンドウを閉じたときにアプリも終了します", s.CloseToTray, v => s.CloseToTray = v))).Margin(0, 0, 12, 12);

        _widgetList = new StackPanel();
        BuildWidgets();
        var widget = B.Card(B.V(
            B.T("デスクトップ ウィジェット", "H2"),
            Switch("ウィジェットを表示する", "デスクトップに小さなパネルで CPU・メモリ・GPU・温度などを表示します", App.Current.WidgetVisible, v => App.Current.ShowWidget(v)),
            _widgetList,
            B.Btn("ウィジェットを追加", () => { App.Current.AddWidget(); BuildWidgets(); }, "Btn", "\uE710").With(x => x.HorizontalAlignment = HorizontalAlignment.Left).Margin(0, 10, 0, 0))).Margin(0, 0, 12, 12);

        var look = B.Card(B.V(
            B.T("見た目・言語・ショートカット", "H2"),
            Choice("テーマ", new[] { ("ダーク", "dark"), ("ライト", "light") }, s.Theme, v => { s.Theme = v; _restart.Visibility = Visibility.Visible; }),
            Choice("表示の言語 / Language", new[] { ("日本語", "ja"), ("English", "en") }, s.Language, v => { s.Language = v; _restart.Visibility = Visibility.Visible; }),
            _restart,
            Choice("メニューの表示", new[] { ("くわしい (すべての画面)", "detail"), ("かんたん (よく使う画面だけ)", "simple") }, s.ViewMode, v => { s.ViewMode = v; (Window.GetWindow(this) as MainWindow)?.ApplyViewMode(); }),
            Switch("キーボードの組み合わせでいつでも開く", "どのアプリを使っていても、下の組み合わせでこの画面を前に出します", s.HotkeyEnabled, v => { s.HotkeyEnabled = v; ShowHotkeyState(); }),
            Choice("組み合わせ", HotkeyChoices, s.Hotkey, v => { s.Hotkey = v; ShowHotkeyState(); }),
            _hotkeyState)).Margin(0, 0, 12, 12);
        _restart.Child = B.V(
            B.T("テーマと言語は、アプリを開き直すと切り替わります。", "Label", 12, wrap: true),
            B.Btn("今すぐ開き直す", () => App.Current.Restart(), "Btn", "\uE72C").With(x => x.HorizontalAlignment = HorizontalAlignment.Left).Margin(0, 6, 0, 0));
        ShowHotkeyState();

        var price = new TextBox { Style = B.S("Field"), Width = 80, Text = s.PricePerKwh.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) };
        System.Windows.Automation.AutomationProperties.SetName(price, "電気代の単価");
        price.LostFocus += (_, _) =>
        {
            if (double.TryParse(price.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 && v < 500) { s.PricePerKwh = v; s.Save(); }
            else price.Text = s.PricePerKwh.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        };
        var money = B.Card(B.V(
            B.T("電気代・通信量", "H2"),
            B.H(B.T("電気代の単価", "Body", 13.5).With(x => x.VerticalAlignment = VerticalAlignment.Center), price.Margin(10, 0, 6, 0), B.T("円 / kWh", "Label", 12).With(x => x.VerticalAlignment = VerticalAlignment.Center)).Margin(0, 8, 0, 8),
            Choice("1日の通信量がこれを超えたら知らせる", new[] { ("知らせない", 0.0), ("1 GB", 1024.0), ("3 GB", 3072.0), ("10 GB", 10240.0), ("30 GB", 30720.0) }, s.DailyDataLimitMb, v => s.DailyDataLimitMb = v),
            Choice("1つのアプリが1日にこれを超えたら知らせる", new[] { ("知らせない", 0.0), ("500 MB", 500.0), ("1 GB", 1024.0), ("5 GB", 5120.0) }, s.AppDailyLimitMb, v => s.AppDailyLimitMb = v))).Margin(0, 0, 12, 12);

        _updateState = B.T(Updater.LastMessage ?? "", "Label", 12, wrap: true);
        var feed = new TextBox { Style = B.S("Field"), Text = s.UpdateFeedUrl, MinWidth = 300 };
        System.Windows.Automation.AutomationProperties.SetName(feed, "更新情報の場所");
        feed.LostFocus += (_, _) => { s.UpdateFeedUrl = feed.Text.Trim(); s.Save(); };
        var update = B.Card(B.V(
            B.T("アプリの更新", "H2"),
            Switch("新しい版を自動で確認する", "起動のたびと1日1回、下の場所を確認します。新しい版があれば知らせます (勝手には入れ替えません)", s.AutoUpdateCheck, v => s.AutoUpdateCheck = v),
            B.T("更新情報の場所 (URL またはファイル)", "Body", 13.5).Margin(0, 8, 0, 4),
            feed,
            B.H(B.Btn("今すぐ確認", async () => { s.UpdateFeedUrl = feed.Text.Trim(); s.Save(); _updateState.Text = "確認しています…"; _updateState.Text = await Updater.Check(Window.GetWindow(this), true); }, "Btn", "\uE895")).Margin(0, 10, 0, 6),
            _updateState)).Margin(0, 0, 12, 12);

        var notify = B.Card(B.V(
            B.T("通知", "H2"),
            Switch("警告を通知する", "高温・メモリ不足・空き容量不足・Defender の停止・重大なイベント (同じ内容は10分あけます)", s.Notify, v => s.Notify = v),
            Switch("新しい機器がネットワークにつながったら通知する", "知らない機器が家の Wi-Fi に入ってきたことに気づけます", s.NotifyNewDevice, v => s.NotifyNewDevice = v),
            Switch("メモリが増え続けるアプリを知らせる", "30分以上メモリが増え続けているアプリ (メモリ漏れの疑い) を知らせます", s.LeakAlert, v => s.LeakAlert = v),
            Switch("これまでなかった国との通信を知らせる", "国の一覧を取得したあと1日で普段の通信先を覚え、その後に新しい国が出たら知らせます", s.CountryAlert, v => s.CountryAlert = v))).Margin(0, 0, 12, 12);

        var sampling = B.Card(B.V(
            B.T("計測", "H2"),
            Choice("更新の間隔", new[] { ("0.5 秒", 500), ("1 秒", 1000), ("2 秒", 2000), ("5 秒", 5000) }, s.IntervalMs, v => s.IntervalMs = v),
            Choice("グラフに表示する長さ", new[] { ("1 分", 60), ("2 分", 120), ("5 分", 300) }, s.ChartSeconds, v => s.ChartSeconds = v),
            Choice("LAN の機器を自動で調べる間隔", new[] { ("5 分", 5), ("15 分", 15), ("60 分", 60) }, s.LanScanMinutes, v => s.LanScanMinutes = v),
            Switch("ゲームのフレームレート (FPS) を測る", "前に出ているアプリの1秒あたりのコマ数を数えます。開き直すと反映されます", s.FpsEnabled, v => s.FpsEnabled = v),
            Switch("GPU をできるだけ使わない", "数字やグラフのなめらかな動きとウィジェットの影をやめ、描き直しを1秒に1回ほどに減らします。描画にグラフィックス ドライバーを使わないので、メモリも約 50 MB 減ります (「つながっている機器」の 3D 表示を見ている間だけは GPU で 60 コマ/秒で描きます)。開き直すと反映されます", s.LowGpu, v => s.LowGpu = v))).Margin(0, 0, 12, 12);

        var dataDir = App.DataDir;
        var about = B.Card(B.V(
            B.T("このアプリについて", "H2"),
            B.KV("バージョン", typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"),
            B.KV("場所", Environment.ProcessPath ?? ""),
            B.KV("設定と記録", dataDir),
            B.KV("SSD の温度", Helper.InstalledVersion switch { 0 => "管理者ヘルパー未導入 (ハードウェアのページから導入できます)", 1 => "管理者ヘルパー (旧版) から取得中", _ => "管理者ヘルパーから取得中" }),
            B.KV("エラーの記録", ErrorLog.Count == 0 ? "今回の起動ではありません" : $"今回の起動で {ErrorLog.Count} 件 (アプリは動き続けています)"),
            Kit.Buttons(
                B.Btn("記録のフォルダーを開く", () => Process.Start("explorer.exe", $"\"{dataDir}\""), "Btn", ""),
                B.Btn("サポート用の情報をコピー", CopySupport, "GhostBtn", ""),
                B.Btn("アプリを終了", () => App.Current.ExitApp(), "DangerBtn", "")))).Margin(0, 0, 12, 12);

        // what leaves this PC: keep this list exact, people decide whether to trust the app by it
        UIElement Net(string what, string where) => Kit.Line(what, where);
        var privacy = B.Card(B.V(
            B.T("プライバシーと通信", "H2"),
            B.T("計測した値・ファイルの名前・使い方の記録を外部へ送ることはありません。広告や利用状況の収集もありません。設定と記録はすべて「このアプリについて」の「設定と記録」のフォルダーにあります。", "Label", 12, wrap: true).Margin(0, 4, 0, 8),
            B.T("自動で行う通信", "Body", 13, bold: true).Margin(0, 4, 0, 2),
            Net("インターネットにつながっているかの確認 (ping)", "1.1.1.1 / 8.8.8.8"),
            Net("通信相手の名前の確認 (DNS の逆引き)", "いま使っている DNS"),
            Net("LAN の機器さがし (ARP・DNS・NetBIOS・mDNS・UPnP)", "家の中のネットワークだけ"),
            Net("新しい版の確認 (場所を設定したときだけ)", "更新情報の場所"),
            Net("回線の速さの自動測定 (オンにしたときだけ)", "speed.cloudflare.com"),
            B.T("ボタンを押したときだけ行う通信", "Body", 13, bold: true).Margin(0, 10, 0, 2),
            Net("回線の速さの測定", "speed.cloudflare.com"),
            Net("外から見える IP アドレス", "api.ipify.org"),
            Net("通信先の国の一覧", "地域インターネットレジストリ (APNIC など5か所)"),
            Net("機器のメーカーの一覧", "standards-oui.ieee.org"),
            Net("GPU ドライバー・BIOS の最新版の確認", "nvidia.com / asus.com"),
            Net("DNS の速さ比べ", "Cloudflare・Google・Quad9・OpenDNS"),
            Net("アプリの更新の一覧", "winget (Microsoft)"),
            B.T("スマホから見る機能・ほかの PC との共有は、オンにしたときだけ、同じ LAN の中にだけ公開します。", "Label", 12, wrap: true).Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);

        var withSettings = new CheckBox { Content = Loc.T("いまの設定もいっしょに入れる"), IsChecked = true, Foreground = B.Br("Ink"), Margin = new Thickness(0, 6, 0, 0) };
        var carry = B.Card(B.V(
            B.T("設定の持ち運び・ポータブル版", "H2"),
            B.T("ルール・部品・Wake-on-LAN の相手などを含む設定をファイルにして、別の PC に移せます。ポータブル版は USB メモリなどに入れて、インストールせずに動かせます (設定と記録はそのフォルダーに保存します)", "Label", 12, wrap: true).Margin(0, 4, 0, 4),
            B.H(
                Kit.Act("設定を書き出す", async () =>
                {
                    if (Kit.SaveFile($"pchealth-settings-{DateTime.Now:yyyyMMdd}.json", "設定|*.json") is { } f) { await Task.Run(() => Transfer.Export(f)); Ask.Reveal(f); }
                }, ""),
                Kit.Act("設定を読み込む", async () =>
                {
                    if (Kit.OpenFile("設定|*.json") is not { } f) return;
                    if (!Ask.Yes("いまの設定を、選んだファイルの設定に置き換えます。記録 (グラフや履歴) はそのままです。読み込んだあと、アプリを開き直します。進めますか?")) return;
                    var err = await Task.Run(() => Transfer.Import(f));
                    if (err != null) { Ask.Info(err); return; }
                    Settings.Frozen = true;
                    App.Current.Restart();
                }, "").Margin(8, 0, 0, 0)).Margin(0, 6, 0, 0),
            Kit.Buttons(Kit.Act("ポータブル版を作る", async () =>
            {
                if (Kit.PickFolder("ポータブル版を入れるフォルダー (USB メモリなど)") is not { } dir) return;
                if (!Paths.Portable && Path.GetFullPath(dir).StartsWith(Paths.ExeDir, StringComparison.OrdinalIgnoreCase)) { Ask.Info("このアプリのフォルダーの中には作れません。別のフォルダーを選んでください"); return; }
                bool with = withSettings.IsChecked == true;
                var err = await Task.Run(() => Transfer.MakePortable(dir, with));
                if (err != null) Ask.Info("作れませんでした: " + err);
                else { Ask.Info("ポータブル版を作りました。フォルダーの PcHealth.exe をダブルクリックすると動きます。\n(ほかに入れるものはありません)"); Ask.Open(dir); }
            }, "")),
            withSettings,
            B.T(Paths.Portable ? "いまはポータブル版として動いています" : "", "Label", 12))).Margin(0, 0, 12, 12);

        Content = B.Scroll(B.Cols("*,*", B.V(start, widget, look, carry), B.V(notify, money, sampling, update, about, privacy)));
    }

    private readonly StackPanel _widgetList;
    private readonly Border _restart = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _hotkeyState = B.T("", "Label", 12, wrap: true);
    private readonly TextBlock _updateState;

    private static readonly (string, string)[] HotkeyChoices = { ("Ctrl + Alt + H", "Ctrl+Alt+H"), ("Ctrl + Shift + H", "Ctrl+Shift+H"), ("Ctrl + Alt + P", "Ctrl+Alt+P"), ("Win + Shift + H", "Win+Shift+H") };

    private void ShowHotkeyState()
    {
        App.Settings.Save();
        string? err = Hotkey.Apply();
        _hotkeyState.Text = !App.Settings.HotkeyEnabled ? "オフ" : err ?? $"使えます: {App.Settings.Hotkey.Replace("+", " + ")}";
        _hotkeyState.Foreground = err != null ? Ui.WarnB : B.Br("Dim");
    }

    /// <summary>One block per widget: shown or not, where it sits, size, opacity and which rows it shows.</summary>
    private void BuildWidgets()
    {
        var s = App.Settings;
        _widgetList.Children.Clear();
        int n = 0;
        foreach (var c in s.Widgets.ToList())
        {
            n++;
            var box = new StackPanel();
            string title = Loc.English ? $"Widget {n}" : $"ウィジェット {n}";
            void Rebuild() { s.Save(); App.Current.RebuildWidget(c); }
            var shown = new CheckBox { Style = B.S("Switch"), IsChecked = c.Visible && App.Current.WidgetVisible, Content = B.T("表示する", "Body", 13) };
            System.Windows.Automation.AutomationProperties.SetName(shown, $"{title} を表示する");
            shown.Checked += (_, _) => App.Current.SetWidgetVisible(c, true);
            shown.Unchecked += (_, _) => App.Current.HideWidget(c);
            var remove = B.Btn("削除", () => { App.Current.RemoveWidget(c); BuildWidgets(); }, "GhostBtn", "\uE74D");
            System.Windows.Automation.AutomationProperties.SetName(remove, $"{title} を削除");
            remove.Visibility = s.Widgets.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            box.Children.Add(B.Cols("Auto,*,Auto,Auto", B.T(title, "Body", 14, bold: true).With(x => x.VerticalAlignment = VerticalAlignment.Center), null, shown.Margin(0, 0, 8, 0), remove));
            box.Children.Add(Row("位置", new[] { ("デスクトップ", "desktop"), ("常に手前", "top") }, c.Layer, v => { c.Layer = v; Rebuild(); }));
            box.Children.Add(Row("大きさ", new[] { ("標準", "full"), ("コンパクト", "compact") }, c.Size, v => { c.Size = v; Rebuild(); }));
            box.Children.Add(Row("不透明度", new[] { ("100%", 1.0), ("94%", 0.94), ("85%", 0.85), ("70%", 0.7) }, c.Opacity, v => { c.Opacity = v; Rebuild(); }));
            box.Children.Add(Row("見た目", new[] { ("ガラス", "glass"), ("無地", "solid"), ("背景なし", "clear"), ("白", "light"), ("黒", "dark") }, c.Look, v => { c.Look = v; Rebuild(); }));
            box.Children.Add(Row("色", new[] { ("項目ごと", "auto"), ("水色", "cyan"), ("紫", "violet"), ("桃", "pink"), ("黄緑", "lime"), ("橙", "orange"), ("白", "mono") }, c.Accent, v => { c.Accent = v; Rebuild(); }));
            var flags = B.H(
                Check("位置を固定", c.Locked, v => { c.Locked = v; Rebuild(); }),
                Check("クリックを通過させる", c.ClickThrough, v => { c.ClickThrough = v; Rebuild(); }));
            box.Children.Add(flags.Margin(0, 6, 0, 0));
            box.Children.Add(B.T("表示する項目", "Label", 12).Margin(0, 8, 0, 2));
            var items = new WrapPanel();
            foreach (var (key, name) in WidgetConfig.AllItems)
                items.Children.Add(Check(name, c.Items.Contains(key), v =>
                {
                    c.Items = WidgetConfig.AllItems.Select(x => x.Key).Where(k => k == key ? v : c.Items.Contains(k)).ToList();
                    Rebuild();
                }, $"{title} の {name}"));
            box.Children.Add(items);
            _widgetList.Children.Add(new Border { Child = box, BorderBrush = B.Br("Edge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Background = B.Br("Card"), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 10, 0, 0) });
        }

        UIElement Row<T>(string text, (string Label, T Value)[] options, T current, Action<T> set)
        {
            var row = B.H(B.T(text, "Label", 12).With(x => { x.Width = 64; x.VerticalAlignment = VerticalAlignment.Center; }));
            string group = Guid.NewGuid().ToString();
            foreach (var (label, value) in options)
            {
                var rb = new RadioButton { Style = B.S("Chip"), Content = Loc.T(label), GroupName = group, IsChecked = Equals(value, current) };
                rb.Checked += (_, _) => set(value);
                row.Children.Add(rb);
            }
            return row.Margin(0, 6, 0, 0);
        }
        UIElement Check(string text, bool value, Action<bool> set, string? automation = null)
        {
            var cb = new CheckBox { Content = Loc.T(text), IsChecked = value, Foreground = B.Br("Ink"), Margin = new Thickness(0, 4, 14, 4) };
            System.Windows.Automation.AutomationProperties.SetName(cb, automation ?? text);
            RoutedEventHandler h = (_, _) => set(cb.IsChecked == true);
            cb.Checked += h; cb.Unchecked += h;
            return cb;
        }
    }

    public void OnTick() { }
    public void OnSlow() { }

    /// <summary>Version, Windows, data folder and the newest errors, for a support mail.</summary>
    private static void CopySupport()
    {
        var text = $"PC健康モニター {ErrorLog.Version}\n{Environment.OSVersion.VersionString} / {(Environment.Is64BitOperatingSystem ? "64bit" : "32bit")}\n" +
                   $"ポータブル版: {(Paths.Portable ? "はい" : "いいえ")}\n設定と記録: {App.DataDir}\n\n--- エラーの記録 (新しいもの) ---\n" +
                   (ErrorLog.Tail() is { Length: > 0 } t ? t : "ありません");
        try { Clipboard.SetText(text); Ask.Info("サポート用の情報をコピーしました。メールなどに貼り付けて送ってください (送る前に内容を確かめられます)。"); }
        catch (Exception) { Ask.Info("クリップボードにコピーできませんでした。少し待ってからもう一度押してください。"); }
    }
}
