using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Fans, every temperature the PC shows, GPU clocks and limits, and the parts in detail.</summary>
public sealed class SensorsPage : UserControl, IPage
{
    public string Title => "センサー・詳細";
    public string Subtitle => "ファンの回転数・温度センサー・GPU のクロックと制限・部品の詳しい情報";

    private readonly StackPanel _fans = new(), _sensors = new(), _gpu = new(), _parts = new();
    private readonly Dictionary<string, (TextBlock Value, BarMeter? Bar)> _rows = new();
    private bool _partsLoaded;
    private int _tick;

    public SensorsPage()
    {
        var fanCard = B.Card(B.V(B.T("ファン", "H2"), _fans.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        var sensorCard = B.Card(B.V(B.T("温度センサー", "H2"), _sensors.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        var gpuCard = B.Card(B.V(B.T("GPU の詳しい状態", "H2"), _gpu.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        var partsCard = B.Card(B.V(B.T("部品の詳しい情報", "H2"), _parts.Margin(0, 8, 0, 0))).Margin(0, 0, 12, 12);
        Content = B.Scroll(B.Cols("*,*", B.V(fanCard, sensorCard, gpuCard), B.V(partsCard)));
        _parts.Children.Add(B.T("Windows から読み取っています…", "Label", 12));
        Loaded += async (_, _) =>
        {
            Update();
            if (_partsLoaded) return;
            _partsLoaded = true;
            await LoadParts();
        };
    }

    // ------------------------------------------------------------ live rows

    /// <summary>A row that keeps its controls, so values glide instead of the list being rebuilt.</summary>
    private void Row(StackPanel host, string key, string name, string value, double? fraction = null, Level level = Level.Ok, string? note = null)
    {
        if (!_rows.TryGetValue(key, out var r))
        {
            var val = B.T("", "Body", 13, bold: true).With(t => t.HorizontalAlignment = HorizontalAlignment.Right);
            BarMeter? bar = fraction != null ? new BarMeter { Height = 5, Margin = new Thickness(0, 4, 0, 0) } : null;
            var label = B.V(B.T(name, "Body", 12.5), note != null ? B.T(note, "Label", 11, wrap: true) : null);
            var grid = B.Cols("*,Auto", label, val);
            host.Children.Add(B.V(grid, bar).Margin(0, 4, 0, 6));
            _rows[key] = r = (val, bar);
        }
        Glide.Text(r.Value, value);
        r.Value.Foreground = level >= Level.Warn ? Ui.LevelBrush(level) : B.Br("Ink");
        if (r.Bar != null && fraction is double f)
        {
            r.Bar.Value = Math.Clamp(f, 0, 1);
            (r.Bar.StartColor, r.Bar.EndColor) = level switch { Level.Bad => (Ui.OrangeC, Ui.BadC), Level.Warn => (Ui.YellowC, Ui.WarnC), _ => (Ui.CyanC, Ui.SkyC) };
        }
    }

    private static Level Heat(double t, double warn, double bad) => t >= bad ? Level.Bad : t >= warn ? Level.Warn : Level.Ok;

    private bool _fanNoteAdded;

    private void Update()
    {
        var s = App.Hub.Last;
        var d = Nvml.ReadDetail();
        // ---- fans
        if (d != null && d.Fans.Count > 0)
        {
            foreach (var f in d.Fans)
            {
                string v = (f.Rpm is uint rpm ? $"{rpm:#,0} rpm ・ " : "") + (f.Percent is uint p ? $"{p}%" : "—");
                string note = (f.Target is uint t ? $"目標 {t}%" : "") + (f.Rpm == null ? " ・ 回転数 (rpm) はこのドライバーでは出ません" : "")
                    + (f.Percent is 0 ? " ・ 温度が低いと止まる設定 (静音のための 0 回転モード) です" : "");
                Row(_fans, $"fan{f.Fan}", $"GPU ファン {f.Fan + 1}", v, (f.Percent ?? 0) / 100.0, Level.Ok, note.Length > 0 ? note : null);
            }
        }
        else Row(_fans, "fan-none", "GPU ファン", "読み取れません");
        if (!_fanNoteAdded)
        {
            _fanNoteAdded = true;
            var (maker, product, _) = Hardware.BoardInfo();
            _fans.Children.Add(B.IssueRow(Level.Info, "CPU ファン・ケースファンの回転数",
                $"マザーボード ({maker} {product}) のファンは、ボード上の監視チップから直接読む必要があり、Windows の標準の仕組みでは読み取れません。" +
                "そのための特別なドライバーはパソコン全体に強い権限を持つため、このアプリでは安全のため使っていません。" +
                "回転数は BIOS の「Monitor」画面か、メーカーのアプリ (ASUS なら Armoury Crate / AI Suite) で確認できます。").Margin(0, 8, 0, 0));
        }
        if (s == null) return;

        // ---- temperatures
        if (s.Gpu?.Temp is double gt)
            Row(_sensors, "t-gpu", "GPU", $"{gt:0}°C", gt / 100, Heat(gt, 80, 87), d?.SlowdownTemp is uint sl ? $"減速が始まる温度 {sl}°C" + (d.ShutdownTemp is uint sd ? $" ・ 緊急停止 {sd}°C" : "") : null);
        if (s.Acpi is double ac) Row(_sensors, "t-acpi", "マザーボード付近 (ACPI)", $"{ac:0}°C", ac / 100, Heat(ac, 70, 85), "Windows が見せている温度センサー (CPU そのものの温度ではありません)");
        foreach (var dk in s.Disks.Where(x => x.Temp != null))
            Row(_sensors, "t-" + dk.Instance, $"{dk.Model} ({dk.Letters})", $"{dk.Temp:0}°C", dk.Temp!.Value / 100, Heat(dk.Temp.Value, dk.TempLimit is double lim && lim > 0 ? lim - 10 : 60, dk.TempLimit is double lim2 && lim2 > 0 ? lim2 - 3 : 70),
                dk.TempLimit is double l3 && l3 > 0 ? $"上限 {l3:0}°C" : null);
        foreach (var ss in s.Ssd.Where(x => x.Temp != null && !s.Disks.Any(dd => dd.Temp != null && x.Name.StartsWith(dd.Model))))
            Row(_sensors, "t-ssd-" + ss.Name, ss.Name, $"{ss.Temp:0}°C", ss.Temp!.Value / 100, Heat(ss.Temp.Value, 60, 70), ss.MaxTemp is double mt && mt > 0 ? $"上限 {mt:0}°C" : null);

        // ---- GPU
        if (d == null) { Row(_gpu, "g-none", "NVIDIA の GPU が見つかりません", "—"); return; }
        Row(_gpu, "g-util", "使用率 (GPU / メモリ)", $"{d.Util ?? 0}% / {d.MemUtil ?? 0}%", (d.Util ?? 0) / 100.0);
        if (d.Clock is uint c) Row(_gpu, "g-clk", "コアのクロック", $"{c:#,0} MHz", d.ClockMax is uint cm && cm > 0 ? c / (double)cm : null, Level.Ok, d.ClockMax is uint cm2 ? $"最大 {cm2:#,0} MHz" : null);
        if (d.MemClock is uint m) Row(_gpu, "g-mclk", "メモリのクロック", $"{m:#,0} MHz", d.MemClockMax is uint mm && mm > 0 ? m / (double)mm : null, Level.Ok, d.MemClockMax is uint mm2 ? $"最大 {mm2:#,0} MHz" + (d.BusWidth is uint bw ? $" ・ {bw} bit" : "") : null);
        if (d.Power is double pw) Row(_gpu, "g-pw", "消費電力", $"{pw:0.0} W", d.PowerLimit is double pl && pl > 0 ? pw / pl : null, Level.Ok,
            d.PowerLimit is double pl2 ? $"上限 {pl2:0} W" + (d.PowerDefault is double pd && Math.Abs(pd - pl2) > 1 ? $" (標準 {pd:0} W)" : "") : null);
        if (d.PState is int ps) Row(_gpu, "g-ps", "動作モード", $"P{ps}", null, Level.Ok, "P0 が全力、数字が大きいほど省電力");
        if (d.Throttle is ulong th)
        {
            var why = Nvml.ThrottleText(th);
            bool hot = (th & 0x60) != 0;
            Row(_gpu, "g-thr", "速度を抑えている理由", why.Count == 0 ? "なし (全力)" : string.Join("、", why), null, hot ? Level.Warn : Level.Ok);
        }
        if (d.PcieGen is uint pg) Row(_gpu, "g-pcie", "PCIe の接続", $"Gen{pg} x{d.PcieWidth}", null,
            d.PcieWidthMax is uint wm && d.PcieWidth is uint w && w < wm && d.PState is 0 ? Level.Warn : Level.Ok,
            $"最大 Gen{d.PcieGenMax} x{d.PcieWidthMax}" + (d.PcieTxKBs is uint tx ? $" ・ 送信 {tx / 1024.0:0.0} MB/s / 受信 {(d.PcieRxKBs ?? 0) / 1024.0:0.0} MB/s" : "") + " ・ 省電力中は Gen が下がるのがふつうです");
        if (d.Encoder != null || d.Decoder != null) Row(_gpu, "g-codec", "動画のエンコード / デコード", $"{d.Encoder ?? 0}% / {d.Decoder ?? 0}%");
        if (d.EnergyKwh is double kwh) Row(_gpu, "g-en", "ドライバーを読み込んでからの電力量", $"{kwh:0.00} kWh");
        if (d.Vbios != null) Row(_gpu, "g-vbios", "VBIOS の版", d.Vbios);
        if (d.Cores is uint co) Row(_gpu, "g-cores", "CUDA コア", $"{co:#,0}");
    }

    // ------------------------------------------------------------ parts (read once)

    private const string PartsScript = """
$secs = New-Object System.Collections.ArrayList
function Sec($title, $rows) { $r = @($rows | Where-Object { $_ -and $_[1] -ne $null -and "$($_[1])" -ne '' }); if ($r.Count) { [void]$secs.Add([ordered]@{ title = $title; rows = @($r | ForEach-Object { ,@([string]$_[0], [string]$_[1]) }) }) } }
function Gb($b) { if ($b) { '{0:0.#} GB' -f ($b / 1GB) } }
try {
  foreach ($c in @(Get-CimInstance Win32_Processor)) {
    Sec 'CPU' @(@('名前', $c.Name.Trim()), @('メーカー', $c.Manufacturer), @('ソケット', $c.SocketDesignation), @('コア / スレッド', "$($c.NumberOfCores) / $($c.NumberOfLogicalProcessors)"),
      @('基本クロック', "$($c.MaxClockSpeed) MHz"), @('L2 キャッシュ', $(if ($c.L2CacheSize) { "$([math]::Round($c.L2CacheSize / 1024, 1)) MB" })), @('L3 キャッシュ', $(if ($c.L3CacheSize) { "$([math]::Round($c.L3CacheSize / 1024, 1)) MB" })),
      @('仮想化', $(if ($c.VirtualizationFirmwareEnabled) { '有効' } else { '無効' })), @('識別子', $c.ProcessorId))
  }
} catch { }
try {
  $b = Get-CimInstance Win32_BaseBoard; $bios = Get-CimInstance Win32_BIOS
  Sec 'マザーボードと BIOS' @(@('メーカー', $b.Manufacturer), @('型番', $b.Product), @('版', $b.Version), @('BIOS の版', $bios.SMBIOSBIOSVersion), @('BIOS の日付', $(if ($bios.ReleaseDate) { $bios.ReleaseDate.ToString('yyyy/M/d') })), @('BIOS のメーカー', $bios.Manufacturer))
} catch { }
try {
  $types = @{ 20 = 'DDR'; 21 = 'DDR2'; 24 = 'DDR3'; 26 = 'DDR4'; 34 = 'DDR5'; 35 = 'LPDDR5' }
  $i = 0
  foreach ($m in @(Get-CimInstance Win32_PhysicalMemory)) {
    $i++
    Sec "メモリ $i ($($m.DeviceLocator))" @(@('容量', (Gb $m.Capacity)), @('種類', $types[[int]$m.SMBIOSMemoryType]), @('定格の速さ', "$($m.Speed) MT/s"), @('いまの速さ', "$($m.ConfiguredClockSpeed) MT/s"), @('メーカー', $m.Manufacturer), @('型番', "$($m.PartNumber)".Trim()), @('電圧', $(if ($m.ConfiguredVoltage) { "$($m.ConfiguredVoltage / 1000) V" })))
  }
} catch { }
try {
  foreach ($v in @(Get-CimInstance Win32_VideoController)) {
    Sec "画面 ($($v.Name))" @(@('ドライバーの版', $v.DriverVersion), @('ドライバーの日付', $(if ($v.DriverDate) { $v.DriverDate.ToString('yyyy/M/d') })), @('解像度', $(if ($v.CurrentHorizontalResolution) { "$($v.CurrentHorizontalResolution) x $($v.CurrentVerticalResolution)" })), @('リフレッシュレート', $(if ($v.CurrentRefreshRate) { "$($v.CurrentRefreshRate) Hz" })))
  }
} catch { }
try {
  $mons = @(Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorID -ErrorAction Stop)
  $k = 0
  foreach ($m in $mons) { $k++; $dec = { param($a) ([string]::new([char[]]@($a | Where-Object { $_ -ne 0 }))).Trim() }
    Sec "モニター $k" @(@('名前', (& $dec $m.UserFriendlyName)), @('メーカー', (& $dec $m.ManufacturerName)), @('製造', $(if ($m.YearOfManufacture) { "$($m.YearOfManufacture) 年 第 $($m.WeekOfManufacture) 週" }))) }
} catch { }
try {
  foreach ($d in @(Get-PhysicalDisk)) {
    Sec "ディスク ($($d.FriendlyName))" @(@('種類', "$($d.MediaType) / $($d.BusType)"), @('容量', (Gb $d.Size)), @('ファームウェア', $d.FirmwareVersion), @('健康状態', $d.HealthStatus), @('回転数', $(if ($d.SpindleSpeed -and $d.SpindleSpeed -lt 100000) { "$($d.SpindleSpeed) rpm" })))
  }
} catch { }
try {
  $n = 0
  foreach ($a in @(Get-CimInstance Win32_NetworkAdapter -Filter 'PhysicalAdapter = True' | Where-Object { $_.PNPDeviceID -notlike 'ROOT\*' -and $_.PNPDeviceID -notlike 'SWD\*' })) {
    $n++; Sec "ネットワーク ($($a.Name))" @(@('メーカー', $a.Manufacturer), @('速さ', $(if ($a.Speed -and $a.Speed -lt 1e12) { '{0:0.#} Gbps' -f ($a.Speed / 1e9) })), @('つながり', $(if ($a.NetEnabled) { '使用中' } else { '未使用' }))) }
} catch { }
try { $s = @(Get-CimInstance Win32_SoundDevice | ForEach-Object { $_.Name }); if ($s.Count) { Sec '音声' @(,@('機器', ($s -join ' / '))) } } catch { }
try {
  $tz = @(Get-CimInstance Win32_PerfFormattedData_Counters_ThermalZoneInformation -ErrorAction Stop)
  if ($tz.Count) { Sec '温度ゾーン (ACPI)' @($tz | ForEach-Object { ,@(($_.Name -replace '^\\_TZ\.', ''), ('{0:0} °C' -f ($_.Temperature - 273.15))) }) }
} catch { }
try {
  $fans = @(Get-CimInstance Win32_Fan -ErrorAction Stop)
  $svc = @(Get-Service -Name 'AsusFanControlService', 'ArmouryCrateService' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.DisplayName): $(if ($_.Status -eq 'Running') { '動作中' } else { '停止' })" })
  Sec 'ファンの管理' @(@('Windows が知っているファン', "$($fans.Count) 個"), @('メーカーのファン制御', ($svc -join ' / ')))
} catch { }
@($secs) | ConvertTo-Json -Depth 5 -Compress
""";

    private async Task LoadParts()
    {
        string json = await Ps.Run(PartsScript, 120000);
        _parts.Children.Clear();
        try
        {
            using var doc = JsonDocument.Parse(json.Trim().Length > 0 ? json : "[]");
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
            foreach (var sec in arr)
            {
                _parts.Children.Add(B.T(sec.GetProperty("title").GetString() ?? "", "Body", 13.5, bold: true).Margin(0, _parts.Children.Count == 0 ? 0 : 14, 0, 4));
                foreach (var row in sec.GetProperty("rows").EnumerateArray())
                {
                    var a = row.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
                    if (a.Count >= 2) _parts.Children.Add(B.KV(a[0], a[1]));
                }
            }
            if (arr.Count == 0) _parts.Children.Add(B.T("読み取れませんでした", "Label", 12));
        }
        catch (Exception ex)
        {
            _parts.Children.Add(B.T("読み取れませんでした: " + ex.Message, "Label", 12, wrap: true));
        }
    }

    public void OnTick()
    {
        if (_tick++ % 1 == 0) Update();
    }

    public void OnSlow() { }
}
