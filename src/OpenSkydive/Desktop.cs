using System.Windows.Automation;
using System.Windows;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

internal record ControlRef(int Id, string Role, string Name, Box Rect, UI Element)
{
    public bool Editable => Role is "Edit" or "Document" or "ComboBox";
    public object Describe() => new { id = Id, role = Role, name = Name };
}
internal record Snapshot(Box Bounds, List<ControlRef> Items)
{
    public ControlRef Get(int id) => Items.Find(c => c.Id == id) ?? throw new InvalidOperationException("窗口中找不到指定控件，已停止。");
}
internal static class Desktop
{
    static readonly ControlType[] Roles = [ControlType.Button,ControlType.Edit,ControlType.Document,
        ControlType.CheckBox,ControlType.ComboBox,ControlType.ListItem,ControlType.RadioButton,ControlType.Hyperlink,
        ControlType.MenuItem,ControlType.TabItem,ControlType.TreeItem,ControlType.SplitButton];
    static Box ToBox(Rect r) => new((int)Math.Ceiling(r.Left), (int)Math.Ceiling(r.Top), (int)Math.Floor(r.Right), (int)Math.Floor(r.Bottom));
    static string Short(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var v = s.Trim().Replace('\n', ' ').Replace('\r', ' ');
        return v[..Math.Min(72, v.Length)];
    }
    public static Snapshot Inspect(Target t, CancellationToken ct)
    {
        t.Guard(ct);
        var root = UI.FromHandle(t.Handle);
        var bounds = Bounds(t.Handle);
        var request = new CacheRequest();
        foreach (var property in new[]{UI.NameProperty,UI.ControlTypeProperty,UI.BoundingRectangleProperty,
            UI.IsEnabledProperty,UI.IsOffscreenProperty,UI.IsPasswordProperty,UI.AutomationIdProperty})
            request.Add(property);
        List<ControlRef> list = [];
        using (request.Activate())
        {
            var filter = new OrCondition(Roles.Select(role => (System.Windows.Automation.Condition)new PropertyCondition(UI.ControlTypeProperty, role)).ToArray());
            foreach (UI e in root.FindAll(TreeScope.Descendants, filter))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var c = e.Cached;
                    if (c.IsOffscreen || !c.IsEnabled || c.IsPassword || c.BoundingRectangle.IsEmpty) continue;
                    var b = ToBox(c.BoundingRectangle);
                    if (b.Width < 4 || b.Height < 4 || !bounds.Contains(b.Center)) continue;
                    var role = c.ControlType.ProgrammaticName.Split('.').Last();
                    var name = Short(c.Name);
                    if (role == "Document") name = "文档编辑区";
                    if (role == "Edit" && (name.Length > 36 || name.Contains('@'))) name = "输入框";
                    if (name.Length == 0) name = Short(c.AutomationId);
                    if (c.AutomationId is "Close" or "Minimize" or "Maximize" or "Restore" or "SystemMenuBar") continue;
                    list.Add(new(list.Count + 1, role, name, b, e));
                    if (list.Count >= 140) break;
                }
                catch (ElementNotAvailableException) { }
            }
        }
        t.Guard(ct);
        return new(bounds, list);
    }
    static bool Related(UI child, UI ancestor)
    {
        UI? item = child;
        for (int i = 0; item != null && i < 40; i++)
        {
            if (Automation.Compare(item, ancestor)) return true;
            item = TreeWalker.RawViewWalker.GetParent(item);
        }
        return false;
    }
    public static void CheckPoint(Target t, ControlRef item, Pt point, CancellationToken ct)
    {
        t.Guard(ct);
        if (!Hit(t.Handle, point)) throw new InvalidOperationException("目标被其他窗口遮挡，已停止。");
        var current = item.Element.Current;
        if (current.IsPassword || !current.IsEnabled || current.IsOffscreen || current.BoundingRectangle.IsEmpty ||
            !ToBox(current.BoundingRectangle).Contains(point))
            throw new InvalidOperationException("目标控件发生变化，已停止。");
        var under = UI.FromPoint(new Point(point.X, point.Y));
        if (under == null || under.Current.IsPassword || !Related(under, item.Element))
            throw new InvalidOperationException("落点与选定控件不符，已停止。");
    }
    public static void ActAt(Target t, ControlRef item, Pt point, CancellationToken ct)
    {
        CheckPoint(t, item, point, ct);
        var e = item.Element;
        if (item.Editable)
        {
            t.Guard(ct); e.SetFocus();
            return;
        }
        object? pattern;
        if (e.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
        {
            t.Guard(ct); ((InvokePattern)pattern).Invoke(); return;
        }
        if (e.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
        {
            t.Guard(ct); ((TogglePattern)pattern).Toggle(); return;
        }
        if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
        {
            t.Guard(ct); ((SelectionItemPattern)pattern).Select(); return;
        }
        if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pattern))
        {
            t.Guard(ct); ((ExpandCollapsePattern)pattern).Expand(); return;
        }
        throw new InvalidOperationException("这个控件不支持独立点按。已保留主鼠标位置。");
    }
    public static void CheckKeyboard(Target t, ControlRef? item, CancellationToken ct)
    {
        t.Guard(ct);
        var e = UI.FocusedElement;
        if (e == null || e.Current.IsPassword || !Related(e, UI.FromHandle(t.Handle)))
            throw new InvalidOperationException("无法确认键盘焦点或目标为密码框，已停止。");
        if (item != null && (!item.Editable || !Related(e, item.Element)))
            throw new InvalidOperationException("输入框没有获得焦点，已停止。");
        t.Guard(ct);
    }
}
