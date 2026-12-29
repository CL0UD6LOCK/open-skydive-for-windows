using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Text.RegularExpressions;
using static OpenSkydive.Native;

namespace OpenSkydive;

public partial class MainWindow
{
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

// Only test freshly created windows using synthetic data.
internal static partial class Acceptance
{
    internal static int Run(Application app, string mode)
    {
        using var child = mode is "--preview" or "--excel-test" or "--notepad-test" or "--edge-test" or "--calc-test" or "--calc-live" or "--math-test" or "--document-test" or "--document-live" or "--image-live" or "--image-cold" or "--close-live" or "--create-close-live" or "--multiline-test" or "--reflow-test" or "--web-test" or "--chrome-test" or "--site-check" or "--edge-site-check" ? null :
            mode is "--motion-test" or "--memory-test" or "--memory-live" or "--reaction-live" or "--turn-test" ? null :
            mode == "--camera-live" ? App.OpenPractice("--camera-sample") :
            mode == "--inverse-live" ? App.OpenPractice("--inverse-sample") :
            App.OpenPractice(mode == "--alignment-live" ? "--alignment-sample" : mode == "--motion-live" ? "--snake" : mode == "--vision-test" ? "--canvas" : mode == "--fallback-test" ? "--hybrid" : "--practice");
        var main = new MainWindow();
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
                    if (!main.Hint.IsVisible || main.Hint.Text != "想让我做什么？" || main.FailureIcon.IsVisible ||
                        main.Hint.Foreground.ToString() != defaultHint || main.Goal.CaretBrush.ToString() != "#FF165AEE")
                        throw new Exception("默认提示未恢复");
                    if (!main.IsDragPoint(new(300, 5)) || !main.IsDragPoint(new(11, 32)) ||
                       main.IsDragPoint(new(436, 34)) || main.IsDragPoint(new(200, 34)) || main.IsDragPoint(new(300, 270)))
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
                    File.WriteAllText("preview.txt", $"ok=True warning=True reset=True topEdge=True tools=True buttonsExcluded=True glass={resize}");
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
    // Never inspect an existing Notepad session. The live fixture only uses synthetic data.
    static async Task Notepad(MainWindow? main = null, string mode = "--notepad-test")
    {
        if (Process.GetProcessesByName("notepad").Length != 0) throw new InvalidOperationException("记事本正在使用，已跳过。");
        var id = "sky-mvp-" + Guid.NewGuid().ToString("N");
        var file = Path.Combine(Path.GetTempPath(), id + ".txt");
        string sample = "光标二号 · Windows 2026";
        if (mode == "--multiline-test") sample = "5.477\n2026年12月29日 星期二 20:00\n\n" + string.Concat(Enumerable.Repeat("连续数字验证 777、888、999、000，结果 5.477。", 5)) + "\n101 和 149";
        await File.WriteAllTextAsync(file, "", new System.Text.UTF8Encoding(true));
        using var timeout = new CancellationTokenSource(95000);
        var ct = timeout.Token;
        var t = await MainWindow.LaunchNotepad(ct, file);
        bool Own() => Pid(t.Handle) == t.Pid && Title(t.Handle).Contains(id);
        var pointer = new PointerWindow();
        try
        {
            await Task.Delay(450, ct);
            if (!Own()) throw new InvalidOperationException("标识已变更");
            await Task.Run(() => AutomationElement.FromHandle(t.Handle).SetFocus(), ct);
            await t.Activate(ct);
            if (main != null)
            {
                var posBefore = Pointer();
                if (mode == "--calc-test") main.SelectTarget(t);
                var command = "在计算器里面计算根号30的值，保留3位小数。然后把结果写入到记事本里面。";
                if (mode == "--calc-live") command += "同时在后面加上当前的年月日星期时间，精确到分钟。然后输出一段约80字的中文测试文字。最后输出100-150中最小和最大的质数。所有内容放在同一行，用空格隔开。";
                await main.Start(command, mode == "--calc-test" ? new RepeatProbe() : null);
                if (main.TestCalculator == null || !main.LastNotice.Contains("√30 = 5.477"))
                    throw new InvalidOperationException(main.LastNotice);
                var report = main.LastNotice;
                if (mode == "--calc-live")
                {
                    await main.Start("我们刚才求的平方根保留三位小数是多少？只回答数字，不要操作电脑。");
                    if (!main.LastNotice.Contains("5.477") || main.Completed != 0)
                        throw new InvalidOperationException("对话追问失败 " + main.LastNotice);
                    main.RenderTo("conversation.png");
                }
                main.Hide();
                if (!Own()) throw new InvalidOperationException("记事本目标改变");
                await Task.Run(() => AutomationElement.FromHandle(t.Handle).SetFocus(), ct);
                await t.Activate(ct);
                var entry = await Task.Run(() => Desktop.Inspect(t, ct).Items.First(c => c.Role == "Document"), ct);
                await Task.Run(() => Desktop.CheckKeyboard(t, entry, ct), ct);
                t.Guard(ct);
                Key("ctrl+s");
                await Task.Delay(750, ct);
                sample = await File.ReadAllTextAsync(file, ct);
                bool ok = mode == "--calc-test" ? sample == "5.477" :
                    sample.StartsWith("5.477 ") && Regex.IsMatch(sample, @"\d{2}:\d{2}(?!:)") && sample.Contains("101") && sample.Contains("149");
                if (!ok) throw new InvalidOperationException("保存后内容错误 " + sample[..Math.Min(60, sample.Length)]);
                File.WriteAllText(mode[2..] + ".txt", $"ok=True primaryUnchanged={posBefore == Pointer()} fileVerified=True {report} chars={sample.Length} prefix={sample[..Math.Min(36, sample.Length)]}");
                return;
            }
            var view = await Task.Run(() => Desktop.Inspect(t, ct), ct);
            var edit = view.Items.Where(x => x.Role == "Document").OrderByDescending(x => x.Rect.Height).FirstOrDefault()
                ?? throw new InvalidOperationException("找不到文档编辑区。");
            var pos = Pointer();
            await pointer.Move(edit.Rect.Center, view.Bounds, ct);
            if (!Own()) throw new InvalidOperationException("测试窗口已更改");
            await pointer.Click(t, edit, ct);
            await Task.Run(() => Desktop.CheckKeyboard(t, edit, ct), ct);
            if (!Own()) throw new InvalidOperationException("测试窗口已更改");
            t.Guard(ct);
            await Agent.SendText(t, edit, sample, ct);
            await Task.Delay(180, ct);
            await Task.Run(() => Desktop.CheckKeyboard(t, edit, ct), ct);
            if (!Own()) throw new InvalidOperationException("测试窗口已更改");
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
            if (Own() && !Title(t.Handle).Contains('*'))
            {
                var content = File.ReadAllText(file);
                if (content.Replace("\r\n", "\n") == sample || content == "")
                {
                    using var child = Process.GetProcessById(t.Pid);
                    if (child.MainWindowHandle == t.Handle && child.CloseMainWindow() && child.WaitForExit(1800)) File.Delete(file);
                }
            }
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
