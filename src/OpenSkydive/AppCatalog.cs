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
        if (decision.Inferred || !decision.InApp || decision.Mode != "operate" || options is not { Count: > 0 } ||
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
        Decision decision, CancellationToken ct, bool includePackages = false)
    {
        var selected = Select(options, decision);
        if (selected != null || decision.Candidate != 0 || decision.App is "current" or "last") return selected;
        return await RegisteredOption(ProductNames(goal, decision), ct, desktopOnly: !includePackages);
    }

    internal static async Task<AppOption?> RegisteredOption(string[] names, CancellationToken ct, bool desktopOnly)
    {
        if (names.Length == 0) return null;
        // The planner often expands the user's short Start label into a
        // formal product name. Bind both to validated local launch entries.
        var primary = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Compact(names[0]) };
        var aliases = names.Skip(1).Select(Compact).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (await PackagedApps.Find(primary, ct, desktopOnly: desktopOnly, fallback: aliases) is { } local) return local;
        ct.ThrowIfCancellationRequested();
        var registered = names.Select(WorkspaceApps.Registered).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (registered.Length > 1) throw new InvalidOperationException(UiLang.Pick("有多个匹配的应用。", "Multiple applications match."));
        return registered is [var path] ? new AppOption(Path.GetFileNameWithoutExtension(path),
            "Windows", token => WorkspaceApps.Launch(path, token)) : null;
    }

    // Anchor translations to a literal product mention in this instruction. Never
    // pass model output to the shell or upload the installed application list.
    internal static string[] ProductNames(string goal, Decision decision)
    {
        var literal = decision.Mention?.Trim();
        if (string.IsNullOrEmpty(literal)) literal = decision.App;
        if (decision.Mode is not ("operate" or "open") || decision.Candidate != 0 ||
            string.IsNullOrWhiteSpace(literal) || !Mentions(goal, literal)) return [];
        var names = new[] { decision.App, literal }.Concat((decision.Aliases ?? []).Take(3))
            .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length is >= 2 and <= 64 &&
                !s.Any(char.IsControl) && s.IndexOfAny(['\\', '/', ':', '!', '"', '<', '>', '|']) < 0)
            .Select(s => s.Trim());
        return LocalNames(names);
    }

    internal static string[] LocalNames(IEnumerable<string> source)
    {
        var names = source.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        // A cold package can expose only a localized Start label. Expand
        // verified names in both directions, but never turn a generic
        // browser request into one specific browser (or vice versa).
        var products = names.Where(n => n != "浏览器").Select(WorkspaceApps.Canonical).ToArray();
        return names.Concat(products)
            .Concat(products.SelectMany(WorkspaceApps.KnownNames).Where(n => n != "浏览器"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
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
        ct.ThrowIfCancellationRequested();
        var keys = LocalNames(names).Select(Compact).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Count == 0) return [];
        var candidates = windows.ToList();
        var exact = candidates.Where(w => keys.Contains(Compact(w.Process))).ToList();
        if (exact.Count > 0) return LauncherReady.PreferWorking(exact);
        // A formal file description does not have to share a prefix with
        // the process name. Only inspect metadata after the cheap pass misses.
        List<Target> products = [];
        foreach (var group in candidates.GroupBy(t => t.Pid))
        {
            ct.ThrowIfCancellationRequested();
            var app = group.First();
            if (app.Pid <= 0) continue;
            try
            {
                using var p = Process.GetProcessById(app.Pid);
                if (!app.Process.Equals(p.ProcessName, StringComparison.OrdinalIgnoreCase)) continue;
                var info = p.MainModule?.FileVersionInfo;
                if (info != null && (keys.Any(k => WorkspaceApps.IdentityMatches(k, info.FileDescription, info.ProductName, info.CompanyName)) ||
                    Path.GetFileNameWithoutExtension(info.OriginalFilename) is { Length: > 0 } file && keys.Contains(Compact(file))))
                    products.AddRange(group);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
        }
        return LauncherReady.PreferWorking(products);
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
        if (running.Count == 1) return RunningOption(running[0]);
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

    internal static bool HandlesFormat(string name, string extension, string[] supported,
        bool hasEdit, string? defaultType, IEnumerable<string> classes)
    {
        if (supported.Contains(extension,StringComparer.OrdinalIgnoreCase)) return true;
        if (!hasEdit) return false;
        var prefix = name+".";
        if (defaultType?.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)==true) return true;
        // Some desktop editors register versioned format classes such as
        // Editor.PNGFile.12 instead of an Applications\...\SupportedTypes key.
        var format = extension.ToLowerInvariant() switch
        {
            ".jpg" => ".jpeg",
            ".tif" => ".tiff",
            _ => extension
        };
        foreach (var key in classes)
        {
            if (!key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) continue;
            var type = key[name.Length..];
            int dot = type.LastIndexOf('.');
            if (dot > 0 && int.TryParse(type.AsSpan(dot+1),out _)) type=type[..dot];
            if (type.EndsWith("FileType",StringComparison.OrdinalIgnoreCase)) type=type[..^8];
            else if (type.EndsWith("File",StringComparison.OrdinalIgnoreCase)) type=type[..^4];
            if (type.Equals(extension,StringComparison.OrdinalIgnoreCase) ||
                type.Equals(format,StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // An implicit tool must be an installed file handler. Never execute a
    // registry verb, a command line from the model, or a title-only match.
    internal static async Task<AppOption?> FileEditor(string goal, IReadOnlyList<AppOption> options,
        Decision choice, string? recent, string filePath, CancellationToken ct)
    {
        if (!(choice.EditImage && RecentImage.CanEdit(goal) || choice.FindFile!=null) || !LocalDocument.Supports(filePath))
            throw new System.Text.Json.JsonException();
        var extension = Path.GetExtension(filePath);
        if (ProductNames(goal, choice with { Candidate=0 }).Length>0 || choice.Candidate!=0)
        {
            var selected = await ResolveOption(goal,options,choice,ct);
            if (selected?.Library==true) throw new System.Text.Json.JsonException();
            return selected;
        }

        if (FileFinder.MatchesKind(filePath,"text")) return new("Notepad","Windows",ct=>MainWindow.LaunchNotepad(ct));
        var names = await Task.Run(() =>
        {
            var result = new List<string>();
            using var apps = Registry.ClassesRoot.OpenSubKey("Applications");
            using var association = Registry.ClassesRoot.OpenSubKey(extension);
            var defaultType = association?.GetValue("") as string;
            var classes = Registry.ClassesRoot.GetSubKeyNames();
            foreach (var exe in apps?.GetSubKeyNames() ?? [])
            {
                ct.ThrowIfCancellationRequested();
                if (!exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) continue;
                var name=exe[..^4];
                using var types=apps!.OpenSubKey(exe+@"\SupportedTypes");
                using var edit=apps.OpenSubKey(exe+@"\shell\edit");
                if (!HandlesFormat(name,extension,types?.GetValueNames() ?? [],edit!=null,defaultType,classes)) continue;
                if (WorkspaceApps.Registered(name)!=null) result.Add(name);
            }
            return result;
        },ct);
        var windows = Native.Windows();
        var running = names.Where(n=>windows.Any(w=>Same(n,w.Process))).ToArray();
        var editor = running.FirstOrDefault(n=>Same(n,recent??"")) ??
            names.FirstOrDefault(n=>Same(n,choice.App) || choice.App?.EndsWith(" "+n,StringComparison.OrdinalIgnoreCase)==true) ??
            (running.Length==1 ? running[0] : names.Count==1 ? names[0] : null);
        if (editor!=null && WorkspaceApps.Registered(editor) is { } path)
        {
            var matches=LauncherReady.PreferWorking(windows.Where(w=>Same(w.Process,editor))
                .Select(w=>PopupTracker.FindModal(w) ?? w).DistinctBy(w=>w.Handle).ToList());
            if (matches is [var selected]) return new(editor,"运行中",token=>LauncherReady.Existing(selected,token));
            if (matches.Count==0) return new(editor,"Windows",token=>WorkspaceApps.Launch(path,token));
        }
        throw new InvalidOperationException(UiLang.Pick("未找到可用的编辑器，请在指令中指定应用。",
            "No suitable editor found. Specify the editor in your request."));
    }

    static AppOption RunningOption(Target window)
    {
        // A splash can disappear during model routing. Carry that evidence,
        // not the stale HWND, into the post-planning window lookup.
        bool splash = LauncherReady.Splash(window);
        return new(window.Process, "运行中", token =>
        {
            token.ThrowIfCancellationRequested();
            if (splash) return LauncherReady.Existing(window, token, wasSplash: true);
            var current = WindowChoice.Match(Native.Windows(), window)
                ?? throw new InvalidOperationException("原窗口已关闭，请重试。");
            return LauncherReady.Existing(current, token);
        });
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
            if (LauncherReady.PreferWorking(group.ToList()) is [var window]) options.Add(RunningOption(window));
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
        matches = LauncherReady.PreferWorking(matches);
        if (matches.Count > 1) throw new InvalidOperationException("应用有多个窗口，未自动选择。");
        return matches.SingleOrDefault();
    }

    static async Task<Target> Launch(string exe, uint id, string folder, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Target? Find() => InFolder(folder);
        if (await Task.Run(Find, ct) is { } existing)
            return await LauncherReady.Existing(existing, ct, registeredLookup: Find);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        start.ArgumentList.Add("-applaunch");
        start.ArgumentList.Add(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ApiSettings.StripKeys(start);
        ct.ThrowIfCancellationRequested();
        using var client = Process.Start(start);
        return await LauncherReady.Wait(Find, ct);
    }
}
