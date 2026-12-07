using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace PcHealth.Core;

// ============================================================ 47. quick benchmark

public sealed class BenchResult
{
    public DateTime Time { get; set; } = DateTime.Now;
    public double CpuSingle { get; set; }
    public double CpuMulti { get; set; }
    public double MemGBs { get; set; }
    public string Drive { get; set; } = "";
    public double DiskWriteMBs { get; set; }
    public double DiskReadMBs { get; set; }
    public double Disk4kIops { get; set; }
}

public static class Bench
{
    private const string FileName = "bench.json";
    public static List<BenchResult> History() => Store.Load<List<BenchResult>>(FileName);

    public static async Task<BenchResult> Run(string drive, Action<string, double> progress, CancellationToken ct)
    {
        var r = new BenchResult { Drive = drive };
        progress("CPU (1 スレッド) を測っています", 0.02);
        r.CpuSingle = await Task.Run(() => HashRate(1, 3000, ct), ct);
        progress("CPU (全スレッド) を測っています", 0.2);
        r.CpuMulti = await Task.Run(() => HashRate(Environment.ProcessorCount, 3000, ct), ct);
        progress("メモリの速さを測っています", 0.4);
        r.MemGBs = await Task.Run(() => Memory(ct), ct);
        progress($"{drive} の書き込みを測っています", 0.55);
        var (w, rd, iops) = await Task.Run(() => Disk(drive, (t, f) => progress(t, 0.55 + f * 0.43), ct), ct);
        r.DiskWriteMBs = w; r.DiskReadMBs = rd; r.Disk4kIops = iops;
        progress("できあがり", 1);
        var all = History();
        all.Insert(0, r);
        Store.Save(FileName, all.Take(50).ToList());
        return r;
    }

    /// <summary>SHA-256 throughput in MB/s across the given number of threads.</summary>
    private static double HashRate(int threads, int ms, CancellationToken ct)
    {
        long total = 0;
        var sw = Stopwatch.StartNew();
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct }, _ =>
        {
            var buf = new byte[64 * 1024];
            Random.Shared.NextBytes(buf);
            Span<byte> hash = stackalloc byte[32];
            long n = 0;
            while (sw.ElapsedMilliseconds < ms)
            {
                SHA256.HashData(buf, hash);
                buf[0] = hash[0];
                n += buf.Length;
            }
            Interlocked.Add(ref total, n);
        });
        return total / 1e6 / sw.Elapsed.TotalSeconds;
    }

    /// <summary>Memory copy speed in GB/s (256 MB blocks).</summary>
    private static double Memory(CancellationToken ct)
    {
        const int size = 256 * 1024 * 1024;
        var a = GC.AllocateUninitializedArray<byte>(size);
        var b = GC.AllocateUninitializedArray<byte>(size);
        a.AsSpan().Fill(1);
        Buffer.BlockCopy(a, 0, b, 0, size);
        long copied = 0;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000)
        {
            ct.ThrowIfCancellationRequested();
            Buffer.BlockCopy(a, 0, b, 0, size);
            copied += size;
        }
        return copied / 1e9 / sw.Elapsed.TotalSeconds;
    }

    /// <summary>Sequential write and read (512 MB, bypassing the Windows cache) and random 4 KB reads.</summary>
    private static unsafe (double Write, double Read, double Iops) Disk(string drive, Action<string, double> progress, CancellationToken ct)
    {
        string dir = Path.Combine(drive, "PcHealthBench");
        if (drive.TrimEnd('\\').Equals(Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) dir = Path.Combine(Path.GetTempPath(), "PcHealthBench");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "bench.tmp");
        const int block = 4 * 1024 * 1024;
        const long total = 512L * 1024 * 1024;
        var buf = (byte*)NativeMemory.AlignedAlloc(block, 4096);
        try
        {
            var span = new Span<byte>(buf, block);
            Random.Shared.NextBytes(span);
            const FileOptions NoBuffering = (FileOptions)0x20000000;
            double write, read, iops;
            using (var h = File.OpenHandle(file, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.WriteThrough | NoBuffering, total))
            {
                var sw = Stopwatch.StartNew();
                for (long off = 0; off < total; off += block)
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Write(h, new ReadOnlySpan<byte>(buf, block), off);
                    progress("書き込みを測っています", off / (double)total * 0.33);
                }
                write = total / 1e6 / sw.Elapsed.TotalSeconds;
            }
            using (var h = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.None, NoBuffering))
            {
                var sw = Stopwatch.StartNew();
                for (long off = 0; off < total; off += block)
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Read(h, span, off);
                    progress("読み込みを測っています", 0.33 + off / (double)total * 0.33);
                }
                read = total / 1e6 / sw.Elapsed.TotalSeconds;
                var small = new Span<byte>(buf, 4096);
                long n = 0;
                sw.Restart();
                while (sw.ElapsedMilliseconds < 3000)
                {
                    ct.ThrowIfCancellationRequested();
                    long off = Random.Shared.NextInt64(total / 4096) * 4096;
                    RandomAccess.Read(h, small, off);
                    n++;
                    if (n % 500 == 0) progress("小さなファイルの読み込みを測っています", 0.66 + sw.ElapsedMilliseconds / 3000.0 * 0.33);
                }
                iops = n / sw.Elapsed.TotalSeconds;
            }
            return (write, read, iops);
        }
        finally
        {
            NativeMemory.AlignedFree(buf);
            try { File.Delete(file); Directory.Delete(dir); } catch (Exception) { }
        }
    }
}

