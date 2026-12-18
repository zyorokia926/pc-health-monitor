using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>
/// Fan names and speeds, and how each fan is driven (the BIOS / a fixed percent / a temperature curve).
/// The motherboard's fans go through the fan agent (Core/FanAgent.cs, installed once with UAC); without it
/// only the GPU fan's percent from the usual sampling is shown.
/// </summary>
public sealed class FansPage : UserControl, IPage
{
    public string Title => "ファン";
    public string Subtitle => "ファンの名前と回転数を見て、回り方 (自動・固定・温度で変える) を調整します";

    private static Settings S => App.Settings;
    private readonly StackPanel _list = Kit.Holder("読み込み中…"), _idle = new(), _temps = new(), _agent = new(), _asus = new();
    private readonly Border _idleCard, _asusCard;
    private readonly Dictionary<string, Row> _rows = new();
    private readonly HashSet<string> _spun = new();
    private string _shape = "", _agentKey = "", _asusKey = "";
    private bool _busy, _showIdle;

    private sealed class Row
    {
        public required TextBlock Rpm, Out, State;
        public required BarMeter Bar;
    }

    public FansPage()
    {
        var left = B.V(
            Kit.Section("ファン", "名前は自由に変えられます。どの端子のファンかわからないときは「確かめる」で6秒だけ全開にすると、音でわかります", _list),
            _idleCard = Kit.Section("回っていない端子", "ファンがつながっていないか、止まっている端子です", _idle));
        var right = B.V(
            Kit.Section("温度", null, _temps),
            Kit.Section("ファンの裏方", "マザーボードのファンの読み取りと調整は、管理者の権限で動く裏方が行います", _agent),
            _asusCard = Kit.Section("ASUS のファン制御", "Armoury Crate / AI Suite のファン制御 (AsusFanControlService)", _asus));
        _idleCard.Visibility = Visibility.Collapsed;
        _asusCard.Visibility = Fans.AsusPresent ? Visibility.Visible : Visibility.Collapsed;
        Content = B.Scroll(B.Cols("3*,2*", left, right));
        _ = Refresh();
    }

    public void OnTick()
    {
        if (!_busy) _ = Refresh();
    }

    public void OnSlow() { }

    private async Task Refresh()
    {
        _busy = true;
        try
        {
            var st = await Fans.Status();
            ShowAgent(st);
            ShowAsus(st);
            ShowTemps(st);
            ShowFans(st);
        }
        catch (Exception ex) { ErrorLog.Write("fans page", ex); }
        finally { _busy = false; }
    }

    // ---------------------------------------------------------------- the agent

    private void ShowAgent(FanStatus? st)
    {
        string key = $"{Fans.Installed}|{st != null}|{st?.Version}|{st?.Chip}|{st?.Error}";
        if (key == _agentKey) return;
        _agentKey = key;
        var items = new List<UIElement>();
        if (st == null && !Fans.Installed)
        {
            items.Add(Kit.Note("CPU やケースのファン (マザーボードにつながっているもの) は、管理者の権限がないと読めません。初回だけ Windows の許可 (UAC) を求めて、SYSTEM で動く小さな裏方を入れます。裏方は PC の起動時に自動で動き、アプリを閉じても設定どおりにファンを回し続けます。"));
            items.Add(Kit.Note("安全のため: 20% より下げません。CPU が 90°C・GPU が 87°C になったら、調整中のファンを全開にします。裏方が止まったときは BIOS の設定に戻ります。"));
            items.Add(Kit.Buttons(Kit.Act("裏方を入れる", Install, "\uE7EF")));
        }
        else if (st == null)
        {
            items.Add(Kit.Issue(Level.Warn, "裏方が応答しません", "起動中か、止まっています。入れ直すと直ることがあります"));
            items.Add(Kit.Buttons(Kit.Act("入れ直す", Install, "\uE72C"), Kit.Act("削除する", Uninstall, "\uE74D", "GhostBtn")));
        }
        else
        {
            items.Add(Kit.Line("状態", "動いています", Ui.OkB));
            if (st.Board.Length > 0) items.Add(Kit.Line("マザーボード", st.Board));
            items.Add(Kit.Line("ファンのチップ", st.Chip.Length > 0 ? st.Chip : "見つかりません"));
            if (st.Chip.Length == 0 || st.Error != null)
                items.Add(Kit.Note("マザーボードのチップを読めませんでした。チップを読むには PawnIO ドライバー (pawnio.eu) が要ります。GPU のファンは読めます。"));
            if (st.Version != Fans.AppVersion)
                items.Add(Kit.Issue(Level.Info, "裏方がアプリと違う版です", $"裏方 {st.Version} / アプリ {Fans.AppVersion}。「入れ直す」で同じ版にそろいます"));
            items.Add(Kit.Buttons(Kit.Act("入れ直す", Install, "\uE72C", "GhostBtn"), Kit.Act("削除する", Uninstall, "\uE74D", "GhostBtn")));
        }
        Kit.Fill(_agent, items);
    }

