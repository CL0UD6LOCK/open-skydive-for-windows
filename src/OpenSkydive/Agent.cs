using System.Globalization;
using System.Text.RegularExpressions;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed partial class Agent(IPlanner planner, Action<string> status, bool autoVision = false, Func<Step, CancellationToken, Task<Target>>? resolve = null)
{
    static readonly Regex Sensitive = new("发送|发布|提交|删除|清空|移除|覆盖|替换|确认订单|付款|支付|购买|下单|登录|授权|安装|上传|共享|转账|保存|注销|退出|关闭|格式化|启用宏|启用内容|运行脚本|永久|取消订阅|\\b(send|post|submit|delete|discard|pay|buy|purchase|upload|publish|sign in|install|save|remove|erase|share|close|reset|overwrite|replace|enable content|run script)\\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex SendIntent = new(@"发送|发给|发到|发.{0,12}(表情|贴纸|消息|图片|文件|视频)|\b(send|post|share)\b", RegexOptions.IgnoreCase);
    public string? Outcome { get; private set; }
    internal static bool IsSensitive(string text) => Sensitive.IsMatch(text);
    // A prohibition in the goal is not a requested account or save action.
    // Keep the original instructions for the planner and all on-screen checks.
    internal static bool SensitiveTurnGoal(string goal) => IsSensitive(Regex.Replace(goal,
        @"(?:^|[\s,，。.!！;；])(?:请?(?:不要|无需|不用|禁止|别|不)\s*(?:登录|保存)(?:\s*(?:或|和|、)\s*(?:登录|保存))*|(?:do not|don't|never|without)\s+(?:sign in|save|log in)(?:\s+(?:or|and)\s+(?:sign in|save|log in))*\b)",
        " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    public int Count { get; private set; }
    internal List<string> Dispatched { get; } = [];
    internal Action<Pt>? Avoid { get; init; }
    internal Action? Reveal { get; init; }
    internal bool SystemMouse { get; init; }
    internal bool SystemDragOnly { get; init; }
    bool SystemDrag => SystemMouse || SystemDragOnly;

    // A single dab is a stationary brush stroke on surfaces that poll the
    // physical button state. Do not promote ordinary visual clicks to taps.
    internal static bool IsCanvasDab(Snapshot view, Step step, Pt point) =>
        step is { CanvasDab:true, Op:"point", Purpose:"apply", Button:null, Adjusted:false } &&
        view is { Image:not null, Page:null, InMenu:false, InPopup:false } &&
        !view.Items.Any(c => c.Rect.Contains(point) && (c.Editable || c.ToolGroup!=null ||
            c.Role is "Button" or "RadioButton" or "SplitButton" or "CheckBox" or "MenuItem" or "Hyperlink" or "Edit"));
    internal bool VisualFirst { get; set; }
    internal bool Drawing { get; set; }
    // Only armed for a drawing referenced by a later workflow phase.
    DrawingOutput? DrawingResult { get; init; }
    internal IResultCheck? ResultCheck { get; init; }
    internal int VisualRounds { get; private set; }
    internal int ModelCalls { get; private set; }
    internal Action? RenewTimeout { get; init; }
    readonly ActionBudget budget = new();
    internal long ObserveMs { get; private set; }
    internal long CaptureMs { get; private set; }
    internal long ModelMs { get; private set; }
    (nint Handle, int Pid, string Name)? boundApplication;
    ControlRoutine? routine;
    (nint Window,int Pid,Uri? Location,string Controls)? satisfiedState;
    internal int ReusedSkills {get;private set;}
    internal bool ResultObserved {get;private set;}

    async Task<Plan> PlanNext(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct,
        bool visualRecovery = false, DirectMessage? locateComposer = null)
    {
        var start = Environment.TickCount64;
        if (routine!=null)
        {
            ct.ThrowIfCancellationRequested();
            if(!visualRecovery && locateComposer==null && Document==null && !CloseWindow &&
                routine.Next(goal,target,view) is {} proposal)
            {
                status(UiLang.Pick("正在本机执行技能","Running a local skill"));
                return proposal;
            }
            routine=null;
        }
        ModelCalls++;
        var app = boundApplication is { } known && known.Handle == target.Handle && known.Pid == target.Pid
            ? known.Name : target.AppLabel;
        try
        {
            var context = view with { Budget = budget.Context(Count), Application = app, ActiveFile = Document?.Name,
                TimeCritical = view.TimeCritical || TrackMotion || TurnBased };
            if (context.Execution is {ReviewDue:true} state && planner is IOutcomeReviewer reviewer &&
                !context.TimeCritical && !context.CheckingSubmission && context.Baseline==null &&
                !context.InMenu && !context.InPopup && !CloseWindow && locateComposer==null &&
                DirectMessage.Parse(goal)==null && !SensitiveTurnGoal(goal))
            {
                status(UiLang.Pick("正在重新核对已完成的部分", "Reassessing visible results"));
                try
                {
                    var finding=await reviewer.Reassess(goal,context with {Execution=null},ct);
                    target.Guard(ct);
                    if (finding.Complete && !string.IsNullOrWhiteSpace(finding.Evidence) &&
                        state.Recent.Any(a=>a.Result=="dispatched") && state.Obstacle!="UnverifiedResult")
                        return new Plan([],true,Evidence:finding.Evidence);
                    var note=$"可见：{finding.Evidence}。待核实：{finding.Missing}";
                    context=context with { Execution=state with {Reassessment=note[..Math.Min(note.Length,300)]} };
                }
                catch (System.Text.Json.JsonException) { /* The normal planner still gets the observation. */ }
                ModelCalls++;
            }
            // A failed hit test can have several aliases in the accessibility tree.
            // Hide IDs from this one proposal only. Dispatch still uses the full
            // snapshot and the regular focus, ownership and pixel checks.
            Plan plan;
            if (locateComposer != null && planner is DeepSeek locator)
            {
                try
                {
                    var body = await locator.LocateComposer(locateComposer, context, ct);
                    if (body != null) return body;
                }
                catch (System.Text.Json.JsonException) { /* Replan normally on an incomplete visual answer. */ }
                ModelCalls++;
            }
            if (visualRecovery && planner is DeepSeek vision)
            {
                plan = await vision.Next(goal, target, context with { Items = [] }, history, ct, visualRecovery: true);
                if (plan.Actions?.Any(a => a is { Id: > 0 }) == true)
                {
                    history.Add("画面重定位没有可用控件编号，本轮未执行。请用 point 点可见图标。");
                    return new Plan([new Step("wait")], false);
                }
            }
            else if (context.Items.Count > Snapshot.PageSize)
                plan = await context.ReviewPages(goal, page =>
                {
                    if (page.PageNumber != 1)
                    {
                        target.Guard(ct);
                        ModelCalls++;
                    }
                    return planner.Next(goal, target, page, history, ct);
                }, ct);
            else plan = await planner.Next(goal, target, context, history, ct);
#if DEVTOOLS
            if(planner is DeepSeek {Skills:not null})
                MotionTrace?.Invoke($"skill={plan.SkillId} ops={plan.Routine?.Length} args={plan.Args?.Length} ids={plan.TargetIds?.Length} eligible={ControlRoutine.Eligible(goal,context)}");
#endif
            if(plan.Actions is not {Length:>0} && (plan.Routine!=null || plan.SkillId!=null) &&
                planner is DeepSeek {Skills:{ } library} && library.Current.Enabled && !visualRecovery &&
                locateComposer==null && !CloseWindow && !ct.IsCancellationRequested)
            {
                routine=ControlRoutine.Compile(library,goal,target,context,plan);
                if(routine?.Next(goal,target,context) is {} first)
                {
                    if(routine.Reused) ReusedSkills++;
                    return first;
                }
                var satisfied=routine?.AlreadySatisfied==true;
                routine=null;
                if(satisfied)
                {
                    satisfiedState=(target.Handle,target.Pid,view.Location,Signature(view));
                    throw new ObserveAgain(Obstacle.AlreadySelected,"已逐项核实本批目标状态，无需点击。检查剩余要求，若全部满足请返回 finish 和 evidence。");
                }
                throw new ObserveAgain(Obstacle.InvalidAction,"技能与当前窗口或任务不匹配，请按最新控件编号返回单步 actions。");
            }
            if (plan.InspectPage != null)
                throw new ObserveAgain(Obstacle.InvalidAction, "本轮没有其他控件页，请重新观察当前界面。");
#if DEVTOOLS
            if(context.Page==null && MotionTrace!=null && Environment.GetEnvironmentVariable("SKYDIVE_TEST_VARIANT")=="color")
                MotionTrace($"tools: {string.Join(" / ",context.Items.Where(c=>c.Selected==true).Select(c=>$"{c.Role} {c.Name}@{c.ToolGroup}"))} interaction={context.Interaction}");
            if (plan.Actions?.Any(a=>a?.Op=="stroke")==true) MotionTrace?.Invoke($"invalid stroke popup={context.InPopup} {System.Text.Json.JsonSerializer.Serialize(plan)}");
            MotionTrace?.Invoke("plan: "+string.Join(";",(plan.Actions??[]).Select(a=>$"{a.Op} #{a.Id} ({a.X},{a.Y})-({a.EndX},{a.EndY}) knots={a.Points?.Length ?? 0} {a.Purpose} {a.Text}"))+" "+plan.Evidence);
#endif
            return NormalizeClick(plan, context);
        }
        finally { ModelMs += Environment.TickCount64 - start; }
    }
    // Some compatible planners use click for both UIA and screen coordinates.
    // Convert only an unambiguous single left gesture on this exact screenshot.
    internal static Plan NormalizeClick(Plan plan, Snapshot view) =>
        view.Image != null && !view.InMenu && !plan.NeedVision &&
        plan.Actions is [{ Op: "click", Id: 0, Mouse: "left", X: >= 0 and <= 1000, Y: >= 0 and <= 1000,
            EndX: -1, EndY: -1, Key: "" } tap]
            ? plan with { Actions = [tap with { Op = "point" }] } : plan;

    readonly PopupTracker popups = new();
    internal ControlReader Controls { get; init; } = new();
    public bool Switching { get; private set; }
    public Target? ActiveTarget { get; private set; }
    public Target? NewCalculator { get; private set; }
    public bool DidWrite { get; private set; }
    public string? CalculationReport { get; private set; }
    public string Progress { get; private set; } = "";
    // A keyboard Invoke may move focus away from a transient web menu.
    // Remember only the immediately preceding hover in the same document.
    (nint Handle, int Pid, Uri? Page)? lastHover;
    int writesStarted;
    bool verifiedWrite;
    WebWork? webWork;
    readonly Dictionary<string, string> written = [];
    (nint Handle, int Pid, string Query)? lastQuery;
    static string Identity(ControlRef c) => c.Legacy is { } field
        ? $"embedded:{field.Role}:{field.Rect.Center}:{field.OriginalLabel}" : string.Join(".", c.Element.GetRuntimeId());
    static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
    internal static bool MatchesTemplate(string? before, string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(before)) return false;
        static IEnumerable<string> Lines(string text) => Normalize(text).Split('\n').Select(line => line.TrimEnd());
        return Lines(before).SequenceEqual(Lines(expected));
    }
    internal static string Remainder(string previous, string next)
    {
        if (previous.Length == 0) return next;
        if (previous.EndsWith(next, StringComparison.Ordinal))
            throw new InvalidOperationException("检测到重复输入，已阻止再次写入。");
        return next.StartsWith(previous, StringComparison.Ordinal) ? next[previous.Length..] : next;
    }
    internal static void Validate(Plan plan, Snapshot screen, List<string> history, bool turnGesture = false,
        DirectMessage? message = null)
    {
        if (!string.IsNullOrWhiteSpace(plan.Problem)) throw new InvalidOperationException("无法继续 · " + plan.Problem[..Math.Min(plan.Problem.Length, 140)]);
        if (plan.Actions is null || plan.Actions.Length > 10 ||
           (plan.Actions.Length == 0 && (history.Count == 0 || !plan.Finish))) throw new InvalidOperationException("没有可安全执行的动作。");
        if (screen.InMenu && plan.Actions.Length != 0 && plan.Actions is not [{ Op: "click" or "wait" or "hover" }])
            throw new InvalidPlanException();
        foreach (var s in plan.Actions)
        {
            if (s == null) throw new InvalidOperationException("模型动作为空。");
            switch (s.Op)
            {
                case "click": screen.Get(s.Id); break;
                case "setRange" when plan.Actions.Length==1 && !turnGesture && message==null &&
                    !s.Retry && s.Value is double value && Desktop.CanSetRange(screen.Get(s.Id),value): break;
                case "hover" when plan.Actions.Length == 1 && !s.Retry &&
                    (s.Id > 0 ? !screen.Get(s.Id).KeyboardOnly :
                        s.Id == 0 && screen.Image != null && !screen.InMenu &&
                        s.X is >= 0 and <= 1000 && s.Y is >= 0 and <= 1000 &&
                        s.Text is { Length: > 0 and <= 100 } && !s.Text.Any(char.IsControl)): break;
                case "rightClick" or "scroll" when plan.Actions.Length == 1 && !s.Retry &&
                    (s.Op == "rightClick" ? screen.Page == null :
                        s.Direction is "up" or "down" && s.Notches is >= 1 and <= 5) &&
                    (s.Id > 0 ? screen.Get(s.Id).Menu == null :
                        s.Id == 0 && screen.Image != null && screen.Page == null &&
                        s.X is >= 0 and <= 1000 && s.Y is >= 0 and <= 1000 &&
                        s.Text is { Length: > 0 and <= 100 } && !s.Text.Any(char.IsControl)): break;
                case "doubleClick" when screen.Page == null && plan.Actions.Length == 1 &&
                    screen.Get(s.Id).CanActivate && !s.Retry && s.Purpose is null or "open" or "play": break;
                case "drag" when screen.Image != null && (screen.Page == null || screen.Location != null || turnGesture) && plan.Actions.Length == 1 &&
                    s.Mouse is "left" or "middle" && s.X is >= 0 and <= 1000 && s.Y is >= 0 and <= 1000 &&
                    s.EndX is >= 0 and <= 1000 && s.EndY is >= 0 and <= 1000 && (s.Points==null ? s.X != s.EndX || s.Y != s.EndY : !turnGesture && screen.Page==null && !screen.InPopup && WindowImage.ValidStroke(s)) &&
                    s.Text is { Length: > 0 and <= 100 } && !s.Text.Any(char.IsControl): break;
                case "timed" when plan.Actions.Length == 1 && screen.Page == null &&
                    TimedControl.StopLabel(screen.Get(s.Id)) != null: break;
                case "wait" when plan.Actions.Length == 1 && s.WaitFor is null or {Valid:true}: break;
                case "maximize" or "restore" when plan.Actions.Length == 1: break;
                case "minimize" when plan.Actions.Length == 1 && plan.Finish: break;
                case "switch" when plan.Actions.Length == 1 && s.Text is { Length: > 0 and <= 64 }: break;
                case "type" when plan.Actions.Length == 1 && screen.Get(s.Id).EmbeddedSearch && !s.Append &&
                    (string.IsNullOrEmpty(s.Chat) || s.Chat == "navigate" && message != null &&
                        message.To.Equals(s.Text, StringComparison.OrdinalIgnoreCase)) &&
                    s.Text is { Length: > 0 and <= 200 } && !s.Text.Any(char.IsControl):
                    break;
                case "search" when plan.Actions.Length == 1 && (screen.Get(s.Id).Editable || screen.Get(s.Id).EmbeddedSearch) &&
                    (screen.Page != null || screen.Get(s.Id).SearchField) &&
                    s.Text is { Length: > 0 and <= 200 } && !s.Text.Any(char.IsControl):
                    break;
                case "point" when screen.Image != null && plan.Actions.Length == 1 && s.X is >= 0 and <= 1000 && s.Y is >= 0 and <= 1000 && s.Text is { Length: <= 100 } && !s.Text.Any(char.IsControl): break;
                case "type" when screen.Get(s.Id).Editable && s.Text is { Length: > 0 and <= 4096 } &&
                    !s.Text.Any(c => char.IsControl(c) && c != '\n' && c != '\r' && !(c == '\t' && screen.Page != null)):
                    break;
                case "key" when EditingChord(s.Key) && screen.Page == null && screen.Image != null &&
                    plan.Actions.Length == 1 && !screen.InMenu && !screen.InPopup &&
                    screen.Items.All(c => !c.Focused || !c.Editable): break;
                case "key" when s.Key != null && Keys.ContainsKey(s.Key) &&
                    (!MenuKey(s) || !plan.Finish && plan.Actions.Length == 1 && screen.Page == null &&
                        screen.Get(s.Id) is { Focused: true, Editable: false }) &&
                    (!Keypad(s) || plan.Actions.Length == 1 && screen.Image != null && screen.Page == null):
                    if (s.Key.Equals("enter", StringComparison.OrdinalIgnoreCase) &&
                        screen.Interaction is { SelectionOnly: true, CurrentId: int selectedId })
                        screen.Get(selectedId);
                    break;
                default: throw new InvalidPlanException();
            }
        }
    }
    sealed class InvalidPlanException() : InvalidOperationException("重新规划后仍无法执行该动作，已停在当前界面。");
    static bool Keypad(Step s) => s.Op == "key" && s.Key?.StartsWith("numpad", StringComparison.OrdinalIgnoreCase) == true;
    static bool MenuKey(Step s) => s.Op == "key" && string.Equals(s.Key, "menu", StringComparison.OrdinalIgnoreCase);

    // Free-form visual descriptions can say “turn off …” using the
    // same verb as “close”. Do not treat a visibility toggle as closing a window.
    internal static bool DescribesToggle(Step s, ControlRef? item) =>
        item?.State is "On" or "Off" || item?.Role == "CheckBox" ||
        s.Op == "point" && Regex.IsMatch(s.Text ?? "", @"可见性|可見性|显示开关|顯示開關|visibility|toggle|switch", RegexOptions.IgnoreCase);

    // A message request does not authorize unrelated side effects.
    internal static bool WithinMessage(DirectMessage message, Step step, string label)
    {
        if (!message.Allows(step, label)) return false;
        if (step.Op == "key") return !MenuKey(step);
        var description = step.Op == "point" ? label + " " + step.Text : label;
        if (step.Chat == "send") description = Regex.Replace(description, @"发送|\bsend\b", "", RegexOptions.IgnoreCase);
        return !Sensitive.IsMatch(description);
    }
    static async Task<T> Read<T>(Func<T> task, CancellationToken ct) => await Task.Run(task, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
    internal static async Task SendText(Target target, ControlRef? item, string text, CancellationToken ct,
        Action<int>? sent = null, EditorSession? editor = null, System.Windows.Automation.AutomationElement? initialFocus = null)
    {
        string value = Normalize(text);
        var verified = initialFocus;
        for (int i = 0; i < value.Length;)
        {
            if (editor != null) await editor.Ensure(value, i);
            else verified = await Read(() => Desktop.CheckKeyboard(target, item, ct, verified), ct);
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
    async Task<ControlRef> Write(Target t, ControlRef c, Step s, string id, bool replaceQuery, CancellationToken ct,
        Action? checkPage, PointerWindow pointer)
    {
        verifiedWrite = false;
        // Preserve document-specific line endings. Text fields and embedded
        // editors use the same probe regardless of the host application.
        bool field = c.Role is "Edit" or "ComboBox" || checkPage != null;
        var before = field ? (await InspectEditor(t, c, checkPage, ct)).Value
            : await Read(() => Desktop.ReadText(c), ct);
        bool replaceBody = !replaceQuery && s.Purpose == "replace";
        bool paste = checkPage != null && !replaceQuery &&
            (c.KeyboardOnly || replaceBody || s.Purpose == "insert" || s.Text.IndexOfAny(['\n', '\t']) >= 0);
        if (replaceBody && (!paste || webWork?.CanReplace != true || s.Append ||
            !MatchesTemplate(before, s.Expected)))
            throw new TargetUnavailableException(UiLang.Pick("原文与模板不符，未覆盖。请重新观察并定位插入位置。", "Template changed. Locate an insertion point instead."));
        if (newBody != null && (id != newBody || !DidWrite && before != ""))
            throw new InvalidOperationException("新文档或正文内容已变化，未写入。");
        if (replaceQuery && before == s.Text)
        {
            // An existing query may have been entered by the user or restored
            // by the app. Submit it without typing a second copy.
            written[id] = s.Text;
            return c;
        }
        if (replaceQuery && before == null)
            throw new InvalidOperationException("无法读取搜索框内容，未改动原文。");
        if ((replaceBody || replaceQuery) && before is { Length: > 0 })
        {
            if (!replaceBody && !c.SearchField && c.Role != "Edit")
                throw new InvalidOperationException("无法核实搜索框，已保留原有内容。");
            await Read(() => Desktop.CheckKeyboard(t, c, ct), ct);
            t.Guard(ct);
            Key("ctrl+a");
            await Task.Delay(65, ct);
            if (await Read(() => Desktop.SelectionIncomplete(c, before), ct))
            {
                await Task.Delay(135, ct);
                if (await Read(() => Desktop.SelectionIncomplete(c, before), ct))
                    throw new InvalidOperationException("旧搜索词未被完整选中，未输入或提交。");
            }
        }
        else if (s.Append)
        {
            await Read(() => { Desktop.CheckKeyboard(t, c, ct); return true; }, ct);
            t.Guard(ct); Key("ctrl+end"); await Task.Delay(60, ct);
        }
        // A remount is recoverable only when the entire resulting prefix can
        // be proven. Preserve unknown selections and unreadable documents.
        var editor = !paste && before != null
            ? await Read(() => new EditorSession(t, c, replaceQuery ? "" : before, checkPage, ct), ct)
            : null;
        if (paste)
        {
            var owner = new System.Windows.Interop.WindowInteropHelper(pointer).EnsureHandle();
            await using var clip = await TemporaryClipboard.Text(owner, s.Text, ct);
            await Read(() =>
            {
                checkPage!();
                Desktop.CheckKeyboard(t, c, ct);
                if (EditorContent.Text(c) != before || replaceBody && Desktop.SelectionIncomplete(c, before!))
                    throw new TargetUnavailableException("正文或选区已变，未粘贴。请重新观察。");
                return true;
            }, ct);
            clip.Check();
            t.Guard(ct);
            writesStarted++;
            Progress = UiLang.Pick(" 已尝试粘贴正文，未重复操作。", " Paste attempted once.");
            PasteShortcut();
            await Task.Delay(230, CancellationToken.None);
        }
        else
        {
            writesStarted++;
            await SendText(t, c, s.Text, ct, i => Progress = UiLang.Pick(
                $" 已派发 {i}/{s.Text.Length} 个字符，请检查输入框。", $" Sent {i}/{s.Text.Length} characters. Check the field."), editor);
        }
        // Wait for the editor's accessibility provider to catch up. Never send the text twice.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(100, ct);
            t.Guard(ct);
            if (editor != null)
            {
                await editor.Ensure(s.Text, s.Text.Length);
                c = editor.Field;
            }
            var after = await Read(() => field ? EditorContent.Text(c) : Desktop.ReadText(c), ct);
            if (after == null)
            {
                if (!replaceQuery && !paste && webWork == null && newBody == null && CalculationReport == null) break;
                if (attempt < 4) continue;
                throw new InvalidOperationException(replaceQuery ? "无法回读搜索词，未按回车。" : "未能回读正文，未重复写入。");
            }
            bool exact = replaceBody || replaceQuery || (s.Append || before == "") && before != null;
            var expected = exact && !replaceQuery && !replaceBody ? before + s.Text : s.Text;
            // EditorContent.Text strips provider paragraph markers. Apply the
            // same normalization to multiline input, never trim indentation.
            if (paste) expected = expected.TrimEnd('\n', '\u200b');
            if (exact ? after == expected : after != before && after.Contains(expected, StringComparison.Ordinal))
            {
                verifiedWrite = !replaceQuery;
                break;
            }
            if (attempt == 4)
            {
                int index = 0;
                while (index < Math.Min(after.Length, expected.Length) && after[index] == expected[index]) index++;
                var detail = exact ? $"期望 {expected.Length} 个字符，读到 {after.Length} 个，首处差异在第 {index + 1} 位。" : "没有读到完整的新增文字。";
                throw new InvalidOperationException("文字已发送，但编辑器回读有差异。" + detail + "未重复输入。");
            }
        }
        DidWrite = true;
        written[id] = replaceQuery ? s.Text : written.GetValueOrDefault(id, "") + s.Text;
        if (editor != null) written[t.Handle + ":" + Identity(c)] = written[id];
        Progress = "";
        return c;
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
            status(UiLang.Pick("正在打开 Windows 计算器", "Opening Windows Calculator"));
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
        CalculationReport = UiLang.Pick($"计算器 · {task.Formula} = {result}", $"Calculator · {task.Formula} = {result}");
        status(CalculationReport);
        await Task.Delay(350, ct);
        if (!selected)
        {
            calc.Guard(ct);
            Switching = true;
            try { await SwitchTo(calc, target, ct); }
            finally { Switching = false; }
        }
        return result;
    }
    async Task<string?> Dispatch(Target target, string goal, Browser? browser, Snapshot view, Step action, List<string> history,
        PointerWindow pointer, PointAttempts? attempts, CancellationToken ct, PointerProgram? program = null,
        Action? validateClick = null)
    {
        HoverInput.CheckTakeover();
        var fromHover = lastHover == (target.Handle, target.Pid, view.Location);
        var followMenu = fromHover && !SystemMouse && browser != null && action.Op == "click";
        var search = action.Op == "search";
        var s = search ? action with { Op = "type", Append = false } : action;
        target.Guard(ct);
        if (Bounds(target.Handle) != view.Bounds) throw new MovedPointException();
        bool visualTarget = s.Op == "point" || s.Id == 0 && s.Op is "rightClick" or "scroll" or "hover";
        var control = s.Op == "key" || visualTarget ? null : view.Get(s.Id);
        if (control?.KeyboardOnly == true && s.Op != "type") throw new TargetUnavailableException("该输入框已聚焦，直接使用 type。");
        var id = s.Op == "type" ? target.Handle + ":" + Identity(control!) : "";
        bool replaceQuery = search || s.Op == "type" && control!.SearchField && !s.Append;
        if (s.Op == "type")
        {
            var previous = written.GetValueOrDefault(id, "");
            if (replaceQuery)
            {
                if (s.Text.Any(char.IsControl)) throw new InvalidPlanException();
                if (previous == s.Text) throw new InvalidOperationException("已输入相同搜索词，未重复输入。");
                s = s with { Text = Normalize(s.Text) };
            }
            else s = s with { Text = Remainder(previous, Normalize(s.Text)), Append = s.Append || previous.Length > 0 };
        }
        if ((search || control?.EmbeddedSearch == true && s.Op == "type") &&
            !QueryMatches(goal, action with { Text = s.Text }, browser == null && control!.SearchField,
                lastQuery is { } q && q.Handle == target.Handle && q.Pid == target.Pid ? q.Query : null))
            throw new QueryMismatchException();
        var label = control == null ? (visualTarget ? s.Text : s.Key) : string.IsNullOrEmpty(control.Name) ? control.Role : control.Name;
        if (s.Op == "click" && Regex.IsMatch(label, @"^(确认(输入)?|确定|提交|发送|OK|Confirm|Submit|Send)$", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(goal, @"确认|确定|提交|发送|\b(ok|confirm|submit|send)\b", RegexOptions.IgnoreCase)
            && !(s.Chat == "send" && DirectMessage.Parse(goal)?.Matches(s) == true && DirectMessage.IsSendLabel(label)))
            throw new InvalidOperationException("指令没有要求确认或提交，已跳过该点击。");
        var msg = UiLang.English ? s.Op switch
        {
            "click" => "Click " + label,
            "setRange" => $"Set {label} to {s.Value}",
            "doubleClick" => "Double-click " + label,
            "hover" => "Hover over " + label,
            "rightClick" => "Right-click " + label,
            "scroll" => $"Scroll {s.Direction} {s.Notches} · {label}",
            "type" when search => $"Search {label} for “{s.Text}” and press Enter",
            "type" => "Type in " + label,
            "point" => $"Click {s.Text} ({s.X / 10.0:0.#}%, {s.Y / 10.0:0.#}%)",
            _ => "Press " + label
        } : s.Op switch
        {
            "click" => "点按 " + label,
            "setRange" => $"把{label}调到 {s.Value}",
            "doubleClick" => "双击 " + label,
            "hover" => "悬停在 " + label,
            "rightClick" => "右键点按 " + label,
            "scroll" => $"在「{label}」向{(s.Direction == "up" ? "上" : "下")}滚动 {s.Notches} 格",
            "type" when search => $"在{label}中搜索「{s.Text}」并按 Enter",
            "type" => "输入到 " + label,
            "point" => $"点按蓝色光标处 {s.Text}（横向 {s.X / 10.0:0.#}% · 纵向 {s.Y / 10.0:0.#}%）",
            _ => "按键 " + label
        };
        var point = visualTarget ? WindowImage.PointFor(view.Bounds, s) : default;
        bool hasFocus = s.Op == "type" && control is { Focused: true } && (control.Editable || control.EmbeddedSearch);
        string? button = null;
        if (visualTarget)
        {
            Avoid?.Invoke(point);
            if (!Hit(target.Handle, point))
            {
                // The top-level WPF window and its compositor backdrop can
                // leave hit testing on different message-loop iterations.
                await Task.Delay(55, ct);
                target.Guard(ct);
                Avoid?.Invoke(point);
                if (!Hit(target.Handle, point)) throw new ObscuredTargetException();
            }
            if (program != null)
            {
                pointer.Place(point);
                var hit=await Read(()=>Desktop.CheckCanvasPixel(target,point,ct,program.Web,program.Document),ct);
                program.Document ??= hit.Document;
                button=hit.Label;
                if (!string.IsNullOrEmpty(button) && IsSensitive(button)) throw new MovedPointException();
            }
            else
            {
                await pointer.Move(point, view.Bounds, ct);
                try { button = await Read(() => Desktop.CheckPixel(target, point, ct), ct); }
                catch (TimeoutException) { throw new InvalidOperationException("检查画面落点归属超时，未发送点击。"); }
            }
            if (s.Adjusted) attempts!.CheckLabel(button);
        }
        else if (control != null && !hasFocus)
        {
            Avoid?.Invoke(control.Rect.Center);
            point = await ControlReader.Locate(target, control, ct);
            // Repositioning a topmost overlay provokes Windows to send a
            // fresh real-pointer move. Keep it still until the submenu click.
            if (!followMenu) await pointer.Move(point, view.Bounds, ct);
        }
        if (s.Button != null && !string.IsNullOrEmpty(button) && s.Button.Name != button &&
            !DirectMessage.SameSubmitLabel(s, s.Button.Name, button))
            throw new TargetUnavailableException("目标按钮上方存在其他控件，未点击。");
        if (s is { Chat: "send", Purpose: "submit" } && !string.IsNullOrWhiteSpace(button) && !DirectMessage.IsSendLabel(button))
            throw new TargetUnavailableException(UiLang.Pick("落点不在发送按钮上，未点击。", "Not over the Send button. No click."));
        if ((BodyClick(s) || PrepareMedia(s)) && !string.IsNullOrWhiteSpace(button))
            throw new TargetUnavailableException(UiLang.Pick("输入区落点是按钮，正在重新定位。", "The composer target is a button. Relocating."));
        if (s is { Op: "point", Chat: "send", Purpose: not "submit" } && DirectMessage.Parse(goal) is { } picker &&
            !picker.CanPick(s, s.Button?.Name ?? button ?? label))
            throw new TargetUnavailableException(UiLang.Pick("内容类别不符，正在重新定位。", "Wrong media category. Relocating."));
        if (s.Op is "click" or "point" or "key" && DirectMessage.Parse(goal) is { } message &&
            !WithinMessage(message, s, s.Button?.Name ?? button ?? label))
            throw new InvalidOperationException("该动作与本次消息指令不符，未执行。");
        popups.CheckParents(target);
        // Never replay a close or continue a stale batch. Its own save dialog
        // can still need a separately verified decision.
        if (s.Op is "click" or "point" or "doubleClick" or "key")
        {
            var focused = s.Op == "key" && s.Key is "enter" or "space" ? view.Items.FirstOrDefault(i => i.Focused) : null;
            if (CloseBudget.IsClose(label) && (Document == null || browser != null || !DescribesToggle(s, control)) || CloseBudget.IsClose(button) || CloseBudget.IsClose(s.Button?.Name) ||
                CloseBudget.IsClose(focused?.Name))
            {
                if (TabCloseRequest.BrowserWindow(target) && browser == null &&
                    !await Read(() => InBrowserDocument(target, control ?? focused, point, s.Op == "key"), ct))
                    throw new InvalidOperationException("未锁定要关闭的标签页，已拦截通用关闭操作。请指定当前、第几个或倒数第几个标签页。");
                if (s.Op == "doubleClick") throw new InvalidOperationException("关闭操作不能双击。");
                Closures.Claim();
                Switching = true;
                popups.BeforeClick(target);
            }
        }
        status($"{Count + 1}  ·  {msg}");
        void Attempted() => Progress = $" 已开始执行「{msg}」，结果未核实，请勿重复。";
        if (s.Op == "hover")
        {
            await PointerWindow.DispatchOnce(target, commit =>
            {
                browser?.Check(target, view, null);
                if (browser != null && control == null) browser.CheckPagePoint(target, point);
                HoverInput.Move(target, control, view, point, SystemMouse, commit, ct).GetAwaiter().GetResult();
            }, TimeSpan.FromSeconds(3), ct);
        }
        else if (s.Op == "point")
        {
            // A painted target can still expose a native editor. Some UI
            // frameworks ignore posted mouse clicks when moving text focus.
            var editor = BodyClick(s) || PrepareMedia(s)
                ? view.Items.Where(i => i.Editable && i.Rect.Contains(point)).OrderBy(i => (long)i.Rect.Width * i.Rect.Height).FirstOrDefault()
                : null;
            if (editor?.SearchField == true)
                throw new ComposerFocusException(UiLang.Pick("落点在搜索框，未输入。", "The target is a search box. Nothing typed."));
            var dab = DrawingResult != null && editor == null && IsCanvasDab(view,s,point);
            if (dab) await DrawingResult!.Before(target,view,s,ct);
            await PointerWindow.DispatchOnce(target, commit =>
            {
                if (FrameWatch.Changed(target, view, s, ct, settle: TurnBased && program==null, program:program))
                    throw new TargetUnavailableException("落点附近画面已变化，未执行点击。");
                validateClick?.Invoke();
                s.Button?.Recheck();
                if (editor != null && editor.Role == "Edit")
                {
                    Desktop.ActAt(target, editor, point, commit, ct);
                    return;
                }
                if (SystemMouse || SystemDragOnly && Drawing && browser==null && editor==null &&
                    button=="" && IsCanvasDab(view,s,point))
                    WindowImage.PointerGesture(target,null,view,s,point,true,commit,Attempted,ct,button);
                else WindowImage.Click(target, view.Bounds, point, ct, button, commit, Attempted, rapid: program!=null);
            }, TimeSpan.FromSeconds(5), ct);
            if (dab) DrawingResult!.Committed(s);
        }
        else if (s.Op is "doubleClick" or "rightClick" or "scroll")
        {
            if (browser != null) await Read(() => { browser.Check(target, view, control); return true; }, ct);
            await PointerWindow.DispatchOnce(target, commit =>
                WindowImage.PointerGesture(target, control, view, s, point, SystemMouse, commit, Attempted, ct),
                TimeSpan.FromSeconds(3), ct);
        }
        else if (followMenu && browser != null &&
            control is { Role: "Button" or "Hyperlink" or "MenuItem", Editable: false, Menu: null })
        {
            // Keep the menu open by moving directly to the new child. Recheck
            // the exact live element after its own hover styles have settled.
            await PointerWindow.DispatchOnce(target, commit =>
            {
                void Verify()
                {
                    browser.Check(target, view, control);
                    try { Desktop.CheckPointerTarget(target, control, point, ct); }
                    catch (System.Windows.Automation.ElementNotAvailableException) { throw new MovedPointException(); }
                }
                Verify();
                WindowImage.Click(target, view.Bounds, point, ct, commit: commit,
                    attempted: Attempted, beforeDown: Verify);
            }, TimeSpan.FromSeconds(3), ct);
            pointer.Place(point);
        }
        else if (s.Op == "setRange")
        {
            await PointerWindow.DispatchOnce(target, commit =>
            {
                browser?.Check(target,view,control);
                Desktop.SetRange(target,control!,point,s.Value!.Value,()=>{commit(); Attempted();},ct);
            }, TimeSpan.FromSeconds(4), ct);
        }
        else if (s.Op == "type" && control?.EmbeddedSearch == true)
        {
            if (!hasFocus)
                await pointer.Click(target, control, ct, point, Attempted, null,
                    () => status(UiLang.Pick("正在定位搜索框", "Locating search field")));
            await WriteQuery(target, control.Legacy!, s.Text, id, search, ct);
            if (search) msg = UiLang.Pick("已提交搜索", "Search submitted");
        }
        else if (control != null)
        {
            // A visual click can focus an editor with unreliable hit testing.
            if (hasFocus) await Read(() => { browser?.Check(target, view, control); return Desktop.CheckKeyboard(target, control, ct); }, ct);
            else await pointer.Click(target, control, ct, point, Attempted,
                () => { browser?.Check(target, view, control); validateClick?.Invoke(); },
                () => status(UiLang.Pick("控件移动了，正在重新定位…", "Relocating a control…")));
            if (s.Op == "type" && s.Chat == "compose")
            {
                if (DirectMessage.Parse(goal) is not { Kind: "text" } request || !request.Matches(s) || control.SearchField || search)
                    throw new InvalidPlanException();
                await Compose(target, request, view, control, null, s.Text, browser, ct);
            }
            else if (s.Op == "type")
            {
                var writtenField = await Write(target, control, s, id, replaceQuery, ct,
                    browser == null ? null : () => browser.Check(target, view, control), pointer);
                if (search)
                {
                    await Read(() =>
                    {
                        browser?.Check(target, view, writtenField);
                        if (EditorContent.Text(writtenField) != s.Text)
                            throw new InvalidOperationException(UiLang.Pick("搜索词已改变，未提交。", "Search text changed. Nothing submitted."));
                        return Desktop.CheckKeyboard(target, writtenField, ct);
                    }, ct);
                    target.Guard(ct); Key("enter");
                    msg = UiLang.Pick("已提交搜索", "Search submitted");
                }
            }
        }
        else if (s.Op == "key" && EditingChord(s.Key))
        {
            if (browser != null || TabCloseRequest.BrowserWindow(target) || DirectMessage.Parse(goal) != null)
                throw new InvalidPlanException();
            await EnsureKeyboard(target, ct);
            target.Guard(ct);
            Attempted();
            PressEditingChord(s.Key);
        }
        else if (Keypad(s))
        {
            Pt? hover = null;
            if (SystemMouse && s.X is >= 0 and <= 1000 && s.Y is >= 0 and <= 1000)
            {
                hover = WindowImage.PointFor(view.Bounds, s);
                Avoid?.Invoke(hover.Value);
                await pointer.Move(hover.Value, view.Bounds, ct);
                await Read(() => Desktop.CheckPixel(target, hover.Value, ct), ct);
            }
            await WindowImage.CanvasKey(target, view.Bounds, s.Key, hover, ct);
        }
        else
        {
            if (MenuKey(s))
                await Read(() => { Desktop.CheckMenuFocus(target, view.Get(s.Id), ct); return true; }, ct);
            else if (s.Key.Equals("enter", StringComparison.OrdinalIgnoreCase) &&
                view.Interaction is { SelectionOnly: true, CurrentId: int selectedId })
                await Read(() => { Desktop.CheckItemFocus(target, view.Get(selectedId), ct); return true; }, ct);
            else await EnsureKeyboard(target, ct, canvas: TurnBased);
            target.Guard(ct); Key(s.Key);
        }
        lastHover = s.Op == "hover" ? (target.Handle, target.Pid, view.Location) : null;
        if (search) lastQuery = (target.Handle, target.Pid, s.Text);
        Count++;
        Progress = "";
        history.Add(msg + (control?.Function is { } hint ? $"（{hint}）" : "") +
            (s.Op == "type" ? " 已输入：" + s.Text : "") +
            (replaceQuery && !search && string.IsNullOrEmpty(s.Chat)
                ? " 只填入了搜索框，尚未按 Enter。若需要查询且仍无结果，请在焦点未变时按一次 Enter，不要重填、反复等待或重新打开入口。" : ""));
        Dispatched.Add(history[^1]);
        return button;
    }

    static string Signature(Snapshot view) => string.Join("|", view.Items.Select(x =>
        $"{x.Role}:{x.Name}:{x.Function}:{x.State}:{x.Link}:{x.Rect.Center}:{x.Focused}:{x.Selected}:{x.Range}"))
        + "|" + string.Join("|", view.ScrollAreas);
    async Task<Snapshot> Observe(Target t, Browser? browser, bool media, Snapshot? last, bool expectChange, CancellationToken ct,
        bool afterSearch = false)
    {
        // The desktop already waited for the click and any popup handoff.
        // Don't poll an unchanged accessibility tree for seconds on a painted UI.
        var fastDesktop = browser == null && autoVision;
        var linksUntil = afterSearch && browser != null && last?.Items.Any(i => i.Role == "Hyperlink") == true
            ? Environment.TickCount64 + 650 : 0;
        var until = Environment.TickCount64 + (expectChange ? fastDesktop ? 280 : 3500 : 1800);
        Snapshot? current = null;
        while (true)
        {
            t.Guard(ct);
            try
            {
                if (browser == null && MenuOf(t) is var native && native != 0)
                {
                    var commands = await Task.Run(() => Desktop.NativeCommands(t,native,autoVision,ct),ct)
                        .WaitAsync(TimeSpan.FromSeconds(3),ct);
                    if (commands != null) return commands;
                    if (MenuOf(t) == native) throw new InvalidOperationException(UiLang.Pick("菜单仍在前台，无法核实菜单项。","Could not identify commands in the active menu."));
                    continue;
                }
                var surface = popups.NewOwnedSurface;
                if (browser == null && surface != 0 && IsWindowVisible(surface) &&
                    await Read(() => Desktop.OwnedMenu(t, surface, ct), ct) is { } menu) return menu;
                current = browser == null ? await Controls.Observe(t, autoVision, status, ct) :
                    await Read(() => browser.Inspect(t, ct, false, media), ct);
                if (afterSearch && Controls.UsesLegacy(t) && !current.Loading && current.Items.Count == 0)
                {
                    // A navigation can temporarily detach the document. Allow
                    // one local re-read before incurring an image round trip.
                    await Task.Delay(215, ct);
                    current = await Controls.Observe(t, autoVision, status, ct);
                }
                if (current.Loading || Controls.UsesImages(t)) break;
                if (autoVision && browser == null && (!expectChange || last == null) && current.Items.Count == 0) break;
                if (last is { Image: not null } && !expectChange) break;
                // A transient empty result list is common during client-side navigation.
                bool loading = Environment.TickCount64 < linksUntil && !current.Items.Any(i => i.Role == "Hyperlink");
                if (!loading && current.Items.Count > 0 && (!expectChange || last == null || current.Location != last.Location ||
                    Signature(current) != Signature(last))) break;
            }
            catch (System.Windows.Automation.ElementNotAvailableException) { current = null; }
            if (Environment.TickCount64 >= until) break;
            await Task.Delay(fastDesktop ? 90 : 210, ct);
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
        return current;
    }

    async Task<Snapshot> WithImage(Target t, Browser? browser, Snapshot controls, bool media, CancellationToken ct,
        bool detail = false, bool extendCheck = true)
    {
        if (!autoVision) throw new InvalidOperationException("仅凭控件无法定位目标。设置中已关闭自动视觉，未发送截图。");
        status(UiLang.Pick($"自动看图 · {t.AppLabel} · 仅目标窗口", $"Vision · {t.AppLabel} · Target window only"));
        // Browser observations still require a fresh origin and document check.
        var snapshot = browser == null ? await Controls.WithImage(t, controls, ct, detail, status, extendCheck, labels: Document != null || controls.Items.Count == 0) :
            await Read(() => browser.Inspect(t, ct, true, media), ct);
        t.Guard(ct);
        if (browser != null && !Browser.SamePage(controls, snapshot))
            throw new System.Windows.Automation.ElementNotAvailableException("页面正在切换，已丢弃旧画面。");
        if (controls.Page?.Playing == true && snapshot.Page != null)
            snapshot = snapshot with { Page = snapshot.Page with { Playing = true } };
        if (browser == null && snapshot.Header is { } header)
        {
            try
            {
                var captions = await Task.Run(() => CommandLabels.Decode(header,snapshot.Bounds.Height,ct),ct).WaitAsync(TimeSpan.FromMilliseconds(900),ct);
                snapshot = snapshot with { Header = null, Captions = captions.OrderBy(l=>l.Y/8).ThenBy(l=>l.X).Take(40).ToArray() };
            }
            catch (Exception e) when (e is TimeoutException or ArgumentException or System.Runtime.InteropServices.COMException or System.IO.IOException) { }
        }
        VisualRounds++;
        return snapshot;
    }

    async Task MaximizeWindow(Target target, CancellationToken ct)
    {
        target.Guard(ct);
        if (IsZoomed(target.Handle)) return;
        if (!await ExpandIfPossible(target, Bounds(target.Handle), ct) || !IsZoomed(target.Handle))
            throw new InvalidOperationException("当前窗口无法最大化，未切换全屏。");
        Count++;
        Dispatched.Add("已最大化窗口");
        MadeProgress();
    }

    static async Task<bool> ExpandIfPossible(Target t, Box original, CancellationToken ct)
    {
        t.Guard(ct);
        const int WS_MAXIMIZEBOX = 0x10000, WS_CHILD = 0x40000000, SW_MAXIMIZE = 3;
        var h = t.Handle;
        if (Bounds(h) != original || IsZoomed(h) || GetWindow(h, 4) != 0 ||
            (GetWindowLongW(h, -16) & (WS_MAXIMIZEBOX | WS_CHILD)) != WS_MAXIMIZEBOX ||
            !ShowWindowAsync(h, SW_MAXIMIZE)) return false;
        Box previous = original;
        int stable = 0;
        for (int i = 0; i < 24; i++)
        {
            await Task.Delay(50, ct);
            t.Guard(ct);
            var box = Bounds(h);
            stable = IsZoomed(h) && box != original && box == previous ? stable + 1 : 0;
            if (stable >= 3) return true;
            previous = box;
        }
        throw new InvalidOperationException("窗口未完成最大化，已丢弃原落点。");
    }

    public async Task Run(Target target, string goal, CancellationToken ct, Browser? browser = null, AppOption? opened = null,
        TabCloseRequest? tabClose = null, TaskStage[]? stages = null)
    {
        routine=null;
        satisfiedState=null;
        ResultObserved=false;
        HashSet<nint> expansionAttempts = [];
        nint deferredImage = 0;
        int imageTimeouts = 0;
        bool tryNewControls = false;
        List<string> history = [];
        var execution=new ExecutionLoop();
        MoveIntent? proposed=null;
        bool verifyAfterInput=false;
        boundApplication = opened == null ? null : (target.Handle, target.Pid, opened.Name);
        if (opened != null)
            history.Add($"已定位并激活目标应用「{opened.Name}」，来源「{opened.Source}」，对应当前进程 {target.Process}。可用控件已出现时直接继续，仅有明确加载迹象时等待，不要重复打开或切回启动器。");
        var message = DirectMessage.Parse(goal);
        Snapshot? conversation = null;
        int composerMisses = 0;
        int composerMissAt = -1;
        int messageRepairs = 0;
        bool locateComposer = false;
        bool preparedMedia = false;
        bool detail = false;
        using var hoverSession = HoverInput.BeginSession();
        var pointer = SharedPointer ?? new PointerWindow { Avoid = Avoid };
        var first = target;
        var firstBrowser = browser;
        Snapshot? last = null;
        bool expectChange = false;
        bool needImage = autoVision && browser == null && VisualFirst;
        bool initialObservation = true;
        int menuBacktracks = 0;
        List<ControlRef> failed = [];
        Step? lastPoint = null;
        FrameWatch.Sample? beforeDab = null;
        PointAttempts? attempts = null;
        VisualChanges? pendingChanges = null;
        VisualChanges? Watch(Snapshot view, string op) =>
            autoVision && message == null ? VisualChanges.Begin(target, view, op) : null;
        async Task Settle(int ms)
        {
            var delay = Task.Delay(ms, ct);
            if (pendingChanges != null) await pendingChanges.SampleDuring(delay, ct);
            await delay;
        }
        bool requestedCorrection = false;
        var allowReaim = message == null && !PointAttempts.SingleAttempt(goal);
        bool repairing = false;
        int missingAtStep = -1, missingRetries = 0;
        VisualCounter? baseline = null;
        int unreadable = 0;
        bool media = Regex.IsMatch(goal, "播放|看视频|play video", RegexOptions.IgnoreCase);
        int stalls = 0;
        int RecoveryLevel()
        {
            var retries = Math.Max(execution.Replans,Math.Max(stalls, Math.Max(failed.Count, messageRepairs)));
            if (missingAtStep == Count) retries = Math.Max(retries, missingRetries);
            if (composerMissAt == Count) retries = Math.Max(retries, composerMisses);
            return repairing ? Math.Max(1, retries) : retries;
        }
        bool timedCompleted = false;
        string? beforeGesture = null;
        List<Step> attemptedGestures = [];
        List<Step> recentStrokes = [];
        void RememberMark(Step mark)
        {
            recentStrokes.Add(mark with { NextStroke=null });
            if (recentStrokes.Count>24) recentStrokes.RemoveAt(0);
        }
        StrokeContinuation? pendingStroke = null;
        string? previousAction = null;
        Interaction? pendingInteraction = null;
        var trials = new InputTrials();
        HashSet<(nint Window, string Role, string Name, string? Owner, Box Area)> activated = [];
        // Animated counters and a changed label defeat a full-frame equality
        // check. Remember each start/stop transition across intervening steps.
        HashSet<(nint Window, string? Owner, string Key, string Label)> transitions = [];
        bool redirectedTransition = false;
        MadeProgress();
        bool starting = browser == null && (opened is { Source: not "运行中" } || JustStarted(target));
        long startupUntil = starting ? Environment.TickCount64 + 10000 : 0;
        long retryAfter = 0;
        try
        {
            pointer.Begin(target);
            if (target.Shell is { } shell)
            {
                if (browser != null || CloseWindow || stages != null || tabClose != null || Document != null || message != null)
                    throw new InvalidPlanException();
                await OperateShell(target, shell, goal, pointer, ct);
                return;
            }
            if (browser == null && !CloseWindow && stages == null && message == null && popups.BindExisting(target))
                history.Add("任务开始时已在应用的模态窗口中，按当前可见状态继续。窗口消失后等待返回原窗口，原坐标失效。");
            if (Document is { } source)
            {
                if (browser != null || message != null || stages != null || tabClose != null || NewDocument || CloseWindow ||
                    Image != null || TrackMotion || TurnBased) throw new InvalidPlanException();
                if (popups.InPopup)
                    target = first = await ReturnFromSetup(target,ct);
                target = first = await OpenSource(target,source,ct);
                LoadedFile = source.Remember();
                if (opened != null) boundApplication = (target.Handle, target.Pid, opened.Name);
                history.Add($"已在当前应用打开源文件「{source.Name}」并核实活动文档，原文件没有移动。只继续剩余的编辑目标，不要保存或关闭。");
                if (source.Only) { Outcome = UiLang.Pick("已打开 ", "Opened ") + source.Name; return; }
                starting = false;
                needImage = autoVision;
                MadeProgress();
            }
            if (planner is DeepSeek sender && sender.TakePendingSend(goal) is { } draft)
            {
                if (target.Handle != draft.Window.Handle || target.Pid != draft.Window.Pid)
                    throw new InvalidOperationException(UiLang.Pick("原草稿窗口已变化，未发送。", "The original draft window changed. Nothing sent."));
                ActiveTarget = target;
                await VerifyMessage(draft.Goal, draft.Request, target, browser, pointer, null, draft.Content, ct);
                return;
            }
            if (TurnBased && stages == null && planner is DeepSeek player && message == null &&
                !SensitiveTurnGoal(goal) && !CloseWindow && !NewDocument && Image == null && tabClose == null)
            {
                await PlayTurns(player, target, goal, browser, pointer, ct);
                return;
            }
            if (TrackMotion && stages == null && browser == null && planner is DeepSeek model &&
                message == null && !IsSensitive(goal) &&
                !CloseWindow && !NewDocument && Image == null && autoVision)
            {
                if (await TrackVisualTarget(model, target, goal, pointer, ct)) return;
            }
            if (stages != null)
            {
                await RunTaskStages(target, goal, stages, pointer, browser, ct);
                return;
            }
            if (TaskStage.NeedsSequence(goal) && TabCloseRequest.BrowserWindow(target))
                throw new InvalidOperationException("没有完整识别后续步骤，未执行关闭。");
            tabClose ??= TabCloseRequest.Parse(goal);
            if (tabClose == null && TabCloseRequest.BrowserWindow(target) && TabCloseRequest.MentionsTabClosure(goal))
                tabClose = TabCloseRequest.FromDecision(goal, new Decision("operate", target.Process));
            if (tabClose != null)
            {
                if (Closures.Used) throw new InvalidOperationException("本次任务已执行过关闭操作，未重复关闭。");
                await CloseTabs(target, goal, tabClose, pointer, ct);
                return;
            }
            if (CloseWindow)
            {
                await CloseDesktopWindow(target, goal, pointer, ct);
                return;
            }
            var selected = Calculator.Candidate(target) && await Read(() => Calculator.IsCalculator(target), ct);
            var calculation = browser == null && Document == null ? Calculation.Parse(goal, selected) : null;
            var create = Document == null && browser == null && !TabCloseRequest.BrowserWindow(target) &&
                CreateForWrite(goal, NewDocument, calculation?.WriteBack == true || Image != null);
            string? result = null;
            if (calculation != null)
            {
                if (selected && calculation.WriteBack) throw new InvalidOperationException("未定位到接收结果的编辑器，未输入。");
                result = await Calculate(target, calculation, selected, pointer, ct);
                if (!calculation.WriteBack) return;
                history.Add($"Windows 计算器已核对 {calculation.Formula}，最终数值为 {result}。写入时使用 {{{{result}}}}，不要再计算。");
            }
            Snapshot? prepared = null;
            if (Image != null && (browser != null || TabCloseRequest.BrowserWindow(target)))
                throw new InvalidOperationException("截图只可插入桌面编辑器，未粘贴。");
            if (create)
            {
                (target, prepared) = await PrepareDocument(target, pointer, ct);
                history.Add("已新建并核实空白文档，直接在正文输入所需内容，不要再新建、搜索或切换应用。");
                starting = needImage = false;
                MadeProgress();
            }
            if (Image != null)
            {
                await InsertImage(target, prepared ?? await Read(() => Desktop.Inspect(target, ct), ct), Image, ct);
                return;
            }
            if ((browser != null || TabCloseRequest.BrowserWindow(target)) && planner is IWebRequirements reviewer && message == null)
            {
                status(UiLang.Pick("正在核对网页任务目标…", "Checking the web task…"));
                ModelCalls++;
                var requirements = await reviewer.Requirements(goal, ct);
                if (requirements.Write || requirements.Submit)
                {
                    if (browser == null)
                    {
                        browser = firstBrowser = await Read(() => Browser.Attach(target, ct), ct);
                        starting = false;
                    }
                    webWork = new WebWork(requirements);
                    history.Add($"本次任务必要结果：正文写入={requirements.Write}，最终提交={requirements.Submit}。区分本次动作和页面历史状态。");
                }
            }
            if (browser != null) history.Add("已打开用户指定的网站，浏览器在前台。");
            int incomplete = 0, captureChanges = 0;
            string? pendingMark = null;
            int preparations = 0;
            int skippedSelections = 0;
            followUntil = 0;
            for (int round = 0; ; round++)
            try
            {
                proposed=null;
                verifyAfterInput=false;
                // A controls-only round, privacy failure or target change consumes
                // the opportunity to attach feedback from the previous action.
                var priorChanges = pendingChanges;
                var stroke = pendingStroke;
                pendingStroke = null;
                pendingChanges = null;
                if (webWork is { Submitted: true } submitted)
                {
                    await VerifySubmission(submitted, browser, target, goal, ct);
                    return;
                }
                status(UiLang.Pick($"第 {round + 1} 轮 · 观察 {target.AppLabel}", $"Round {round + 1} · Observing {target.AppLabel}"));
                popups.CheckParents(target);
                var observedAt = Environment.TickCount64;
                var view = prepared ?? await Observe(target, browser, media, last, expectChange && !needImage && lastPoint == null, ct,
                    expectChange && previousAction?.StartsWith("search:") == true);
                prepared = null;
                if (recentStrokes.Count > 0 && (last == null || last.Bounds != view.Bounds || last.Location != view.Location))
                    recentStrokes.Clear();
                ObserveMs += Environment.TickCount64 - observedAt;
                // A registered launcher may have returned an existing host. Its
                // verified search field is already usable. Avoid throwing away
                // this snapshot and walking the entire provider twice more.
                if (starting && !view.Loading && view.Items.Any(c => c.EmbeddedSearch) && !JustStarted(target))
                    starting = false;
                if (starting || view.Loading)
                {
                    await WaitForUi(target, browser, view, ct, startup: starting && !view.Loading);
                    starting = false;
                    round--;
                    continue;
                }
                if (popups.InPopup) view = view with { InPopup = true, PopupRecipient = popups.Recipient };
                if (pendingInteraction != null)
                    view = view with { Interaction = pendingInteraction.Compare(view) };
                trials.Observe(target, view, Signature(view), history);
                target.Guard(ct);
                if (last != null && expectChange)
                {
                    bool changed = last.Location != view.Location || Signature(last) != Signature(view);
                    if (!changed && (lastPoint != null || browser == null && autoVision && pendingInteraction == null && previousAction?.StartsWith("click:") == true))
                    {
                        needImage = true;
                        if (lastPoint?.CanvasDab!=true)
                            history.Add("控件列表未变，请核对新画面和 clickFeedback，避免重复已生效的动作。");
                    }
                    else if (failed.Count == 0)
                        history.Add(changed ? "重新观察到界面已变化，请使用新的控件编号。" : "仍未看到控件变化。不要重复已提交的操作。");
                }
                expectChange = false;
                if (view.InMenu)
                {
                    // The parent capture can omit the popup. Discard pending
                    // coordinates from the previous view and use menu commands.
                    detail = needImage = false;
                    attempts = null;
                    lastPoint = null;
                    failed.Clear();
                    if (last?.InMenu != true) history.Add("已展开菜单，请在当前菜单中查找符合原目标的命令。");
                }
                var inMenu = view.InMenu;
                var recoveringImage = deferredImage == target.Handle;
                if (inMenu || recoveringImage) view = view.WithoutFailed(failed);
                if (inMenu && view.Items.Count == 0)
                    throw new InvalidOperationException(UiLang.Pick("菜单中没有可用选项。", "No available menu items."));
                // A timed-out observation dispatched nothing. Give new controls
                // one turn, then allow a fresh check even if the tree is empty.
                var visibleControls = view.Items.Any(c => c.Legacy != null);
                var controlsOnly = inMenu || recoveringImage && tryNewControls && view.Items.Count > 0;
                tryNewControls = false;
                if (controlsOnly) view = view with { ControlsOnly = true };
                else if (recoveringImage) needImage = true;
                else if (Document != null && autoVision && !popups.InPopup)
                {
                    needImage = true;
                    detail = true;
                }
                else if (visibleControls && initialObservation && !VisualFirst) needImage = false;
                initialObservation = false;
                execution.SelectObservation(autoVision && !controlsOnly && message==null,ref needImage,ref detail);
                Plan plan;
                if (locateComposer && !controlsOnly && !view.InPopup && !view.InMenu && message != null)
                {
                    // A navigation click may have changed both the conversation
                    // and the control IDs. Prefer a fresh, named message field.
                    if (messageRepairs == 0 && composerMisses == 0 && missingAtStep != Count &&
                        MessageEvidence.Selected(view, message) != null &&
                        MessageEvidence.Editor(view) is { } edit && MessageEvidence.NamedComposer(edit))
                        locateComposer = false;
                    else if (autoVision) needImage = true;
                }
                bool focusedInput = Count > 0 && view.Items.Any(i => i.Editable && i.Focused);
                if (calculation is { Tail.Length: 0 } && result != null && !DidWrite && !view.InMenu && BodyOf(view) is { } body)
                    plan = new Plan([new Step("type", body.Id, result, Append: calculation.Append)], true);
                else if (!controlsOnly && (needImage || view.Items.Count == 0 || Controls.UsesImages(target) && !focusedInput && !visibleControls ||
                    autoVision && browser != null && webWork?.NeedsBody == true &&
                        view.Items.Any(i => i.Focused && i.State == "Expanded") ||
                    autoVision && browser == null && view.Items.All(i => !i.Editable &&
                        (string.IsNullOrWhiteSpace(i.Name) || i.Role is "Custom" or "Pane" or "Image"))))
                    plan = new Plan([], false, NeedVision: true);
                else
                {
                    status(UiLang.Pick($"第 {round + 1} 轮 · 模型规划下一步", $"Round {round + 1} · Planning next action"));
                    plan = await PlanNext(goal, target, view with { ReasoningRetries = RecoveryLevel(),
                        Execution=execution.Observe(target,view) }, history, ct);
                }
                needImage = false;
                target.Guard(ct);
                if (view.InMenu && message == null && browser == null && !plan.NeedVision &&
                    plan.Actions is [{ Op: "key", Key: "esc" or "escape" } or { Op: "dismissMenu" }] &&
                    view.Items[0].Menu is { } sheet && MenuOf(target)==sheet.Handle && menuBacktracks < 3)
                {
                    budget.Forecast(plan.StepBudget);
                    target.Guard(ct);
                    if (!DismissMenu(target,sheet.Handle)) throw new ForegroundChangedException();
                    execution.Dispatched(target,view,plan,plan.Actions[0]);
                    Count++;
                    menuBacktracks++;
                    Dispatched.Add(UiLang.Pick("收起菜单","Dismiss menu"));
                    for(int i=0;i<16 && MenuOf(target)==sheet.Handle;i++) await Task.Delay(45,ct);
                    target.Guard(ct);
                    if (MenuOf(target)==sheet.Handle) throw new TargetUnavailableException("菜单尚未收起，未点击其他位置。");
                    history.Add("上一步菜单中只有这些命令：" + string.Join("、",view.Items.Take(8).Select(c=>c.Name)) +
                        "。已收起菜单，未激活命令。根据 captions 改用不同菜单或按钮，不要再点原位置。");
                    previousAction = null;
                    needImage = autoVision;
                    last = null;
                    continue;
                }
                if (view.InMenu && (plan.NeedVision || plan.Actions is [{ Op: not ("click" or "wait" or "hover") }]))
                {
                    if (repairing) throw new InvalidOperationException("未能确定菜单命令，已保留菜单。");
                    repairing = true;
                    history.Add("菜单在独立窗口中，只能从本轮菜单项里按名称选 click，不要使用主窗口坐标。");
                    continue;
                }
                if (plan.NeedVision || plan.Actions is [{ Op: "point" or "drag" } or { Op: "scroll" or "rightClick" or "hover", Id: 0 }] || plan.Actions is [var hotkey] && (Keypad(hotkey) || hotkey.Op == "key" && EditingChord(hotkey.Key)) ||
                    (autoVision && !controlsOnly && waitCount >= 2 && plan.Actions is [{ Op: "wait" }]))
                {
                    if (inMenu) throw new InvalidOperationException("未能确定菜单命令，已保留菜单。");
                    if (plan.NeedVision && plan.Actions is { Length: > 0 })
                        throw new InvalidOperationException("看图请求不能同时执行操作。");
                    var captureAt = Environment.TickCount64;
                    try { last = await WithImage(target, browser, view, media, ct, detail, extendCheck: !recoveringImage); }
                    catch (System.Windows.Automation.ElementNotAvailableException) when (browser != null && !ct.IsCancellationRequested)
                    {
                        CaptureMs += Environment.TickCount64 - captureAt;
                        // No input was attempted. Invalidate only page-local hints.
                        // Preserve completed work, submission checks and no-replay guards.
                        prepared = last = null;
                        pendingInteraction = null;
                        lastPoint = null;
                        attempts = null;
                        beforeGesture = null;
                        failed.Clear();
                        routine = null;
                        needImage = true;
                        if (++captureChanges == 1)
                        {
                            history.Add("网页已更新，上一轮视觉请求未执行动作。按新页面继续剩余任务，不要重做已完成的操作。");
                            status(UiLang.Pick("网页更新中，正在重新观察…", "Page updating. Reading the new view…"));
                        }
                        await Browser.WaitForRefresh(target, captureChanges, ct);
                        continue;
                    }
                    catch (ImageCheckTimeout) when (browser == null)
                    {
                        CaptureMs += Environment.TickCount64 - captureAt;
                        if (deferredImage != target.Handle) imageTimeouts = 0;
                        if (++imageTimeouts > 2)
                            throw new InvalidOperationException(UiLang.Pick("多次检查仍无法确认窗口隐私状态，未发送截图。", "Could not verify the window after retries. No screenshot was sent."));
                        deferredImage = target.Handle;
                        tryNewControls = imageTimeouts == 1;
                        Controls.Reconsider(target);
                        status(UiLang.Pick("未发送截图，正在重新读取控件和输入焦点", "No screenshot sent. Rechecking controls and focus."));
                        history.Add("本轮截图保护检查超时，未发送画面或执行动作。改用新控件和焦点继续，不重复已执行的操作。");
                        // Discard the frame, not the record of prior input.
                        last = null;
                        detail = false;
                        await Task.Delay(100 * imageTimeouts, ct);
                        continue;
                    }
                    deferredImage = 0;
                    captureChanges = 0;
                    imageTimeouts = 0;
                    CaptureMs += Environment.TickCount64 - captureAt;
                    if (last.Loading)
                    {
                        await WaitForUi(target, browser, last, ct);
                        needImage = true;
                        round--;
                        continue;
                    }
                    view = last.WithoutFailed(failed);
                    if (lastPoint is { CanvasDab:true } dab && beforeDab!=null && view.LocalFrame is { } nowFrame &&
                        beforeDab.Width==nowFrame.Width && beforeDab.Height==nowFrame.Height)
                    {
                        if (beforeDab.Differs(nowFrame,dab))
                        {
                            RememberMark(dab);
                            history.Add($"上一笔「{dab.Text}」({dab.X},{dab.Y}) 已造成落点区域颜色变化。对照当前画面，已完成就返回 evidence，否则继续剩余部分。不要重新点击此处。");
                        }
                        else history.Add($"落点 ({dab.X},{dab.Y}) 附近未观察到明显变化，不要假定已生效。按新图检查实际缺口，必要时换工具或改选尚未着色的区域。");
                        beforeDab=null;
                    }
                    if (attempts != null)
                        view = view with { Feedback = attempts.Observe(target, last, Signature(last)) };
                    var unchanged = beforeGesture != null && view.Image == beforeGesture;
                    const string noEffect = "操作后画面未变化，未确认效果。";
                    var hint = SystemMouse ? "请检查画布焦点和快捷键。" : "可在设置开启系统鼠标兼容模式。";
                    if (unchanged)
                    {
                        history.Add(noEffect + "依据当前画面与目标自行判断等待、换手势、调整拖放终点或使用可见的等效入口。不可重放相同操作或假定已完成。");
                        status(UiLang.Pick("画面未变化，正在检查其他操作方式", "Screen unchanged. Checking alternatives."));
                    }
                    else
                    {
                        beforeGesture = null;
                        attemptedGestures.Clear();
                    }
                    var visualRecovery = browser == null && message == null && !view.InMenu && !view.InPopup &&
                        failed.LastOrDefault() is { Editable: false, Menu: null } missed && !IsSensitive(missed.Name);
                    var part = !unchanged && !visualRecovery && !locateComposer && baseline == null &&
                        browser == null && message == null && Drawing && stroke != null && ReferenceEquals(lastPoint, stroke.Previous)
                        ? stroke.Resume(target, view) : null;
                    status(part != null ? UiLang.Pick("继续绘制下一笔", "Drawing the next stroke") :
                        UiLang.Pick($"第 {round + 1} 轮 · 模型正在识别画面", $"Round {round + 1} · Reading screen"));
                    var planned = part != null ? Task.FromResult(new Plan([part],false)) :
                        PlanNext(goal, target, view with { Baseline = baseline, Execution=execution.Observe(target,view),
                        VisualChanges = priorChanges?.Finish(target, view),
                        ReasoningRetries = Math.Max(RecoveryLevel(), unchanged ? Math.Max(1, attemptedGestures.Count) : 0),
                        Drawing = Drawing && preparations < 4, PendingMark = pendingMark,
                        ExportDrawing = DrawingResult != null,
                        RecentStrokes = recentStrokes.Count==0 ? null : recentStrokes.Select(StrokeGeometry.Describe).ToArray(),
                        LastDrag = browser==null && lastPoint is {Op:"drag"} ? lastPoint : null }, history, ct, visualRecovery,
                        locateComposer ? message : null);
                    locateComposer = false;
                    var changed = await FrameWatch.Monitor(target, view, planned, ct);
                    plan = await planned;
                    proposed=plan.Move;
                    if (part==null && !changed && Drawing && browser==null && message==null &&
                        !view.InMenu && !view.InPopup && view.Image!=null &&
                        plan.Actions is [{NextStroke:not null} group])
                    {
                        var fresh=StrokeGeometry.SkipRepeatedPrefix(group,recentStrokes);
                        if (!ReferenceEquals(group,fresh)) plan=plan with { Actions=[fresh], Finish=false };
                    }
                    // Before spending another input on a potentially complete
                    // result, ask a read-only observer. The proposed gesture
                    // still has to pass all normal checks if work remains.
                    if (part == null && !changed && !unchanged && planner is DeepSeek observer && browser == null &&
                        message == null && Document == null && stages == null && !CloseWindow &&
                        baseline == null && failed.Count == 0 && !view.InMenu && !view.InPopup &&
                        !SensitiveTurnGoal(goal) && plan.Actions is [{ Op:"point" or "drag" or "click" }] &&
                        lastPoint != null && (budget.ReviewDue(Count) || recentStrokes.Count > 0 && plan.Actions[0].Op == "point" && !plan.Actions[0].CanvasDab))
                    {
                        status(UiLang.Pick("正在核对目标是否已完成", "Checking the result"));
                        ModelCalls++;
                        var review = observer.ReviewVisiblePlan(goal, view, plan, ct);
                        changed = await FrameWatch.Monitor(target, view, review, ct);
                        plan = await review;
                    }
                    if (unchanged && !plan.NeedVision && !(plan.Finish && plan.Actions is [] && !string.IsNullOrWhiteSpace(plan.Evidence)) &&
                        (plan.Actions is not [var alternate] || alternate == null ||
                        !CanvasAlternative(attemptedGestures, alternate)))
                        throw new ObserveAgain(Obstacle.NoEffect,noEffect + hint);
                    if (plan.NeedVision)
                    {
                        if (detail || plan.Actions is { Length: > 0 })
                            throw new InvalidOperationException("仍无法辨认目标，已停止，未重复点击。");
                        history.Add("已提供目标窗口画面。即将重新观察高清画面，禁止再请求看图，不要重复点按。看不到目标时请说明缺少哪项。");
                        status(UiLang.Pick("正在重新检查高清画面", "Checking the high-resolution view"));
                        detail = needImage = true;
                        continue;
                    }
                    if (changed && (baseline != null || plan.Counter != null ||
                        plan.Actions is [{ Op: "point" or "drag" or "wait" or "scroll" or "rightClick" or "hover" }] || plan.Actions is []))
                    {
                        await WaitForUi(target, browser, view, ct);
                        throw new ObserveAgain(Obstacle.ChangedSurface,"规划期间画面已变化，已丢弃本轮坐标，请依据新画面调整。");
                    }
                    // A new frame can show a fresh target after a completed action.
                    // Test the original stop condition before dispatching more keys.
                    if (browser == null && target == first && message == null && string.IsNullOrEmpty(plan.Problem))
                    {
                        if (baseline == null && plan.Counter is { Label.Length: > 0 and <= 32, Value: not null,
                            Direction: "increase" or "decrease" } initial && plan.Actions is { Length: > 0 })
                            baseline = initial;
                        else if (baseline != null)
                        {
                            target.Guard(ct);
                            if (baseline.Reached(plan.Counter))
                            {
                                Outcome = UiLang.Pick($"画面显示{baseline.Label}从 {baseline.Value} 变为 {plan.Counter!.Value}，已停止。", $"Stopped. {baseline.Label} changed from {baseline.Value} to {plan.Counter!.Value}.");
                                return;
                            }
                            if (plan.Counter?.Value == null || plan.Counter.Label != baseline.Label)
                            {
                                if (++unreadable > 2) throw new InvalidOperationException("无法读清原指标，未继续按键。");
                                detail = needImage = true;
                                continue;
                            }
                            unreadable = 0;
                        }
                    }
                }
                else last = view;
                target.Guard(ct);
                if (plan.Actions == null) throw new InvalidPlanException();
                // Only a fresh, matching observation can confirm a no-input result.
                bool verifiedNoOp=satisfiedState is {} prior && plan is {Actions:[],Finish:true} &&
                    prior==(target.Handle,target.Pid,view.Location,Signature(view));
                satisfiedState=null;
                proposed=plan.Move;
                if (message==null && baseline==null)
                    ExecutionLoop.CheckProposal(plan,execution.Verifying);
                if (baseline != null)
                {
                    if (view.Image == null || target != first)
                        throw new InvalidOperationException("已失去原画面，未继续操作。");
                    if (plan.Actions is [] && string.IsNullOrEmpty(plan.Problem))
                        throw new InvalidOperationException("尚未看到指定数值变化，已停止。");
                    if (plan.Actions is { Length: > 0 } keys &&
                        keys.All(k => k?.Op == "key" && k.Key is "left" or "right" or "up" or "down"))
                    {
                        // A visible change may satisfy the goal after just one key.
                        plan = plan with { Actions = [keys[0]], Finish = false };
                    }
                    needImage = true;
                }
                var evidence = view.Interaction;
                if (plan.Actions is [] && plan.Finish && string.IsNullOrEmpty(plan.Problem) &&
                    (evidence?.DesiredStateReached == false || view.Image == null &&
                     (evidence is { SelectionOnly: true, Purpose: "open" or "play" } ||
                      evidence is { Purpose: "on" or "off", DesiredStateReached: null } &&
                      (evidence.CurrentName == null || evidence.CurrentName == evidence.Target))))
                {
                    history.Add("目前只确认选中或状态尚未达到预期。核实实际结果，必要时换用双击、已聚焦项目的回车或等待；禁止再次切换开关。");
                    plan = new Plan([new Step("wait")], false);
                }
                if (plan.Actions is [] && !plan.Finish && plan.Problem is { } problem &&
                    (Regex.IsMatch(problem, @"正在加载|加载中|未就绪|仍在加载|等待加载|\bloading\b", RegexOptions.IgnoreCase) ||
                     attempts is { Exhausted: false } && Regex.IsMatch(problem, "未响应|没反应|无响应|未生效|无法确认.{0,12}点击")))
                    plan = new Plan([new Step("wait")], false);
                if (attempts != null && !requestedCorrection && view.Feedback?.CanRetry == true &&
                    plan.Actions is [{ Op: "point", Retry: false } again] && attempts.Repeats(again))
                {
                    requestedCorrection = true;
                    detail = needImage = true;
                    status(UiLang.Pick("正在放大核对上次落点", "Rechecking last click at higher zoom"));
                    history.Add("本轮坐标与之前重叠，未点击。检查高清图。若同一目标确实没反应，按 clickFeedback 保留 purpose，返回 retry:true 和可点击范围 region。否则继续下一目标或等待。");
                    continue;
                }
                try
                {
                    if (Document != null && plan.Actions is [] && plan.Finish && string.IsNullOrWhiteSpace(plan.Problem))
                    {
                        if (!Document.InTitle(Title(first.Handle))) throw new ForegroundChangedException();
                        if (Count <= 1 || (view.Image != null && string.IsNullOrWhiteSpace(plan.Evidence)))
                        {
                            if (++incomplete > 2)
                                throw new InvalidOperationException(UiLang.Pick("已打开文档，无法核实后续编辑结果。","Document open. Further edits could not be verified."));
                            history.Add("文件已打开，不能把载入当成完成。实际执行后续目标，完成须在 evidence 中描述看到的具体编辑结果。");
                            needImage = autoVision;
                            continue;
                        }
                    }
                    // Submission classification also resolves control IDs. Keep
                    // all lookups for a proposed batch on the pre-dispatch side.
                    if (webWork != null && string.IsNullOrWhiteSpace(plan.Problem))
                    {
                        bool submitting = plan.Actions.Any(s => s != null && WebWork.IsSubmission(s, view));
                        if (submitting && (!webWork.MaySubmit || plan.Actions.Length != 1) ||
                            webWork.Pending && plan is { Actions.Length: 0, Finish: true })
                        {
                            // A premature finish is a planning miss. Let the common
                            // recovery loop request fresh evidence and reassess it.
                            throw new ObserveAgain(Obstacle.UnverifiedResult,webWork.Reminder,"verify");
                        }
                        if (webWork.Pending || submitting) plan = plan with { Finish = false };
                    }
                    if (plan.Actions is [] && plan.Finish && string.IsNullOrWhiteSpace(plan.Problem) &&
                        (failed.Count != 0 || Count == 0 && browser == null && result == null &&
                            (!verifiedNoOp || string.IsNullOrWhiteSpace(plan.Evidence))))
                        throw new ObserveAgain(Obstacle.InsufficientEvidence,"尚未执行目标动作。核对当前界面和目标，选择有效入口或说明缺少的条件。");
                    if (message != null) plan = NormalizeMessagePlan(goal, message, plan, view);
                    Validate(plan, view, history, message: message);
                    if (newBody != null || result != null) CheckWriteDestination(plan, target, view);
                    if (plan.Actions is [{ Op: "rightClick" or "scroll" }] && message != null)
                        throw new InvalidPlanException();
                    if (plan.Actions is [{ Op: "doubleClick" }] &&
                        (message != null || browser != null || PointAttempts.SingleAttempt(goal) || SendIntent.IsMatch(goal)))
                        throw new InvalidPlanException();
                    if (message != null && plan.Actions is not [{ Op: "wait" or "switch" }])
                    {
                        if (plan.Actions is not [var step] || step.Chat is not ("navigate" or "compose" or "send"))
                            throw new InvalidPlanException();
                        if (step.Chat != "navigate" && string.IsNullOrWhiteSpace(step.Recipient))
                            throw new InvalidPlanException();
                        if (step.Chat != "navigate" && !message.Matches(step))
                            throw new InvalidOperationException($"当前会话与收件人「{message.To}」不一致或无法核实，未发送。");
                        if (preparedMedia && PrepareMedia(step)) throw new InvalidPlanException();
                        var next = PrepareMessage(message, step, view);
                        if (!preparedMedia) next = await PreparePicker(message, next, view, ct);
                        plan = plan with { Actions = [next], Finish = false };
                    }
                }
                catch (MissingControlException ex)
                {
                    if (message==null)
                        throw new ObserveAgain(Obstacle.MissingControl,$"本轮控件 id={ex.Id} 已失效，整批未执行。只用新编号，或选择其他入口。");
                    // A new observation may renumber every item. Never substitute a
                    // guessed ID, replay the batch, or clear prior dispatch evidence.
                    if (missingAtStep != Count) { missingAtStep = Count; missingRetries = 0; }
                    if (++missingRetries > 3) throw;
                    Controls.Reconsider(target);
                    locateComposer = message is { Kind: "text" } && !view.InPopup && !inMenu &&
                        plan.Actions.Any(a => a?.Chat == "compose");
                    needImage = autoVision && !inMenu && (locateComposer || view.Image != null || missingRetries >= 2);
                    history.Add($"上一批引用了当前 controls 中不存在的 id={ex.Id}，整批未执行。此前已执行 {Count} 步，不要重做。" +
                        "只按最新 controls 的角色、名称和焦点重新选择 id，禁止猜编号。只规划剩余目标的下一步。" +
                        (inMenu ? "只选当前菜单项。" : "普通输入用 editable=true，搜索也可用 canSearch=true。目标未出现时可等待界面更新或换用可见入口。"));
                    status(UiLang.Pick("正在重新定位目标控件", "Locating the control again"));
                    await Task.Delay(75 * missingRetries, ct);
                    continue;
                }
                catch (InvalidPlanException) when (message is { Kind: "text" })
                {
                    // No input was dispatched by this proposal. Correct the
                    // destination first, then switch to visual localization.
                    if (++messageRepairs > 2)
                        throw new InvalidOperationException(UiLang.Pick(
                            "未定位到可用的消息输入框，未填写正文。", "Could not locate the message box. No message was typed."));
                    Controls.Reconsider(target);
                    repairing = true;
                    needImage = autoVision && !inMenu;
                    detail = messageRepairs == 2;
                    locateComposer = needImage && !view.InPopup && (Count > 0 ||
                        plan.Actions.Any(a => a?.Chat == "compose") || MessageEvidence.Selected(view, message) != null);
                    history.Add("本轮未输入、未发送。先看当前会话标题。匹配时只填正文，不点发送、不按回车。" +
                        "可编辑的正文框用 type + id + text，否则只用 point + purpose=body + expected=正文。" +
                        "两者都填 chat=compose、recipient=当前会话标题。不匹配时继续 navigate。");
                    status(UiLang.Pick("正在重新定位会话和输入框", "Locating the conversation and message box"));
                    continue;
                }
                catch (InvalidPlanException) when (message==null)
                {
                    throw new ObserveAgain(Obstacle.InvalidAction,"动作或参数不可用，本轮未派发。根据最新界面换用允许的动作，一次只提出一步。");
                }
                catch (InvalidPlanException) when (!repairing)
                {
                    repairing = true;
                    needImage = failed.Count > 0 || view.Image != null;
                    history.Add("本轮未执行。填写 chat 和实际会话名 recipient。表情包要先切换到贴纸图片分类，不选普通 emoji。选择媒体时 chat=send 且 purpose=sticker 或 emoji。文本只需 compose 填写，后续会核对草稿并发送。");
                    status(UiLang.Pick("正在调整操作方式", "Adjusting approach"));
                    continue;
                }
                if (plan.Actions is not [{ Op: "wait" }]) messageRepairs = 0;
                repairing = detail = false;
                if (plan.Actions is [var nextInput] && trials.Blocked(nextInput, view))
                {
                    throw new ObserveAgain(Obstacle.NoEffect,"同一位置的导航未见效果。换区域、菜单、滚轮或键盘等其他方法。",nextInput.Op);
                }
                var scene = HashCode.Combine(target.Handle, view.Location, Signature(view), view.LocalFrame?.ContentKey());
                bool acting = plan.Actions is not [] and not [{ Op: "wait" }];
                if (message==null && baseline==null && !TrackMotion && !TurnBased &&
                    plan.Actions is [var gesture] && execution.Cyclic(target,view,gesture))
                    throw new ObserveAgain(Obstacle.RepeatedInput,
                        "相同目标区域和工具状态下已两次执行此手势，本次跳过。请重新核对整体目标，换方法处理仍缺少的部分。",gesture.Op);
                bool advanced = budget.TrackScene(scene, Count, acting, RenewTimeout);
#if DEVTOOLS
                MotionTrace?.Invoke($"budget used={Count} current={budget.Estimate} estimate={plan.StepBudget} changed={advanced}");
#endif
                budget.Forecast(plan.StepBudget);
                // Late modal recovery is restricted to observation. Never
                // treat a partially delivered key or click as safe to repeat.
                followUntil = 0;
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
                if (plan.Actions is [{ Op: "maximize" or "minimize" or "restore" } window])
                {
                    if (popups.InPopup) throw new InvalidOperationException("弹窗仍在前台，未调整主窗口。");
                    var state = await SetWindowState(target, window.Op, ct);
                    execution.Dispatched(target,view,plan,window);
                    history.Add(state + "，请按最新布局继续剩余目标。");
                    if (plan.Finish) { Outcome = state; return; }
                    last = null;
                    lastPoint = null;
                    needImage = autoVision && view.Image != null;
                    continue;
                }
                if (plan.Actions is [{ Op: "wait" } wait])
                {
                    pendingChanges = Watch(view, "wait");
                    var until = wait.WaitFor is { Valid: true } condition && !condition.Matches(view) ? condition : null;
                    var updated = await WaitForUi(target, browser, view, ct, changes: pendingChanges, until: until);
                    history.Add(until != null
                        ? updated ? "已观察到等待条件或界面切换。按最新界面重新核实目标。" : "本轮未等到目标控件。检查界面、条件和加载状态，不要重复先前动作。"
                        : updated ? "等待期间界面有变化，按最新状态继续未完成的步骤。" : "暂未观察到变化，若仍在加载可继续 wait，勿重放已完成动作。");
                    needImage = failed.Count > 0 || lastPoint != null || view.Image != null;
                    round--;
                    continue;
                }
                if (plan.Actions is [{ Op: "switch" } change])
                {
                    if (resolve == null || view.Image != null || popups.InPopup) throw new InvalidOperationException("看图或操作弹窗时仅限当前应用，未切换应用。");
                    Switching = true;
                    try
                    {
                        var next = await resolve(change, ct);
                        if (next.Handle == target.Handle) throw new InvalidOperationException("目标已经在前台，未重复切换。");
                        if (!target.Active && !next.Active) throw new InvalidOperationException("切换期间前台已改变，已停止。");
                        await SwitchTo(target, next, ct);
                        execution.Dispatched(target,view,plan,change);
                        target = next;
                        browser = target.Handle == first.Handle ? firstBrowser : null;
                    }
                    finally { Switching = false; }
                    Count++;
                    MadeProgress();
                    starting = browser == null && JustStarted(target);
                    startupUntil = starting ? Environment.TickCount64 + 10000 : 0;
                    history.Add("已切换到 " + target.Process);
                    Dispatched.Add(history[^1]);
                    last = null;
                    lastPoint = null;
                    attempts = null;
                    failed.Clear();
                    previousAction = null;
                    pendingInteraction = null;
                    continue;
                }
                if (view.Page != null && plan.Actions.Any(s => s.Op == "key" && s.Key.ToLowerInvariant() is "ctrl+l" or "ctrl+s"))
                    throw new InvalidOperationException("网页任务不能操作地址栏或保存网页。");
                // A model's predicted finish is not proof. Get a fresh
                // observation before accepting completion of a UI gesture.
                verifyAfterInput=message==null && baseline==null &&
                    (planner is IOutcomeReviewer || plan.Move!=null || plan.Actions is [{Op:"setRange"}]) &&
                    ExecutionLoop.NeedsObservation(plan);
                if (verifyAfterInput) plan=plan with {Finish=false};
                foreach (var raw in plan.Actions)
                {
                    var action = await LabelAim.Resolve(view, raw, ct);
                    if (Document != null && !Document.InTitle(Title(first.Handle)))
                        throw new InvalidOperationException(UiLang.Pick("活动文档已切换，未继续编辑。","Active document changed. Editing stopped."));
                    var item = action.Op is "click" or "doubleClick" ? view.Get(action.Id) : null;
                    if (action.Op=="setRange")
                    {
                        if(view.Get(action.Id).Range!.Value==action.Value)
                        {
                            satisfiedState=(target.Handle,target.Pid,view.Location,Signature(view));
                            throw new ObserveAgain(Obstacle.AlreadySelected,"滑块已处于目标值。请核对剩余目标，勿重复设置。",action.Op);
                        }
                        plan=plan with {Finish=false};
                    }
#if DEVTOOLS
                    if (item!=null && MotionTrace!=null)
                        MotionTrace.Invoke($"chosen: {item.Role} #{item.Id} {item.Name} {item.State} group={item.ToolGroup} rect={item.Rect.Center}");
#endif
                    var choice = browser==null && message==null && (Drawing || action.Purpose=="select" ||
                        item?.Role=="RadioButton") ? ToolSelection.At(view,action) : null;
                    if (choice!=null && (view.Image!=null || VisualFirst) &&
                        ToolSelection.AlreadyActive(view,action,choice))
                    {
                        throw new ObserveAgain(Obstacle.AlreadySelected,"此工具已选中。直接在目标区域应用它或改用其他工具，勿重复选择。",action.Op);
                    }
                    var inspect = browser == null && message == null && item != null &&
                        (action.Op == "doubleClick" || action.Purpose is "on" or "off" or "open" or "play" ||
                         item.CanActivate && allowReaim || item.State is "On" or "Off");
                    if (action.Op == "doubleClick" && item != null &&
                        activated.Contains((target.Handle, item.Role, item.Name, item.Owner, item.Rect)))
                        throw new ObserveAgain(Obstacle.RepeatedInput,"该项目已双击。检查结果或等待，不要重复打开。",action.Op);
                    if (inspect && action.Purpose == null && choice!=null && ToolSelection.IsChoice(view,choice))
                        action = action with { Purpose = "select" };
                    if (inspect && action.Purpose == null && item!.State is "On" or "Off")
                        action = action with { Purpose = item.State == "On" ? "off" : "on" };
                    if (item != null && action.Purpose is "on" or "off" &&
                        string.Equals(item.State, action.Purpose, StringComparison.OrdinalIgnoreCase))
                    {
                        history.Add("该控件已达到目标状态，未再次切换。");
                        if (plan.Finish) { Outcome = UiLang.Pick("已核实目标状态，无需再次切换。", "Verified the requested state. No further toggle needed."); return; }
                        break;
                    }
                    if (item != null && evidence is { Purpose: "on" or "off" } && item.Id == evidence.CurrentId)
                    {
                        if (++skippedSelections>3) throw new InvalidOperationException("已操作该开关一次，未重复切换。");
                        history.Add($"已点过「{item.Name}」，当前状态 {item.State ?? "未知"}。未重新切换，请核对结果后直接继续其他步骤。");
                        expectChange = true;
                        needImage = autoVision;
                        break;
                    }
                    if (action.Op == "drag")
                    {
                        // DispatchDrag validates the proposed mark before
                        // mouse-down. A rejected description may be replanned
                        // without cancelling a drawing or allowing that drag.
                        if (message != null || !Drawing && Sensitive.IsMatch(action.Text) || SendIntent.IsMatch(goal))
                            throw new InvalidOperationException("该目标不支持画布拖动。");
                        if (lastPoint is { Op: "drag" } && SameTurnGesture(action, lastPoint) ||
                            action.Points!=null && recentStrokes.Any(s=>SameTurnGesture(action,s)))
                        {
                            throw new ObserveAgain(Obstacle.RepeatedInput,action.Points!=null
                                ? $"重复笔画已跳过：{StrokeGeometry.Describe(action)}。不要再从这里起笔，只画缺失的其他部位。细线看不清时换更粗且颜色有反差的画笔。若各个部分都已出现，立即返回 complete 和 evidence。"
                                : "重复拖动未执行。检查工具、起点和目标，改用其他方法。",action.Op);
                        }
                        try { await DispatchDrag(target, view, action, history, pointer, ct, browser); }
                        catch (TargetUnavailableException ex) when (Progress.Length == 0)
                        {
                            throw new ObserveAgain(Obstacle.UnavailableTarget,"尚未按下鼠标。"+ex.Message,action.Op);
                        }
                        finally { Reveal?.Invoke(); }
                        execution.Dispatched(target,view,plan,action,verifyAfterInput);
                        previousAction = null;
                        pendingInteraction = null;
                        failed.Clear();
                        stalls = 0;
                        beforeGesture = view.Image;
                        attemptedGestures.Add(action);
                        if (action.Points!=null || Drawing && action.Mouse=="left")
                        {
                            if (action.NextStroke != null) pendingStroke = new(target, view, action);
                            RememberMark(action);
                        }
                        else recentStrokes.Clear();
                        lastPoint = action;
                        attempts = null;
                        needImage = expectChange = true;
                        skippedSelections = preparations = 0;
                        pendingMark = null;
                        pendingChanges = Watch(view, action.Op);
                        await Settle(180);
                        break;
                    }
                    if (action.Op == "timed")
                    {
                        var button = view.Get(action.Id);
                        if (browser != null || message != null ||
                            TimedControl.Seconds(goal) is not int seconds ||
                            Sensitive.IsMatch(button.Name) || SendIntent.IsMatch(goal) ||
                            Regex.IsMatch(button.Name, "直播|推流|广播|stream|broadcast", RegexOptions.IgnoreCase))
                            throw new InvalidOperationException("无法核实此定时操作，未启动。");
                        if (timedCompleted)
                            throw new InvalidOperationException("已执行过一次定时操作，未重复启动。");
                        popups.CheckParents(target);
                        Avoid?.Invoke(button.Rect.Center);
                        Progress = $" 已尝试「{button.Name}」，请核实状态，不要重复启动。";
                        await TimedControl.Run(target, button, seconds, pointer, status, () => Count++, ct);
                        Reveal?.Invoke();
                        Progress = "";
                        timedCompleted = true;
                        MadeProgress();
                        history.Add($"已完成定时操作 · {button.Name}，{seconds} 秒后停止，按钮已复原。");
                        Dispatched.Add(history[^1]);
                        if (plan.Finish) { Outcome = history[^1]; return; }
                        last = null;
                        lastPoint = null;
                        attempts = null;
                        failed.Clear();
                        previousAction = null;
                        break;
                    }
                    if (action.Op == "click" && TimedControl.StopLabel(view.Get(action.Id)) != null &&
                        TimedControl.Seconds(goal) != null && browser == null)
                        throw new InvalidOperationException("定时任务缺少停止计划，未点击开始。");
                    if (result != null && raw.Op == "type" && !DidWrite)
                    {
                        var content = raw.Text.Replace("{{result}}", result);
                        if (!Regex.IsMatch(content, @"(?<![\d.])" + Regex.Escape(result) + @"(?!\d)") || content.Length > 1500)
                            throw new InvalidOperationException($"写入计划未包含核对后的结果 {result}，未写入。");
                        action = raw with { Text = content };
                    }
                    var fingerprint = $"{action.Op}:{action.Id}:{action.Key}:{action.Text}:{action.Value}:{view.Location}:{Signature(view)}";
                    bool repeatPoint = attempts?.Repeats(action) == true;
                    if (repeatPoint && attempts is { Exhausted: false } && !attempts.CanAdjust(view, action) ||
                        action.Op is "click" or "setRange" && fingerprint == previousAction)
                    {
                        await WaitForUi(target, browser, view, ct);
                        throw new ObserveAgain(Obstacle.RepeatedInput,"未重复点击。先核对结果，仍在加载可等待。若未生效，请寻找其他入口。",action.Op);
                    }
                    if (repeatPoint && attempts != null)
                    {
                        int remaining = (int)(retryAfter - Environment.TickCount64);
                        if (!attempts.Exhausted && remaining > 0 && await WaitForUi(target, browser, view, ct, graceMs: remaining))
                        {
                            history.Add("点击后界面延迟响应，未再次点击。请核对最新状态再继续。");
                            needImage = expectChange = true;
                            round--;
                            break;
                        }
                        action = attempts.Adjust(view, action);
                        status(UiLang.Pick($"目标未响应，正在尝试第 {view.Feedback!.Tried.Length + 1} 个落点", $"No response. Trying position {view.Feedback!.Tried.Length + 1}"));
                    }
                    else if (action.Retry || lastPoint != null && SamePoint(action, lastPoint))
                        throw new ObserveAgain(Obstacle.RepeatedInput,"已尝试该位置。核对效果，继续缺少的部分，勿再次点击。",action.Op);
                    if ((action.Op is "search" or "click" || MenuKey(action)) && fingerprint == previousAction)
                        throw new InvalidOperationException("界面未变化，已拦截重复点按或提交。");
                    if (browser != null) await Read(() => { browser.Check(target, view, null); return true; }, ct);
                    var alreadyClosed = Closures.Used;
                    var priorCount = Count;
                    var priorWrites = writesStarted;
                    bool transition = action.Op == "click" && item != null &&
                        (PairedControl.CanStart(item) || PairedControl.IsStop(item));
                    var transitionKey = (target.Handle, item?.Owner, item?.ProviderId is { Length: > 0 } provider
                        ? provider : item?.Rect.Center.ToString() ?? "", item?.Name ?? "");
                    if (transition && transitions.Contains(transitionKey))
                    {
                        if (redirectedTransition)
                            throw new InvalidOperationException(UiLang.Pick("已执行过该状态切换，未再次触发。", "This transition already ran. No repeat click."));
                        redirectedTransition = true;
                        history.Add("同一控件的这一状态切换已经派发，不可再次启动或停止。核实当前状态，继续其他尚未完成的目标。");
                        expectChange = true;
                        break;
                    }
                    try
                    {
                        if (message != null && action.Chat is "compose" or "send" &&
                            !view.InPopup && MessageEvidence.ConflictingRecipient(view, message))
                            throw new ComposerFocusException(UiLang.Pick("列表中选中的会话与收件人不符。", "A different conversation is selected."));
                        bool verifyPoint = allowReaim && PointAttempts.Eligible(action);
                        bool dialogKey = browser == null && message == null && action.Op == "key" && plan.Actions.Length == 1 &&
                            (action.Key.StartsWith("ctrl+", StringComparison.OrdinalIgnoreCase) || popups.InPopup && action.Key=="enter");
                        if (Document != null || verifyPoint || inspect || action.Op is "scroll" or "rightClick" or "hover")
                            plan = plan with { Finish = false };
                        var follow = (!plan.Finish || popups.InPopup) && browser == null &&
                            (action.Op is "click" or "point" or "doubleClick" or "rightClick" or "hover" || dialogKey || MenuKey(action));
                        if (follow)
                        {
                            popups.BeforeClick(target);
                            Switching = true;
                        }
                        if (webWork != null && browser != null && WebWork.IsSubmission(action, view))
                            webWork.BeforeSubmit = await Read(() => browser.VisibleLabels(target, view, ct), ct);
                        var button = await Dispatch(target, goal, browser, view, action, history, pointer, attempts, ct);
                        routine?.Sent(action);
                        execution.Dispatched(target,view,plan,action,verifyAfterInput);
                        skippedSelections = 0;
                        if (plan.Preparing!=null)
                        {
                            pendingMark=plan.Preparing;
                            preparations++;
                            history.Add($"上一步只准备了「{item?.Name}」，尚未在画布应用。下一笔目标「{pendingMark}」，核对选中状态后直接落笔。");
                        }
                        else { pendingMark=null; preparations=0; }
                        if (transition) transitions.Add(transitionKey);
                        if (action.Op == "click" && item?.State is "Expanded" or "Collapsed")
                        {
                            history.Add(item.State == "Collapsed"
                                ? "刚才点的是折叠的展开控件。核对是否已展开。保留当前选项时，可点击已展开的入口收起，再继续原目标。"
                                : "刚才点的是已展开的入口。核对是否已收起，继续原目标，不要再打开相同菜单。");
                            if (browser != null) needImage = autoVision;
                        }
                        webWork?.Record(action, view, verifiedWrite, history);
                        if (webWork != null)
                        {
                            incomplete = 0;
                            if (webWork.Submitted)
                            {
                                // Transfer to an observation-only loop, with no
                                // path back to a click, key, or submission.
                                Progress = "";
                                break;
                            }
                            else if (webWork.NeedsBody && browser != null && action.Op == "click" && item?.Role == "Hyperlink")
                                needImage = autoVision;
                        }
                        if (!alreadyClosed && Closures.Used && !(follow && popups.InPopup && !CloseWindow))
                        {
                            if (browser == null && !TabCloseRequest.BrowserWindow(target) && SavePrompt.DiscardRequested(goal))
                                await FinishClose(target, goal, pointer, ct);
                            else Outcome = UiLang.Pick("已派发一次关闭操作，未重复执行。", "Sent one close request. Please verify the result.");
                            return;
                        }
                        trials.Sent(target, view, Signature(view), action);
                        if (action.Op == "doubleClick" && item != null)
                            activated.Add((target.Handle, item.Role, item.Name, item.Owner, item.Rect));
                        pendingInteraction = inspect ? new Interaction(action, item!, view) : null;
                        MadeProgress();
                        var now = Environment.TickCount64;
                        retryAfter = now + (now < startupUntil ? 4800 : action.Adjusted ? 2200 : 1600);
                        if (action.Adjusted) attempts!.Record(action);
                        else attempts = verifyPoint ? new PointAttempts(target, view, action, button, Signature(last ?? view)) : null;
                        requestedCorrection = false;
                        deferredImage = 0;
                        Controls.Reconsider(target);
                        if (message != null && action.Chat == "compose")
                            history.Add("上一步识别到的会话标题：" + message.To);
                        var recipient = action.Chat == "compose" ? message?.To : null;
                        pendingChanges = plan.Finish || plan.Actions.Length != 1 ? null : Watch(view, action.Op);
                        var transitionCheck = follow ? popups.AfterClick(target, ct, recipient) : null;
                        if (pendingChanges != null && transitionCheck != null)
                            await pendingChanges.SampleDuring(transitionCheck, ct);
                        var nextWindow = transitionCheck == null ? null : await transitionCheck;
                        if (!alreadyClosed && Closures.Used && nextWindow == null)
                            throw new InvalidOperationException(UiLang.Pick("已请求关闭弹窗，未确认返回原窗口。","Dialog dismissal not verified."));
                        if (follow && nextWindow == null && message == null)
                        {
                            followFrom = target;
                            followUntil = Environment.TickCount64 + 2500;
                        }
                        if (message != null)
                        {
                            if (action.Chat == "navigate")
                            {
                                conversation = null;
                                preparedMedia = false;
                                locateComposer = message.Kind == "text" && autoVision &&
                                    action.Op is "click" or "point" && item?.SearchField != true;
                            }
                            else if (!view.InPopup)
                            {
                                conversation ??= view;
                                if (message.Kind == "text" && action.Chat == "compose" &&
                                    action.Op is "click" or "point" && !BodyClick(action))
                                    locateComposer = autoVision;
                            }
                            if (PrepareMedia(action) || BodyClick(action))
                            {
                                Switching = false;
                                if (nextWindow != null) throw new InvalidOperationException("输入区所在窗口已改变，未输入。");
                                var box = action.Op == "click" ? view.Get(action.Id) : null;
                                await Compose(target, message, view, box, box == null ? WindowImage.PointFor(view.Bounds, action) : null,
                                    BodyClick(action) ? action.Expected : null, browser, ct);
                                if (writesStarted != priorWrites)
                                {
                                    Count++;
                                    Dispatched.Add(BodyClick(action) ? UiLang.Pick("已输入消息正文", "Entered message body")
                                        : UiLang.Pick("已清理目标会话草稿", "Cleared the target conversation draft"));
                                }
                                if (PrepareMedia(action))
                                {
                                    preparedMedia = true;
                                    conversation = null;
                                    history.Add("已核实目标消息输入区为空，继续选择本次所需的媒体内容，禁止重复 prepare。");
                                    needImage = view.Image != null;
                                    expectChange = false;
                                    break;
                                }
                            }
                            if (action.Chat == "send" || action.Chat == "compose" && action.Op == "type" || BodyClick(action))
                            {
                                if (nextWindow != null) target = ActiveTarget = nextWindow;
                                Switching = false;
                                await VerifyMessage(goal, message, target, browser, pointer, conversation ?? view,
                                    action.Op == "type" ? action.Text : BodyClick(action) ? action.Expected : null, ct);
                                return;
                            }
                        }
                        if (nextWindow != null)
                        {
                            pendingChanges = null;
                            target = ActiveTarget = nextWindow;
                            pendingInteraction = null;
                            history.Add(popups.InPopup ? "已进入上一步打开的弹窗。仅按新窗口的控件和画面继续，旧坐标已失效。" : "弹窗已关闭，已回到原窗口。");
                            status(popups.InPopup ? UiLang.Pick("正在观察应用弹窗", "Checking the app dialog") : UiLang.Pick("已回到原窗口", "Back in the original window"));
                            last = null;
                            lastPoint = null;
                            attempts = null;
                            previousAction = null;
                            failed.Clear();
                            stalls = 0;
                            needImage = autoVision && message == null && view.Image != null && !plan.Finish && (dialogKey || view.InPopup);
                            expectChange = !plan.Finish;
                            if (plan.Finish && action.Op == "point") Outcome = UiLang.Pick("已派发画面点击，弹窗已切换，操作结果尚未核实。", "Clicked. Dialog changed. Result unverified.");
                            break;
                        }
                    }
                    catch (ComposerFocusException ex) when (message != null && writesStarted == priorWrites && ++composerMisses <= 2)
                    {
                        composerMissAt = Count;
                        locateComposer = message.Kind == "text" && autoVision;
                        Progress = "";
                        history.Add(ex.Message + " 没有输入或发送。按新画面重新找会话的消息正文区，避开搜索框和无关编辑区。");
                        status(UiLang.Pick("正在重新定位消息输入区", "Locating the message composer again"));
                        last = null;
                        lastPoint = null;
                        attempts = null;
                        expectChange = false;
                        needImage = autoVision;
                        break;
                    }
                    catch (Exception ex) when (Count == priorCount && Closures.Used == alreadyClosed && writesStarted == priorWrites &&
                        (ex is TargetUnavailableException || action.Op is ("search" or "type") &&
                            ex is FocusPendingException or System.Windows.Automation.ElementNotAvailableException) &&
                        ++stalls <= 2)
                    {
#if DEVTOOLS
                        MotionTrace?.Invoke($"locate {ex.GetType().Name}: {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault()}");
#endif
                        Progress = "";
                        if (ex is OpenFillException)
                        {
                            throw new ObserveAgain(Obstacle.UnavailableTarget,"填色未执行。实测落点与画布外侧连通，不能再点。换工具补齐轮廓，或用要求的颜色直接画出主体和细节。",action.Op);
                        }
                        if (ex is QueryMismatchException)
                        {
                            history.Add("本轮未输入、未提交。先按用户指令中的目标原名搜索。只有原名已经搜过且无结果时，才可用同一对象的官方译名，mention 填原名。");
                            expectChange = needImage = false;
                            break;
                        }
                        if (ex is ObscuredTargetException && !view.InMenu && browser == null &&
                            await Read(() => Desktop.ActiveMenu(target, ct), ct) != null)
                        {
                            history.Add("目标上方已出现操作菜单，原动作没有执行。先处理菜单。");
                            needImage = false;
                            expectChange = true;
                            break;
                        }
                        if (ex is ObscuredTargetException && !view.InMenu && !popups.InPopup && expansionAttempts.Add(target.Handle) &&
                            await ExpandIfPossible(target, view.Bounds, ct))
                        {
                            status(UiLang.Pick("目标被遮挡，已最大化并重新定位", "Maximized to locate hidden target"));
                            history.Add("上一步目标被遮挡，未执行。窗口已最大化，忽略旧编号和坐标，按新布局继续，勿重复已完成的动作。");
                            last = null;
                            failed.Clear();
                            needImage = action.Op == "point";
                            expectChange = true;
                            break;
                        }
                        if (ex is FocusPendingException or System.Windows.Automation.ElementNotAvailableException ||
                            stalls == 1 && ex is (ObscuredTargetException or BeforeClickTimeout or MovedPointException))
                        {
                            // A focus click may have run, but no text or submission.
                            // Re-observe instead of replaying the stale plan.
                            history.Add("界面或焦点正在变化，本步尚未完成。按新控件重新定位，可以换用其他入口，不重做已完成的步骤。");
                            status(UiLang.Pick("界面正在变化，重新定位…", "Refreshing the target…"));
                            last = null;
                            needImage = false;
                            expectChange = true;
                            await Task.Delay(140 * stalls, ct);
                            break;
                        }
                        if (view.InMenu)
                        {
                            history.Add("菜单已变化，尚未点按，重新观察后选择可用命令。");
                            needImage = false;
                            expectChange = true;
                            break;
                        }
                        if (autoVision && action.Id > 0 && action.Op is "click" or "doubleClick" or "rightClick" or "scroll" or "hover" or "type" or "search")
                        {
                            var bad = view.Get(action.Id);
                            failed.Add(bad);
                            if (browser == null && message == null && !bad.Editable) detail = true;
                            history.Add($"控件定位失败：{bad.Role}「{bad.Name}」，{action.Op} 未派发。该控件不可用，独立看图找同一目标，清楚可见才用 point，禁止重复已完成的步骤。");
                        }
                        else history.Add("本动作未派发：" + ex.Message + " 请重新定位，禁止重复已完成的步骤。");
                        needImage = autoVision;
                        status(needImage ? UiLang.Pick("控件无法定位，切换到画面", "Switching to vision") : UiLang.Pick("位置已改变，重新观察目标", "Layout changed. Checking target."));
                        expectChange = true;
                        break;
                    }
                    finally { Switching = false; Reveal?.Invoke(); }
                    previousAction = fingerprint;
                    if (!Keypad(action))
                    {
                        beforeGesture = null;
                        attemptedGestures.Clear();
                    }
                    if (action.Purpose != "select" && !action.CanvasDab) recentStrokes.Clear();
                    lastPoint = action.Op == "point" ? action : null;
                    beforeDab = action.CanvasDab ? view.LocalFrame : null;
                    failed.Clear();
                    stalls = 0;
                    if (action.Op == "key" && (EditingChord(action.Key) ||
                        action.Key == "ctrl+z" && view.Image != null && browser == null))
                    {
                        history.Add("单次快捷键已派发，检查实际界面和图层、选区等反馈；不要重复已生效的操作。");
                        expectChange = needImage = true;
                        await Settle(220);
                        break;
                    }
                    if (action.Op == "hover")
                    {
                        history.Add("刚才仅悬停，没有点击。查看新出现的菜单或按钮，优先操作新目标，不要重复悬停同一位置。" +
                            (SystemMouse ? "" : "如未出现，可能该应用只接受系统鼠标。优先选择等效菜单、键盘或明确的展开按钮。"));
                        expectChange = true;
                        needImage = view.Image != null;
                        if (browser == null) await Settle(120);
                        break;
                    }
                    if (action.Op is "scroll" or "rightClick")
                    {
                        expectChange = true;
                        needImage = action.Op == "scroll" && view.Image != null;
                        if (action.Op == "scroll") await Settle(180);
                        break;
                    }
                    if (browser != null || action.Op is not ("point" or "click")) await Settle(110);
                    if (Keypad(action))
                    {
                        beforeGesture = view.Image;
                        attemptedGestures.Add(action);
                        needImage = expectChange = true;
                        await Settle(190);
                        break;
                    }
                    if ((Document != null || VisualFirst && view.Image != null && browser == null && message == null && !plan.Finish) &&
                        action.Op is "click" or "doubleClick" or "point" or "drag")
                    {
                        needImage = autoVision;
                        expectChange = true;
                        await Settle(220);
                        break;
                    }
                    if (action.Op == "search" || MenuKey(action) || browser != null && (action.Op is "click" or "point" or "key"))
                    {
                        expectChange = true;
                        break;
                    }
                    if (action.Op is "click" or "doubleClick" or "point" or "setRange" && !plan.Finish) { expectChange = true; break; }
                }
                if (webWork?.Submitted == true) continue;
                if (plan.Finish && !expectChange)
                {
                    if (ResultCheck!=null) await execution.Verify(ResultCheck,target,view,plan,ct);
                    if (webWork is { Written: true, Submitted: false })
                        Outcome = UiLang.Pick("已写入并核对正文。", "Editor text verified.");
                    if (plan.Actions is [] && !string.IsNullOrWhiteSpace(plan.Evidence) && message==null && webWork==null &&
                        (Document==null || Document.InTitle(Title(first.Handle))))
                        Outcome = UiLang.Pick("模型观察 · ", "Model observation · ") + plan.Evidence[..Math.Min(180, plan.Evidence.Length)];
                    else if (lastPoint is { Op: "drag" }) Outcome = UiLang.Pick("已拖动，请检查画面效果。", "Dragged. Check the visual result.");
                    else if (lastPoint != null) Outcome = UiLang.Pick("已派发画面点击，应用是否接受该操作尚未核实。", "Clicked. App response unverified.");
                    if (browser != null && media) Outcome = view.Page?.Playing == true ? UiLang.Pick("检测到播放进度正在前进。", "Playback is advancing.") : UiLang.Pick("已操作网页，未能确认播放进度。", "Page interaction complete. Playback unverified.");
                    if (result != null && !DidWrite) throw new InvalidOperationException($"计算结果 {result} 尚未写入。");
                    if (newBody != null && DidWrite) Outcome = (CalculationReport == null ? "" : CalculationReport + "\n") + UiLang.Pick("已写入新文档并核对正文。", "Verified the text in the new document.");
                    ResultObserved=plan.Actions is [] && !string.IsNullOrWhiteSpace(plan.Evidence) && (Count>0 || verifiedNoOp) ||
                        newBody!=null && DidWrite || view.Page?.Playing==true && media;
                    return;
                }
                // A window handoff already waited for stable bounds and focus.
                if (browser != null && last != null) await Task.Delay(expectChange ? 520 : 200, ct);
                else if (last != null && !expectChange) await Task.Delay(90, ct);
            }
            catch (ObserveAgain retry) when (Progress.Length==0 && !ct.IsCancellationRequested)
            {
                if (!execution.TryReplan(retry.Reason,retry.Operation,proposed))
                    throw new InvalidOperationException(UiLang.Pick(
                        "多次重新观察后仍未解决。" + retry.Message,
                        $"Could not make progress after changing approach ({retry.Reason})."), retry);
                target.Guard(ct);
                Controls.Reconsider(target);
                // Invalidate proposals and cached coordinates, never the
                // no-replay guards, pending effects or workflow checkpoint.
                prepared=null;
                pendingStroke=null;
                pendingMark=null;
                preparations=0;
                expectChange=false;
                bool refreshControls = execution.Replans == 1 && (retry.Reason == Obstacle.MissingControl ||
                    retry.Reason == Obstacle.InvalidAction && last?.Image == null && !VisualFirst);
                needImage=satisfiedState==null && autoVision && !refreshControls;
                detail=needImage && execution.Replans>1;
                history.Add(retry.Message);
#if DEVTOOLS
                MotionTrace?.Invoke($"replan {retry.Reason} {retry.Message}");
#endif
                status(UiLang.Pick("正在重新观察，调整操作方式…","Checking the result and adjusting the approach…"));
                await Task.Delay(70*execution.Replans,ct);
            }
            catch (ForegroundChangedException) when (followUntil > Environment.TickCount64 &&
                popups.PendingOwnedDialog(GetForegroundWindow(), target))
            {
                // A slow dialog can take focus during the next tree walk,
                // image capture or model call. Reuse the original owner proof.
                followUntil = 0;
                Switching = true;
                try
                {
                    var next = await popups.AfterClick(target, ct);
                    if (next == null) throw;
                    target = ActiveTarget = next;
                }
                finally { Switching = false; }
                prepared = last = null;
                pendingChanges = null;
                pendingInteraction = null;
                attempts = null;
                lastPoint = null;
                previousAction = beforeGesture = null;
                failed.Clear();
                needImage = autoVision;
                expectChange = true;
                history.Add("上一步的弹窗已延迟打开，按新窗口观察，不要重复原操作。");
            }
        }
        finally { if (SharedPointer == null) pointer.Close(); Reveal?.Invoke(); }
    }

    // The accessibility tree may be identical throughout a painted interaction.
    internal static bool CanvasAlternative(List<Step> tried, Step next)
    {
        if (next.Op == "wait") return true;
        if (tried.Count >= 3 || IsSensitive(next.Text ?? "") || IsSensitive(next.Label ?? "")) return false;
        if (next.Op is "hover" or "click" && next.Id>0 && string.IsNullOrEmpty(next.Chat))
            return !tried.Any(s=>s.Op==next.Op && s.Id==next.Id);
        if (next.Text==null) return false;
        if (Keypad(next)) return !tried.Any(s => string.Equals(s.Key, next.Key, StringComparison.OrdinalIgnoreCase));
        return next.Op switch
        {
            "drag" => !tried.Any(s => SameTurnGesture(s, next)),
            "point" or "rightClick" or "scroll" => string.IsNullOrEmpty(next.Chat) && !next.Retry,
            _ => false
        };
    }

    async Task DispatchDrag(Target target, Snapshot view, Step action, List<string> history,
        PointerWindow pointer, CancellationToken ct, Browser? browser = null)
    {
        var dest = action with { X = action.EndX, Y = action.EndY };
        var start = WindowImage.PointFor(view.Bounds, action);
        var end = WindowImage.PointFor(view.Bounds, dest);
        if ((action.Points==null ? start==end : !WindowImage.ValidStroke(action)) || Sensitive.IsMatch(action.Text))
            throw new TargetUnavailableException("拖动目标无效，未按下鼠标。");
        if (action.Points!=null && DrawingSurface.Estimate(view.LocalFrame) is { } area &&
            action.Points.Any(p=>!area.Contains(new Pt(p[0],p[1]))))
            throw new TargetUnavailableException($"笔画超出画布范围 x={area.Left}..{area.Right-1}, y={area.Top}..{area.Bottom-1}，请缩小重画。");
        var knots=action.Points?.Select(p=>WindowImage.PointFor(view.Bounds,action with {X=p[0],Y=p[1]})).ToArray();
        var stroke=knots==null ? null : WindowImage.StrokePath(knots);
        var note = (SystemDrag ? UiLang.Pick("主鼠标拖动", "System drag") : UiLang.Pick("2 号光标拖动", "Secondary drag"))
            + $" · {action.Text} ({action.X},{action.Y}) → ({dest.X},{dest.Y})";
        status(note);
        // The panel may cover the middle of a long gesture, even if both ends are clear.
        foreach (var p in (stroke ?? WindowImage.DragPath(start, end)).Prepend(start)) Avoid?.Invoke(p);
        await pointer.Move(start, view.Bounds, ct);
        await Read(() =>
        {
            if (!Hit(target.Handle, start) || !Hit(target.Handle, end)) throw new ObscuredTargetException();
            browser?.Check(target, view, null);
            if ((browser != null || TabCloseRequest.BrowserWindow(target)) &&
                (!InBrowserDocument(target, null, start, false) || !InBrowserDocument(target, null, end, false)))
                throw new TargetUnavailableException("拖动起点和终点必须位于网页内容区。");
            foreach (var p in (knots ?? [start,end]).Distinct())
            {
                if (knots!=null && TabCloseRequest.BrowserWindow(target) && !InBrowserDocument(target,null,p,false))
                    throw new TargetUnavailableException("笔画超出网页画布，未落笔。");
                if (Desktop.CheckPixel(target,p,ct)!="" && knots!=null)
                    throw new TargetUnavailableException("笔画经过工具按钮，请重新定位画布。");
            }
            return true;
        }, ct);
        if (await Read(() => FrameWatch.Changed(target, view, action, ct, settle: TurnBased, destination: dest), ct))
            throw new TargetUnavailableException("拖动起点或终点已变化，尚未按下。请按新画面重新定位。");
        popups.CheckParents(target);
        var mark = DrawingResult != null && action.Mouse == "left";
        if (mark) await DrawingResult!.Before(target,view,action,ct);
        Progress = UiLang.Pick(" 已尝试拖动，请核实当前画面。", " Drag attempted. Check the result.");
        await WindowImage.Drag(target, view.Bounds, start, end, action.Mouse == "middle", pointer, ct, SystemDrag,stroke);
        if (mark) DrawingResult!.Committed(action);
        Count++;
        MadeProgress();
        Dispatched.Add(note);
        history.Add(action.Points==null ? note : note+" · 轨迹 "+(action.PathData ?? System.Text.Json.JsonSerializer.Serialize(action.Points)));
        Progress = "";
    }

    // Ignore small coordinate jitter and changes to the model's description.
    internal static bool SamePoint(Step a, Step b) =>
        a.Op == "point" && b.Op == "point" && Math.Abs(a.X - b.X) <= 15 && Math.Abs(a.Y - b.Y) <= 15;
}
