using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PcHealth.Core;

/// <summary>One app that winget can update.</summary>
public sealed record AppUpdate(string Name, string Id, string Version, string Available, string Source)
{
    /// <summary>winget cut the id short ("…") because the table was too narrow: it cannot be updated by id.</summary>
    public bool Truncated => Id.EndsWith('…');
}

/// <summary>
/// Updates of installed apps through winget (Windows Package Manager).
/// The list is read from "winget upgrade"; its table is aligned by display width
/// (Japanese letters take two columns), so the columns are cut by width, not by character count.
/// </summary>
public static class AppUpdates
{
    private const string SkipFile = "app-update-skip.json";

    /// <summary>Ids the user chose not to update (kept between runs).</summary>
    public static HashSet<string> Skipped
    {
        get => new(Store.Load<List<string>>(SkipFile), StringComparer.OrdinalIgnoreCase);
    }

    public static void SetSkipped(string id, bool skip)
    {
        var s = Skipped;
        if (skip) s.Add(id); else s.Remove(id);
        Store.Save(SkipFile, s.OrderBy(x => x).ToList());
    }

    public static string? WingetPath()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { var f = Path.Combine(dir.Trim(), "winget.exe"); if (File.Exists(f)) return f; }
            catch (Exception) { }
        }
        return null;
    }

    private static async Task<(int Code, string Output)> Run(string args, int timeoutMs, CancellationToken ct = default)
    {
        var exe = WingetPath() ?? throw new InvalidOperationException("winget が見つかりません");
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi)!;
        var read = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (Exception) { }
            ct.ThrowIfCancellationRequested();
            return (-1, "時間内に終わりませんでした");
        }
        return (p.ExitCode, await read);
    }

    /// <summary>Apps with a newer version. Problem is set when winget is missing or failed.</summary>
    public static async Task<(List<AppUpdate> Apps, string? Problem)> Available(CancellationToken ct = default)
    {
        if (WingetPath() == null)
            return (new(), "winget (アプリ インストーラー) が入っていません。Microsoft Store で「アプリ インストーラー」を入れると使えます");
        var (code, text) = await Run("upgrade --include-unknown --accept-source-agreements --disable-interactivity", 240000, ct);
        var apps = Parse(text);
        if (apps.Count == 0 && code != 0 && !Regex.IsMatch(text, "利用可能なアップグレード|No available upgrade|見つかりません|No installed package"))
            return (apps, $"winget の確認に失敗しました (コード 0x{code:X8})。インターネットにつながっているか確かめてください");
        return (apps, null);
    }

    /// <summary>Reads every table that winget printed (a header line, then a line of dashes, then rows).</summary>
    public static List<AppUpdate> Parse(string text)
    {
        var lines = Lines(text);
        var list = new List<AppUpdate>();
        for (int i = 1; i < lines.Count; i++)
        {
            if (!Regex.IsMatch(lines[i], @"^-{10,}\s*$")) continue;
            var cols = Starts(lines[i - 1]);
            if (cols.Count < 4) continue;
            for (int r = i + 1; r < lines.Count; r++)
            {
                string row = lines[r];
                if (row.Trim().Length == 0 || Width(row) < cols[3]) break;
                string Col(int c) => Slice(row, cols[c], c + 1 < cols.Count ? cols[c + 1] : int.MaxValue).Trim();
                var a = new AppUpdate(Col(0), Col(1), Col(2), Col(3), cols.Count > 4 ? Col(4) : "");
                if (a.Id.Length > 0 && a.Available.Length > 0) list.Add(a);
            }
        }
        return list.GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    /// <summary>Splits output into lines; progress spinners and bars (written with \r) are dropped.</summary>
    private static List<string> Lines(string text)
    {
        var res = new List<string>();
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            // a line rewritten with \r keeps only its last state
            var line = raw.Contains('\r') ? raw[(raw.LastIndexOf('\r') + 1)..] : raw;
            if (Regex.IsMatch(line, @"^\s*[-\\|/]\s*$")) continue;
            if (Regex.IsMatch(line, @"[█▒]")) continue;
            res.Add(line.TrimEnd());
        }
        return res;
    }

    /// <summary>Display columns where each header word starts.</summary>
    private static List<int> Starts(string header)
    {
        var res = new List<int>();
        int pos = 0;
        bool space = true;
        foreach (var r in header.EnumerateRunes())
        {
            bool isSpace = Rune.IsWhiteSpace(r);
            if (!isSpace && space) res.Add(pos);
            space = isSpace;
            pos += Width(r);
        }
        return res;
    }

    private static int Width(Rune r)
    {
        int c = r.Value;
        if (c < 0x1100) return 1;
        bool wide = c <= 0x115F || c is >= 0x2E80 and <= 0xA4CF || c is >= 0xAC00 and <= 0xD7A3 || c is >= 0xF900 and <= 0xFAFF
            || c is >= 0xFE30 and <= 0xFE4F || c is >= 0xFF00 and <= 0xFF60 || c is >= 0xFFE0 and <= 0xFFE6 || c is >= 0x1F300 and <= 0x1FAFF || c is >= 0x20000 and <= 0x3FFFD;
        return wide ? 2 : 1;
    }

    private static int Width(string s) => s.EnumerateRunes().Sum(Width);

    /// <summary>The part of a line between two display columns.</summary>
    private static string Slice(string line, int from, int to)
    {
        var sb = new StringBuilder();
        int pos = 0;
        foreach (var r in line.EnumerateRunes())
        {
            if (pos >= to) break;
            if (pos >= from) sb.Append(r.ToString());
            pos += Width(r);
        }
        return sb.ToString();
    }

    /// <summary>Updates one app silently. Some installers still ask for administrator permission (UAC).</summary>
    public static async Task<(bool Ok, string Message)> Upgrade(AppUpdate app, CancellationToken ct = default)
    {
        if (app.Truncated) return (false, "名前が長すぎて winget の表で切れているため、ここからは更新できません");
        string id = app.Id.Replace("\"", "");
        var (code, text) = await Run($"upgrade --id \"{id}\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", 30 * 60000, ct);
        bool reboot = unchecked((uint)code) == 0x8A150109;
        bool ok = code == 0 || reboot;
        string msg = ok ? $"{app.Version} → {app.Available}" + (reboot ? " (使うには再起動が必要です)" : "") : Meaning(code, text);
        if (ok) ChangeLog.Add("app-update", $"{app.Name} を更新", $"{app.Version} → {app.Available} (winget)");
        return (ok, msg);
    }

    private static string Meaning(int code, string text) => unchecked((uint)code) switch
    {
        // codes from winget's documentation (returnCodes); unknown ones show winget's own last line
        0x8A15002B => "新しい版を入れられませんでした (この PC に合う版がないか、すでに最新です)",
        0x8A150101 or 0x8A150103 => "アプリかそのファイルが使われているため更新できませんでした。アプリを閉じてからもう一度試してください",
        0x8A150102 => "ほかのインストールが動いています。終わってからもう一度試してください",
        0x8A150105 => "ディスクの空きが足りません",
        0x8A150107 or 0x8A150008 => "ダウンロードに失敗しました。インターネットにつながっているか確かめてください",
        0x8A150109 => "更新は入りましたが、使うには PC の再起動が必要です",
        0x8A15010A => "再起動が必要です。PC を再起動してからもう一度試してください",
        0x8A15010C => "取り消されました (管理者の確認で「いいえ」を押したときもこうなります)",
        0x8A150011 => "インストーラーの検証に失敗しました (ハッシュが合いません)。しばらくしてからもう一度試してください",
        0xFFFFFFFF => "時間内に終わりませんでした",
        _ => $"失敗しました (コード 0x{code:X8})" + (LastLine(text) is { Length: > 0 } l ? ": " + l : ""),
    };

    private static string LastLine(string text) =>
        Lines(text).Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ?? "";
}
