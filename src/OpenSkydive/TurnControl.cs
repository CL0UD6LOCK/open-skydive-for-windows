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
#if DEVTOOLS
    internal Action<Sample,string>? RecallTrace { get; init; }
#endif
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
        using var recent = new TurnObservations();
        var probes = new SelectionFeedback();
        int misses = 0;
        int singlePicks=0;
        int localCycles = 0;
        int unobserved = 0, reviews = 0;
        string? finishWhen=null;
        int? stopAfter=null;
        bool played = false;
        (SkillCode Code,int Scene,int Actions)? candidate=null;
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
        async Task<string?> ObservationKey()
        {
            if (desktop) return "native";
            try { return await Read(CurrentDocument,ct); }
            catch (Exception e) when (e is TargetUnavailableException or TimeoutException or
                System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException)
            {
                target.Guard(ct);
                return null;
            }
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
            // Retry reads only. Each pass rechecks the pinned tab and document
            // and never replays the last gesture or restarts a local program.
            for (int attempt = 1; ; attempt++)
            {
                try { return await CaptureOnce(); }
                catch (System.Windows.Automation.ElementNotAvailableException) when (browser != null && !ct.IsCancellationRequested)
                {
                    await Browser.WaitForRefresh(target, attempt, ct);
                }
            }
        }
        async Task<Snapshot> CaptureOnce()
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
                localCycles,
                visualChanges=recent.HasSamples ? recent.ReadFeedback(target,view,await ObservationKey()) : null,
                recentMotion=recent.HasSamples,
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
            PointerProgram? prepared=null;
            try
            {
                TurnDecision? strategy=null;
                if (reviews>0)
                {
                    reviews--;
                    var review=await model.ReviewCycles(goal,view,localCycles,finishWhen,stopAfter,ct);
                    var reached=review.Meets(stopAfter,localCycles);
                    MotionTrace?.Invoke($"review={review.Status} observed={review.CounterKind}/{review.Value} limit={stopAfter} met={reached} proof={review.Evidence}");
                    if (reached==true)
                        strategy=new("done",Evidence:UiLang.Pick(
                            $"已完成要求的 {stopAfter} 轮，界面显示「{review.Reading}」。",
                            $"Completed the requested {stopAfter} cycles. Screen shows “{review.Reading}”."));
                    else if (reached==null && review.Status=="met" && !string.IsNullOrWhiteSpace(review.Evidence))
                        strategy=new("done",Evidence:review.Evidence);
                    // The first result image can be the last frame of the old
                    // phase. Never plan another gesture against the image
                    // that was taken before the verifier ran.
                    else if (reviews>0)
                    {
                        await Task.Delay(240,ct);
                        continue;
                    }
                    else if (review.Status=="more" && stopAfter!=localCycles)
                    {
                        events.Add("结果核对未达标：" + review.Evidence + "。不要重放已经执行的动作。");
                        unobserved=1;
                        continue;
                    }
                    else throw new InvalidOperationException(UiLang.Pick(
                        $"已执行 {localCycles} 轮，无法核实结果，未重复。", $"Ran {localCycles} cycles. Result unclear. No replay."));
                }
                else if (ModelCalls==1)
                {
                    try { strategy=await model.PlanObservation(goal,view,ct); }
                    catch (System.Text.Json.JsonException) { }
                    if(strategy!=null) prepared=PointerProgram.Compile(frame,strategy,false,!desktop);
#if DEVTOOLS
                    MotionTrace?.Invoke($"compile={prepared!=null} offered={strategy?.Program?.FirstOrDefault()?.When} template={strategy?.SkillId} repeat={strategy?.Repeat} budget={strategy?.StepBudget}");
#endif
                    if (prepared==null)
                    {
                        strategy=null;
                        ModelCalls++;
                        Check();
                    }
                }
                if (strategy!=null) plan=strategy;
                // If free-form proposals repeatedly hit a stale position, give
                // the model a finite set of visible alternatives for this frame.
                else if ((misses > 0 || feedback.avoid.Length > 0) && prior != null && axes != null &&
                   prior.SameGeometry(GridLayout.Fit(frame, prior.Rows, prior.Columns, prior.Area(frame))))
                {
                    var options = (selection is { } pick
                        ? pick.Options.Select(p => (Cell: p, Tone: "变化"))
                        : prior.Marks(frame, axes))
                        .Where(o => !feedback.avoid.Contains(o.Cell.Text)).Take(96)
                        .Select((o, i) => new { index = i + 1, label = o.Cell.Text, tone = o.Tone }).ToArray();
                    int choice = options.Length == 0 ? 0 : await model.ChooseMark(goal, view, options, selection != null, ct);
                    if (choice > 0 && choice <= options.Length)
                        plan = axes with { Targets = [options[choice - 1].label], StepBudget = budget.Estimate, Evidence = "重新选择画面候选" };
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
            if (unobserved>0 && plan.State!="done" && ++unobserved>3)
                throw new InvalidOperationException(UiLang.Pick("未观察到完整的画面变化，已暂停点击。", "No complete visual signal. Stopped clicking."));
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
                ResultObserved=true;
                if(candidate is {} proof && proof.Actions==Count && proof.Scene!=SceneKey(frame))
                    model.Skills?.Result(proof.Code,true);
                Outcome = UiLang.Pick("模型根据画面判断已结束 · ", "Model reports completion from screen · ") + evidence;
                return;
            }
            Step[] steps;
            GridLayout? grid = null;
            var series=prepared ?? PointerProgram.Compile(frame,plan,played,!desktop,clicks.Advanced);
            if (plan.State=="program")
            {
                if (series==null)
                {
                    Retry("此程序或目标未核实。请重新检查 program 的区域和触发条件，或用 choose 单击当前图形。");
                    continue;
                }
                lockedTab ??= observedTab;
                singlePicks=0;
#if DEVTOOLS
                series.TraceEvents(RecallTrace);
#endif
                if (plan.Start==null && series.ActiveEvents is { } rule && recent.HasSamples)
                {
                    var doc=await ObservationKey();
                    if (doc!=null && recent.Prime(rule,view.Bounds,doc)>0)
                    {
                        if (!desktop) lockedDocument=doc;
                        MotionTrace?.Invoke($"recovered={rule.Recorded}");
                    }
                }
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
            MotionTrace?.Invoke($"state={plan.State} repeat={plan.Repeat} budget={plan.StepBudget} local={series!=null} start={string.Join(",",plan.Start??[])} area={string.Join(",",plan.Area??[])} rules={System.Text.Json.JsonSerializer.Serialize(plan.Program)}");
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
            budget.Forecast(plan.StepBudget);
            // A local program can run many inputs between model calls.
            // Never inherit authority from another program or an old forecast.
            int batch = series == null ? steps.Length : ActionBudget.LocalBatch(Count, series.Actions, plan.StepBudget);
            if (series != null && batch == 0)
            {
                Retry($"已执行 {Count} 步。本批程序未启动。请根据剩余目标重估包含已执行步骤的总数，或逐次操作。");
                continue;
            }
            if(series!=null && plan.Program is {} rules)
            {
                var code=SkillCode.Pointer(rules);
                var reused=model.Skills?.Programs("signals").Any(s=>s.Id==code.Id)==true;
                if(reused) ReusedSkills++;
                MotionTrace?.Invoke($"local program={code.Description} reused={reused} batch={batch}");
                status(UiLang.Pick($"{(reused?"复用技能":"本机程序")} · 最多 {batch} 次 · Esc 停止",
                    $"{(reused?"Reusing skill":"Local program")} · Up to {batch} actions · Esc to stop"));
            }
            recent.Dispose();
            var observationDoc=plan.State is "choose" or "setup" || series?.Dynamic==true
                ? await ObservationKey() : null;
            bool completed = true;
            try
            {
                // Expose the entire short gesture once. Re-showing between its
                // source and destination can cover the newly selected object.
                foreach (var step in steps)
                    if (step.Op != "key") Avoid?.Invoke(WindowImage.PointFor(view.Bounds, step));
                if (series?.Dynamic!=true) batch=Math.Min(64,batch);
                long batchStart = Environment.TickCount64;
                int before = Count;
                for (int i = 0; i < batch; i++)
                {
                    if (series?.Finished==true) break;
                    bool leadIn = series?.Dynamic==true && i==0 && plan.Start!=null;
                    Step s;
                    if (series == null) s = steps[i];
                    else
                    {
                        var next=await NextTargetFrame(target,view,series,clicks,i==0,
                            series.Dynamic ? Environment.TickCount64+series.TimeoutMs : batchStart+30000,ct);
                        if (next == null)
                        {
                            if (series.Dynamic) unobserved++;
                            events.Add(series.Relocated ? "同一图形已移动到新位置，固定点等待不适用。核实新目标，若需逐个点击请改写为 match 循环，不能再启动。" :
                                series.Dynamic ? "未观察到完整的变化或点击反馈。根据画面核实结果，不能猜测已消失的位置。" : series.NeedsReview
                                ? "信号响应后，画面未回到原等待状态。请区分中间结果（可能要点击继续）与最终结果。"
                                : $"本机在规则 {series.RuleIndex} 等待超时或目标改变，还剩 {series.Actions} 次。核对是否已进入新阶段。");
                            if (Count==before)
                            {
                                if(plan.SkillId!=null && plan.Program!=null)
                                    model.Skills?.Result(SkillCode.Pointer(plan.Program),false);
                                Retry("等待画面信号超时，未点击。请重新判断当前状态。");
                                completed=false;
                            }
                            break;
                        }
                        (var sample,s)=next.Value;
                        view=view with { LocalFrame=sample };
                        if (leadIn && plan.Label is {Length:>0 and <=48}) s=await LabelAim.Resolve(view,s with { Label=plan.Label },ct);
                        if (i>0) budget.Observe(Count,true,RenewTimeout);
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
                            if (!desktop && (series==null || leadIn) && !await Read(() => Desktop.FreshHit(target,pt,ct,() => InBrowserDocument(target, null, pt, false)), ct))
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
                            await Dispatch(target, goal, browser, view, s, events, pointer, null, ct, program:leadIn ? null : series);
                            if (!leadIn && series!=null)
                            {
                                var previous=series.CyclesDone;
                                series.Commit(view.LocalFrame!);
                                if (previous!=series.CyclesDone)
                                {
                                    localCycles++;
                                    status(UiLang.Pick($"已执行 {localCycles} 轮 · 正在观察画面", $"Executed {localCycles} cycles · Watching"));
                                    MotionTrace?.Invoke($"cycles={localCycles} actions={Count}");
                                }
                            }
                        }
                        unobserved=0;
                        if (series!=null && i>0) misses=0;
                        if (observationDoc!=null && (plan.State is "choose" or "setup" || series?.Finished==true))
                            recent.Begin(target,view,observationDoc,ct);
                        if (plan.State != "setup") played = true;
                        else observedTab = null;
                        if (roundPoint) clicks.Record(state,s,view.LocalFrame!);
                        else sent.Add((state, s));
                        lastGesture = grid == null ? (s, view.LocalFrame!, evidence) : null;
                        singlePicks=plan.State=="choose" ? singlePicks+1 : 0;
                        if(singlePicks>=2)
                            events.Add($"已连续单点 {singlePicks} 次。若后续只需重复识别同类目标，逐步调用模型浪费时间，立即把剩余动作编成 program。不同语义或需策略判断时继续单步。");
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
                // Do not promote a single sighting as a working tracker, or
                // an incomplete loop that stopped at a smaller input budget.
                if(series!=null && Count-before>(plan.Start==null?0:1) && completed &&
                    (!series.Tracking || Count-before>=2) &&
                    (series.Dynamic ? series.Finished : Count-before==batch && series.Actions==0) && model.Skills!=null)
                    candidate=(SkillCode.Pointer(plan.Program!),SceneKey(view.LocalFrame!),Count);
                if (series?.Dynamic==true && Count>before)
                {
                    if (series.Finished)
                    {
                        reviews=2;
                        stopAfter=plan.StopAfter;
                        finishWhen=plan.FinishWhen is {Length:>0 and <=200} ? plan.FinishWhen : null;
                    }
                    events.Add($"本机累计已执行 {localCycles} 轮规则，检查新图核实结果。不要再点启动或猜测已消失的位置。");
                }
                else if (series != null && Count>before)
                {
                    int responses=Count-before-(plan.Start==null ? 0 : 1);
                    lastSignal=new { rules=plan.Program, responses, leadClick=plan.Start!=null, calibrated=series.Calibrated,
                        relocated=series.Relocated, remaining=series.Actions };
                    events.Add($"本机已逐帧匹配并点击 {Count-before} 次。请按新图判断剩余目标或最终结果。");
                    MotionTrace?.Invoke($"local clicks={Count-before} elapsed={Environment.TickCount64-batchStart}ms calibrated={series.Calibrated}");
                }
            }
            finally { Reveal?.Invoke(); }
            if (completed)
            {
                selection = null;
                if (fresh) misses = 0;
                events.Add("已派发上述操作，效果以新图为准。");
                await Task.Delay(reviews>0 ? 1100 : 260, ct);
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
