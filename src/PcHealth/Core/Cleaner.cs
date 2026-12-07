using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PcHealth.Core;

/// <summary>A kind of disposable files: where they are, how old they must be, and when it is safe.</summary>
public sealed class CleanItem
{
    public string Key = "", Name = "", Note = "";
    public List<string> Roots = new();
    /// <summary>Only files older than this are removed (in-use temp files are usually new).</summary>
    public TimeSpan MinAge = TimeSpan.Zero;
    /// <summary>Process names that must not be running (a browser holding its cache).</summary>
    public string[] BlockedBy = Array.Empty<string>();
    public bool DefaultOn = true;
    public bool IsRecycleBin;
    // measured
    public long Bytes;
    public int Files;
    public string? Blocked;
}

/// <summary>Finds and removes disposable files. Removal is permanent (not to the Recycle Bin).</summary>
public static class Cleaner
{
    private static string L(string rel) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), rel);

    public static List<CleanItem> Items()
    {
        var list = new List<CleanItem>
        {
            new() { Key = "temp", Name = "一時ファイル", Note = "アプリが作業用に置いたファイル (1日以上前のものだけ)", Roots = { Path.GetTempPath() }, MinAge = TimeSpan.FromHours(24) },
            new() { Key = "recycle", Name = "ごみ箱", Note = "ごみ箱の中身をすべて消します", IsRecycleBin = true, DefaultOn = false },
            new() { Key = "dumps", Name = "アプリのクラッシュ記録", Note = "アプリが落ちたときのメモリの写し (%LOCALAPPDATA%\\CrashDumps)", Roots = { L("CrashDumps") } },
            new() { Key = "wer", Name = "エラー報告", Note = "Microsoft に送るエラー報告の控え", Roots = { L(@"Microsoft\Windows\WER\ReportArchive"), L(@"Microsoft\Windows\WER\ReportQueue") } },
            new() { Key = "chrome", Name = "Google Chrome のキャッシュ", Note = "ページの表示を速くするための控え (ログイン状態や履歴は消えません)", BlockedBy = new[] { "chrome" },
                Roots = BrowserCaches(L(@"Google\Chrome\User Data")) },
            new() { Key = "edge", Name = "Microsoft Edge のキャッシュ", Note = "ページの表示を速くするための控え (ログイン状態や履歴は消えません)", BlockedBy = new[] { "msedge" },
                Roots = BrowserCaches(L(@"Microsoft\Edge\User Data")) },
            new() { Key = "firefox", Name = "Firefox のキャッシュ", Note = "ページの表示を速くするための控え", BlockedBy = new[] { "firefox" },
                Roots = Directory.Exists(L(@"Mozilla\Firefox\Profiles")) ? Directory.GetDirectories(L(@"Mozilla\Firefox\Profiles")).Select(p => Path.Combine(p, "cache2")).ToList() : new() },
            new() { Key = "shader", Name = "シェーダーのキャッシュ", Note = "ゲームの描画用の控え。消すと次にゲームを起動したとき少し時間がかかります", DefaultOn = false,
                Roots = { L("D3DSCache"), L(@"NVIDIA\DXCache"), L(@"NVIDIA\GLCache"), L(@"AMD\DxCache") } },
        };
        foreach (var i in list) i.Roots = i.Roots.Where(Directory.Exists).ToList();
        return list.Where(i => i.IsRecycleBin || i.Roots.Count > 0).ToList();
    }

    private static List<string> BrowserCaches(string userData)
    {
        var list = new List<string>();
        if (!Directory.Exists(userData)) return list;
        foreach (var profile in Directory.GetDirectories(userData))
        {
            string n = Path.GetFileName(profile);
            if (n != "Default" && !n.StartsWith("Profile ")) continue;
            foreach (var c in new[] { @"Cache\Cache_Data", "Code Cache", "GPUCache" }) list.Add(Path.Combine(profile, c));
        }
        list.Add(Path.Combine(userData, "ShaderCache"));
        list.Add(Path.Combine(userData, "GrShaderCache"));
        return list;
    }

    private static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    public static void Measure(CleanItem item)
    {
        item.Bytes = 0;
        item.Files = 0;
        item.Blocked = item.BlockedBy.FirstOrDefault(b => Process.GetProcessesByName(b).Length > 0) is { } running ? $"{running} を閉じると掃除できます" : null;
        if (item.IsRecycleBin)
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0) { item.Bytes = info.i64Size; item.Files = (int)info.i64NumItems; }
            return;
        }
        var cutoff = DateTime.Now - item.MinAge;
        foreach (var root in item.Roots)
        {
            try
            {
                foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", Deep))
                {
                    try
                    {
                        if (f.LastWriteTime > cutoff) continue;
                        item.Bytes += f.Length;
                        item.Files++;
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }
    }

    /// <summary>Deletes the item's files for good. Files in use are skipped. Returns (files, bytes) removed.</summary>
    public static (int Files, long Bytes) Clean(CleanItem item)
    {
        if (item.IsRecycleBin)
        {
            Measure(item);
            long before = item.Bytes;
            int n = item.Files;
            SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4); // no confirmation (we asked), no progress, no sound
            return (n, before);
        }
        if (item.BlockedBy.Any(b => Process.GetProcessesByName(b).Length > 0)) return (0, 0);
        int files = 0;
        long bytes = 0;
        var cutoff = DateTime.Now - item.MinAge;
        foreach (var root in item.Roots) CleanFolder(root, cutoff, ref files, ref bytes);
        return (files, bytes);
    }

    /// <summary>Removes old files under <paramref name="root"/>, then empty folders (never the root itself).</summary>
    public static void CleanFolder(string root, DateTime cutoff, ref int files, ref long bytes)
    {
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", Deep))
            {
                try
                {
                    if (f.LastWriteTime > cutoff) continue;
                    long len = f.Length;
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                    f.Delete();
                    files++;
                    bytes += len;
                }
                catch (Exception) { /* in use or protected: leave it */ }
            }
            foreach (var d in new DirectoryInfo(root).EnumerateDirectories("*", Deep).OrderByDescending(d => d.FullName.Length))
            {
                try { if (!d.EnumerateFileSystemInfos().Any()) d.Delete(); } catch (Exception) { }
            }
        }
        catch (Exception) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
}

