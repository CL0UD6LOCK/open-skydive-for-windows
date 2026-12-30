using static OpenSkydive.Native;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// A cue can recur at the same pixel on every turn. Retire the previous
// point attempts only after observing the surface under the click change.
// Grid moves, setup controls and non-point gestures keep their own history.
internal sealed class TurnClicks
{
    readonly List<(int Scene, Step Action)> attempts = [];
    Sample? previous;
    internal bool Advanced { get; private set; }

    internal bool Tried(int scene, Step action) =>
        attempts.Any(a => a.Scene == scene && Agent.SameTurnGesture(a.Action,action));

    internal void Record(int scene, Step action, Sample frame)
    {
        attempts.Add((scene,action));
        previous=frame;
        Advanced=false;
    }

    internal void Observe(Sample frame)
    {
        if (previous is not { } source || source.Width!=frame.Width || source.Height!=frame.Height) return;
        var point=attempts[^1].Action;
        int x=(frame.Width-1)*point.X/1000, y=(frame.Height-1)*point.Y/1000;
        int radius=Math.Max(5,Math.Min(frame.Height,frame.Width)/12);
        int changed=0,total=0;
        for (int row=Math.Max(0,y-radius);row<=Math.Min(frame.Height-1,y+radius);row+=2)
        for (int col=Math.Max(0,x-radius);col<=Math.Min(frame.Width-1,x+radius);col+=2)
        {
            int i=(row*frame.Width+col)*3;
            var a=source.Pixels;
            var b=frame.Pixels;
            if (Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>130) changed++;
            total++;
        }
        if (total<9 || changed<total*.55) return;
        attempts.Clear();
        previous=null;
        Advanced=true;
    }
}

internal sealed partial class Agent
{
    internal bool TurnBased { get; set; }
    static int SceneKey(Sample? frame, Box? region = null)
    {
        if (frame == null) return 0;
        var b = region ?? new Box(0, 0, frame.Width, frame.Height);
        var hash = new HashCode();
        for (int y = b.Top; y < b.Bottom; y += 4)
            for (int x = b.Left; x < b.Right; x += 4)
            {
                int i = 3 * (y * frame.Width + x);
                hash.Add((frame.Pixels[i] + 2 * frame.Pixels[i + 1] + frame.Pixels[i + 2]) / 96);
            }
        return hash.ToHashCode();
    }