    private async Task Install()
    {
        var (_, msg) = await Fans.Install();
        Ask.Info(msg);
        _agentKey = _asusKey = _shape = "";
        await Refresh();
    }

    private async Task Uninstall()
    {
        if (!Ask.Yes("ファンの裏方を削除します。調整していたファンは BIOS の設定に戻ります。本ソフトが止めた ASUS のファン制御は元に戻します。\n\n削除しますか?")) return;
        var (_, msg) = await Fans.Uninstall();
        Ask.Info(msg);
        _agentKey = _asusKey = _shape = "";
        await Refresh();
    }

    // ---------------------------------------------------------------- ASUS

    private void ShowAsus(FanStatus? st)
    {
        if (!Fans.AsusPresent) return;
        bool running = Fans.AsusRunning, ours = st?.AsusStoppedByUs == true;
        string key = $"{running}|{ours}|{st != null}";
        if (key == _asusKey) return;
        _asusKey = key;
        var items = new List<UIElement>();
        if (running)
        {
            items.Add(Kit.Issue(Level.Warn, "ASUS のファン制御が動いています", "本ソフトでファンを調整すると ASUS の制御と取り合いになり、回転数がふらつきます。本ソフトで調整するときは止めてください"));
            if (st == null) items.Add(Kit.Note("止めるには、先に「ファンの裏方」を入れてください"));
            else items.Add(Kit.Buttons(Kit.Act("ASUS のファン制御を止める", StopAsus, "\uE71A", "DangerBtn")));
        }
        else if (ours)
        {
            items.Add(Kit.Line("状態", "本ソフトが止めています", Ui.WarnB));
            items.Add(Kit.Note("Armoury Crate のファンの設定 (Fan Xpert) は、元に戻すまで使えません"));
            items.Add(Kit.Buttons(Kit.Act("元に戻す", () => AsusSwitch(false), "\uE7A7")));
        }
        else items.Add(Kit.Line("状態", "止まっています"));
        Kit.Fill(_asus, items);
    }

    private async Task StopAsus()
    {
        if (!Ask.Yes("ASUS のファン制御サービス (AsusFanControlService) を止めて、自動では起動しないようにします。\n\nArmoury Crate のファンの設定 (Fan Xpert) は使えなくなります。「元に戻す」でいつでも戻せます。\n\n止めますか?", warn: true)) return;
        await AsusSwitch(true);
    }

    private async Task AsusSwitch(bool stop)
    {
        if (await Fans.Asus(stop) == null) { Ask.Info("裏方に届きませんでした"); return; }
        // the agent works on it in the background: wait until the service has changed (about 10 seconds at most)
        for (int i = 0; i < 30 && Fans.AsusRunning == stop; i++) await Task.Delay(500);
        await Task.Delay(500);
        _asusKey = "";
        await Refresh();
    }

    // ---------------------------------------------------------------- temperatures

