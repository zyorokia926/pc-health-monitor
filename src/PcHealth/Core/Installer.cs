using System.Diagnostics;
using Microsoft.Win32;

namespace PcHealth.Core;

/// <summary>Per-user install (no admin): copies the exe, adds shortcuts and an "Apps &amp; features" entry.</summary>
public static class Installer
{
    public const string AppName = "PC健康モニター";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PcHealth";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PcHealth");
    public static string InstalledExe => Path.Combine(InstallDir, "PcHealth.exe");
    private static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
    private static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");

    /// <summary>True when this copy should show the setup screen instead of the app.</summary>
    public static bool IsSetupRun(string[] args)
    {
        if (args.Contains("--install")) return true;
        if (args.Length > 0) return false;
        string self = Environment.ProcessPath ?? "";
        string name = Path.GetFileNameWithoutExtension(self);
        return name.Contains("setup", StringComparison.OrdinalIgnoreCase) || name.Contains("セットアップ");
    }

    public static bool IsInstalled => File.Exists(InstalledExe);

    public static bool RunningFromInstallDir =>
        string.Equals(Path.GetFullPath(Environment.ProcessPath ?? ""), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    /// <summary>Closes other running copies of the app (they hold the exe open).</summary>
    public static void StopOtherCopies()
    {
        int me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("PcHealth"))
        {
            if (p.Id == me) continue;
            try { p.Kill(); p.WaitForExit(5000); } catch (Exception) { }
        }
    }

    public static void Install(bool desktopShortcut, bool startWithWindows, Action<string> log)
    {
        log("起動中の PC健康モニターを閉じています…");
        StopOtherCopies();

        log("ファイルをコピーしています…");
        Directory.CreateDirectory(InstallDir);
        string src = Environment.ProcessPath ?? throw new InvalidOperationException("exe の場所が分かりません");
        for (int i = 0; ; i++)
        {
            try { File.Copy(src, InstalledExe, true); break; }
            catch (IOException) when (i < 10) { Thread.Sleep(400); }
        }

        log("ショートカットを作っています…");
        MakeShortcut(StartMenuLink, InstalledExe, "", "CPU・メモリ・GPU・温度・ネットワーク・LAN の機器を見守ります");
        if (desktopShortcut) MakeShortcut(DesktopLink, InstalledExe, "", "PC健康モニターを開く");
        else if (File.Exists(DesktopLink)) File.Delete(DesktopLink);

        log("「アプリと機能」に登録しています…");
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey, true))
        {
            var ver = typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", ver);
            k.SetValue("Publisher", AppName);
            k.SetValue("DisplayIcon", $"\"{InstalledExe}\",0");
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
            k.SetValue("QuietUninstallString", $"\"{InstalledExe}\" --uninstall --quiet");
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
        }

        using (var run = Registry.CurrentUser.CreateSubKey(RunKey, true))
        {
            if (startWithWindows) run.SetValue("PcHealth", $"\"{InstalledExe}\" --minimized");
            else run.DeleteValue("PcHealth", false);
        }
        log("完了しました");
    }

    /// <summary>Removes everything Install added; data (settings, device list) only when asked.</summary>
    public static void Uninstall(bool removeData)
    {
        StopOtherCopies();
        foreach (var link in new[] { StartMenuLink, DesktopLink })
            try { if (File.Exists(link)) File.Delete(link); } catch (Exception) { }
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true)) run?.DeleteValue("PcHealth", false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcHealth");
        // the running exe cannot delete itself: a hidden PowerShell waits for this process to exit, then removes the folder
        string script = $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Start-Sleep -Seconds 1; " +
                        $"Remove-Item -LiteralPath '{InstallDir.Replace("'", "''")}' -Recurse -Force -ErrorAction SilentlyContinue" +
                        (removeData ? $"; Remove-Item -LiteralPath '{data.Replace("'", "''")}' -Recurse -Force -ErrorAction SilentlyContinue" : "");
        string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}")
        { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
    }

    private static void MakeShortcut(string path, string target, string args, string description)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell がありません");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic lnk = shell.CreateShortcut(path);
            lnk.TargetPath = target;
            lnk.Arguments = args;
            lnk.WorkingDirectory = Path.GetDirectoryName(target);
            lnk.IconLocation = target + ",0";
            lnk.Description = description;
            lnk.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }
}