    async Task PlayTurns(DeepSeek model, Target target, string goal, Browser? browser, PointerWindow pointer, CancellationToken ct)
    {
        var events = new List<string>();
        var seen = new HashSet<int>();
        var sent = new List<(int Scene, Step Action)>();
        var clicks = new TurnClicks();
        object? lastSignal = null;
        (Step Action, Sample Frame, string Before)? lastGesture = null;
        bool desktop = browser == null && !TabCloseRequest.BrowserWindow(target);
        var probes = new SelectionFeedback();
        int misses = 0;
        bool played = false;
        bool expanded = false;
        GridLayout? prior = null;
        TurnDecision? axes = null;
        (int Scene, Step Source, List<Step> Options)? selection = null;
        Box previousBounds = default;
        string? lockedDocument = null;
        // A setup action may legitimately replace the page. Once free-form
        // play starts, pin the selected native tab, not the page title (which
        // often updates after every action). Some providers expose no strip.
        TabEntry? observedTab = null, lockedTab = null;
        async Task<TabEntry?> SelectedTab()
        {
            try
            {
                var strip = await Read(() => ReadStrip(target, ct), ct);
                return strip.Tabs.Where(t => t.Selected).Take(2).ToArray() is [var tab] ? tab : null;
            }
            catch (Exception ex) when (ex is UnstableStripException or TimeoutException or
                System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException)
            {
                target.Guard(ct);
                return null;
            }
        }
        async Task CheckTab()
        {
            if (lockedTab is not { } tab) return;
            try
            {
                if (await Read(() => tab.Element.GetCurrentPropertyValue(
                    System.Windows.Automation.SelectionItemPattern.IsSelectedProperty) is true, ct)) return;
            }
            catch (Exception ex) when (ex is System.Windows.Automation.ElementNotAvailableException or
                System.Runtime.InteropServices.COMException) { }
            var refreshed = await SelectedTab();
            if (refreshed?.Id != tab.Id) throw new InvalidOperationException("标签页已切换，未继续。");
            lockedTab = refreshed;
        }
        string CurrentDocument()
        {
            var ui = System.Windows.Automation.AutomationElement.FromHandle(target.Handle);
            var documents = ui.FindAll(System.Windows.Automation.TreeScope.Descendants,
                new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,
                    System.Windows.Automation.ControlType.Document));
            foreach (System.Windows.Automation.AutomationElement doc in documents)
                if (!doc.Current.IsOffscreen) return RuntimeId(doc);
            throw new TargetUnavailableException("当前网页尚未就绪。");
        }
        void Check()
        {
            target.Guard(ct);
        }
        void Retry(string note)
        {
            if (++misses > 4) throw new InvalidOperationException(note + " 多次重新观察后仍无法确认，已停止。");
            events.Add(note);
            status(note);
        }
        async Task<Snapshot> Capture()
        {
            Check();
            await CheckTab();
            if (!desktop && !played && observedTab == null) observedTab = await SelectedTab();
            if (lockedDocument != null && lockedDocument != await Read(CurrentDocument, ct))
                throw new InvalidOperationException("当前页面已切换，未继续。");
            var view = browser == null ? new Snapshot(Bounds(target.Handle), []) : await Read(() => browser.Inspect(target, ct, false, false), ct);
            return await WithImage(target, browser, view, false, ct, misses > 0);
        }
        while (true)
        {
            var view = await Capture();
            // Only reconsider a rejected turn proposal. Live sampling and the
            // inner pointer loop never wait for a reasoning request.
            if (misses > 0) view = view with { ReasoningRetries = misses };
#if DEVTOOLS
            SteeringFrame?.Invoke(view);
#endif
            var frame = view.LocalFrame!;
            clicks.Observe(frame);
            if (previousBounds != view.Bounds) { prior = null; lastGesture = null; }
            previousBounds = view.Bounds;
            int scene = SceneKey(frame, prior?.Region);
            probes.Observe(scene);
            if (selection?.Scene != scene) selection = null;
            var feedback = new
            {
                desktop,
                clickSurfaceChanged=clicks.Advanced,
                lastSignal,
                dragInput = SystemDrag ? "system" : "windowMessages",
                avoid = sent.Where(a => a.Scene == scene && prior != null).Select(a => a.Action.Text).Union(probes.Tried).ToArray(),
                lastGesture = lastGesture is { } last ? new
                {
                    last.Action.Op, last.Action.Text, last.Action.X, last.Action.Y, last.Action.Direction,
                    beforeObservation = last.Before,
                    sourceChanged = last.Frame.Differs(frame, last.Action.Op == "key" ? null : last.Action),
                    destination = last.Action.Op != "drag" ? null : new
                    {
                        last.Action.EndX, last.Action.EndY,
                        changed = last.Frame.Differs(frame, last.Action with { X = last.Action.EndX, Y = last.Action.EndY })
                    }
                } : null,
                selected = selection?.Source.Text,
                choices = selection?.Options.Select(p => p.Text).ToArray()
            };
            status(feedback.avoid.Length > 0
                ? UiLang.Pick($"正在尝试其他位置 · 已操作 {Count} 步", $"Trying a different position · Actions: {Count}")
                : UiLang.Pick($"观察回合 · 已操作 {Count} 步", $"Observing turn · Actions: {Count}"));
            var start = Environment.TickCount64;
            ModelCalls++;
            TurnDecision plan;
            try
            {
                // If free-form proposals repeatedly hit a stale position, give
                // the model a finite set of visible alternatives for this frame.
                if ((misses > 0 || feedback.avoid.Length > 0) && !(Count >= budget.Limit) && prior != null && axes != null &&
                   prior.SameGeometry(GridLayout.Fit(frame, prior.Rows, prior.Columns, prior.Area(frame))))
                {
                    var options = (selection is { } pick
                        ? pick.Options.Select(p => (Cell: p, Tone: "变化"))
                        : prior.Marks(frame, axes))
                        .Where(o => !feedback.avoid.Contains(o.Cell.Text)).Take(96)
                        .Select((o, i) => new { index = i + 1, label = o.Cell.Text, tone = o.Tone }).ToArray();
                    int choice = options.Length == 0 ? 0 : await model.ChooseMark(goal, view, options, selection != null, ct);
                    if (choice > 0 && choice <= options.Length)
                        plan = axes with { Targets = [options[choice - 1].label], StepBudget = budget.Limit, Evidence = "重新选择画面候选" };
                    else
                    {
                        ModelCalls++;
                        plan = await model.DecideTurn(goal, view, budget.Context(Count), events, prior, feedback, ct);
                    }
                }
                else plan = await model.DecideTurn(goal, view, budget.Context(Count), events, prior, feedback, ct);
            }
            catch (System.Text.Json.JsonException)
            {
                Retry("格式有误，未执行。带标号时只能用 targets 字符串数组和两组完整行列标号，不输出 cells。无标号时 cells 只能含数字对。");
                continue;
            }
            ModelMs += Environment.TickCount64 - start;
            Check();
            if (Bounds(target.Handle) != view.Bounds) { Retry("布局已变化，重新观察。"); continue; }
            var evidence = plan.Evidence?.Trim() ?? "";
            if (evidence.Length > 128) evidence = evidence[..128];
            if (plan.State == "wait")
            {
                selection = null;
                status(UiLang.Pick("正在等下一回合 · Esc 停止", "Waiting for next turn · Esc to stop"));
                if (!await FrameWatch.WaitForPaint(target, view, Environment.TickCount64 + 5500, ct, clicks.Observe))
                    events.Add("已经等待约 5 秒，界面仍未变化。重新核对当前状态是否需要操作才能推进或已经结束。");
                if (prior != null && Bounds(target.Handle) == view.Bounds)
                {
                    var updated = await FrameWatch.ReadLocal(target, view.Bounds, ct);
                    if (updated.Width == frame.Width && updated.Height == frame.Height &&
                        SceneKey(updated, prior.Region) != scene)
                        sent.Clear();
                }
                continue;
            }
            if (plan.State == "done" && played && evidence.Length > 0)
            {
                Outcome = UiLang.Pick("模型根据画面判断已结束 · ", "Model reports completion from screen · ") + evidence;
                return;
            }
            Step[] steps;
            GridLayout? grid = null;
            var series=PointerProgram.Compile(frame,plan,played,!desktop,clicks.Advanced);
            if (plan.State=="program")
            {
                if (series==null)
                {
                    Retry("此程序或目标未核实。请重新检查 program 的区域和触发条件，或用 choose 单击当前图形。");
                    continue;
                }
                lockedTab ??= observedTab;
                prior=null;
                axes=null;
                selection=null;
                steps=[];
                status(UiLang.Pick("正在本机执行视觉程序 · Esc 停止","Running local visual program · Esc to stop"));
            }
            else if ((plan.State != "setup" || !played) && plan.Gesture(desktop) is { } gesture)
            {
                if (plan.State == "choose") lockedTab ??= observedTab;
                prior = null;
                axes = null;
                selection = null;
                steps = [await LabelAim.Resolve(view, gesture, ct)];
            }
            else if (plan.State == "play" && (plan.Targets is { Length: > 0 } ? plan.Targets.Length <= 2 : plan.Cells is { Length: 1 or 2 }))
            {
                grid = prior != null && prior.Rows == plan.Rows && prior.Columns == plan.Columns
                    ? prior.Refit(frame) : null;
                grid ??= GridLayout.Fit(frame, plan.Rows, plan.Columns, plan.Area);
                if (grid == null)
                {
                    prior = null;
                    axes = null;
                    selection = null;
                    Retry("未检测到规则格线。请重新判断，单击用 choose，按住移动用 drag，不要继续猜网格。");
                    continue;
                }
                prior = grid;
                if (TabCloseRequest.BrowserWindow(target)) lockedDocument ??= await Read(CurrentDocument, ct);
                try { steps = grid.Positions(frame, plan).ToArray(); }
                catch (ArgumentOutOfRangeException) { Retry("格子超出范围，请核对行列。"); continue; }
                axes = plan.Targets is { Length: > 0 } ? plan : null;
                if (steps.Length == 2 && steps[0] == steps[1]) { Retry("起点和终点重合，未点击。"); continue; }
            }
            else
            {
                if (plan.State == "blocked") throw new InvalidOperationException("无法继续对局 · " + evidence);
                Retry(plan.State == "drag" ? "拖动需要两个不同的窗口内位置 point 和 end，尚未按下。"
                    : "尚未核实有效操作，请对照当前画面重新判断。");
                continue;
            }
            MotionTrace?.Invoke($"state={plan.State} repeat={plan.Repeat} budget={plan.StepBudget} local={series!=null} rules={System.Text.Json.JsonSerializer.Serialize(plan.Program)}");
            int key = SceneKey(frame, grid?.Region);
            if (selection is { } active && active.Scene == key && grid != null)
            {
                if (steps.Length == 2 && steps[0].Text == active.Source.Text) steps = [steps[1]];
                if (steps.Length != 1 || !active.Options.Any(p => SelectionFeedback.SameCell(p, steps[0])))
                {
                    Retry($"已选 {active.Source.Text}。只返回一个候选落点：{string.Join("、", active.Options.Select(p => p.Text).Take(32))}。");
                    continue;
                }
            }
            else selection = null;
            bool roundChanged = clicks.Advanced && grid == null;
            bool fresh = seen.Add(key) || roundChanged;
            budget.Observe(Count, roundChanged || fresh && seen.Count > 1, RenewTimeout);
            int reserve=series==null ? steps.Length : 1;
            if (budget.NeedsRevision(Count, reserve, plan.StepBudget))
            {
                events.Add($"已执行 {Count} 步，目标状态有新进展。若未完成且需继续，请重新估算包含已执行步骤的 stepBudget 总上限。此次还未点击。");
                continue;
            }
            budget.Reserve(Count, reserve, plan.StepBudget);
            bool completed = true;
            try
            {
                // Expose the entire short gesture once. Re-showing between its
                // source and destination can cover the newly selected object.
                foreach (var step in steps)
                    if (step.Op != "key") Avoid?.Invoke(WindowImage.PointFor(view.Bounds, step));
                int batch = series == null ? steps.Length : Math.Min(64, Math.Min(series.Actions, budget.Limit!.Value - Count));
                long batchStart = Environment.TickCount64;
                int before = Count;
                for (int i = 0; i < batch; i++)
                {
                    Step s;
                    if (series == null) s = steps[i];
                    else
                    {
                        var next=await NextTargetFrame(target,view,series,clicks,i==0,batchStart+30000,ct);
                        if (next == null)
                        {
                            events.Add(series.NeedsReview
                                ? "信号响应后，画面未回到原等待状态。请区分中间结果（可能要点击继续）与最终结果。"
                                : $"本机在规则 {series.RuleIndex} 等待超时或目标改变，还剩 {series.Actions} 次。核对是否已进入新阶段。");
                            if (Count==before)
                            {
                                Retry("等待画面信号超时，未点击。请重新判断当前状态。");
                                completed=false;
                            }
                            break;
                        }
                        (var sample,s)=next.Value;
                        view=view with { LocalFrame=sample };
                        if (i>0)
                        {
                            budget.Observe(Count,true,RenewTimeout);
                            budget.Reserve(Count,1,null);
                        }
                    }
                    int state = SceneKey(view.LocalFrame!, grid?.Region);
                    bool roundPoint=plan.State is "choose" or "program";
                    if ((series==null || i==0) && (roundPoint && clicks.Tried(state,s) ||
                        sent.Any(a => a.Scene == state && SameTurnGesture(a.Action, s))))
                    {
                        Retry($"当前画面已试过 {s.Op} {s.Text}，请重新判断手势或目标，勿重放相同操作。");
                        completed = false; break;
                    }
                    try
                    {
                        Check();
                        if (s.Op != "key")
                        {
                            var pt = WindowImage.PointFor(view.Bounds, s);
                            Avoid?.Invoke(pt);
                            if (!Hit(target.Handle, pt)) await Task.Delay(60, ct);
                            if (!Hit(target.Handle, pt)) throw new ObscuredTargetException();
                            if (!desktop && series==null && !await Read(() => Desktop.FreshHit(target,pt,ct,() => InBrowserDocument(target, null, pt, false)), ct))
                                throw new TargetUnavailableException("所选位置不在网页内容区。");
                        }
                        await CheckTab();
                        if (lockedDocument != null && lockedDocument != await Read(CurrentDocument, ct))
                            throw new InvalidOperationException("标签页已切换，未点击。");
                        if (browser != null) await Read(() => { browser.Check(target, view, null); return true; }, ct);
                        Validate(new Plan([s], false), view, events, turnGesture: true);
                        Check();
                        if (s.Op == "drag")
                            await DispatchDrag(target, view, s, events, pointer, ct, browser);
                        else
                        {
                            // Grid moves need both cells unchanged. Free-form actions use
                            // Dispatch's local check just before pressing the button.
                            if (grid != null)
                            {
                                var current = await FrameWatch.ReadLocal(target, view.Bounds, ct);
                                if (steps.Any(p => view.LocalFrame!.Differs(current, p, true)))
                                    throw new MovedPointException();
                            }
                            await Dispatch(target, goal, browser, view, s, events, pointer, null, ct, program:series);
                        }
                        if (series!=null && i>0) misses=0;
                        if (plan.State != "setup") played = true;
                        else observedTab = null;
                        if (roundPoint) clicks.Record(state,s,view.LocalFrame!);
                        else sent.Add((state, s));
                        lastGesture = grid == null ? (s, view.LocalFrame!, evidence) : null;
                    }
                    catch (TargetUnavailableException e) when (Progress == "")
                    {
                        if (e is ObscuredTargetException && !expanded && await ExpandIfPossible(target, view.Bounds, ct))
                        {
                            expanded = true;
                            Retry("落点受阻，已最大化，重新识别布局。");
                        }
                        else Retry(e.Message);
                        completed = false; break;
                    }
                    if (series != null) continue;
                    await Task.Delay(180, ct);
                    if (grid != null && i == 0 && selection == null)
                    {
                        var after = await Capture();
                        if (view.Bounds != after.Bounds || view.Location != after.Location ||
                            !grid.SameGeometry(GridLayout.Fit(after.LocalFrame!, grid.Rows, grid.Columns, grid.Area(frame))))
                        {
                            events.Add("点击后布局变化，重新观察。");
                            completed = false; break;
                        }
                        var candidates = grid.Feedback(frame, after.LocalFrame!, s, plan);
                        int afterScene = SceneKey(after.LocalFrame!, grid.Region);
                        bool sourceChanged = grid.Changed(frame, after.LocalFrame!, s);
                        probes.Filter(afterScene, s, candidates, sourceChanged);
                        if (!sourceChanged)
                        {
                            events.Add($"没有看到 {s.Text} 本身变化，未继续点击。请核实是否需要换个对象。");
                            completed = false;
                            break;
                        }
                        if (candidates.Count > 0 && candidates.Count < grid.Rows * grid.Columns / 2 &&
                            (steps.Length == 1 || !candidates.Any(c => c.Text == steps[1].Text)))
                        {
                            selection = (afterScene, s, candidates);
                            events.Add($"已点 {s.Text}，出现变化的候选位置有 {string.Join("、", candidates.Select(p => p.Text).Take(32))}。若已选中，只返回一个落点。");
                            if (fresh) misses = 0;
                            completed = false; break;
                        }
                        view = after;
                    }
                }
                if (series != null && Count>before)
                {
                    int responses=Count-before-(plan.Start==null ? 0 : 1);
                    if (!series.Tracking && responses>0)
                        lastSignal=new { rules=plan.Program, responses, leadClick=plan.Start!=null };
                    events.Add($"本机已逐帧匹配并点击 {Count-before} 次。请按新图判断剩余目标或最终结果。");
                    MotionTrace?.Invoke($"local clicks={Count-before} elapsed={Environment.TickCount64-batchStart}ms");
                }
            }
            finally { Reveal?.Invoke(); }
            if (completed)
            {
                selection = null;
                if (fresh) misses = 0;
                events.Add("已派发上述操作，效果以新图为准。");
                await Task.Delay(260, ct);
            }
        }
    }

    async Task<(Sample,Step)?> NextTargetFrame(Target target, Snapshot view, PointerProgram series,
        TurnClicks clicks, bool first, long stopAt, CancellationToken ct)
    {
        var bounds=view.Bounds;
        long deadline = Math.Min(stopAt,Environment.TickCount64+series.TimeoutMs);
        if (first && series.UseInitialFrame && series.Next(view.LocalFrame!) is { } initial) return (view.LocalFrame!,initial);
        do
        {
            await Task.Delay(10,ct);
            target.Guard(ct);
            if (Bounds(target.Handle)!=bounds) return null;
            var t = Environment.TickCount64;
            var frame = await FrameWatch.ReadLocal(target,bounds,ct);
            clicks.Observe(frame);
            LocalFrames++;
            CaptureMs += Environment.TickCount64-t;
            if (Environment.TickCount64>=deadline) return null;
            if (series.Next(frame) is { } step) return (frame,step);
            if (series.NeedsReview) return null;
        } while (Environment.TickCount64<deadline);
        return null;
    }

    internal static bool SameTurnGesture(Step a, Step b) =>
        a.Op == b.Op && a.Key == b.Key && a.Direction == b.Direction &&
        (a.Points==null && b.Points==null || a.Points!=null && b.Points!=null &&
            a.Points.Length==b.Points.Length && a.Points.Zip(b.Points).All(p=>p.First is {Length:2} && p.Second is {Length:2} &&
                Math.Abs(p.First[0]-p.Second[0])<9 && Math.Abs(p.First[1]-p.Second[1])<9)) &&
        Math.Abs(a.X - b.X) < 9 && Math.Abs(a.Y - b.Y) < 9 &&
        (a.Op != "drag" || Math.Abs(a.EndX - b.EndX) < 9 && Math.Abs(a.EndY - b.EndY) < 9);
}
