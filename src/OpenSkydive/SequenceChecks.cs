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
    // Planning-only evaluation with synthetic text. No target enumeration,
    // launching, closing, typing, or actual external message submissions.
    internal static async Task<int> StageMatrix()
    {
        var cases = new (string Goal, string App, string Plan, string? Question)[]
        {
            ("关闭chrome的第一个Gemini标签页，然后最大化再在第二个Gemini标签页问Gemini今天星期几，最后最小化chrome",
                "chrome", "close maximize select ask minimize", "今天星期几"),
            ("在 Edge 里切到日历标签页，先最大化，再还原窗口大小", "msedge", "select maximize restore", null),
            ("把当前窗口铺满工作区然后收进任务栏", "current", "maximize minimize", null),
            ("在 Chrome 的第二个助手标签页问助手明天几号，随后切到日历标签页", "chrome", "select ask select", "明天几号"),
            ("把记事本最大化，输入 SKY47，最后最小化记事本", "notepad", "maximize operate minimize", null),
            ("Maximize the current window, restore it to normal size, then minimize it", "current", "maximize restore minimize", null),
            ("把当前窗口还原到普通大小，点击帮助按钮，然后把窗口撑满工作区", "current", "restore operate maximize", null),
            ("先定位到 Chrome 里的周报标签页，再全屏，最后最小化 Chrome", "chrome", "select fullscreen minimize", null),
        };
        using var timeout = new CancellationTokenSource(100000);
        int passed = 0;
        List<string> log = [];
        foreach (var (i, test) in cases.Index())
        {
            List<string> planned = [];
            try
            {
                var model = new DeepSeek(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY") ?? throw new Exception("missing key"))
                    { ObservePlan = d => planned.Add(JsonSerializer.Serialize(d.Stages, new JsonSerializerOptions
                        { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) };
                var route = await model.Decide(test.Goal, timeout.Token);
                var plan = TaskStage.Validate(test.Goal, route);
                string ops = string.Join(" ", plan.Select(s => s.Op));
                if (route.App.Equals(test.App, StringComparison.OrdinalIgnoreCase) && ops == test.Plan &&
                    route.Mode == (plan.Any(s => s.UsesTabStrip) ? "browserSteps" : "desktopSteps") &&
                    plan.SingleOrDefault(s => s.Op == "ask")?.Question == test.Question)
                    passed++;
                else log.Add($"case={i} {JsonSerializer.Serialize(route)}");
            }
            catch (Exception ex) { log.Add($"case={i} {ex.Message} {string.Join(" => ", planned)}"); }
        }
        log.Insert(0, $"ok={passed == cases.Length} passed={passed}/{cases.Length} planningOnly=True");
        File.WriteAllLines("stage-matrix-live.txt", log);
        return passed == cases.Length ? 0 : 1;
    }

    sealed class PlanReplies(params object[] replies) : HttpMessageHandler
    {
        public int Calls;
        public Action<int, string>? Inspect { get; init; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (Inspect != null) Inspect(Calls + 1, await req.Content!.ReadAsStringAsync(ct));
            var content = JsonSerializer.Serialize(replies[Calls++]);
            return new HttpResponseMessage
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } })
            };
        }
    }

    internal static int PlanTest()
    {
        const string log = "plan-test.txt";
        const string goal = "把浏览器里的周报那页叉掉，窗口铺满工作区，去日历那页，让助手回答明天几号";
        TaskStage[] steps = [new("close", Part:1), new("maximize", Part:2),
            new("select", Title:"Calendar", Part:3), new("ask", Question:"明天几号", Part:4)];
        var plan = new Decision("browserSteps", "current", Stages: steps);
        void Reject(Decision d)
        {
            try { TaskStage.Validate(goal, d); }
            catch (InvalidOperationException) { return; }
            throw new Exception("执行器接受了未经核实的计划");
        }
        try
        {
            var metric = new VisualCounter("数量", 15, "increase");
            if (metric.Reached(metric) || metric.Reached(null) || metric.Reached(new("其他", 16, "increase")) ||
                !metric.Reached(metric with { Value = 16 }) || !(metric with { Direction = "decrease" }).Reached(metric with { Value = 14 }))
                throw new Exception("跨轮数值判断错误");
            const string creation = "新建一个文档，然后关闭它（不保存）";
            var mistaken = new Decision("operate", "editor", CloseWindow:true);
            var ordered = new Decision("desktopSteps", "editor", Stages:[new("createDocument", Part:1), new("closeWindow", Part:2)]);
            using var retry = new HttpClient(new PlanReplies(mistaken, ordered));
            var fixedRoute = new DeepSeek("test", transport:retry).Decide(creation, default).GetAwaiter().GetResult();
            if (TaskStage.Validate(creation, fixedRoute) is not [{Op:"createdocument"}, {Op:"closewindow"}])
                throw new Exception("新建被错误识别为单独关闭");
            var incomplete = plan with { Stages = [steps[0], steps[1], steps[1], steps[3]] };
            var replies = new PlanReplies(incomplete, plan, new { effects = new object[] { new { op = "close" }, new { op = "ask", question = "明天几号" } } });
            using var client = new HttpClient(replies);
            var result = new DeepSeek("test", transport:client).Decide(goal, default).GetAwaiter().GetResult();
            var grounded = TaskStage.Validate(goal, result);
            if (replies.Calls != 3 || grounded[2].Title != null || grounded[2].Text != "去日历那页")
                throw new Exception("未正确修复或保留原始描述");
            Reject(incomplete);
            Reject(plan);
            const string shared = "在第二个日历标签页问助手下周几号";
            var paired = new Decision("browserSteps", "chrome", Stages: [
                new("select", shared, "日历"), new("ask", shared, Question:"下周几号")]);
            if (TaskStage.Validate(shared, paired).Length != 2) throw new Exception("同一分句的两个不同动作被拒绝");
            try
            {
                TaskStage.Validate(shared, paired with { Stages = [.. paired.Stages!, paired.Stages![1]] });
                throw new Exception("接受了重复提交");
            }
            catch (InvalidOperationException) { }
            const string adjacent = "把桌面窗口铺满接下来还原最后最小化";
            var ranges = new Decision("desktopSteps", "current", Stages: [
                new("maximize", End:7), new("restore", End:12), new("minimize", End:17)]);
            var anchored = TaskStage.Validate(adjacent, ranges);
            if (string.Concat(anchored.Select(s => s.Text)) != adjacent || anchored[1].Text != "接下来还原")
                throw new Exception("按编号还原动作范围失败");
            try
            {
                TaskStage.Validate(adjacent, ranges with { Stages = [new("maximize", End:7), new("restore", End:7)] });
                throw new Exception("接受了重复原文范围");
            }
            catch (InvalidOperationException) { }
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
                var fixedPlan = TaskStage.Validate(request, Run(response));
                if (fixedPlan is not [{ Op:"close" }, { Op:"maximize" }, { Op:"select" }, { Op:"ask", Question:"今天星期几" }] || response.Calls != 2)
                    throw new Exception("未能独立恢复最后一步");
            }
            if (TaskStage.SourceQuestion("请教助手Hello WORLD？", "helloworld?") != "Hello WORLD？" ||
                TaskStage.SourceQuestion("请教助手明天几号", "今天几号") != null)
                throw new Exception("问题原文被改写");
            File.WriteAllText(log, "ok=True repairedOnce=True changedPayloadBlocked=True unreviewedBlocked=True refusalRespected=True punctuationNoRetry=True recoveredTail=True");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(log, ex.ToString()); return 1; }
    }

    internal static int DesktopStages(Application app)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            const string log = "desktop-stages-live.txt";
            using var child = App.OpenPractice("--resizable-sample");
            int result = 1;
            string stage = "plan";
            try
            {
                using var timeout = new CancellationTokenSource(65000);
                var ct = timeout.Token;
                var t = await App.FindPractice(child, ct);
                var model = Live();
                const string goal = "把当前窗口铺满桌面工作区，在练习内容中输入 SKY47 并点击确认输入，然后还原窗口大小，最后最小化";
                var route = await model.Decide(goal, ct);
                stage = JsonSerializer.Serialize(route);
                if (route.Mode != "desktopSteps") throw new Exception("未按桌面步骤执行");
                var plan = TaskStage.Validate(goal, route);
                if (plan.Length < 4 || plan[0].Op != "maximize" || plan[^2].Op != "restore" ||
                    plan[^1].Op != "minimize" || plan[1..^2].Any(s => s.Op != "operate")) throw new Exception("窗口操作遗漏");
                await FocusTest(t, ct);
                var original = Bounds(t.Handle);
                bool expanded = false, restored = false;
                var agent = new Agent(model, s =>
                {
                    stage = s;
                    expanded |= IsZoomed(t.Handle);
                    if (expanded && Bounds(t.Handle) == original && !IsZoomed(t.Handle)) restored = true;
                });
                await agent.Run(t, goal, ct, stages:plan);
                if (!expanded || !restored || !IsIconic(t.Handle) || !agent.ExpectedFocusChange) throw new Exception("窗口状态不符 " + agent.Outcome);
                ShowWindowAsync(t.Handle, 9);
                await Task.Delay(300, ct);
                var value = await Task.Run(() => System.Windows.Automation.AutomationElement.FromHandle(t.Handle).FindFirst(
                    System.Windows.Automation.TreeScope.Descendants, new System.Windows.Automation.PropertyCondition(
                    System.Windows.Automation.AutomationElement.AutomationIdProperty, "Result"))?.Current.Name, ct);
                if (value != "已确认 1 次 · SKY47") throw new Exception("操作结果不符 " + value);
                File.WriteAllText(log, "ok=True desktop=True maximize=True exactEntry=True confirmedOnce=True restored=True minimized=True");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText(log, stage + " " + ex); }
            finally
            {
                if (!child.HasExited) child.CloseMainWindow();
                app.Shutdown(result);
            }
        };
        return app.Run();
    }

    internal static int SequenceTest(Application app, string mode)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            var log = mode + ".txt";
            bool moving = mode == "moving-live";
            bool maximize = mode != "sequence-live" && !moving;
            bool minimize = moving || mode is "compound-live" or "draft-live";
            bool draft = mode == "draft-live";
            int result = 1;
            Target? target = null;
            string phase = "plan";
            try
            {
                using var timeout = new CancellationTokenSource(80000);
                var ct = timeout.Token;
                var goal = mode switch
                {
                    "moving-live" => "关闭chrome的第一个Gemini标签，然后进入第二个Gemini页面，问Gemini今天星期几，然后最小化chrome",
                    "compound-live" or "draft-live" => "关闭chrome的第一个Gemini标签页，然后最大化再在第二个Gemini标签页问Gemini今天星期几，最后最小化chrome",
                    "casual-live" => "关掉chrome的第一个Gemini标签页，然后最大化，进入最后一个Gemini标签页，去问问Gemini今天星期几",
                    "maximize-live" => "关掉chrome的第一个Gemini标签页，然后最大化，进入最后一个Gemini标签页，问Gemini今天星期几",
                    "semantic-live" => "把谷歌浏览器里最左边的Gemni那页叉掉，把窗口撑满桌面但保留任务栏，去最右边的Gemni那页，让Gemini回答今天星期几",
                    _ => "关闭chrome的第二个Gemini标签页，然后打开第一个Gemini标签页，接着全屏，问Gemini今天星期几"
                };
                var model = Live();
                var decision = await model.Decide(goal, ct);
                phase = JsonSerializer.Serialize(decision);
                var steps = TaskStage.Validate(goal, decision);
                if (mode == "semantic-live" && (steps[0].Reviewed == null || steps[^1].Reviewed == null))
                    throw new Exception("缺少独立意图复核");
                if (decision.App != "chrome" || (moving
                    ? steps is not [{ Op:"close" }, { Op:"select" }, { Op:"ask", Question:"今天星期几" }, { Op:"minimize" }]
                    : minimize
                    ? steps is not [{ Op:"close" }, { Op:"maximize" }, { Op:"select" }, { Op:"ask", Question:"今天星期几" }, { Op:"minimize" }]
                    : maximize
                    ? steps is not [{ Op:"close" }, { Op:"maximize" }, { Op:"select" }, { Op:"ask", Question:"今天星期几" }]
                    : steps is not [{ Op:"close" }, { Op:"select" }, { Op:"fullscreen" }, { Op:"ask", Question:"今天星期几" }]))
                    throw new Exception("步骤或问题缺失");
                foreach (var invalid in new[] { steps[..1], steps[..3], steps.Reverse().ToArray(),
                    steps.Select(s => s.Op == "ask" ? s with { Question = "其他内容" } : s).ToArray() })
                {
                    try { TaskStage.Validate(goal, decision with { Stages = invalid }); throw new Exception("错误计划被接受"); }
                    catch (InvalidOperationException) { }
                }
                phase = "fixture";
                var dir = Directory.CreateDirectory(id).FullName;
                List<Uri> pages = [];
                string[] names = ["新标签页", "Google Gemini", "测试搜索", "新标签页", "日历", "Google Gemini", "新标签页", "测试文档"];
                // Three matches distinguish the original second member from
                // both "last" and the new second member after removal.
                if (minimize) names[6] = "Google Gemini";
                foreach (var (i, name) in names.Index())
                {
                    var path = Path.Combine(dir, $"{i}.html");
                    await File.WriteAllTextAsync(path, $$"""
                        <!doctype html><meta charset="utf-8"><title>{{id}} {{name}}</title>
                        <style>.placeholder:before{position:absolute;content:attr(data-hint);color:#999;pointer-events:none}</style>
                        <input type="search" aria-label="搜索历史对话">
                        <section style="position:relative;margin:70px">
                        <div role="textbox" aria-label="向 {{name}} 提问" contenteditable="true" style="padding:30px;border:2px solid"
                            class="{{(moving ? "placeholder" : "")}}" data-hint="Escribe aquí">{{(moving ? "<p style='margin:0'><br></p>" : draft ? "保留的草稿" : "")}}</div>
                        <span role="img" aria-label="覆盖中心区域" style="display:{{(moving ? "block" : "none")}};position:absolute;left:36%;right:36%;top:0;bottom:0;background:silver"></span>
                        </section>
                        <script>
                        let submissions=0;
                        document.querySelector('[role=textbox]').oninput=e=>e.currentTarget.classList.remove('placeholder');
                        document.querySelector('[role=textbox]').onkeydown=e=>{
                            if(e.key!=='Enter')return;
                            e.preventDefault();
                            document.title='{{id}} received-'+{{i}}+'-'+(++submissions)+'-'+e.currentTarget.innerText.trim();
                            const input=e.currentTarget;
                            setTimeout(()=>{
                                if ({{(moving ? "true" : "false")}}) {
                                    input.innerHTML="<p style='margin:0'><br></p>";
                                    input.classList.add('placeholder');
                                } else input.textContent='';
                            },{{(moving ? 2200 : 0)}});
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
                Agent.Strip? beforeMinimize = null;
                int reaims = 0;
                bool moved = false;
                async Task ShiftDuringMove()
                {
                    await Task.Delay(55);
                    if (ct.IsCancellationRequested || !target.Active || !Title(target.Handle).Contains(id)) return;
                    var b = Bounds(target.Handle);
                    moved = SetWindowPos(target.Handle, 0, b.Left, b.Top + (b.Top > 180 ? -165 : 165), 0, 0, 0x15);
                }
                var agent = new Agent(model, s =>
                {
                    phase = s;
                    if (s.StartsWith("输入框移动了")) reaims++;
                    if (!minimize || !s.StartsWith($"第 {steps.Length}/{steps.Length} 步")) return;
                    // Verify the accessible strip while it is still on screen.
                    // The completed test must never unminimize or reclaim focus.
                    if (IsZoomed(target.Handle) != maximize || FullScreen(target.Handle))
                        throw new Exception("窗口状态不符");
                    beforeMinimize = Task.Run(() => Agent.ReadStrip(target, ct), ct).WaitAsync(TimeSpan.FromSeconds(5), ct).GetAwaiter().GetResult();
                }) { Avoid = point => { if (moving && !moved && phase.StartsWith("第 3/4 步")) _ = ShiftDuringMove(); } };
                try { await agent.Run(target, goal, ct, new Browser(pages[0]), stages: steps); }
                catch (InvalidOperationException ex) when (draft && ex.Message.Contains("草稿"))
                {
                    var stopped = await Task.Run(() => Agent.ReadStrip(target, ct), ct);
                    if (agent.Count != 3 || !IsZoomed(target.Handle) || IsIconic(target.Handle) ||
                        !before.RemovedOnly(stopped, before.Tabs[1].Id) || stopped.Tabs[stopped.Current].Id != before.Tabs[5].Id ||
                        Title(target.Handle).Contains("received-")) throw new Exception("草稿失败后仍有动作");
                    File.WriteAllText(log, "ok=True partial=3 stoppedOnDraft=True noSubmit=True noMinimize=True noReplay=True");
                    result = 0;
                    return;
                }
                if (draft) throw new Exception("未保留已有草稿");
                if (moving && (!moved || reaims == 0)) throw new Exception($"未实际触发重新定位：移动={moved} 次数={reaims}");
                var removed = maximize || moving ? 1 : 5;
                var active = maximize || moving ? 5 : 1;
                var expected = id + $" received-{active}-1-今天星期几";
                for (int n = 0; n < 15 && !Title(target.Handle).Contains(expected); n++) await Task.Delay(100, ct);
                if ((minimize ? !IsIconic(target.Handle) || !agent.ExpectedFocusChange :
                    maximize ? !IsZoomed(target.Handle) || FullScreen(target.Handle) : !FullScreen(target.Handle))
                    || !Title(target.Handle).Contains(expected) || agent.Count != steps.Length)
                    throw new Exception($"未完整执行 {agent.Count} {agent.Outcome} full={FullScreen(target.Handle)} match={Title(target.Handle).Contains(expected)}");
                if (!minimize) target.Guard(ct);
                if (!maximize && !moving)
                {
                    ToggleFullScreen();
                    await Task.Delay(700, ct);
                }
                var after = minimize ? beforeMinimize ?? throw new Exception("未观察到最小化之前的标签") :
                    await Task.Run(() => Agent.ReadStrip(target, ct), ct);
                if (!before.RemovedOnly(after, before.Tabs[removed].Id) || after.Tabs[after.Current].Id != before.Tabs[active].Id)
                    throw new Exception("错误关闭或选中");
                File.WriteAllText(log, $"ok=True live=True incompleteRejected=True removedOnly={removed+1} selectedOriginal={active+1} selectedNow={after.Current+1} maximize={maximize} fullscreen={!maximize && !moving} submissions=1 exactQuestion=True minimized={minimize} reaims={reaims} localOnly=True");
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
