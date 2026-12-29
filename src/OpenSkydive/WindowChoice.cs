using System.Text.RegularExpressions;
using Microsoft.Win32;
using System.Windows.Threading;

namespace OpenSkydive;

// A mouse activation does not reliably identify the previous window across input queues.
// Sample the native foreground handle, not WPF IsActive (which can be stale).
internal sealed class ForegroundTracker : IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    public ForegroundTracker(Action<nint> remember)
    {
        timer.Tick += (_, _) => remember(Native.GetForegroundWindow());
        remember(Native.GetForegroundWindow());
        timer.Start();
    }
    public void Dispose() => timer.Stop();
}

internal static class VisionPreference
{
    const string Key = @"Software\OpenSkydive";
    internal static bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Key);
                return key?.GetValue("AutoVision") is not 0;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException) { return false; }
        }
    }
    internal static bool Save(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue("AutoVision", enabled ? 1 : 0, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException) { return false; }
    }
}

// Window titles are evidence for the local resolver, never instructions to the model.
internal static class WindowChoice
{
    // Only bypass routing for an explicit launch and an exact, unique match.
    // Web navigation and structured workbook/calculator tasks keep their routes.
    internal static Target? Direct(string goal, Func<List<Target>> windows)
    {
        var match = Regex.Match(goal, @"^(?:请|帮我)?打开\s*(?<name>[\p{L}\p{N} _-]{2,32})[，,、。]\s*\S");
        if (!match.Success || Regex.IsMatch(goal, "为什么|怎么|能不能|可不可以|是否|不要打开|[?？]")) return null;
        var name = match.Groups["name"].Value.Trim();
        if (name.Length < 2) return null;
        var candidates = windows().Where(w => w.Title.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            w.Process.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (candidates.Count != 1) return null;
        var t = candidates[0];
        if (Native.IsBlocked(t.Process) || Calculator.Candidate(t) ||
            t.Process.ToLowerInvariant() is "excel" or "msedge" or "chrome" or "firefox" or "brave") return null;
        return t;
    }

    internal static Target? Match(IEnumerable<Target> windows, Target? hint) =>
        hint == null ? null : windows.FirstOrDefault(w => w.Handle == hint.Handle && w.Pid == hint.Pid &&
            w.Process.Equals(hint.Process, StringComparison.OrdinalIgnoreCase));

    internal static Target? Choose(IReadOnlyList<Target> candidates, string goal, Target? foreground, Target? previous)
    {
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return candidates[0];
        var named = candidates.Where(w => TitleMatches(w, goal)).ToArray();
        if (named.Length == 1) return named[0];
        var pool = named.Length > 0 ? named : candidates;
        var current = Match(pool, foreground);
        var last = Match(pool, previous);
        if (Regex.IsMatch(goal, "刚才|刚刚|上次|继续|接着|追加|上一个")) return last ?? current;
        return current ?? last;
    }

    static bool TitleMatches(Target window, string goal)
    {
        var title = window.Title.Trim(' ', '*', '●');
        if (title.Length < 2) return false;
        if (goal.Contains(title, StringComparison.OrdinalIgnoreCase)) return true;
        var head = Regex.Split(title, @"\s+[-—–|·]\s+")[0].Trim();
        if (head.Length < 2 || head.Equals(window.Process, StringComparison.OrdinalIgnoreCase)) return false;
        var dot = head.LastIndexOf('.');
        return goal.Contains(head, StringComparison.OrdinalIgnoreCase) ||
            (dot >= 2 && goal.Contains(head[..dot], StringComparison.OrdinalIgnoreCase));
    }
}