    private void ShowTemps(FanStatus? st)
    {
        double? cpu = st?.CpuTemp, gpu = st?.GpuTemp ?? App.Hub.Last?.Gpu?.Temp;
        var items = new List<UIElement>
        {
            Kit.Line("CPU", cpu is double c ? $"{c:0} °C" : "— (裏方を入れると読めます)", cpu is double c1 ? Ui.HeatText(c1, 80, 90) : null),
            Kit.Line("GPU", gpu is double g ? $"{g:0} °C" : "—", gpu is double g1 ? Ui.HeatText(g1, 78, 87) : null),
        };
        if (st?.Emergency == true) items.Insert(0, Kit.Issue(Level.Bad, "熱くなりすぎたので、調整中のファンを全開にしています", "CPU が 80°C・GPU が 77°C より下がると、元の調整に戻ります"));
        Kit.Fill(_temps, items);
    }

    // ---------------------------------------------------------------- fans

    private static string DefaultName(FanInfo f)
    {
        var m = Regex.Match(f.Name, @"^(GPU )?Fan #?(\d+)$", RegexOptions.IgnoreCase);
        if (!m.Success) return f.Name;
        return (m.Groups[1].Success ? "GPU ファン " : "ファン ") + m.Groups[2].Value;
    }

    private static string NameOf(FanInfo f) => S.FanNames.TryGetValue(f.Id, out var n) && n.Length > 0 ? n : DefaultName(f);

    private bool Shown(FanInfo f) => f.Group == "gpu" || _spun.Contains(f.Id) || f.Setting.Mode != "auto";

    private void ShowFans(FanStatus? st)
    {
        if (st == null)
        {
            _shape = "";
            _rows.Clear();
            _idleCard.Visibility = Visibility.Collapsed;
            var items = new List<UIElement>();
            if (App.Hub.Last?.Gpu?.Fan is double f) items.Add(Kit.Line("GPU ファン", f == 0 ? "0% (静音のため停止中)" : $"{f:0}%"));
            items.Add(Kit.Note("CPU やケースのファンを見て調整するには、右の「ファンの裏方」を入れてください"));
            Kit.Fill(_list, items);
            return;
        }
        foreach (var f in st.Fans) if (f.Rpm > 0) _spun.Add(f.Id);
        string shape = _showIdle + "|" + string.Join("|", st.Fans.Select(f =>
            $"{f.Id}:{Shown(f)}:{f.Controllable}:{f.Setting.Mode}:{f.Setting.Percent}:{f.Setting.Source}:{string.Join(",", f.Setting.Points.Select(p => p[0] + "/" + p[1]))}:{NameOf(f)}"));
        if (shape != _shape)
        {
            _shape = shape;
            _rows.Clear();
            var shown = st.Fans.Where(Shown).OrderBy(f => f.Group == "gpu").ThenBy(f => f.Index).ToList();
            var idle = st.Fans.Where(f => !Shown(f)).OrderBy(f => f.Index).ToList();
            Kit.Fill(_list, Separated(shown.Select(Build)), "回っているファンが見つかりません");
            _idleCard.Visibility = idle.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var idleItems = new List<UIElement>();
            if (_showIdle) idleItems.AddRange(Separated(idle.Select(Build)));
            else idleItems.Add(Kit.Note($"{idle.Count} 個: " + string.Join("、", idle.Select(NameOf))));
            idleItems.Add(Kit.Buttons(Kit.Small(_showIdle ? "隠す" : "表示して調整する", () => { _showIdle = !_showIdle; _shape = ""; ShowFans(st); })));
            Kit.Fill(_idle, idleItems);
        }
        foreach (var f in st.Fans)
            if (_rows.TryGetValue(f.Id, out var r)) Update(r, f, st);
    }

    private static IEnumerable<UIElement> Separated(IEnumerable<UIElement> rows)
    {
        bool first = true;
        foreach (var r in rows)
        {
            if (!first) yield return B.Divider();
            first = false;
            yield return r;
        }
    }

