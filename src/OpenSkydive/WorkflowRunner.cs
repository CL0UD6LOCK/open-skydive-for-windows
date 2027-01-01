using System.Text.Json;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

// In-memory only. A pause can resume at a clean boundary without asking a
// model to reconstruct which window or start button the task owned.
internal sealed record WorkflowPause(string Goal, WorkPhase[] Phases, Target Foreground,
    Target[] CompletedTargets, string[] Results, Dictionary<int, PairedControl> Sessions,
    CloseBudget Closures, bool Uncertain, bool Entered, WorkflowState State)
{
    // Only a failed lookup at a clean boundary can be retried without
    // returning to the preceding application. Never replay an entered phase.
    internal bool RetryLookup { get; init; }
    internal string RetryHint
    {
        get
        {
            var app = Phases[Results.Length].Mention ?? Phases[Results.Length].App;
            return UiLang.Pick($"未定位到「{app}」。打开后输入“继续”，从第 {Results.Length+1} 阶段接着做。",
                $"Could not locate {app}. Open it and type “continue” to resume at phase {Results.Length+1}.");
        }
    }
    internal async Task<WorkflowPause> ResolveRetry(Func<WorkPhase, CancellationToken, Task<Target>> locate, CancellationToken ct)
    {
        if (!RetryLookup || Uncertain || Entered || Sessions.Count != 0 || Results.Length != CompletedTargets.Length ||
            Results.Length == 0 || Results.Length >= Phases.Length) throw new InvalidOperationException();
        ct.ThrowIfCancellationRequested();
        var part = Phases[Results.Length];
        if (part.Op == "deliver") State.CheckSource(part);
        var destination = await locate(part, ct);
        return this with { Foreground = destination, Entered = true, RetryLookup = false };
    }

    internal static bool Continue(string input) => input.Trim().TrimEnd('。', '!', '！', '.').ToLowerInvariant()
        is "继续" or "继续执行" or "接着做" or "继续刚才的任务" or "continue" or "resume";
}

// Private to this user turn, retained on pause, never reconstructed from
// conversation or a model supplied file name.
internal sealed class WorkflowState
{
    internal Dictionary<(string App, bool Browser),Target> Origins { get; } = [];
    internal Dictionary<int,WorkflowOutputs> Writers { get; } = [];
    internal Dictionary<int,WorkflowOutput> Files { get; } = [];
    // Keep generated pixels in memory across a pause. Only the actual
    // attachment operation needs a file on disk.
    internal Dictionary<int,BitmapSource> Images { get; } = [];
    internal string? DocumentFolder { get; init; }

    internal WorkflowOutput? CheckSource(WorkPhase part) =>
        part.Kind=="image" && Images.ContainsKey(part.From) ? null : VerifiedFile(part);

    internal WorkflowOutput VerifiedFile(WorkPhase part)
    {
        if (!Files.TryGetValue(part.From, out var output) || !output.ProducerVerified || output.Kind != part.Kind)
            throw new InvalidOperationException(UiLang.Pick("无法确认文件来自本次操作，未发送。",
                "Could not tie this file to the current task. Nothing sent."));
        output.Verify();
        return output;
    }

    internal void Pin(IEnumerable<WorkPhase> plan,IReadOnlyList<Target> windows,ForegroundAnchor anchor,Target? previous)
    {
        if (plan.Any(p=>p.Op=="document"))
            Origins[("current",false)]=anchor.Match(windows) ??
                throw new InvalidOperationException(UiLang.Pick("未能定位要截图的原始窗口。","Could not identify the original window for capture."));
        foreach (var phase in plan.Where(p=>p.Reuse==0 && p.App is "current" or "last"))
        {
            var original=WindowChoice.Context(windows,phase.App=="last",anchor,previous);
            if (phase.Browser && phase.App=="current" && (original==null || !TabCloseRequest.BrowserWindow(original)))
            {
                var browsers=windows.Where(TabCloseRequest.BrowserWindow).ToList();
                original=browsers.Count==1 ? browsers[0] : WindowChoice.Match(browsers,previous);
            }
            if (original==null || phase.Browser && !TabCloseRequest.BrowserWindow(original))
                throw new InvalidOperationException(UiLang.Pick("无法定位任务开始时的窗口，尚未开始。",
                    "Could not identify the original window. No actions taken."));
            Origins[(phase.App,phase.Browser)]=original;
        }
    }
}

