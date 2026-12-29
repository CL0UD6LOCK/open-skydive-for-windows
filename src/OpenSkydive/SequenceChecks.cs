using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class PlanReplies(params object[] replies) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var content = JsonSerializer.Serialize(replies[Calls++]);
            return Task.FromResult(new HttpResponseMessage
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } })
            });
        }
    }

    internal static int PlanTest()
    {
        const string log = "plan-test.txt";
        const string goal = "把浏览器里的周报那页叉掉，窗口铺满工作区，去日历那页，让助手回答明天几号";
        BrowserStage[] steps = [new("close", Part:1), new("maximize", Part:2),
            new("select", Title:"Calendar", Part:3), new("ask", Question:"明天几号", Part:4)];
        var plan = new Decision("browserSteps", "current", Stages: steps);
        void Reject(Decision d)
        {
            try { BrowserStage.Validate(goal, d); }
            catch (InvalidOperationException) { return; }
            throw new Exception("执行器接受了未经核实的计划");
        }
        try
        {
            var incomplete = plan with { Stages = [steps[0], steps[1], steps[1], steps[3]] };
            var replies = new PlanReplies(incomplete, plan, new { effects = new object[] { new { op = "close" }, new { op = "ask", question = "明天几号" } } });
            using var client = new HttpClient(replies);
            var result = new DeepSeek("test", transport:client).Decide(goal, default).GetAwaiter().GetResult();
            var grounded = BrowserStage.Validate(goal, result);
            if (replies.Calls != 3 || grounded[2].Title != null || grounded[2].Text != "去日历那页")
                throw new Exception("未正确修复或保留原始描述");
            Reject(incomplete);
            Reject(plan);
            Reject(result with { Stages = [.. grounded[..3], grounded[3] with { Question = "几号" }] });
            using var denied = new HttpClient(new PlanReplies(plan, new { effects = new[] { new { op = "none" }, new { op = "none" } } }));
            try
            {
                new DeepSeek("test", transport:denied).Decide(goal, default).GetAwaiter().GetResult();
                throw new Exception("复核未通过仍返回可执行计划");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("操作范围")) { }
            const string request = "关闭浏览器的第一个周报标签页，然后最大化，进入最后一个周报标签页，去问问助手今天星期几";
            var normal = new Decision("browserSteps", "current", Stages: [
                new("close", Part:1), new("maximize", Part:2), new("select", Part:3), new(" ASK ", Question:"“今天 星期几？”", Part:4)]);
            Decision Run(PlanReplies mock)
            {
                using var api = new HttpClient(mock);
                return new DeepSeek("test", transport:api).Decide(request, default).GetAwaiter().GetResult();
            }
            var direct = new PlanReplies(normal);
            if (Run(direct).Stages![3].Question != "今天星期几" || direct.Calls != 1)
                throw new Exception("多余标点未直接还原");
            foreach (var name in new[] { "ask", "chat", "page" })
            {
                var bad = normal with { Stages = [.. normal.Stages![..3], new(name, Part:4)] };
                var response = new PlanReplies(bad, new { effects = new[] { new { op = "ask", question = "今天星期几?" } } });
                var fixedPlan = BrowserStage.Validate(request, Run(response));
                if (fixedPlan is not [{ Op:"close" }, { Op:"maximize" }, { Op:"select" }, { Op:"ask", Question:"今天星期几" }] || response.Calls != 2)
                    throw new Exception("未能独立恢复最后一步");
            }
            if (BrowserStage.SourceQuestion("请教助手Hello WORLD？", "helloworld?") != "Hello WORLD？" ||
                BrowserStage.SourceQuestion("请教助手明天几号", "今天几号") != null)
                throw new Exception("问题原文被改写");
            File.WriteAllText(log, "ok=True repairedOnce=True changedPayloadBlocked=True unreviewedBlocked=True refusalRespected=True punctuationNoRetry=True recoveredTail=True");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(log, ex.ToString()); return 1; }
    }

    internal static int SequenceTest(Application app, string mode)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            var log = mode + ".txt";
            bool maximize = mode != "sequence-live";
            int result = 1;
            Target? target = null;
            string phase = "plan";
            try
            {
                using var timeout = new CancellationTokenSource(80000);
                var ct = timeout.Token;
                var goal = mode switch
                {
                    "casual-live" => "关掉chrome的第一个Gemini标签页，然后最大化，进入最后一个Gemini标签页，去问问Gemini今天星期几",
                    "maximize-live" => "关掉chrome的第一个Gemini标签页，然后最大化，进入最后一个Gemini标签页，问Gemini今天星期几",
                    "semantic-live" => "把谷歌浏览器里最左边的Gemni那页叉掉，把窗口撑满桌面但保留任务栏，去最右边的Gemni那页，让Gemini回答今天星期几",
                    _ => "关闭chrome的第二个Gemini标签页，然后打开第一个Gemini标签页，接着全屏，问Gemini今天星期几"
                };
                var model = Live();
                var decision = await model.Decide(goal, ct);
                phase = JsonSerializer.Serialize(decision);
                var steps = BrowserStage.Validate(goal, decision);
                if (mode == "semantic-live" && (steps[0].Reviewed == null || steps[^1].Reviewed == null))
                    throw new Exception("缺少独立意图复核");
                if (decision.App != "chrome" || (maximize
                    ? steps is not [{ Op:"close" }, { Op:"maximize" }, { Op:"select" }, { Op:"ask", Question:"今天星期几" }]
                    : steps is not [{ Op:"close" }, { Op:"select" }, { Op:"fullscreen" }, { Op:"ask", Question:"今天星期几" }]))
                    throw new Exception("步骤或问题缺失");
                foreach (var invalid in new[] { steps[..1], steps[..3], steps.Reverse().ToArray(),
                    new[] { steps[0], steps[1], steps[2], steps[3] with { Question = "其他内容" } } })
                {
                    try { BrowserStage.Validate(goal, decision with { Stages = invalid }); throw new Exception("错误计划被接受"); }
                    catch (InvalidOperationException) { }
                }
                phase = "fixture";
                var dir = Directory.CreateDirectory(id).FullName;
                List<Uri> pages = [];
                string[] names = ["新标签页", "Google Gemini", "测试搜索", "新标签页", "日历", "Google Gemini", "新标签页", "测试文档"];
                foreach (var (i, name) in names.Index())
                {
                    var path = Path.Combine(dir, $"{i}.html");
                    await File.WriteAllTextAsync(path, $$"""
                        <!doctype html><meta charset="utf-8"><title>{{id}} {{name}}</title>
                        <input type="search" aria-label="搜索历史对话">
                        <div role="textbox" aria-label="向 {{name}} 提问" contenteditable="true" style="margin:70px;padding:30px;border:2px solid"></div>
                        <script>
                        let submissions=0;
                        document.querySelector('[role=textbox]').onkeydown=e=>{
                            if(e.key!=='Enter')return;
                            e.preventDefault();
                            document.title='{{id}} received-'+{{i}}+'-'+(++submissions)+'-'+e.currentTarget.innerText.trim();
                            e.currentTarget.textContent='';
                        };
                        </script>
                        """, ct);
                    pages.Add(new Uri(path));
                }
                target = await Browser.Launch(pages[0], ct, Path.Combine(dir, "profile"), BrowserKind.Chrome, id, pages.Skip(1).ToArray(), true);
                await FocusTest(target, ct);
                var before = await Task.Run(() => Agent.ReadStrip(target, ct), ct);
                if (!before.Names.SequenceEqual(names.Select(n => id + " " + n))) throw new Exception("测试标签顺序异常");
                if (before.Current != 7) before = await Agent.SelectTab(target, before, 7, ct);
                var agent = new Agent(model, s => phase = s);
                await agent.Run(target, goal, ct, new Browser(pages[0]), stages: steps);
                var removed = maximize ? 1 : 5;
                var active = maximize ? 5 : 1;
                var expected = id + $" received-{active}-1-今天星期几";
                for (int n = 0; n < 15 && !Title(target.Handle).Contains(expected); n++) await Task.Delay(100, ct);
                if ((maximize ? !IsZoomed(target.Handle) || FullScreen(target.Handle) : !FullScreen(target.Handle))
                    || !Title(target.Handle).Contains(expected) || agent.Count != 4)
                    throw new Exception($"未完整执行 {agent.Count} {agent.Outcome} full={FullScreen(target.Handle)} match={Title(target.Handle).Contains(expected)}");
                target.Guard(ct);
                if (!maximize)
                {
                    ToggleFullScreen();
                    await Task.Delay(700, ct);
                }
                var after = await Task.Run(() => Agent.ReadStrip(target, ct), ct);
                if (!before.RemovedOnly(after, before.Tabs[removed].Id) || after.Tabs[after.Current].Id != before.Tabs[active].Id)
                    throw new Exception("错误关闭或选中");
                File.WriteAllText(log, $"ok=True live=True incompleteRejected=True removedOnly={removed+1} selectedOriginal={active+1} selectedNow={after.Current+1} maximize={maximize} fullscreen={!maximize} submissions=1 exactQuestion=True localOnly=True");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText(log, $"{phase} {ex}"); }
            finally
            {
                if (target != null && Pid(target.Handle) == target.Pid && Title(target.Handle).Contains(id))
                {
                    using var proc = Process.GetProcessById(target.Pid);
                    if (proc.MainWindowHandle == target.Handle) proc.CloseMainWindow();
                }
                app.Shutdown(result);
            }
        };
        return app.Run();
    }
}
