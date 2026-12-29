using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
namespace OpenSkydive;

internal static class WorkspaceApps
{
    // The planner can refer to a user-named application. It cannot supply executables or arguments.
    static readonly Dictionary<string, string[]> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["notepad"] = ["记事本", "notepad"],
        ["calculator"] = ["计算器", "calculator"],
#if DEVTOOLS
        ["practice"] = ["练习场", "practice"],
#endif
        ["msedge"] = ["edge", "msedge", "浏览器"],
        ["chrome"] = ["chrome", "谷歌浏览器"],
        ["winword"] = ["word", "微软文档"],
        ["excel"] = ["excel"],
        ["mspaint"] = ["画图", "paint"],
        ["explorer"] = ["文件资源管理器", "资源管理器"],
        ["firefox"] = ["firefox", "火狐"]
    };
    internal static string Canonical(string name)
    {
        foreach (var (app, aliases) in Names)
            if (aliases.Contains(name, StringComparer.OrdinalIgnoreCase)) return app;
        return name;
    }
    // Only launch a user-named machine registration, with no arguments.
    internal static string? Installed(string name, string goal)
    {
        string key;
        try { key = Requested(name, goal); }
        catch (InvalidOperationException) { return null; }
        return Registered(key);
    }
    internal static string? Registered(string key)
    {
        if (!Regex.IsMatch(key, @"^[\p{L}\p{N} _-]{2,48}$") || Native.IsBlocked(key) ||
            Regex.IsMatch(key, "setup|install|update|terminal|shell|script|unins|console", RegexOptions.IgnoreCase)) return null;
        var roots = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath).Where(x => x.Length > 0).Select(x => x + "\\").ToArray();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var entry = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + key + ".exe");
            if (entry?.GetValue(null) is not string path) continue;
            path = path.Trim('"');
            if (!Path.IsPathFullyQualified(path) || !Path.GetFileName(path).Equals(key + ".exe", StringComparison.OrdinalIgnoreCase)) continue;
            path = Path.GetFullPath(path);
            if (roots.Any(root => path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) && File.Exists(path)) return path;
        }
        return null;
    }
    internal static async Task<Target> Launch(string path, CancellationToken ct)
    {
        var before = Native.Windows().Select(t => t.Handle).ToHashSet();
        ct.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        ApiSettings.StripKeys(info);
        using var process = Process.Start(info);
        for (int i = 0; i < 75; i++)
        {
            await Task.Delay(140, ct);
            var windows = Native.Windows().Where(t => !before.Contains(t.Handle) &&
                t.Process.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)).ToList();
            if (windows.Count == 1)
            {
                using var owner = Process.GetProcessById(windows[0].Pid);
                if (string.Equals(owner.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase))
                    return windows[0];
            }
        }
        throw new InvalidOperationException("应用已启动，但未找到唯一的匹配窗口。");
    }
    public static string Requested(string name, string goal)
    {
        var key = name.Trim();
        if (key.Length < 2 || key.Length > 64 || key.IndexOfAny(['\\', '/', ':', '\n', '\r']) >= 0)
            throw new InvalidOperationException("无效的应用名。");
        foreach (var (app, aliases) in Names)
            if (app.Equals(key, StringComparison.OrdinalIgnoreCase) || aliases.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                if (aliases.Any(a => goal.Contains(a, StringComparison.OrdinalIgnoreCase))) return app;
                throw new InvalidOperationException("指令中没有指定要切换到该应用，已停止。");
            }
        if (goal.Contains(key, StringComparison.OrdinalIgnoreCase)) return key;
        throw new InvalidOperationException("只能切换到本次指令明确指定的应用。");
    }
}
