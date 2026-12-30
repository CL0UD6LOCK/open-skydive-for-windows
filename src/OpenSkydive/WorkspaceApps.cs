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
    // The AppsFolder label for a packaged editor can be localized even
    // though the model uses its English display name or process name.
    internal static IEnumerable<string> KnownNames(string name) =>
        Names.TryGetValue(Canonical(name), out var aliases) ? aliases : [];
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
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var entry = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + key + ".exe");
            if (entry?.GetValue(null) is not string path) continue;
            path = path.Trim('"');
            if (!Path.IsPathFullyQualified(path) || !Path.GetFileName(path).Equals(key + ".exe", StringComparison.OrdinalIgnoreCase)) continue;
            path = Path.GetFullPath(path);
            if (InProgramFiles(path) && File.Exists(path)) return path;
        }
        return null;
    }

    static readonly string[] InstallRoots = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
        .Select(Environment.GetFolderPath).Where(x => x.Length > 0)
        .Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    static bool InProgramFiles(string path) => InstallRoots.Any(root =>
        path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase));

    // A localized shell label need not appear in the executable's version
    // resources. Some classic registrations instead identify the executable
    // by its exact path relative to a known Program Files folder. Compare
    // against the validated target, never expand or execute an opaque ID.
    static bool IdentifiesExecutable(string? id, string path)
    {
        if (string.IsNullOrEmpty(id)) return false;
        bool Matches(string folderId, Environment.SpecialFolder folder)
        {
            var root = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(folder));
            return root.Length != 0 && path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) &&
                id.Equals(folderId + path[root.Length..], StringComparison.OrdinalIgnoreCase);
        }
        return Matches("{905E63B6-C1BF-494E-B29C-65B732D3D21A}", Environment.SpecialFolder.ProgramFiles) ||
            Environment.Is64BitProcess && Matches("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.SpecialFolder.ProgramFiles) ||
            Matches("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.SpecialFolder.ProgramFilesX86);
    }

    // An AppsFolder entry may name a classic desktop program. Only take
    // its local executable, never a command, protocol or shortcut action.
    internal static string? DesktopPath(string displayName, string? target, string? arguments, string? shellId = null)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Any(char.IsControl) ||
            !string.IsNullOrWhiteSpace(arguments) || string.IsNullOrWhiteSpace(target) ||
            !Path.IsPathFullyQualified(target) || target.IndexOf(':', 2) >= 0 ||
            !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var path = Path.GetFullPath(target);
            var stem = Path.GetFileNameWithoutExtension(path);
            if (!InProgramFiles(path) ||
                Native.IsBlocked(stem) || Native.IsBlocked(AppCatalog.Compact(displayName)) ||
                Regex.IsMatch(stem + " " + displayName, @"(?i)unins|install|setup|update|terminal|console|script|shell|password|卸载|安装程序|终端|命令提示符|密码管理") ||
                !File.Exists(path)) return null;
            if (SameName(displayName, stem) || IdentifiesExecutable(shellId, path)) return path;
            // A versioned application ID can contain the executable name
            // instead of a folder GUID. Require the machine's App Paths
            // registration to point to the very same argument-free binary.
            if (shellId!=null && Regex.IsMatch(shellId,@"(?:^|\.)"+Regex.Escape(stem)+@"\.exe(?:\.\d+)*$",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) &&
                path.Equals(Registered(stem),StringComparison.OrdinalIgnoreCase)) return path;
            var info = FileVersionInfo.GetVersionInfo(path);
            return IdentityMatches(displayName,info.FileDescription,info.ProductName,info.CompanyName) ? path : null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    static bool SameName(string name, string? other) => !string.IsNullOrWhiteSpace(other) &&
        AppCatalog.Compact(name).Equals(AppCatalog.Compact(other), StringComparison.OrdinalIgnoreCase);

    internal static bool IdentityMatches(string name, string? description, string? product, string? company) =>
        !SameName(name, company) && (SameName(name, description) || SameName(name, product));

    // A single-instance program can reveal a pre-existing window in a
    // renderer process. A title alone is not evidence of ownership.
    internal static (Target? Match, bool Ambiguous) PickWindow(string path, string name,
        IReadOnlyList<(Target Window, string Path, string? Company)> candidates, string? publisher)
    {
        var folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder)) return (null, false);
        bool allowHelper = !string.IsNullOrWhiteSpace(publisher) && Path.GetDirectoryName(folder) != null &&
            !InstallRoots.Contains(folder, StringComparer.OrdinalIgnoreCase);
        var matches = LauncherReady.PreferWorking(candidates.Where(c => c.Path.Equals(path, StringComparison.OrdinalIgnoreCase) ||
            allowHelper && c.Path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) &&
            publisher!.Equals(c.Company, StringComparison.OrdinalIgnoreCase) && SameName(name, c.Window.Title))
            .Select(c => c.Window).ToList());
        if (matches.Count <= 1) return (matches.SingleOrDefault(), false);
        var main = matches.Where(w => SameName(name, w.Title)).ToArray();
        return main.Length == 1 ? (main[0], false) : (null, true);
    }

    static (Target? Match, bool Ambiguous) FindWindow(string path, string name, string? publisher)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        List<(Target Window, string Path, string? Company)> candidates = [];
        foreach (var w in Native.Windows())
        {
            if (!stem.Equals(w.Process, StringComparison.OrdinalIgnoreCase) && !SameName(name, w.Title)) continue;
            try
            {
                using var p = Process.GetProcessById(w.Pid);
                if (p.MainModule is not { } module) continue;
                candidates.Add((w, module.FileName, module.FileVersionInfo.CompanyName));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or
                System.ComponentModel.Win32Exception or IOException) { }
        }
        return PickWindow(path, name, candidates, publisher);
    }

    internal static async Task<Target> Launch(string path, CancellationToken ct, string? displayName = null)
    {
        var name = displayName ?? Path.GetFileNameWithoutExtension(path);
        var publisher = FileVersionInfo.GetVersionInfo(path).CompanyName;
        var existing = await Task.Run(() => FindWindow(path, name, publisher), ct);
        Target? Find() => FindWindow(path, name, publisher).Match;
        if (existing.Match != null) return await LauncherReady.Existing(existing.Match, ct, registeredLookup: Find);
        if (existing.Ambiguous) throw new InvalidOperationException("有多个匹配的窗口，请补充窗口标题。");
        ct.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        ApiSettings.StripKeys(info);
        using var process = Process.Start(info);
        return await LauncherReady.Wait(Find, ct);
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
