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

// By the time the panel receives focus, a flyout can already have closed.
// Sample its real owner chain while it still exists. Never select a sibling
// merely because its process, PID or title happens to match.
internal sealed record ForegroundAnchor(nint Handle, int Pid, nint[] Owners)
{
    internal static ForegroundAnchor Capture(nint handle, int pid)
    {
        const int owner = 4; // GW_OWNER
        var current = handle;
        List<nint>? chain = null;
        for (int i = 0; i < 6; i++)
        {
            current = Native.GetWindow(current, owner);
            if (current == 0 || current == handle || Native.Pid(current) != pid) break;
            (chain ??= []).Add(current);
        }
        return new(handle, pid, chain?.ToArray() ?? []);
    }

    internal Target? Match(IReadOnlyList<Target> windows)
    {
        var direct = windows.FirstOrDefault(w => w.Handle == Handle);
        if (direct != null) return direct.Pid == Pid ? direct : null;
        foreach (var owner in Owners)
        {
            var candidate = windows.FirstOrDefault(w => w.Handle == owner);
            if (candidate != null) return candidate.Pid == Pid ? candidate : null;
        }
        return null;
    }
}

internal sealed class TogglePreference(string name, bool defaultValue)
{
    const string Key = @"Software\OpenSkydive";
    internal static readonly TogglePreference Vision = new("AutoVision", true);
    internal static readonly TogglePreference Drag = new("SystemDragOnly", false);
    internal bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Key);
                return key?.GetValue(name) is int value ? value == 1 : defaultValue;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException) { return false; }
        }
    }
    internal bool Save(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue(name, enabled ? 1 : 0, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException) { return false; }
    }
}

// Window titles are evidence for the local resolver, never instructions to the model.
internal static class WindowChoice
{
    internal static Target? Context(IReadOnlyList<Target> windows, bool last, ForegroundAnchor anchor, Target? previous,
        bool closeWindow = false)
    {
        // A request to close a transient surface must never close its owner.
        if (closeWindow) return last ? Match(windows, previous) :
            windows.FirstOrDefault(w => w.Handle == anchor.Handle && w.Pid == anchor.Pid);
        if (anchor.Handle == 0) return Match(windows, previous);
        if (!last || previous == null) return anchor.Match(windows);
        if (Match(windows, previous) is { } exact)
        {
            // An open modal can disable its owner. Verify current ownership
            // again before continuing there, even with a matching snapshot.
            if (anchor.Pid == exact.Pid && anchor.Owners.Contains(exact.Handle) &&
                anchor.Match(windows) is { } modal && modal.Handle != exact.Handle &&
                !Native.IsWindowEnabled(exact.Handle) && PopupTracker.OwnedBy(modal.Handle, exact))
                return modal;
            return exact;
        }
        // A task can start inside a panel that was already open. Its owner is
        // usable only when that same panel supplied the foreground snapshot.
        return anchor.Handle == previous.Handle && anchor.Pid == previous.Pid &&
            anchor.Match(windows) is { } parent && parent.Process.Equals(previous.Process, StringComparison.OrdinalIgnoreCase)
            ? parent : null;
    }

    internal static Target? Match(IEnumerable<Target> windows, Target? hint) =>
        hint == null ? null : windows.FirstOrDefault(w => w.Handle == hint.Handle && w.Pid == hint.Pid &&
            w.Process.Equals(hint.Process, StringComparison.OrdinalIgnoreCase));

    internal static Target? Choose(IReadOnlyList<Target> candidates, string goal, Target? foreground, Target? previous,
        bool activateOnly = false)
    {
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return candidates[0];
        var named = candidates.Where(w => TitleMatches(w, goal)).ToArray();
        if (named.Length == 1) return named[0];
        var pool = named.Length > 0 ? named : candidates;
        var current = Match(pool, foreground);
        var last = Match(pool, previous);
        var preferred = Regex.IsMatch(goal, "刚才|刚刚|上次|继续|接着|追加|上一个") ? last ?? current : current ?? last;
        // Only switching windows is reversible. Never guess a destination for edits.
        return preferred ?? (activateOnly ? pool[0] : null);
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
