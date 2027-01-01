using System.Windows.Automation;
using System.Windows;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

internal record ControlRef(int Id, string Role, string Name, Box Rect, UI Element, bool Focused, bool Editable, string? Link = null)
{
    public string? Function { get; init; }
    public string? State { get; init; }
    internal string? Shortcut { get; init; }
    internal SliderRange? Range { get; init; }
    // Selection and keyboard focus are independent. A focused control can
    // remain focused after a different tool or swatch becomes active.
    internal bool? Selected => State switch
    {
        "Selected" or "On" => true,
        "Unselected" or "Off" => false,
        _ => null
    };
    internal string? ToolGroup { get; init; }
    internal bool EmbeddedAction { get; init; }
    internal bool PageField { get; init; }
    internal string? HostedLabel { get; init; }
    internal string? Owner { get; init; }
    internal MenuSurface? Menu { get; init; }
    internal LegacyTarget? Legacy { get; init; }
    internal bool CanActivate => Legacy == null && !Editable && (Role is "ListItem" or "TreeItem" or "DataItem") &&
        State is not ("On" or "Off" or "Indeterminate") && !string.IsNullOrWhiteSpace(Name) && !Agent.IsSensitive(Name);
    internal string? ProviderId { get; init; }
    internal bool SearchField { get; init; }
    // A projected MSAA control carries the host UIA root. Only the dedicated
    // search path can verify this focus. Never advertise a writable root.
    internal bool EmbeddedSearch => SearchField && Legacy?.Role is 42 or 46;
    internal bool KeyboardOnly => Editable && Focused && (Rect.Width < 4 || Rect.Height < 4);
    public object Describe(Box window, bool compact = false)
    {
        int x = (Rect.Center.X - window.Left) * 1000 / window.Width;
        int y = (Rect.Center.Y - window.Top) * 1000 / window.Height;
        Dictionary<string, object> data = [];
        if (!compact)
        {
            data["id"] = Id; data["role"] = Role; data["name"] = Name;
            data["x"] = x; data["y"] = y;
        }
        if (Shortcut != null) data["shortcut"] = Shortcut;
        if (Range != null) data["range"] = Range;
        if (Function != null) data["function"] = Function;
        if (Owner != null) data["owner"] = Owner;
        if (CanActivate) data["canDoubleClick"] = true;
        if (State != null) data["state"] = State;
        if ((ToolGroup != null || Role is "RadioButton" or "Button" or "SplitButton") && Selected.HasValue)
            data["selected"] = Selected.Value;
        if (ToolGroup != null) data["toolGroup"] = ToolGroup;
        if (SearchField) data["searchField"] = true;
        if (EmbeddedSearch) data["canSearch"] = true;
        if (KeyboardOnly) data["keyboardOnly"] = true;
        if (Link != null) data["link"] = Link;
        if (!compact || Focused) data["focused"] = Focused;
        if (!compact || Editable) data["editable"] = Editable;
        if (!compact) return data;
        return data.Count == 0 ? new object[] { Id, Role, Name, x, y } : new object[] { Id, Role, Name, x, y, data };
    }
}
internal sealed record SliderRange(double Min, double Max, double Value);
internal sealed record ScrollArea(int X, int Y, int Width, int Height, double? VerticalPercent, double? HorizontalPercent);
internal partial record Snapshot(Box Bounds, List<ControlRef> Items, string? Image = null, PageInfo? Page = null, Uri? Location = null)
{
    internal int Omitted { get; init; }
    internal IReadOnlyList<ScrollArea> ScrollAreas { get; init; } = [];
    internal int ReasoningRetries { get; init; }
    internal ExecutionState? Execution { get; init; }
    internal bool TimeCritical { get; init; }
    internal FrameWatch.Sample? LocalFrame { get; init; }
    internal string? VisualDocument { get; init; }
    internal IReadOnlyList<Box> Masks { get; init; } = [];
    internal VisualChangeSummary? VisualChanges { get; init; }
    internal object? Budget { get; init; }
    internal string? Application { get; init; }
    internal byte[]? Header { get; init; }
    internal CommandLabel[]? Captions { get; init; }
    internal string? ActiveFile { get; init; }
    internal Step? LastDrag { get; init; }
    internal string[]? RecentStrokes { get; init; }
    internal bool Drawing { get; init; }
    internal bool ExportDrawing { get; init; }
    internal string? PendingMark { get; init; }
    internal bool CheckingSubmission { get; init; }
    internal VisualCounter? Baseline { get; init; }
    internal bool InPopup { get; init; }
    internal bool InMenu => Items.Count > 0 && Items[0].Menu != null;
    internal bool ControlsOnly { get; init; }
    internal bool Loading { get; init; }
    internal ClickFeedback? Feedback { get; init; }
    internal string? ReviewHint { get; init; }
    internal InteractionResult? Interaction { get; init; }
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
    public ControlRef Get(int id) => Items.Find(c => c.Id == id) ?? throw new MissingControlException(id);
}

