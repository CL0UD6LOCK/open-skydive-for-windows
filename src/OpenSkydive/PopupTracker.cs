using static OpenSkydive.Native;

namespace OpenSkydive;

// Foreground, visibility, owner and bounds are updated separately by Windows.
// Never act on a transitional frame or infer ownership from the PID alone.
internal sealed class PopupTracker
{
    const int Owner = 4; // GW_OWNER
    readonly Stack<(Target Parent, string? Recipient)> parents = new();
    readonly HashSet<nint> visible = [];
    internal nint NewOwnedSurface { get; private set; }
    internal bool InPopup => parents.Count > 0;
    internal Target? Root => InPopup ? parents.Last().Parent : null;
    internal bool NewOwnedDialog(nint h, Target parent) =>
        !visible.Contains(h) && Pid(h) == parent.Pid && Shown(h) && OwnedBy(h, parent);
    internal string? Recipient => parents.TryPeek(out var entry) ? entry.Recipient : null;

    static bool Shown(nint h) => IsWindowVisible(h) && !IsIconic(h) &&
        GetWindowRect(h, out var b) && b.Width > 0 && b.Height > 0 && !IsCloaked(h);

    internal void BeforeClick(Target current)
    {
        NewOwnedSurface = 0;
        visible.Clear();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && Pid(h) == current.Pid && Shown(h)) visible.Add(h);
            return true;
        }, 0);
    }

    // Some toolkits insert a hidden host between the active panel and its owner.
    internal static bool OwnedBy(nint child, Target parent)
    {
        for (int i = 0; i < 4; i++)
        {
            child = GetWindow(child, Owner);
            if (child == 0 || Pid(child) != parent.Pid) return false;
            if (child == parent.Handle) return Shown(child);
            if (Shown(child)) return false;
        }
        return false;
    }

    internal void CheckParents(Target current)
    {
        foreach (var (parent, _) in parents)
        {
            if (!OwnedBy(current.Handle, parent))
                throw new InvalidOperationException("弹窗与原窗口的关联已改变，未继续操作。");
            current = parent;
        }
    }

    internal async Task<Target?> AfterClick(Target current, CancellationToken ct, string? recipient = null)
    {
        long start = Environment.TickCount64;
        long stableSince = start;
        (nint Handle, Box Bounds) candidate = default;
        do
        {
            ct.ThrowIfCancellationRequested();
            if (Held(27) || Held(1) || Held(2) || ModifierHeld())
                throw new InvalidOperationException("检测到手动操作，已停止。");
            long now = Environment.TickCount64;
            var h = GetForegroundWindow();
            int pid = h == 0 ? 0 : Pid(h);
            if (pid != 0 && pid != current.Pid)
                throw new InvalidOperationException("前台已切换到其他进程，已停止。");
            bool same = h == current.Handle;
            bool back = parents.TryPeek(out var entry) && h == entry.Parent.Handle && !Shown(current.Handle);
            bool forward = !same && !back && h != 0 && !visible.Contains(h) &&
                parents.Count < 3 && OwnedBy(h, current);
            if ((same || back || forward) && Shown(h) && GetWindowRect(h, out var bounds))
            {
                if (candidate != (h, bounds))
                {
                    candidate = (h, bounds);
                    stableSince = now;
                }
                else if (now - stableSince >= 65 && (!same || now - start >= 240))
                {
                    var next = same ? current : back ? entry.Parent :
                        new Target(h, current.Pid, current.Process, Title(h));
                    next.Guard(ct);
                    if (back) parents.Pop();
                    if (forward) parents.Push((current, recipient));
                    if (same)
                    {
                        // Some flyouts never receive keyboard focus and are
                        // not descendants of the parent's accessibility tree.
                        EnumWindows((candidate, _) =>
                        {
                            if (candidate == current.Handle || visible.Contains(candidate) || !IsWindowVisible(candidate) ||
                                Pid(candidate) != current.Pid || !Shown(candidate) || !OwnedBy(candidate, current)) return true;
                            NewOwnedSurface = candidate;
                            return false;
                        }, 0);
                    }
                    CheckParents(next);
                    return same ? null : next;
                }
            }
            else candidate = default;
            await Task.Delay(25, ct);
        } while (Environment.TickCount64 - start < 900);

        throw new InvalidOperationException(visible.Contains(GetForegroundWindow())
            ? "前台已切换到点击前就显示的窗口，已停止。"
            : "前台已切换，未能确认新窗口属于本次操作，已停止。");
    }
}

internal sealed partial class Agent
{
    // ActiveTarget tracks the live keyboard/mouse destination. A transient
    // panel can disappear between the last dispatch and the next user turn.
    internal Target? ContextTarget => popups.Root ??
        (LastWorker?.ActiveTarget is { } leaf && leaf == ActiveTarget ? LastWorker.ContextTarget : ActiveTarget);
}
