using static OpenSkydive.Native;

namespace OpenSkydive;

// Follow a click into a newly visible owned window. A same-process sibling,
// an existing dialog or an unrelated foreground change is never a handoff.
internal sealed class PopupTracker
{
    const int Owner = 4; // GW_OWNER
    readonly Stack<Target> parents = new();
    readonly HashSet<nint> visible = [];
    internal bool InPopup => parents.Count > 0;

    internal void BeforeClick(Target current)
    {
        visible.Clear();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && GetWindow(h, Owner) == current.Handle) visible.Add(h);
            return true;
        }, 0);
    }

    internal async Task<Target?> AfterClick(Target current, CancellationToken ct)
    {
        for (int i = 0; i < 6 && current.Active; i++) await Task.Delay(40, ct);
        if (current.Active) return null;
        var h = GetForegroundWindow();
        if (h != 0 && Pid(h) == current.Pid && IsWindowVisible(h))
        {
            if (parents.TryPeek(out var parent) && h == parent.Handle && !IsWindowVisible(current.Handle))
            {
                parent.Guard(ct);
                return parents.Pop();
            }
            if (parents.Count < 3 && Pid(current.Handle) == current.Pid && !visible.Contains(h) &&
                GetWindow(h, Owner) == current.Handle)
            {
                var child = new Target(h, current.Pid, current.Process, Title(h));
                child.Guard(ct);
                parents.Push(current);
                return child;
            }
        }
        throw new InvalidOperationException("前台已切换到其他窗口，未继续操作。");
    }
}
