using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Text.RegularExpressions;
using static OpenSkydive.Native;

namespace OpenSkydive;

public partial class MainWindow
{
    internal DeepSeek FixtureModel()
    {
        var api = CurrentApi();
        return new DeepSeek(api.Key, turns) { Api = api };
    }

    // A chat follow-up in a shared editor must never route another desktop action.
    internal async Task FixtureQuestion(string question, CancellationToken ct)
    {
        var choice = await FixtureModel().Decide(question, ct);
        if (choice.Mode != "reply") throw new InvalidOperationException("追问未路由到对话，未执行其他操作。");
        Message(question, true);
        Reply(question, choice.Answer);
    }

    internal async Task<string> CheckCompactPanel()
    {
        var bar = ActualHeight;
        Goal.Text = "把当前页面整理成一份简短的摘要";
        await Task.Delay(100);
        RenderWindow(this, "single-line.png", 2);
        if (bar > 34 || Math.Abs(ActualHeight - bar) > 1 || Goal.LineCount != 1 || Goal.ViewportHeight < Goal.ExtentHeight)
            throw new InvalidOperationException($"单行高度不正确 {bar} → {ActualHeight}，行数 {Goal.LineCount}");
        Goal.Text = string.Join('\n', Enumerable.Repeat("可滚动的长指令", 10));
        await Task.Delay(100);
        if (ActualHeight > 92 || Goal.ExtentHeight <= Goal.ViewportHeight) throw new InvalidOperationException("长文本未在输入栏内滚动");
        Goal.Clear();
        for (int i = 0; i < 4; i++)
        {
            Message("打开一个空白文档", true);
            Message("已打开空白文档。", false);
        }
        SetConversation(true);
        await Task.Delay(120);
        RenderWindow(this, "chat.png", 2);
        var chat = ActualHeight;
        if (chat > 254 || ThreadView.ScrollableHeight <= 0) throw new InvalidOperationException($"对话高度不正确 {chat}");
        SetConversation(false);
        await Task.Delay(100);
        if (Math.Abs(ActualHeight - bar) > 1) throw new InvalidOperationException("对话收起后未恢复原高度");
        return $"width={ActualWidth:0.#} bar={bar:0.#} chat={chat:0.#}";
    }

    internal async Task<string> CheckGlassResize()
    {
        if (glass == null || layer == null || shape == null) return "static";
        var small = Bounds(hwnd);
        var errors = new List<string>();
        async Task Check(string phase, bool expanded)
        {
            // Let WPF finish SizeToContent without moving or refreshing the panel.
            await Task.Delay(120);
            var panel = Bounds(hwnd);
            var blur = Bounds(layer.Handle);
            var size = new System.Numerics.Vector2(panel.Width, panel.Height);
            if ((expanded ? panel.Height <= small.Height : panel.Height != small.Height) ||
                !IsWindowVisible(layer.Handle) || blur != panel || glass.Size != size || shape.Size != size)
                errors.Add($"{phase}: panel={panel.Height} layer={blur.Height} visual={glass.Size.Y} clip={shape.Size.Y}");
        }
        for (int i = 0; i < 3; i++)
        {
            More.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Check("tools+", true);
            More.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Check("tools-", false);
        }
        SetConversation(true);
        await Check("chat+", true);
        SetConversation(false);
        await Check("chat-", false);
        Settings_Click(this, new RoutedEventArgs());
        await Check("settings+", true);
        Settings_Click(this, new RoutedEventArgs());
        await Check("settings-", false);
        Goal.Text = "one\ntwo\nthree";
        await Check("text+", true);
        Goal.Clear();
        await Check("text-", false);
        WindowState = WindowState.Minimized;
        await Task.Delay(180);
        if (IsWindowVisible(layer.Handle)) errors.Add("minimized: glass still visible");
        WindowState = WindowState.Normal;
        await Check("restored", false);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(" / ", errors));
        return "matched";
    }
}

