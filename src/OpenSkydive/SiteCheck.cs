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
        bool submitted;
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
            if (!submitted && view.Location?.Host == "www.bilibili.com" && edits.Length > 0)
            {
                var input = edits.FirstOrDefault(c => c.Name.Contains("搜"));
                if (input == null) throw new InvalidOperationException("测试未定位搜索框。");
                var p = await Task.Run(() => Desktop.Locate(target, input, ct), ct);
                File.AppendAllText("site-trace.txt", $"editCenter={p == input.Rect.Center} searchLabel={input.Name.Contains("搜")}\n");
                submitted = true;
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
            var agent = new Agent(check, _ => { }, (message, point, token) => false);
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
