using System.Windows;
using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

// A flyout may have its own HWND while the original app keeps keyboard
// activation. Keep the original foreground guard and scope only menu items.
internal sealed record MenuSurface(UI Root, nint Handle)
{
    internal bool Hit(Target target, Pt point) =>
        target.Active && Pid(Handle) == target.Pid && IsWindowVisible(Handle) &&
        GetAncestor(WindowFromPoint(point), 2) == Handle;
}

internal static partial class Desktop
{
    // Owner-drawn Win32 menus may expose rectangles and IDs, but paint
    // their own labels. Match each caption to an enabled, hit-tested row.
    internal static async Task<Snapshot?> NativeCommands(Target t, nint popup, bool vision, CancellationToken ct)
    {
        t.Guard(ct);
        if (popup == 0 || MenuOf(t) != popup) return null;
        var menu = UI.FromHandle(popup);
        if (menu.Current.ControlType != ControlType.Menu || menu.Current.ProcessId != t.Pid) return null;
        if (ReadCommands(t, menu, ct) is { } direct) return direct;
        if (!vision) return null;
        List<Box> masks = [];
        CheckPasswordFields(menu, masks);
        var bounds = Bounds(popup);
        var bitmap = WindowImage.Frame(t, bounds, 4096, ct, menu:popup, masks:masks);
        var labels = await CommandLabels.Read(bitmap,ct);
        if (MenuOf(t) != popup || Bounds(popup) != bounds) return null;
        return ReadCommands(t,menu,ct,labels,bounds);
    }

    internal static Snapshot? OwnedMenu(Target t, nint surface, CancellationToken ct)
    {
        t.Guard(ct);
        if (!IsWindowVisible(surface) || !PopupTracker.OwnedBy(surface, t)) return null;
        try
        {
            var root = UI.FromHandle(surface);
            var entry = root.FindFirst(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.MenuItem));
            if (entry == null) return null;
            var menu = ReadMenu(t, entry, ct);
            if (menu != null) return menu;
            // Some frameworks expose MenuItems directly under a popup pane.
            if (root.FindFirst(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.MenuBar)) != null)
                return null;
            return ReadCommands(t, root, ct);
        }
        catch (ElementNotAvailableException) { return null; }
    }

    internal static Snapshot? ActiveMenu(Target t, CancellationToken ct)
    {
        t.Guard(ct);
        try
        {
            var focused = UI.FocusedElement;
            if (focused == null || focused.Current.ProcessId != t.Pid) return null;
            var role = focused.Current.ControlType;
            if (role != ControlType.Menu && role != ControlType.MenuItem) return null;
            return ReadMenu(t, focused, ct);
        }
        catch (ElementNotAvailableException) { return null; }
    }

    // Some providers keep focus on the invoking row. Only use a real menu
    // ancestor here, never a permanent menu bar or an arbitrary sibling.
    static Snapshot? MenuFromItems(Target t, List<ControlRef> items, CancellationToken ct)
    {
        foreach (var candidate in items.Where(i => i.Role == "MenuItem").OrderByDescending(i => i.Focused).Take(6))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (ReadMenu(t, candidate.Element, ct) is { } menu) return menu;
            }
            catch (ElementNotAvailableException) { }
        }
        return null;
    }

    static bool BelongsTo(Target t, UI root, nint surface)
    {
        if (surface == 0 || Pid(surface) != t.Pid || !IsWindowVisible(surface) || IsIconic(surface) ||
            root.Current.ProcessId != t.Pid || root.Current.IsOffscreen) return false;
        return surface == t.Handle ? Related(root, UI.FromHandle(t.Handle)) :
            PopupTracker.OwnedBy(surface, t) || surface == MenuOf(t) || Related(root, UI.FromHandle(t.Handle));
    }

    static Snapshot? ReadMenu(Target t, UI source, CancellationToken ct)
    {
        var menu = source;
        for (int depth = 0; menu.Current.ControlType != ControlType.Menu; depth++)
        {
            if (depth >= 5 || menu.Current.ControlType == ControlType.MenuBar ||
                menu.Current.ControlType == ControlType.Window) return null;
            menu = TreeWalker.ControlViewWalker.GetParent(menu);
            if (menu == null) return null;
        }
        return ReadCommands(t, menu, ct);
    }

    static Snapshot? ReadCommands(Target t, UI menu, CancellationToken ct,
        CommandLabel[]? labels=null, Box bounds=default)
    {
        var controls = menu.FindAll(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.MenuItem));
        List<ControlRef> items = [];
        MenuSurface? surface = null;
        foreach (UI e in controls)
        {
            ct.ThrowIfCancellationRequested();
            var c = e.Current;
            if (!c.IsEnabled || c.IsOffscreen || c.IsPassword || c.ProcessId != t.Pid ||
                c.BoundingRectangle.IsEmpty) continue;
            var rect = ToBox(c.BoundingRectangle);
            var name = c.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                var caption=labels?.Where(l=>rect.Contains(new Pt(bounds.Left+l.X,bounds.Top+l.Y))).OrderBy(l=>l.X).FirstOrDefault();
                if(caption==null) continue;
                name=caption.Text;
            }
            if (rect.Width < 4 || rect.Height < 4) continue;
            var handle = GetAncestor(WindowFromPoint(rect.Center), 2);
            if (surface == null)
            {
                if (!BelongsTo(t, menu, handle)) continue;
                var hit = UI.FromPoint(new Point(rect.Center.X, rect.Center.Y));
                if (hit == null || !MenuHit(hit, e, menu, handle)) continue;
                surface = new(menu, handle);
            }
            if (surface.Handle != handle) continue;
            items.Add(new(items.Count + 1, "MenuItem", Short(name), rect, e, c.HasKeyboardFocus, false)
            {
                Menu = surface, HostedLabel = c.Name, ProviderId = c.AutomationId, State = StateOf(e, false)
            });
            if (items.Count == 80) break;
        }
        t.Guard(ct);
        return items.Count == 0 ? null : new Snapshot(Bounds(t.Handle), items);
    }

    static bool MenuHit(UI hit, UI item, UI menu, nint surface)
    {
        if (hit.Current.IsPassword) return false;
        if (Related(hit, item)) return true;
        // A XAML island may expose its host pane instead of a leaf under
        // the pointer. Only allow direct invocation of a proven descendant.
        return (hit.Current.ControlType == ControlType.Pane || hit.Current.ControlType == ControlType.Window) &&
            hit.Current.NativeWindowHandle != 0 &&
            GetAncestor(hit.Current.NativeWindowHandle, 2) == surface && Related(menu, hit) &&
            item.GetCurrentPropertyValue(UI.IsInvokePatternAvailableProperty) is true;
    }

    static bool CheckMenuItem(Target t, MenuSurface menu, ControlRef item, Pt p)
    {
        var e = item.Element;
        var c = e.Current;
        if (c.ControlType != ControlType.MenuItem || c.ProcessId != t.Pid ||
            c.Name != item.HostedLabel || c.AutomationId != item.ProviderId ||
            !item.Rect.Contains(p) || !BelongsTo(t, menu.Root, menu.Handle) || !Related(e, menu.Root)) return false;
        var hit = UI.FromPoint(new Point(p.X, p.Y));
        return hit != null && MenuHit(hit, e, menu.Root, menu.Handle);
    }
}