/// <summary>One folder in the size map.</summary>
public sealed class SizeNode
{
    public string Path = "", Name = "";
    public long Size, OwnFiles;
    public int FileCount;
    public bool Denied;
    public SizeNode? Parent;
    public List<SizeNode> Dirs = new();
    /// <summary>The biggest files directly in this folder.</summary>
    public List<(string Name, long Size)> BigFiles = new();
}

/// <summary>Builds a map of folder sizes under a root, on a worker thread.</summary>
public static class SizeScanner
{
    public static SizeNode Scan(string root, CancellationToken ct, Action<long, long> progress)
    {
        var top = new SizeNode { Path = root, Name = root };
        long files = 0, bytes = 0;
        var sw = Stopwatch.StartNew();
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = false, ReturnSpecialDirectories = false };
        var stack = new Stack<SizeNode>();
        stack.Push(top);
        var order = new List<SizeNode>();
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var node = stack.Pop();
            order.Add(node);
            try
            {
                var di = new DirectoryInfo(node.Path);
                foreach (var f in di.EnumerateFiles("*", opts))
                {
                    long len;
                    try { len = f.Length; } catch (Exception) { continue; }
                    node.OwnFiles += len;
                    node.FileCount++;
                    files++;
                    bytes += len;
                    if (node.BigFiles.Count < 25 || len > node.BigFiles[^1].Size)
                    {
                        node.BigFiles.Add((f.Name, len));
                        node.BigFiles.Sort((a, b) => b.Size.CompareTo(a.Size));
                        if (node.BigFiles.Count > 25) node.BigFiles.RemoveAt(25);
                    }
                }
                foreach (var d in di.EnumerateDirectories("*", opts))
                {
                    var child = new SizeNode { Path = d.FullName, Name = d.Name, Parent = node };
                    node.Dirs.Add(child);
                    stack.Push(child);
                }
            }
            catch (Exception) { node.Denied = true; }
            if (sw.ElapsedMilliseconds > 200) { sw.Restart(); progress(files, bytes); }
        }
        // sizes bottom-up
        for (int i = order.Count - 1; i >= 0; i--)
        {
            var n = order[i];
            n.Size = n.OwnFiles + n.Dirs.Sum(d => d.Size);
            n.Dirs.Sort((a, b) => b.Size.CompareTo(a.Size));
        }
        progress(files, bytes);
        return top;
    }
}
