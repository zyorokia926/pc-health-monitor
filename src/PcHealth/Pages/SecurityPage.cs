using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Encryption and its key, open ports, what changed on the system, unsigned programs, Wi-Fi and VPN.</summary>
public sealed class SecurityPage : UserControl, IPage
{
    public string Title => "セキュリティ";
    public string Subtitle => "暗号化・開いているポート・システムの変化・署名・Wi-Fi・VPN";

    private readonly StackPanel _crypt = Kit.Holder("読み込み中…"), _key = new(), _ports = new(), _upnp = new(), _changes = new(), _sign = Kit.Holder("「調べる」を押すと、スタートアップと常駐アプリの署名を確かめます"),
        _wifi = Kit.Holder("読み込み中…"), _vpn = new();
    private readonly TextBlock _changeState = Kit.Note("");
    private readonly TextBlock _ip = Kit.Note("");
    private bool _loaded;
    private int _tick;

    public SecurityPage()
    {
        var left = B.V(
            Kit.Section("ドライブの暗号化 (BitLocker / デバイスの暗号化)", "PC をなくしたり盗まれたりしても、中のデータを読まれないようにする仕組みです", _crypt),
            Kit.Section("回復キー", "暗号化したドライブは、修理や BIOS 更新のあとに 48 桁の「回復キー」を聞かれることがあります。なくすとデータを取り出せません", _key),
            Kit.Section("外から入れる開いたポート", "この PC で、ほかの機器からの接続を待っているアプリ。黄色はWindows 以外のアプリが全部の通信口で待っているもの", _ports),
            Kit.Section("ルーターで開けているポート (UPnP)", "アプリがルーターに頼んで、インターネットから直接入れるようにしている穴です", _upnp,
                Kit.Buttons(Kit.Act("ルーターに聞く", LoadUpnp, ""))));
        var right = B.V(
            Kit.Section("システムの変化", "新しく入ったアプリ・サービス・タスク、hosts ファイル・DNS の書き換え、管理者の追加を30分ごとに見張ります", _changeState,
                Kit.Switch("変化を見張って知らせる", null, App.Settings.WatchSystemChanges, v => App.Settings.WatchSystemChanges = v),
                Kit.Buttons(Kit.Act("今すぐ確かめる", async () => { var c = await SystemWatch.Check(); _changeState.Text = c.Count == 0 ? "前回から変わったところはありません" : $"{c.Count} 件の変化がありました"; ShowChanges(); }, "")),
                _changes),
            Kit.Section("署名のない常駐アプリ", "発行元の電子署名がないプログラムは、作った人を確かめられません。知らないものは調べてから使ってください", _sign,
                Kit.Buttons(Kit.Act("調べる", LoadSign, ""))),
            Kit.Section("Wi-Fi の安全性", null, _wifi),
            Kit.Section("VPN と漏れ", "VPN を使っているとき、DNS や IPv6 の通信が VPN の外に出ていないかを見ます", _vpn,
                Kit.Buttons(Kit.Act("外から見えている IP アドレスを確かめる", async () => { var ip = await Vpn.PublicIp(); _ip.Text = ip != null ? $"インターネットからは {ip} に見えています (api.ipify.org に問い合わせました)" : "確かめられませんでした"; }, "")), _ip));
        Content = Kit.TwoColumns(left, right);
        ShowKey();
        ShowChanges();
    }

    public void OnTick()
    {
        if (_tick++ % 10 == 0) ShowPorts();
    }

    public void OnSlow()
    {
        ShowChanges();
        if (_loaded) return;
        _loaded = true;
        _ = Load();
    }

    private async Task Load()
    {
        var drives = await Encryption.Read();
        Kit.Fill(_crypt, drives.Select(d => Kit.Issue(d.Level, $"{d.Drive}  {d.Text}", d.State == 2 ? "設定 → プライバシーとセキュリティ → デバイスの暗号化 (Home)、または コントロールパネル → BitLocker (Pro) でオンにできます" : "")), "読み取れませんでした");
        ShowKey(drives.Any(d => d.State is 1 or 3 or 5 or 6));
        var wifi = await WifiSec.Read();
        if (wifi == null) Kit.Fill(_wifi, Kit.Note("Wi-Fi にはつながっていません (有線 LAN)"));
        else Kit.Fill(_wifi, Kit.Issue(wifi.Level, $"{wifi.Ssid}: {wifi.Auth} / {wifi.Cipher}", wifi.Advice), Kit.Line("ネットワークの種類", wifi.Category));
        var vpn = Vpn.Read();
        Kit.Fill(_vpn, new UIElement[] { Kit.Issue(vpn.On ? vpn.Level : Level.Info, vpn.On ? "VPN がつながっています" : "VPN はつながっていません", string.Join("\n", vpn.Adapters.Concat(vpn.Notes))) });
    }

