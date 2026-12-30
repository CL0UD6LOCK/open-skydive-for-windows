using System.Runtime.InteropServices;
using Accessibility;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

internal sealed record LegacyTarget(int Role, string Name, Box Rect, string OriginalLabel);

internal static partial class LegacyCheck
{
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromPoint(Pt point, [MarshalAs(UnmanagedType.Interface)] out IAccessible node,
        [MarshalAs(UnmanagedType.Struct)] out object child);

    // The embedded document may be repainted between observation and
    // dispatch. Reacquire the actual hit, never invoke the host window.
    internal static bool Matches(LegacyTarget expected, Pt point)
    {
        try
        {
            if (!expected.Rect.Contains(point) || AccessibleObjectFromPoint(point, out var node, out var child) != 0 ||
                child is not int id || id < 0) return false;
            for (var level = 0; level < 4; level++)
            {
                if (node.get_accState(id) is not int state || !Usable(state) || node.get_accRole(id) is not int role) return false;
                if (role == expected.Role && Describe(node, id, role) == expected) return true;
                if (RoleName(role) != null && !(expected.Role == 46 && role == 42)) return false;
                if (id == 0)
                {
                    if (node.accParent is not IAccessible parent) return false;
                    node = parent;
                }
                id = 0;
            }
        }
        catch (COMException) { }
        return false;
    }

    internal static bool Usable(int state) => (state & (Protected | 0x18001)) == 0;

    // Reacquire from the actual point for every read. In some hosts the UIA
    // focus is the whole page, while MSAA exposes the active child reliably.
    // Values are used only for local readback, never included in Describe.
    internal static string? ReadQuery(Target t, LegacyTarget field, CancellationToken ct)
    {
        t.Guard(ct);
        var point = field.Rect.Center;
        if (field.Role is not (42 or 46) || !Desktop.IsSearch(field.OriginalLabel) || !Hit(t.Handle, point)) return null;
        try
        {
            if (AccessibleObjectFromPoint(point, out var node, out var child) != 0 || child is not int id || id < 0 ||
                node.get_accState(id) is not int state || !QueryFocus(state) ||
                node.get_accRole(id) is not int role || role != field.Role || Describe(node, id, role) != field)
                return null;
            var value = node.get_accValue(id);
            t.Guard(ct);
            return Hit(t.Handle, point) && node.get_accState(id) is int after && QueryFocus(after) ? value : null;
        }
        catch (COMException) { return null; }
    }

    // STATE_SYSTEM_FOCUSED required, STATE_SYSTEM_READONLY rejected.
    internal static bool QueryFocus(int state) => Usable(state) && (state & 0x44) == 4;

    static LegacyTarget Describe(IAccessible node, int id, int role)
    {
        node.accLocation(out int left, out int top, out int width, out int height, id);
        var original = node.get_accName(id) ?? "";
        var name = Desktop.Short(original);
        if (role is 42 or 46) name = Desktop.IsSearch(name) ? "搜索框" : "输入框";
        return new(role, name, new Box(left, top, left + width, top + height), original);
    }

    // This bounded pass is solely for individual controls. It cannot authorize
    // an image. Don't read values, descriptions, or static document text.
    internal static List<ControlRef> ReadVisible(Target t, CancellationToken ct, int budgetMs)
    {
        var until = Environment.TickCount64 + budgetMs;
        // Some hosts enumerate an entire shell before entering a nested
        // document. A timed-out toolbar alone is a misleading action list.
        bool InBudget(List<ControlRef> controls) => Environment.TickCount64 < until ||
            (controls.Count < 12 && !controls.Any(c => c.SearchField) && Environment.TickCount64 < until + 1100);
        var bounds = Bounds(t.Handle);
        var root = UI.FromHandle(t.Handle);
        var surfaces = new List<nint>();
        Explore(root, ct, false, surfaces: surfaces);
        List<ControlRef> items = [];
        HashSet<LegacyTarget> seen = [];
        var queue = new Queue<(IAccessible Node, int Id)>();
        foreach (var h in surfaces)
        {
            t.Guard(ct);
            if (h != t.Handle && GetAncestor(h, 2) != t.Handle) continue;
            var iid = typeof(IAccessible).GUID;
            if (AccessibleObjectFromWindow(h, Client, ref iid, out var client) == 0 && client != null)
                queue.Enqueue((client, 0));
        }
        int remaining = 1200;
        while (queue.TryDequeue(out var entry) && remaining-- > 0 && items.Count < 64 && InBudget(items))
        {
            ct.ThrowIfCancellationRequested();
            var (node, id) = entry;
            try
            {
                if (node.get_accState(id) is not int state || !Usable(state)) continue;
                if (node.get_accRole(id) is int role && RoleName(role) is { } kind)
                {
                    var label = Describe(node, id, role);
                    var rect = label.Rect;
                    if (label.Name.Length > 0 && rect.Width >= 6 && rect.Height >= 6 &&
                        bounds.Contains(rect.Center) && Hit(t.Handle, rect.Center) && seen.Add(label))
                        items.Add(new(items.Count + 1, kind, label.Name, rect, root, kind == "Input" && (state & 4) != 0, false)
                            { Legacy = label, SearchField = kind == "Input" && (state & 0x40) == 0 && Desktop.IsSearch(label.Name) });
                }
                if (id != 0) continue;
                var count = Math.Min(node.accChildCount, 128);
                if (count <= 0 || queue.Count + count > 1200) continue;
                var children = new object[count];
                if (AccessibleChildren(node, 0, count, children, out var actual) < 0) continue;
                for (var i = 0; i < actual; i++)
                {
                    if (children[i] is IAccessible child) queue.Enqueue((child, 0));
                    else if (children[i] is int key && key > 0) queue.Enqueue((node, key));
                }
            }
            catch (COMException) { } // The renderer replaced this node.
        }
        t.Guard(ct);
        return Bounds(t.Handle) == bounds ? items : [];
    }

    static string? RoleName(int role) => role switch
    {
        12 => "MenuItem", 30 => "Hyperlink", 34 => "ListItem", 36 => "TreeItem", 37 => "TabItem",
        42 or 46 => "Input", 43 or 56 or 62 => "Button", 44 => "CheckBox", 45 => "RadioButton",
        _ => null
    };
}
