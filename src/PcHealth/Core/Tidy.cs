using System.Security.Cryptography;
using Microsoft.Win32;

namespace PcHealth.Core;

public sealed record FileHit(string Path, long Size, DateTime Written);

public static class Folders
{
    public static string Downloads
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
                if (k?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string p) return Environment.ExpandEnvironmentVariables(p);
            }
            catch (Exception) { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    /// <summary>The user's own folders: desktop, documents, pictures, videos, music, downloads.</summary>
    public static List<string> UserFolders() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), Downloads,
    }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Every file under the roots; skips folders it may not read, links and cloud-only files (opening them would download them).</summary>
    public static IEnumerable<FileInfo> Walk(IEnumerable<string> roots, CancellationToken ct)
    {
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        var stack = new Stack<string>(roots);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            if (!seen.Add(dir)) continue;
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(dir).EnumerateFiles("*", opts).ToList(); } catch (Exception) { continue; }
            foreach (var f in files)
            {
                // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS / OFFLINE: the data is in the cloud only
                if (((int)f.Attributes & 0x400000) != 0 || (f.Attributes & FileAttributes.Offline) != 0) continue;
                yield return f;
            }
            try { foreach (var d in new DirectoryInfo(dir).EnumerateDirectories("*", opts)) stack.Push(d.FullName); } catch (Exception) { }
        }
    }
}

// ============================================================ 29. duplicates

public sealed record DupGroup(long Size, List<FileHit> Files)
{
    public long Wasted => Size * (Files.Count - 1);
}

public static class Duplicates
{
    public static List<DupGroup> Find(IEnumerable<string> roots, long minSize, Action<string> progress, CancellationToken ct)
    {
        var bySize = new Dictionary<long, List<FileInfo>>();
        int n = 0;
        foreach (var f in Folders.Walk(roots, ct))
        {
            if (f.Length < minSize) continue;
            if (!bySize.TryGetValue(f.Length, out var l)) bySize[f.Length] = l = new();
            l.Add(f);
            if (++n % 500 == 0) progress($"{n:N0} 個のファイルを見ました");
        }
        var groups = new List<DupGroup>();
        var candidates = bySize.Where(kv => kv.Value.Count > 1).ToList();
        int done = 0;
        foreach (var (size, files) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (++done % 20 == 0) progress($"中身を比べています ({done:N0} / {candidates.Count:N0})");
            // first the first 64 KB, then the whole file, so most non-matches stop early
            foreach (var quick in files.GroupBy(f => Hash(f.FullName, 65536)).Where(g => g.Key != null && g.Count() > 1))
            {
                var full = size <= 65536 ? new[] { quick.AsEnumerable() } : quick.GroupBy(f => Hash(f.FullName, long.MaxValue)).Where(g => g.Key != null && g.Count() > 1).Select(g => g.AsEnumerable()).ToArray();
                foreach (var g in full)
                    groups.Add(new DupGroup(size, g.Select(f => new FileHit(f.FullName, f.Length, f.LastWriteTime)).OrderBy(f => f.Written).ToList()));
            }
        }
        return groups.OrderByDescending(g => g.Wasted).ToList();
    }

    private static string? Hash(string path, long limit)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 16];
            long left = limit;
            int r;
            while (left > 0 && (r = fs.Read(buf, 0, (int)Math.Min(buf.Length, left))) > 0) { sha.AppendData(buf, 0, r); left -= r; }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception) { return null; }
    }
}

// ============================================================ 30. big old files

public static class BigOld
{
    public static List<FileHit> Find(IEnumerable<string> roots, long minSize, int days, Action<string> progress, CancellationToken ct)
    {
        var cutoff = DateTime.Now.AddDays(-days);
        var list = new List<FileHit>();
        int n = 0;
        foreach (var f in Folders.Walk(roots, ct))
        {
            if (++n % 1000 == 0) progress($"{n:N0} 個のファイルを見ました");
            if (f.Length < minSize) continue;
            var last = f.LastWriteTime > f.LastAccessTime ? f.LastWriteTime : f.LastAccessTime;
            // NTFS updates the access time lazily (or not at all); use the newest of both
            if (last < cutoff) list.Add(new FileHit(f.FullName, f.Length, last));
        }
        return list.OrderByDescending(f => f.Size).Take(300).ToList();
    }
}

// ============================================================ 31. downloads folder

public sealed record DownloadGroup(string Key, string Title, string Advice, List<FileHit> Files)
{
    public long Bytes => Files.Sum(f => f.Size);
}

