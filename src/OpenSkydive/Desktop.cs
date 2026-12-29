using System.Windows.Automation;
using System.Windows;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

internal record ControlRef(int Id, string Role, string Name, Box Rect, UI Element, bool Focused, bool Editable, string? Link = null)
{
    public object Describe(Box window) => new
    {
        id = Id,
        role = Role,
        name = Name,
        link = Link,
        focused = Focused,
        editable = Editable,
        x = (Rect.Center.X - window.Left) * 1000 / window.Width,
        y = (Rect.Center.Y - window.Top) * 1000 / window.Height
    };
}
internal record Snapshot(Box Bounds, List<ControlRef> Items, string? Image = null, PageInfo? Page = null, Uri? Location = null)
{
    internal FrameWatch.Sample? LocalFrame { get; init; }
    internal bool InPopup { get; init; }
    internal string? PopupRecipient { get; init; }
    internal IReadOnlyList<VisualButton> Buttons { get; init; } = [];
    // IDs are snapshot-local. Reject the same visible candidate even if it has
    // been renumbered, without hiding another row with the same label.
    internal Snapshot WithoutFailed(IReadOnlyList<ControlRef> failed)
    {
        if (failed.Count == 0) return this;
        return this with
        {
            Items = Items.Where(c => c is { Editable: true, Focused: true } ||
                !failed.Any(f => f.Role == c.Role && f.Name == c.Name &&
                    Math.Abs(f.Rect.Center.X - c.Rect.Center.X) <= 6 &&
                    Math.Abs(f.Rect.Center.Y - c.Rect.Center.Y) <= 6)).ToList()
        };
    }
    public ControlRef Get(int id) => Items.Find(c => c.Id == id) ?? throw new InvalidOperationException("窗口中找不到指定控件，已停止。");
}
// Thrown before any UIA action or keystroke has been dispatched.
internal class TargetUnavailableException(string message) : InvalidOperationException(message);
internal sealed class ObscuredTargetException() : TargetUnavailableException("目标被遮挡或裁切，尚未点击。");
internal sealed class BeforeClickTimeout(string message) : TargetUnavailableException(message);
internal static class Desktop
{
    static readonly ControlType[] Roles = [ControlType.Button,ControlType.Edit,ControlType.Document,
        ControlType.CheckBox,ControlType.ComboBox,ControlType.ListItem,ControlType.RadioButton,ControlType.Hyperlink,
        ControlType.MenuItem,ControlType.TabItem,ControlType.TreeItem,ControlType.SplitButton,ControlType.DataItem,ControlType.HeaderItem,ControlType.Custom];
    static Box ToBox(Rect r) => new((int)Math.Ceiling(r.Left), (int)Math.Ceiling(r.Top), (int)Math.Floor(r.Right), (int)Math.Floor(r.Bottom));
    static string Short(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var v = s.Trim().Replace('\n', ' ').Replace('\r', ' ');
        return v[..Math.Min(72, v.Length)];
    }
    public static Snapshot Inspect(Target t, CancellationToken ct, bool vision = false)
    {
        var browser = t.Process.ToLowerInvariant() is "msedge" or "chrome" or "firefox" or "brave";
        var view = Scan(t, ct, vision, browser);
        // Chromium may start exposing its renderer tree only after the first UIA call.
        if (browser && !view.Items.Any(c => c.Role == "Document"))
        {
            foreach (var delay in new[] { 150, 300, 550 })
            {
                if (ct.WaitHandle.WaitOne(delay)) ct.ThrowIfCancellationRequested();
                view = Scan(t, ct, vision, browser);
                if (view.Items.Any(c => c.Role == "Document")) break;
            }
        }
        return vision ? WindowImage.Capture(t, view, ct) : view;
    }
    internal static void CheckImagePermission(Target t, CancellationToken ct)
    {
        t.Guard(ct);
        CheckPasswordFields(UI.FromHandle(t.Handle));
        t.Guard(ct);
    }
    internal static void CheckPasswordFields(UI root)
    {
        var password = new PropertyCondition(UI.IsPasswordProperty, true);
        var visible = new PropertyCondition(UI.IsOffscreenProperty, false);
        if (root.Current.IsPassword || root.FindFirst(TreeScope.Descendants, new AndCondition(password, visible)) != null)
            throw new InvalidOperationException("检测到密码框，未发送截图。");
    }

