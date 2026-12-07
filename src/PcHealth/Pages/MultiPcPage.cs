using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Other PCs at home that run this app, and a read-only page for a phone.</summary>
public sealed class MultiPcPage : UserControl, IPage
{
    public string Title => "ほかの PC";
    public string Subtitle => "家のほかの PC の状態をまとめて見る・スマホのブラウザーで見る";

    private static Settings S => App.Settings;
    private readonly StackPanel _list = Kit.Holder("「探す」を押すと、同じネットワークでこのアプリを動かしている PC を探します"), _web = new();
    private bool _first = true;

    public MultiPcPage()
    {
        var key = Kit.Field(S.LanKey, 160, "合言葉");
        key.LostFocus += (_, _) => { S.LanKey = key.Text.Trim(); S.Save(); };
        var port = Kit.Field(S.WebPort.ToString(), 70, "ポート番号");
        port.LostFocus += (_, _) =>
        {
            if (int.TryParse(port.Text, out int p) && p is >= 1024 and <= 65535) { if (p != S.WebPort) { S.WebPort = p; S.Save(); App.Hub.Web.Apply(); ShowWeb(); } }
            else port.Text = S.WebPort.ToString();
        };

        var left = B.V(
            Kit.Section("家の PC", "ほかの PC でもこのアプリを動かし、下の「この PC の状態を知らせる」をオンにして同じ合言葉にすると、ここに並びます", _list,
                Kit.Buttons(Kit.Act("探す", Discover, ""))),
            Kit.Section("この PC を知らせる", "同じネットワーク (家の Wi-Fi・LAN) の中だけで、点数・温度・使用率・空き容量を知らせます。ファイルや操作はできません",
                Kit.Switch("この PC の状態を知らせる", "オンにすると、最初に Windows ファイアウォールの許可を聞かれることがあります (「プライベート ネットワーク」だけ許可してください)", S.ShareOnLan,
                    v => { S.ShareOnLan = v; App.Hub.Peers.Apply(); }),
                Kit.Labeled("合言葉", key, "(同じ合言葉の PC どうしだけで見えます。空でも使えます)")));
        var right = B.V(
            Kit.Section("スマホで見る", "同じ Wi-Fi のスマホのブラウザーで、この PC の状態を見られます (見るだけで、操作はできません)", _web,
                Kit.Switch("スマホ用のページを出す", "オンにすると、最初に Windows ファイアウォールの許可を聞かれることがあります", S.WebView,
                    v => { S.WebView = v; App.Hub.Web.Apply(); ShowWeb(); }),
                Kit.Labeled("ポート番号", port),
                Kit.Buttons(
                    B.Btn("アドレスをコピー", () => { try { Clipboard.SetText(App.Hub.Web.Url); } catch (Exception) { } }, "GhostBtn", ""),
                    B.Btn("この PC で開いてみる", () => Ask.Open(App.Hub.Web.Url), "GhostBtn", ""),
                    B.Btn("鍵を作りなおす", () =>
                    {
                        if (!Ask.Yes("アドレスの最後の鍵 (k=…) を新しくします。前のアドレスでは見られなくなります。進めますか?")) return;
                        S.WebToken = Guid.NewGuid().ToString("N")[..12];
                        S.Save();
                        ShowWeb();
                    }, "GhostBtn", ""))));
        Content = Kit.TwoColumns(left, right);
        ShowWeb();
    }

    public void OnTick() { }

    public void OnSlow()
    {
        if (_first) { _first = false; if (S.ShareOnLan || App.Hub.Peers.Found.Count > 0) _ = Discover(); }
    }

    private async Task Discover()
    {
        var list = await App.Hub.Peers.Discover();
        // this PC answers too when sharing is on; it goes first
        Kit.Fill(_list, list.OrderBy(p => p.Host != Environment.MachineName).Select(Card),
            S.ShareOnLan ? "ほかの PC は見つかりませんでした" : "見つかりませんでした。この PC も知らせるときは、左下のスイッチをオンにしてください");
    }

    private static UIElement Card(PcSummary p)
    {
        var lv = (Level)p.Level;
        var color = lv switch { Level.Bad => Ui.BadB, Level.Warn => Ui.WarnB, _ => Ui.OkB };
        var head = B.Cols("*,Auto",
            B.V(B.T(p.Host + (p.Host == Environment.MachineName ? " (この PC)" : ""), "Body", 14, bold: true), B.T($"{p.Address} ・ {Kit.Ago(p.Time)} 時点 ・ 起動から {p.UptimeHours:0} 時間", "Label", 11)),
            B.T($"{p.Score}", "Big", 28, color).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        var v = B.V(head,
            Kit.Line("状態", p.Label, color),
            Kit.Line("CPU / メモリ / GPU", $"{p.Cpu:0}% / {p.Mem:0}% / {(p.Gpu is double g ? g.ToString("0") + "%" : "—")}"),
            Kit.Line("温度 (GPU / マザーボード / SSD)", $"{T(p.GpuTemp)} / {T(p.Board)} / {T(p.Ssd)}"),
            Kit.Line("C: の空き", $"{p.FreeC:0}%", p.FreeC < 10 ? Ui.WarnB : null));
        if (p.Watts is double w) v.Children.Add(Kit.Line("消費電力", $"{w:0} W"));
        foreach (var pr in p.Problems.Take(5)) v.Children.Add(Kit.Note("・" + pr, Ui.WarnB));
        if (p.Unread > 0) v.Children.Add(Kit.Note($"未読のお知らせ {p.Unread} 件"));
        return B.Card(v, 14).Margin(0, 6, 0, 0);
    }

    private static string T(double? v) => v is double d ? $"{d:0} °C" : "—";

    private void ShowWeb()
    {
        var w = App.Hub.Web;
        if (!S.WebView) { Kit.Fill(_web, Kit.Note("いまはオフです")); return; }
        if (w.Error != null) { Kit.Fill(_web, Kit.Issue(Level.Warn, "ページを出せませんでした", $"ポート {S.WebPort} がほかのアプリに使われているかもしれません。別の番号にしてください。\n{w.Error}")); return; }
        Kit.Fill(_web,
            Kit.Issue(Level.Ok, "スマホのブラウザーで、次のアドレスを開いてください", ""),
            B.T(w.Url, "Body", 14, bold: true, wrap: true).With(t => { t.Margin = new Thickness(0, 4, 0, 4); }),
            Kit.Note("アドレスの最後の鍵を知らない人は見られません。アドレスを人に教えないでください。家の外 (モバイル回線) からは見られません"));
    }
}
