using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;
using PcHealth.Pages;

namespace PcHealth;

/// <summary>
/// The first-run guide laid over the main window: what the app watches, the menu size, starting with
/// Windows, and what it sends outside. Shown once, on the first start (no settings file yet).
/// </summary>
public sealed class WelcomeOverlay : Grid
{
    public event Action? Done;

    public WelcomeOverlay()
    {
        var s = App.Settings;
        Background = new SolidColorBrush(Color.FromArgb(0xB4, 0x05, 0x08, 0x10));

        UIElement Point(string glyph, Color c, string title, string text) =>
            B.Cols("Auto,*",
                new Border
                {
                    Width = 38, Height = 38, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top,
                    Background = new SolidColorBrush(Color.FromArgb(40, c.R, c.G, c.B)),
                    Child = B.Icon(glyph, 17, new SolidColorBrush(c)).With(i => { i.HorizontalAlignment = HorizontalAlignment.Center; i.VerticalAlignment = VerticalAlignment.Center; }),
                },
                B.V(B.T(title, "Body", 14, bold: true), B.T(text, "Label", 12, wrap: true).Margin(0, 2, 0, 0)).Margin(14, 0, 0, 0)).Margin(0, 0, 0, 14);

        var simple = s.ViewMode == "simple";
        var start = Kit.Switch("Windows の起動時に開始する", "通知領域 (タスクバー右下) に常駐して、異常があれば知らせます", Settings.StartsWithWindows, v => Settings.StartsWithWindows = v);
        var go = B.Btn("はじめる", Close, "PrimaryBtn", "");
        go.HorizontalAlignment = HorizontalAlignment.Right;
        go.Padding = new Thickness(22, 9, 22, 10);

        var card = new Border
        {
            MaxWidth = 640,
            Margin = new Thickness(40),
            Padding = new Thickness(32, 28, 32, 24),
            CornerRadius = new CornerRadius(24),
            Background = B.Br("PopupFill"),
            BorderBrush = B.Br("PopupRim"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = B.V(
                B.H(new Image { Source = B.AppIcon(128), Width = 40, Height = 40, Margin = new Thickness(0, 0, 14, 0) },
                    B.V(B.T("PC健康モニターへようこそ", "H1", 22), B.T("この PC の状態を見守り、困る前に知らせます", "Label", 12.5))).Margin(0, 0, 0, 22),
                Point("", Ui.OkC, "総合スコアで、いまの状態がひと目でわかります", "温度・空き容量・ウイルス対策・エラーの記録などをまとめて 100 点満点で表します。スコアを押すと、理由と直し方が出ます。"),
                Point("", Ui.WarnC, "異常があれば、通知でお知らせします", "高温・空き容量不足・ウイルス対策の停止・知らない機器の接続など。ウィンドウを閉じても通知領域で見張りを続けます。"),
                Point("", Ui.InfoC, "掃除・診断・ネットワークの道具もそろっています", "重い原因さがし、いらないファイルの掃除、回線の速さ、家の LAN の機器一覧など。左のメニューか Ctrl+F で探せます。"),
                Point("", Ui.VioletC, "計測はこの PC の中だけで行います", "計測した値を外部に送ることはありません。自動で行う通信は、インターネットにつながっているかの確認などに限られます (くわしくは「設定 → プライバシーと通信」)。"),
                new Border { Height = 1, Background = B.Br("CardEdge"), Margin = new Thickness(0, 4, 0, 10) },
                Kit.Choice("メニューの表示", new[] { ("かんたん (よく使う画面だけ・おすすめ)", "simple"), ("くわしい (すべての画面)", "detail") }, simple ? "simple" : "detail", v =>
                {
                    s.ViewMode = v;
                    s.Save();
                    (Window.GetWindow(this) as MainWindow)?.ApplyViewMode();
                }),
                start,
                go.Margin(0, 14, 0, 0)),
        };
        Children.Add(card);
    }

    private void Close()
    {
        App.Settings.WelcomeDone = true;
        App.Settings.Save();
        Done?.Invoke();
    }
}