    // Some providers expose the focused editor quickly even when the window's
    // descendants are too expensive to enumerate. Never export its text.
    internal static ControlRef? FocusedEditor(Target t, CancellationToken ct)
    {
        t.Guard(ct);
        var e = UI.FocusedElement;
        if (e == null) return null;
        var c = e.Current;
        if (c.ControlType != ControlType.Edit || c.IsPassword || !c.IsEnabled || c.IsOffscreen ||
            !c.HasKeyboardFocus || c.BoundingRectangle.IsEmpty ||
            e.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty, true) is not false ||
            !Related(e, UI.FromHandle(t.Handle))) return null;
        var rect = ToBox(c.BoundingRectangle);
        if (rect.Width < 4 || rect.Height < 4 || !Bounds(t.Handle).Contains(rect.Center)) return null;
        t.Guard(ct);
        return new ControlRef(1, "Edit", "当前已聚焦的输入框", rect, e, true, true);
    }

    internal static Snapshot Scan(Target t, CancellationToken ct, bool vision, bool browser, UI? page = null)
    {
        t.Guard(ct);
        var root = page ?? UI.FromHandle(t.Handle);
        var bounds = Bounds(t.Handle);
        var request = new CacheRequest();
        foreach (var property in new[]{UI.NameProperty,UI.ControlTypeProperty,UI.BoundingRectangleProperty,
            UI.IsEnabledProperty,UI.IsOffscreenProperty,UI.IsPasswordProperty,UI.AutomationIdProperty,UI.ClassNameProperty,
            UI.HasKeyboardFocusProperty,UI.IsInvokePatternAvailableProperty,ValuePattern.IsReadOnlyProperty,UI.HelpTextProperty})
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
                    if (c.IsOffscreen || c.BoundingRectangle.IsEmpty) continue;
                    if (vision && c.IsPassword) throw new InvalidOperationException("检测到密码框，未发送截图。");
                    if (!c.IsEnabled || c.IsPassword) continue;
                    var b = ToBox(c.BoundingRectangle);
                    if (b.Width < 4 || b.Height < 4 || !bounds.Contains(b.Center) &&
                        (Math.Min(bounds.Right, b.Right) - Math.Max(bounds.Left, b.Left) < 4 ||
                         Math.Min(bounds.Bottom, b.Bottom) - Math.Max(bounds.Top, b.Top) < 4)) continue;
                    var role = c.ControlType.ProgrammaticName.Split('.').Last();
                    var name = Short(c.Name);
                    if (page != null && role == "Edit" && name.Length == 0) name = Short(c.HelpText);
                    if (role == "Custom" && e.GetCachedPropertyValue(UI.IsInvokePatternAvailableProperty) is not true) continue;
                    var readOnly = e.GetCachedPropertyValue(ValuePattern.IsReadOnlyProperty, true);
                    bool editable = readOnly is not true && (role is "Edit" or "ComboBox" || role == "Document" && (!browser || readOnly is false));
                    if (role == "Document") name = editable ? "文档编辑区" : "网页";
                    if (role == "Edit" && (name.Length > 36 || name.Contains('@'))) name = "输入框";
                    if (name.Length == 0) name = Short(c.AutomationId);
                    if (page != null && role == "Edit" && editable &&
                        System.Text.RegularExpressions.Regex.IsMatch($"{c.ClassName} {c.AutomationId} {c.HelpText}", @"(?i)(?:^|[^a-z])search(?:box|input|field)?(?:$|[^a-z])|搜索|检索"))
                        name = name.Length == 0 ? "搜索框" : Short("搜索框 " + name);
                    if (c.AutomationId is "Close" or "Minimize" or "Maximize" or "Restore" or "SystemMenuBar") continue;
                    var link = page != null && role == "Hyperlink" ? Browser.Locator(e) : null;
                    list.Add(new(0, role, name, b, e, c.HasKeyboardFocus, editable, link));
                }
                catch (ElementNotAvailableException) { }
            }
        }
        t.Guard(ct);
        var items = list.OrderByDescending(i => i.Focused).ThenByDescending(i => i.Editable)
            .ThenBy(i => i.Role == "TabItem")
            .Take(180).Select((c, i) => c with { Id = i + 1 }).ToList();
        return new(bounds, items);
    }
    // Local verification only. Never include existing field contents in the planner request.
    public static string? ReadText(ControlRef item)
    {
        var e = item.Element;
        if (!item.Editable || e.Current.IsPassword) return null;
        string? text = null;
        if (e.TryGetCurrentPattern(TextPattern.Pattern, out var p))
            text = ((TextPattern)p).DocumentRange.GetText(4097);
        else if (e.TryGetCurrentPattern(ValuePattern.Pattern, out p))
            text = ((ValuePattern)p).Current.Value;
        return text?.Length <= 4096 ? text.Replace("\r\n", "\n").TrimEnd('\r').Replace('\r', '\n') : null;
    }
    public static string CheckPixel(Target target, Pt p, CancellationToken ct)
    {
        target.Guard(ct);
        var e = UI.FromPoint(new Point(p.X, p.Y));
        if (!Hit(target.Handle, p) || e == null || e.Current.IsPassword || !Related(e, UI.FromHandle(target.Handle)))
            throw new InvalidOperationException("无法确认落点属于目标窗口，或落点为密码框。");
        target.Guard(ct);
        return e.Current.ControlType == ControlType.Button ? e.Current.Name.Trim() : "";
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
    static Box CurrentBox(ControlRef item)
    {
        var current = item.Element.Current;
        if (current.IsPassword) throw new InvalidOperationException("密码框不可操作。");
        if (!current.IsEnabled || current.IsOffscreen || current.BoundingRectangle.IsEmpty)
            throw new TargetUnavailableException("目标控件不再可用，已停止。");
        return ToBox(current.BoundingRectangle);
    }
    static bool Matches(Target t, ControlRef item, Pt p, out bool covered)
    {
        covered = !Hit(t.Handle, p);
        if (covered) return false;
        var under = UI.FromPoint(new Point(p.X, p.Y));
        if (under == null || under.Current.IsPassword) return false;
        if (Related(under, item.Element)) return true;
        // A provider returning only its container is inconclusive, not proof of an overlay.
        covered = !Related(item.Element, under);
        return false;
    }
    static IEnumerable<Pt> Candidates(Box rect)
    {
        yield return rect.Center;
        foreach (var (xf, yf) in new[] { (20, 50), (80, 50), (50, 25), (50, 75), (10, 25), (90, 25), (10, 75), (90, 75) })
            yield return new(rect.Left + rect.Width * xf / 100, rect.Top + rect.Height * yf / 100);
    }
    internal static Pt Locate(Target t, ControlRef item, CancellationToken ct)
    {
        try
        {
            t.Guard(ct);
            var rect = CurrentBox(item);
            var frame = Bounds(t.Handle);
            var clip = new Box(Math.Max(rect.Left, frame.Left), Math.Max(rect.Top, frame.Top),
                Math.Min(rect.Right, frame.Right), Math.Min(rect.Bottom, frame.Bottom));
            if (clip.Width >= 4 && clip.Height >= 4)
            {
                var blocked = true;
                foreach (var p in Candidates(clip).Distinct())
                {
                    t.Guard(ct);
                    if (Matches(t, item, p, out var covered)) return p;
                    blocked &= covered;
                }
                if (blocked && CurrentBox(item) == rect && Bounds(t.Handle) == frame)
                    throw new ObscuredTargetException();
            }
            throw new TargetUnavailableException($"无法确认{(item.Editable ? "输入框" : "控件")}的可见位置，请检查弹窗或遮挡。");
        }
        catch (ElementNotAvailableException)
        {
            throw new TargetUnavailableException("页面中原来的控件已消失。");
        }
    }
    static void CheckPoint(Target t, ControlRef item, Pt point, CancellationToken ct)
    {
        t.Guard(ct);
        if (!CurrentBox(item).Contains(point) || !Matches(t, item, point, out _))
            throw new TargetUnavailableException("移动过程中落点已改变，未执行点按。");
    }
    public static void ActAt(Target t, ControlRef item, Pt point, Action commit, CancellationToken ct)
    {
        CheckPoint(t, item, point, ct);
        var e = item.Element;
        if (item.Editable)
        {
            commit(); e.SetFocus();
            return;
        }
        object? pattern;
        if (e.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
        {
            commit(); ((InvokePattern)pattern).Invoke(); return;
        }
        if (e.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
        {
            commit(); ((TogglePattern)pattern).Toggle(); return;
        }
        if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
        {
            commit(); ((SelectionItemPattern)pattern).Select(); return;
        }
        if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pattern))
        {
            commit(); ((ExpandCollapsePattern)pattern).Expand(); return;
        }
        throw new TargetUnavailableException("这个控件不支持独立点按。已保留主鼠标位置。");
    }
    public static UI CheckKeyboard(Target t, ControlRef? item, CancellationToken ct, UI? verified = null)
    {
        t.Guard(ct);
        var e = UI.FocusedElement;
        if (e == null || e.Current.IsPassword)
            throw new InvalidOperationException("无法确认键盘焦点或目标为密码框，已停止。");
        // The first character checks the entire ancestry. On subsequent characters the
        // focused runtime ID must stay identical, even for nested browser inputs.
        if (verified != null)
        {
            if (!Automation.Compare(e, verified)) throw new InvalidOperationException("输入焦点已改变，已停止。");
        }
        else if (!Related(e, UI.FromHandle(t.Handle)) || item != null && (!item.Editable || !Related(e, item.Element)))
            throw new InvalidOperationException("输入框没有获得焦点，已停止。");
        t.Guard(ct);
        return e;
    }
}