public static class DownloadsTidy
{
    private static readonly string[] Installers = { ".exe", ".msi", ".msix", ".appx", ".iso", ".dmg" };
    private static readonly string[] Archives = { ".zip", ".7z", ".rar", ".lzh", ".tar", ".gz" };

    public static List<DownloadGroup> Analyze()
    {
        var dir = Folders.Downloads;
        var groups = new List<DownloadGroup>();
        if (!Directory.Exists(dir)) return groups;
        var files = new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true }).Select(f => new FileHit(f.FullName, f.Length, f.LastWriteTime)).ToList();
        var dirs = new DirectoryInfo(dir).EnumerateDirectories().Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string key, string title, string advice, IEnumerable<FileHit> hits)
        {
            var l = hits.Where(h => used.Add(h.Path)).OrderByDescending(h => h.Size).ToList();
            if (l.Count > 0) groups.Add(new DownloadGroup(key, title, advice, l));
        }
        Add("installer", "インストールが終わったインストーラー (30日以上前)", "アプリを入れたあとのインストーラーは、もう一度入れるとき以外は使いません",
            files.Where(f => Installers.Contains(Path.GetExtension(f.Path).ToLowerInvariant()) && f.Written < DateTime.Now.AddDays(-30)));
        Add("extracted", "展開済みの圧縮ファイル", "同じ名前のフォルダーに展開してあります。中身はフォルダーに残っています",
            files.Where(f => Archives.Contains(Path.GetExtension(f.Path).ToLowerInvariant()) && dirs.Contains(Path.GetFileNameWithoutExtension(f.Path))));
        Add("copy", "同じファイルを何度もダウンロードしたもの ( (1) などが付いたもの)", "元のファイルと同じ大きさのものだけを出しています",
            files.Where(f =>
            {
                var name = Path.GetFileNameWithoutExtension(f.Path);
                var m = System.Text.RegularExpressions.Regex.Match(name, @"^(.*?)\s?\((\d+)\)$");
                if (!m.Success) return false;
                var orig = Path.Combine(dir, m.Groups[1].Value + Path.GetExtension(f.Path));
                return File.Exists(orig) && new FileInfo(orig).Length == f.Size;
            }));
        Add("partial", "途中で止まったダウンロード", "ブラウザーが残した書きかけのファイルです",
            files.Where(f => f.Path.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase) || f.Path.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || f.Path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)));
        Add("old", "90日以上さわっていないファイル", "必要なものは「ドキュメント」などに移しておくと探しやすくなります",
            files.Where(f => f.Written < DateTime.Now.AddDays(-90)));
        return groups;
    }
}

// ============================================================ 32. apps not used for a long time

public static class UnusedApps
{
    /// <summary>Installed apps with when they were last started (from Explorer's UserAssist record, no admin needed).</summary>
    public static List<InstalledApp> Read()
    {
        var apps = InstalledApps.Read().Where(a => !a.System).ToList();
        var runs = UserAssist();
        foreach (var a in apps)
        {
            if (a.Location.Length < 4) continue;
            var loc = a.Location.TrimEnd('\\') + "\\";
            foreach (var (path, last, count) in runs)
                if (path.StartsWith(loc, StringComparison.OrdinalIgnoreCase))
                {
                    if (a.LastUsed == null || last > a.LastUsed) a.LastUsed = last;
                    a.RunCount += count;
                }
        }
        return apps.OrderBy(a => a.LastUsed ?? DateTime.MinValue).ThenByDescending(a => a.SizeKb).ToList();
    }

    /// <summary>Program paths Explorer recorded as started, with the last time and the count (names are ROT13).</summary>
    public static List<(string Path, DateTime Last, int Count)> UserAssist()
    {
        var list = new List<(string, DateTime, int)>();
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.SystemDirectory,
            ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        };
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
            if (root == null) return list;
            foreach (var guid in root.GetSubKeyNames())
            {
                using var count = root.OpenSubKey(guid + @"\Count");
                if (count == null) continue;
                foreach (var name in count.GetValueNames())
                {
                    if (count.GetValue(name) is not byte[] data || data.Length < 68) continue;
                    var path = Rot13(name);
                    foreach (var (g, real) in known) if (path.StartsWith(g, StringComparison.OrdinalIgnoreCase)) path = real + path[g.Length..];
                    if (!path.Contains(":\\")) continue;
                    int runs = BitConverter.ToInt32(data, 4);
                    long ft = BitConverter.ToInt64(data, 60);
                    if (ft <= 0) continue;
                    list.Add((path, DateTime.FromFileTime(ft), runs));
                }
            }
        }
        catch (Exception) { }
        return list;
    }

    private static string Rot13(string s) => new(s.Select(c => c switch
    {
        >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
        >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
        _ => c,
    }).ToArray());

    /// <summary>Starts the app's own uninstaller (or Windows' app list when there is none).</summary>
    public static void Uninstall(InstalledApp a)
    {
        if (a.Uninstall.Length == 0) { Ask.Open("ms-settings:appsfeatures"); return; }
        try
        {
            var cmd = a.Uninstall.Trim();
            string exe, args;
            if (cmd.StartsWith('"')) { int e = cmd.IndexOf('"', 1); exe = cmd[1..e]; args = cmd[(e + 1)..].Trim(); }
            else
            {
                int e = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                exe = e > 0 ? cmd[..(e + 4)] : cmd;
                args = e > 0 ? cmd[(e + 4)..].Trim() : "";
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { UseShellExecute = true });
            ChangeLog.Add("other", $"「{a.Name}」のアンインストーラーを開きました", a.Uninstall);
        }
        catch (Exception) { Ask.Open("ms-settings:appsfeatures"); }
    }
}