    private static void Update(Row r, FanInfo f, FanStatus st)
    {
        r.Rpm.Text = f.Rpm is double rpm ? $"{rpm:0} rpm" : "—";
        r.Out.Text = f.Percent is double p ? $"出力 {p:0}%" : "";
        r.Bar.Value = Math.Clamp((f.Percent ?? 0) / 100.0, 0, 1);
        double? t = f.Setting.Source == "gpu" ? st.GpuTemp : st.CpuTemp;
        r.State.Text = f.Testing ? "確かめ中 (6秒だけ全開)"
            : st.Emergency && f.Driven ? "熱いので全開にしています"
            : !f.Controllable ? "回転数を読むだけの端子です"
            : f.Setting.Mode == "fixed" ? $"固定 {f.Setting.Percent:0}% で回しています"
            : f.Setting.Mode == "curve" ? (t is double tv ? $"{(f.Setting.Source == "gpu" ? "GPU" : "CPU")} {tv:0}°C に合わせて回しています (目安 {Math.Max(f.Min, FanSetting.Curve(f.Setting.Points, tv)):0}%)" : "温度を読めないので全開にしています")
            : f.Group == "gpu" && f.Rpm == 0 ? "自動 (静音のため停止中)"
            : "自動 (BIOS に任せています)";
    }

    private UIElement Build(FanInfo f)
    {
        var row = new Row
        {
            Rpm = B.T("—", "Body", 20, bold: true).With(t => t.HorizontalAlignment = HorizontalAlignment.Right),
            Out = B.T("", "Label", 12).With(t => t.HorizontalAlignment = HorizontalAlignment.Right),
            State = B.T("", "Label", 12, wrap: true),
            Bar = new BarMeter { Height = 6, Value = 0, StartColor = Ui.CyanC, EndColor = Ui.VioletC, Margin = new Thickness(0, 6, 0, 4) },
        };
        _rows[f.Id] = row;
        var title = B.H(B.T(NameOf(f), "Body", 15, bold: true), B.Pill(f.Group == "gpu" ? "GPU" : "マザーボード", B.Br("Dim")).Margin(8, 0, 0, 0));
        var v = B.V(B.Cols("*,Auto", B.V(title, row.State.Margin(0, 2, 0, 0)), B.V(row.Rpm, row.Out)), row.Bar);

        // renaming
        var nameField = Kit.Field(NameOf(f), 200, "ファンの名前");
        var rename = B.H(nameField,
            Kit.Small("保存", () => { var n = nameField.Text.Trim(); if (n.Length == 0 || n == DefaultName(f)) S.FanNames.Remove(f.Id); else S.FanNames[f.Id] = n; S.Save(); _shape = ""; }).Margin(8, 0, 0, 0),
            Kit.Small("元の名前", () => { S.FanNames.Remove(f.Id); S.Save(); _shape = ""; }).Margin(6, 0, 0, 0)).Margin(0, 6, 0, 0);
        rename.Visibility = Visibility.Collapsed;

        if (f.Controllable)
        {
            v.Children.Add(Kit.Choice<string>(null, new[] { ("自動 (BIOS に任せる)", "auto"), ("固定", "fixed"), ("温度で変える", "curve") }, f.Setting.Mode,
                m => Send(f, s => s.Mode = m)));
            if (f.Setting.Mode == "fixed")
            {
                int lo = (int)Math.Ceiling(f.Min / 10.0) * 10;
                var steps = Enumerable.Range(0, 11).Select(i => i * 10).Where(p => p >= lo && p <= f.Max).Select(p => ($"{p}%", (double)p)).ToList();
                if (f.Min < lo) steps.Insert(0, ($"{f.Min:0}%", f.Min));
                double cur = steps.Select(x => x.Item2).OrderBy(x => Math.Abs(x - f.Setting.Percent)).First();
                v.Children.Add(Kit.Choice("回す強さ", steps.ToArray(), cur, p => Send(f, s => { s.Mode = "fixed"; s.Percent = p; })));
            }
            else if (f.Setting.Mode == "curve") v.Children.Add(CurveEditor(f));
            v.Children.Add(Kit.Buttons(
                Kit.Small("確かめる (6秒だけ全開)", async () => { if (await Fans.Test(f.Id) == null) Ask.Info("裏方に届きませんでした"); }),
                Kit.Small("名前を変える", () => rename.Visibility = rename.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible)));
        }
        else v.Children.Add(Kit.Buttons(Kit.Small("名前を変える", () => rename.Visibility = rename.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible)));
        v.Children.Add(rename);
        return v;
    }

