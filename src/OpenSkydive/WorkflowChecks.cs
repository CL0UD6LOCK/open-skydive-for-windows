using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    const string FlowTask = "打开计时台开始采样，打开工作台点击标记，然后停止采样";
    static readonly WorkPhase[] Sampler =
    [
        new("start","打开计时台开始采样","计时台"),
        new("operate","打开工作台点击标记","工作台"),
        new("stop","停止采样",Reuse:1)
    ];

    sealed class FlowScript : IPlanner
    {
        public int Calls;
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            var label = Calls++ switch
            {
                0 when goal == Sampler[0].Text => "Start sampling",
                1 when goal == Sampler[1].Text => "标记",
                _ => throw new Exception("Replayed or leaked goal " + goal)
            };
            return Task.FromResult(new Plan([new("click", snapshot.Items.Single(x => x.Name == label).Id)], true));
        }
    }

    sealed class CyclingPlanner : IPlanner
    {
        public int Calls;
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            if (++Calls > 3) return Task.FromResult(new Plan([], true));
            var button = snapshot.Items.Single(b => PairedControl.CanStart(b) || PairedControl.IsStop(b));
            return Task.FromResult(new Plan([new("click", button.Id)], false));
        }
    }

    internal static int WorkflowCheck(Application app, string mode)
    {
        static DeepSeek ConfiguredPlanner()
        {
            var api=File.Exists(ApiSettings.FilePath)?ApiSettings.Load(ApiSettings.FilePath):ApiSettings.Detect();
            return new DeepSeek(api.Key){Api=api};
        }
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var log = mode[2..]+".txt";
            try
            {
                using var timeout = new CancellationTokenSource(mode is "--workflow-drawing-live" or "--skill-workflow-live" ? 190000 : 95000);
                var ct = timeout.Token;
                if(mode=="--draft-live") await ClippedDelivery(log,ct);
                else if(mode=="--binding-test") WorkflowImageBindingChecks.Run();
                else if(mode=="--binding-live")
                {
                    // Planning and revalidation only. No application launch, input or delivery.
                    var model=ConfiguredPlanner();
                    foreach(var goal in new[]{WorkflowImageBindingChecks.LocationRequest,
                        "开始计时台计时，在画图里画一棵树，然后把这张图发到消息台里的设计组里面，最后停止计时",
                        WorkflowImageBindingChecks.LocationRequest})
                    {
                        var phases=WorkPhase.Bind(goal,(await model.Decide(goal,ct)).Workflow);
                        var recipient=goal==WorkflowImageBindingChecks.LocationRequest?"文件传输助手":"设计组";
                        var steps=phases.Where(p=>p.Op!="open").ToArray();
                        if(steps is not [{Op:"start"},{ProducesDrawing:true},{Op:"deliver",Kind:"image"},{Op:"stop"}] ||
                            steps[2].Recipient!=recipient || phases[steps[2].From-1]!=steps[1] ||
                            phases[steps[3].Reuse-1]!=steps[0]) throw new Exception("Invalid handoff");
                        File.AppendAllText(log,$"plan only: {string.Join("/",phases.Select(p=>p.Op))} image from={steps[2].From} to={recipient}\n");
                    }
                }
                else if(mode is "--state-test" or "--state-live")
                    await StateWindows(log,mode=="--state-live",ct);
                else if(mode is "--skill-window-test" or "--skill-window-live")
                    await SkillWindows(log,mode=="--skill-window-live",ct);
                else if (mode is "--execution-test" or "--execution-live")
                    await CheckExecution(log,mode=="--execution-live",ct);
                else if (mode is "--workflow-drawing-live" or "--skill-workflow-live")
                    await WorkflowDrawingCheck(log,ct,mode=="--skill-workflow-live");
                else if (mode is "--workflow-document-test" or "--workflow-document-cold")
                    await WorkflowDocumentCheck(log,ct,mode=="--workflow-document-cold");
                else if (mode is "--workflow-pointer-test" or "--workflow-handoff-test")
                    await WorkflowPointerCheck(log,ct,mode=="--workflow-handoff-test");
                else if (mode == "--workflow-sandbox")
                    await SandboxFlow(log, ct);
                else if (mode == "--workflow-live")
                {
                    var model=ConfiguredPlanner();
                    // Plan only with synthetic data. No real contacts, windows or pixels in the request.
                    foreach (var (goal,recipient) in new[] {
                        (WorkflowImageBindingChecks.Request,"文件传输助手"),
                        ("在画图里画一张帆船简笔画，然后用消息台把它发给小蓝","小蓝"),
                        ("Draw a green triangle in Paint, then send the picture to Alex via Messenger","Alex") })
                    {
                        var phases=WorkPhase.Bind(goal,(await model.Decide(goal,ct)).Workflow);
                        var delivery=phases.Single(p=>p.Op=="deliver");
                        File.AppendAllText(log,$"image delivery: {string.Join(" / ",phases.Select(p=>p.Op))} from={delivery.From} to={delivery.Recipient}\n");
                        if (delivery.Recipient!=recipient || delivery.Kind!="image" || !phases[delivery.From-1].ProducesDrawing)
                            throw new Exception("Image routed to wrong output or recipient");
                    }
                    foreach (var goal in new[] {
                        "打开obs，开始录屏然后完成当前浏览器页面的aim trainer，最后结束录屏，把视频文件发给微信里的文件传输助手",
                        "打开obs然后开始录屏，打开微信给测试联系人甲发一个当前的时间戳，然后关闭录屏",
                        "在计时器开始计时，然后打开记事本写下ABC，最后返回停止计时",
                        "Start sampling in Monitor, then open Notes and type hello, then stop sampling",
                        "打开计算器，接着打开画图",
                        "打开聊天工具给测试联系人甲发一个表情包" })
                    {
                        var watch = Stopwatch.StartNew();
                        var route = await model.Decide(goal, ct);
                        File.AppendAllText(log, $"{watch.ElapsedMilliseconds}ms {route.Mode} {string.Join(" / ", route.Workflow?.Select(p => $"{p.Op}@{p.App}:{p.Text}") ?? [])}\n");
                        if (goal.Contains("表情包")) { if (route.Mode != "operate") throw new Exception("Single operation misrouted"); continue; }
                        var stages = WorkPhase.Bind(goal, route.Workflow);
                        // An explicit open and subsequent reuse are equivalent to
                        // entering the application in the operation itself. Check
                        // the dependencies against the original phase indices.
                        if (goal.Contains("画图")) { if (stages.Length != 2) throw new Exception("Dropped application"); continue; }
                        var actions=stages.Where(p=>p.Op!="open").ToArray();
                        int start=Array.FindIndex(stages,p=>p.Op=="start")+1;
                        if (goal.Contains("aim trainer"))
                        {
                            if (actions is not [{ Op:"start" },{ Op:"operate", App:"current", Browser:true, TurnBased:true },
                                { Op:"stop" }, { Op:"deliver", Kind:"video", Recipient:"文件传输助手" }] ||
                                actions[2].Reuse!=start || actions[3].From!=start)
                                throw new Exception("Incomplete dependencies " + JsonSerializer.Serialize(stages));
                            continue;
                        }
                        if (actions is not [{ Op:"start" },{ Op:"operate" },{ Op:"stop" }] || actions[2].Reuse!=start)
                            throw new Exception("Missing phases");
                        if (goal.Contains("时间戳") && DirectMessage.Parse(actions[1].Text) is not { To:"测试联系人甲", Content:"一个当前的时间戳" })
                            throw new Exception("Contaminated message");
                    }
                    ControlRef ButtonStub(int id, string label) => new(id, "Button", label, default, null!, false, false);
                    if (await model.SelectStart("开始录屏", [ButtonStub(1,"Start Streaming"), ButtonStub(2,"Start Recording"), ButtonStub(3,"Stop Tracking")], ct) != 2)
                        throw new Exception("Selected wrong control");
                }
                else
                {
                    if (AppCatalog.RunningProducts([new(0,Environment.ProcessId,"Example64","")],
                        ["Example"], ct).Count != 0) throw new Exception("Matched by suffix alone");
                    if (AppCatalog.RunningProducts([new(0,Environment.ProcessId,"Example64","")],
                        ["Example64"], ct).Count != 1) throw new Exception("Ignored exact process name");
                    static void Reject(WorkPhase[] plan)
                    {
                        try { WorkPhase.Bind(FlowTask, plan); }
                        catch (InvalidOperationException) { return; }
                        throw new Exception("Invalid workflow accepted");
                    }
                    Reject([Sampler[0], Sampler[2]]);
                    Reject([Sampler[0], Sampler[1], Sampler[2] with { Reuse=2 }]);
                    Reject([Sampler[0], Sampler[1] with { Text = "打开工作台点击删除" }, Sampler[2]]);
                    Reject([Sampler[0], Sampler[1], Sampler[1], Sampler[2]]);
                    Reject([Sampler[0], Sampler[1], Sampler[2] with { Op="operate" }]);
                    Reject([Sampler[0] with { App="随意虚构" }, Sampler[1], Sampler[2]]);
                    CheckWorkflowGrounding();
                    var report=FailureSummary.Format(new InvalidOperationException("private-payload"),
                        new Agent(new FlowScript(),_=>{}),2,4,4800);
                    if (report.Contains("private-payload") || !report.Contains("InvalidOperationException") ||
                        !report.Contains("\"completed\":2")) throw new Exception("Invalid local failure summary");
                    CheckAppIdentity();
                    CheckInferred();
                    WorkflowImageBindingChecks.Run();
                    DrawingCaptureChecks.Run();
                    File.AppendAllText(log,"drawing dependencies and canvas extraction passed\n");
                    AttachmentChecks();
                    await AttachmentWindowCheck(ct,image:true);
                    File.AppendAllText(log,"unnamed image preview, one paste, one local submission and receipt passed\n");
                    await AttachmentWindowCheck(ct,image:true,shortcut:"enter");
                    await AttachmentWindowCheck(ct,shortcut:"ctrl+enter");
                    await AttachmentWindowCheck(ct,shortcut:"enter",loseFocus:true);
                    await AttachmentWindowCheck(ct,stall:true);
                    await ClippedDelivery(log,ct,stall:true);
                    File.AppendAllText(log,"image Enter, file Ctrl+Enter, lost focus, isolated delivery timeout passed\n");
                    CheckCaptureDocument();
                    await WorkflowOutputChecks(ct);
                    File.AppendAllText(log,"output identity and recipient checks passed\n");
                    await CheckRetryBoundaries(ct);
                    File.AppendAllText(log,"checkpoint rejects changed files and uncertain dispatches\n");
                    await AttachmentWindowCheck(ct);
                    File.AppendAllText(log,"one-shot file drop passed\n");
                    await AttachmentWindowCheck(ct,navigate:true);
                    File.AppendAllText(log,"different starting conversation, one selection and one verified file drop passed\n");
                    await AttachmentWindowCheck(ct,repaint:true);
                    File.AppendAllText(log,"one-shot file drop after unrelated repaint passed\n");
                    await AttachmentWindowCheck(ct,reflow:true);
                    File.AppendAllText(log,"three layout changes, one paste, one submit, three pending receipts passed\n");
                    await AttachmentWindowCheck(ct,delayedDialog:true);
                    File.AppendAllText(log,"delayed owned confirmation, one paste and one submit passed\n");
                    await CheckPairedControls(ct);
                    File.AppendAllText(log,"binding, rerender and one-shot pair passed\n");
                    await TestHandoff(false, ct);
                    File.AppendAllText(log,"ordered handoff passed\n");
                    await TestHandoff(true, ct);
                    File.AppendAllText(log,"failed middle cleanup passed\n");
                    await TestHandoff(false, ct, pause:true);
                    File.AppendAllText(log,"pause/resume without replay passed\n");
                }
                File.AppendAllText(log,"PASS\n");
                app.Shutdown(0);
            }
            catch (Exception e) { File.AppendAllText(log,e.ToString()); app.Shutdown(1); }
        };
        return app.Run();
    }

    static async Task CheckRetryBoundaries(CancellationToken ct)
    {
        const string goal = "打开计时台开始采样，然后停止采样，把视频发给消息台里的小蓝";
        var phases = WorkPhase.Bind(goal, [Sampler[0], Sampler[2],
            new("deliver", "把视频发给消息台里的小蓝", "消息台", From:1, Kind:"video", Recipient:"小蓝")]);
        var old = new Target(1,1,"Fixture","Closed");
        var state = new WorkflowState();
        var pause = new WorkflowPause(goal, phases, old, [old,old], ["started","stopped"], [],
            new CloseBudget(), false, false, state) { RetryLookup = true };
        if (!WorkflowPause.Continue("继续") || !WorkflowPause.Continue("resume") || WorkflowPause.Continue("暂停"))
            throw new Exception("Unexpected resume intent");
        string path=Path.GetTempFileName();
        async Task Reject(WorkflowPause invalid)
        {
            try { await invalid.ResolveRetry((_,_)=>throw new Exception("Unexpected app launch on retry"),ct); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Unsafe resume accepted");
        }
        try
        {
            await File.WriteAllTextAsync(path,"first",ct);
            state.Files[1]=WorkflowOutput.TestFile(path);
            await Reject(pause with { Uncertain = true });
            await Reject(pause with { Entered = true });
            await File.AppendAllTextAsync(path,"changed",ct);
            await Reject(pause);
        }
        finally { File.Delete(path); }
    }

    static void CheckWorkflowGrounding()
    {
        const string goal = "打开记录台，开始录音然后在当前窗口画一条线，最后停止录音，把音频发给消息台里的小蓝";
        WorkPhase[] proposal = [
            new("start","ignored proposed text","记录台",Through:2),
            new("operate",App:"current",Through:3,Drawing:true),
            new("stop",Reuse:1,Through:4),
            new("deliver",App:"消息台",Through:5,From:3,Kind:"audio",Recipient:"小蓝")
        ];
        var bound=WorkPhase.Bind(goal,proposal);
        if (bound is not [{Text:"打开记录台，开始录音"},{App:"current",Visual:true,Drawing:true},
            {Reuse:1},{From:1,Recipient:"小蓝"}] || !WorkPhase.Bind(goal,bound).SequenceEqual(bound))
            throw new Exception("Numbered source ranges did not survive revalidation");
        var state=new WorkflowState();
        Target original=new(20,23,"Demo","First");
        state.Pin(bound,[original],new(20,23,[]),null);
        if (state.Origins[("current",false)]!=original) throw new Exception("Lost original window");
        var page=original with {Handle=21,Process="msedge"};
        state.Pin([bound[1] with {Browser=true}],[original,page],new(20,23,[]),null);
        if (state.Origins[("current",true)]!=page) throw new Exception("Did not resolve unique original browser");
        void Reject(params WorkPhase[] altered)
        {
            try { WorkPhase.Bind(goal,altered); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Invalid action or output reference was accepted");
        }
        Reject(proposal[..3]);
        Reject(proposal[0],proposal[1],proposal[2] with {Through=5});
        Reject(proposal[0],proposal[1],proposal[2],proposal[3] with {From=2});
        Reject(proposal[0],proposal[1],proposal[2],proposal[3] with {Recipient="小红"});
        Reject(proposal[0],proposal[1] with {Through=2},proposal[2],proposal[3]);
    }

    // Live planning on local-only WPF fixtures. The button merely adds a
    // row to the test window. No real contacts, screenshots or recordings.
    static async Task SandboxFlow(string log, CancellationToken ct)
    {
        const string goal = "打开采样器开始采样，打开消息台给小蓝发送一个当前的时间戳，最后停止采样";
        var watch = Stopwatch.StartNew();
        var events = new List<string>();
        var model = Live();
        var route = await model.Decide(goal, ct);
        var phases = WorkPhase.Bind(goal, route.Workflow);
        if (phases is not [{ Op:"start" },{ Op:"operate" },{ Op:"stop", Reuse:1 }]) throw new Exception("Bad live route");
        var start = new Button { Content="开始采样", Height=60 };
        var other = new Button { Content="开始同步", Height=60 };
        var choices = new StackPanel { Children = { start, other } };
        var left = new Window { Title="采样器", Width=285, Height=205, Content=choices, Left=90, Top=115 };
        var list = new ListBox { Height=60, Items = { "小蓝" }, SelectedIndex=0 };
        var editor = new TextBox { Height=48, Text="🙂" };
        System.Windows.Automation.AutomationProperties.SetName(editor, "消息输入框");
        var submit = new Button { Content="发送", Height=42 };
        var conversation = new StackPanel();
        var dialog = new StackPanel { Children = { list, conversation, editor, submit } };
        var right = new Window { Title="消息台", Width=375, Height=320, Content=dialog, Left=420, Top=115 };
        Target Make(Window w) => new(new WindowInteropHelper(w).Handle, Environment.ProcessId, w.Title, w.Title);
        start.Click += (_,_) =>
        {
            events.Add(start.Content.ToString()!);
            start.Content = start.Content.Equals("开始采样") ? "停止采样" : "开始采样";
        };
        other.Click += (_,_) => events.Add("wrong");
        submit.Click += (_,_) =>
        {
            events.Add(long.TryParse(editor.Text, out var stamp) && Math.Abs(stamp-DateTimeOffset.Now.ToUnixTimeSeconds()) <= 30 ? "timestamp" : "wrong");
            conversation.Children.Add(new Button { Content="我已发出 " + editor.Text, Height=46 });
            editor.Clear();
        };
        try
        {
            right.Show(); left.Show();
            var first = Make(left);
            await FocusTest(first, ct);
            var agent = new Agent(model, status => File.AppendAllText(log, $"{watch.ElapsedMilliseconds}ms {status}\n"));
            await agent.RunWorkflow(first, goal, phases, (_,_) => Task.FromResult(Make(right)), ct);
            if (!first.Active || agent.LastWorker?.DeliveryVerified != true || events is not ["开始采样","timestamp","停止采样"])
                throw new Exception("Unexpected workflow events");
            File.AppendAllText(log, $"calls={agent.ModelCalls} frames={agent.VisualRounds} ms={watch.ElapsedMilliseconds}\n");
        }
        finally { File.AppendAllText(log,string.Join("/", events)+"\n"); left.Close(); right.Close(); }
    }

    static async Task TestHandoff(bool fail, CancellationToken ct, bool pause = false)
    {
        var events = new List<string>();
        var a = new Button { Content="Start sampling", Margin = new Thickness(12) };
        var b = new Button { Content="标记", Margin = new Thickness(12) };
        var left = new Window { Title="计时台", Width=290, Height=148, Content=a, Left=100, Top=110 };
        var right = new Window { Title="工作台", Width=290, Height=148, Content=b, Left=450, Top=110 };
        Target Make(Window w) => new(new WindowInteropHelper(w).Handle, Environment.ProcessId, "Test", w.Title);
        a.Click += (_,_) => {
            var start = a.Content.Equals("Start sampling");
            a.Content = start ? "Stop sampling" : "Start sampling";
            events.Add(start ? "start" : "stop");
        };
        b.Click += (_,_) => events.Add("mark");
        try
        {
            right.Show(); left.Show();
            var first = Make(left);
            await FocusTest(first, ct);
            var script = new FlowScript();
            var agent = new Agent(script, _ => {});
            using var segment = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var entered = 0;
            Task<Target> Resolve(WorkPhase phase, CancellationToken token)
            {
                if (pause && !segment.IsCancellationRequested)
                {
                    segment.Cancel();
                    token.ThrowIfCancellationRequested();
                }
                if (phase.App != "工作台" || entered++ != 0) throw new Exception("Unexpected lookup");
                if (fail) throw new InvalidOperationException("simulated failure");
                return Task.FromResult(Make(right));
            }
            try
            {
                await agent.RunWorkflow(first, FlowTask, Sampler, Resolve, segment.Token);
                if (fail || pause) throw new Exception("Failure swallowed");
            }
            catch (InvalidOperationException ex) when (fail && ex.Message.Contains("simulated failure"))
            {
                if (agent.PausedWorkflow != null) throw new Exception("Retried a workflow after emergency cleanup");
            }
            catch (OperationCanceledException) when (pause)
            {
                if (agent.PausedWorkflow is not { Uncertain:false, Results.Length:1 } state ||
                    agent.Count != 1 || events is not ["start"]) throw new Exception("Lost pause checkpoint");
                agent = new Agent(script, _ => {}) { Closures=state.Closures };
                await agent.RunWorkflow(first, state.Goal, state.Phases, Resolve, ct, state);
            }
            if (entered != 1 || !first.Active || script.Calls != (fail ? 1 : 2) ||
                agent.Count != (fail || pause ? 2 : 3) || string.Join(",",events) != (fail ? "start,stop" : "start,mark,stop"))
                throw new Exception($"Bad handoff: {string.Join(",",events)} calls={script.Calls} count={agent.Count}");
            if (!fail && !pause)
            {
                events.Clear();
                var cycling = new CyclingPlanner();
                var fallback = new Agent(cycling, _ => {});
                await fallback.Run(first, "执行一次采样周期", ct);
                if (cycling.Calls != 4 || events is not ["start","stop"] || fallback.Count != 2)
                    throw new Exception("Single-window planner was allowed to oscillate");
            }
        }
        finally { left.Close(); right.Close(); }
    }
}
