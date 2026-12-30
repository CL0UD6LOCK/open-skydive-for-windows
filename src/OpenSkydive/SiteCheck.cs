using System.Diagnostics;
using System.IO;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Opt-in compatibility check on a public website. No model requests.
    const string Term = "天文科普";
    sealed class SearchCheck(Browser site) : IPlanner
    {
        public bool Found;
        int requested;
        public async Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            var edits = view.Items.Where(c => c.Role == "Edit" && c.Editable).OrderBy(c => c.Rect.Top).ToArray();
            var links = view.Items.Where(c => c.Role == "Hyperlink" && c.Link != null && c.Link.StartsWith("www.bilibili.com/") && (c.Link.Contains("/video/BV") || c.Link.Contains("/video/av")))
                .OrderBy(c => c.Rect.Top).ThenBy(c => c.Rect.Left).ToList();
            var searched = view.Location?.Host == "search.bilibili.com" && Uri.UnescapeDataString(view.Location.Query).Contains(Term);
            File.AppendAllText("site-trace.txt", $"host={view.Page?.Host} controls={view.Items.Count} edits={edits.Length} videoLinks={links.Count} searched={searched}\n");
            if (searched && links.Count > 0)
            {
                var first = links[0];
                var p = await Task.Run(() =>
                {
                    site.Check(target, view, first);
                    return Desktop.Locate(target, first, ct);
                }, ct);
                File.AppendAllText("site-trace.txt", $"firstHit=True center={p == first.Rect.Center}\n");
                Found = true;
                return new Plan([], true);
            }
            if (!history.Any(h=>h.Contains("已提交搜索") || h.Contains("Search submitted")) &&
                requested < 3 && view.Location?.Host == "www.bilibili.com" && edits.Length > 0)
            {
                foreach (var e in edits)
                {
                    var pt = e.Rect.Center;
                    var at = await Task.Run(() => System.Windows.Automation.AutomationElement.FromPoint(
                        new System.Windows.Point(pt.X,pt.Y)).Current.ControlType.ProgrammaticName,ct);
                    File.AppendAllText("site-trace.txt", $"field={e.Id} search={e.SearchField} xy={pt.X-view.Bounds.Left},{pt.Y-view.Bounds.Top} at={at}\n");
                }
                var input = edits.FirstOrDefault(c => c.Name.Contains("搜"));
                if (input == null) throw new InvalidOperationException("测试未定位搜索框。");
                // Exercise normal location and recovery in Agent.Dispatch.
                // The read-only preflight used to abort before the agent could
                // reobserve. Never mark a planned search as already submitted.
                requested++;
                return new Plan([new Step("search", input.Id, Term)], false);
            }
            return new Plan([new Step("wait")], false);
        }
    }
    static async Task SiteCheck(bool personal)
    {
        using var timeout = new CancellationTokenSource(48000);
        var ct = timeout.Token;
        var origin = Destination.FromGoal("打开B站")!.Address!;
        var site = new Browser(origin);
        var profile = personal ? null : Path.GetFullPath("Private-" + Guid.NewGuid().ToString("N"));
        var t = await Browser.Launch(origin, ct, profile, BrowserKind.Edge);
        try
        {
            await Task.Delay(1400, ct);
            try { await FocusTest(t, ct); }
            catch (InvalidOperationException) { await t.Activate(ct); }
            await site.WaitReady(t, ct);
            await Task.Delay(2400, ct);
            var check = new SearchCheck(site);
            var agent = new Agent(check, msg => File.AppendAllText("site-trace.txt", msg+"\n"));
            var pos = Pointer();
            await agent.Run(t, "搜索" + Term, ct, site);
            if (!check.Found || agent.Count != 1) throw new InvalidOperationException("未验证搜索结果。");
            File.WriteAllText("site-check.txt", $"ok=True search=True firstLinkHit=True primaryUnchanged={pos == Pointer()}");
        }
        finally
        {
            if (!personal && Pid(t.Handle) == t.Pid)
            {
                using var process = Process.GetProcessById(t.Pid);
                if (process.MainWindowHandle == t.Handle) process.CloseMainWindow();
            }
        }
    }
}
