using System.Globalization;
using System.Text.RegularExpressions;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed class Agent(IPlanner planner, Action<string> status, Func<string, Pt?, CancellationToken, bool> approve, bool vision = false, Func<string, CancellationToken, Task<Target>>? resolve = null)
{
    static readonly Regex Sensitive = new("发送|发布|提交|删除|清空|移除|覆盖|确认订单|付款|支付|购买|登录|授权|安装|上传|共享|转账|保存|注销|退出|关闭|格式化|\\b(send|post|submit|delete|discard|pay|buy|purchase|upload|publish|sign in|install|save|remove|erase|share|close|reset)\\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public string? Outcome { get; private set; }
    public int Count { get; private set; }
    public bool Confirming { get; private set; }
    public bool Switching { get; private set; }
    public Target? ActiveTarget { get; private set; }
    public Target? NewCalculator { get; private set; }
    public bool DidWrite { get; private set; }
    public string? CalculationReport { get; private set; }
    public string Progress { get; private set; } = "";
    readonly Dictionary<string, string> written = [];
    static string Identity(ControlRef c) => string.Join(".", c.Element.GetRuntimeId());
    static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
    internal static string Remainder(string previous, string next)
    {
        if (previous.Length == 0) return next;
        if (previous.EndsWith(next, StringComparison.Ordinal))
            throw new InvalidOperationException("检测到重复输入，已阻止再次写入。");
        return next.StartsWith(previous, StringComparison.Ordinal) ? next[previous.Length..] : next;
    }
    internal static void Validate(Plan plan, Snapshot screen, List<string> history)
    {
        if (!string.IsNullOrWhiteSpace(plan.Problem)) throw new InvalidOperationException("无法继续 · " + plan.Problem[..Math.Min(plan.Problem.Length, 140)]);
        if (plan.Actions is null || plan.Actions.Length > 10 ||
           (plan.Actions.Length == 0 && (history.Count == 0 || !plan.Finish))) throw new InvalidOperationException("没有可安全执行的动作。");
        foreach (var s in plan.Actions)
        {
            if (s == null) throw new InvalidOperationException("模型动作为空。");
            switch (s.Op)
            {
                case "click": screen.Get(s.Id); break;
                case "wait" when plan.Actions.Length == 1: break;
                case "switch" when plan.Actions.Length == 1 && s.Text is { Length: > 0 and <= 64 }: break;
                case "search" when screen.Page != null && plan.Actions.Length == 1 && screen.Get(s.Id).Editable &&
                    s.Text is { Length: > 0 and <= 200 } && !s.Text.Any(char.IsControl):
                    break;
                case "point" when screen.Image != null && plan.Actions.Length == 1 && s.X is >= 0 and <= 1000 && s.Y is >= 0 and <= 1000: break;
                case "type" when screen.Get(s.Id).Editable && s.Text is { Length: > 0 and <= 1500 } &&
                    !s.Text.Any(c => char.IsControl(c) && c != '\n' && c != '\r'):
                    break;
                case "key" when s.Key != null && Keys.ContainsKey(s.Key): break;
                default: throw new InvalidOperationException("模型返回了不支持的动作，本轮已取消。");
            }
        }
    }
    static async Task<T> Read<T>(Func<T> task, CancellationToken ct) => await Task.Run(task, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
    internal static async Task SendText(Target target, ControlRef item, string text, CancellationToken ct, Action<int>? sent = null)
    {
        string value = Normalize(text);
        System.Windows.Automation.AutomationElement? verified = null;
        for (int i = 0; i < value.Length;)
        {
            verified = await Read(() => Desktop.CheckKeyboard(target, item, ct, verified), ct);
            target.Guard(ct);
            if (value[i] == '\n') { Key("enter"); i++; }
            else
            {
                int start = i;
                // WinUI Notepad can repeat the final VK_PACKET when a batch is queued at once.
                i += StringInfo.GetNextTextElementLength(value.AsSpan(i));
                Text(value[start..i]);
            }
            sent?.Invoke(i);
            await Task.Delay(18, ct);
        }
    }
    async Task Write(Target t, ControlRef c, Step s, string id, CancellationToken ct)
    {
        var before = await Read(() => Desktop.ReadText(c), ct);
        if (s.Append)
        {
            await Read(() => { Desktop.CheckKeyboard(t, c, ct); return true; }, ct);
            t.Guard(ct); Key("ctrl+end"); await Task.Delay(60, ct);
        }
        await SendText(t, c, s.Text, ct, i => Progress = $" 已派发 {i}/{s.Text.Length} 个字符，请检查输入框。");
        // Wait for the editor's accessibility provider to catch up. Never send the text twice.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(100, ct);
            t.Guard(ct);
            var after = await Read(() => Desktop.ReadText(c), ct);
            if (after == null) break;
            bool exact = (s.Append || before == "") && before != null;
            var expected = exact ? before + s.Text : s.Text;
            if (exact ? after == expected : after.Contains(expected, StringComparison.Ordinal)) break;
            if (attempt == 4)
            {
                int index = 0;
                while (index < Math.Min(after.Length, expected.Length) && after[index] == expected[index]) index++;
                var detail = exact ? $"期望 {expected.Length} 个字符，读到 {after.Length} 个，首处差异在第 {index + 1} 位。" : "没有读到完整的新增文字。";
                throw new InvalidOperationException("文字已发送，但编辑器回读有差异。" + detail + "未重复输入。");
            }
        }
        DidWrite = true;
        written[id] = written.GetValueOrDefault(id, "") + s.Text;
        Progress = "";
    }
    async Task SwitchTo(Target from, Target destination, CancellationToken ct)
    {
        try
        {
            await destination.Activate(ct);
        }
        catch (InvalidOperationException) when (from.Active && !destination.Active && Pid(destination.Handle) == destination.Pid)
        {
            await Read(() => { from.Guard(ct); System.Windows.Automation.AutomationElement.FromHandle(destination.Handle).SetFocus(); return true; }, ct);
            await destination.Activate(ct);
        }
        destination.Guard(ct);
        ActiveTarget = destination;
    }
    async Task<string> Calculate(Target target, Calculation task, bool selected, PointerWindow pointer, CancellationToken ct)
    {
        target.Guard(ct);
        Target calc = target;
        if (!selected)
        {
            status("正在打开 Windows 计算器");
            Switching = true;
            try
            {
                calc = NewCalculator = await Calculator.Launch(ct);
                if (!target.Active && !calc.Active) throw new InvalidOperationException("打开计算器时前台已改变，已停止。");
                await SwitchTo(target, calc, ct);
            }
            finally { Switching = false; }
            await Task.Delay(300, ct);
        }
        var result = await Calculator.Execute(calc, task, pointer, status, () => Count++, ct);
        CalculationReport = $"计算器 · {task.Formula} = {result}";
        status(CalculationReport);
        await Task.Delay(350, ct);
        if (!selected)
        {
            calc.Guard(ct);
            pointer.Hide();
            Switching = true;
            try { await SwitchTo(calc, target, ct); }
            finally { Switching = false; }
        }
        return result;
    }
    async Task Dispatch(Target target, string goal, Browser? browser, Snapshot view, Step action, List<string> history, PointerWindow pointer, CancellationToken ct)
    {
        var search = action.Op == "search";
        var s = search ? action with { Op = "type" } : action;
        target.Guard(ct);
        if (Bounds(target.Handle) != view.Bounds) throw new InvalidOperationException("窗口位置已改变，请重新下达指令。");
        var control = s.Op is "key" or "point" ? null : view.Get(s.Id);
        var id = s.Op == "type" ? target.Handle + ":" + Identity(control!) : "";
        if (s.Op == "type")
        {
            var previous = written.GetValueOrDefault(id, "");
            s = s with { Text = Remainder(previous, Normalize(s.Text)), Append = s.Append || previous.Length > 0 };
        }
        if (search && !goal.Contains(s.Text, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("搜索词与原指令不一致，未提交。");
        var label = control == null ? s.Key : string.IsNullOrEmpty(control.Name) ? control.Role : control.Name;
        if (s.Op == "click" && Regex.IsMatch(label, @"^(确认(输入)?|确定|提交|发送|OK|Confirm|Submit|Send)$", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(goal, @"确认|确定|提交|发送|\b(ok|confirm|submit|send)\b", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("指令没有要求确认或提交，已跳过该点击。");
        var msg = s.Op switch
        {
            "click" => "点按 " + label,
            "type" when search => $"在{label}中搜索「{s.Text}」并按 Enter",
            "type" => "输入到 " + label,
            "point" => $"点按蓝色光标处（横向 {s.X / 10.0:0.#}% · 纵向 {s.Y / 10.0:0.#}%）",
            _ => "按键 " + label
        };
        var point = s.Op == "point" ? WindowImage.PointFor(view.Bounds, s) : default;
        if (s.Op == "point")
        {
            await pointer.Move(point, view.Bounds, ct);
            await Read(() => { Desktop.CheckPixel(target, point, ct); return true; }, ct);
        }
        var risk = search && (!Regex.IsMatch(goal, "搜|查找|检索|search", RegexOptions.IgnoreCase) || !Regex.IsMatch(label, "搜|查找|检索|search", RegexOptions.IgnoreCase)) || s.Op == "key" && s.Key.ToLowerInvariant() is "enter" or "ctrl+s" or "ctrl+z" or "backspace"
            || s.Op == "click" && Sensitive.IsMatch(label) || s.Op == "type" && (s.Text.Contains('\n') || s.Text.Contains('\r'));
        if (risk || s.Op == "point")
        {
            if (s.Op != "point") pointer.Hide();
            Confirming = true;
            try
            {
                status("等待确认");
                if (!approve(msg, s.Op == "point" ? point : null, ct)) throw new InvalidOperationException("未获确认，已停止 · " + msg);
                await target.Activate(ct);
            }
            finally { Confirming = false; }
            target.Guard(ct);
            if (Bounds(target.Handle) != view.Bounds) throw new InvalidOperationException("确认期间窗口已移动。");
        }
        status($"{Count + 1}  ·  {msg}");
        if (s.Op == "point")
        {
            if (await Read(() => FrameWatch.Changed(target, view, s, ct), ct))
                throw new TargetUnavailableException("落点附近画面已变化，未执行点击。");
            await Task.Run(() => WindowImage.Click(target, view.Bounds, point, ct), ct);
        }
        else if (control != null)
        {
            pointer.Hide();
            var landing = await Read(() => Desktop.Locate(target, control, ct), ct);
            await pointer.Move(landing, view.Bounds, ct);
            if (browser != null) await Read(() => { browser.Check(target, view, control); return true; }, ct);
            await pointer.Click(target, control, ct, landing);
            if (s.Op == "type")
            {
                await Write(target, control, s, id, ct);
                if (search)
                {
                    await Read(() => Desktop.CheckKeyboard(target, control, ct), ct);
                    target.Guard(ct); Key("enter");
                    msg = "已提交搜索";
                }
            }
        }
        else
        {
            await Read(() => { Desktop.CheckKeyboard(target, null, ct); return true; }, ct);
            target.Guard(ct); Key(s.Key);
        }
        Count++;
        history.Add(msg + (s.Op == "type" ? " 已输入：" + s.Text : ""));
    }

    static string Signature(Snapshot view) => string.Join("|", view.Items.Select(x => $"{x.Role}:{x.Name}:{x.Link}:{x.Rect.Center}"));
    static async Task<Snapshot> Observe(Target t, Browser? browser, bool vision, bool media, Snapshot? last, bool expectChange, CancellationToken ct)
    {
        var until = Environment.TickCount64 + (expectChange ? 3500 : 1800);
        Snapshot? current = null;
        while (true)
        {
            t.Guard(ct);
            try
            {
                current = await Read(() => browser == null ? Desktop.Inspect(t, ct) : browser.Inspect(t, ct, false, media), ct);
                if (current.Items.Count > 0 && (!expectChange || last == null || current.Location != last.Location ||
                    Signature(current) != Signature(last))) break;
            }
            catch (System.Windows.Automation.ElementNotAvailableException) { current = null; }
            if (Environment.TickCount64 >= until) break;
            await Task.Delay(210, ct);
        }
        if (current == null) throw new InvalidOperationException("目标页面尚未就绪，已停止。");
        if (media && browser != null && current.Page?.Clock is { } tick)
        {
            await Task.Delay(1150, ct);
            var later = await Read(() => browser.Inspect(t, ct, false, true), ct);
            if (later.Location == current.Location && later.Page?.Clock is { } next && next > tick && next - tick <= 4)
                later = later with { Page = later.Page with { Playing = true } };
            current = later;
        }
        if (vision)
        {
            var snapshot = await Read(() => browser == null ? Desktop.Inspect(t, ct, true) : browser.Inspect(t, ct, true, media), ct);
            if (current.Page?.Playing == true && current.Location == snapshot.Location && snapshot.Page != null)
                snapshot = snapshot with { Page = snapshot.Page with { Playing = true } };
            current = snapshot;
        }
        return current;
    }

    public async Task Run(Target target, string goal, CancellationToken ct, Browser? browser = null)
    {
        List<string> history = [];
        var pointer = new PointerWindow();
        var first = target;
        var firstBrowser = browser;
        Snapshot? last = null;
        bool expectChange = false;
        bool media = Regex.IsMatch(goal, "播放|看视频|play video", RegexOptions.IgnoreCase);
        int stalls = 0;
        string? previousAction = null;
        try
        {
            var selected = Calculator.Candidate(target) && await Read(() => Calculator.IsCalculator(target), ct);
            var calculation = browser == null ? Calculation.Parse(goal, selected) : null;
            string? result = null;
            if (calculation != null)
            {
                result = await Calculate(target, calculation, selected, pointer, ct);
                if (!calculation.WriteBack) return;
                history.Add($"Windows 计算器已核对 {calculation.Formula}，最终数值为 {result}。写入时使用 {{{{result}}}}，不要再计算。");
            }
            if (browser != null) history.Add("已打开用户指定的网站，浏览器在前台。");
            for (int round = 0; round < 12; round++)
            {
                pointer.Hide();
                status($"第 {round + 1} 轮 · 观察 {target.Process}");
                var view = await Observe(target, browser, vision, media, last, expectChange, ct);
                target.Guard(ct);
                if (view.Items.Count == 0 && !vision && view.Page == null) throw new InvalidOperationException("没有可识别的控件。可勾选「看图操作」再试。");
                if (last != null && expectChange)
                {
                    bool changed = last.Location != view.Location || Signature(last) != Signature(view);
                    history.Add(changed ? "重新观察到界面已变化，请使用新的控件编号。" : "仍未看到界面变化。不要重复已提交的操作。");
                }
                expectChange = false;
                status($"第 {round + 1} 轮 · DeepSeek 规划下一步");
                Plan plan;
                if (calculation is { Tail.Length: 0 } && result != null && !DidWrite && view.Items.Count(i => i.Editable) == 1)
                    plan = new Plan([new Step("type", view.Items.Single(i => i.Editable).Id, result, Append: calculation.Append)], true);
                else if (vision)
                {
                    var planned = planner.Next(goal, target, view, history, ct);
                    var changed = await FrameWatch.Monitor(target, view, planned, ct);
                    plan = await planned;
                    if (changed && (plan.Actions is [{ Op: "point" or "wait" }] || plan.Actions is []))
                    {
                        if (++stalls > 3) throw new InvalidOperationException("窗口持续变化，无法确认落点。");
                        status("画面已变化，正在重新观察");
                        history.Add("窗口画面发生变化，本轮动作未执行，请重新判断。");
                        last = view;
                        continue;
                    }
                }
                else plan = await planner.Next(goal, target, view, history, ct);
                target.Guard(ct);
                Validate(plan, view, history);
                if (Count + plan.Actions.Length > 32) throw new InvalidOperationException("达到 32 步上限，已停止。");
                // Replan only if nothing has been dispatched yet. An exception after
                // a click or keystroke cannot safely imply that the action failed.
                try
                {
                    if (browser != null) await Read(() => { browser.Check(target, view, null); return true; }, ct);
                }
                catch (System.Windows.Automation.ElementNotAvailableException) when (++stalls <= 2)
                {
                    history.Add("规划期间页面改变，动作尚未派发。请重新定位。");
                    last = view;
                    continue;
                }
                if (plan.Actions is [{ Op: "wait" }])
                {
                    if (++stalls > 3) throw new InvalidOperationException("连续等待后界面仍未就绪，请检查前台窗口。");
                    history.Add("已等待加载。");
                    await Task.Delay(950, ct);
                    continue;
                }
                if (plan.Actions is [{ Op: "switch" } change])
                {
                    if (resolve == null || vision) throw new InvalidOperationException("当前模式仅限原窗口，未切换应用。");
                    Switching = true;
                    try
                    {
                        var next = await resolve(change.Text, ct);
                        if (next.Handle == target.Handle) throw new InvalidOperationException("目标已经在前台，未重复切换。");
                        if (!target.Active && !next.Active) throw new InvalidOperationException("切换期间前台已改变，已停止。");
                        await SwitchTo(target, next, ct);
                        target = next;
                        browser = target.Handle == first.Handle ? firstBrowser : null;
                    }
                    finally { Switching = false; }
                    Count++;
                    history.Add("已切换到 " + target.Process);
                    last = null;
                    previousAction = null;
                    continue;
                }
                if (view.Page != null && plan.Actions.Any(s => s.Op == "key" && s.Key.ToLowerInvariant() is "ctrl+l" or "ctrl+s"))
                    throw new InvalidOperationException("网页任务不能操作地址栏或保存网页。");
                last = view;
                foreach (var raw in plan.Actions)
                {
                    var action = raw;
                    if (result != null && raw.Op == "type" && !DidWrite)
                    {
                        var content = raw.Text.Replace("{{result}}", result);
                        if (!Regex.IsMatch(content, @"(?<![\d.])" + Regex.Escape(result) + @"(?!\d)") || content.Length > 1500)
                            throw new InvalidOperationException($"写入计划未包含核对后的结果 {result}，未写入。");
                        action = raw with { Text = content };
                    }
                    var fingerprint = $"{action.Op}:{action.Id}:{action.Key}:{action.Text}:{view.Location}:{Signature(view)}";
                    if (action.Op is "search" or "click" or "point" && fingerprint == previousAction)
                        throw new InvalidOperationException("界面未变化，已拦截重复点按或提交。");
                    if (browser != null) await Read(() => { browser.Check(target, view, null); return true; }, ct);
                    try
                    {
                        await Dispatch(target, goal, browser, view, action, history, pointer, ct);
                    }
                    catch (TargetUnavailableException) when (++stalls <= 2)
                    {
                        history.Add("本动作未派发，控件位置改变或被遮挡。请根据新界面重新定位同一目标，禁止改用无关控件。");
                        status("位置已改变，重新观察目标");
                        expectChange = true;
                        break;
                    }
                    previousAction = fingerprint;
                    stalls = 0;
                    await Task.Delay(110, ct);
                    if (action.Op == "search" || browser != null && (action.Op is "click" or "point" or "key"))
                    {
                        expectChange = true;
                        break;
                    }
                    if (action.Op == "click" && !plan.Finish) { expectChange = true; break; }
                }
                if (plan.Finish && !expectChange)
                {
                    if (browser != null && media) Outcome = view.Page?.Playing == true ? "检测到播放进度正在前进。" : "已操作网页，未能确认播放进度。";
                    if (result != null && !DidWrite) throw new InvalidOperationException($"计算结果 {result} 尚未写入。");
                    return;
                }
                await Task.Delay(expectChange ? 520 : 200, ct);
            }
            throw new InvalidOperationException("达到 12 轮上限，已停止。");
        }
        finally { pointer.Close(); }
    }
}
