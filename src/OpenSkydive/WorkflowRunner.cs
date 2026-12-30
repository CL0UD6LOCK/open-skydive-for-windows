using System.Text.Json;
using static OpenSkydive.Native;

namespace OpenSkydive;

// In-memory only. A pause can resume at a clean boundary without asking a
// model to reconstruct which window or start button the task owned.
internal sealed record WorkflowPause(string Goal, WorkPhase[] Phases, Target Foreground,
    Target[] CompletedTargets, string[] Results, Dictionary<int, PairedControl> Sessions,
    CloseBudget Closures, bool Uncertain, bool Entered)
{
    internal static bool Continue(string input) => input.Trim().TrimEnd('。', '!', '！', '.').ToLowerInvariant()
        is "继续" or "继续执行" or "接着做" or "继续刚才的任务" or "continue" or "resume";
}

internal sealed partial class DeepSeek
{
    // Previous chat can contain the whole workflow. Keep model settings and
    // preferences but don't expose other phases as instructions to this one.
    internal DeepSeek ForPhase() => new(key, notify: notify, transport: transport)
        { Api = Api, Preferences = Preferences };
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

    async Task<string> OperatePhase(Target target, WorkPhase phase, PointerWindow pointer, CancellationToken ct)
    {
        // A fresh action loop prevents popup stacks, budgets, completion flags,
        // and stale item identifiers from following us across applications.
        var child = new Agent(planner is DeepSeek model ? model.ForPhase() : planner, status, autoVision)
        {
            Avoid = Avoid, Reveal = Reveal, SystemMouse = SystemMouse, SystemDragOnly = SystemDragOnly,
            Closures = Closures, RenewTimeout = RenewTimeout, VisualFirst = phase.Visual,
            NewDocument = phase.NewDocument, Controls = Controls, ActiveTarget = target, SharedPointer = pointer
        };
        phaseWorker = LastWorker = child;
        try
        {
            await child.Run(target, phase.Text, ct);
            if (DirectMessage.Parse(phase.Text) != null && !child.DeliveryVerified)
                throw new InvalidOperationException(UiLang.Pick("未核实新发出的消息，未重复发送。", "Outgoing message not verified. Did not resend."));
            if (child.Count == 0 && child.Outcome == null)
                throw new InvalidOperationException(UiLang.Pick("未观察到本步骤完成。", "No evidence of phase completion."));
            return child.Outcome ?? child.CalculationReport ?? UiLang.Pick($"已操作 {target.AppLabel}", $"Used {target.AppLabel}");
        }
        finally
        {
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
        var pinned = resume?.CompletedTargets.ToList() ?? [];
        var sessions = resume?.Sessions ?? [];
        var done = resume?.Results.ToList() ?? [];
        var pointer = SharedPointer ?? new PointerWindow { Avoid = Avoid };
        int index = done.Count;
        int checkpoint = Count;
        ActiveTarget = first;

        async Task<Target> Enter(Target? bound, WorkPhase phase)
        {
            var from = ActiveTarget!;
            from.Guard(ct);
            if (bound != null && bound.Active) return bound;
            Switching = true;
            try
            {
                var destination = bound ?? await locate(phase, ct);
                if (!from.Active && !destination.Active)
                    throw new InvalidOperationException(UiLang.Pick("切换期间前台已变化。", "Foreground changed during handoff."));
                await SwitchTo(from, destination, ct);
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
        async Task End(int start)
        {
            var session = sessions[start];
            await Enter(pinned[start - 1], phases[start - 1]);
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
                if (part.Op != "stop") target = await Enter(target, part);
                pinned.Add(target!);
                switch (part.Op)
                {
                    case "start":
                        var pair = await BindStart(target!, part.Text, ct);
                        await pair.Start(pointer, () => Mark(UiLang.Pick("已派发开始 · ", "Start dispatched · ") + pair.Label), ct);
                        sessions.Add(index + 1, pair);
                        done.Add(UiLang.Pick("已核实启动 · ", "Started · ") + pair.Label);
                        Reveal?.Invoke();
                        break;
                    case "stop":
                        await End(part.Reuse);
                        done.Add(UiLang.Pick("已核实停止 · ", "Stopped · ") + target!.AppLabel);
                        break;
                    case "open":
                        done.Add(UiLang.Pick("已打开 ", "Opened ") + target!.AppLabel);
                        Mark(done[^1]);
                        break;
                    default:
                        done.Add(await OperatePhase(target!, part, pointer, ct));
                        pinned[index] = LastWorker?.ContextTarget ?? ActiveTarget!;
                        break;
                }
                Dispatched.Add($"✓ {index + 1}/{phases.Length} {done[^1]}");
            }
            Outcome = string.Join("\n", done);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            var uncertain = Count != checkpoint || Progress.Length > 0;
            if (sessions.Count > 0 || (uncertain && index < phases.Length && phases[index].Op == "start"))
                PendingActivity = UiLang.Pick(" 先前启动的操作可能仍在运行。", " An earlier activity may still be running.");
            PausedWorkflow = new(goal, phases, ActiveTarget ?? first, [.. pinned.Take(index)], [.. done],
                sessions, Closures, uncertain, pinned.Count > index);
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
            var reason = ex is JsonException ? UiLang.Pick("无法读取模型回复。", "Invalid model response.") : UiLang.Diagnostic(ex.Message);
            if (sessions.Count == 0 && LastWorker?.DeliveryHint is { } hint)
                DeliveryHint = hint;
            throw new InvalidOperationException(UiLang.Pick($"第 {index + 1}/{phases.Length} 阶段未完成。", $"Phase {index + 1}/{phases.Length} incomplete. ") +
                reason + " " + string.Join(" ", cleanup), ex);
        }
        finally { if (SharedPointer == null) pointer.Close(); Reveal?.Invoke(); }
    }
}