// ============================================================ 33. Windows' own leftovers

public sealed class SystemLeftovers
{
    public long WindowsOld, UpdateDownloads, DeliveryOptimization;
    public bool WindowsOldExists;
}

public static class SystemClean
{
    public static string WindowsOldPath => Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Windows.old");

    public static SystemLeftovers Measure(CancellationToken ct)
    {
        var r = new SystemLeftovers { WindowsOldExists = Directory.Exists(WindowsOldPath) };
        if (r.WindowsOldExists) r.WindowsOld = Size(WindowsOldPath, ct);
        r.UpdateDownloads = Size(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"SoftwareDistribution\Download"), ct);
        r.DeliveryOptimization = Size(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"), ct);
        return r;
    }

    private static long Size(string dir, CancellationToken ct)
    {
        long n = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                ct.ThrowIfCancellationRequested();
                n += f.Length;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { }
        return n;
    }

    /// <summary>How big the component store (WinSxS) really is and what could be removed (DISM; admin).</summary>
    public static Task<string?> Analyze() => Elevated.Output("Dism.exe /Online /Cleanup-Image /AnalyzeComponentStore /English");

    /// <summary>Removes superseded update components (cannot be uninstalled afterwards) and the update download cache.</summary>
    public static async Task<string?> CleanUpdates()
    {
        var r = await Elevated.Output("""
Dism.exe /Online /Cleanup-Image /StartComponentCleanup /English
Stop-Service wuauserv,bits -Force -ErrorAction SilentlyContinue
Remove-Item "$env:windir\SoftwareDistribution\Download\*" -Recurse -Force -ErrorAction SilentlyContinue
Start-Service wuauserv,bits -ErrorAction SilentlyContinue
'更新の残りを片付けました'
""");
        if (r != null) ChangeLog.Add("cleanup", "古い Windows Update の部品と更新のダウンロード控えを削除", "元に戻せません");
        return r;
    }

    /// <summary>Deletes Windows.old (the previous Windows; going back to it is no longer possible afterwards).</summary>
    public static async Task<string?> RemoveWindowsOld()
    {
        var p = WindowsOldPath;
        var r = await Elevated.Output($$"""
takeown /F "{{p}}" /R /A /D Y | Out-Null
icacls "{{p}}" /grant *S-1-5-32-544:F /T /C /Q | Out-Null
Remove-Item -LiteralPath "{{p}}" -Recurse -Force -ErrorAction SilentlyContinue
if (Test-Path -LiteralPath "{{p}}") { '一部のファイルを消せませんでした。再起動のあともう一度試すか、ディスク クリーンアップの「以前の Windows のインストール」を使ってください' } else { 'Windows.old を削除しました' }
""");
        if (r != null) ChangeLog.Add("cleanup", "Windows.old (以前の Windows) を削除", "元に戻せません");
        return r;
    }
}

// ============================================================ 34. when will the disk be full

public static class DiskForecast
{
    private const string FileName = "diskfree.json";

    /// <summary>drive letter → date → free bytes (one point per day).</summary>
    public static Dictionary<string, Dictionary<string, long>> Load() => Store.Load<Dictionary<string, Dictionary<string, long>>>(FileName);

