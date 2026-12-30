using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OpenSkydive;

// Only the display name and the source of a matching app leave the machine.
// Executable paths, launch arguments and unmentioned apps stay local.
internal sealed record AppOption(string Name, string Source, Func<CancellationToken, Task<Target>> Open, bool Library = false);

internal static class AppCatalog
{
    internal static string Compact(string text) => Regex.Replace(text.Normalize(System.Text.NormalizationForm.FormKC), @"\s+", "");
    static bool Same(string a, string b) => Compact(a).Equals(Compact(b), StringComparison.OrdinalIgnoreCase);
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
                !Same(options[decision.Candidate - 1].Name, decision.App))
                throw new InvalidOperationException("应用编号与名称不一致，未启动。");
            var selected = options[decision.Candidate - 1];
            return decision.InApp && selected.Library ? null : selected;
        }
        var matches = options.Where(o => (!decision.InApp || !o.Library) && Same(o.Name, decision.App)).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    // A model may copy the row number of a library item while naming its
    // host. Rebind only to a unique, explicitly requested application.
    internal static Decision BindHost(string goal, IReadOnlyList<AppOption>? options, Decision decision)
    {
        if (!decision.InApp || decision.Mode != "operate" || options is not { Count: > 0 } ||
            decision.App is "current" or "last") return decision;
        var named = options.Select((app, index) => (app, id: index + 1))
            .Where(x => !x.app.Library && Mentions(goal, x.app.Name) &&
                (Same(x.app.Name, decision.App) || Same(x.app.Name, decision.Mention ?? "")))
            .ToArray();
        if (named is not [var host]) return decision;
        return decision with { App = host.app.Name, Candidate = host.id };
    }

    // On a cold start, the shell index and the model request run in
    // parallel. Bind the returned app name to the finished index before
    // falling back to a substring in an unrelated window title.
    internal static async Task<AppOption?> ResolveOption(string goal, IReadOnlyList<AppOption> options,
        Decision decision, CancellationToken ct)
    {
        var selected = Select(options, decision);
        if (selected != null || decision.Candidate != 0 || decision.App is "current" or "last") return selected;
        var names = ProductNames(goal, decision);
        if (names.Length == 0) return null;
        var primary = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Compact(names[0]) };
        return await PackagedApps.Find(primary, ct, desktopOnly: true);
    }

    // Anchor translations to a literal product mention in this instruction. Never
    // pass model output to the shell or upload the installed application list.
    internal static string[] ProductNames(string goal, Decision decision)
    {
        var literal = decision.Mention?.Trim();
        if (string.IsNullOrEmpty(literal)) literal = decision.App;
        if (decision.Mode is not ("operate" or "open") || decision.Candidate != 0 ||
            string.IsNullOrWhiteSpace(literal) || !Mentions(goal, literal)) return [];
        return new[] { decision.App, literal }.Concat((decision.Aliases ?? []).Take(3))
            .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length is >= 2 and <= 64 &&
                !s.Any(char.IsControl) && s.IndexOfAny(['\\', '/', ':', '!', '"', '<', '>', '|']) < 0)
            .Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static async Task<AppOption?> Alternate(string goal, Decision decision, CancellationToken ct)
    {
        var names = ProductNames(goal, decision);
        if (names.Length == 0) return null;
        // A real product name takes priority over broad or historical nicknames.
        var primary = await LocalMatch(names.Take(1), ct);
        return primary ?? await LocalMatch(names.Skip(1), ct) ??
            (decision.InApp ? null : await Task.Run(() => LibraryMatch(names, ct), ct));
    }

    const string Launcher = "Steam";
    internal static bool MentionsLauncher(string goal) => Mentions(goal, Launcher);

    // Resolve a product to its existing top-level window before asking a
    // launcher for another copy. Local metadata, never arbitrary tab titles.
    internal static List<Target> RunningProducts(IEnumerable<Target> windows, IEnumerable<string> names, CancellationToken ct)
    {
        var keys = names.Where(s => !string.IsNullOrWhiteSpace(s)).Select(Compact).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Count == 0) return [];
        List<Target> exact = [], products = [];
        foreach (var group in windows.GroupBy(t => t.Pid))
        {
            ct.ThrowIfCancellationRequested();
            var app = group.First();
            var process = Compact(app.Process);
            if (keys.Contains(process)) { exact.AddRange(group); continue; }
            // Avoid querying every process on every task. An architecture
            // suffix or related spelling is a hint, never proof of identity.
            var stem = Regex.Replace(process, @"(?i)[._-]?(?:win|x|arm)?(?:32|64)$", "");
            if (stem.Length < 2 || !keys.Any(k => k.StartsWith(stem, StringComparison.OrdinalIgnoreCase) ||
                k.Length >= 3 && stem.StartsWith(k, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                using var p = Process.GetProcessById(app.Pid);
                var info = p.MainModule?.FileVersionInfo;
                if (info != null && new[] { info.ProductName, info.FileDescription, Path.GetFileNameWithoutExtension(info.OriginalFilename) }
                    .Any(s => s != null && keys.Contains(Compact(s)))) products.AddRange(group);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
        }
        return exact.Count > 0 ? exact : products;
    }

    internal static AppOption? LibraryMatch(IEnumerable<string> names, CancellationToken ct)
    {
        var keys = names.Select(Compact).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Count == 0) return null;
        List<AppOption> matches = [];
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            AddLibrary(machine, name => keys.Contains(Compact(name)), matches, ct);
        }
        return matches.Count == 1 ? matches[0] : null;
    }

    static async Task<AppOption?> LocalMatch(IEnumerable<string> names, CancellationToken ct)
    {
        var keys = names.Select(Compact).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Count == 0) return null;
        var running = RunningProducts(Native.Windows(), keys, ct);
        if (running.Count > 1) throw new InvalidOperationException("有多个匹配的窗口，请补充窗口标题。");
        if (running.Count == 1)
        {
            var target = running[0];
            return new(target.Process, "运行中", token =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(WindowChoice.Match(Native.Windows(), target)
                    ?? throw new InvalidOperationException("原窗口已关闭，请重试。"));
            });
        }
        var store = await PackagedApps.Find(keys, ct);
        if (store != null) return store;
        foreach (var name in names.Concat(keys))
        {
            ct.ThrowIfCancellationRequested();
            if (WorkspaceApps.Registered(name) is { } path)
                return new(name, "Windows", token => WorkspaceApps.Launch(path, token));
        }
        return null;
    }

    internal static List<AppOption> Discover(string goal, CancellationToken ct)
    {
        var options = new List<AppOption>();
#if DEVTOOLS
        if (Mentions(goal, "贪吃蛇") || Mentions(goal, "Neon Snake"))
        {
            var running = Native.Windows().FirstOrDefault(w => w.Process == "OpenSkydive.Win" && w.Title == SnakeWindow.Caption);
            options.Add(new("贪吃蛇", running == null ? "练习场" : "运行中", async token =>
            {
                token.ThrowIfCancellationRequested();
                if (running != null) return WindowChoice.Match(Native.Windows(), running)
                    ?? throw new InvalidOperationException("游戏窗口已关闭。");
                using var game = App.OpenPractice("--snake");
                return await App.FindPractice(game, token);
            }));
        }
#endif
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
            AddLibrary(machine, name => Mentions(goal, name), options, ct);
        }
        foreach (var app in PackagedApps.Mentioned(goal, ct))
            if (!options.Any(o => Same(o.Name, app.Name))) options.Add(app);
        return options;
    }

    // Launcher adapter: use the locally registered numeric ID, never an ID from
    // a prompt. No product-specific names, executable guesses or UI sequences.
    static void AddLibrary(RegistryKey machine, Func<string,bool> matches, List<AppOption> options, CancellationToken ct)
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
            if (item?.GetValue("DisplayName") is not string name || !matches(name) ||
                item.GetValue("InstallLocation") is not string location || !Path.IsPathFullyQualified(location) ||
                !Directory.Exists(location)) continue;
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location));
            if (Path.GetDirectoryName(folder) == null) continue;
            options.Add(new(name, Launcher, token => Launch(exe, id, folder, name, token), Library: true));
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
        ApiSettings.StripKeys(start);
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
