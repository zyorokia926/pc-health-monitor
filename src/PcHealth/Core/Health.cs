namespace PcHealth.Core;

public sealed record Issue(string Key, Level Level, string Title, string Detail);

public sealed class Alert
{
    public string Key = "";
    public Level Level;
    public string Title = "";
    public string Detail = "";
    public DateTime Time = DateTime.Now;
    public bool IsRead;
}

/// <summary>Turns measurements into problems, advice and one overall score.</summary>
public static class Health
{
    public static readonly Dictionary<string, string> EventTitle = new()
    {
        ["unexpected-shutdown"] = "予期しないシャットダウン",
        ["bluescreen"] = "ブルースクリーン (停止エラー)",
        ["hardware-error"] = "ハードウェアのエラー (WHEA)",
        ["disk-error"] = "ディスクのエラー",
        ["threat"] = "Defender が脅威を検出",
        ["defender-off"] = "Defender の保護が止まった",
        ["service-crash"] = "サービスが異常終了",
        ["app-crash"] = "アプリのクラッシュ",
        ["app-hang"] = "アプリが応答なしで終了",
    };

    public static string TitleOf(HealthEvent e) => EventTitle.TryGetValue(e.Kind, out var t) ? t : $"イベント {e.Id}";

    public static List<Issue> Current(Snapshot? s, History h, DefenderState? d, bool pendingReboot)
    {
        var o = new List<Issue>();
        if (s != null)
        {
            var last = h.Cpu.Take(60);
            if (last.Length >= 60 && last.All(v => v >= 90))
                o.Add(new("cpu-high", Level.Warn, "CPU が1分以上 90% を超えています", "重い処理が続いています。「プロセス」で CPU を使っているアプリを確認してください。"));
            double mem = s.MemPercent;
            if (mem >= 95) o.Add(new("mem-high", Level.Bad, $"メモリがほぼ一杯です ({mem:0}%)", "動作が極端に遅くなります。使っていないアプリを閉じてください。"));
            else if (mem >= 88) o.Add(new("mem-high", Level.Warn, $"メモリの使用率が高めです ({mem:0}%)", "メモリを多く使うアプリを閉じると余裕ができます。"));
            if (s.CommitLimit > 0 && s.CommitUsed / (double)s.CommitLimit >= 0.9)
                o.Add(new("commit-high", Level.Warn, "コミット済みメモリが上限に近づいています", $"{Fmt.Bytes(s.CommitUsed)} / {Fmt.Bytes(s.CommitLimit)}。上限に達するとアプリが落ちることがあります。"));
            if (s.Gpu?.Temp is double gt)
            {
                if (gt >= 88) o.Add(new("gpu-temp", Level.Bad, $"GPU が高温です ({gt:0}°C)", "ファンの回転・ケースの吸排気・ほこりを確認してください。"));
                else if (gt >= 82) o.Add(new("gpu-temp", Level.Warn, $"GPU の温度が高めです ({gt:0}°C)", "長く続くようなら冷却を見直してください。"));
            }
            if (s.Acpi is double a && a >= 85) o.Add(new("acpi-temp", Level.Warn, $"マザーボード付近が高温です ({a:0}°C)", "ケース内に熱がこもっている可能性があります。"));
            foreach (var disk in s.Disks)
            {
                if (disk.Temp is not double t) continue;
                string name = $"{disk.Model} ({disk.Letters})";
                if (t >= 80) o.Add(new($"ssd-{disk.Number}", Level.Bad, $"SSD が高温です: {name} ({t:0}°C)", "性能が落ち、寿命も縮みます。ヒートシンクを付けてください。"));
                else if (t >= 70) o.Add(new($"ssd-{disk.Number}", Level.Warn, $"SSD の温度が高めです: {name} ({t:0}°C)", "ヒートシンクやエアフローを確認してください。"));
                if (disk.Wear is double w && w >= 80) o.Add(new($"wear-{disk.Number}", Level.Warn, $"SSD の消耗が {w:0}% に達しています: {name}", "大事なデータのバックアップと交換の準備をしてください。"));
            }
        }
        foreach (var v in DriveInfo.GetDrives())
        {
            try
            {
                if (v.DriveType != DriveType.Fixed || !v.IsReady || v.TotalSize <= 0) continue;
                double freeP = v.AvailableFreeSpace * 100.0 / v.TotalSize;
                string drive = v.Name.TrimEnd('\\');
                if (v.AvailableFreeSpace < 10L * 1024 * 1024 * 1024 || freeP < 5)
                    o.Add(new($"vol-{drive}", Level.Bad, $"{drive} の空きがほとんどありません ({Fmt.Bytes((ulong)v.AvailableFreeSpace)})", "更新の失敗や動作不良の原因になります。不要なファイルを消すか移動してください。"));
                else if (v.AvailableFreeSpace < 30L * 1024 * 1024 * 1024 || freeP < 10)
                    o.Add(new($"vol-{drive}", Level.Warn, $"{drive} の空きが少なくなっています ({Fmt.Bytes((ulong)v.AvailableFreeSpace)})", "大きなフォルダを探して整理してください。"));
            }
            catch (Exception) { }
        }
        if (d != null && (!d.Realtime || !d.Antivirus))
            o.Add(new("defender-rt", Level.Bad, "Defender のリアルタイム保護がオフです", "Windows セキュリティでオンに戻してください。"));
        if (d != null && d.SigAgeDays >= 3 && d.SigAgeDays < 10000)
            o.Add(new("defender-sig", Level.Warn, $"ウイルス定義が {d.SigAgeDays} 日前のままです", "Windows Update か Windows セキュリティで更新してください。"));
        if (pendingReboot)
            o.Add(new("reboot", Level.Info, "更新を終えるための再起動が待っています", "都合のよいときに再起動してください。"));
        return o.OrderByDescending(i => i.Level).ToList();
    }

