using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Disk space: drives, disposable files and a map of the biggest folders.</summary>
public sealed class CleanupPage : UserControl, IPage
{
    public string Title => "掃除・容量";
    public string Subtitle => "いらないファイルの掃除と、容量を使っている大きなフォルダーの分析";

    private readonly StackPanel _drives = new(), _items = new(), _list = new();
    private readonly TextBlock _cleanTotal = B.T("", "Body", 13, bold: true), _cleanMsg = B.T("", "Label", 12, wrap: true);
    private readonly Button _cleanBtn;
    private List<CleanItem> _clean = new();
    private readonly Dictionary<string, CheckBox> _checks = new();
    private readonly TextBlock _path = B.T("", "Body", 13, bold: true), _scanMsg = B.T("", "Label", 12, wrap: true);
    private readonly Button _up;
    private SizeNode? _node;
    private CancellationTokenSource? _scanCts;
    private bool _measuring;

    public CleanupPage()
    {
        _cleanBtn = B.Btn("選んだものを削除", CleanSelected, "DangerBtn", "");
        var cleanCard = B.Card(B.V(
            B.Cols("*,Auto", B.T("いらないファイルの掃除", "H2"), B.Btn("もう一度調べる", Measure, "GhostBtn", "")),
            B.T("削除したファイルはごみ箱に入らず、元に戻せません。使用中のファイルは自動で飛ばします。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 10),
            _items, B.Divider(), B.Cols("*,Auto", _cleanTotal.With(t => t.VerticalAlignment = VerticalAlignment.Center), _cleanBtn), _cleanMsg.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);

        _up = B.Btn("上へ", () => { if (_node?.Parent != null) ShowNode(_node.Parent); }, "GhostBtn", "");
        var mapCard = B.Card(B.V(
            B.T("大きいフォルダーの分析", "H2"),
            B.T("ドライブを選ぶと、中のフォルダーを大きい順に並べます。フォルダーをクリックすると中に入ります。", "Label", 11.5, wrap: true).Margin(0, 4, 0, 8),
            _drives,
            B.Cols("Auto,*,Auto", _up, _path.With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(10, 0, 10, 0); }),
                B.Btn("エクスプローラーで開く", () => { if (_node != null) Process.Start("explorer.exe", $"\"{_node.Path}\""); }, "GhostBtn", "")).Margin(0, 10, 0, 4),
            _scanMsg, _list.Margin(0, 6, 0, 0))).Margin(0, 0, 12, 12);

        Content = B.Scroll(B.Cols("2*,3*", cleanCard, mapCard));
        LoadDrives();
        Measure();
    }

    private static string Size(long b) => Fmt.Bytes((ulong)Math.Max(0, b));

    // ---------------- cleanup