internal sealed class MissingControlException(int id) : InvalidOperationException(
    UiLang.Pick("当前界面中找不到目标控件。", "The target control is missing from this view."))
{
    internal int Id { get; } = id;
}
// Thrown before any UIA action or keystroke has been dispatched.
internal class TargetUnavailableException(string message) : InvalidOperationException(message);
internal sealed class MovedPointException() : TargetUnavailableException("落点已改变，尚未点击。");
internal sealed class FocusPendingException() : InvalidOperationException("输入框没有获得焦点，已停止。");
internal sealed class ObscuredTargetException() : TargetUnavailableException("目标被遮挡或裁切，尚未点击。");
internal sealed class BeforeClickTimeout(string message) : TargetUnavailableException(message);
internal static partial class Desktop
{
    static readonly ControlType[] Roles = [ControlType.Button,ControlType.Edit,ControlType.Document,
        ControlType.Slider,
        ControlType.CheckBox,ControlType.ComboBox,ControlType.ListItem,ControlType.RadioButton,ControlType.Hyperlink,
        ControlType.MenuItem,ControlType.TabItem,ControlType.TreeItem,ControlType.SplitButton,ControlType.DataItem,ControlType.HeaderItem,ControlType.Custom,ControlType.ProgressBar];
    internal static Box ToBox(Rect r) => new((int)Math.Ceiling(r.Left), (int)Math.Ceiling(r.Top), (int)Math.Floor(r.Right), (int)Math.Floor(r.Bottom));
    internal static string Short(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var v = s.Trim().Replace('\n', ' ').Replace('\r', ' ');
        return v[..Math.Min(72, v.Length)];
    }
    // A short identifier can distinguish icon-only actions and localized labels.
    // Exclude generated IDs, paths, user input and opaque data.
    static string? FunctionHint(string id, string name)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[A-Za-z][A-Za-z_ -]{2,47}\z") ||
            id.Equals(name, StringComparison.OrdinalIgnoreCase)) return null;
        return id.Replace('_', ' ').Replace('-', ' ');
    }
    // Ancestor labels distinguish identical commands in different rows and
    // toolbars. Never read document, editor or password content as context.
    static string? OwnerOf(UI e, CancellationToken ct)
    {
        var walker = TreeWalker.ControlViewWalker;
        string? fallback = null;
        try
        {
            for (int depth = 0; depth < 4; depth++)
            {
                ct.ThrowIfCancellationRequested();
                e = walker.GetParent(e);
                if (e == null) break;
                var c = e.Current;
                var role = c.ControlType;
                if (c.IsPassword || role == ControlType.Window || role == ControlType.Edit ||
                    role == ControlType.Document || role == ControlType.List) break;
                if (role != ControlType.ListItem && role != ControlType.DataItem && role != ControlType.Group &&
                    role != ControlType.TreeItem && role != ControlType.ToolBar && role != ControlType.Menu) continue;
                var name = Short(c.Name);
                if (name.Length > 0) return name;
                fallback ??= FunctionHint(c.AutomationId, "");
            }
        }
        catch (ElementNotAvailableException) { }
        return fallback;
    }

    static string? StateOf(UI e, bool cached)
    {
        object Value(AutomationProperty p) => cached ? e.GetCachedPropertyValue(p, true) : e.GetCurrentPropertyValue(p, true);
        if (Value(TogglePattern.ToggleStateProperty) is ToggleState toggle) return toggle.ToString();
        if (Value(SelectionItemPattern.IsSelectedProperty) is bool selected) return selected ? "Selected" : "Unselected";
        if (Value(ExpandCollapsePattern.ExpandCollapseStateProperty) is ExpandCollapseState expanded) return expanded.ToString();
        return null;
    }
    public static Snapshot Inspect(Target t, CancellationToken ct, bool vision = false)
    {
        var browser = t.Process.ToLowerInvariant() is "msedge" or "chrome" or "firefox" or "brave";
        if (!browser && !vision && ActiveMenu(t, ct) is { } menu) return menu;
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
    internal static void CheckImagePermission(Target t, CancellationToken ct, List<Box>? masks)
    {
        t.Guard(ct);
        CheckPasswordFields(UI.FromHandle(t.Handle), masks);
        t.Guard(ct);
    }
    internal static void CheckPasswordFields(UI root, List<Box>? masks = null)
    {
        var password = new PropertyCondition(UI.IsPasswordProperty, true);
        var visible = new PropertyCondition(UI.IsOffscreenProperty, false);
        foreach (UI field in root.FindAll(TreeScope.Subtree, new AndCondition(password, visible)))
        {
            var rect = field.Current.BoundingRectangle;
            if (masks == null || rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0)
                throw new InvalidOperationException("检测到密码框，无法确定遮盖范围，未发送截图。");
            masks.Add(ToBox(rect));
        }
    }

    internal static bool IsSearch(string metadata) => System.Text.RegularExpressions.Regex.IsMatch(metadata,
        @"(?i)(?:^|[^a-z])search(?:box|input|field|text(?:box)?)?(?:$|[^a-z])|搜索|检索|搜尋");

    // Some providers expose the focused editor quickly even when the window's
    // descendants are too expensive to enumerate. Never export its text.
    internal static ControlRef? FocusedEditor(Target t, CancellationToken ct, bool composer = false)
    {
        t.Guard(ct);
        var e = UI.FocusedElement;
        if (e == null) return null;
        var c = e.Current;
        if (c.ControlType != ControlType.Edit && !(composer && c.ControlType == ControlType.Document) ||
            c.IsPassword || !c.IsEnabled || c.IsOffscreen ||
            !c.HasKeyboardFocus || c.BoundingRectangle.IsEmpty ||
            !Writable(e, composer) ||
            !Related(e, UI.FromHandle(t.Handle))) return null;
        var rect = ToBox(c.BoundingRectangle);
        if (rect.Width < 4 || rect.Height < 4 || !Bounds(t.Handle).Contains(rect.Center)) return null;
        t.Guard(ct);
        var search = IsSearch($"{c.ClassName} {c.AutomationId} {c.HelpText} {c.Name}");
        return new ControlRef(1, c.ControlType == ControlType.Edit ? "Edit" : "Document",
            search ? "搜索框" : "当前已聚焦的输入框", rect, e, true, true)
            { SearchField = search };

        static bool Writable(UI element, bool allowRichText)
        {
            if (element.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty, true) is bool readOnly)
                return !readOnly;
            return allowRichText && element.TryGetCurrentPattern(TextPattern.Pattern, out var p) &&
                ((TextPattern)p).DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is false;
        }
    }

    internal static Snapshot Scan(Target t, CancellationToken ct, bool vision, bool browser, UI? page = null)
    {
        t.Guard(ct);
        var root = page ?? UI.FromHandle(t.Handle);
        var bounds = Bounds(t.Handle);
        var (list, scroll, loading) = ReadTree(root, bounds, ct, vision, browser, page != null);
        List<Box> masks = [];
        if (vision) CheckPasswordFields(root, masks);
        t.Guard(ct);
        var items = Catalog(list);
        if (!browser && page == null)
        {
            if (!vision && list.Any(i => i.Role == "MenuItem") &&
                MenuFromItems(t, list, ct) is { } menu) return menu;
            var duplicates = items.Where(i => (i.Role is "Button" or "CheckBox" or "MenuItem") && i.Name.Length > 0)
                .GroupBy(i => i.Name).Where(g => g.Count() > 1).SelectMany(g => g).Take(16).ToArray();
            foreach (var item in duplicates)
                items[item.Id - 1] = item with { Owner = OwnerOf(item.Element, ct) };
        }
        return new(bounds, items) { Loading = loading, ScrollAreas = scroll, Omitted = list.Count - items.Count, Masks = masks };
    }

    // Pure observation. Target identity and foreground ownership are enforced by Scan.
    internal static (List<ControlRef> Items, List<ScrollArea> Scroll, bool Loading) ReadTree(
        UI root, Box bounds, CancellationToken ct, bool vision, bool browser, bool document)
    {
        var page = document ? root : null;
        // A page may expose sticky header replicas translated out of
        // the viewport but still inside the browser window (under its tabs).
        var viewport = bounds;
        if (page != null && page.Current.BoundingRectangle is { IsEmpty: false } visible)
        {
            var doc = ToBox(visible);
            viewport = new Box(Math.Max(bounds.Left, doc.Left), Math.Max(bounds.Top, doc.Top),
                Math.Min(bounds.Right, doc.Right), Math.Min(bounds.Bottom, doc.Bottom));
        }
        var request = new CacheRequest();
        foreach (var property in new[]{UI.NameProperty,UI.ControlTypeProperty,UI.BoundingRectangleProperty,
            UI.IsEnabledProperty,UI.IsOffscreenProperty,UI.IsPasswordProperty,UI.AutomationIdProperty,UI.ClassNameProperty,
            UI.HasKeyboardFocusProperty,UI.IsInvokePatternAvailableProperty,ValuePattern.IsReadOnlyProperty,UI.HelpTextProperty,
            TogglePattern.ToggleStateProperty,SelectionItemPattern.IsSelectedProperty,ExpandCollapsePattern.ExpandCollapseStateProperty,
            UI.IsTogglePatternAvailableProperty,UI.AcceleratorKeyProperty,
            RangeValuePattern.MinimumProperty,RangeValuePattern.MaximumProperty,RangeValuePattern.ValueProperty,
            ScrollPattern.VerticalScrollPercentProperty,ScrollPattern.HorizontalScrollPercentProperty})
            request.Add(property);
        // Only hyperlink values are consumed, and only as sanitized hints.
        // Browser.Check still reads the live destination before dispatch.
        if (page != null) request.Add(ValuePattern.ValueProperty);
        List<ScrollArea> scroll = [];
        List<ControlRef> list = [];
        // Include toolbar geometry in the same cached walk. Querying each
        // icon's parent separately can take longer than the UIA scan budget.
        List<(Box Rect, string Label)> groups = [];
        bool desktop = !browser && page == null;
        bool loading = false;
        using (request.Activate())
        {
            var roles = desktop ? Roles.Append(ControlType.ToolBar).Append(ControlType.Group) : Roles;
            System.Windows.Automation.Condition filter = new OrCondition(roles
                .Select(role => (System.Windows.Automation.Condition)new PropertyCondition(UI.ControlTypeProperty, role))
                .Append(new PropertyCondition(UI.IsScrollPatternAvailableProperty, true)).ToArray());
            if (page != null)
                filter = new AndCondition(new PropertyCondition(UI.IsOffscreenProperty, false), filter);
            // Exclude protected fields before requesting any cached value.
            filter = new AndCondition(filter, new NotCondition(new PropertyCondition(UI.IsPasswordProperty, true)));
            foreach (UI e in root.FindAll(TreeScope.Descendants, filter))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var c = e.Cached;
                    if (c.IsOffscreen || c.BoundingRectangle.IsEmpty) continue;
                    if (c.IsPassword) continue;
                    if (c.ControlType == ControlType.ProgressBar)
                    {
                        // Playback timelines and volume meters are not loading indicators.
                        if (System.Text.RegularExpressions.Regex.IsMatch($"{c.Name} {c.AutomationId} {c.ClassName}",
                            @"(?i)加载中|正在加载|正在启动|载入中|正在载入|載入中|(?<!down|up)loading|please wait|progressring|busyindicator"))
                            loading = true;
                        continue;
                    }
                    if (!c.IsEnabled) continue;
                    var b = ToBox(c.BoundingRectangle);
                    b = new Box(Math.Max(viewport.Left, b.Left), Math.Max(viewport.Top, b.Top),
                        Math.Min(viewport.Right, b.Right), Math.Min(viewport.Bottom, b.Bottom));
                    if (scroll.Count < 12 && b.Width > 8 && b.Height > 8)
                    {
                        double? Percent(AutomationProperty p) => e.GetCachedPropertyValue(p, true) is double d && d is >= 0 and <= 100
                            ? Math.Round(d, 2) : null;
                        var v = Percent(ScrollPattern.VerticalScrollPercentProperty);
                        var h = Percent(ScrollPattern.HorizontalScrollPercentProperty);
                        if (v.HasValue || h.HasValue)
                        {
                            var region = new ScrollArea((b.Center.X - bounds.Left) * 1000 / bounds.Width,
                                (b.Center.Y - bounds.Top) * 1000 / bounds.Height, b.Width * 1000 / bounds.Width,
                                b.Height * 1000 / bounds.Height, v, h);
                            if (!scroll.Contains(region)) scroll.Add(region);
                        }
                    }
                    if (c.ControlType == ControlType.ToolBar || c.ControlType == ControlType.Group)
                    {
                        // Layout hints only. Do not use the group's bounds as
                        // a clickable item or as verified action ownership.
                        if (groups.Count < 128 && b.Width > 0 && b.Height > 0 &&
                            (b.Height <= viewport.Height / 3 || b.Width <= viewport.Width / 3))
                        {
                            string? label = Short(c.Name);
                            if (label.Length == 0) label = FunctionHint(c.AutomationId, "");
                            if (label is {Length: >0 and <=32} && label.IndexOfAny(['@', '\\', '/']) < 0)
                                groups.Add((b, label));
                        }
                        continue;
                    }
                    if (!Roles.Contains(c.ControlType)) continue; // Scroll containers are hints, never new click targets.
                    // Custom editors can expose just a caret-sized keyboard proxy.
                    // Never treat a tiny node as a clickable target.
                    if (b.Width < 4 || b.Height < 4)
                    {
                        if (page == null || c.ControlType != ControlType.Edit || !c.HasKeyboardFocus ||
                            b.Width <= 0 || b.Height <= 0 || e.GetCachedPropertyValue(ValuePattern.IsReadOnlyProperty) is not false)
                            continue;
                    }
                    var role = c.ControlType.ProgrammaticName.Split('.').Last();
                    var name = Short(c.Name);
                    if (page != null && role == "Edit" && name.Length == 0) name = Short(c.HelpText);
                    if (role == "Custom" && e.GetCachedPropertyValue(UI.IsInvokePatternAvailableProperty) is not true) continue;
                    var readOnly = e.GetCachedPropertyValue(ValuePattern.IsReadOnlyProperty, true);
                    bool editable = readOnly is not true && (role is "Edit" or "ComboBox" || role == "Document" && (!browser || readOnly is false));
                    if (role == "Document") name = editable ? "文档编辑区" : "网页";
                    if (role == "Edit" && (name.Length > 36 || name.Contains('@'))) name = "输入框";
                    if (name.Length == 0) name = Short(c.AutomationId);
                    var searchField = editable && (role is "Edit" or "ComboBox") &&
                        IsSearch($"{c.ClassName} {c.AutomationId} {c.HelpText} {name}");
                    var actionable = (role is "ListItem" or "DataItem" or "Hyperlink" or "Button" or "Custom") &&
                        e.GetCachedPropertyValue(UI.IsInvokePatternAvailableProperty) is true;
                    if (searchField && !name.Contains("搜索"))
                        name = name.Length == 0 ? "搜索框" : Short("搜索框 " + name);
                    // The caption icon exposes the OS window menu, not application commands.
                    if (role == "MenuItem" && name is "系统" or "系統" or "System" &&
                        TreeWalker.ControlViewWalker.GetParent(e)?.Current.AutomationId is "MenuBar" or "SystemMenuBar") continue;
                    if (c.AutomationId is "Close" or "Minimize" or "Maximize" or "Restore" or "SystemMenuBar") continue;
                    string? link = null;
                    if (page != null && role == "Hyperlink")
                        link = e.GetCachedPropertyValue(ValuePattern.ValueProperty, true) is string raw
                            ? Browser.Locator(raw) : Browser.Locator(e);
                    SliderRange? range = null;
                    if (role == "Slider" && e.GetCachedPropertyValue(RangeValuePattern.MinimumProperty, true) is double min &&
                        e.GetCachedPropertyValue(RangeValuePattern.MaximumProperty, true) is double max &&
                        e.GetCachedPropertyValue(RangeValuePattern.ValueProperty, true) is double value &&
                        double.IsFinite(min) && double.IsFinite(max) && min <= value && value <= max)
                        range = new(min, max, value);
                    var hint = page == null && !browser && !editable ? FunctionHint(c.AutomationId, name) : null;
                    var state = editable ? null : StateOf(e, true);
                    string? group = null;
                    if (groups.Count > 0 && role is "Button" or "RadioButton" or "ListItem" or "SplitButton" or "Custom")
                    {
                        // FindAll visits the containing group before its items.
                        // Prefer the nearest matching group over the outer bar.
                        for (int i = groups.Count - 1; i >= 0; i--)
                        {
                            var (rect, label) = groups[i];
                            if (b.Left < rect.Left || b.Top < rect.Top || b.Right > rect.Right || b.Bottom > rect.Bottom) continue;
                            group = label;
                            break;
                        }
                    }
                    list.Add(new(0, role, name, b, e, c.HasKeyboardFocus, editable, link)
                    {
                        Function = hint, SearchField = searchField, PageField = page != null && searchField,
                        State = state, ToolGroup = group,
                        Shortcut = c.AcceleratorKey is { Length: > 0 and <= 40 } key ? key : null, Range = range,
                        ProviderId = c.AutomationId,
                        HostedLabel = page == null && !browser && !string.IsNullOrWhiteSpace(c.Name) &&
                            (actionable || searchField && role == "Edit" || role == "RadioButton" ||
                             role == "Button" && e.GetCachedPropertyValue(UI.IsTogglePatternAvailableProperty) is true) ? c.Name : null,
                        EmbeddedAction = page == null && !browser && (role is "Button" or "CheckBox") &&
                            !string.IsNullOrWhiteSpace(c.AutomationId) && (e.GetCachedPropertyValue(UI.IsInvokePatternAvailableProperty) is true ||
                                e.GetCachedPropertyValue(UI.IsTogglePatternAvailableProperty) is true)
                    });
                }
                catch (ElementNotAvailableException) { }
            }
        }
        return (list, scroll, loading);
    }

    internal static List<ControlRef> Catalog(List<ControlRef> list)
    {
        const int limit = 512;
        var ordered = list.OrderByDescending(i => i.Focused).ThenByDescending(i => i.Editable)
            .ThenBy(i => i.Role == "TabItem");
        if (list.Count > limit)
        {
            // Keep rare roles reachable even after a long list of similar rows.
            var counts = list.CountBy(c => c.Role).ToDictionary();
            ordered = list.OrderByDescending(i => i.Focused).ThenByDescending(i => i.Editable)
                .ThenBy(i => counts[i.Role]);
        }
        return ordered.Take(limit).Select((c, i) => c with { Id = i + 1 }).ToList();
    }
    // Local verification only. Never include existing field contents in the planner request.
    internal static bool SelectionIncomplete(ControlRef item, string before)
    {
        var e = item.Element;
        if (e.Current.IsPassword) throw new InvalidOperationException("密码框不可操作。");
        if (!e.TryGetCurrentPattern(TextPattern.Pattern, out var p)) return false;
        var pattern = (TextPattern)p;
        if (pattern.SupportedTextSelection == SupportedTextSelection.None ||
            pattern.DocumentRange.GetText(4097).TrimEnd('\r', '\n') != before) return false;
        var selected = pattern.GetSelection();
        return selected.Length == 1 && selected[0].GetText(4097).TrimEnd('\r', '\n') != before;
    }

    public static string? ReadText(ControlRef item)
    {
        var e = item.Element;
        if (!item.Editable || e.Current.IsPassword) return null;
        string? text = null;
        if (item.SearchField && e.TryGetCurrentPattern(ValuePattern.Pattern, out var p))
            text = ((ValuePattern)p).Current.Value;
        else if (e.TryGetCurrentPattern(TextPattern.Pattern, out p))
            text = ((TextPattern)p).DocumentRange.GetText(4097);
        else if (e.TryGetCurrentPattern(ValuePattern.Pattern, out p))
            text = ((ValuePattern)p).Current.Value;
        return text?.Length <= 4096 ? text.Replace("\r\n", "\n").TrimEnd('\r').Replace('\r', '\n') : null;
    }
    // Dynamic content can replace an accessibility node halfway through
    // walking its ancestors. Re-hit-test only a read, never replay input.
    internal static T FreshHit<T>(Target target, Pt point, CancellationToken ct, Func<T> inspect)
    {
        for (int attempt=0; ; attempt++)
        {
            target.Guard(ct);
            if (!Hit(target.Handle,point)) throw new ObscuredTargetException();
            try { return inspect(); }
            // Cached UIA properties can surface UIA_E_ELEMENTNOTAVAILABLE
            // as raw COM errors when the accessibility tree is replaced.
            catch (Exception e) when (e is ElementNotAvailableException or
                System.Runtime.InteropServices.COMException {HResult:unchecked((int)0x80040201)})
            {
                if (attempt>=2) throw new MovedPointException();
                if (ct.WaitHandle.WaitOne(16)) ct.ThrowIfCancellationRequested();
            }
        }
    }

    public static string CheckPixel(Target target, Pt p, CancellationToken ct) =>
        FreshHit(target,p,ct,() => PixelLabel(target,p,ct));

    // One raw walk binds both the canvas and the owning HWND. A text or
    // image child under an interactive control is not empty canvas space.
    internal static (string Label, string? Document) CheckCanvasPixel(Target target, Pt p,
        CancellationToken ct, bool web, string? expectedDoc) => FreshHit(target, p, ct, () =>
    {
        var window = UI.FromHandle(target.Handle);
        var bounds = Bounds(target.Handle);
        var cache = new CacheRequest { TreeFilter = Automation.RawViewCondition };
        cache.Add(UI.ControlTypeProperty);
        cache.Add(UI.IsPasswordProperty);
        cache.Add(UI.BoundingRectangleProperty);
        cache.Add(UI.IsInvokePatternAvailableProperty);
        UI? node;
        using (cache.Activate()) node = UI.FromPoint(new Point(p.X, p.Y));
        string label = "";
        string? document = null;
        var walker = TreeWalker.RawViewWalker;
        for (int depth = 0; node != null && depth < 40; depth++, node = walker.GetParent(node, cache))
        {
            ct.ThrowIfCancellationRequested();
            var c = node.Cached;
            var role = c.ControlType;
            if (c.IsPassword || role == ControlType.Edit || role == ControlType.ComboBox ||
                role == ControlType.MenuItem || role == ControlType.Menu || role == ControlType.MenuBar ||
                role == ControlType.Hyperlink || role == ControlType.SplitButton || role == ControlType.CheckBox ||
                role == ControlType.RadioButton || role == ControlType.TabItem || role == ControlType.Slider ||
                role == ControlType.ListItem || role == ControlType.TreeItem || role == ControlType.DataItem ||
                role == ControlType.ScrollBar || role == ControlType.Spinner || role == ControlType.ToolBar)
                throw new MovedPointException();
            if (role == ControlType.Document)
            {
                if (node.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty, true) is false)
                    throw new MovedPointException();
                if (web && document == null)
                {
                    document = string.Join(".", node.GetRuntimeId());
                    if (document.Length == 0 || expectedDoc != null && document != expectedDoc)
                        throw new InvalidOperationException(UiLang.Pick("当前网页已切换，未继续点击。",
                            "The active document changed. No further clicks."));
                }
            }
            else if (role == ControlType.Button || node.GetCachedPropertyValue(UI.IsInvokePatternAvailableProperty) is true)
            {
                // Providers may expose an entire play surface as one button.
                // A small named action within it is never the play surface.
                var name = node.Current.Name.Trim();
                var rect = c.BoundingRectangle;
                if (Agent.IsSensitive(name) || (role == ControlType.Button || name.Length > 0) &&
                    (rect.IsEmpty || !ToBox(rect).Contains(p) || rect.Width < bounds.Width * .35 ||
                     rect.Height < bounds.Height * .25))
                    throw new MovedPointException();
                // Keep the leaf label identical to CheckPixel's pre-press check.
                if (depth == 0 && role == ControlType.Button) label = name;
            }
            if (!Automation.Compare(node, window)) continue;
            target.Guard(ct);
            if (!Hit(target.Handle, p)) throw new MovedPointException();
            // During a repaint Chromium can expose just the host before
            // reattaching the document. Let FreshHit repeat the read only.
            // A different document or a rejected control still fails above.
            if (web && document == null) throw new ElementNotAvailableException();
            return (label, document);
        }
        throw new ElementNotAvailableException();
    });

    static string PixelLabel(Target target, Pt p, CancellationToken ct)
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
        if (item.Legacy != null) return item.Legacy.Rect;
        var current = item.Element.Current;
        if (current.IsPassword) throw new InvalidOperationException("密码框不可操作。");
        if (!current.IsEnabled || current.IsOffscreen || current.BoundingRectangle.IsEmpty)
            throw new TargetUnavailableException("目标控件不再可用，已停止。");
        return ToBox(current.BoundingRectangle);
    }
    // WinUI islands can return their Win32 host for every point, including
    // text and artwork inside a button. Only accept the exact live
    // provider nested under that host. Never fall back to a pixel or Select.
    static bool HostedTarget(Target t, ControlRef item, UI host, Pt p)
    {
        if (item.HostedLabel == null || host.Current.ProcessId != t.Pid ||
            host.Current.NativeWindowHandle == 0 || !item.Rect.Contains(p)) return false;
        var element = item.Element;
        var current = element.Current;
        if (current.ProcessId != t.Pid || current.Name != item.HostedLabel ||
            current.AutomationId != item.ProviderId || current.ControlType.ProgrammaticName != "ControlType." + item.Role ||
            current.IsPassword || current.IsOffscreen || !current.IsEnabled ||
            current.BoundingRectangle.IsEmpty || !ToBox(current.BoundingRectangle).Contains(p)) return false;
        if (item.Editable)
        {
            if (!item.SearchField || !current.IsKeyboardFocusable ||
                element.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty, true) is not false) return false;
        }
        else if (element.GetCurrentPropertyValue(UI.IsInvokePatternAvailableProperty) is not true &&
            !(item.Role=="Button" && item.State is "On" or "Off" &&
              element.GetCurrentPropertyValue(UI.IsTogglePatternAvailableProperty) is true) &&
            !(item.Role=="RadioButton" && item.State is "Selected" or "Unselected" &&
              element.GetCurrentPropertyValue(UI.IsSelectionItemPatternAvailableProperty) is true)) return false;
        var walker = TreeWalker.RawViewWalker;
        var parent = walker.GetParent(element);
        bool island = false;
        for (int i = 0; i < 32 && parent != null; i++, parent = walker.GetParent(parent))
        {
            var c = parent.Current;
            if (c.ProcessId != t.Pid || c.IsOffscreen || !c.IsEnabled || c.IsPassword) return false;
            if (c.NativeWindowHandle != 0 && c.FrameworkId == "XAML" && c.ControlType == ControlType.Pane &&
                GetAncestor(c.NativeWindowHandle, 2) == t.Handle) island = true;
            if (Automation.Compare(parent, host)) return island;
        }
        return false;
    }
    static bool IsSearchWrapper(ControlRef item, UI group, Pt p)
    {
        var field = item.Element;
        var c = field.Current;
        if (!item.Rect.Contains(p) || c.ControlType != ControlType.Edit || c.IsPassword || c.IsOffscreen ||
            !c.IsEnabled || !c.IsKeyboardFocusable || c.AutomationId != item.ProviderId ||
            field.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty, true) is not false ||
            !IsSearch($"{c.ClassName} {c.AutomationId} {c.HelpText} {c.Name}")) return false;
        for (int depth = 0; depth < 4; depth++)
        {
            field = TreeWalker.RawViewWalker.GetParent(field);
            if (field == null || field.Current.ControlType == ControlType.Document) return false;
            if (Automation.Compare(field, group)) return true;
        }
        return false;
    }

    static bool Matches(Target t, ControlRef item, Pt p, out bool covered, out bool invokeOnly)
    {
        invokeOnly = false;
        if (item.Menu is { } menu)
        {
            covered = !menu.Hit(t, p);
            return !covered && CheckMenuItem(t, menu, item, p);
        }
        covered = !Hit(t.Handle, p);
        if (covered) return false;
        if (item.Legacy != null) return LegacyCheck.Matches(item.Legacy, p);
        var under = UI.FromPoint(new Point(p.X, p.Y));
        if (under == null || under.Current.IsPassword) return false;
        if (Related(under, item.Element)) return true;
        // Some web providers hit the search wrapper instead of its input.
        // Only accept a short, direct ancestor path to this exact live field.
        // ActAt calls SetFocus on the field, never clicks the wrapper. Typing
        // still requires a fresh origin check and verified keyboard focus.
        if (item.PageField && item.Editable && under.Current.ControlType == ControlType.Group &&
            IsSearchWrapper(item, under, p))
        {
            invokeOnly = true;
            return true;
        }
        if (under.Current.ControlType == ControlType.Pane && HostedTarget(t, item, under, p))
        {
            invokeOnly = true;
            return true;
        }
        // An embedded UIA fragment can report only its host pane at every pixel.
        // Accept only a proven ancestor through a nested window, never a sibling
        // overlay. ActAt uses the exact provider's Invoke, never a pixel click.
        if (item.EmbeddedAction && under.Current.ControlType == ControlType.Pane)
        {
            bool nested = false;
            var walker = TreeWalker.RawViewWalker;
            var parent = walker.GetParent(item.Element);
            for (var depth = 0; parent != null && depth < 24; depth++, parent = walker.GetParent(parent))
            {
                if (Automation.Compare(parent, under))
                    return nested && item.Element.Current.AutomationId == item.ProviderId &&
                        (Short(item.Element.Current.Name) is { Length: > 0 } label ? label : Short(item.ProviderId)) == item.Name;
                nested |= parent.Current.ControlType == ControlType.Window;
            }
        }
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
            var frame = Bounds(item.Menu?.Handle ?? t.Handle);
            var clip = new Box(Math.Max(rect.Left, frame.Left), Math.Max(rect.Top, frame.Top),
                Math.Min(rect.Right, frame.Right), Math.Min(rect.Bottom, frame.Bottom));
            if (clip.Width >= 4 && clip.Height >= 4)
            {
                var blocked = true;
                foreach (var p in Candidates(clip).Distinct())
                {
                    t.Guard(ct);
                    if (Matches(t, item, p, out var covered, out _)) return p;
                    // Some renderers start an asynchronous hit-test and
                    // initially return the containing surface. Re-read at
                    // exactly this point before looking for another one.
                    if (!covered && item.Legacy != null && p == clip.Center)
                    {
                        if (ct.WaitHandle.WaitOne(70)) ct.ThrowIfCancellationRequested();
                        t.Guard(ct);
                        if (Matches(t, item, p, out covered, out _)) return p;
                    }
                    blocked &= covered;
                }
                if (blocked && item.Menu == null && CurrentBox(item) == rect && Bounds(t.Handle) == frame)
                    throw new ObscuredTargetException();
            }
            if (item.Menu != null) throw new TargetUnavailableException("菜单或命令位置已变化，未执行。");
            throw new TargetUnavailableException($"无法确认{(item.Editable ? "输入框" : "控件")}的可见位置，请检查弹窗或遮挡。");
        }
        catch (ElementNotAvailableException)
        {
            throw new TargetUnavailableException("页面中原来的控件已消失。");
        }
    }
    static bool CheckPoint(Target t, ControlRef item, Pt point, CancellationToken ct)
    {
        t.Guard(ct);
        if (!CurrentBox(item).Contains(point) || !Matches(t, item, point, out _, out var invokeOnly))
            throw new MovedPointException();
        return invokeOnly;
    }
    internal static bool CanSetRange(ControlRef item,double value) =>
        item is {Role:"Slider",Range:{} range,Menu:null,Legacy:null,Editable:false} &&
        !Agent.IsSensitive(item.Name) && double.IsFinite(value) &&
        range.Min<range.Max && value>=range.Min && value<=range.Max;

    internal static void SetRange(Target t,ControlRef item,Pt point,double value,Action commit,CancellationToken ct)
    {
        CheckPointerTarget(t,item,point,ct);
        var e=item.Element;
        if(!CanSetRange(item,value) || e.Current.ControlType!=ControlType.Slider || e.Current.IsPassword ||
            !e.Current.IsEnabled || Short(e.Current.Name)!=item.Name ||
            !e.TryGetCurrentPattern(RangeValuePattern.Pattern,out var pattern) || pattern is not RangeValuePattern slider)
            throw new TargetUnavailableException("滑块不可调节，请重新观察。");
        var live=slider.Current;
        if(live.IsReadOnly || item.Range!=new SliderRange(live.Minimum,live.Maximum,live.Value) || live.Value==value)
            throw new TargetUnavailableException("滑块状态已改变，未调节。");
        t.Guard(ct);
        HoverInput.CheckTakeover();
        commit();
        // Re-read via the next snapshot, including any rounding or async update by the provider.
        try { slider.SetValue(value); }
        catch(Exception ex) when(ex is InvalidOperationException or ElementNotAvailableException or
            ArgumentException or System.Runtime.InteropServices.COMException)
        {
            throw new InvalidOperationException(UiLang.Pick("已请求调节滑块，请核实当前值。",
                "Slider adjustment requested. Check the current value."),ex);
        }
    }

    internal static void CheckPointerTarget(Target t, ControlRef item, Pt point, CancellationToken ct)
    {
        CheckPoint(t, item, point, ct);
        if (item.HostedLabel != null && item.Element.Current.Name != item.HostedLabel ||
            item.Owner != null && OwnerOf(item.Element, ct) != item.Owner)
            throw new TargetUnavailableException("目标项目已变化，未操作。");
        t.Guard(ct);
    }
    internal static void CheckActivation(Target t, ControlRef item, Pt point, CancellationToken ct)
    {
        if (!item.CanActivate || !item.Rect.Contains(point) || item.Element.Current.IsPassword ||
            Short(item.Element.Current.Name) != item.Name || !CurrentBox(item).Contains(item.Rect.Center))
            throw new TargetUnavailableException("项目已变化，未执行双击。");
        CheckPoint(t, item, point, ct);
        var under = UI.FromPoint(new Point(point.X, point.Y));
        var role = under?.Current.ControlType;
        if (under == null || under.Current.IsPassword || role == ControlType.Button || role == ControlType.CheckBox ||
            role == ControlType.Edit || role == ControlType.Hyperlink || role == ControlType.RadioButton)
            throw new TargetUnavailableException("项目内的独立控件不能作为双击落点。");
        t.Guard(ct);
    }
    public static void ActAt(Target t, ControlRef item, Pt point, Action commit, CancellationToken ct)
    {
        var invokeOnly = CheckPoint(t, item, point, ct);
        if (item.Legacy != null)
        {
            WindowImage.Click(t, Bounds(t.Handle), point, ct, commit: commit, legacy: item.Legacy);
            return;
        }
        var e = item.Element;
        if (item.Owner != null && (OwnerOf(e, ct) != item.Owner || Short(e.Current.Name) != item.Name))
            throw new TargetUnavailableException("命令所属项目已变化，未点按。");
        if (item.State != null && StateOf(e, false) != item.State)
            throw new TargetUnavailableException("控件状态已改变，需要重新观察。");
        if (item.Editable)
        {
            t.Guard(ct);
            commit(); e.SetFocus();
            return;
        }
        object? pattern;
        if (e.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
        {
            if (invokeOnly && (e.Current.Name != item.HostedLabel || !Hit(t.Handle, point)))
                throw new TargetUnavailableException("列表项已变化，未打开。");
            t.Guard(ct);
            commit(); ((InvokePattern)pattern).Invoke(); return;
        }
        if (e.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
        {
            if (invokeOnly && (item.Role!="Button" || item.State is not ("On" or "Off") ||
                e.Current.Name!=item.HostedLabel || !Hit(t.Handle,point) || StateOf(e,false)!=item.State))
                throw new TargetUnavailableException("工具状态已变化，未切换。");
            t.Guard(ct);
            commit(); ((TogglePattern)pattern).Toggle(); return;
        }
        if (invokeOnly && item.Role=="RadioButton" && item.State is "Selected" or "Unselected" &&
            e.Current.Name==item.HostedLabel && Hit(t.Handle,point) && StateOf(e,false)==item.State &&
            e.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern))
        {
            t.Guard(ct);
            commit(); ((SelectionItemPattern)pattern).Select(); return;
        }
        if (invokeOnly) throw new TargetUnavailableException("该项目的打开接口已失效，未点按。");
        if (item.EmbeddedAction) throw new TargetUnavailableException("按钮的操作接口已改变，未点击。");
        if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
        {
            commit(); ((SelectionItemPattern)pattern).Select(); return;
        }
        if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pattern))
        {
            var expander = (ExpandCollapsePattern)pattern;
            var current = expander.Current.ExpandCollapseState;
            if (current is not (ExpandCollapseState.Collapsed or ExpandCollapseState.Expanded) ||
                item.State != current.ToString())
                throw new TargetUnavailableException("展开状态已变化，请重新观察。");
            t.Guard(ct);
            commit();
            try
            {
                if (current == ExpandCollapseState.Expanded) expander.Collapse();
                else expander.Expand();
            }
            catch (InvalidOperationException ex)
            {
                // Some providers signal an error even if the requested state
                // has already been reached. Only observe, never toggle again.
                var expected = current == ExpandCollapseState.Expanded ? "Collapsed" : "Expanded";
                if (StateOf(e, false) != expected)
                    throw new InvalidOperationException(UiLang.Pick("菜单状态未能核实，未重复点击。", "Menu state unverified. No repeat click."), ex);
            }
            return;
        }
        throw new TargetUnavailableException("这个控件不支持独立点按。已保留主鼠标位置。");
    }
    internal static void CheckItemFocus(Target t, ControlRef item, CancellationToken ct)
    {
        var actual = CheckKeyboard(t, null, ct);
        if (!item.CanActivate || !item.Focused || !Automation.Compare(actual, item.Element) ||
            Short(actual.Current.Name) != item.Name || !CurrentBox(item).Contains(item.Rect.Center) ||
            !Hit(t.Handle, item.Rect.Center))
            throw new TargetUnavailableException("焦点不在选中的项目上，未按回车。");
    }
    internal static void CheckMenuFocus(Target t, ControlRef item, CancellationToken ct)
    {
        var actual = CheckKeyboard(t, null, ct);
        if (item.Editable || !item.Focused || !Automation.Compare(actual, item.Element) ||
            !CurrentBox(item).Contains(item.Rect.Center) || !Hit(t.Handle, item.Rect.Center))
            throw new TargetUnavailableException("当前项目焦点已改变，未打开菜单。");
    }
    public static UI CheckKeyboard(Target t, ControlRef? item, CancellationToken ct, UI? verified = null)
    {
        t.Guard(ct);
        var e = UI.FocusedElement;
        if (e == null && verified == null && item != null) throw new FocusPendingException();
        if (e == null || e.Current.IsPassword)
            throw new InvalidOperationException("无法确认键盘焦点或目标为密码框，已停止。");
        // The first character checks the entire ancestry. On subsequent characters the
        // focused runtime ID must stay identical, even for nested browser inputs.
        if (verified != null)
        {
            if (!Automation.Compare(e, verified)) throw new InvalidOperationException("输入焦点已改变，已停止。");
        }
        else if (!Related(e, UI.FromHandle(t.Handle)) || item != null && (!item.Editable || !Related(e, item.Element)))
            throw new FocusPendingException();
        t.Guard(ct);
        return e;
    }
}