internal sealed partial class DeepSeek
{
    // Previous chat can contain the whole workflow. Keep model settings and
    // preferences but don't expose other phases as instructions to this one.
    internal DeepSeek ForPhase() => new(key, notify: notify, transport: transport)
        { Api = Api, Preferences = Preferences, Skills = Skills, thinkingSupport = this.thinkingSupport };
}

internal sealed partial class Agent
{
    Agent? phaseWorker;
    // The outer operation owns the pointer across all child agents and
    // closes it once, including on pause, cancellation or an exception.
    internal PointerWindow? SharedPointer { get; set; }
    internal Agent FocusOwner => phaseWorker ?? this;
    internal Agent? LastWorker { get; private set; }
    internal WorkflowPause? PausedWorkflow { get; private set; }
    internal WorkflowState WorkflowState { get; init; } = new();
    internal Action<int>? PhaseChanged { get; init; }
    internal Action<BitmapSource>? PreviewCapture { get; init; }
    internal Action<BitmapSource>? PreviewDrawing { get; init; }
    internal Action<nint>? ContinuousPhase { get; init; }
    internal string PendingActivity { get; private set; } = "";

    async Task<PairedControl> BindStart(Target target, string text, CancellationToken ct)
    {
        // Wait locally for the accessibility provider during cold launches.
        var until = Environment.TickCount64 + 5000;
        while (true)
        {
            target.Guard(ct);
            var view = await Controls.Observe(target, false, status, ct);
            var buttons = view.Items.Where(b => PairedControl.CanStart(b) || PairedControl.IsStop(b)).ToArray();
            if (buttons.Length > 0)
            {
                int id;
                if (planner is DeepSeek model)
                {
                    ModelCalls++;
                    var then = Environment.TickCount64;
                    try { id = await model.SelectStart(text, buttons, ct); }
                    finally { ModelMs += Environment.TickCount64 - then; }
                }
                else
                {
                    var selection = await PlanNext(text, target, view, [], ct);
                    id = selection.Actions is [{ Op: "click" } click] ? click.Id : 0;
                }
                if (id > 0 && buttons.SingleOrDefault(b => b.Id == id) is { } button)
                    return PairedControl.Bind(target, button, view.Items);
                break;
            }
            if (Environment.TickCount64 >= until) break;
            await Task.Delay(140, ct);
        }
        throw new InvalidOperationException(UiLang.Pick("未找到可核实开关状态的开始按钮，未切换。", "No verifiable start control. Left unchanged."));
    }

    async Task<string> OperatePhase(Target target, WorkPhase phase, PointerWindow pointer, CancellationToken ct,
        WorkflowOutput? output=null, DesktopImage? image=null, DrawingOutput? drawing=null)
    {
        // A fresh action loop prevents popup stacks, budgets, completion flags,
        // and stale item identifiers from following us across applications.
        var child = new Agent(planner is DeepSeek model ? model.ForPhase() : planner, status, autoVision)
        {
            Avoid = Avoid, Reveal = Reveal, SystemMouse = SystemMouse, SystemDragOnly = SystemDragOnly,
            Closures = Closures, RenewTimeout = RenewTimeout, VisualFirst = phase.Visual,
            TurnBased = phase.TurnBased, TrackMotion = phase.TrackMotion, Drawing = phase.Drawing,
            NewDocument = image!=null || phase.NewDocument && !phase.ProducesDrawing,
            Controls = Controls, ActiveTarget = target, SharedPointer = pointer, DeliveryBudget=DeliveryBudget,
            Image = image, DrawingResult = drawing, ResultCheck=drawing,
#if DEVTOOLS
            MotionTrace=MotionTrace,
#endif
        };
        phaseWorker = LastWorker = child;
        try
        {
            if (phase.Op=="deliver")
            {
                var receipt = await child.SendAttachment(target,output!,phase.Recipient!,pointer,ct);
                DeliveryVerified=child.DeliveryVerified;
                return receipt;
            }
            if (child.TurnBased || child.TrackMotion) ContinuousPhase?.Invoke(target.Handle);
            await child.Run(target, phase.Text, ct);
            if ((child.TurnBased || child.TrackMotion) && string.IsNullOrWhiteSpace(child.Outcome))
                throw new InvalidOperationException(UiLang.Pick("未观察到任务结束画面。","No final result was observed."));
            if (DirectMessage.Parse(phase.Text) != null && !child.DeliveryVerified)
                throw new InvalidOperationException(UiLang.Pick("未核实新发出的消息，未重复发送。", "Outgoing message not verified. Did not resend."));
            if (child.Count == 0 && child.Outcome == null)
                throw new InvalidOperationException(UiLang.Pick("未观察到本步骤完成。", "No evidence of phase completion."));
            return child.Outcome ?? child.CalculationReport ?? UiLang.Pick($"已操作 {target.AppLabel}", $"Used {target.AppLabel}");
        }
        finally
        {
            if (child.TurnBased || child.TrackMotion) ContinuousPhase?.Invoke(0);
            Count += child.Count;
            VisualRounds += child.VisualRounds;
            ModelCalls += child.ModelCalls;
            ObserveMs += child.ObserveMs;
            CaptureMs += child.CaptureMs;
            ModelMs += child.ModelMs;
            Dispatched.AddRange(child.Dispatched);
            Progress = child.Progress;
            ActiveTarget = child.ActiveTarget is { Active: true } leaf ? leaf : child.ContextTarget ?? target;
            phaseWorker = null;
        }
    }

