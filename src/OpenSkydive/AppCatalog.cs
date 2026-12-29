using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpenSkydive;

// Only the display name and the source of a matching app leave the machine.
// Executable paths, launch arguments and unmentioned apps stay local.
internal sealed record AppOption(string Name, string Source, Func<CancellationToken, Task<Target>> Open);

internal static class AppCatalog
{
    static string Compact(string text) => Regex.Replace(text, @"\s+", "");
    internal static bool Mentions(string goal, string name)
    {
        var key = Compact(name);
        if (key.Length is < 2 or > 64 || name.Any(char.IsControl)) return false;
        var pattern = string.Join(@"\s*", Regex.Split(name.Trim(), @"\s+").Select(Regex.Escape));
        return Regex.IsMatch(goal, @"(?<![a-z0-9])" + pattern + @"(?![a-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal static AppOption? Select(IReadOnlyList<AppOption> options, Decision decision)
    {
        if (decision.Mode is not ("operate" or "open")) return null;
        if (decision.Candidate != 0)
        {
            if (decision.Candidate < 1 || decision.Candidate > options.Count ||
                !options[decision.Candidate - 1].Name.Equals(decision.App, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("应用编号与名称不一致，未启动。");
            return options[decision.Candidate - 1];
        }
        var matches = options.Where(o => o.Name.Equals(decision.App, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static List<AppOption> Discover(string goal, CancellationToken ct)
    {
        var options = new List<AppOption>();
        foreach (var group in Native.Windows().Where(w => Mentions(goal, w.Process))
            .GroupBy(w => w.Process, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() != 1) continue;
            var window = group.Single();
            options.Add(new(window.Process, "运行中", token =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(WindowChoice.Match(Native.Windows(), window)
                    ?? throw new InvalidOperationException("原窗口已关闭，请重试。"));
            }));
        }
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            ct.ThrowIfCancellationRequested();
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var paths = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
            foreach (var file in paths?.GetSubKeyNames() ?? [])
            {
                if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                var name = file[..^4];
                if (!Mentions(goal, name) || options.Any(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                if (WorkspaceApps.Installed(name, goal) is { } path)
                    options.Add(new(name, "Windows", token => WorkspaceApps.Launch(path, token)));
            }
            AddLibrary(machine, goal, options, ct);
        }
        return options;
    }

    // Launcher adapter: use the locally registered numeric ID, never an ID from
    // a prompt. No product-specific names, executable guesses or UI sequences.
    static void AddLibrary(RegistryKey machine, string goal, List<AppOption> options, CancellationToken ct)
    {
        using var root = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        using var x86 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var client = x86.OpenSubKey(@"SOFTWARE\Valve\Steam");
        if (root == null || client?.GetValue("InstallPath") is not string home) return;
        var exe = Path.Combine(home, "Steam.exe");
        if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe)) return;
        foreach (var key in root.GetSubKeyNames())
        {
            ct.ThrowIfCancellationRequested();
            if (!key.StartsWith("Steam App ", StringComparison.Ordinal) ||
                !uint.TryParse(key[10..], out var id) || id == 0) continue;
            using var item = root.OpenSubKey(key);
            if (item?.GetValue("DisplayName") is not string name || !Mentions(goal, name) ||
                item.GetValue("InstallLocation") is not string location || !Path.IsPathFullyQualified(location) ||
                !Directory.Exists(location)) continue;
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location));
            if (Path.GetDirectoryName(folder) == null) continue;
            options.Add(new(name, "Steam", token => Launch(exe, id, folder, name, token)));
        }
    }

    static Target? InFolder(string folder)
    {
        var matches = new List<Target>();
        foreach (var window in Native.Windows())
        {
            try
            {
                using var p = Process.GetProcessById(window.Pid);
                if (p.MainModule?.FileName is string file &&
                    file.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    matches.Add(window);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        if (matches.Count > 1) throw new InvalidOperationException("应用有多个窗口，未自动选择。");
        return matches.SingleOrDefault();
    }

    static async Task<Target> Launch(string exe, uint id, string folder, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (await Task.Run(() => InFolder(folder), ct) is { } existing) return existing;
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        start.ArgumentList.Add("-applaunch");
        start.ArgumentList.Add(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.Environment.Remove("DEEPSEEK_API_KEY");
        ct.ThrowIfCancellationRequested();
        using var client = Process.Start(start);
        Target? last = null;
        for (int i = 0; i < 90; i++)
        {
            await Task.Delay(300, ct);
            var current = await Task.Run(() => InFolder(folder), ct);
            if (current != null && current.Handle == last?.Handle && current.Pid == last.Pid) return current;
            last = current;
        }
        throw new InvalidOperationException($"已请求启动 {name}，未找到稳定的应用窗口。请检查启动器提示。");
    }
}