    private async void Measure()
    {
        if (_measuring) return;
        _measuring = true;
        _items.Children.Clear();
        _items.Children.Add(B.T("大きさを調べています…", "Label", 12));
        _cleanBtn.IsEnabled = false;
        var items = await Task.Run(() =>
        {
            var list = Cleaner.Items();
            foreach (var i in list) Cleaner.Measure(i);
            return list;
        });
        _clean = items;
        _items.Children.Clear();
        _checks.Clear();
        foreach (var i in items)
        {
            var cb = new CheckBox { IsChecked = i.DefaultOn && i.Blocked == null && i.Bytes > 0, IsEnabled = i.Blocked == null && i.Bytes > 0, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 10, 0) };
            System.Windows.Automation.AutomationProperties.SetName(cb, i.Name);
            cb.Checked += (_, _) => UpdateTotal();
            cb.Unchecked += (_, _) => UpdateTotal();
            _checks[i.Key] = cb;
            var note = i.Blocked != null ? $"{i.Note}  ・  {i.Blocked}" : i.Note;
            _items.Children.Add(B.Cols("Auto,*,Auto", cb,
                B.V(B.T(i.Name, "Body", 13), B.T(note, "Label", 11.5, i.Blocked != null ? Ui.WarnB : null, wrap: true)),
                B.T(i.Bytes > 0 ? Size(i.Bytes) : "なし", "Body", 13, bold: true).With(t => t.Margin = new Thickness(10, 0, 0, 0))).Margin(0, 4, 0, 8));
        }
        _measuring = false;
        UpdateTotal();
    }

    private void UpdateTotal()
    {
        long total = _clean.Where(i => _checks.TryGetValue(i.Key, out var c) && c.IsChecked == true).Sum(i => i.Bytes);
        _cleanTotal.Text = $"選んだ合計 {Size(total)}";
        _cleanBtn.IsEnabled = total > 0;
    }

    private async void CleanSelected()
    {
        var chosen = _clean.Where(i => _checks.TryGetValue(i.Key, out var c) && c.IsChecked == true && i.Bytes > 0).ToList();
        if (chosen.Count == 0) return;
        long total = chosen.Sum(i => i.Bytes);
        string what = string.Join("\n", chosen.Select(i => $"・{i.Name} ({Size(i.Bytes)})"));
        if (MessageBox.Show(Window.GetWindow(this), $"次のファイルを完全に削除します。ごみ箱には入らず、元に戻せません。\n\n{what}\n\n合計 {Size(total)}。削除しますか？",
                "PC健康モニター — 削除の確認", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            _cleanMsg.Text = "削除をやめました";
            _cleanMsg.Foreground = B.Br("Dim");
            return;
        }
        _cleanBtn.IsEnabled = false;
        _cleanMsg.Text = "削除しています…";
        var (files, bytes) = await Task.Run(() =>
        {
            int f = 0;
            long b = 0;
            foreach (var i in chosen) { var r = Cleaner.Clean(i); f += r.Files; b += r.Bytes; }
            return (f, b);
        });
        _cleanMsg.Text = $"{files:#,0} 個のファイル、{Size(bytes)} を削除しました。" + (bytes < total ? " 使用中のファイルは残しました。" : "");
        _cleanMsg.Foreground = Ui.OkB;
        Measure();
        LoadDrives();
    }

    // ---------------- folder map

    private void LoadDrives()
    {
        _drives.Children.Clear();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            double used = d.TotalSize - d.TotalFreeSpace;
            double frac = used / Math.Max(1, d.TotalSize);
            var (a, b) = Ui.Heat(frac * 100, 85, 95);
            var row = B.Cols("70,*,Auto,Auto",
                B.T(d.Name.TrimEnd('\\'), "Body", 13, bold: true),
                new BarMeter { Height = 8, Value = frac, StartColor = a, EndColor = b, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) },
                B.T($"空き {Size(d.TotalFreeSpace)} / {Size(d.TotalSize)}", "Label", 12).With(t => t.VerticalAlignment = VerticalAlignment.Center),
                B.Btn("分析", () => StartScan(d.RootDirectory.FullName), "Btn", "").Margin(12, 0, 0, 0)).Margin(0, 3, 0, 3);
            _drives.Children.Add(row);
        }
        _drives.Children.Add(B.Btn("フォルダーを選んで分析", PickFolder, "GhostBtn", "").Margin(0, 6, 0, 0));
    }

    private void PickFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "分析するフォルダー" };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) StartScan(dlg.FolderName);
    }

    public async void StartScan(string root)
    {
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        _list.Children.Clear();
        _node = null;
        _path.Text = root;
        var sw = Stopwatch.StartNew();
        long expected = 0;
        try { var di = new DriveInfo(Path.GetPathRoot(root)!); if (Path.GetPathRoot(root) == root) expected = di.TotalSize - di.TotalFreeSpace; } catch (Exception) { }
        _scanMsg.Text = "調べ始めました…";
        var cancel = B.Btn("中止", () => cts.Cancel(), "GhostBtn");
        _list.Children.Add(cancel);
        try
        {
            var node = await Task.Run(() => SizeScanner.Scan(root, cts.Token, (files, bytes) => Dispatcher.BeginInvoke(() =>
            {
                if (cts.IsCancellationRequested) return;
                string left = "";
                if (expected > 0 && bytes > 0 && sw.Elapsed.TotalSeconds > 3)
                {
                    double rate = bytes / sw.Elapsed.TotalSeconds;
                    double remain = Math.Max(0, (expected - bytes) / rate);
                    left = remain < 5 ? "  ・  もうすぐ終わります" : $"  ・  残り約 {Fmt.Span(TimeSpan.FromSeconds(remain))}";
                }
                _scanMsg.Text = $"{files:#,0} 個のファイル、{Size(bytes)} を調べました ({sw.Elapsed.TotalSeconds:0} 秒){left}";
            })), cts.Token);
            _scanMsg.Text = $"{node.FileCount + Count(node):#,0} 個のファイルを {sw.Elapsed.TotalSeconds:0} 秒で調べました。見られないフォルダー (Windows の保護) は飛ばしています。";
            ShowNode(node);
        }
        catch (OperationCanceledException)
        {
            _scanMsg.Text = "中止しました";
            _list.Children.Clear();
        }
    }

    private static long Count(SizeNode n) => n.Dirs.Sum(d => d.FileCount + Count(d));

    private void ShowNode(SizeNode node)
    {
        _node = node;
        _path.Text = $"{node.Path}   ({Size(node.Size)})";
        _up.IsEnabled = node.Parent != null;
        _list.Children.Clear();
        long max = Math.Max(1, Math.Max(node.Dirs.FirstOrDefault()?.Size ?? 0, node.BigFiles.FirstOrDefault().Size));
        var rows = node.Dirs.Take(40).Select(d => (d.Name, d.Size, Node: (SizeNode?)d))
            .Concat(node.BigFiles.Select(f => (f.Name, f.Size, Node: (SizeNode?)null)))
            .OrderByDescending(r => r.Size).Take(50).ToList();
        foreach (var (name, size, child) in rows)
        {
            double frac = size / (double)Math.Max(1, node.Size);
            var bar = new BarMeter { Height = 6, Value = size / (double)max, StartColor = child != null ? Ui.CyanC : Ui.VioletC, EndColor = child != null ? Ui.SkyC : Ui.PinkC, Margin = new Thickness(0, 4, 0, 0) };
            var row = new Border
            {
                Padding = new Thickness(8, 6, 8, 6),
                CornerRadius = new CornerRadius(12),
                Background = Brushes.Transparent,
                Cursor = child != null ? Cursors.Hand : Cursors.Arrow,
                Child = B.Cols("Auto,*,90,60",
                    B.Icon(child != null ? "" : "", 14, child != null ? new SolidColorBrush(Ui.CyanC) : B.Br("Dim")).Margin(0, 0, 10, 0),
                    B.V(B.T(name + (child?.Denied == true ? "  (一部見られません)" : ""), "Body", 12.5), bar),
                    B.T(Size(size), "Body", 12.5, bold: true).With(t => { t.TextAlignment = TextAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; }),
                    B.T($"{frac * 100:0}%", "Label", 11.5).With(t => { t.TextAlignment = TextAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; })),
            };
            System.Windows.Automation.AutomationProperties.SetName(row, name);
            row.MouseEnter += (_, _) => row.Background = B.Br("CardHi");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            if (child != null) row.MouseLeftButtonUp += (_, _) => ShowNode(child);
            _list.Children.Add(row);
        }
        if (rows.Count == 0) _list.Children.Add(B.T("このフォルダーは空か、中を見られません", "Label", 12));
    }

    public void OnTick() { }
    public void OnSlow() { }
}