// Only test freshly created windows or uniquely identified fixture tabs.
internal static partial class Acceptance
{
    internal static int Run(Application app, string mode)
    {
        using var child = mode is "--preview" or "--excel-test" or "--notepad-test" or "--edge-test" or "--calc-test" or "--calc-live" or "--math-test" or "--document-test" or "--document-live" or "--image-live" or "--image-cold" or "--close-live" or "--create-close-live" or "--multiline-test" or "--reflow-test" or "--web-test" or "--chrome-test" or "--site-check" or "--edge-site-check" ? null :
            mode is "--motion-test" or "--memory-test" or "--memory-live" or "--reaction-live" or "--turn-test" or "--implicit-note-live" or "--implicit-paint-live" ? null :
            mode == "--camera-live" ? App.OpenPractice("--camera-sample") :
            mode == "--inverse-live" ? App.OpenPractice("--inverse-sample") :
            App.OpenPractice(mode == "--alignment-live" ? "--alignment-sample" : mode == "--motion-live" ? "--snake" : mode == "--vision-test" ? "--canvas" : mode == "--fallback-test" ? "--hybrid" : "--practice");
        var main = new MainWindow();
        if (mode == "--preview") main.ShowActivated = false;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        main.ContentRendered += async (_, _) =>
        {
            if (main.Tag != null) return;
            main.Tag = "testing";
            var code = 0;
            try
            {
                if (mode == "--notepad-test") { main.Hide(); await Notepad(); }
                else if (mode == "--excel-test") { main.Hide(); await ExcelTest(main); }
                else if (mode == "--auto-test") { await AutoTest(main,child!); }
                else if (mode == "--implicit-live") { await ImplicitLive(main, child!); }
                else if (mode == "--implicit-note-live") { main.Hide(); await Notepad(main,mode); }
                else if (mode == "--implicit-paint-live")
                {
                    try { await ImplicitPaint(main); }
                    catch (Exception ex) { File.AppendAllText("paint-trace.txt",ex.ToString()); throw; }
                }
                else if (mode == "--transfer-test") { main.Hide(); await Transfer(main, child!); }
                else if (mode == "--transport-test") { main.Hide(); await Transport(main, child!); }
                else if (mode == "--stream-test") { main.Hide(); await StreamTest(main, child!); }
                else if (mode is "--web-test" or "--chrome-test") { await BrowserCheck(main, mode == "--chrome-test"); }
                else if (mode == "--reflow-test") { await ReflowTest(main); }
                else if (mode is "--site-check" or "--edge-site-check") { main.Hide(); await SiteCheck(mode == "--edge-site-check"); }
                else if (mode == "--math-test") { main.Hide(); await MathTest(); }
                else if (mode == "--close-live") { await CloseLive(main); }
                else if (mode is "--motion-live" or "--alignment-live" or "--reaction-live" or "--camera-live" or "--inverse-live") { main.Hide(); await MotionTrial(child,mode); }
                else if (mode is "--memory-test" or "--memory-live") await MemoryCheck(mode);
                else if (mode == "--motion-test") MotionCheck();
                else if (mode == "--turn-test") TurnChecks();
                else if (mode == "--create-close-live") { await CreateCloseLive(main); }
                else if (mode is "--image-live" or "--image-cold") { main.Hide(); await ImageTest(main, mode); }
                else if (mode is "--document-test" or "--document-live") { main.Hide(); await DocumentTest(mode); }
                else if (mode == "--multiline-test") { main.Hide(); await Notepad(null, mode); }
                else if (mode is "--calc-test" or "--calc-live") { main.Hide(); await Notepad(main, mode); }
                else if (mode == "--edge-test") { main.Hide(); await Edge(); }
                else if (mode == "--vision-test") { main.Hide(); await Vision(child!); }
                else if (mode == "--fallback-test") { main.Hide(); await Vision(child!, true); }
                else if (child == null)
                {
                    main.Settings.Visibility = Visibility.Collapsed;
                    await Task.Delay(100);
                    MainWindow.RenderWindow(main, "panel.png", 2);
                    var defaultHint = main.Hint.Foreground.ToString();
                    if (main.FailureIcon.IsVisible) throw new Exception("默认状态不应显示故障图标");
                    const string failure = "没找到应用，试试其他名称。";
                    main.Inform(failure + "（已执行 0 步）", true, failure);
                    await Task.Delay(100);
                    if (main.Notice.IsVisible || !main.Hint.IsVisible || main.Hint.Text != failure ||
                        main.Hint.Foreground.ToString() == main.Goal.Foreground.ToString()) throw new Exception("占位提示错误");
                    MainWindow.RenderWindow(main, "failure.png", 2);
                    if (!main.FailureIcon.IsVisible || main.Hint.Foreground.ToString() == defaultHint ||
                        main.Goal.CaretBrush.ToString() != "#00FFFFFF" ||
                        main.FailureIcon.TranslatePoint(new Point(24, 0), main).X >= main.Hint.TranslatePoint(new Point(), main).X)
                        throw new Exception("故障图标或提示颜色不正确");
                    main.Inform("无法核实该标签的独立关闭按钮，未关闭。", true);
                    await Task.Delay(100);
                    MainWindow.RenderWindow(main, "failure-wrap.png", 2);
                    main.Goal.Text = "新指令";
                    if (main.Hint.IsVisible || main.Goal.ToolTip != null || main.FailureIcon.IsVisible) throw new Exception("提示未清除");
                    main.Goal.Clear();
                    await Task.Delay(100);
                    if (!main.Hint.IsVisible || main.Hint.Text != UiLang.Pick("想让我做什么？", "What would you like me to do?") || main.FailureIcon.IsVisible ||
                        main.Hint.Foreground.ToString() != defaultHint || main.Goal.CaretBrush.ToString() != "#FF165AEE")
                        throw new Exception("默认提示未恢复");
                    Point Center(FrameworkElement box) => box.TranslatePoint(new Point(box.ActualWidth / 2, box.ActualHeight / 2), main);
                    if (!main.IsDragPoint(new(main.ActualWidth / 2, 2)) || !main.IsDragPoint(new(7, main.ActualHeight / 2)) ||
                        main.IsDragPoint(Center(main.Send)) || main.IsDragPoint(Center(main.Mic)) ||
                        main.IsDragPoint(Center(main.More)) || main.IsDragPoint(Center(main.Goal)) ||
                        main.IsDragPoint(new(200, main.ActualHeight + 5)))
                        throw new InvalidOperationException("标题栏拖动范围错误");
                    var pointer = new PointerWindow();
                    pointer.Show();
                    MainWindow.RenderWindow(pointer, "pointer.png", 4);
                    pointer.Place(new Pt(400, 300));
                    await Task.Delay(80);
                    var tip = pointer.ArrowTip();
                    var actual = pointer.PointToScreen(tip);
                    if (tip.X >= 30 || tip.Y >= 26 || Math.Abs(actual.X-400)>1 || Math.Abs(actual.Y-300)>1)
                        throw new InvalidOperationException("指针尖端偏移 " + actual);
                    pointer.Close();
                    main.More.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    if (!main.Tools.IsVisible) throw new InvalidOperationException("更多选项不可用");
                    main.ChatButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    if (!main.Conversation.IsVisible) throw new InvalidOperationException("对话展开失败");
                    main.ChatButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    if (main.Conversation.IsVisible) throw new InvalidOperationException("对话收起失败");
                    var resize = await main.CheckGlassResize();
                    var layout = await main.CheckCompactPanel();
                    File.WriteAllText("preview.txt", $"ok=True warning=True reset=True topEdge=True tools=True buttonsExcluded=True glass={resize} {layout}");
                }
                else
                {
                    var t = await App.FindPractice(child, CancellationToken.None);
                    await Task.Delay(650);
                    if (!t.Active && Pid(t.Handle) == child.Id)
                    {
                        await Task.Run(() => AutomationElement.FromHandle(t.Handle).SetFocus()).WaitAsync(TimeSpan.FromSeconds(3));
                        await Task.Delay(180);
                    }
                    main.SelectTarget(t);
                    var before = Pointer();
                    var probe = mode is "--focus-test" or "--esc-test" ? new CancelProbe(mode) : null;
                    var start = DateTime.Now;
                    if (mode == "--compose-test")
                        await main.Start("在练习场里面，输入\"你好我是deepseek\"，然后在末尾输入现在的年月日，星期数，本地时间，以及当前的模型版本，最后输入50以内的所有质数");
                    else if (mode == "--retry-test") await main.Start("分步输入", new RepeatProbe());
                    else await main.Start("在练习内容中输入“早安 Windows 2026”，然后点击“确认输入”", probe);
                    probe?.Other?.Close();
                    if (probe != null && !probe.Triggered) throw new InvalidOperationException("测试未触发。" + main.LastNotice);
                    var result = await Task.Run(() =>
                    {
                        var root = AutomationElement.FromHandle(t.Handle);
                        var label = root.FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "Result"));
                        var edit = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Entry"));
                        return (Label: label?.Current.Name, Value: ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).Current.Value);
                    }).WaitAsync(TimeSpan.FromSeconds(4));
                    var ok = probe == null ? result.Label == "已确认 1 次 · 早安 Windows 2026" && main.Completed >= 2 :
                        result.Label == "等待输入" && main.Completed == 0 && main.LastNotice.Contains("已停止");
                    if (mode == "--compose-test")
                    {
                        var value = result.Value;
                        var date = start.ToString("yyyy年M月d日");
                        var week = start.ToString("dddd", System.Globalization.CultureInfo.GetCultureInfo("zh-CN"));
                        var times = Enumerable.Range(0, (int)(DateTime.Now - start).TotalSeconds + 2).Select(i => start.AddSeconds(i).ToString("HH:mm:ss"));
                        ok = value.StartsWith("你好我是deepseek") && value.LastIndexOf("你好我是deepseek", StringComparison.Ordinal) == 0 &&
                            value.Contains(date) && value.Contains(week) && times.Any(value.Contains) && value.Contains("deepseek-flash") &&
                            string.Join(",", Regex.Matches(value, @"\d+").Select(m => m.Value).TakeLast(15)) == "2,3,5,7,11,13,17,19,23,29,31,37,41,43,47" &&
                            result.Label == "等待输入" && main.Completed == 1;
                    }
                    if (mode == "--retry-test") ok = result.Value == "甲乙" && main.Completed == 2 && main.LastNotice.Contains("重复输入");
                    var line = $"ok={ok} primaryUnchanged={before == Pointer()} panel={main.IsVisible} steps={main.Completed} {main.LastNotice}";
                    if (mode is "--compose-test" or "--retry-test") line += " readback=" + result.Value;
                    if (!ok || !main.IsVisible) throw new InvalidOperationException(line);
                    File.WriteAllText(mode[2..] + ".txt", line);
                }
            }
            catch (Exception ex) { code = 1; File.WriteAllText(mode[2..] + ".txt", ex.GetType().Name + " " + ex.Message); }
            finally
            {
                if (child != null && !child.HasExited) child.CloseMainWindow();
                app.Shutdown(code);
            }
        };
        return app.Run(main);
    }
    static async Task MathTest()
    {
        var area = new Box(0, 0, 800, 600);
        var search = new ControlRef(1, "Edit", "Search", area, null!, true, true) { SearchField = true };
        var input = search with { Id = 2, Role = "Document", Name = "Body", SearchField = false };
        if (Agent.BodyOf(new(area, [search])) != null || Agent.BodyOf(new(area, [search with { SearchField = false }])) != null ||
            Agent.BodyOf(new(area, [search, input])) != input || Agent.CreateForWrite("不用新建，写入这里", true, true))
            throw new Exception("未能区分正文、搜索或已有文档");
        foreach (var invalid in new[] { "根号30的结果乘20除", "2+3*4", "√30 × 3 ^ 2", "√12的结果除以2再乘以" })
        {
            try { Calculation.Parse(invalid, true); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("不应截取部分算式 " + invalid);
        }
        using var timeout = new CancellationTokenSource(47000);
        var ct = timeout.Token;
        var calc = await Calculator.Launch(ct);
        var pointer = new PointerWindow();
        var pos = Pointer();
        try
        {
            await FocusTest(calc, ct);
            var results = new List<string>();
            foreach (var (goal, expected) in new[]{("10÷6，保留三位小数","1.667"),("1除以8，保留3位小数","0.125"),
                ("1/2 保留3位小数","0.500"),("1-2 保留3位小数","-1.000"),("√30，保留3位小数","5.477"),
                ("根号30的结果乘20除1.77，保留四位小数","61.8896"), ("2加3再乘以4除以8，保留2位小数","2.50")})
            {
                var calcTask = Calculation.Parse(goal, true)!;
                var value = await Calculator.Execute(calc, calcTask, pointer, _ => { }, () => { }, ct);
                if (value != expected) throw new InvalidOperationException($"{goal} -> {value}");
                results.Add($"{calcTask.Formula} -> {value}");
            }
            var original = Calculation.Parse("在计算器里面计算根号30的值，保留3位小数。然后把结果写入到记事本里面。同时在后面加上当前的年月日星期时间，精确到分钟。然后输出《百年孤独》中文译本的开篇第一段。最后输出100-150中最小和最大的质数", false);
            if (original is not { Operator: '√', Left: "30", Places: 3, WriteBack: true } || !original.Tail.Contains("100-150") ||
               !original.Tail.Contains("精确到分钟") || original.Format(1.2345m) != "1.235") throw new InvalidOperationException("复合指令解析失败。");
            File.WriteAllText("math-test.txt", $"ok=True primaryUnchanged={pos == Pointer()} " + string.Join(" | ", results));
        }
        finally { pointer.Close(); await Task.Run(() => Calculator.CloseTestWindow(calc)); }
    }
    // Restrict the live planner to the fixture document when there are other
    // tabs. Only expose that editor, never the titles of adjacent documents.
    sealed class FixturePlanner(DeepSeek model, Target window, string id) : IPlanner
    {
        public async Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            if (target.Handle != window.Handle || target.Pid != window.Pid ||
                Agent.BodyOf(snapshot) is not { Role: "Document" } body)
                throw new InvalidOperationException("未定位到测试正文。");
            var tab = await Task.Run(() => FixtureTab(window, id, ct), ct);
            var plan = await model.Next(goal, target, new Snapshot(snapshot.Bounds, [body]), history, ct);
            var current = await Task.Run(() => FixtureTab(window, id, ct), ct);
            if (tab.Id != current.Id || plan.Actions.Any(a => a.Op != "wait" &&
                (a.Op is not ("click" or "type") || a.Id != body.Id)))
                throw new InvalidOperationException("测试期间仅允许操作临时标签的正文。");
            return plan;
        }
    }
    static Agent.TabEntry FixtureTab(Target window, string id, CancellationToken ct)
    {
        var tabs = Agent.ReadStrip(window, ct).Tabs;
        if (Pid(window.Handle) != window.Pid || !Title(window.Handle).Contains(id) ||
            tabs.Where(t => t.Selected).ToArray() is not [var tab] || !tab.Name.Contains(id))
            throw new InvalidOperationException("未核实临时文件标签，未继续。");
        return tab;
    }
    static bool CloseFixtureTab(Target window, string id, bool shared)
    {
        // Never close a window or send Ctrl+W. Invoke the fixture's own
        // close button once, or leave the test tab in place.
        using var timeout = new CancellationTokenSource(2500);
        var ct = timeout.Token;
        var before = Agent.ReadStrip(window, ct);
        if (shared && before.Tabs.Length < 2) return false;
        var tab = FixtureTab(window, id, ct);
        var buttons = tab.Element.FindAll(TreeScope.Descendants, new PropertyCondition(
            AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>()
            .Where(b => b.Current.IsEnabled && (CloseBudget.IsClose(b.Current.Name) ||
                b.Current.AutomationId == "TabCloseButton")).ToArray();
        if (buttons is not [var button] ||
            !button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) ||
            !before.Same(Agent.ReadStrip(window, ct)) || FixtureTab(window, id, ct).Id != tab.Id ||
            Title(window.Handle).Contains('*')) return false;
        ((InvokePattern)pattern).Invoke();
        for (int i = 0; i < 15; i++)
        {
            Thread.Sleep(80);
            if (Pid(window.Handle) != window.Pid) return !shared;
            if (window.Active && before.RemovedOnly(Agent.ReadStrip(window, ct), tab.Id)) return true;
        }
        return false;
    }
    static async Task Notepad(MainWindow? main = null, string mode = "--notepad-test")
    {
        bool shared = Process.GetProcessesByName("notepad").Length != 0;
        var id = "sky-mvp-" + Guid.NewGuid().ToString("N");
        var file = Path.Combine(Path.GetTempPath(), id + ".txt");
        string sample = "光标二号 · Windows 2026";
        if (mode == "--multiline-test") sample = "5.477\n2026年12月29日 星期二 20:00\n\n" + string.Concat(Enumerable.Repeat("连续数字验证 777、888、999、000，结果 5.477。", 5)) + "\n101 和 149";
        await File.WriteAllTextAsync(file, "", new System.Text.UTF8Encoding(true));
        using var timeout = new CancellationTokenSource(95000);
        var ct = timeout.Token;
        var t = await MainWindow.LaunchNotepad(ct, file);
        bool Own() => Pid(t.Handle) == t.Pid && Title(t.Handle).Contains(id);
        void RequireFixture(string stage)
        {
            // A new tab may reuse the original HWND and PID. Never save it or
            // include its (potentially unrelated) title in the test report.
            if (Pid(t.Handle) != t.Pid) throw new InvalidOperationException($"{stage}：测试窗口已关闭或被替换。");
            if (!Title(t.Handle).Contains(id)) throw new InvalidOperationException($"{stage}：当前标签不再是临时文件。");
        }
        var pointer = new PointerWindow();
        try
        {
            await Task.Delay(450, ct);
            RequireFixture("启动后");
            await Task.Run(() => AutomationElement.FromHandle(t.Handle).SetFocus(), ct);
            await t.Activate(ct);
            // A cold launch may restore previous unsaved tabs.
            shared |= await Task.Run(() => Agent.ReadStrip(t, ct).Tabs.Length > 1, ct);
            if (shared) await Task.Run(() => FixtureTab(t, id, ct), ct);
            if (mode == "--implicit-note-live")
            {
                sample = "Blue Sky 427";
                var model = new DeepSeek(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")!) { ForegroundTarget = t.Process };
                const string goal = "在正文中输入 Blue Sky 427，不要加其他内容";
                var route = await model.Decide(goal, ct);
                if (route is not { Mode:"operate", App:"current" }) throw new Exception("Expected current, got " + route.App);
                RequireFixture("写入前");
                t.Guard(ct);
                var agent = new Agent(model, _ => {}, false);
                await agent.Run(t, goal, ct);
                RequireFixture("写入后");
                t.Guard(ct);
                Key("ctrl+s");
                await Task.Delay(750, ct);
                if (await File.ReadAllTextAsync(file, ct) != sample) throw new Exception("Unexpected fixture contents");
                File.WriteAllText(mode[2..] + ".txt", $"ok=True route={route.App} fileVerified=True steps={agent.Count}");
                return;
            }
            if (main != null)
            {
                var posBefore = Pointer();
                if (mode == "--calc-test" || shared) main.SelectTarget(t);
                // The file readback requires the existing document.
                var command = "在计算器里面计算根号30的值，保留3位小数。然后把结果写入已打开的记事本文档，不要新建。";
                if (mode == "--calc-live") command += "同时在后面加上当前的年月日星期时间，精确到分钟。然后输出一段约80字的中文测试文字。最后输出100-150中最小和最大的质数。所有内容放在同一行，用空格隔开。";
                RequireFixture("计算前");
                IPlanner? planner = mode == "--calc-test" ? new RepeatProbe() :
                    shared ? new FixturePlanner(main.FixtureModel(), t, id) : null;
                await main.Start(command, planner);
                if (main.TestError != null || main.TestCalculator == null || !main.LastNotice.Contains("√30 = 5.477"))
                    throw new InvalidOperationException(main.LastNotice);
                if (main.TestImageTarget is not { } target || target.Handle != t.Handle || target.Pid != t.Pid)
                    throw new InvalidOperationException("计算任务未定位到原记事本窗口。");
                RequireFixture("写入后");
                var report = main.LastNotice;
                if (mode == "--calc-live")
                {
                    const string question = "我们刚才求的平方根保留三位小数是多少？只回答数字，不要操作电脑。";
                    if (shared) await main.FixtureQuestion(question, ct);
                    else await main.Start(question);
                    if (main.TestError != null || !main.LastNotice.Contains("5.477") || !shared && main.Completed != 0)
                        throw new InvalidOperationException("对话追问失败 " + main.LastNotice);
                    RequireFixture("追问后");
                    main.RenderTo("conversation.png");
                }
                main.Hide();
                await Task.Run(() => AutomationElement.FromHandle(t.Handle).SetFocus(), ct);
                await t.Activate(ct);
                var entry = await Task.Run(() => Desktop.Inspect(t, ct).Items.First(c => c.Role == "Document"), ct);
                await Task.Run(() => Desktop.CheckKeyboard(t, entry, ct), ct);
                RequireFixture("保存前");
                t.Guard(ct);
                Key("ctrl+s");
                await Task.Delay(750, ct);
                sample = await File.ReadAllTextAsync(file, ct);
                bool ok = mode == "--calc-test" ? sample == "5.477" :
                    sample.StartsWith("5.477 ") && Regex.IsMatch(sample, @"\d{2}:\d{2}(?!:)") && sample.Contains("101") && sample.Contains("149");
                if (!ok) throw new InvalidOperationException("保存后内容错误 " + sample[..Math.Min(60, sample.Length)]);
                File.WriteAllText(mode[2..] + ".txt", $"ok=True shared={shared} primaryUnchanged={posBefore == Pointer()} fileVerified=True {report} chars={sample.Length} prefix={sample[..Math.Min(36, sample.Length)]}");
                return;
            }
            var view = await Task.Run(() => Desktop.Inspect(t, ct), ct);
            var edit = view.Items.Where(x => x.Role == "Document").OrderByDescending(x => x.Rect.Height).FirstOrDefault()
                ?? throw new InvalidOperationException("找不到文档编辑区。");
            var pos = Pointer();
            await pointer.Move(edit.Rect.Center, view.Bounds, ct);
            RequireFixture("点击前");
            await pointer.Click(t, edit, ct);
            await Task.Run(() => Desktop.CheckKeyboard(t, edit, ct), ct);
            RequireFixture("输入前");
            t.Guard(ct);
            await Agent.SendText(t, edit, sample, ct);
            await Task.Delay(180, ct);
            await Task.Run(() => Desktop.CheckKeyboard(t, edit, ct), ct);
            RequireFixture("保存前");
            t.Guard(ct); Key("ctrl+s");
            await Task.Delay(900, ct);
            var saved = (await File.ReadAllTextAsync(file, ct)).Replace("\r\n", "\n");
            var actual = await Task.Run(() => Desktop.ReadText(edit), ct);
            if (saved != sample || actual != sample) throw new InvalidOperationException($"回读内容不符。期望{sample.Length} 文件{saved.Length} 控件{actual?.Length} 文件匹配={saved == sample} 控件匹配={actual == sample}");
            File.WriteAllText(mode[2..] + ".txt", $"ok=True primaryUnchanged={pos == Pointer()} ctrl+s=True Chinese=True chars={sample.Length}");
        }
        finally
        {
            pointer.Close();
            if (main?.TestCalculator is { } calc) await Task.Run(() => Calculator.CloseTestWindow(calc));
            var cleaned = false;
            if (Own() && !Title(t.Handle).Contains('*'))
            {
                var content = File.ReadAllText(file);
                if (content.Length > 0 && content.Replace("\r\n", "\n") == sample)
                {
                    try
                    {
                        cleaned = await Task.Run(() => CloseFixtureTab(t, id, shared));
                        if (cleaned) File.Delete(file);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or
                        ElementNotAvailableException or System.Runtime.InteropServices.COMException or IOException)
                    {
                        // Never fall back to window closure if UIA changes during cleanup.
                    }
                }
            }
            var log = mode[2..] + ".txt";
            if (File.Exists(log)) File.AppendAllText(log, $" tabClosed={cleaned}");
        }
    }
    sealed class RepeatProbe : IPlanner
    {
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            var edit = snapshot.Items.Single(x => x.Name == "练习内容");
            return Task.FromResult(new Plan([new Step("type", edit.Id, history.Count == 0 ? "甲" : "甲乙")], false));
        }
    }
    sealed class CancelProbe(string mode) : IPlanner
    {
        public Window? Other;
        public bool Triggered;
        public async Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            await Task.Delay(140, ct);
            target.Guard(ct);
            Triggered = true;
            if (mode == "--esc-test") TestEscape();
            else
            {
                Other = new Window { Title = "Sky · 焦点测试", Width = 240, Height = 125, Content = "测试焦点切换", WindowStartupLocation = WindowStartupLocation.CenterScreen };
                Other.Show(); Other.Activate();
                // The OS can deny activation from a process started by a hidden test runner.
                // Minimize only the test window to cause an observable loss of foreground.
                if (target.Active) ShowWindowAsync(target.Handle, 6);
            }
            await Task.Delay(1400, ct);
            throw new InvalidOperationException("未停止等待中的任务");
        }
    }
}
