using System.Runtime.InteropServices;
using System.Windows.Automation;
using Accessibility;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

// Win32 can project an entire MSAA client through one virtual UIA pane.
// Read the native protected state directly instead of requesting every UIA
// property across that bridge. A partial walk must never authorize an image.
internal static class LegacyCheck
{
    const uint Client = 0xfffffffc; // OBJID_CLIENT
    const int Protected = 0x20000000; // STATE_SYSTEM_PROTECTED
    const int Limit = 4096;
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(nint handle, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible result);
    [DllImport("oleacc.dll")]
    static extern int AccessibleChildren(IAccessible root, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int actual);

    static bool ProjectedPane(UI e) => e.Current.ControlType == ControlType.Pane &&
        e.Current.NativeWindowHandle == 0 && string.IsNullOrEmpty(e.Current.FrameworkId);

    internal static bool Candidate(Target t, CancellationToken ct)
    {
        t.Guard(ct);
        if (t.Process.ToLowerInvariant() is "msedge" or "chrome" or "brave" or "firefox") return false;
        var root = UI.FromHandle(t.Handle);
        if (root.Current.FrameworkId != "Win32") return false;
        var children = root.FindAll(TreeScope.Children, Condition.TrueCondition);
        return children.Cast<UI>().Count(ProjectedPane) == 1 &&
            children.Cast<UI>().All(e => e.Current.NativeWindowHandle != 0 || ProjectedPane(e));
    }

    internal static void CheckState(int state)
    {
        if ((state & Protected) != 0) throw new InvalidOperationException("检测到密码框，未发送截图。");
    }

    internal static int Verify(Target t, CancellationToken ct, List<VisualButton>? buttons = null)
    {
        t.Guard(ct);
        var root = UI.FromHandle(t.Handle);
        if (root.Current.IsPassword) CheckState(Protected);
        int panes = 0;
        foreach (UI e in root.FindAll(TreeScope.Children, Condition.TrueCondition))
        {
            if (e.Current.IsPassword) CheckState(Protected);
            if (ProjectedPane(e)) panes++;
            else if (e.Current.NativeWindowHandle != 0) Desktop.CheckPasswordFields(e);
            else throw Incomplete();
        }
        if (panes != 1) throw Incomplete();
        var iid = typeof(IAccessible).GUID;
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(t.Handle, Client, ref iid, out var client));
        var window = Native.Bounds(t.Handle);
        int total = 0;
        void Walk(IAccessible node, int id, int depth)
        {
            ct.ThrowIfCancellationRequested();
            if (depth > 64 || ++total > Limit) throw Incomplete();
            if (node.get_accState(id) is not int state) throw Incomplete();
            CheckState(state);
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
        t.Guard(ct);
        if (total < 2) throw Incomplete();
        return total;
    }
    static InvalidOperationException Incomplete() => new("窗口控件树不完整，未发送截图。");
}