    internal async Task RunWorkflow(Target first, string goal, WorkPhase[] workflow,
        Func<WorkPhase, CancellationToken, Task<Target>> locate, CancellationToken ct, WorkflowPause? resume = null)
    {
        if (resume?.Uncertain == true)
            throw new InvalidOperationException(UiLang.Pick("上一阶段已派发操作，请核实后指定下一步，未重复执行。", "An action may already have run. Specify the next step to avoid repeating it."));
        if (resume != null && (resume.Goal != goal || first != resume.Foreground || !resume.Phases.SequenceEqual(workflow)))
            throw new InvalidOperationException(UiLang.Pick("暂停的任务已改变。", "The paused task changed."));
        var phases = WorkPhase.Bind(goal, workflow);
        var library=(planner as DeepSeek)?.Skills;
        bool observed=resume==null;
        var pinned = resume?.CompletedTargets.ToList() ?? [];
        var sessions = resume?.Sessions ?? [];
        var state = resume?.State ?? WorkflowState;
        var done = resume?.Results.ToList() ?? [];
        var pointer = SharedPointer ?? new PointerWindow { Avoid = Avoid };
        int index = done.Count;
        int checkpoint = Count;
        ActiveTarget = first;
        PausedWorkflow = null;

        async Task<Target> Enter(Target? bound, WorkPhase phase)
        {
            var from = ActiveTarget!;
            from.Guard(ct);
            if (bound != null && bound.Active) return bound;
            Switching = true;
            try
            {
                Target destination;
                try { destination = bound ?? await locate(phase, ct); }
                catch (InvalidOperationException) when (!ct.IsCancellationRequested && bound == null &&
                    phase.App is not ("current" or "last") && phase.Reuse == 0 && sessions.Count == 0 &&
                    index > 0 && done.Count == index && pinned.Count == index && checkpoint == Count && Progress.Length == 0)
                {
                    // Save before switching or dispatching anything to this
                    // phase. An error in the operation itself is not retryable.
                    PausedWorkflow = new(goal, phases, from, [.. pinned], [.. done],
                        sessions, Closures, false, false, state) { RetryLookup = true };
                    throw;
                }
                if (!from.Active && !destination.Active)
                    throw new InvalidOperationException(UiLang.Pick("切换期间前台已变化。", "Foreground changed during handoff."));
                await SwitchTo(from, destination, ct);
                // Newly shown windows can take foreground ownership before
                // their surface is visible. Wait only if the last application
                // is still covering the destination.
                for (int i=0;i<12 && destination.Pid!=from.Pid;i++)
                {
                    var bounds=Bounds(destination.Handle);
                    if (Pid(WindowFromPoint(bounds.Center))!=from.Pid) break;
                    await Task.Delay(100,ct);
                    destination.Guard(ct);
                }
                pointer.Begin(destination);
                return destination;
            }
            finally { Switching = false; }
        }
        void Mark(string label)
        {
            Count++;
            Dispatched.Add(label);
        }
        async Task End(int start, bool capture=false)
        {
            var session = sessions[start];
            await Enter(pinned[start - 1], phases[start - 1]);
            if (capture && state.Writers.TryGetValue(start,out var writer))
                await writer.BeforeStopAsync(pinned[start-1],ct);
            await session.Stop(pointer, () => Mark(UiLang.Pick("已派发停止 · ", "Stop dispatched · ") + session.Label), ct);
            sessions.Remove(start);
        }

        try
        {
            pointer.Begin(first);
            for (; index < phases.Length; index++)
            {
                checkpoint = Count;
                ct.ThrowIfCancellationRequested();
                var part = phases[index];
                RenewTimeout?.Invoke();
                status(UiLang.Pick($"第 {index + 1}/{phases.Length} 阶段 · ", $"Phase {index + 1}/{phases.Length} · ") + part.Text);
                var target = index == 0 || resume is { Entered:true } && index == resume.Results.Length
                    ? first : part.Reuse > 0 ? pinned[part.Reuse - 1] : null;
                WorkflowOutput? output=null;
                BitmapSource? captured=null;
                if (part.Op=="document")
                {
                    var source=await Enter(state.Origins[("current",false)],part);
                    captured=await Read(()=>CaptureOriginal(source,part.Text,ct),ct);
                    PreviewCapture?.Invoke(captured);
                    Mark(UiLang.Pick("已截取原页面","Captured the original view"));
                }
                if (part.Op=="deliver")
                {
                    // Sessions produce a file after stopping. Explicit outputs
                    // already have an identity and never trigger a folder scan.
                    if (!state.Files.ContainsKey(part.From) && state.Writers.TryGetValue(part.From,out var writer))
                        state.Files.Add(part.From,await writer.ResolveAsync(ct));
                    output = state.CheckSource(part);
                }
                if (part.Op != "stop") target = await Enter(target, part);
                pinned.Add(target!);
                switch (part.Op)
                {
                    case "document":
                        if (WorkPhase.SaveRequested(part.Text) || phases.Any(p=>p.From==index+1))
                        {
                            target!.Guard(ct);
                            var file=await Task.Run(()=>CaptureDocument.Save(captured!,ct,state.DocumentFolder),ct);
                            state.Files.Add(index+1,file);
                            Mark(UiLang.Pick("已保存文档","Document saved"));
                            var fileOnly = phases.Any(p => p.Op == "deliver" && p.From == index + 1) &&
                                !phases.Any(p => p.Reuse == index + 1);
                            pinned[index]=await ShowDocument(target,file,fileOnly,ct);
                            if (!IsCloaked(pinned[index].Handle)) pointer.Begin(pinned[index]);
                            done.Add(UiLang.Pick("已保存截图文档 · ","Screenshot saved in ") + file.Path);
                        }
                        else
                        {
                            var image=ClipboardImage(pointer,captured!);
                            done.Add(await OperatePhase(target!,part,pointer,ct,image:image));
                            observed &= LastWorker?.ResultObserved==true;
                            pinned[index]=LastWorker?.ContextTarget ?? ActiveTarget!;
                        }
                        break;
                    case "start":
                        var pair = await BindStart(target!, part.Text, ct);
                        var dependent = phases.FirstOrDefault(p=>p.From==index+1);
                        if (dependent!=null)
                            state.Writers[index+1] = await Task.Run(()=>WorkflowOutputs.Begin(dependent.Kind!),ct);
                        await pair.Start(pointer, () => Mark(UiLang.Pick("已派发开始 · ", "Start dispatched · ") + pair.Label), ct);
                        sessions.Add(index + 1, pair);
                        done.Add(UiLang.Pick("已核实启动 · ", "Started · ") + pair.Label);
                        Reveal?.Invoke();
                        break;
                    case "stop":
                        await End(part.Reuse, capture:true);
                        done.Add(UiLang.Pick("已核实停止 · ", "Stopped · ") + target!.AppLabel);
                        break;
                    case "open":
                        done.Add(UiLang.Pick("已打开 ", "Opened ") + target!.AppLabel);
                        Mark(done[^1]);
                        break;
                    case "deliver":
                    {
                        using var copy = output!=null ? null : await Task.Run(() =>
                            ImageCopy.Write(state.Images[part.From],ImageOrigin.Drawing,false,ct,null),ct);
                        done.Add(await OperatePhase(target!,part,pointer,ct,output ?? copy!.Attachment!));
                        observed &= DeliveryVerified;
                        pinned[index]=LastWorker?.ContextTarget ?? ActiveTarget!;
                        if (!phases.Skip(index+1).Any(p=>p.From==part.From)) state.Images.Remove(part.From);
                        break;
                    }
                    default:
                        var drawing = part.ProducesDrawing && phases.Any(p=>p.From==index+1)
                            ? new DrawingOutput(target!) : null;
                        var summary = await OperatePhase(target!, part, pointer, ct, drawing:drawing);
                        observed &= drawing!=null || LastWorker is {DeliveryVerified:true} or {ResultObserved:true};
                        if (drawing!=null)
                        {
                            var result = drawing.Result ?? throw new InvalidOperationException(UiLang.Pick(
                                "未看到本次绘制的成品，未发送。","No finished drawing was observed. Nothing sent."));
                            state.Images.Add(index+1,result);
                            PreviewDrawing?.Invoke(result);
                        }
                        done.Add(summary);
                        pinned[index] = LastWorker?.ContextTarget ?? ActiveTarget!;
                        break;
                }
                Dispatched.Add($"✓ {index + 1}/{phases.Length} {done[^1]}");
                PhaseChanged?.Invoke(index+1);
            }
            Outcome = string.Join("\n", done);
            if(observed && !ct.IsCancellationRequested && sessions.Count==0 &&
                (!phases.Any(p=>p.Op=="deliver") || DeliveryVerified))
                library?.Result(SkillCode.Flow(phases),true);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            var uncertain = Count != checkpoint || Progress.Length > 0;
            if (sessions.Count > 0 || (uncertain && index < phases.Length && phases[index].Op == "start"))
                PendingActivity = UiLang.Pick(" 先前启动的操作可能仍在运行。", " An earlier activity may still be running.");
            PausedWorkflow = new(goal, phases, ActiveTarget ?? first, [.. pinned.Take(index)], [.. done],
                sessions, Closures, uncertain, pinned.Count > index, state);
            throw;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Close out only sessions started here AND explicitly paired by
            // the user. Never replay an uncertain stop, or act after takeover.
            var cleanup = new List<string>();
            foreach (var key in sessions.Keys.Reverse().ToArray())
            {
                if (index < phases.Length && !(phases[index].Op == "stop" && phases[index].Reuse == key) &&
                    ActiveTarget?.Active == true && !Held(27) && !Held(1) && !Held(2) && !ModifierHeld())
                {
                    try
                    {
                        await End(key);
                        cleanup.Add(UiLang.Pick("已按原要求停止先前启动的操作。", "Stopped the operation started earlier as requested."));
                        continue;
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { }
                }
                cleanup.Add(UiLang.Pick("尚未核实停止状态，请检查 ", "Stop not verified. Check ") + pinned[key - 1].AppLabel);
            }
            if (done.Count>0 && cleanup.Count==0 && sessions.Count==0)
                cleanup.Add(UiLang.Pick($"已完成前 {done.Count} 个阶段。",$"Completed the first {done.Count} phases."));
            var reason = ex is JsonException ? UiLang.Pick("无法读取模型回复。", "Invalid model response.") : UiLang.Diagnostic(ex.Message);
            if (sessions.Count == 0 && LastWorker?.DeliveryHint is { } hint)
                DeliveryHint = hint;
            throw new InvalidOperationException(UiLang.Pick($"第 {index + 1}/{phases.Length} 阶段未完成。", $"Phase {index + 1}/{phases.Length} incomplete. ") +
                reason + " " + string.Join(" ", cleanup), ex);
        }
        finally { if (SharedPointer == null) pointer.Close(); Reveal?.Invoke(); }
    }
}
