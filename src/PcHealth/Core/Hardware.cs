using System.Diagnostics.Eventing.Reader;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PcHealth.Core;

/// <summary>SSD life, crashes (blue screens), boot time and update checks.</summary>
public static class Hardware
{
    // ---------------- SSD life

    public sealed record SsdLife(string Name, string Media, double? Wear, double? Hours, string Health, double? ReadErrors, string Verdict, Level Level);

    public static DateTime? HelperDataTime(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            return DateTimeOffset.FromUnixTimeMilliseconds((long)doc.RootElement.GetProperty("ms").GetDouble()).LocalDateTime;
        }
        catch (Exception) { return null; }
    }

    public static List<SsdLife> SsdLives()
    {
        var list = new List<SsdLife>();
        try
        {
            var file = Helper.SsdFile;
            if (!File.Exists(file)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var history = LoadWear();
            bool changed = false;
            foreach (var d in doc.RootElement.GetProperty("disks").EnumerateArray())
            {
                string name = Str(d, "name"), media = Str(d, "media");
                double? wear = Num(d, "wear"), hours = Num(d, "hours"), errors = Num(d, "readErrors");
                string health = Str(d, "health");
                string key = Str(d, "serial") is { Length: > 0 } sn ? sn : name;
                if (wear != null)
                {
                    if (!history.TryGetValue(key, out var h)) history[key] = h = new();
                    if (h.Count == 0 || h[^1].Wear != wear) { h.Add(new WearPoint(DateTime.Today.ToString("yyyy-MM-dd"), wear.Value)); changed = true; }
                }
                var (verdict, level) = Predict(wear, hours, history.GetValueOrDefault(key), health, errors);
                list.Add(new SsdLife(name, media, wear, hours, health, errors, verdict, level));
            }
            if (changed) SaveWear(history);
        }
        catch (Exception) { }
        return list;
    }

    private static (string, Level) Predict(double? wear, double? hours, List<WearPoint>? history, string health, double? errors)
    {
        if (!string.IsNullOrEmpty(health) && health != "Healthy")
            return ($"Windows が「{health}」と判定しています。大事なデータを今すぐ別の場所にコピーしてください。", Level.Bad);
        if (errors is > 0)
            return ($"直せなかった読み取りエラーが {errors:0} 回あります。バックアップをおすすめします。", Level.Warn);
        if (wear == null) return ("この SSD は寿命の情報を出していません", Level.Info);
        double left = 100 - wear.Value;
        if (wear.Value >= 90) return ($"寿命の {wear:0}% を使いました。交換の準備をしてください。", Level.Bad);
        // pace from our own record (two different readings at least 30 days apart)
        if (history is { Count: >= 2 } && DateTime.TryParse(history[0].Date, out var d0) && DateTime.TryParse(history[^1].Date, out var d1) && (d1 - d0).TotalDays >= 30)
        {
            double perYear = (history[^1].Wear - history[0].Wear) / (d1 - d0).TotalDays * 365;
            if (perYear > 0) return ($"残り {left:0}%。このペース (年 {perYear:0.#}%) だと あと約 {left / perYear:0} 年", wear >= 70 ? Level.Warn : Level.Ok);
        }
        if (wear.Value > 0 && hours is > 0)
        {
            double remainingHours = hours.Value * left / wear.Value;
            double perDay = RecordedHoursPerDay();
            double years = remainingHours / perDay / 365;
            return ($"残り {left:0}%。1日 {perDay:0} 時間使うと あと約 {(years > 30 ? "30 年以上" : $"{years:0} 年")}", wear >= 70 ? Level.Warn : Level.Ok);
        }
        if (wear.Value == 0) return ("寿命はまだほとんど減っていません (使用量 0%)", Level.Ok);
        return ($"残り {left:0}%", wear >= 70 ? Level.Warn : Level.Ok);
    }

    /// <summary>How many hours a day this PC is on, from the minute record (8 h when there is too little).</summary>
    internal static double RecordedHoursPerDay()
    {
        var days = Recorder.Days().Where(d => d < DateTime.Today).Take(14).ToList();
        if (days.Count < 3) return 8;
        return Math.Clamp(days.Average(d => Recorder.LoadDay(d).Count) / 60.0, 1, 24);
    }

    private sealed record WearPoint(string Date, double Wear);
    private static string WearFile => Path.Combine(App.DataDir, "ssd-wear.json");

    private static Dictionary<string, List<WearPoint>> LoadWear()
    {
        try { if (File.Exists(WearFile)) return JsonSerializer.Deserialize<Dictionary<string, List<WearPoint>>>(File.ReadAllText(WearFile)) ?? new(); }
        catch (Exception) { }
        return new();
    }

    private static void SaveWear(Dictionary<string, List<WearPoint>> w)
    {
        try { File.WriteAllText(WearFile, JsonSerializer.Serialize(w)); } catch (Exception) { }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static double? Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    // ---------------- crashes

    public sealed record Crash(DateTime Time, string Kind, string Code, string Meaning, string Detail, string? Driver);

    /// <summary>Blue screens and sudden power losses in the last <paramref name="days"/> days, from the System log (no admin needed).</summary>
    public static List<Crash> Crashes(int days = 180)
    {
        var list = new List<Crash>();
        long ms = days * 86400000L;
        string q = $"*[System[(EventID=1001 or EventID=41 or EventID=6008) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, q) { ReverseDirection = true });
            for (var e = reader.ReadEvent(); e != null && list.Count < 60; e = reader.ReadEvent())
            {
                using (e)
                {
                    var t = e.TimeCreated ?? DateTime.Now;
                    string provider = e.ProviderName ?? "";
                    if (e.Id == 1001 && provider.Contains("WER-SystemErrorReporting"))
                    {
                        string text = "";
                        try { text = e.FormatDescription() ?? ""; } catch (Exception) { }
                        if (text.Length == 0 && e.Properties.Count > 0) text = string.Join(" ", e.Properties.Select(p => p.Value?.ToString()));
                        var m = Regex.Match(text, @"0x[0-9a-fA-F]{8}");
                        string code = m.Success ? Norm(m.Value) : "?";
                        list.Add(new Crash(t, "ブルースクリーン", code, Meaning(code), FirstLine(text), DriverIn(text)));
                    }
                    else if (e.Id == 41 && provider.Contains("Kernel-Power"))
                    {
                        long bc = 0;
                        try { bc = Convert.ToInt64(e.Properties[0].Value); } catch (Exception) { }
                        if (bc != 0)
                        {
                            string code = "0x" + bc.ToString("X8");
                            if (!list.Any(c => c.Code == code && Math.Abs((c.Time - t).TotalMinutes) < 10))
                                list.Add(new Crash(t, "ブルースクリーン (再起動の記録)", code, Meaning(code), "前回、ブルースクリーンで止まったあとに起動しました", null));
                        }
                        else
                            list.Add(new Crash(t, "突然の電源断", "—", "正しく終了せずに電源が切れました", "停電・電源ボタンの長押し・電源ユニットや部品の不調・フリーズで強制終了したときに残ります", null));
                    }
                    else if (e.Id == 6008 && !list.Any(c => Math.Abs((c.Time - t).TotalMinutes) < 5))
                        list.Add(new Crash(t, "予期しないシャットダウン", "—", "前回のシャットダウンが正常ではありませんでした", "", null));
                }
            }
        }
        catch (Exception) { }
        return list.OrderByDescending(c => c.Time).ToList();
    }

    private static string Norm(string hex) => "0x" + Convert.ToInt64(hex, 16).ToString("X8");
    private static string FirstLine(string s) => s.Split('\n').FirstOrDefault()?.Trim() ?? "";

    private static string? DriverIn(string text)
    {
        var m = Regex.Match(text, @"\b([A-Za-z0-9_\-]{2,40}\.sys)\b");
        return m.Success ? m.Groups[1].Value : null;
    }

    public static string Meaning(string code) => code.ToUpperInvariant() switch
    {
        "0X000000D1" => "DRIVER_IRQL_NOT_LESS_OR_EQUAL: ドライバーが不正なメモリに触れました (ネットワーク・音声・USB のドライバーが多い)",
        "0X0000000A" => "IRQL_NOT_LESS_OR_EQUAL: ドライバーかメモリの不調",
        "0X0000003B" => "SYSTEM_SERVICE_EXCEPTION: ドライバー (特に GPU) の不具合が多い",
        "0X0000007E" => "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED: ドライバーの不具合",
        "0X00000050" => "PAGE_FAULT_IN_NONPAGED_AREA: メモリかドライバー、ウイルス対策ソフトの不調",
        "0X0000001A" => "MEMORY_MANAGEMENT: メモリ (RAM) の不調が多い。XMP を切るかメモリ診断を",
        "0X00000124" => "WHEA_UNCORRECTABLE_ERROR: ハードウェアのエラー (CPU の電圧・オーバークロック・熱)",
        "0X00000101" => "CLOCK_WATCHDOG_TIMEOUT: CPU が応答しません (オーバークロック・BIOS・CPU の不調)",
        "0X00000116" => "VIDEO_TDR_FAILURE: GPU が応答せずドライバーが復旧できませんでした",
        "0X00000117" => "VIDEO_TDR_TIMEOUT_DETECTED: GPU の応答がありませんでした",
        "0X00000133" => "DPC_WATCHDOG_VIOLATION: ドライバー (SSD・ストレージ系が多い) が長く処理を止めました",
        "0X000000EF" => "CRITICAL_PROCESS_DIED: Windows の大事なプロセスが止まりました (システムファイルの破損など)",
        "0X0000009F" => "DRIVER_POWER_STATE_FAILURE: スリープや復帰でドライバーが応答しませんでした",
        "0X00000139" => "KERNEL_SECURITY_CHECK_FAILURE: ドライバーかメモリの破損",
        "0X0000007F" => "UNEXPECTED_KERNEL_MODE_TRAP: ハードウェアかドライバーの不調",
        "0X000000C2" => "BAD_POOL_CALLER: ドライバーの不具合",
        "0X00000019" => "BAD_POOL_HEADER: ドライバーかメモリの不調",
        "0X00000154" => "UNEXPECTED_STORE_EXCEPTION: ストレージ (SSD) かドライバーの不調",
        "0X000000F4" => "CRITICAL_OBJECT_TERMINATION: ストレージの不調が多い",
        "0X0000012B" => "FAULTY_HARDWARE_CORRUPTED_PAGE: メモリの故障の可能性",
        "0X000001CA" => "SYNTHETIC_WATCHDOG_TIMEOUT: システムが長く応答しませんでした",
        _ => "原因の種類はこのコードで調べられます",
    };

    /// <summary>Crash dump files listed by the admin helper.</summary>
    public static List<(string File, DateTime Time)> Dumps()
    {
        var list = new List<(string, DateTime)>();
        try
        {
            var f = Helper.CrashFile;
            if (!File.Exists(f)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            foreach (var d in doc.RootElement.GetProperty("dumps").EnumerateArray())
                list.Add((Str(d, "file"), DateTime.TryParse(Str(d, "time"), out var t) ? t : DateTime.MinValue));
        }
        catch (Exception) { }
        return list;
    }

    // ---------------- boot

    public sealed record Boot(DateTime Time, double BootSec, double MainSec, double PostSec);
    public sealed record SlowItem(DateTime Time, int Id, string Name, string File, double TotalMs, double DegradeMs)
    {
        public string Kind => Id switch { 101 => "アプリ", 102 => "ドライバー", 103 => "サービス", 106 => "バックグラウンドの最適化", 109 => "デバイス", _ => "その他" };
    }

    /// <summary>Boot timings from the admin helper (Windows only lets administrators read them).</summary>
    public static (List<Boot> Boots, List<SlowItem> Slow) Boots()
    {
        var boots = new List<Boot>();
        var slow = new List<SlowItem>();
        try
        {
            var f = Helper.BootFile;
            if (!File.Exists(f)) return (boots, slow);
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            foreach (var b in doc.RootElement.GetProperty("boots").EnumerateArray())
                boots.Add(new Boot(DateTime.TryParse(Str(b, "time"), out var t) ? t : DateTime.MinValue, (Num(b, "bootMs") ?? 0) / 1000, (Num(b, "mainMs") ?? 0) / 1000, (Num(b, "postMs") ?? 0) / 1000));
            foreach (var s in doc.RootElement.GetProperty("slow").EnumerateArray())
                slow.Add(new SlowItem(DateTime.TryParse(Str(s, "time"), out var t) ? t : DateTime.MinValue, (int)(Num(s, "id") ?? 0), Str(s, "name"), Str(s, "file"), Num(s, "totalMs") ?? 0, Num(s, "degradeMs") ?? 0));
        }
        catch (Exception) { }
        return (boots, slow);
    }

    /// <summary>Without the helper: the time from Windows starting to the user signing in, from the System log.</summary>
    public static List<(DateTime Start, double Seconds)> BootsFromSystemLog()
    {
        var list = new List<(DateTime, double)>();
        try
        {
            var starts = new List<DateTime>();
            using (var r = new EventLogReader(new EventLogQuery("System", PathType.LogName, "*[System[Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12]]") { ReverseDirection = true }))
                for (var e = r.ReadEvent(); e != null && starts.Count < 10; e = r.ReadEvent()) using (e) starts.Add(e.TimeCreated ?? DateTime.MinValue);
            var logons = new List<DateTime>();
            using (var r = new EventLogReader(new EventLogQuery("System", PathType.LogName, "*[System[Provider[@Name='Microsoft-Windows-Winlogon'] and EventID=7001]]") { ReverseDirection = true }))
                for (var e = r.ReadEvent(); e != null && logons.Count < 40; e = r.ReadEvent()) using (e) logons.Add(e.TimeCreated ?? DateTime.MinValue);
            foreach (var s in starts)
            {
                var first = logons.Where(l => l > s && l < s.AddMinutes(30)).DefaultIfEmpty(DateTime.MinValue).Min();
                if (first != DateTime.MinValue) list.Add((s, (first - s).TotalSeconds));
            }
        }
        catch (Exception) { }
        return list;
    }

    // ---------------- update checks (only when the user presses the button)

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static Hardware() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) PcHealthMonitor/1.0");

    public sealed record UpdateInfo(string Installed, string? Latest, string? Date, string? Url, bool? Newer, string Note);

    /// <summary>"32.0.16.1088" → "610.88".</summary>
    public static string NvidiaVersion(string wmi)
    {
        var digits = wmi.Replace(".", "");
        if (digits.Length < 5) return wmi;
        var last5 = digits[^5..];
        return $"{int.Parse(last5[..3])}.{last5[3..]}";
    }

    public static async Task<UpdateInfo> CheckNvidia(string gpuName, string wmiVersion)
    {
        string installed = NvidiaVersion(wmiVersion);
        if (!gpuName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return new UpdateInfo(wmiVersion, null, null, null, null, "NVIDIA 以外の GPU は、メーカーのサイトで確認してください");
        string xml = await Http.GetStringAsync("https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3");
        string want = gpuName.Replace("NVIDIA ", "", StringComparison.OrdinalIgnoreCase).Trim();
        string? pfid = null, psid = null;
        foreach (Match m in Regex.Matches(xml, @"<LookupValue ParentID=""(\d+)""[^>]*>\s*<Name>([^<]+)</Name>\s*<Value>(\d+)</Value>"))
        {
            string name = m.Groups[2].Value.Replace("NVIDIA ", "").Trim();
            if (name.Equals(want, StringComparison.OrdinalIgnoreCase)) { psid = m.Groups[1].Value; pfid = m.Groups[3].Value; break; }
        }
        if (pfid == null) return new UpdateInfo(installed, null, null, "https://www.nvidia.com/ja-jp/drivers/", null, $"「{gpuName}」が NVIDIA の一覧に見つかりませんでした");
        string url = $"https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&psid={psid}&pfid={pfid}&osID=135&languageCode=1041&beta=0&isWHQL=1&dltype=-1&dch=1&upCRD=0&qnf=0&sort1=0&numberOfResults=1";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        var info = doc.RootElement.GetProperty("IDS")[0].GetProperty("downloadInfo");
        string latest = info.GetProperty("Version").GetString() ?? "";
        string date = info.TryGetProperty("ReleaseDateTime", out var rd) ? rd.GetString() ?? "" : "";
        string details = info.TryGetProperty("DetailsURL", out var du) ? Uri.UnescapeDataString(du.GetString() ?? "") : "https://www.nvidia.com/ja-jp/drivers/";
        bool newer = double.TryParse(latest, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var l) &&
                     double.TryParse(installed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var i) && l > i;
        return new UpdateInfo(installed, latest, date, details, newer, newer ? "新しいドライバーがあります (NVIDIA App か下のリンクから入れられます)" : "最新です");
    }

    public static (string Maker, string Product, string Bios) BoardInfo()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return ((k?.GetValue("BaseBoardManufacturer") as string ?? "").Trim(), (k?.GetValue("BaseBoardProduct") as string ?? "").Trim(), (k?.GetValue("BIOSVersion") as string ?? "").Trim());
    }

    public static async Task<UpdateInfo> CheckBios()
    {
        var (maker, product, bios) = BoardInfo();
        if (!maker.Contains("ASUS", StringComparison.OrdinalIgnoreCase))
            return new UpdateInfo(bios, null, null, $"https://www.google.com/search?q={Uri.EscapeDataString(maker + " " + product + " BIOS")}", null, $"{maker} の BIOS は自動で確認できません。リンクからメーカーのサイトで確認してください");
        string url = $"https://www.asus.com/support/api/product.asmx/GetPDBIOS?website=global&model={Uri.EscapeDataString(product)}&pdhashedid=&cpu=";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        foreach (var o in doc.RootElement.GetProperty("Result").GetProperty("Obj").EnumerateArray())
        {
            if (o.GetProperty("Name").GetString() != "BIOS") continue;
            var f = o.GetProperty("Files")[0];
            string latest = f.GetProperty("Version").GetString() ?? "";
            string date = f.TryGetProperty("ReleaseDate", out var rd) ? rd.GetString() ?? "" : "";
            string link = $"https://www.asus.com/jp/supportonly/{Uri.EscapeDataString(product)}/helpdesk_bios/";
            bool newer = int.TryParse(latest, out var l) && int.TryParse(Regex.Match(bios, @"\d+").Value, out var i) && l > i;
            string note = newer
                ? "新しい BIOS があります。更新は停電で壊れる危険があるので、時間のあるときに説明をよく読んで行ってください (CPU の安定性の修正が入っていることがあります)"
                : "最新です";
            return new UpdateInfo(bios, latest, date, link, newer, note);
        }
        return new UpdateInfo(bios, null, null, null, null, "ASUS の情報に BIOS が見つかりませんでした");
    }
}
