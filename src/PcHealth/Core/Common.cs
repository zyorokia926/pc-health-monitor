using System.Diagnostics.Eventing.Reader;
using System.Text.Json;

namespace PcHealth.Core;

/// <summary>Where settings and records live: next to the exe for the portable copy, else %LOCALAPPDATA%\PcHealth.</summary>
public static class Paths
{
    /// <summary>A file with this name next to the exe makes the copy portable.</summary>
    public const string PortableMarker = "portable.txt";

    public static string ExeDir => Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory) ?? AppContext.BaseDirectory;

    public static bool Portable
    {
        get
        {
            try { return System.IO.File.Exists(Path.Combine(ExeDir, PortableMarker)); } catch (Exception) { return false; }
        }
    }

    public static readonly string Data = Portable
        ? Path.Combine(ExeDir, "PcHealthData")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcHealth");

    public static string File(string name) => Path.Combine(Data, name);
}

/// <summary>Small helpers for reading the JSON our PowerShell scripts print.</summary>
public static class J
{
    public static JsonElement? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var doc = JsonDocument.Parse(text.Trim());
            return doc.RootElement.Clone();
        }
        catch (Exception) { return null; }
    }

    /// <summary>An array's items, a single object as one item (ConvertTo-Json drops the array for one row).</summary>
    public static IEnumerable<JsonElement> Items(JsonElement? e)
    {
        if (e is not { } x) yield break;
        if (x.ValueKind == JsonValueKind.Array) foreach (var i in x.EnumerateArray()) yield return i;
        else if (x.ValueKind == JsonValueKind.Object) yield return x;
    }

    public static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? Items(v) : Enumerable.Empty<JsonElement>();

    public static string S(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            _ => "",
        };
    }

    public static double? N(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) return d;
        return null;
    }

    public static bool B(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && v.GetString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true));

    public static DateTime? D(JsonElement e, string name) =>
        DateTime.TryParse(S(e, name), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime() : null;
}

/// <summary>Loads and saves one JSON file in the data folder.</summary>
public static class Store
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = false, IncludeFields = true };

    /// <summary>Reads the file; if it is broken (cut off by a power loss), the backup copy from the save before.</summary>
    public static T Load<T>(string name) where T : class, new() => SafeFile.LoadJson<T>(Paths.File(name), Opts) ?? new T();

    public static void Save<T>(string name, T value)
    {
        try { SafeFile.Write(Paths.File(name), JsonSerializer.Serialize(value, Opts), backup: true); }
        catch (Exception ex) { ErrorLog.Write("save " + name, ex); }
    }
}

/// <summary>
/// Writes files so that a power cut or crash in the middle of a save leaves either the old or the new
/// content, never an empty or half-written file: the text goes to a .tmp file that is flushed to the disk,
/// then takes the real file's place. With <c>backup</c>, the previous version stays as name.bak.
/// </summary>
public static class SafeFile
{
    public static void Write(string path, string text, bool backup = false, System.Text.Encoding? encoding = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var enc = encoding ?? new System.Text.UTF8Encoding(false);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            var pre = enc.GetPreamble();
            if (pre.Length > 0) fs.Write(pre);
            fs.Write(enc.GetBytes(text));
            fs.Flush(true);
        }
        if (backup && System.IO.File.Exists(path) && new FileInfo(path).Length > 0)
        {
            try { System.IO.File.Replace(tmp, path, path + ".bak", true); return; }
            catch (Exception) { try { System.IO.File.Copy(path, path + ".bak", true); } catch (Exception) { } } // FAT/exFAT USB drives cannot replace
        }
        System.IO.File.Move(tmp, path, true);
    }

    /// <summary>
    /// Parses the file, falling back to its .bak copy. A file that exists but cannot be read is kept
    /// as name.broken so nothing is lost silently. Returns null when neither copy can be used.
    /// </summary>
    public static T? LoadJson<T>(string path, JsonSerializerOptions? opts = null) where T : class
    {
        bool mainBroken = false;
        foreach (var f in new[] { path, path + ".bak" })
        {
            try
            {
                if (!System.IO.File.Exists(f)) continue;
                var text = System.IO.File.ReadAllText(f);
                if (text.Trim().Trim('\0').Length == 0) { if (f == path) mainBroken = true; continue; }
                var v = JsonSerializer.Deserialize<T>(text.TrimStart((char)0xFEFF), opts);
                if (v != null)
                {
                    if (mainBroken) ErrorLog.Note($"{Path.GetFileName(path)} が壊れていたので、1つ前の保存から読み込みました");
                    return v;
                }
            }
            catch (Exception)
            {
                if (f == path) mainBroken = true;
            }
        }
        if (mainBroken)
        {
            try { System.IO.File.Copy(path, path + ".broken", true); } catch (Exception) { }
            ErrorLog.Note($"{Path.GetFileName(path)} が壊れていて読めませんでした (控えを {Path.GetFileName(path)}.broken に残しました)");
        }
        return null;
    }
}

