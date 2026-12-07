using System.Diagnostics;
using System.Windows.Media;
using Microsoft.Win32;

namespace PcHealth.Core;

public sealed class StartupItem
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string? Path { get; set; }
    public string? Publisher { get; set; }
    public string? Description { get; set; }
    public ImageSource? Icon { get; set; }
    public string Location { get; set; } = "";
    public bool Enabled { get; set; }
    public bool IsMachine { get; set; }
    internal RegistryKey Hive = Registry.CurrentUser;
    internal string ApprovedPath = "";
    internal string ValueName = "";
}

/// <summary>Programs that start with Windows: the Run keys and the Startup folders, with their on/off state.</summary>
public static class Startup
{
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupItem> Read()
    {
        var list = new List<StartupItem>();
        ReadRun(list, Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", "レジストリ (このユーザー)", false);
        ReadRun(list, Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", "レジストリ (すべてのユーザー)", true);
        ReadRun(list, Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", "レジストリ (すべてのユーザー, 32bit)", true);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, "スタートアップ フォルダー (このユーザー)", false);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, "スタートアップ フォルダー (すべてのユーザー)", true);
        return list.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void ReadRun(List<StartupItem> list, RegistryKey hive, string path, string approvedName, string where, bool machine)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            if (key == null) return;
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var cmd = key.GetValue(name)?.ToString() ?? "";
                var item = new StartupItem
                {
                    Name = name, Command = cmd, Location = where, IsMachine = machine,
                    Hive = hive, ApprovedPath = Approved + approvedName, ValueName = name,
                    Path = ExeOf(Environment.ExpandEnvironmentVariables(cmd)),
                };
                item.Enabled = IsEnabled(hive, item.ApprovedPath, name);
                Fill(item);
                list.Add(item);
            }
        }
        catch (Exception) { }
    }

    private static void ReadFolder(List<StartupItem> list, string folder, RegistryKey hive, string where, bool machine)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder))
            {
                var fileName = System.IO.Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var item = new StartupItem
                {
                    Name = System.IO.Path.GetFileNameWithoutExtension(file), Command = file, Location = where, IsMachine = machine,
                    Hive = hive, ApprovedPath = Approved + "StartupFolder", ValueName = fileName,
                    Path = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(file) ?? file : file,
                };
                item.Enabled = IsEnabled(hive, item.ApprovedPath, fileName);
                Fill(item);
                list.Add(item);
            }
        }
        catch (Exception) { }
    }

    private static void Fill(StartupItem item)
    {
        if (item.Path == null || !File.Exists(item.Path)) return;
        try
        {
            var v = FileVersionInfo.GetVersionInfo(item.Path);
            item.Publisher = string.IsNullOrWhiteSpace(v.CompanyName) ? null : v.CompanyName.Trim();
            item.Description = string.IsNullOrWhiteSpace(v.FileDescription) ? null : v.FileDescription.Trim();
        }
        catch (Exception) { }
        item.Icon = ProcessSampler.IconFor(item.Path);
    }

    public static string? ShortcutTarget(string lnk)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return null;
            dynamic shell = Activator.CreateInstance(t)!;
            dynamic sc = shell.CreateShortcut(lnk);
            string target = sc.TargetPath;
            return string.IsNullOrEmpty(target) ? null : target;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string? ExeOf(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            return end > 1 ? cmd[1..end] : null;
        }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? cmd[..(exe + 4)] : cmd.Split(' ')[0];
    }

    private static bool IsEnabled(RegistryKey hive, string approvedPath, string name)
    {
        try
        {
            using var k = hive.OpenSubKey(approvedPath);
            if (k?.GetValue(name) is byte[] b && b.Length > 0) return (b[0] & 1) == 0;
        }
        catch (Exception) { }
        return true;
    }

    /// <summary>Turns an item on or off the way Task Manager does. Returns an error message, or null.</summary>
    public static string? SetEnabled(StartupItem item, bool enabled)
    {
        try
        {
            using var k = item.Hive.CreateSubKey(item.ApprovedPath, true);
            var value = new byte[12];
            value[0] = enabled ? (byte)0x02 : (byte)0x03;
            if (!enabled) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(value, 4);
            k.SetValue(item.ValueName, value, RegistryValueKind.Binary);
            item.Enabled = enabled;
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return "すべてのユーザー向けの項目は、管理者権限がないと変更できません。タスク マネージャーから変更してください。";
        }
        catch (Exception e)
        {
            return e.Message;
        }
    }
}
