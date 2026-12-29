using System.Text.RegularExpressions;
using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

// An ordinal selects one member of the original collection. Never resolve
// that ordinal again after a mutation, even if the original slot is reused.
internal sealed record TabCloseRequest(string? Process, int? Ordinal, string? Title = null, BoundSelection? Selection = null,
    int? MatchCount = null, int Rank = 0)
{
    const string App = @"(?<app>(?:google)?chrome|谷歌浏览器|(?:microsoft)?edge|微软edge|firefox|火狐浏览器|brave|浏览器)(?:浏览器)?(?:里面|中|里)?的?";
    const string Verb = @"(?:关闭|关掉|关上|关了|关|close)";
    const string Position = @"(?<pos>" + ItemRank.Phrase + @"|当前|这个|current|active)";
    const string Tab = @"(?:个|张)?(?:的)?(?:标签页?|选项卡|分頁|tab)";
    static readonly Regex Command = new(
        @"^(?:请|帮我|麻烦|给我|只|please)*(?:(?:在|把|将)?" + App + ")?(?:把|将)?(?:" +
        Verb + "(?:一下)?(?:the)?(?:" + App + ")?" + Position + Tab + "(?:(?:in|of)" + App + ")?|" +
        "(?:" + App + ")?" + Position + Tab + Verb + @")(?:吧|一下)?[。.!！]?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static TabCloseRequest? Parse(string goal)
    {
        if (goal.Length > 180) return null;
        var match = Command.Match(Regex.Replace(goal, @"\s+", "").ToLowerInvariant());
        if (!match.Success || match.Groups["app"].Captures.Count > 1) return null;
        var process = BrowserProcess(match.Groups["app"].Value);
        if (process == "") return null;
        var pos = match.Groups["pos"].Value;
        if (pos is "当前" or "这个" or "active" or "current") return new(process, 0);
        return ItemRank.Parse(pos) is int ordinal ? new(process, ordinal) : null;
    }

    internal static bool BrowserWindow(Target target) =>
        target.Process.ToLowerInvariant() is "chrome" or "msedge" or "firefox" or "brave";

    internal static string? BrowserProcess(string? app) => app?.ToLowerInvariant().Replace(" ", "").Trim() switch
    {
        "chrome" or "googlechrome" or "谷歌浏览器" => "chrome",
        "edge" or "msedge" or "microsoftedge" or "微软edge" => "msedge",
        "firefox" or "火狐浏览器" => "firefox",
        "brave" => "brave",
        "current" or "browser" or "浏览器" or "" => null,
        _ => ""
    };
    internal static bool IsBrowserName(string? app) => BrowserProcess(app) != "";

    internal static bool HasCloseVerb(string goal) => Regex.IsMatch(goal, @"关|關|\bclose\b", RegexOptions.IgnoreCase);

    internal static TabCloseRequest FromDecision(string goal, Decision decision)
    {
        var process = BrowserProcess(decision.App);
        if (process == "" || !HasCloseVerb(goal) ||
            Regex.IsMatch(goal, @"不要|别关|不关|禁止|取消关闭|怎么|如何|为什么|[?？]|\b(?:don't|not|how|why)\b", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("没有明确的浏览器关闭指令，未操作。");
        if (decision.Mode == "tabClose" && PendingSelection.AllRequested(goal) &&
            !Regex.IsMatch(goal, "第|其他|除了|保留|剩下|前面|后面|左边|右边") &&
            PendingSelection.Quantity(goal) is int number && number > 1)
        {
            var label = Regex.Match(goal, @"(?:\d+|[一二两三四五六七八九十]+)\s*(?:个|张)\s*(?<name>[\p{L}\d ._-]{1,64}?)\s*的?(?:标签页?|选项卡)");
            if (label.Success && label.Groups["name"].Value.Trim() is { Length: > 0 } name &&
                (string.IsNullOrWhiteSpace(decision.Title) || decision.Title.Contains(name, StringComparison.OrdinalIgnoreCase)))
                return new(process, null, name, MatchCount: number);
        }
        return ForItem(goal, process, decision.Mode == "tabClose" ? decision.Title : null, decision.MatchCount);
    }
    internal static TabCloseRequest ForItem(string goal, string? process, string? label, int? count = null)
    {
        if (label is not { Length: > 0 } title ||
            !goal.Contains(title, StringComparison.OrdinalIgnoreCase))
            return new(process, null);
        // Look outside the title; a number inside a name is not an instruction.
        var qualifier = goal.Replace(title, " ", StringComparison.OrdinalIgnoreCase);
        if (ItemRank.Read(qualifier) is int rank)
            return new(process, null, title, Rank: rank);
        if (Regex.IsMatch(qualifier, @"左|右|第|当前|旁边|之前|之后|其他|除了|倒数|最后|\b(left|right|before|after|other|except|last|first|current)\b", RegexOptions.IgnoreCase))
            return new(process, null);
        if (count is >= 0 && PendingSelection.AllRequested(qualifier))
            return new(process, null, title, MatchCount: count);
        return new(process, null, title);
    }

    internal static bool MentionsTabClosure(string goal) =>
        Regex.IsMatch(goal, @"关闭|关掉|关上|关了|关一下|关.{0,18}(?:标签|选项卡)|\bclose\b", RegexOptions.IgnoreCase) &&
        Regex.IsMatch(goal, @"标签|选项卡|分頁|\btabs?\b", RegexOptions.IgnoreCase);

    internal Target Resolve((nint Handle, int Pid) foreground)
    {
        var windows = Native.Windows().Where(Accepts).ToList();
        var active = windows.FirstOrDefault(w => w.Handle == foreground.Handle && w.Pid == foreground.Pid);
        if (active != null) return active;
        if (Process == null) throw new InvalidOperationException("请先切到目标浏览器，或在指令中指定浏览器，未关闭。");
        if (windows.Count == 1) return windows[0];
        throw new InvalidOperationException(windows.Count == 0 ? "没有找到已打开的目标浏览器，未关闭。" :
            "有多个浏览器窗口，无法确定目标。请先切到目标窗口再唤出助手。");
    }

    internal bool Accepts(Target target) => BrowserWindow(target) &&
        (Process == null || target.Process.Equals(Process, StringComparison.OrdinalIgnoreCase));

    internal int Index(int count, int selected)
    {
        var ordinal = Ordinal ?? throw new InvalidOperationException("没有指定序号。");
        int index = ordinal < 0 ? count + ordinal : ordinal == 0 ? selected : ordinal - 1;
        if (index < 0 || index >= count) throw new InvalidOperationException("没有找到指定位置的标签页，未关闭。");
        return index;
    }
}

internal sealed class CloseBudget
{
    int used;
    internal bool Used => Volatile.Read(ref used) != 0;
    internal static bool IsClose(string? text) => text != null && Regex.IsMatch(text.Trim(),
        @"^(?:关闭|關閉|关掉|close\b|dismiss\b)|(?:关闭|關閉)(?:按钮|图标|标签页?)$|^TabCloseButton$", RegexOptions.IgnoreCase);
    internal void Claim()
    {
        if (Interlocked.Exchange(ref used, 1) != 0)
            throw new InvalidOperationException("本次任务已派发过关闭操作，未再次关闭。");
    }
}

internal sealed partial class Agent
{
    internal CloseBudget Closures { get; init; } = new();
    internal PendingSelection? Pending { get; private set; }
    internal sealed record TabEntry(string Id, UI Element, string Name, bool Selected);
    internal sealed record Strip(string Id, TabEntry[] Tabs)
    {
        internal string[] Order => Tabs.Select(i => i.Id).ToArray();
        internal string[] Names => Tabs.Select(i => i.Name).ToArray();
        internal int Current => Array.FindIndex(Tabs, t => t.Selected);
        internal bool Same(Strip other) => Id == other.Id && Order.SequenceEqual(other.Order);
        internal bool RemovedOnly(Strip after, string target) => Id == after.Id &&
            after.Tabs.Length == Tabs.Length - 1 && Order.Where(id => id != target).SequenceEqual(after.Order);
    }

    static string RuntimeId(UI element) => string.Join(".", element.GetRuntimeId());
    // Accessibility providers append volatile resource statistics to titles.
    internal static string TabName(string value) => Regex.Replace(value,
        @"\s+[-–—]\s+(?:内存用量|Memory usage|記憶體用量)\s+[-–—]\s+[\d.,]+\s*[KMGT]i?B\s*$", "", RegexOptions.IgnoreCase).Trim();
    sealed class UnstableStripException() : InvalidOperationException("无法唯一识别浏览器标签栏，未继续关闭。");
    // Classify only when the ancestry is known. A missing parent must
    // neither validate a native strip nor permit an unbound browser close.
    static bool? IsNativeSurface(UI? node, UI window)
    {
        for (int i = 0; node != null && i < 32; ++i)
        {
            if (Automation.Compare(node, window)) return true;
            if (node.Current.ControlType == ControlType.Document) return false;
            node = TreeWalker.RawViewWalker.GetParent(node);
        }
        return null;
    }
    static bool InBrowserDocument(Target target, ControlRef? item, Pt point, bool key)
    {
        var element = item?.Element ?? (key ? UI.FocusedElement : UI.FromPoint(new System.Windows.Point(point.X, point.Y)));
        return IsNativeSurface(element, UI.FromHandle(target.Handle)) == false;
    }
    internal static Strip ReadStrip(Target target, CancellationToken ct)
    {
        target.Guard(ct);
        var window = UI.FromHandle(target.Handle);
        var groups = window.FindAll(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.Tab));
        List<Strip> strips = [];
        foreach (UI group in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (group.Current.IsOffscreen || IsNativeSurface(group, window) != true) continue;
            var tabs = group.FindAll(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.TabItem))
                .Cast<UI>().Select(e => new TabEntry(RuntimeId(e), e, TabName(e.Current.Name),
                    e.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty) is true)).ToArray();
            if (tabs.Length == 0) continue;
            var candidate = new Strip(RuntimeId(group), tabs);
            // Nested accessibility containers may expose the identical strip.
            // Only collapse them if every runtime ID matches in order.
            if (!strips.Any(s => s.Order.SequenceEqual(candidate.Order))) strips.Add(candidate);
        }
        target.Guard(ct);
        if (strips.Count != 1 || strips[0].Order.Distinct().Count() != strips[0].Tabs.Length)
            throw new UnstableStripException();
        return strips[0];
    }
    static ControlRef? FindCloseButton(TabEntry tab)
    {
        var buttons = tab.Element.FindAll(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.Button))
            .Cast<UI>().Where(e => e.Current.IsEnabled && !e.Current.IsOffscreen &&
                (e.Current.ClassName.EndsWith("TabCloseButton", StringComparison.Ordinal) || Regex.IsMatch(e.Current.Name,
                    @"^(关闭|關閉|close)(此|这个|当前|this)?\s*(标签页?|分頁|tab)?$", RegexOptions.IgnoreCase))).ToArray();
        if (buttons.Length == 0) return null;
        if (buttons.Length != 1)
            throw new InvalidOperationException("无法核实该标签的独立关闭按钮，未关闭。");
        var c = buttons[0].Current;
        var r = c.BoundingRectangle;
        if (r.IsEmpty || r.Width < 1 || r.Height < 1 ||
            buttons[0].GetCurrentPropertyValue(UI.IsInvokePatternAvailableProperty) is not true) return null;
        return new(1, "Button", c.Name, new Box((int)r.Left, (int)r.Top, (int)r.Right, (int)r.Bottom), buttons[0], false, false);
    }

    static ControlRef CloseButton(TabEntry tab) => FindCloseButton(tab) ??
        throw new InvalidOperationException("目标标签没有显示关闭按钮，未关闭。");

    // Some providers only expose actions on the selected item. Selection
    // is reversible and cannot spend the separate one-shot close budget.
    internal static async Task<Strip> SelectTab(Target target, Strip before, int index, CancellationToken ct)
    {
        if (before.Tabs.Count(t => t.Selected) != 1)
            throw new InvalidOperationException("无法核实当前选中的标签，未切换。");
        await PointerWindow.DispatchOnce(target, commit =>
        {
            var now = ReadStrip(target, ct);
            if (!before.Same(now) || now.Current != before.Current || before.Tabs[index].Name != now.Tabs[index].Name ||
                now.Tabs.Count(t => t.Selected) != 1)
                throw new InvalidOperationException("标签栏已变化，未切换。");
            var item = now.Tabs[index].Element;
            if (!item.Current.IsEnabled || !item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
                throw new InvalidOperationException("无法单独选中目标标签页，已停止。");
            commit();
            ((SelectionItemPattern)selection).Select();
        }, TimeSpan.FromSeconds(4), ct);
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(70, ct);
            Strip after;
            try { after = await Read(() => ReadStrip(target, ct), ct); }
            catch (Exception ex) when (ex is ElementNotAvailableException or UnstableStripException) { continue; }
            if (!before.Same(after) || before.Tabs[index].Name != after.Tabs[index].Name)
                throw new InvalidOperationException("切换后标签已变化，已停止。");
            if (after.Current == index && after.Tabs.Count(t => t.Selected) == 1) return after;
            if (after.Current >= 0 && after.Current != before.Current) break;
        }
        throw new InvalidOperationException("未能核实目标标签已选中，已停止。");
    }

    async Task<int> IdentifyTab(Strip before, string goal, TabCloseRequest request, CancellationToken ct, bool closing = true)
    {
        if (closing && before.Tabs.Length == 1) throw new InvalidOperationException("仅剩一个标签页，关闭会退出该窗口，已保留。");
        if (request.Ordinal != null) return request.Index(before.Tabs.Length, before.Current);
        var names = before.Names;
        if (ItemSelection.UniqueName(names, request.Title, request.Rank) is int hit) return hit;
        if (planner is not IItemSelector selector) throw new InvalidOperationException("无法根据描述选定标签页，未关闭。");
        status(UiLang.Pick("正在根据标签标题和相对位置查找…", "Matching tabs by title and position…"));
        var start = Environment.TickCount64;
        ModelCalls++;
        try
        {
            var choice = await selector.SelectItem(goal, closing ? "浏览器标签页" : "切换已有标签页", names, before.Current, ct);
            if (request.Rank != 0 && (choice.By != "name" || choice.Offset != 0))
                throw new InvalidOperationException("没有找到指定名称的标签页，未关闭。");
            return choice.Resolve(goal, names, before.Current);
        }
        finally { ModelMs += Environment.TickCount64 - start; }
    }

    async Task CloseTabs(Target target, string goal, TabCloseRequest request, PointerWindow pointer, CancellationToken ct)
    {
        if (!request.Accepts(target)) throw new InvalidOperationException("目标浏览器不匹配，未关闭。");
        status(UiLang.Pick("正在核对标签页顺序…", "Checking tab order…"));
        var before = await Read(() => ReadStrip(target, ct), ct);
        string[] ids;
        if (request.Selection is { } selection)
        {
            var source = selection.Source;
            if (source.Expired || target.Handle != source.Window.Handle || target.Pid != source.Window.Pid ||
                before.Id != source.Container || !before.Order.SequenceEqual(source.Order) ||
                !before.Names.SequenceEqual(source.Names))
                throw new InvalidOperationException("刚才的窗口或标签已变化，没有关闭任何页面。");
            ids = selection.Ids;
            if (ids.Length == 0 || ids.Length >= before.Tabs.Length || ids.Distinct().Count() != ids.Length ||
                ids.Any(id => !source.Candidates.Any(i => source.Order[i] == id)))
                throw new InvalidOperationException("所选标签不在原候选范围内，未关闭。");
        }
        else if (request.MatchCount is int count)
        {
            var matches = ItemSelection.Matching(before.Names, request.Title);
            if (matches.Length == 0) throw new InvalidOperationException("没有匹配这个名称的标签，未关闭。");
            var named = new PendingSelection(goal, target, before.Id, before.Order, before.Names, matches, Environment.TickCount64);
            ids = named.Bind(goal, new("all", Count: count)).Ids;
        }
        else
        {
            try { ids = [before.Tabs[await IdentifyTab(before, goal, request, ct)].Id]; }
            catch (AmbiguousItems ex)
            {
                Pending = new(goal, target, before.Id, before.Order, before.Names, ex.Hits, Environment.TickCount64);
                throw;
            }
        }

        // One terminal operation, over a frozen set. Each UI mutation must be
        // verified before the next ID is used. Never re-run a title/ordinal query.
        var current = before;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var index = Array.IndexOf(current.Order, id);
            if (index < 0 || current.Tabs.Length <= 1) throw new InvalidOperationException("原标签已消失，已停止。");
            current = await CloseBoundTab(target, request, current, index, pointer, id == ids[0], ct);
        }
        Outcome = ids.Length == 1
            ? UiLang.Pick($"已关闭原第 {Array.IndexOf(before.Order, ids[0]) + 1} 个标签页，标签数从 {before.Tabs.Length} 减至 {current.Tabs.Length}，其他标签均保留。", $"Closed original tab {Array.IndexOf(before.Order, ids[0]) + 1}. Tab count changed from {before.Tabs.Length} to {current.Tabs.Length}. Other tabs preserved.")
            : UiLang.Pick($"已关闭刚才匹配的 {ids.Length} 个标签页，其余 {current.Tabs.Length} 个均保留。", $"Closed {ids.Length} matching tabs. Preserved the other {current.Tabs.Length}.");
    }

    async Task<(ControlRef Button, Pt Point)?> LocateTabClose(Target target, TabEntry bound, CancellationToken ct)
    {
        var button = await Read(() => FindCloseButton(bound), ct);
        if (button == null) return null;
        // An earlier close may still be animating the strip. Do not follow
        // the screen coordinate if the bound element moves.
        for (int sample = 0; ; sample++)
        {
            await Task.Delay(80, ct);
            var current = await Read(() => CloseButton(bound), ct);
            if (current.Rect == button.Rect) break;
            if (sample >= 4) throw new InvalidOperationException("标签页位置仍在变化，未关闭。");
            button = current;
        }
        Avoid?.Invoke(button.Rect.Center);
        try { return (button, await ControlReader.Locate(target, button, ct)); }
        catch (ObscuredTargetException) { return null; }
        catch (TargetUnavailableException)
        {
            // A tab strip can still be animating after the accessibility
            // tree updates. Only retry the observation, never the click.
            await Task.Delay(160, ct);
            target.Guard(ct);
            button = await Read(() => FindCloseButton(bound), ct);
            if (button == null) return null;
            Avoid?.Invoke(button.Rect.Center);
            try { return (button, await ControlReader.Locate(target, button, ct)); }
            catch (TargetUnavailableException) { return null; }
        }
    }

    async Task<Strip> CloseBoundTab(Target target, TabCloseRequest request, Strip before, int index,
        PointerWindow pointer, bool first, CancellationToken ct)
    {
        var bound = before.Tabs[index];
        string? restore = null;
        if (!bound.Selected && before.Current >= 0 && await Read(() =>
            FindCloseButton(bound) == null && bound.Element.GetCurrentPropertyValue(UI.IsSelectionItemPatternAvailableProperty) is true, ct))
        {
            status(UiLang.Pick("关闭按钮已隐藏，正在选中目标标签…", "Close button hidden. Selecting tab…"));
            restore = before.Tabs[before.Current].Id;
            before = await SelectTab(target, before, index, ct);
            bound = before.Tabs[index];
            for (int i = 0; i < 5 && await Read(() => FindCloseButton(bound) == null, ct); i++)
            {
                await Task.Delay(75, ct);
            }
        }
        var located = await LocateTabClose(target, bound, ct);
        if (located == null)
        {
            status(UiLang.Pick("关闭按钮不可见，正在尝试最大化窗口…", "Maximizing to find hidden close button…"));
            if (!await ExpandIfPossible(target, Bounds(target.Handle), ct))
                throw new InvalidOperationException("关闭按钮仍不可见，未关闭。");
            var expanded = await Read(() => ReadStrip(target, ct), ct);
            if (!before.Same(expanded) || before.Current != expanded.Current || !before.Names.SequenceEqual(expanded.Names))
                throw new InvalidOperationException("最大化后标签栏已变化，未关闭。");
            bound = expanded.Tabs[index];
            located = await LocateTabClose(target, bound, ct);
        }
        var (button, point) = located ?? throw new InvalidOperationException("最大化后关闭按钮仍然不可见，未关闭。");
        await pointer.Move(point, Bounds(target.Handle), ct);
        status(UiLang.Pick($"正在关闭第 {index + 1} 个标签页…", $"Closing tab {index + 1}…"));
        await PointerWindow.DispatchOnce(target, commit =>
        {
            var now = ReadStrip(target, ct);
            if (!before.Same(now)) throw new InvalidOperationException("标签顺序已变化，未关闭。");
            if ((request.Ordinal is 0 or null || restore != null) && now.Current != before.Current)
                throw new InvalidOperationException("当前标签已切换，未关闭。");
            if (restore != null && (now.Current != index || now.Tabs.Count(t => t.Selected) != 1))
                throw new InvalidOperationException("目标标签已失去选中状态，未关闭。");
            if ((request.Ordinal == null || restore != null) && !before.Names.SequenceEqual(now.Names))
                throw new InvalidOperationException("标签标题已变化，未关闭。");
            if (!Automation.Compare(button.Element, CloseButton(now.Tabs[index]).Element))
                throw new InvalidOperationException("关闭按钮已改变，未关闭。");
            Desktop.ActAt(target, button, point, () =>
            {
                if (!button.Element.TryGetCurrentPattern(InvokePattern.Pattern, out _))
                    throw new InvalidOperationException("关闭接口已改变，未关闭。");
                commit();
                if (first) Closures.Claim();
                Progress = " 已尝试关闭一个标签页，未再次操作。";
            }, ct);
        }, TimeSpan.FromSeconds(4), ct);
        Count++;
        Dispatched.Add($"已向原第 {index + 1} 个标签页派发一次关闭，禁止重复。");
        pointer.Hide();
        Reveal?.Invoke();
        // Observation only. A delayed change, confirmation prompt, stale
        // provider or failed verification must never cause another close.
        bool seenRemoval = false;
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(120, ct);
            Strip after;
            try { after = await Read(() => ReadStrip(target, ct), ct); }
            catch (Exception ex) when (ex is ElementNotAvailableException or UnstableStripException) { continue; }
            if (before.RemovedOnly(after, bound.Id))
            {
                if (!seenRemoval) { seenRemoval = true; continue; }
                Progress = "";
                if ((request.Selection != null || restore != null) && !before.Tabs.Where(t => t.Id != bound.Id).Select(t => t.Name).SequenceEqual(after.Names))
                    throw new InvalidOperationException("其他标签页标题发生变化，未继续关闭。");
                int original = restore == null ? -1 : Array.IndexOf(after.Order, restore);
                if (original >= 0 && after.Current != original)
                {
                    status(UiLang.Pick("已关闭目标，正在返回原标签页…", "Closed target. Returning to original tab…"));
                    return await SelectTab(target, after, original, ct);
                }
                return after;
            }
            if (seenRemoval || !before.Same(after)) break;
        }
        throw new InvalidOperationException("未能确认仅指定标签页已关闭，已停止，未重试。");
    }
}