/// <summary>
/// The app's own error record (error.log in the data folder). The same error is written once a minute
/// at most, and the file is rotated at 512 KB, so a fault that repeats every second cannot fill the disk.
/// </summary>
public static class ErrorLog
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime Last, int Skipped)> Seen = new();
    public static string FilePath => Paths.File("error.log");
    /// <summary>Errors recorded since this copy started.</summary>
    public static int Count { get; private set; }
    public static event Action? Written;

    public static void Write(string where, Exception ex)
    {
        string key = where + "|" + ex.GetType().FullName + "|" + ex.Message + "|" + ex.StackTrace?.Split('\n').FirstOrDefault();
        lock (Gate)
        {
            int skipped = 0;
            if (Seen.TryGetValue(key, out var s))
            {
                if (DateTime.Now - s.Last < TimeSpan.FromMinutes(1)) { Seen[key] = (s.Last, s.Skipped + 1); return; }
                skipped = s.Skipped;
            }
            Seen[key] = (DateTime.Now, 0);
            Count++;
            Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{where}] v{Version}{(skipped > 0 ? $" (この1分で同じエラーがほかに {skipped} 回)" : "")}\n{ex}\n\n");
        }
        try { Written?.Invoke(); } catch (Exception) { }
    }

    /// <summary>A plain line (not an exception), e.g. a settings file that had to be restored.</summary>
    public static void Note(string text)
    {
        lock (Gate) Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [note] v{Version}\n{text}\n\n");
    }

    public static string Version => typeof(ErrorLog).Assembly.GetName().Version?.ToString(3) ?? "?";

    private static void Append(string text)
    {
        try
        {
            Directory.CreateDirectory(Paths.Data);
            var f = FilePath;
            if (System.IO.File.Exists(f) && new FileInfo(f).Length > 512 * 1024) System.IO.File.Move(f, Paths.File("error.old.log"), true);
            System.IO.File.AppendAllText(f, text);
        }
        catch (Exception) { }
    }

    /// <summary>The newest part of the log (for the support summary), or "" when there is none.</summary>
    public static string Tail(int maxChars = 6000)
    {
        try
        {
            if (!System.IO.File.Exists(FilePath)) return "";
            var t = System.IO.File.ReadAllText(FilePath);
            return t.Length <= maxChars ? t : "…\n" + t[^maxChars..];
        }
        catch (Exception) { return ""; }
    }
}

/// <summary>One event read from a Windows log.</summary>
public sealed record Ev(DateTime Time, int Id, string Provider, string Message, IList<object?> Props);

public static class EventReader
{
    /// <summary>Reads events newest first. <paramref name="filter"/> goes inside System[...], e.g. "Provider[@Name='X'] and (EventID=41)".</summary>
    public static List<Ev> Read(string log, string filter, int days, int max = 200, bool message = true)
    {
        var list = new List<Ev>();
        long ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        string query = $"*[System[{filter} and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true });
            for (var e = reader.ReadEvent(); e != null && list.Count < max; e = reader.ReadEvent())
            {
                using (e)
                {
                    string msg = "";
                    if (message) { try { msg = e.FormatDescription() ?? ""; } catch (Exception) { } }
                    var props = new List<object?>();
                    try { foreach (var p in e.Properties) props.Add(p.Value); } catch (Exception) { }
                    list.Add(new Ev(e.TimeCreated ?? DateTime.Now, e.Id, e.ProviderName ?? "", msg.Trim(), props));
                }
            }
        }
        catch (Exception) { }
        return list;
    }

    public static string FirstLine(string s, int max = 160)
    {
        var line = s.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0) ?? "";
        return line.Length > max ? line[..max] + "…" : line;
    }
}

/// <summary>What the app changed on this PC, with a way back where there is one (feature: undo history).</summary>
public sealed class Change
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public DateTime Time { get; set; } = DateTime.Now;
    /// <summary>startup, dns, powerplan, cleanup, delete, service, other.</summary>
    public string Kind { get; set; } = "other";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>Data the undo needs (for example the old DNS servers); empty = cannot be undone.</summary>
    public string Undo { get; set; } = "";
    public bool Undone { get; set; }
    public bool CanUndo => Undo.Length > 0 && !Undone;
}