    public static List<Issue> Advice(StaticInfo? info, DefenderState? d, List<HealthEvent> events, Dictionary<string, bool?> firewall)
    {
        var o = new List<Issue>();
        foreach (var (profile, on) in firewall)
            if (on == false) o.Add(new($"fw-{profile}", Level.Warn, $"ファイアウォールが {profile} ネットワークでオフです", "Windows セキュリティ → ファイアウォールとネットワーク保護 でオンにしてください。"));
        if (info == null) return o;
        var mods = info.Modules;
        if (mods.Count > 0)
        {
            var rated = mods.Where(m => m.Rated != null).Select(m => m.Rated!.Value).ToList();
            int slowest = mods.Min(m => m.Configured > 0 ? m.Configured : m.Speed);
            int? ratedMin = rated.Count > 0 ? rated.Min() : null;
            if (ratedMin != null && slowest < ratedMin)
                o.Add(new("xmp-off", Level.Warn, $"メモリが定格より遅く動いています ({slowest} / {ratedMin}MHz)", "BIOS で XMP (D.O.C.P.) を有効にすると定格の速さになります。有効にした後は安定性テストを。"));
            else if (ratedMin != null)
            {
                bool recentCrash = events.Any(e => e.Kind == "unexpected-shutdown" && DateTime.Now - e.Time < TimeSpan.FromDays(1));
                o.Add(new("xmp-on", recentCrash ? Level.Info : Level.Ok, $"メモリは定格の {slowest}MHz で動作中 (XMP 有効)",
                    recentCrash ? "直近24時間に予期しないシャットダウンがあります。XMP を有効にした直後なら、OCCT や TestMem5 で安定性テストをしてください。" : $"{mods.Count} 枚 × {mods[0].Gb:0}GB"));
            }
            var parts = mods.Select(m => m.Part).Distinct().ToList();
            if (parts.Count > 1)
                o.Add(new("mixed-ram", Level.Info, $"メモリの型番が {parts.Count} 種類混ざっています", string.Join(" / ", parts) + "。相性で不安定になる場合は速度を少し下げると安定します。"));
        }
        if (info.Microcode != null && System.Text.RegularExpressions.Regex.IsMatch(info.CpuName, "13th Gen|14th Gen|i[579]-1[34]\\d{3}"))
        {
            int mc = Convert.ToInt32(info.Microcode[2..], 16);
            if (mc < 0x12F) o.Add(new("microcode", Level.Warn, $"CPU マイクロコードが {info.Microcode} です", "Intel 13/14世代の安定性対策の最新は 0x12F。マザーボードメーカー公式の新しい BIOS で更新できます。"));
            else o.Add(new("microcode", Level.Ok, $"CPU マイクロコード {info.Microcode} (最新の対策済み)", ""));
        }
        if (info.BiosDate is DateTime bd && (DateTime.Now - bd).TotalDays > 365)
            o.Add(new("bios-old", Level.Info, $"BIOS {info.BiosVersion} は {(int)((DateTime.Now - bd).TotalDays / 30)} か月前のものです", $"{info.Board}。更新はメーカー公式サイトから。"));
        if (info.Hags is int hags && hags != 2)
            o.Add(new("hags", Level.Info, "GPU スケジューリングがオフです", "設定 → ディスプレイ → グラフィック → 既定のグラフィック設定 で「ハードウェア アクセラレータによる GPU スケジューリング」をオン (要再起動)。"));
        int startup = Startup.Read().Count(s => s.Enabled);
        if (startup > 15)
            o.Add(new("startup", Level.Info, $"自動起動のアプリが {startup} 個あります", "「スタートアップ」で使わないものをオフにすると起動が速くなります。"));
        if (d != null && d.FullScanAgeDays > 10000)
            o.Add(new("fullscan", Level.Info, "Defender のフルスキャンが一度もされていません", "PC を使わない時間に一度実行しておくと安心です。"));
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (up.TotalDays > 14) o.Add(new("uptime", Level.Info, $"{(int)up.TotalDays} 日間再起動していません", "ときどき再起動すると動作が安定します。"));
        return o.OrderByDescending(i => i.Level).ToList();
    }

    public static (int Score, Level Level, string Label) Verdict(List<Issue> issues, IEnumerable<Alert> alerts, List<Issue> advice)
    {
        double score = 100;
        foreach (var i in issues) score -= i.Level switch { Level.Bad => 25, Level.Warn => 10, Level.Info => 2, _ => 0 };
        double ap = 0;
        foreach (var a in alerts) if (!a.IsRead) ap += a.Level switch { Level.Bad => 10, Level.Warn => 4, _ => 0 };
        score -= Math.Min(30, ap);
        foreach (var a in advice) score -= a.Level switch { Level.Warn => 5, Level.Info => 1, _ => 0 };
        int s = (int)Math.Clamp(Math.Round(score), 0, 100);
        var level = s >= 85 ? Level.Ok : s >= 60 ? Level.Warn : Level.Bad;
        return (s, level, level == Level.Ok ? "良好" : level == Level.Warn ? "注意" : "要対応");
    }
}
