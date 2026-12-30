using static OpenSkydive.Native;

namespace OpenSkydive;

// Foreground, visibility, owner and bounds are updated separately by Windows.
// Never act on a transitional frame or infer ownership from the PID alone.
internal sealed class PopupTracker
{
    const int Owner = 4; // GW_OWNER
    const int MaxDepth = 3;
    readonly Stack<(Target Parent, string? Recipient, bool ReusedModal)> parents = new();
    readonly HashSet<nint> visible = [];
    Target? enabledOwner;
    internal nint NewOwnedSurface { get; private set; }
    internal bool InPopup => parents.Count > 0;
    internal Target? Root => InPopup ? parents.Last().Parent : null;
    // A pre-rendered window can become modal without creating a new HWND.
    // Activation alone isn't proof: the original foreground owner must have
    // changed from enabled to disabled during this particular dispatch.
    bool BecameDisabled(Target parent) => enabledOwner is { } before &&
        before.Handle == parent.Handle && before.Pid == parent.Pid &&
        Pid(parent.Handle) == parent.Pid && !IsWindowEnabled(parent.Handle);

    // Some UI frameworks implement modality themselves. A framed dialog
    // has WS_EX_DLGMODALFRAME, WS_POPUP and a caption. An owned palette,
    // top-level document or tool window alone is not a modal.
    static bool DialogFrame(nint h) => (GetWindowLongW(h,-20) & 0x81) == 1 &&
        (GetWindowLongW(h,-16) & unchecked((int)0x80C00000)) == unchecked((int)0x80C00000) &&
        !string.IsNullOrWhiteSpace(Title(h));

    // A new HWND can take focus one compositor tick before it is painted.
    // Ownership allows waiting only. AfterClick requires a visible, enabled
    // and stable dialog before adopting it as an input target.
    internal bool PendingOwnedDialog(nint h, Target parent) =>
        h != 0 && h != parent.Handle && h == GetForegroundWindow() && Pid(h) == parent.Pid &&
        (!visible.Contains(h) || BecameDisabled(parent) ||
            enabledOwner == parent && DialogFrame(h) && FindModal(parent)?.Handle==h) &&
        OwnedBy(h, parent);

    internal bool NewOwnedDialog(nint h, Target parent) =>
        IsWindowEnabled(h) && Shown(h) && PendingOwnedDialog(h, parent);
    internal string? Recipient => parents.TryPeek(out var entry) ? entry.Recipient : null;

    static bool Shown(nint h) => IsWindowVisible(h) && !IsIconic(h) &&
        GetWindowRect(h, out var b) && b.Width > 0 && b.Height > 0 && !IsCloaked(h);

    internal void BeforeClick(Target current)
    {
        NewOwnedSurface = 0;
        enabledOwner = current.Active && IsWindowEnabled(current.Handle) && Shown(current.Handle) ? current : null;
        visible.Clear();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && Pid(h) == current.Pid && Shown(h)) visible.Add(h);
            return true;
        }, 0);
    }

    // Some toolkits insert a hidden host between the active panel and its owner.
    static nint VisibleOwner(nint child, int pid)
    {
        for (int i = 0; i < 4; i++)
        {
            child = GetWindow(child, Owner);
            if (child == 0 || Pid(child) != pid) return 0;
            if (Shown(child)) return child;
        }
        return 0;
    }

    internal static bool OwnedBy(nint child, Target parent) =>
        parent.Handle != 0 && VisibleOwner(child, parent.Pid) == parent.Handle;

    // Each link must be an owned dialog or have a disabled visible owner.
    static IEnumerable<nint> ModalOwners(nint child, int pid)
    {
        for (int i = 0; i <= MaxDepth; i++)
        {
            var owner = VisibleOwner(child, pid);
            if (owner == 0 || IsWindowEnabled(owner) && !DialogFrame(child)) yield break;
            child = owner;
            yield return child;
        }
    }

    static bool UsableLeaf(nint h, int pid) => h != 0 && IsWindowVisible(h) &&
        Pid(h) == pid && IsWindowEnabled(h) && (GetWindowLongW(h, -20) & 0x08000000) == 0 && Shown(h);

    // Native.Windows intentionally omits tool windows and untitled panels.
    // Look only under the selected owner and never guess between siblings.
    internal static Target? FindModal(Target owner)
    {
        if (owner.Handle == 0 || Pid(owner.Handle) != owner.Pid ||
            !Shown(owner.Handle)) return null;
        bool Matches(nint h) => UsableLeaf(h, owner.Pid) &&
            ModalOwners(h, owner.Pid).Take(MaxDepth).Contains(owner.Handle);
        nint found = 0;
        if (!EnumWindows((h, _) =>
        {
            if (!Matches(h)) return true;
            if (found != 0) return false;
            found = h;
            return true;
        }, 0) || found == 0) return null;
        var title = Title(found);
        return Matches(found) ? owner with { Handle = found, Title = title } : null;
    }

    // Called once after activating the initial target. Never replace a live
    // stack or infer a return path from process names or matching titles.
    internal bool BindExisting(Target current)
    {
        if (InPopup || !current.Active || !UsableLeaf(current.Handle, current.Pid)) return false;
        var chain = ModalOwners(current.Handle, current.Pid)
            .Select(h => current with { Handle = h, Title = Title(h) }).ToArray();
        if (chain.Length is 0 or > MaxDepth || FindModal(chain[^1])?.Handle != current.Handle ||
            !ModalOwners(current.Handle, current.Pid).SequenceEqual(chain.Select(p => p.Handle)) ||
            !current.Active) return false;
        for (int i = chain.Length - 1; i >= 0; i--) parents.Push((chain[i], null, !IsWindowEnabled(chain[i].Handle)));
        return true;
    }

    internal void CheckParents(Target current)
    {
        foreach (var (parent, _, reusedModal) in parents)
        {
            if (!OwnedBy(current.Handle, parent) || reusedModal && IsWindowEnabled(parent.Handle))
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
            bool forward = !same && !back && parents.Count < MaxDepth && NewOwnedDialog(h, current);
            if ((same || back || forward) && IsWindowEnabled(h) && (forward || Shown(h)) && GetWindowRect(h, out var bounds))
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
                    if (forward) parents.Push((current, recipient, visible.Contains(h) && BecameDisabled(current)));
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
        } while (Environment.TickCount64 - start < 900 ||
            Environment.TickCount64 - start < 2500 && BecameDisabled(current));

        throw new InvalidOperationException(visible.Contains(GetForegroundWindow())
            ? "前台已切换到点击前就显示的窗口，已停止。"
            : "前台已切换，未能确认新窗口属于本次操作，已停止。");
    }
}

internal sealed partial class Agent
{
    // ActiveTarget tracks the live keyboard/mouse destination. A transient
    // panel can disappear between the last dispatch and the next user turn.
    internal Target? ContextTarget => shellContext ?? popups.Root ??
        (LastWorker?.ActiveTarget is { } leaf && leaf == ActiveTarget ? LastWorker.ContextTarget : ActiveTarget);
}
