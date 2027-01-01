using System.Windows.Automation;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class StaleProbe(bool permanent) : IPlanner
    {
        public int Calls;
        int originalId, rejectedId;
        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (++Calls > 1 + ExecutionLoop.MaxReplans) throw new Exception("Unbounded retries for missing controls");
            if (permanent) return Task.FromResult(new Plan([new Step("click", int.MaxValue)], true));

            var field = view.Items.Single(i => i.Name == "练习内容");
            var confirm = new Step("click", view.Items.Single(i => i.Name == "确认输入").Id);
            if (Calls == 1)
            {
                originalId = field.Id;
                return Task.FromResult(new Plan([new Step("click", originalId)], false));
            }
            if (Calls == 2)
            {
                if (field.Id == originalId) throw new Exception("Expected renumbered controls");
                rejectedId = field.Id;
                // Even the valid first click must be discarded when a later
                // step refers to the previous observation's input field.
                return Task.FromResult(new Plan([confirm, new Step("type", originalId, "X")], true));
            }
            if (Calls != 3 || field.Id == rejectedId || !field.Focused ||
                !history.Any(h => h.Contains($"id={originalId}")))
                throw new Exception("Missing fresh focus or stale-ID feedback");
            return Task.FromResult(new Plan([new Step("type", field.Id, "D", Append: true), confirm], true));
        }
    }

    static async Task CheckStaleControls(Target target, CancellationToken ct)
    {
        var translated = new Step("search", 4, "The Night Sky") { Mention = "夜空" };
        const string request = "去资料库里找夜空";
        if (!Agent.QueryMatches(request, translated, true, "夜空") ||
            Agent.QueryMatches(request, translated, true, "另一部作品") ||
            Agent.QueryMatches(request, translated, false, "夜空") ||
            Agent.QueryMatches(request, translated with { Text = "https://example.org" }, true, "夜空") ||
            !Agent.QueryMatches("查找春夏秋冬", new Step("search", 2, "春夏：秋冬"), true) ||
            !LegacyCheck.QueryFocus(0x40100204) ||
            new[] { 0, 5, 0x44, 0x8004, 0x10004, 0x20000004 }.Any(LegacyCheck.QueryFocus))
            throw new Exception("Query grounding or focused provider state");
        int revision = 0;
        var planner = new StaleProbe(false);
        var agent = new Agent(planner, _ => { })
        {
            Controls = new ControlReader
            {
                Inspect = (window, token) =>
                {
                    var view = Desktop.Inspect(window, token);
                    int offset = 1000 * Interlocked.Increment(ref revision);
                    return view with { Items = view.Items.Select(i => i with { Id = i.Id + offset }).ToList() };
                }
            }
        };
        await agent.Run(target, "在练习内容末尾追加 D 并确认输入", ct);
        var label = await Task.Run(() => AutomationElement.FromHandle(target.Handle).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "Result")).Current.Name, ct);
        if (label != "已确认 2 次 · ABCD" || planner.Calls != 3 || agent.Count != 3 || agent.Dispatched.Count != 3 ||
            agent.VisualRounds != 0)
            throw new Exception("Stale control recovery skipped or replayed an action");

        var broken = new StaleProbe(true);
        var bounded = new Agent(broken, _ => { }, autoVision: true);
        try { await bounded.Run(target, "查看控件", ct); throw new Exception("Accepted a nonexistent control"); }
        catch (InvalidOperationException ex) when (ex.InnerException is ObserveAgain { Reason: Obstacle.MissingControl } retry &&
            retry.Message.Contains($"id={int.MaxValue}") && broken.Calls == 1 + ExecutionLoop.MaxReplans &&
            bounded.VisualRounds > 0 && bounded.Count == 0 && bounded.Dispatched.Count == 0) { }
    }
}
