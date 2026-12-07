using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Power use, electricity cost, power history, per-app estimates and power plans.</summary>
public sealed class PowerPage : UserControl, IPage
{
    public string Title => "電力・電気代";
    public string Subtitle => "PC 全体の消費電力 (推定) と電気代、アプリごとの推定電力、電源プラン";

    private readonly TextBlock _now, _nowSub, _today, _todaySub, _month, _monthSub, _forecast, _forecastSub;
    private readonly BarChart _bars = new() { Height = 190, Color = Ui.YellowC, ShowStats = true, StatsSkipHighlight = true };
    private StatStrip _barsStats = null!;
    private readonly TextBlock _barsNote = B.T("", "Label", 11.5, wrap: true);
    private readonly StackPanel _apps = new();
    private readonly StackPanel _plans = new();
    private readonly TextBlock _planNote = B.T("", "Label", 11.5, wrap: true);
    private string _range = "day";
    private DateTime _lastBars = DateTime.MinValue;

    public PowerPage()
    {
        var s = App.Settings;
        Border Stat(string title, out TextBlock value, out TextBlock sub, Color c)
        {
            value = B.T("—", "Big", 24, new SolidColorBrush(c));
            sub = B.T("", "Label", 11.5, wrap: true);
            return B.Card(B.V(B.T(title, "Label", 12), value.Margin(0, 4, 0, 2), sub)).Margin(0, 0, 12, 12);
        }
        var stats = B.Uniform(4,
            Stat("いま", out _now, out _nowSub, Ui.YellowC),
            Stat("今日", out _today, out _todaySub, Ui.OrangeC),
            Stat("今月", out _month, out _monthSub, Ui.PinkC),
            Stat("今月の見込み", out _forecast, out _forecastSub, Ui.VioletC));

        // price
        var price = new TextBox { Style = B.S("Field"), Width = 80, Text = s.PricePerKwh.ToString("0.##", CultureInfo.InvariantCulture) };
        System.Windows.Automation.AutomationProperties.SetName(price, "電気代の単価");
        var priceMsg = B.T("", "Label", 11.5).Margin(10, 0, 0, 0);
        void SavePrice()
        {
            if (double.TryParse(price.Text.Replace("円", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && v < 500)
            {
                s.PricePerKwh = v;
                s.Save();
                priceMsg.Text = "保存しました";
                priceMsg.Foreground = Ui.OkB;
                OnTick();
                _lastBars = DateTime.MinValue;
            }
            else
            {
                priceMsg.Text = "1〜500 の数字で入れてください";
                priceMsg.Foreground = Ui.WarnB;
            }
        }
        price.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) SavePrice(); };
        var priceRow = B.H(B.T("電気代の単価", "Body", 13).With(t => t.VerticalAlignment = VerticalAlignment.Center), price.Margin(12, 0, 6, 0),
            B.T("円 / kWh", "Label", 12).With(t => t.VerticalAlignment = VerticalAlignment.Center),
            B.Btn("保存", SavePrice, "Btn").Margin(12, 0, 0, 0), priceMsg.With(t => t.VerticalAlignment = VerticalAlignment.Center));
        var priceCard = B.Card(B.V(priceRow,
            B.T("電力会社の明細にある「電力量料金」の単価です (目安: 31 円)。基本料金や再エネ賦課金は含みません。計算は推定の消費電力にもとづくので、実際の請求とは差があります。", "Label", 11.5, wrap: true).Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);

        // bars
        var chips = B.H();
        foreach (var (label, key) in new[] { ("今日 (1時間ごと)", "day"), ("7日", "week"), ("30日", "month"), ("12か月", "year") })
        {
            var rb = new RadioButton { Style = B.S("Chip"), Content = label, GroupName = "powerRange", IsChecked = key == _range };
            rb.Checked += (_, _) => { _range = key; _lastBars = DateTime.MinValue; UpdateBars(); };
            chips.Children.Add(rb);
        }
        _barsStats = new StatStrip(v => _bars.Format(v)).Track(_bars);
        var barsCard = B.Card(B.V(B.Cols("*,Auto", B.T("消費電力量のグラフ", "H2"), chips), _bars.Margin(0, 12, 0, 6), _barsNote, _barsStats)).Margin(0, 0, 12, 12);

        var appsCard = B.Card(B.V(
            B.T("アプリごとの推定消費電力", "H2"),
            B.T("CPU と GPU の使用率から割り振った推定です。アイドル時の電力はどのアプリにも数えていません。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 10),
            B.Cols("*,90,90,110", B.T("アプリ", "Label", 11.5), B.T("いま", "Label", 11.5).With(t => t.TextAlignment = TextAlignment.Right),
                B.T("今日", "Label", 11.5).With(t => t.TextAlignment = TextAlignment.Right), B.T("今日の電気代", "Label", 11.5).With(t => t.TextAlignment = TextAlignment.Right)),
            B.Divider().Margin(0, 6, 0, 4),
            _apps)).Margin(0, 0, 12, 12);

        var planCard = B.Card(B.V(B.T("電源プラン", "H2"),
            B.T("ワンクリックで切り替えます (管理者の許可は要りません)。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8),
            _plans, _planNote.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);

        Content = B.Scroll(B.V(stats, priceCard, barsCard, B.Cols("3*,2*", appsCard, planCard)));
        LoadPlans();
    }

    private void LoadPlans()
    {
        _plans.Children.Clear();
        var plans = PowerPlan.List();
        if (plans.Count == 0) { _plans.Children.Add(B.T("電源プランを読み取れませんでした", "Label", 12)); return; }
        foreach (var p in plans)
        {
            var rb = new RadioButton { Style = B.S("Chip"), GroupName = "plan", IsChecked = p.Active, Content = p.Name, Margin = new Thickness(0, 0, 0, 6) };
            System.Windows.Automation.AutomationProperties.SetName(rb, "電源プラン " + p.Name);
            var guid = p.Guid;
            rb.Checked += (_, _) =>
            {
                var before = PowerPlan.List().FirstOrDefault(x => x.Active);
                if (before?.Guid == guid) return;
                bool ok = PowerPlan.SetActive(guid);
                if (ok && before != null) ChangeLog.Add("powerplan", $"電源プランを「{p.Name}」に切り替え", $"前は「{before.Name}」", undo: before.Guid);
                _planNote.Text = ok ? $"「{p.Name}」に切り替えました。{PowerPlan.Note(guid)}" : "切り替えられませんでした";
                _planNote.Foreground = ok ? Ui.OkB : Ui.WarnB;
            };
            _plans.Children.Add(B.V(rb, B.T(PowerPlan.Note(p.Guid), "Label", 11, wrap: true).Margin(4, 0, 0, 8)));
        }
        var active = plans.FirstOrDefault(p => p.Active);
        if (active != null && string.IsNullOrEmpty(_planNote.Text)) _planNote.Text = $"いまのプラン: {active.Name}";
    }

    private static string Yen(double yen) => yen >= 100 ? $"{yen:#,0} 円" : $"{yen:0.0} 円";
    private static string Kwh(double wh) => wh >= 1000 ? $"{wh / 1000:0.00} kWh" : $"{wh:0} Wh";

    public void OnTick()
    {
        var hub = App.Hub;
        var pm = hub.Power;
        double price = App.Settings.PricePerKwh;
        if (pm.Current is { } p)
        {
            Glide.Text(_now, $"{p.Wall:0} W");
            _nowSub.Text = $"1時間あたり {Yen(p.Wall / 1000 * price)} ・ 今日の最大 {pm.PeakWall:0} W";
        }
        _today.Text = Yen(pm.TodayWh / 1000 * price);
        _todaySub.Text = $"{Kwh(pm.TodayWh)} 使いました";
        var days = Recorder.LoadEnergyDaysCached();
        var now = DateTime.Now;
        double monthWh = days.Where(kv => kv.Key.StartsWith(now.ToString("yyyy-MM")) && kv.Key != now.ToString("yyyy-MM-dd")).Sum(kv => kv.Value) + pm.TodayWh;
        int recorded = days.Keys.Count(k => k.StartsWith(now.ToString("yyyy-MM")) && k != now.ToString("yyyy-MM-dd")) + 1;
        _month.Text = Yen(monthWh / 1000 * price);
        _monthSub.Text = $"{Kwh(monthWh)} ({recorded} 日分の記録)";
        int dim = DateTime.DaysInMonth(now.Year, now.Month);
        double elapsed = (now.Day - 1) + now.TimeOfDay.TotalHours / 24;
        double perDay = recorded > 1 ? monthWh / Math.Max(0.5, recorded - 1 + now.TimeOfDay.TotalHours / 24) : pm.TodayWh / Math.Max(0.05, now.TimeOfDay.TotalHours / 24);
        double forecastWh = monthWh + perDay * Math.Max(0, dim - elapsed);
        _forecast.Text = Yen(forecastWh / 1000 * price);
        _forecastSub.Text = $"このペースで月末まで使うと {Kwh(forecastWh)}";

        if (DateTime.Now - _lastBars > TimeSpan.FromSeconds(30)) UpdateBars();
        UpdateApps();
    }

    private void UpdateBars()
    {
        _lastBars = DateTime.Now;
        double price = App.Settings.PricePerKwh;
        var now = DateTime.Now;
        var vals = new List<double>();
        var labels = new List<string>();
        var tips = new List<string>();
        string Tip(string when, double wh) => $"{when}  {Kwh(wh)} ・ {Yen(wh / 1000 * price)}";
        if (_range == "day")
        {
            var rows = Recorder.LoadDay(now.Date);
            for (int h = 0; h < 24; h++)
            {
                double wh = rows.Where(r => r.Time.Hour == h).Sum(r => r.Wall / 60.0);
                vals.Add(wh);
                labels.Add(h.ToString());
                tips.Add(Tip($"{h}時台", wh));
            }
            _bars.LabelEvery = 3;
            _bars.Highlight = now.Hour;
            _barsNote.Text = "1時間ごとの電力量 (Wh)。記録はアプリが動いている間だけ取れます。";
            _barsStats.SetSpan("記録のある時間 (いまの時間は途中なので除く)");
        }
        else if (_range is "week" or "month")
        {
            int n = _range == "week" ? 7 : 30;
            var days = Recorder.LoadEnergyDaysCached();
            for (int i = n - 1; i >= 0; i--)
            {
                var d = now.Date.AddDays(-i);
                double wh = i == 0 ? App.Hub.Power.TodayWh : days.GetValueOrDefault(d.ToString("yyyy-MM-dd"));
                vals.Add(wh);
                labels.Add(n == 7 ? d.ToString("M/d(ddd)", new CultureInfo("ja-JP")) : d.ToString("M/d"));
                tips.Add(Tip(d.ToString("M月d日(ddd)", new CultureInfo("ja-JP")), wh));
            }
            _bars.LabelEvery = n == 7 ? 1 : 5;
            _bars.Highlight = n - 1;
            _barsNote.Text = $"1日ごとの電力量。合計 {Kwh(vals.Sum())} ・ {Yen(vals.Sum() / 1000 * price)}";
            _barsStats.SetSpan("記録のある日 (今日は途中なので除く)");
        }
        else
        {
            var days = Recorder.LoadEnergyDaysCached();
            for (int i = 11; i >= 0; i--)
            {
                var m = new DateTime(now.Year, now.Month, 1).AddMonths(-i);
                string key = m.ToString("yyyy-MM");
                double wh = days.Where(kv => kv.Key.StartsWith(key) && kv.Key != now.ToString("yyyy-MM-dd")).Sum(kv => kv.Value) + (i == 0 ? App.Hub.Power.TodayWh : 0);
                vals.Add(wh);
                labels.Add(m.Month + "月");
                tips.Add(Tip($"{m:yyyy}年{m.Month}月", wh));
            }
            _bars.LabelEvery = 1;
            _bars.Highlight = 11;
            _barsNote.Text = "1か月ごとの電力量。記録を始めた月より前は 0 です。";
            _barsStats.SetSpan("記録のある月 (今月は途中なので除く)");
        }
        _bars.Format = v => v >= 1000 ? $"{v / 1000:0.0} kWh" : $"{v:0} Wh";
        _bars.SetData(vals.ToArray(), labels.ToArray(), tips.ToArray());
    }

    private void UpdateApps()
    {
        double price = App.Settings.PricePerKwh;
        var rec = App.Hub.Recorder;
        var today = rec.TodayApps.ToDictionary(a => a.Name);
        var names = rec.AppWatts.Take(12).Select(a => a.Name)
            .Concat(today.Values.OrderByDescending(a => a.Wh).Take(12).Select(a => a.Name)).Distinct().Take(14).ToList();
        var now = rec.AppWatts.ToDictionary(a => a.Name, a => a.W);
        double maxW = Math.Max(1, now.Values.DefaultIfEmpty(0).Max());
        _apps.Children.Clear();
        foreach (var n in names.OrderByDescending(n => now.GetValueOrDefault(n)).ThenByDescending(n => today.GetValueOrDefault(n)?.Wh ?? 0))
        {
            double w = now.GetValueOrDefault(n), wh = today.GetValueOrDefault(n)?.Wh ?? 0;
            var bar = new BarMeter { Height = 4, Value = w / maxW, StartColor = Ui.YellowC, EndColor = Ui.OrangeC, Margin = new Thickness(0, 3, 12, 0) };
            _apps.Children.Add(B.Cols("*,90,90,110",
                B.V(B.T(n, "Body", 12.5), bar),
                B.T($"{w:0.0} W", "Body", 12.5).With(t => t.TextAlignment = TextAlignment.Right),
                B.T(wh >= 1000 ? $"{wh / 1000:0.00} kWh" : $"{wh:0.0} Wh", "Body", 12.5).With(t => t.TextAlignment = TextAlignment.Right),
                B.T(Yen(wh / 1000 * price), "Body", 12.5).With(t => t.TextAlignment = TextAlignment.Right)).Margin(0, 4, 0, 4));
        }
        if (names.Count == 0) _apps.Children.Add(B.T("計測中です…", "Label", 12));
    }

    public void OnSlow() => LoadPlans();
}
