using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace PcHealth.Core;

/// <summary>The update feed: a small JSON file the publisher puts next to the setup exe.</summary>
public sealed class UpdateFeed
{
    public string Version { get; set; } = "";
    /// <summary>The setup exe: an https address, or a file path / file:// address for a shared folder.</summary>
    public string Url { get; set; } = "";
    public string? Notes { get; set; }
    /// <summary>SHA-256 of the setup exe in hex; when given, the download must match it.</summary>
    public string? Sha256 { get; set; }
}

/// <summary>
/// Checks the update feed set in the settings. When a newer version is listed it asks the user,
/// downloads the setup exe, checks its SHA-256, and runs it quietly (it closes this copy, replaces
/// the exe and starts the new one). Nothing is installed without the user saying yes.
/// </summary>
public static class Updater
{
    public static string? LastMessage { get; private set; }
    public static Version Current => typeof(App).Assembly.GetName().Version ?? new Version(1, 0, 0);
    private static bool _busy;

    /// <summary>Background check at startup and once a day.</summary>
    public static async Task Loop(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            if (App.Settings.AutoUpdateCheck && App.Settings.UpdateFeedUrl.Length > 0)
                await Application.Current.Dispatcher.InvokeAsync(async () => await Check(null, false)).Task.Unwrap();
            try { await Task.Delay(TimeSpan.FromHours(24), ct); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Checks once. <paramref name="manual"/> = the user pressed the button (also reports "up to date" and skipped versions).</summary>
    public static async Task<string> Check(Window? owner, bool manual)
    {
        if (_busy) return "確認中です";
        _busy = true;
        try
        {
            var s = App.Settings;
            if (s.UpdateFeedUrl.Length == 0) return LastMessage = "更新情報の場所が設定されていません";
            UpdateFeed? feed;
            try { feed = JsonSerializer.Deserialize<UpdateFeed>((await ReadText(s.UpdateFeedUrl)).TrimStart((char)0xFEFF), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
            catch (Exception ex) { return LastMessage = $"更新情報を読めませんでした: {ex.Message}"; }
            if (feed == null || !System.Version.TryParse(feed.Version, out var latest) || feed.Url.Length == 0)
                return LastMessage = "更新情報の形が正しくありません (version と url が必要です)";
            if (latest <= Current) return LastMessage = $"最新版です (いまの版 {Current.ToString(3)}、{DateTime.Now:M/d HH:mm} に確認)";
            if (!manual && s.SkippedVersion == feed.Version) return LastMessage = $"新しい版 {feed.Version} はスキップしました";

            string text = $"新しい版 {feed.Version} があります (いまの版 {Current.ToString(3)})。\n\n" +
                          (string.IsNullOrWhiteSpace(feed.Notes) ? "" : feed.Notes.Trim() + "\n\n") +
                          "いま入れ替えますか？ アプリはいったん閉じて、新しい版で開き直します。\n\n「いいえ」でこの版をスキップ、「キャンセル」で次回また聞きます。";
            var answer = owner != null
                ? MessageBox.Show(owner, text, "PC健康モニターの更新", MessageBoxButton.YesNoCancel, MessageBoxImage.Information)
                : MessageBox.Show(text, "PC健康モニターの更新", MessageBoxButton.YesNoCancel, MessageBoxImage.Information);
            if (answer == MessageBoxResult.No) { s.SkippedVersion = feed.Version; s.Save(); return LastMessage = $"{feed.Version} をスキップしました"; }
            if (answer != MessageBoxResult.Yes) return LastMessage = $"新しい版 {feed.Version} があります (まだ入れていません)";

            string dir = Path.Combine(App.DataDir, "update");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"PcHealth-setup-{feed.Version}.exe");
            try { await Download(Resolve(s.UpdateFeedUrl, feed.Url), file); }
            catch (Exception ex) { return LastMessage = $"ダウンロードできませんでした: {ex.Message}"; }
            if (!string.IsNullOrWhiteSpace(feed.Sha256))
            {
                string hash;
                using (var fs = File.OpenRead(file)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs));
                if (!hash.Equals(feed.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                    return LastMessage = "ダウンロードしたファイルが更新情報と一致しません。入れ替えを中止しました。";
                }
            }
            LastMessage = $"{feed.Version} に入れ替えています…";
            Process.Start(new ProcessStartInfo(file, "--install --quiet") { UseShellExecute = false, WorkingDirectory = dir });
            return LastMessage;
        }
        finally { _busy = false; }
    }

    private static string Resolve(string feedUrl, string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out _)) return url;
        // relative to the feed
        if (Uri.TryCreate(feedUrl, UriKind.Absolute, out var baseUri) && Uri.TryCreate(baseUri, url, out var u)) return u.ToString();
        return Path.Combine(Path.GetDirectoryName(feedUrl) ?? "", url);
    }

    private static bool IsLocal(string url, out string path)
    {
        path = url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var u))
        {
            if (u.IsFile) { path = u.LocalPath; return true; }
            return false;
        }
        return true;
    }

    private static async Task<string> ReadText(string url)
    {
        if (IsLocal(url, out var path)) return await File.ReadAllTextAsync(path);
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("https で始まる場所かファイルを指定してください");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        return await http.GetStringAsync(url);
    }

    private static async Task Download(string url, string file)
    {
        if (IsLocal(url, out var path)) { File.Copy(path, file, true); return; }
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("https で始まる場所かファイルを指定してください");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        await using var src = await http.GetStreamAsync(url);
        await using var dst = File.Create(file);
        await src.CopyToAsync(dst);
    }
}
