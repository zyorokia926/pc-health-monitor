using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Shown in place of a page that could not be built, so the user sees what happened instead of a blank area.</summary>
public sealed class ErrorPage : UserControl, IPage
{
    public string Title { get; }
    public string Subtitle => "この画面を開けませんでした";

    public ErrorPage(string title, Exception ex, Action retry)
    {
        Title = title;
        ErrorLog.Write("page " + title, ex);
        var detail = B.T(ex.GetType().Name + ": " + ex.Message, "Label", 12, wrap: true).Margin(0, 8, 0, 8);
        Content = B.Scroll(B.V(Kit.Section("この画面を開けませんでした", "ほかの画面とアプリの計測はそのまま動いています。もう一度開いても直らないときは、下の「エラーの記録をコピー」を押して、内容をサポートに送ってください。",
            B.IssueRow(Level.Warn, "画面の準備中に問題が起きました", "PC の状態によっては、一部の情報が読めずにこうなることがあります。"),
            detail,
            Kit.Buttons(
                B.Btn("もう一度開く", retry, "Btn", ""),
                B.Btn("エラーの記録をコピー", () => { try { Clipboard.SetText(SupportText(title, ex)); Ask.Info("コピーしました。メールなどに貼り付けて送ってください。"); } catch (Exception) { } }, "GhostBtn", ""),
                B.Btn("記録のフォルダーを開く", () => Ask.Open(Paths.Data), "GhostBtn", "")))));
    }

    private static string SupportText(string page, Exception ex) =>
        $"PC健康モニター {ErrorLog.Version} / {Environment.OSVersion.VersionString}\n画面: {page}\n{ex}";

    public void OnTick() { }
    public void OnSlow() { }
}