// ============================================================ 48. fans over time

public sealed class FanDay
{
    /// <summary>Per load band (0–24, 25–49, 50–74, 75–100 % GPU): fan % sum, temperature sum, count.</summary>
    public double[] FanSum { get; set; } = new double[4];
    public double[] TempSum { get; set; } = new double[4];
    public int[] Count { get; set; } = new int[4];
    public double MaxFan { get; set; }
    public int ZeroHot { get; set; }
}

public static class FanLog
{
    private const string FileName = "fans.json";
    private static Dictionary<string, FanDay>? _days;
    private static int _unsaved;
    public static Dictionary<string, FanDay> Days => _days ??= Store.Load<Dictionary<string, FanDay>>(FileName);

    public static void OnSample(Snapshot s)
    {
        if (s.Gpu?.Fan is not double fan || s.Gpu.Temp is not double t) return;
        int band = Math.Clamp((int)((s.Gpu.Util ?? 0) / 25), 0, 3);
        var key = DateTime.Today.ToString("yyyy-MM-dd");
        if (!Days.TryGetValue(key, out var d)) Days[key] = d = new FanDay();
        d.FanSum[band] += fan; d.TempSum[band] += t; d.Count[band]++;
        d.MaxFan = Math.Max(d.MaxFan, fan);
        if (fan <= 0 && t >= 75) d.ZeroHot++;
        if (++_unsaved >= 60) Save();
    }

    public static void Save()
    {
        _unsaved = 0;
        if (_days == null) return;
        foreach (var k in _days.Keys.Where(k => string.CompareOrdinal(k, DateTime.Today.AddDays(-120).ToString("yyyy-MM-dd")) < 0).ToList()) _days.Remove(k);
        Store.Save(FileName, _days);
    }

    public sealed record BandCompare(string Band, double FanBefore, double FanNow, double TempBefore, double TempNow);