    private void ShowKey(bool? encrypted = null)
    {
        var items = new List<UIElement>();
        var ev = Encryption.KeyBackups();
        if (ev.Count > 0) items.Add(Kit.Issue(Level.Ok, $"回復キーは {ev[0].Time:yyyy/M/d} に保存されています", EventReader.FirstLine(ev[0].Message, 200)));
        else if (App.Settings.RecoveryKeySaved is DateTime d) items.Add(Kit.Issue(Level.Ok, $"{d:yyyy/M/d} に「保存した」と記録しました", "保存した場所を忘れないようにしてください"));
        else if (encrypted == true) items.Add(Kit.Issue(Level.Warn, "回復キーを保存した記録が見つかりません", "Microsoft アカウントに保存されているか確かめるか、表示して紙に書き写すか印刷して、PC とは別の場所に保管してください"));
        else items.Add(Kit.Note("暗号化を使っていなければ、回復キーは要りません"));
        items.Add(Kit.Buttons(
            B.Btn("Microsoft アカウントで確かめる", () => Ask.Open(Encryption.AccountKeysUrl), "Btn", ""),
            Kit.Act("この PC で表示する (管理者)", async () =>
            {
                if (!Ask.Yes("回復キーを画面に表示します。周りに人がいないことを確かめてください。表示したキーは保存されません。")) return;
                var r = await Encryption.ShowKeys();
                if (r != null) Ask.Info(r);
            }, ""),
            B.Btn("保存した", () => { App.Settings.RecoveryKeySaved = DateTime.Now; App.Settings.Save(); ShowKey(encrypted); }, "GhostBtn", "")));
        Kit.Fill(_key, items);
    }

    private void ShowPorts()
    {
        var ports = Ports.Listening(App.Hub.Conns, App.Hub.Last);
        var items = ports.Take(40).Select(p => (UIElement)Kit.Line($"{p.Proto} {p.Port}  {p.App}", (p.Service.Length > 0 ? p.Service + " ・ " : "") + (p.AllInterfaces ? "すべての通信口" : p.Address), p.Level == Level.Warn ? Ui.WarnB : null)).ToList();
        if (ports.Count > 0) items.Insert(0, Kit.Note($"{ports.Count} 個。Windows ファイアウォールがオンなら、許可していないものは外から入れません"));
        Kit.Fill(_ports, items, "外から入れるポートはありません");
    }

    private async Task LoadUpnp()
    {
        var r = await Router.Read();
        if (r.Error != null && r.Maps.Count == 0) { Kit.Fill(_upnp, Kit.Note(r.Error)); return; }
        var items = r.Maps.Select(m => (UIElement)Kit.Line($"{m.Proto} {m.External} → {m.Internal}:{m.InternalPort}", m.Description + (m.Enabled ? "" : " (無効)"), Ui.WarnB)).ToList();
        if (items.Count > 0) items.Insert(0, Kit.Note("ゲームやビデオ通話のアプリが開けることが多いです。心当たりがないもの、使い終わったものはルーターの設定で UPnP をオフにすると閉じます"));
        Kit.Fill(_upnp, items, $"ルーター ({r.Maker} {r.Model}) で開けているポートはありません");
    }

    private void ShowChanges()
    {
        var log = SystemWatch.Log.Take(40).ToList();
        if (SystemWatch.LastCheck is DateTime t && _changeState.Text.Length == 0) _changeState.Text = $"最後に確かめた時刻: {t:H:mm}";
        Kit.Fill(_changes, log.Select(c => Kit.Line($"{Kit.Ago(c.Time)}  {SystemWatch.KindName(c.Kind)}", (c.Added ? "+ " : "− ") + c.Name, c.Kind is "admin" or "hosts" or "dns" ? Ui.WarnB : null)), "まだ変化の記録はありません (起動してから30分後に最初の確認をします)");
    }

    private async Task LoadSign()
    {
        Kit.Fill(_sign, Kit.Note("調べています…"));
        var list = await Signatures.Check(App.Hub.Last);
        var bad = list.Where(x => x.Status != "Valid").ToList();
        var items = bad.Select(x => (UIElement)B.Cols("*,Auto", Kit.Issue(x.Status is "HashMismatch" ? Level.Bad : Level.Warn, $"{x.Name}  ({x.Where})", $"{Signatures.StatusText(x.Status)}\n{x.Path}"),
            Kit.Small("場所", () => Ask.Reveal(x.Path)).Margin(8, 0, 0, 8))).ToList();
        items.Insert(0, Kit.Note($"{list.Count} 個を調べ、署名があったのは {list.Count - bad.Count} 個です"));
        Kit.Fill(_sign, items);
    }
}