    private UIElement CurveEditor(FanInfo f)
    {
        var pts = f.Setting.Points.Count >= 2 ? f.Setting.Points : FanSetting.DefaultPoints();
        while (pts.Count < 4) pts.Add(new[] { pts[^1][0] + 5, 100.0 });
        var temps = new List<TextBox>();
        var pcts = new List<TextBox>();
        var grid = B.V();
        for (int i = 0; i < 4; i++)
        {
            var t = Kit.Field(pts[i][0].ToString("0"), 80, $"点{i + 1} の温度");
            var p = Kit.Field(pts[i][1].ToString("0"), 80, $"点{i + 1} の強さ");
            temps.Add(t);
            pcts.Add(p);
            grid.Children.Add(B.H(
                B.T($"{i + 1}.", "Label", 12).With(x => { x.Width = 22; x.VerticalAlignment = VerticalAlignment.Center; }),
                t, B.T("°C のとき", "Body", 12.5).With(x => { x.VerticalAlignment = VerticalAlignment.Center; x.Margin = new Thickness(6, 0, 10, 0); }),
                p, B.T("%", "Body", 12.5).With(x => { x.VerticalAlignment = VerticalAlignment.Center; x.Margin = new Thickness(6, 0, 0, 0); })).Margin(0, 3, 0, 3));
        }
        var apply = Kit.Act("このカーブにする", async () =>
        {
            var list = new List<double[]>();
            for (int i = 0; i < 4; i++)
            {
                if (!double.TryParse(temps[i].Text, out var tv) || !double.TryParse(pcts[i].Text, out var pv) || tv < 0 || tv > 110 || pv < 0 || pv > 100)
                {
                    Ask.Info($"{i + 1} 行目の数字を確かめてください (温度 0〜110°C、強さ 0〜100%)");
                    return;
                }
                list.Add(new[] { tv, pv });
            }
            for (int i = 1; i < 4; i++)
                if (list[i][0] <= list[i - 1][0]) { Ask.Info("温度は上の行から順に高くしてください"); return; }
            await SendAsync(f, s => { s.Mode = "curve"; s.Points = list; });
        }, "\uE73E");
        return B.V(
            Kit.Choice("合わせる温度", new[] { ("CPU", "cpu"), ("GPU", "gpu") }, f.Setting.Source, src => Send(f, s => s.Source = src)),
            B.T("温度と強さ (間の温度は、前後の点を線でつないだ値になります)", "Body", 13).Margin(0, 8, 0, 2),
            grid,
            Kit.Note($"{f.Min:0}% より低い値は {f.Min:0}% で回します。下がるときは 1 秒に 2% ずつゆっくり下げます。"),
            Kit.Buttons(apply)).Margin(0, 4, 0, 0);
    }

    private void Send(FanInfo f, Action<FanSetting> change) => _ = SendAsync(f, change);

    private async Task SendAsync(FanInfo f, Action<FanSetting> change)
    {
        var s = f.Setting.Copy();
        change(s);
        var r = await Fans.Set(f.Id, s);
        if (r == null) Ask.Info("裏方に届きませんでした");
        else if (!r.Ok) Ask.Info(r.Message ?? "変えられませんでした");
        _shape = "";
        if (!_busy) await Refresh();
    }
}