    /// <summary>The last 3 days against the 2–6 weeks before, per load band.</summary>
    public static List<BandCompare> Compare()
    {
        var list = new List<BandCompare>();
        string[] names = { "ほぼ休み (GPU 0–24%)", "軽い負荷 (25–49%)", "中くらい (50–74%)", "重い負荷 (75–100%)" };
        for (int b = 0; b < 4; b++)
        {
            (double fan, double temp, int n) Sum(int fromDays, int toDays)
            {
                double f = 0, t = 0; int n = 0;
                for (int i = fromDays; i <= toDays; i++)
                    if (Days.TryGetValue(DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd"), out var d)) { f += d.FanSum[b]; t += d.TempSum[b]; n += d.Count[b]; }
                return (n > 0 ? f / n : 0, n > 0 ? t / n : 0, n);
            }
            var now = Sum(0, 2);
            var before = Sum(14, 42);
            if (now.n >= 300 && before.n >= 600) list.Add(new BandCompare(names[b], before.fan, now.fan, before.temp, now.temp));
        }
        return list;
    }
}

// ============================================================ 49. monitors

public sealed record MonitorInfo(string Name, string Device, int Width, int Height, double Hz, double MaxHz, int MaxWidth, int MaxHeight, bool HdrSupported, bool HdrOn, int Bits, List<string> Notes);

public static class Monitors
{
    public static List<MonitorInfo> Read()
    {
        var list = new List<MonitorInfo>();
        try
        {
            if (GetDisplayConfigBufferSizes(2, out uint np, out uint nm) != 0) return list;
            var paths = new DISPLAYCONFIG_PATH_INFO[np];
            var modes = new byte[nm * 64];
            if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return list;
            for (int i = 0; i < np; i++)
            {
                var p = paths[i];
                var tn = new DISPLAYCONFIG_TARGET_DEVICE_NAME { header = new() { type = 2, size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(), adapterId = p.targetInfo.adapterId, id = p.targetInfo.id } };
                DisplayConfigGetDeviceInfo(ref tn);
                var sn = new DISPLAYCONFIG_SOURCE_DEVICE_NAME { header = new() { type = 1, size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), adapterId = p.sourceInfo.adapterId, id = p.sourceInfo.id } };
                DisplayConfigGetDeviceInfo(ref sn);
                var ac = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO { header = new() { type = 9, size = (uint)Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(), adapterId = p.targetInfo.adapterId, id = p.targetInfo.id } };
                bool acOk = DisplayConfigGetDeviceInfo(ref ac) == 0;
                bool hdrSupported = acOk && (ac.value & 1) != 0, hdrOn = acOk && (ac.value & 2) != 0;
                double hz = p.targetInfo.refreshRate.Denominator > 0 ? p.targetInfo.refreshRate.Numerator / (double)p.targetInfo.refreshRate.Denominator : 0;

                string dev = sn.viewGdiDeviceName ?? "";
                var cur = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                EnumDisplaySettings(dev, -1, ref cur);
                int maxW = cur.dmPelsWidth, maxH = cur.dmPelsHeight;
                double maxHz = hz;
                var m = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                for (int k = 0; EnumDisplaySettings(dev, k, ref m); k++)
                {
                    if ((long)m.dmPelsWidth * m.dmPelsHeight > (long)maxW * maxH) { maxW = m.dmPelsWidth; maxH = m.dmPelsHeight; }
                    if (m.dmPelsWidth == cur.dmPelsWidth && m.dmPelsHeight == cur.dmPelsHeight) maxHz = Math.Max(maxHz, m.dmDisplayFrequency);
                }
                var notes = new List<string>();
                if (maxHz >= hz + 5) notes.Add($"いまは {hz:0} Hz です。このモニターは {maxHz:0} Hz まで出せます (設定 → システム → ディスプレイ → ディスプレイの詳細設定 → リフレッシュ レート)");
                if (maxW > cur.dmPelsWidth) notes.Add($"いまの解像度 {cur.dmPelsWidth}×{cur.dmPelsHeight} は最大 ({maxW}×{maxH}) より低く、文字がぼやけることがあります");
                if (hdrSupported && !hdrOn) notes.Add("HDR に対応していますが、オフです (設定 → システム → ディスプレイ → HDR)");
                string name = string.IsNullOrWhiteSpace(tn.monitorFriendlyDeviceName) ? (p.targetInfo.outputTechnology == 0x80000000 ? "内蔵ディスプレイ" : "モニター") : tn.monitorFriendlyDeviceName;
                list.Add(new MonitorInfo(name, dev, cur.dmPelsWidth, cur.dmPelsHeight, hz, maxHz, maxW, maxH, hdrSupported, hdrOn, acOk ? (int)ac.bitsPerColorChannel : 0, notes));
            }
        }
        catch (Exception) { }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] private struct RATIONAL { public uint Numerator, Denominator; }
    [StructLayout(LayoutKind.Sequential)] private struct PATH_SOURCE { public LUID adapterId; public uint id, modeInfoIdx, statusFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct PATH_TARGET { public LUID adapterId; public uint id, modeInfoIdx, outputTechnology, rotation, scaling; public RATIONAL refreshRate; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_PATH_INFO { public PATH_SOURCE sourceInfo; public PATH_TARGET targetInfo; public uint flags; }
    [StructLayout(LayoutKind.Sequential)] private struct HEADER { public uint type, size; public LUID adapterId; public uint id; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public HEADER header; public uint flags, outputTechnology; public ushort edidManufactureId, edidProductCodeId; public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME { public HEADER header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO { public HEADER header; public uint value, colorEncoding, bitsPerColorChannel; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint numModes, [Out] byte[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME info);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME info);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);
}

// ============================================================ 50. USB plug log

public sealed class UsbEvent
{
    public DateTime Time { get; set; }
    public bool Connected { get; set; }
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
}

public static class UsbLog
{
    private const string FileName = "usb_log.json";
    private static List<UsbEvent>? _log;
    private static Dictionary<string, string>? _present;
    public static List<UsbEvent> Log => _log ??= Store.Load<List<UsbEvent>>(FileName);
    public static event Action<UsbEvent>? Changed;

    public static Dictionary<string, string> Present() => _present ?? Scan();

    /// <summary>Compares the USB devices now with the last look and records what came and went.</summary>
    public static void Poll()
    {
        var now = Scan();
        if (_present != null)
        {
            var events = new List<UsbEvent>();
            foreach (var (id, name) in now.Where(kv => !_present.ContainsKey(kv.Key))) events.Add(new UsbEvent { Time = DateTime.Now, Connected = true, Name = name, Id = id });
            foreach (var (id, name) in _present.Where(kv => !now.ContainsKey(kv.Key))) events.Add(new UsbEvent { Time = DateTime.Now, Connected = false, Name = name, Id = id });
            if (events.Count > 0)
            {
                Log.InsertRange(0, events);
                if (Log.Count > 1000) Log.RemoveRange(1000, Log.Count - 1000);
                Store.Save(FileName, Log);
                foreach (var e in events) Changed?.Invoke(e);
            }
        }
        _present = now;
    }

    /// <summary>USB devices present now (id → name), hubs left out.</summary>
    public static Dictionary<string, string> Scan()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var set = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, 0x2 | 0x4); // DIGCF_PRESENT | DIGCF_ALLCLASSES
        if (set == new IntPtr(-1)) return map;
        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            var sb = new char[512];
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                if (!SetupDiGetDeviceInstanceId(set, ref data, sb, sb.Length, out int len)) continue;
                var id = new string(sb, 0, Math.Max(0, len - 1));
                if (!id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) && !id.StartsWith(@"USBSTOR\", StringComparison.OrdinalIgnoreCase)) continue;
                if (id.Contains("ROOT_HUB", StringComparison.OrdinalIgnoreCase) || id.Contains("&MI_", StringComparison.OrdinalIgnoreCase)) continue;
                string name = Prop(set, ref data, BusReportedDesc) ?? Reg(set, ref data, 0x0C) ?? Reg(set, ref data, 0x00) ?? id;
                if (name.Contains("Hub", StringComparison.OrdinalIgnoreCase) || name.Contains("ハブ")) continue;
                map[id] = name;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return map;
    }

    private static readonly DEVPROPKEY BusReportedDesc = new() { fmtid = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), pid = 4 };

    private static string? Prop(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key)
    {
        var buf = new byte[1024];
        if (!SetupDiGetDeviceProperty(set, ref d, ref key, out uint type, buf, (uint)buf.Length, out uint size, 0) || type != 0x12) return null;
        var s = System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        return s.Length > 0 ? s : null;
    }

    private static string? Reg(IntPtr set, ref SP_DEVINFO_DATA d, uint prop)
    {
        var buf = new byte[1024];
        if (!SetupDiGetDeviceRegistryProperty(set, ref d, prop, out _, buf, (uint)buf.Length, out uint size)) return null;
        var s = System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        return s.Length > 0 ? s : null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct DEVPROPKEY { public Guid fmtid; public uint pid; }
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string? enumerator, IntPtr hwnd, uint flags);
    [DllImport("setupapi.dll")] private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA data, [Out] char[] id, int size, out int required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type, byte[] buffer, uint size, out uint required, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr set, ref SP_DEVINFO_DATA data, uint property, out uint regType, byte[] buffer, uint size, out uint required);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}

// ============================================================ 51. batteries of wireless devices

public sealed record DeviceBattery(string Name, int Percent, string Kind);

public static class DeviceBatteries
{
    public static async Task<List<DeviceBattery>> Read()
    {
        var json = await Ps.Run("""
$out = @()
$key = '{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2'
Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match '^(BTHENUM|BTHLE|BTHLEDEVICE|BTHHFENUM)\\' } | ForEach-Object {
  $p = Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName $key -ErrorAction SilentlyContinue
  if ($p -and $p.Data -ne $null) { $out += [ordered]@{ n = $_.FriendlyName; p = [int]$p.Data; k = 'Bluetooth' } }
}
Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue | ForEach-Object { $out += [ordered]@{ n = $_.Name; p = [int]$_.EstimatedChargeRemaining; k = 'バッテリー' } }
$out | ConvertTo-Json -Compress
""", 60000);
        return J.Items(J.Parse(json)).Select(e => new DeviceBattery(J.S(e, "n"), (int)(J.N(e, "p") ?? 0), J.S(e, "k")))
            .Where(b => b.Name.Length > 0).GroupBy(b => b.Name).Select(g => g.First()).OrderBy(b => b.Percent).ToList();
    }
}

// ============================================================ 52. UPS

public sealed class UpsState
{
    public bool Present, OnBattery, Laptop;
    public int Percent;
    public TimeSpan? Remaining;
    public DateTime? Since;
    public bool ShutdownStarted;
}

public sealed class UpsWatch
{
    private readonly Hub _hub;
    private (bool Lid, bool Ups, bool Batteries, bool ShortTerm)? _caps;
    public UpsState State { get; private set; } = new();