public static class ChangeLog
{
    private const string FileName = "changes.json";
    private static List<Change>? _items;
    public static event Action? Changed;

    public static List<Change> Items => _items ??= Store.Load<List<Change>>(FileName);

    public static void Add(string kind, string title, string detail = "", string undo = "")
    {
        Items.Insert(0, new Change { Kind = kind, Title = title, Detail = detail, Undo = undo });
        if (Items.Count > 500) Items.RemoveRange(500, Items.Count - 500);
        Store.Save(FileName, Items);
        Changed?.Invoke();
    }

    public static void MarkUndone(Change c)
    {
        c.Undone = true;
        Store.Save(FileName, Items);
        Changed?.Invoke();
    }

    /// <summary>Runs the way back for one change. Returns a message for the user.</summary>
    public static async Task<string> UndoAsync(Change c)
    {
        if (!c.CanUndo) return "この変更は元に戻せません。";
        try
        {
            switch (c.Kind)
            {
                case "startup":
                {
                    // Undo = "name|on" or "name|off": the state to go back to
                    var parts = c.Undo.Split('|');
                    var item = Startup.Read().FirstOrDefault(i => i.Name == parts[0]);
                    if (item == null) return "そのスタートアップ項目が見つかりません。";
                    var err = Startup.SetEnabled(item, parts.ElementAtOrDefault(1) == "on");
                    if (err != null) return err;
                    break;
                }
                case "powerplan":
                    if (!PowerPlan.SetActive(c.Undo)) return "電源プランを戻せませんでした。";
                    break;
                case "dns":
                {
                    // Undo = "ifIndex|dhcp" or "ifIndex|1.1.1.1,8.8.8.8"
                    var parts = c.Undo.Split('|');
                    if (!await DnsBench.Apply(int.Parse(parts[0]), parts[1] == "dhcp" ? null : parts[1].Split(','), record: false)) return "管理者の許可がなかったため戻せませんでした。";
                    break;
                }
                case "delete":
                    System.Diagnostics.Process.Start("explorer.exe", "shell:RecycleBinFolder");
                    return "ごみ箱を開きました。戻したいファイルを右クリックして「元に戻す」を選んでください。";
                default:
                    return "この変更は元に戻せません。";
            }
            MarkUndone(c);
            return "元に戻しました。";
        }
        catch (Exception ex) { return "戻せませんでした: " + ex.Message; }
    }
}

/// <summary>Moves files to the recycle bin (can be restored) and records it.</summary>
public static class Recycle
{
    public static (int Files, long Bytes, int Failed) Files(IEnumerable<string> paths, string what)
    {
        int n = 0, failed = 0; long bytes = 0;
        foreach (var p in paths)
        {
            try
            {
                long len = File.Exists(p) ? new FileInfo(p).Length : 0;
                if (Directory.Exists(p))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                n++;
                bytes += len;
            }
            catch (Exception) { failed++; }
        }
        if (n > 0) ChangeLog.Add("delete", $"{what}: {n} 個をごみ箱へ移動", Fmt.Bytes(bytes), undo: "recycle");
        return (n, bytes, failed);
    }
}

/// <summary>Short confirmation dialogs.</summary>
public static class Ask
{
    public static bool Yes(string text, string title = "PC健康モニター", bool warn = false)
    {
        var owner = System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive);
        var r = owner != null
            ? System.Windows.MessageBox.Show(owner, Loc.T(text), title, System.Windows.MessageBoxButton.YesNo, warn ? System.Windows.MessageBoxImage.Warning : System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No)
            : System.Windows.MessageBox.Show(Loc.T(text), title, System.Windows.MessageBoxButton.YesNo, warn ? System.Windows.MessageBoxImage.Warning : System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No);
        return r == System.Windows.MessageBoxResult.Yes;
    }

    public static void Info(string text, string title = "PC健康モニター")
    {
        var owner = System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive);
        if (owner != null) System.Windows.MessageBox.Show(owner, Loc.T(text), title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        else System.Windows.MessageBox.Show(Loc.T(text), title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }

    public static void Open(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); } catch (Exception) { }
    }

    public static void Reveal(string path)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); } catch (Exception) { }
    }
}

public static class TaskExt
{
    /// <summary>
    /// For a task raced against a timeout (Task.WhenAny) and then left behind: its later failure (the socket
    /// being closed under it) is looked at here, so it is not reported as an unobserved task error.
    /// </summary>
    public static Task Observed(this Task t)
    {
        t.ContinueWith(x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        return t;
    }

    public static Task<T> Observed<T>(this Task<T> t)
    {
        t.ContinueWith(x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        return t;
    }
}
