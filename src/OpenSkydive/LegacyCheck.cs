using System.Runtime.InteropServices;
using System.Windows.Automation;
using Accessibility;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

// Win32 can project an entire MSAA client through one virtual UIA pane.
// Read the native protected state directly instead of requesting every UIA
// property across that bridge. A partial walk must never authorize an image.
internal static partial class LegacyCheck
{
    const uint Client = 0xfffffffc; // OBJID_CLIENT
    const int Protected = 0x20000000; // STATE_SYSTEM_PROTECTED
    const int Limit = 4096;
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(nint handle, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible result);
    [DllImport("oleacc.dll")]
    static extern int AccessibleChildren(IAccessible root, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int actual);

    // A renderer may sit behind several real HWNDs. Only cross plain Win32
    // wrappers. Keep every sibling and unknown provider on the UIA check.
    static bool Explore(UI root, CancellationToken ct, bool wrappersOnly, Action<nint>? checkClient = null, int depth = 0,
        List<nint>? surfaces = null, List<Native.Box>? masks = null)
    {
        ct.ThrowIfCancellationRequested();
        var info = root.Current;
        if (depth > 5 || info.FrameworkId != "Win32" || info.NativeWindowHandle == 0)
        {
            if (checkClient != null) Desktop.CheckPasswordFields(root, masks);
            return false;
        }
        var children = root.FindAll(TreeScope.Children, Condition.TrueCondition).Cast<UI>().ToArray();
        var virtuals = children.Where(e => e.Current.NativeWindowHandle == 0).ToArray();
        var projected = virtuals.Length == 1 && string.IsNullOrEmpty(virtuals[0].Current.FrameworkId) &&
            (virtuals[0].Current.ControlType == ControlType.Pane ||
             info.ControlType == ControlType.Document && virtuals[0].Current.ControlType == ControlType.Custom);
        // An embedded pane in a regular app must not suppress its other
        // usable controls. Only take the visual shortcut on a wrapper chain.
        if (wrappersOnly && !projected && children.Length == 0) return false;
        if (!projected && (virtuals.Length > 0 || children.Length > 8))
        {
            if (checkClient != null) Desktop.CheckPasswordFields(root, masks);
            return false;
        }
        if (checkClient != null && (info.IsPassword || virtuals.Any(e => e.Current.IsPassword)))
            Desktop.CheckPasswordFields(root, masks);
        if (projected && surfaces != null)
        {
            if (!info.IsPassword && !virtuals[0].Current.IsPassword) surfaces.Add(info.NativeWindowHandle);
            return true;
        }
        if (projected) checkClient?.Invoke(info.NativeWindowHandle);
        bool found = projected;
        foreach (var child in children)
        {
            if (child.Current.NativeWindowHandle == 0) continue;
            if (found && checkClient == null && surfaces == null && (!wrappersOnly || projected)) break;
            var type = child.Current.ControlType;
            if (type == ControlType.Pane || type == ControlType.Document)
            {
                var branch = Explore(child, ct, wrappersOnly, checkClient, depth + 1, surfaces, masks);
                if (wrappersOnly && !branch) return false;
                found |= branch;
            }
            else if (wrappersOnly) return false;
            else if (checkClient != null) Desktop.CheckPasswordFields(child, masks);
        }
        return found;
    }

    internal static bool Candidate(Target t, CancellationToken ct, bool wrappersOnly = true)
    {
        t.Guard(ct);
        if (t.Process.ToLowerInvariant() is "msedge" or "chrome" or "brave" or "firefox") return false;
        return Explore(UI.FromHandle(t.Handle), ct, wrappersOnly);
    }

    internal static void CheckState(int state)
    {
        if ((state & Protected) != 0) throw new InvalidOperationException("检测到密码框，未发送截图。");
    }

    internal static int Verify(Target t, CancellationToken ct, List<VisualButton>? buttons = null, List<Native.Box>? masks = null)
    {
        t.Guard(ct);
        var window = Native.Bounds(t.Handle);
        int total = 0;
        void CheckClient(nint handle)
        {
            t.Guard(ct);
            if (handle != t.Handle && Native.GetAncestor(handle, 2) != t.Handle) throw Incomplete();
            var iid = typeof(IAccessible).GUID;
            Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(handle, Client, ref iid, out var client));
            total += WalkClient(client, window, ct, buttons, masks);
        }
        if (!Explore(UI.FromHandle(t.Handle), ct, false, CheckClient, masks:masks)) throw Incomplete();
        t.Guard(ct);
        if (Native.Bounds(t.Handle) != window) throw Incomplete();
        return total;
    }

    static int WalkClient(IAccessible client, Native.Box window, CancellationToken ct, List<VisualButton>? buttons, List<Native.Box>? masks)
    {
        int total = 0;
        void Walk(IAccessible node, int id, int depth)
        {
            ct.ThrowIfCancellationRequested();
            if (depth > 64 || ++total > Limit) throw Incomplete();
            if (node.get_accState(id) is not int state) throw Incomplete();
            if ((state & Protected) != 0)
            {
                if ((state & 0x18000) != 0) return;
                node.accLocation(out int x, out int y, out int width, out int height, id);
                if (masks == null || width <= 0 || height <= 0) throw Incomplete();
                masks.Add(new(x,y,checked(x+width),checked(y+height)));
                return;
            }
            if (buttons != null && (state & 0x18001) == 0)
                VisualButton.Collect(buttons, node, id, window);
            if (id != 0) return;
            var count = node.accChildCount;
            if (count == 0) return;
            if (count < 0 || count > Limit - total) throw Incomplete();
            var children = new object[count];
            if (AccessibleChildren(node, 0, count, children, out var actual) != 0 || actual != count) throw Incomplete();
            foreach (var child in children)
            {
                if (child is IAccessible element) Walk(element, 0, depth + 1);
                else if (child is int key && key > 0) Walk(node, key, depth + 1);
                else throw Incomplete();
            }
        }
        Walk(client, 0, 0);
        if (total < 2) throw Incomplete();
        return total;
    }
    static InvalidOperationException Incomplete() => new("窗口控件树不完整，未发送截图。");
}