    public static void Record()
    {
        var all = Load();
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            var key = d.Name.TrimEnd('\\');
            if (!all.TryGetValue(key, out var days)) all[key] = days = new();
            days[today] = d.AvailableFreeSpace;
            foreach (var old in days.Keys.Where(k => string.CompareOrdinal(k, DateTime.Today.AddDays(-180).ToString("yyyy-MM-dd")) < 0).ToList()) days.Remove(old);
        }
        Store.Save(FileName, all);
    }

    public sealed record Forecast(string Drive, long Free, long Total, double BytesPerDay, double? DaysLeft, int Points);

    public static List<Forecast> Compute()
    {
        var all = Load();
        var list = new List<Forecast>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            var key = d.Name.TrimEnd('\\');
            var pts = all.GetValueOrDefault(key)?.Select(kv => (Day: DateTime.Parse(kv.Key), Free: (double)kv.Value)).Where(p => p.Day >= DateTime.Today.AddDays(-60)).OrderBy(p => p.Day).ToList() ?? new();
            double slope = 0;
            if (pts.Count >= 5)
            {
                double x0 = pts[0].Day.ToOADate();
                var xs = pts.Select(p => p.Day.ToOADate() - x0).ToArray();
                double mx = xs.Average(), my = pts.Average(p => p.Free);
                double sxx = xs.Sum(x => (x - mx) * (x - mx));
                if (sxx > 0) slope = xs.Zip(pts).Sum(t => (t.First - mx) * (t.Second.Free - my)) / sxx;
            }
            double perDay = -slope; // bytes used per day
            double? left = perDay > 1e6 ? d.AvailableFreeSpace / perDay : null;
            list.Add(new Forecast(key, d.AvailableFreeSpace, d.TotalSize, perDay, left, pts.Count));
        }
        return list;
    }
}

// ============================================================ 35. OneDrive files that will not sync

public sealed record SyncProblem(string Path, string Why);

public sealed class OneDriveReport
{
    public List<string> Roots = new();
    public long LocalBytes, CloudOnlyBytes;
    public int LocalFiles, CloudOnlyFiles, Pinned;
    public List<SyncProblem> Problems = new();
    public List<FileHit> Conflicts = new();
    public bool Running;
}

public static class OneDriveCheck
{
    private static readonly char[] Bad = { '"', '*', ':', '<', '>', '?', '|' };
    private static readonly HashSet<string> BadNames = new(StringComparer.OrdinalIgnoreCase) { ".lock", "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "LPT1", "LPT2", "LPT3", "_vti_" };

    public static List<string> Roots()
    {
        var roots = new List<string>();
        try
        {
            using var acc = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
            foreach (var name in acc?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var k = acc!.OpenSubKey(name);
                if (k?.GetValue("UserFolder") is string f && Directory.Exists(f)) roots.Add(f);
            }
        }
        catch (Exception) { }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static OneDriveReport Check(Action<string> progress, CancellationToken ct)
    {
        var r = new OneDriveReport { Roots = Roots(), Running = System.Diagnostics.Process.GetProcessesByName("OneDrive").Length > 0 };
        string machine = Environment.MachineName;
        int n = 0;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.System };
        foreach (var root in r.Roots)
        {
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(root).EnumerateFiles("*", opts); } catch (Exception) { continue; }
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                if (++n % 2000 == 0) progress($"{n:N0} 個のファイルを見ました");
                int attr = (int)f.Attributes;
                bool cloudOnly = (attr & 0x400000) != 0 || (attr & 0x1000) != 0;
                if (cloudOnly) { r.CloudOnlyFiles++; r.CloudOnlyBytes += f.Length; }
                else { r.LocalFiles++; r.LocalBytes += f.Length; }
                if ((attr & 0x80000) != 0) r.Pinned++;
                var name = f.Name;
                if (name.IndexOfAny(Bad) >= 0) r.Problems.Add(new SyncProblem(f.FullName, "使えない文字が名前に入っています"));
                else if (BadNames.Contains(Path.GetFileNameWithoutExtension(name)) || BadNames.Contains(name)) r.Problems.Add(new SyncProblem(f.FullName, "OneDrive で使えない名前です"));
                else if (name.EndsWith(' ') || name.EndsWith('.')) r.Problems.Add(new SyncProblem(f.FullName, "名前の最後が空白か「.」です"));
                if (f.FullName.Length > 400) r.Problems.Add(new SyncProblem(f.FullName, $"パスが長すぎます ({f.FullName.Length} 文字、上限 400)"));
                if (f.Length > 250L * 1024 * 1024 * 1024) r.Problems.Add(new SyncProblem(f.FullName, "250 GB を超えるファイルは同期できません"));
                var stem = Path.GetFileNameWithoutExtension(name);
                if (stem.EndsWith("-" + machine, StringComparison.OrdinalIgnoreCase) || System.Text.RegularExpressions.Regex.IsMatch(stem, "-" + System.Text.RegularExpressions.Regex.Escape(machine) + @"-\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    r.Conflicts.Add(new FileHit(f.FullName, f.Length, f.LastWriteTime));
            }
        }
        return r;
    }
}
