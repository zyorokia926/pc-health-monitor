using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

public sealed class StartupPage : UserControl, IPage
{
    private readonly StackPanel _list = new();
    private readonly TextBlock _summary;

    public string Title => "スタートアップ";
    public string Subtitle => "Windows の起動と同時に動くアプリ。使わないものをオフにすると起動が速くなります";

    public StartupPage()
    {
        _summary = B.T("", "Label", 12.5).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        var bar = B.Cols("*,Auto", _summary, B.Btn("再読み込み", Load, "Btn", ""));
        bar.Margin = new Thickness(0, 0, 0, 12);
        Content = B.Rows("Auto,*", bar, B.Scroll(_list));
        Load();
    }

    public void OnTick() { }
    public void OnSlow() { }

    private void Load()
    {
        var items = Startup.Read();
        _summary.Text = $"{items.Count} 個  ・  オン {items.Count(i => i.Enabled)} 個  ・  変更は次回の起動から効きます";
        _list.Children.Clear();
        foreach (var item in items) _list.Children.Add(Row(item));
    }

    private UIElement Row(StartupItem item)
    {
        var icon = new Image { Source = item.Icon, Width = 28, Height = 28, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = B.T(item.Description != null && item.Description != item.Name ? $"{item.Name}  —  {item.Description}" : item.Name, "Body", 13.5, bold: true);
        var sub = B.T($"{item.Publisher ?? "発行元不明"}  ・  {item.Location}", "Label", 11.5);
        var cmd = B.T(item.Command, "Label", 11, B.Br("Faint"));
        cmd.ToolTip = item.Command;
        var sw = new CheckBox { Style = B.S("Switch"), IsChecked = item.Enabled, Content = new TextBlock { Text = item.Enabled ? "オン" : "オフ", Foreground = B.Br("Dim"), FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(sw, item.Name);
        bool reverting = false;
        RoutedEventHandler changed = (_, _) =>
        {
            if (reverting) return;
            bool want = sw.IsChecked == true;
            var err = Startup.SetEnabled(item, want);
            if (err != null)
            {
                reverting = true;
                sw.IsChecked = !want;
                reverting = false;
                MessageBox.Show(Window.GetWindow(this)!, err, "PC健康モニター", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else ChangeLog.Add("startup", $"スタートアップの「{item.Name}」を{(want ? "オン" : "オフ")}にしました", "", undo: $"{item.Name}|{(want ? "off" : "on")}");
            ((TextBlock)sw.Content).Text = item.Enabled ? "オン" : "オフ";
            _summary.Text = $"変更しました。次回の Windows 起動から反映されます";
        };
        sw.Checked += changed;
        sw.Unchecked += changed;
        var open = new Button { Style = B.S("GhostBtn"), Content = B.Icon("", 14), ToolTip = "ファイルの場所を開く", IsEnabled = item.Path != null && File.Exists(item.Path), Margin = new Thickness(8, 0, 0, 0) };
        open.Click += (_, _) => Process.Start("explorer.exe", $"/select,\"{item.Path}\"");
        var g = B.Cols("Auto,*,Auto,Auto", icon, B.V(name, sub.Margin(0, 2, 0, 0), cmd.Margin(0, 2, 0, 0)), sw, open);
        return B.Card(g, 14).Margin(0, 0, 0, 8);
    }
}
