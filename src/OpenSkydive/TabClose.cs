using System.Text.RegularExpressions;
using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

// An ordinal selects one member of the original collection. Never resolve
// that ordinal again after a mutation, even if the original slot is reused.
internal sealed record TabCloseRequest(string? Process, int Ordinal)
{
    const string App = @"(?<app>(?:google)?chrome|谷歌浏览器|(?:microsoft)?edge|微软edge|firefox|火狐浏览器|brave|浏览器)(?:浏览器)?(?:里面|中|里)?的?";
    const string Verb = @"(?:关闭|关掉|关上|关了|关|close)";
    const string Position = @"(?<pos>倒数第?[一二三四五六七八九十\d]+|最后[一1]?|最右(?:边|侧)?(?:第?[一1])?|最左(?:边|侧)?(?:第?[一1])?|第[一二三四五六七八九十\d]+|当前|这个|last|rightmost|first|leftmost|current|active)";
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
        var app = match.Groups["app"].Value;
        string? process = app switch
        {
            "" or "浏览器" => null,
            "火狐浏览器" => "firefox",
            _ when app.Contains("edge") => "msedge",
            _ when app.Contains("chrome") || app == "谷歌浏览器" => "chrome",
            _ => app
        };
        var pos = match.Groups["pos"].Value;
        int ordinal;
        if (pos is "当前" or "这个" or "active" or "current") ordinal = 0;
        else if (pos.StartsWith("最右") || pos.StartsWith("最后") || pos is "last" or "rightmost") ordinal = -1;
        else if (pos.StartsWith("最左") || pos is "first" or "leftmost") ordinal = 1;
        else
        {
            var number = pos.Replace("倒数", "").Replace("第", "");
            if (!int.TryParse(number, out ordinal))
                ordinal = number.Length == 1 ? "零一二三四五六七八九十".IndexOf(number[0]) : -1;
            if (ordinal < 1) return null;
            if (pos.StartsWith("倒数")) ordinal *= -1;
        }
        return new(process, ordinal);
    }

    internal static bool BrowserWindow(Target target) =>
        target.Process.ToLowerInvariant() is "chrome" or "msedge" or "firefox" or "brave";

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
        int index = Ordinal < 0 ? count + Ordinal : Ordinal == 0 ? selected : Ordinal - 1;
        if (index < 0 || index >= count) throw new InvalidOperationException("没有找到指定位置的标签页，未关闭。");
        if (count == 1) throw new InvalidOperationException("仅剩一个标签页，关闭会退出该窗口，已保留。");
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
    internal sealed record TabEntry(string Id, UI Element);
    internal sealed record Strip(string Id, TabEntry[] Tabs)
    {
        internal string[] Order => Tabs.Select(i => i.Id).ToArray();
        internal bool Same(Strip other) => Id == other.Id && Order.SequenceEqual(other.Order);
        internal bool RemovedOnly(Strip after, string target) => Id == after.Id &&
            after.Tabs.Length == Tabs.Length - 1 && Order.Where(id => id != target).SequenceEqual(after.Order);
    }

    static string RuntimeId(UI element) => string.Join(".", element.GetRuntimeId());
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
                .Cast<UI>().Select(e => new TabEntry(RuntimeId(e), e)).ToArray();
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
    static ControlRef CloseButton(TabEntry tab)
    {
        var buttons = tab.Element.FindAll(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.Button))
            .Cast<UI>().Where(e => e.Current.IsEnabled && !e.Current.IsOffscreen &&
                (e.Current.ClassName.EndsWith("TabCloseButton", StringComparison.Ordinal) || Regex.IsMatch(e.Current.Name,
                    @"^(关闭|關閉|close)(此|这个|当前|this)?\s*(标签页?|分頁|tab)?$", RegexOptions.IgnoreCase))).ToArray();
        if (buttons.Length != 1 || buttons[0].Current.BoundingRectangle.IsEmpty ||
            buttons[0].GetCurrentPropertyValue(UI.IsInvokePatternAvailableProperty) is not true)
            throw new InvalidOperationException("无法核实该标签的独立关闭按钮，未关闭。");
        var c = buttons[0].Current;
        var r = c.BoundingRectangle;
        return new(1, "Button", c.Name, new Box((int)r.Left, (int)r.Top, (int)r.Right, (int)r.Bottom), buttons[0], false, false);
    }

    async Task CloseOneTab(Target target, TabCloseRequest request, PointerWindow pointer, CancellationToken ct)
    {
        if (!request.Accepts(target)) throw new InvalidOperationException("目标浏览器不匹配，未关闭。");
        status("正在核对标签页顺序…");
        var before = await Read(() => ReadStrip(target, ct), ct);
        var selected = request.Ordinal != 0 ? -1 : await Read(() => Array.FindIndex(before.Tabs,
            i => i.Element.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty) is true), ct);
        var index = request.Index(before.Tabs.Length, selected);
        var bound = before.Tabs[index];
        var button = await Read(() => CloseButton(bound), ct);
        // An earlier, independent close may still be animating the strip.
        // Track only the bound tab before moving. Never reacquire by index.
        for (int sample = 0; ; sample++)
        {
            await Task.Delay(80, ct);
            var current = await Read(() => CloseButton(bound), ct);
            if (current.Rect == button.Rect) break;
            if (sample >= 4) throw new InvalidOperationException("标签页位置仍在变化，未关闭。");
            button = current;
        }
        Avoid?.Invoke(button.Rect.Center);
        var point = await ControlReader.Locate(target, button, ct);
        await pointer.Move(point, Bounds(target.Handle), ct);
        status($"正在关闭原第 {index + 1} 个标签页，仅一次…");
        await PointerWindow.DispatchOnce(target, commit =>
        {
            var now = ReadStrip(target, ct);
            if (!before.Same(now) ||
                request.Ordinal == 0 && now.Tabs[index].Element.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty) is not true ||
                !Automation.Compare(button.Element, CloseButton(now.Tabs[index]).Element))
                throw new InvalidOperationException("标签页顺序或目标已变化，未关闭。");
            Desktop.ActAt(target, button, point, () =>
            {
                if (!button.Element.TryGetCurrentPattern(InvokePattern.Pattern, out _))
                    throw new InvalidOperationException("关闭接口已改变，未关闭。");
                commit();
                Closures.Claim();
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
                Outcome = $"已关闭原第 {index + 1} 个标签页，标签数从 {before.Tabs.Length} 减至 {after.Tabs.Length}，其他标签均保留。";
                return;
            }
            if (seenRemoval || !before.Same(after)) break;
        }
        throw new InvalidOperationException("未能确认仅指定标签页已关闭，已停止，未重试。");
    }
}
