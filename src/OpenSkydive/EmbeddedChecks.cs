using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

internal static partial class LegacyCheck
{
    internal static string Probe(Pt point)
    {
        if (AccessibleObjectFromPoint(point,out var node,out var child)!=0 || child is not int id) return "no hit";
        var state=(int)node.get_accState(id);
        var role=(int)node.get_accRole(id);
        var value = Usable(state) && role is 42 or 46 ? node.get_accValue(id)?.Length : null;
        return $"msaa role={role} flags={state:X} length={value} focusSelf={node.accFocus is int n && n==id}";
    }
}

internal static partial class Acceptance
{
    // Live, explicitly opted-in integration check. The planner sees the
    // complete request but can only focus a search box and submit a query.
    const string SearchGoal = "打开steam下载空洞骑士丝之歌";
    const string TitleQuery = "空洞骑士丝之歌";
    sealed class ReachedResults : Exception;
    sealed class SearchBoundary(DeepSeek model, Action<string> log, bool inspect) : IPlanner
    {
        public bool Submitted;
        public bool ChoseResult;
        int calls;
        public async Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (++calls > 8) throw new Exception("Observation limit");
            log("controls=" + string.Join(" ",view.Items.Select(c=>$"{c.Id}.{c.Role}{(c.SearchField?"S":"")}{(c.Focused?"F":"")}{(c.Editable?"E":"")}")) + " image="+(view.Image!=null));
            if (view.Items.FirstOrDefault(i=>i.SearchField) is {} input)
                log(await Task.Run(()=>LegacyCheck.Probe(input.Rect.Center),ct).WaitAsync(TimeSpan.FromSeconds(2),ct));
            if (calls > 1 || inspect)
            {
                var watch = Stopwatch.StartNew();
                try
                {
                    var summary = await Task.Run(() =>
                    {
                        var e = UI.FocusedElement;
                        if (e == null) return "no focus";
                        var c = e.Current;
                        if (c.IsPassword) return "protected";
                        return $"focus={c.ControlType.ProgrammaticName} samePid={c.ProcessId==t.Pid} active={c.HasKeyboardFocus} enabled={c.IsEnabled} off={c.IsOffscreen} valuePattern={e.TryGetCurrentPattern(ValuePattern.Pattern,out var p)} readonly={(p as ValuePattern)?.Current.IsReadOnly} search={Desktop.IsSearch(c.Name)} box={c.BoundingRectangle.Width}x{c.BoundingRectangle.Height}";
                    },ct).WaitAsync(TimeSpan.FromSeconds(2),ct);
                    log(summary+" ms="+watch.ElapsedMilliseconds);
                }
                catch(Exception ex) when (ex is not OperationCanceledException) { log("focus-check="+ex.GetType().Name); }
            }
            if (inspect && calls > 1) throw new ReachedResults();
            if (inspect)
            {
                var field = view.Items.First(c=>c.SearchField);
                return new Plan([new Step("click",field.Id)],false);
            }
            foreach (var link in view.Items.Where(i => i.Name.Contains("Silksong")))
                log($"candidate={link.Id} label={link.Name}");
            var result = await model.Next(goal,t,view,history,ct);
            log($"plan={string.Join(",",result.Actions.Select(a=>$"{a.Op}#{a.Id}"))} finish={result.Finish} vision={result.NeedVision} issue={!string.IsNullOrEmpty(result.Problem)}");
            foreach (var a in result.Actions)
            {
                var field = view.Items.FirstOrDefault(c=>c.Id==a.Id);
                if (a.Op == "wait") continue;
                if (a.Op=="click" && field is {Role:"Hyperlink"} && field.Name.Contains("Hollow Knight: Silksong") &&
                    !field.Name.Contains("Soundtrack",StringComparison.OrdinalIgnoreCase))
                {
                    ChoseResult=true;
                    throw new ReachedResults();
                }
                if (Submitted) throw new Exception("Search submitted once. No further input authorized.");
                if (a.Op=="click" && field?.SearchField==true) continue;
                if (a.Op=="point" && view.Image!=null && view.Items.Any(c=>c.SearchField && c.Rect.Contains(WindowImage.PointFor(view.Bounds,a)))) continue;
                if(a.Op is "search" or "type") log("query="+a.Text);
                if (a.Op is "search" or "type" && (field==null || field.SearchField) &&
                    a.Text is TitleQuery or "空洞骑士 丝之歌" or "空洞骑士: 丝之歌" or "空洞骑士：丝之歌" or "Hollow Knight: Silksong" or "Silksong" or "丝之歌")
                {
                    if ((field is {Editable:true} or {EmbeddedSearch:true}) && a.Op=="search") Submitted=true;
                    continue;
                }
                if (a.Op=="key" && a.Key=="enter" && view.Items.Any(i=>i.Editable && i.Focused && i.SearchField) &&
                    history.Any(s=>s.Contains("输入") && s.Contains("丝之歌"))) { Submitted=true;continue; }
                throw new Exception("End of authorized search test");
            }
            return result;
        }
    }

    internal static int EmbeddedSearch(Application app, string mode)
    {
        var output=mode[2..]+".txt";
        var timer=Stopwatch.StartNew();
        void Log(string msg)=>File.AppendAllText(output, $"{timer.ElapsedMilliseconds}ms {msg}\n");
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        app.Dispatcher.InvokeAsync(async () =>
        {
            int exit=1;
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(75));
            var ct=cancel.Token;
            var inspect=mode=="--embedded-probe";
            try
            {
                var option=await PackagedApps.Find(new(StringComparer.OrdinalIgnoreCase){"Steam"},ct,true);
                if(option?.Name!="Steam" || option.Library) throw new Exception("Missing registered client");
                var t=await option.Open(ct);
                await t.Activate(ct);
                var model=Live();
                var route=inspect?new Decision("operate",option.Name):await model.Decide(SearchGoal,ct,[option]);
                if(route.Mode!="operate" || AppCatalog.Select([option], route)!=option)throw new Exception("Invalid route");
                var guard=new SearchBoundary(model,Log,inspect);
                var agent=new Agent(guard,Log,true){VisualFirst=route.Visual};
                try { await agent.Run(t,SearchGoal,ct,opened:option); }
                catch (ReachedResults) { }
                Log($"steps={agent.Count} views={agent.VisualRounds} search={guard.Submitted} resultSelected={guard.ChoseResult}");
                if (!inspect && (!guard.ChoseResult || guard.Submitted &&
                    !agent.Dispatched.Any(m => m.Contains("已提交搜索") || m.Contains("Search submitted"))))
                    throw new Exception("Could not verify search + product identification");
                Log("ok=True productClickBlocked=True");
                exit=0;
            }
            catch(Exception e) { Log(e.ToString()); }
            finally { app.Shutdown(exit); }
        });
        return app.Run();
    }
}
