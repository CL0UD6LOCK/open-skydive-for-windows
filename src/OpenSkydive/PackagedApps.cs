using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Text.RegularExpressions;

namespace OpenSkydive;

// AppsFolder resolves the current user's localized display names. Packaged
// IDs and classic desktop registrations have different activation paths.
internal static class PackagedApps
{
    internal sealed record Entry(string Name, string Id, string? Desktop = null, string? Description = null)
    {
        internal string? Stem => Path.GetFileNameWithoutExtension(Desktop);
    }
    static readonly object Gate = new();
    static Task<List<Entry>>? cache;
    static long expires;
    static Task<List<Entry>> Index()
    {
        lock (Gate)
        {
            if (cache == null || cache.IsCompleted && (cache.IsFaulted || Environment.TickCount64 >= expires))
            {
                expires = Environment.TickCount64 + 60000;
                cache = Task.Run(Read);
            }
            return cache;
        }
    }
    internal static void Warm() => _ = Index();

    static List<Entry> Read()
    {
        var result = new List<Entry>();
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type == null) return result;
        try
        {
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            if (folder == null) return result;
            foreach (dynamic item in folder.Items())
            {
                try
                {
                    string? id = item.Path;
                    string? name = item.Name;
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
                        Native.IsBlocked(AppCatalog.Compact(name)) ||
                        Regex.IsMatch(name + " " + id, "terminal|powershell|console|script|password|终端|命令提示符|密码管理", RegexOptions.IgnoreCase)) continue;
                    if (Regex.IsMatch(id, @"^[\w.-]+_[a-zA-Z0-9]{13}![\w.-]+$"))
                    {
                        result.Add(new(name, id));
                        continue;
                    }
                    object? target = item.ExtendedProperty("System.Link.TargetParsingPath");
                    object? args = item.ExtendedProperty("System.Link.Arguments");
                    if (target is string file && args is null or string &&
                        WorkspaceApps.DesktopPath(name, file, args as string, id) is { } path)
                    {
                        // Retain the full product label locally, alongside
                        // the shell's often shortened or translated name.
                        string? description = null;
                        try { description = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription; }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
                        result.Add(new(name, id, path, description));
                    }
                }
                catch (COMException) { } // One broken entry must not hide the rest.
            }
        }
        catch (COMException) { /* Some desktops do not expose the virtual folder. */ }
        return result;
    }
    // Prefer an exact registered label. An executable alias must still
    // identify a single installed target, even across different folders.
    internal static Entry[] Matches(IEnumerable<Entry> entries, HashSet<string> keys, bool desktopOnly = false)
    {
        var labels = entries.Where(e => (!desktopOnly || e.Desktop != null) && keys.Contains(AppCatalog.Compact(e.Name)));
        var candidates = labels.Any() ? labels : entries.Where(e => e.Stem is { } stem &&
            (keys.Contains(AppCatalog.Compact(stem)) || keys.Contains(AppCatalog.Compact(stem) + ".exe")));
        if (!candidates.Any())
            candidates = entries.Where(e => e.Desktop != null && e.Description is { Length: > 0 } description &&
                keys.Contains(AppCatalog.Compact(description)));
        return candidates.DistinctBy(e => e.Desktop ?? e.Id, StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
    }

    internal static async Task<AppOption?> Find(HashSet<string> keys, CancellationToken ct, bool desktopOnly = false,
        HashSet<string>? fallback = null)
    {
        List<Entry> entries;
        try { entries = await Index().WaitAsync(TimeSpan.FromSeconds(2), ct); }
        catch (TimeoutException) { return null; }
        var matches = Matches(entries, keys, desktopOnly);
        if (matches.Length == 0 && fallback is { Count: > 0 })
            matches = Matches(entries, fallback, desktopOnly);
        if (matches.Length > 1) throw new InvalidOperationException("有多个匹配的应用，请用开始菜单里的全名。");
        if (matches.Length == 0) return null;
        return Option(matches[0]);
    }

    static AppOption Option(Entry app) => new(app.Name, "开始菜单", token =>
        app.Desktop is { } path ? WorkspaceApps.Launch(path, token, app.Name) : Activate(app, token));

    internal static IEnumerable<AppOption> Mentioned(string goal, CancellationToken ct)
    {
        // Discover runs on a worker. Don't hold up an unrelated request
        // on a cold shell. Find() can still await this index after routing.
        var index = Index();
        ct.ThrowIfCancellationRequested();
        if (!index.IsCompletedSuccessfully) yield break;
        var desktop = index.Result.Where(e => e.Desktop != null).ToArray();
        var names = desktop.Select(e => e.Name).Concat(desktop.Select(e => e.Stem!))
            .Concat(desktop.Select(e => e.Description).OfType<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            if (!AppCatalog.Mentions(goal, name)) continue;
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AppCatalog.Compact(name) };
            if (Matches(desktop, keys) is [var app] && seen.Add(app.Desktop!))
                yield return Option(app);
        }
    }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,
            [MarshalAs(UnmanagedType.LPWStr)] string? args, uint flags, out int processId);
    }

    [DllImport("ole32.dll")]
    static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object activation, nint reserved);

    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, StringBuilder value);

    static bool OwnsWindow(Entry app, Target window)
    {
        using var handle = OpenProcess(0x1000, false, window.Pid);
        if (handle.IsInvalid) return false;
        var id = new StringBuilder(256);
        uint length = (uint)id.Capacity;
        return GetApplicationUserModelId(handle, ref length, id) == 0 &&
            string.Equals(id.ToString(), app.Id, StringComparison.OrdinalIgnoreCase);
    }

    static async Task<Target> Activate(Entry app, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // A single-instance app can redirect activation to an older process.
        // Its registered identity survives a change in the launcher's PID.
        int pid = 0;
        Target? Find()
        {
            var windows = LauncherReady.PreferWorking(Native.Windows().Where(t => t.Pid == pid || OwnsWindow(app, t)).ToList());
            return windows.Count == 1 ? windows[0] : windows.FirstOrDefault(t => t.Active);
        }
        if (Find() is { } existing) return await LauncherReady.Existing(existing, ct, registeredLookup: Find);
        var activation = (IApplicationActivationManager)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c"), true)!)!;
        try
        {
            // Delegate only the caller's own foreground permission to Windows activation.
            CoAllowSetForegroundWindow(activation, 0);
            activation.ActivateApplication(app.Id, null, 0, out pid);
        }
        catch (COMException) { throw new InvalidOperationException($"Windows 无法打开 {app.Name}，请检查安装状态。"); }
        finally { Marshal.ReleaseComObject(activation); }
        return await LauncherReady.Wait(Find, ct);
    }
}