    public UpsWatch(Hub hub) => _hub = hub;

    /// <summary>Called every few seconds: notices the switch to battery, and shuts down in time when told to.</summary>
    public void Poll()
    {
        _caps ??= Caps();
        var b = Battery.Now();
        var st = State;
        st.Laptop = _caps.Value.Lid;
        st.Present = b.Present && (_caps.Value.ShortTerm || _caps.Value.Ups || !_caps.Value.Lid);
        st.Percent = b.Percent;
        st.Remaining = b.Remaining;
        if (!st.Present) return;
        bool onBattery = !b.OnAc;
        var s = _hub.Settings;
        if (onBattery && !st.OnBattery)
        {
            st.Since = DateTime.Now;
            _ = _hub.UiInvoke(() => _hub.Raise(new Alert { Key = "ups:on", Level = Level.Bad, Title = "停電です。UPS の電池で動いています", Detail = $"電池 {b.Percent}%" + (s.UpsShutdown ? $"。{s.UpsPercent}% を下回るか {s.UpsMinutes} 分たったら自動でシャットダウンします" : "。作業を保存してください") }));
        }
        else if (!onBattery && st.OnBattery)
        {
            _ = _hub.UiInvoke(() => _hub.Raise(new Alert { Key = "ups:off", Level = Level.Info, Title = "電気が戻りました", Detail = st.Since is DateTime since ? $"電池で動いていたのは {Fmt.Span(DateTime.Now - since)} でした" : "" }));
            if (st.ShutdownStarted) { Cancel(); st.ShutdownStarted = false; }
            st.Since = null;
        }
        st.OnBattery = onBattery;
        if (onBattery && s.UpsShutdown && !st.ShutdownStarted && (b.Percent <= s.UpsPercent || (s.UpsMinutes > 0 && st.Since is DateTime t && DateTime.Now - t >= TimeSpan.FromMinutes(s.UpsMinutes))))
        {
            st.ShutdownStarted = true;
            try { Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 60 /c \"PC健康モニター: 停電のため 60 秒後にシャットダウンします\"") { UseShellExecute = false, CreateNoWindow = true }); } catch (Exception) { }
            _ = _hub.UiInvoke(() => _hub.Raise(new Alert { Key = "ups:shutdown", Level = Level.Bad, Title = "60 秒後にシャットダウンします (停電)", Detail = "止めるには「周辺機器・測定」の画面で「シャットダウンを取り消す」を押してください。" }));
        }
    }

    public static void Cancel()
    {
        try { Process.Start(new ProcessStartInfo("shutdown.exe", "/a") { UseShellExecute = false, CreateNoWindow = true }); } catch (Exception) { }
    }

    /// <summary>SYSTEM_POWER_CAPABILITIES: lid present, UPS present, batteries present, batteries are short-term (a UPS).</summary>
    private static (bool, bool, bool, bool) Caps()
    {
        var buf = new byte[128];
        if (CallNtPowerInformation(4, IntPtr.Zero, 0, buf, (uint)buf.Length) != 0) return (true, false, false, false);
        return (buf[2] != 0, buf[12] != 0, buf[30] != 0, buf[31] != 0);
    }

    [DllImport("powrprof.dll")] private static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputLength, [Out] byte[] output, uint outputLength);
}
