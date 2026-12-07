using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth;

/// <summary>Install / uninstall screen, shown when the exe is run as a setup program.</summary>
public sealed class SetupWindow : Window
{
    public SetupWindow(bool uninstall)
    {
        Title = uninstall ? $"{Installer.AppName} のアンインストール" : $"{Installer.AppName} のセットアップ";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = B.Br("Bg");
        Icon = B.AppIcon(32);
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            Native.DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
        };

        var logo = new Image { Width = 56, Height = 56, Margin = new Thickness(0, 0, 16, 0) };
        logo.Source = B.AppIcon(128);
        var head = B.Cols("Auto,*", logo, B.V(
            B.T(Installer.AppName, "H1", 22),
            B.T(uninstall ? "このPCから取り除きます" : "CPU・メモリ・GPU・温度・ネットワーク・家の LAN の機器をひと目で見守るアプリ", "Label", 12.5, wrap: true)).With(v => v.VerticalAlignment = VerticalAlignment.Center));

        var status = B.T("", "Label", 12, wrap: true);
        var body = B.V();
        var buttons = B.H().With(h => h.HorizontalAlignment = HorizontalAlignment.Right);

        if (uninstall)
        {
            var keepData = new CheckBox { Style = B.S("Switch"), IsChecked = false, Content = B.V(B.T("設定と機器の記録も消す", "Body", 13.5), B.T(App.DataDir, "Label", 11.5)) };
            body.Children.Add(B.T("ショートカット・自動起動・「アプリと機能」の登録と、アプリ本体を削除します。", "Body", 13, wrap: true).Margin(0, 0, 0, 12));
            body.Children.Add(keepData);
            buttons.Children.Add(B.Btn("やめる", Close, "GhostBtn").Margin(0, 0, 8, 0));
            buttons.Children.Add(B.Btn("アンインストール", () =>
            {
                try
                {
                    Installer.Uninstall(keepData.IsChecked == true);
                    MessageBox.Show(this, "アンインストールしました。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex) { MessageBox.Show(this, "アンインストールできませんでした: " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); }
                Application.Current.Shutdown();
            }, "DangerBtn", ""));
        }
        else
        {
            var desktop = new CheckBox { Style = B.S("Switch"), IsChecked = true, Content = B.V(B.T("デスクトップにショートカットを作る", "Body", 13.5)) };
            var autorun = new CheckBox { Style = B.S("Switch"), IsChecked = true, Content = B.V(B.T("Windows の起動時に開始する", "Body", 13.5), B.T("通知領域に常駐し、デスクトップにウィジェットを表示します", "Label", 11.5)) };
            body.Children.Add(B.KV("インストール先", Installer.InstallDir));
            body.Children.Add(B.KV("必要な権限", "管理者権限は不要 (このユーザーだけに入れます)"));
            body.Children.Add(B.KV("外部への送信", "なし (計測はすべてこのPCの中)"));
            body.Children.Add(B.Divider());
            body.Children.Add(desktop.Margin(0, 4, 0, 4));
            body.Children.Add(autorun.Margin(0, 4, 0, 4));
            if (Installer.IsInstalled) body.Children.Add(B.T("すでにインストールされています。新しいファイルで上書きします (設定は残ります)。", "Label", 12, Ui.InfoB, wrap: true).Margin(0, 8, 0, 0));

            Button? go = null;
            go = B.Btn(Installer.IsInstalled ? "上書きインストール" : "インストール", async () =>
            {
                go!.IsEnabled = false;
                bool d = desktop.IsChecked == true, a = autorun.IsChecked == true;
                try
                {
                    await Task.Run(() => Installer.Install(d, a, m => Dispatcher.Invoke(() => status.Text = m)));
                    status.Foreground = Ui.OkB;
                    status.Text = "インストールしました。PC健康モニターを起動します。";
                    await Task.Delay(900);
                    Process.Start(new ProcessStartInfo(Installer.InstalledExe) { UseShellExecute = true, WorkingDirectory = Installer.InstallDir });
                    Application.Current.Shutdown();
                }
                catch (Exception ex)
                {
                    status.Foreground = Ui.BadB;
                    status.Text = "インストールできませんでした: " + ex.Message;
                    go.IsEnabled = true;
                }
            }, "PrimaryBtn", "");
            buttons.Children.Add(B.Btn("やめる", Close, "GhostBtn").Margin(0, 0, 8, 0));
            buttons.Children.Add(go);
        }

        // the glass card floats over the same lit backdrop as the main window
        var root = new Grid();
        root.Children.Add(new GlassBackdrop());
        root.Children.Add(new Border
        {
            Padding = new Thickness(28, 24, 28, 22),
            Child = B.V(head.Margin(0, 0, 0, 18), B.Card(body), status.Margin(2, 12, 0, 0), buttons.Margin(0, 14, 0, 0)),
        });
        Content = root;
    }
}
