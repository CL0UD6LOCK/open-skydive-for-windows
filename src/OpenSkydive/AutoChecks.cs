using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static void CheckMaskedPreview(Snapshot view)
    {
        if (view.Masks.Count == 0 || view.Image == null) throw new Exception("Missing masked image");
        using var stream = new MemoryStream(Convert.FromBase64String(view.Image));
        var decoded = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var src = new FormatConvertedBitmap(decoded, PixelFormats.Bgr24, null, 0);
        foreach (var r in view.Masks)
        {
            int x = (r.Center.X-view.Bounds.Left)*src.PixelWidth/view.Bounds.Width;
            int y = (r.Center.Y-view.Bounds.Top)*src.PixelHeight/view.Bounds.Height;
            byte[] pixel=new byte[3];
            src.CopyPixels(new Int32Rect(x,y,1,1), pixel,3,0);
            if (pixel.Any(c=>c>10)) throw new Exception("Protected pixels were not masked");
        }
    }
    // Read-only foreground timing. No screenshots or network calls. Output
    // only durations, counts and the provider choice, never window contents.
    sealed class StopBeforeAction : Exception;
    internal static int MeasureWindow(string process, string? buttonName = null, string? controlName = null, string? pairName = null,
        bool visibleOnly = false)
    {
        var output = "window-times.txt";
        File.WriteAllText(output, "");
        void Log(string text) => File.AppendAllText(output, text + "\n");
        try
        {
            var h = GetForegroundWindow();
            using var p = Process.GetProcessById(Pid(h));
            if (IsBlocked(p.ProcessName) || !p.ProcessName.Equals(process, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected foreground");
            var t = new Target(h, p.Id, p.ProcessName, "");
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ct = cancel.Token;
            t.Guard(ct);
            var reader = new ControlReader();
            var watch = Stopwatch.StartNew();
            var view = reader.Observe(t, pairName == null, Log, ct).GetAwaiter().GetResult();
            var observe = watch.ElapsedMilliseconds;
            Log($"observeMs={observe} legacy={reader.UsesLegacy(t)} controls={view.Items.Count}");
            if (visibleOnly)
            {
                int verified = 0, searches = 0;
                // Verify the actual target without sending even a hover.
                foreach (var item in view.Items.Where(i => i.Legacy != null).OrderByDescending(i => i.SearchField).Take(10))
                {
                    try
                    {
                        var point = ControlReader.Locate(t, item, ct).GetAwaiter().GetResult();
                        Desktop.CheckPointerTarget(t, item, point, ct);
                        verified++;
                        if (item.SearchField) searches++;
                    }
                    catch (TargetUnavailableException) { }
                }
                Log($"verified={verified} search={searches} actions=0 elapsedMs={watch.ElapsedMilliseconds}");
                return verified > 0 ? 0 : 1;
            }
            if (pairName != null)
            {
                var button = view.Items.Single(c => c.Name == pairName && PairedControl.CanStart(c));
                var pair = PairedControl.Bind(t, button, view.Items);
                var point = ControlReader.Locate(t, button, ct).GetAwaiter().GetResult();
                if (!Hit(t.Handle, point) || pair.Running) throw new Exception("Invalid start button");
                Log($"ok=True pairCandidates={view.Items.Count(PairedControl.CanStart)} clicks=0");
                return 0;
            }
            if (controlName != null)
            {
                var item = view.Items.Single(i => i.HostedLabel != null && i.Name.Contains(controlName, StringComparison.OrdinalIgnoreCase));
                var point = ControlReader.Locate(t, item, ct).GetAwaiter().GetResult();
                if (item.CanActivate) Desktop.CheckActivation(t, item, point, ct);
                var owners = view.Items.Where(i => i.Owner != null).GroupBy(i => i.Name)
                    .Count(g => g.Select(i => i.Owner).Distinct().Count() > 1);
                Log($"located=True role={item.Role} center={point == item.Rect.Center} activation={item.CanActivate} disambiguated={owners}");
                // Follow the production dispatch path up to, but never past, commit.
                try { Desktop.ActAt(t, item, point, () => throw new StopBeforeAction(), ct); }
                catch (StopBeforeAction)
                {
                    Log($"ok=True verified=True actions=0 elapsedMs={watch.ElapsedMilliseconds}");
                    return 0;
                }
                throw new Exception("Missing action boundary");
            }
            List<VisualButton> buttons = [];
            int nodes = reader.Verify(t, ct, buttons).GetAwaiter().GetResult();
            Log($"privacyMs={watch.ElapsedMilliseconds - observe} nodes={nodes} totalMs={watch.ElapsedMilliseconds} buttons={buttons.Count}");
            if (buttonName != null)
            {
                var candidates = buttons.Where(v => v.Name.Contains(buttonName, StringComparison.OrdinalIgnoreCase)).ToList();
                if (candidates.Count != 1) throw new InvalidOperationException("Expected a unique button");
                var expected = candidates[0];
                var b = view.Bounds;
                var offset = new Step("point", Text: "打开" + buttonName + "面板",
                    X: (int)Math.Round((expected.Rect.Left - 8 - b.Left) * 1000.0 / (b.Width - 1)),
                    Y: (int)Math.Round((expected.Rect.Top - 8 - b.Top) * 1000.0 / (b.Height - 1)));
                var result = VisualButton.Resolve(view with { Buttons = buttons }, offset);
                var p0 = WindowImage.PointFor(b, offset);
                var p1 = WindowImage.PointFor(b, result);
                Log($"size={expected.Rect.Width}x{expected.Rect.Height} before={p0.X - expected.Rect.Center.X},{p0.Y - expected.Rect.Center.Y} after={p1.X - expected.Rect.Center.X},{p1.Y - expected.Rect.Center.Y}");
                if (result.Button != expected || p1 != expected.Rect.Center || !Hit(h, p1))
                    throw new InvalidOperationException("Off target");
                expected.Recheck();
                Desktop.CheckPixel(t, p1, ct);
                Log("ok=True verified=True clicks=0");
            }
            return 0;
        }
        catch (Exception ex) { Log(ex.GetType().Name + " " + ex.TargetSite?.Name); return 1; }
    }

    // Exercise real model routing without showing windows, reading desktop pixels or sending input.
    internal static int RoutingTest()
    {
        try
        {
            Target[] windows = [new(1, 11, "demo", "A"), new(2, 22, "demo", "B")];
            if (WindowChoice.Choose(windows, "打开应用", null, null, activateOnly: true) != windows[0] ||
                WindowChoice.Choose(windows, "打开应用", windows[1], null, activateOnly: true) != windows[1] ||
                WindowChoice.Choose(windows, "写入应用", null, null) != null)
                throw new InvalidOperationException("打开窗口和写入窗口的歧义处理错误");
            AppOption[] candidates = [new("示例应用", "Windows", _ => throw new Exception("unexpected launch"))];
            if (AppCatalog.Select(candidates, new Decision("reply", "示例应用")) != null ||
                AppCatalog.Select(candidates, new Decision("operate", "示例应用", Candidate: 1)) != candidates[0])
                throw new InvalidOperationException("候选应用选择错误");
            try
            {
                AppCatalog.Select(candidates, new Decision("open", "其他应用", Candidate: 1));
                throw new Exception("应用编号与名称不符时未拒绝");
            }
            catch (InvalidOperationException) { }
            LegacyCheck.CheckState(0);
            if (!LegacyCheck.Usable(0) || new[] { 1, 0x8000, 0x10000, 0x20000004 }.Any(LegacyCheck.Usable))
                throw new Exception("Unusable native control exposed");
            try { LegacyCheck.CheckState(0x20000004); throw new InvalidOperationException("未识别受保护状态"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("检测到密码框")) { }
            var canvas = new DrawingVisual();
            using (var dc = canvas.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 640, 400));
                dc.DrawRectangle(Brushes.DarkOrange, null, new Rect(50, 120, 220, 150));
                dc.DrawRectangle(Brushes.RoyalBlue, null, new Rect(370, 120, 220, 150));
            }
            var bmp = new RenderTargetBitmap(640, 400, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(canvas);
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var data = new MemoryStream();
            encoder.Save(data);
            var image = Convert.ToBase64String(data.ToArray());
            var chatImage = MockChatImage();
            var panelImage = MockChatImage(popup: true);
            var toolbarImage = MockChatImage(true);
            var categoryImage = MockChatImage(category:true);
            var send = new Step("point", Text: "发送笑脸贴纸", Chat: "send", Recipient: "文件传输助手");
            var request = DirectMessage.Parse(MessageGoal) ?? throw new InvalidOperationException("消息解析失败");
            if (DirectMessage.Parse("打开微信，然后对着文件传输助手发第一个表情包")?.To != "文件传输助手" ||
                DirectMessage.Parse("不要给小蓝发个表情包") != null ||
                !Agent.WithinMessage(request, send, "") ||
                !Agent.WithinMessage(request, send with { Op = "click" }, "发送") ||
                !Agent.WithinMessage(request, send with { Op = "key", Key = "enter" }, "") ||
                !Agent.WithinMessage(request, send with { Chat = "navigate", Text = "定位会话" }, "") ||
                Agent.WithinMessage(request, send, "确认付款") ||
                Agent.WithinMessage(request, send with { Text = "删除文件" }, ""))
                throw new InvalidOperationException("消息授权范围错误");
            var target = new Target(0, 0, "TestCanvas", "测试窗口");
            var control = new ControlRef(1, "Button", "帮助", new Box(10, 10, 60, 40), AutomationElement.RootElement, false, false);
            var view = new Snapshot(new Box(0, 0, 640, 400), [control]);
            Task.Run(async () =>
            {
                using var timeout = new CancellationTokenSource(70000);
                var ct = timeout.Token;
                const string goal = "点击当前窗口蓝色矩形的中心";
                var model = Live();
                var route = await model.Decide(goal, ct);
                if (route is not { Mode: "operate", App: "current", Visual: true }) throw new InvalidOperationException("未选择当前窗口首轮视觉 " + route);
                var first = await model.Next(goal, target, view, [], ct);
                if (!first.NeedVision || first.Actions is { Length: > 0 })
                    throw new InvalidOperationException("控件不足时模型未请求看图 " + System.Text.Json.JsonSerializer.Serialize(first));
                var visual = await model.Next(goal, target, view with { Image = image }, [], ct);
                if (visual.Actions is not [{ Op: "point", X: > 580 and < 920, Y: > 300 and < 675 }])
                    throw new InvalidOperationException("未定位蓝色区域");
                const string open = "点击蓝色入口打开预览，成功后会进入新的详情页。如果还停在双色选择页，请换个位置试试。";
                var preview = view with { Image = image };
                var begin = await model.Next(open, target, preview, [], ct);
                if (begin.Actions is not [{ Op:"point", Purpose:"open", Region:{ Length:4 } } initial])
                    throw new Exception("未给出可重定位的目标 " + System.Text.Json.JsonSerializer.Serialize(begin));
                var retry = await model.Next(open, target, preview with {
                    Feedback = new ClickFeedback("open", initial.Text, [[initial.X, initial.Y]], true)
                }, ["已点过蓝色入口，等待后控件和画面都没有变化。"], ct);
                if (retry.Actions is not [{ Op:"point", Purpose:"open", Retry:true, X: > 580 and < 920, Y: > 300 and < 675 }])
                    throw new Exception("未尝试重新定位 " + System.Text.Json.JsonSerializer.Serialize(retry));
                var drag = await model.Next("在这张画布上从橙色矩形中心按住鼠标中键拖到蓝色矩形中心再松开", target, view with { Image = image }, [], ct);
                if (drag.Actions is not [{ Op: "drag", Mouse: "middle", X: > 80 and < 420, Y: > 300 and < 675,
                    EndX: > 580 and < 920, EndY: > 300 and < 675 }])
                    throw new InvalidOperationException("画布拖动规划错误 " + System.Text.Json.JsonSerializer.Serialize(drag));
                var direct = await model.Next("点击帮助按钮", target, view, [], ct);
                if (direct.NeedVision || direct.Actions is not [{ Op: "click", Id: 1 }]) throw new InvalidOperationException("标准按钮未直接操作");
                var smile = new VisualButton("表情", new Box(209, 326, 247, 364));
                var toolbar = new Snapshot(new Box(0, 0, 800, 500), [], toolbarImage)
                { Buttons = [smile, new VisualButton("文件", new Box(259, 326, 297, 364))] };
                var picker = await model.Next(MessageGoal, target, toolbar, [], ct);
                if (picker.Actions is not [{ Op: "point", Chat: "compose" } icon] ||
                    VisualButton.Resolve(toolbar, icon).Button != smile)
                    throw new InvalidOperationException("模拟工具栏定位失败 " + System.Text.Json.JsonSerializer.Serialize(picker));
                var reply = await model.Next(MessageGoal, target, new Snapshot(new Box(0, 0, 800, 500), [], chatImage), [], ct);
                var category = await model.Next(MessageGoal, target, new Snapshot(new Box(0,0,800,500), [], categoryImage),
                    ["已点按表情入口，尚未选择内容。"], ct);
                if (category.Actions is not [{ Op:"point", Chat:"compose", Purpose:not ("emoji" or "sticker"), X: > 487 and < 864, Y: > 800 and < 938 }])
                    throw new InvalidOperationException("未先切到贴纸分类 " + System.Text.Json.JsonSerializer.Serialize(category));
                if (reply.Actions is not [{ Op: "point", Chat: "send", Recipient: "文件传输助手", X: > 50 and < 325, Y: > 460 and < 860 } step] ||
                    !Agent.WithinMessage(request, step, ""))
                    throw new InvalidOperationException("模拟会话贴纸规划失败 " + System.Text.Json.JsonSerializer.Serialize(reply));
                var panel = new Snapshot(new Box(120, 85, 920, 585), [], panelImage)
                    { InPopup = true, PopupRecipient = icon.Recipient };
                var pick = await model.Next(MessageGoal, target, panel, ["已点按表情按钮，进入独立弹窗。"], ct);
                if (pick.Actions is not [{ Op: "point", Chat: "send", Recipient: "文件传输助手", X: > 50 and < 325, Y: > 460 and < 860 }])
                    throw new InvalidOperationException("独立弹窗选择失败 " + System.Text.Json.JsonSerializer.Serialize(pick));
            }).GetAwaiter().GetResult();
            File.WriteAllText("routing-test.txt", "ok=True current=True visualFirst=True requestedVision=True bluePoint=True reaim=True directControl=True messageScope=True scopedSend=True smallIcon=True panelWithoutTitle=True");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText("routing-test.txt", ex.Message); return 1; }
    }

    sealed class ObserveProbe(bool requestImmediately = false) : IPlanner
    {
        public int Calls;
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            Calls++;
            if (!requestImmediately && Calls == 1) return Task.FromResult(new Plan([new Step("invalid-test-action")], true));
            var round = Calls - 1;
            if (requestImmediately || round == 2)
                return Task.FromResult(new Plan([], false, NeedVision: true));
            if (round == 1 && snapshot.Image == null)
                return Task.FromResult(new Plan([new Step("type", snapshot.Items.Single(x => x.Name == "练习内容").Id, "ABC")], false));
            if (round == 3 && snapshot.Image != null && history.Any(h => h.Contains("ABC")))
                return Task.FromResult(new Plan([new Step("click", snapshot.Items.Single(x => x.Name == "确认输入").Id)], false));
            if (round == 4 && snapshot.Image == null) return Task.FromResult(new Plan([], true));
            throw new InvalidOperationException("控件和看图切换顺序错误");
        }
    }

    static void CheckWindowContexts()
    {
        Target owner = new(101, 9, "host", "Draft");
        var sibling = owner with { Handle = 102 };
        var panel = owner with { Handle = 103, Title = "Options" };
        var foreign = owner with { Handle = 104, Pid = 17 };
        var anchor = new ForegroundAnchor(panel.Handle, panel.Pid, [106, owner.Handle]);
        Target[] visible = [sibling, foreign, owner];
        if (WindowChoice.Context([.. visible, panel], false, anchor, sibling) != panel ||
            WindowChoice.Context(visible, false, anchor, sibling) != owner ||
            WindowChoice.Context(visible, true, anchor, panel) != owner ||
            WindowChoice.Context(visible, true, anchor, sibling) != sibling ||
            WindowChoice.Context(visible, true, anchor, null) != owner ||
            WindowChoice.Context(visible, false, new(0, 0, []), owner) != owner)
            throw new InvalidOperationException("当前窗口、弹窗所属窗口与上次操作窗口混淆");
        if (WindowChoice.Context([sibling, foreign], false, anchor, owner) != null ||
            WindowChoice.Context(visible, false, anchor, owner, closeWindow: true) != null ||
            WindowChoice.Context(visible, true, anchor, null, closeWindow: true) != null ||
            WindowChoice.Context(visible, true, anchor, owner with { Handle = 105 }) != null ||
            WindowChoice.Context(visible, true, anchor, panel with { Process = "changed" }) != null ||
            WindowChoice.Context([.. visible, panel with { Pid = foreign.Pid }], false, anchor, owner) != null ||
            WindowChoice.Context([owner with { Pid = foreign.Pid }], false, anchor, owner) != null)
            throw new InvalidOperationException("错误接管了同名窗口、同进程其他窗口或被复用的句柄");
    }

    static async Task AutoTest(MainWindow main, Process child)
    {
        CheckWindowContexts();
        var p = new Step("point", X: 300, Y: 500);
        if (!Agent.SamePoint(p, p with { X = 305, Text = "another label" }) || Agent.SamePoint(p, p with { X = 680 }))
            throw new InvalidOperationException("视觉重复点击判定错误");
        Target a = new(1, 11, "notepad", "周报.txt - Notepad"), b = new(2, 22, "notepad", "记录.txt - Notepad");
        Target[] pair = [a, b];
        if (a.AppLabel != "notepad" || (a with { Process = "viewerhost", Title = "Viewer" }).AppLabel != "Viewer")
            throw new Exception("Unexpected display name for hosted window");
        if (WindowChoice.Choose(pair, "在周报里写", b, b) != a || WindowChoice.Choose(pair, "记事本里写", a, b) != a ||
            WindowChoice.Choose(pair, "接着追加", a, b) != b || WindowChoice.Choose(pair, "写到记事本", null, null) != null ||
            WindowChoice.Match(pair, a with { Pid = 22 }) != null) throw new InvalidOperationException("窗口选择错误");

        using var timeout = new CancellationTokenSource(30000);
        var ct = timeout.Token;
        var t = await App.FindPractice(child, ct);
        await FocusTest(t, ct);
        main.Activate();
        var panel = new WindowInteropHelper(main).Handle;
        if (GetForegroundWindow() != panel) await Task.Run(() => AutomationElement.FromHandle(panel).SetFocus(), ct);
        await Task.Delay(180, ct);
        var found = await main.Resolve("current", "当前窗口", ct);
        if (found.Handle != t.Handle || GetForegroundWindow() != panel) throw new InvalidOperationException("未正确捕获唤出前窗口。");
        await found.Activate(ct);
        main.Hide();
        await Task.Delay(120, ct);
        File.WriteAllText("auto-trace.txt", "foreground matched\n");
        var probe = new ObserveProbe();
        var agent = new Agent(probe, status => File.AppendAllText("auto-trace.txt", status + "\n"), autoVision: true);
        await agent.Run(t, "输入 ABC 并确认输入", ct);
        var label = await Task.Run(() => AutomationElement.FromHandle(t.Handle).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "Result")).Current.Name, ct);
        if (label != "已确认 1 次 · ABC" || probe.Calls != 5 || agent.VisualRounds != 1 || agent.Count != 2)
            throw new InvalidOperationException("自动视觉结果错误");
        var off = new ObserveProbe(true);
        File.AppendAllText("auto-trace.txt", "checking controls-only mode\n");
        try
        {
            await new Agent(off, _ => { }).Run(t, "查看", ct);
            throw new InvalidOperationException("设置未阻止截图");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("已关闭自动视觉") && off.Calls == 1) { }
        await CheckStaleControls(t, ct);
        await CheckTimeouts(t, ct);
        var protectedPanel = new System.Windows.Controls.StackPanel();
        protectedPanel.Children.Add(new System.Windows.Controls.PasswordBox { Margin = new Thickness(20), Height=40,
            Background=Brushes.OrangeRed, Password="dummy" });
        protectedPanel.Children.Add(new System.Windows.Controls.Button { Content="Continue", Height=32 });
        var password = new Window { Width = 320, Height = 190, Content = protectedPanel };
        File.AppendAllText("auto-trace.txt", "checking password field\n");
        try
        {
            password.Show();
            var target = new Target(new WindowInteropHelper(password).Handle, Environment.ProcessId, "OpenSkydive.Win", "密码框测试");
            await FocusTest(target, ct);
            var reader = new ControlReader();
            var controls = await reader.Observe(target, true, _=>{}, ct);
            var masked = await reader.WithImage(target, controls, ct);
            CheckMaskedPreview(masked);
            if (!masked.Items.Any(i => i.Name=="Continue") || masked.Items.Any(i=>i.Editable))
                throw new Exception("Protected input exposed or neighboring control lost");
        }
        finally { password.Close(); }
        await CheckPopups(ct);
        // Separate budget for the additional real-window transitions, independent
        // of the time already spent on the slow UIA and password fixtures.
        File.AppendAllText("auto-trace.txt", "checking modal handoff\n");
        using var handoffTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await CheckModalHandoff(handoffTimeout.Token);
        File.WriteAllText("auto-test.txt", "ok=True windowMatch=True activated=True controlsFirst=True visualRounds=1 resumedControls=True noReplay=True optOut=True passwordMasked=True ownedPopup=True modalHandoff=True lateOwner=True existingBlocked=True siblingBlocked=True timeoutFallback=True delayedScan=True delayedPasswordBlocked=True privacyRetry=True privacyFallbackVision=True privacyRetryBlocked=True boundedPrivacyRetry=True lateClickBlocked=True inFlightNotRetried=True staleBatch=True staleBounded=True");
    }

    sealed class ObservationComplete : Exception;
    sealed class ImageProbe : IPlanner
    {
        public int Calls;
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            if (snapshot.Image == null || snapshot.Items.Any(c => !c.Focused || !c.Editable))
                throw new InvalidOperationException("慢控件结果混入画面");
            Calls++;
            if (Calls == 2) throw new ObservationComplete();
            return Task.FromResult(new Plan([new Step("wait")], false));
        }
    }

    sealed class PrivacyProbe(bool wait) : IPlanner
    {
        public int ControlCalls, ImageCalls;
        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (view.Image != null)
            {
                ImageCalls++;
                if (view.Image.Length == 0 || view.LocalFrame == null || view.ControlsOnly)
                    throw new Exception("Missing verified frame");
                throw new ObservationComplete();
            }
            if (++ControlCalls > 1 || view.Items.Count == 0)
                throw new Exception("Empty or repeated controls-only fallback");
            if (wait) return Task.FromResult(new Plan([new Step("wait")], false));
            return Task.FromResult(new Plan([], false, NeedVision: true));
        }
    }

    static async Task CheckTimeouts(Target target, CancellationToken ct)
    {
        int scans = 0, dispatched = 0;
        var probe = new ImageProbe();
        var slow = new Agent(probe, _ => { }, true)
        {
            Controls = new ControlReader
            {
                Budget = TimeSpan.FromMilliseconds(100),
                Inspect = (t, _) =>
                {
                    Interlocked.Increment(ref scans);
                    Thread.Sleep(350);
                    return new Snapshot(Bounds(t.Handle), []);
                }
            }
        };
        try { await slow.Run(target, "检查画面", ct); throw new InvalidOperationException("未重新读取画面"); }
        catch (ObservationComplete) when (probe.Calls == 2 && scans == 1 && slow.VisualRounds == 2 && slow.Count == 0) { }

        // The first budget expires with an empty control list. Continue the
        // same check, and never use a delayed negative result as permission.
        foreach (var protectedField in new[] { false, true })
        {
            int checks = 0, waits = 0;
            using var resumeCheck = new ManualResetEventSlim();
            var reader = new ControlReader
            {
                PrivacyBudget = TimeSpan.FromMilliseconds(65),
                CheckPrivacy = (_, token) =>
                {
                    Interlocked.Increment(ref checks);
                    resumeCheck.Wait(token);
                    if (protectedField) LegacyCheck.CheckState(0x20000000);
                }
            };
            var empty = new Snapshot(Bounds(target.Handle), []);
            try
            {
                var frame = await reader.WithImage(target, empty, ct, status: _ => { waits++; resumeCheck.Set(); });
                if (protectedField || frame.Image == null) throw new Exception("Wrong delayed image outcome");
            }
            catch (InvalidOperationException ex) when (protectedField && ex.Message.Contains("检测到密码框")) { }
            if (checks != 1 || waits != 1) throw new Exception("Repeated or abandoned a slow privacy check");
        }

        // A timed-out check must neither authorize a frame nor permanently
        // lock a window into controls-only mode. Exercise the whole agent loop.
        async Task RetryPrivacy(int failures, bool controls = false, bool password = false, bool wait = false)
        {
            int checks = 0;
            var review = new PrivacyProbe(wait);
            var agent = new Agent(review, _ => { }, true)
            {
                VisualFirst = true,
                Controls = new ControlReader
                {
                    Inspect = (t, token) => controls && Volatile.Read(ref checks) > 0
                        ? Desktop.Inspect(t, token) : new Snapshot(Bounds(t.Handle), []),
                    CheckPrivacy = (_, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (Interlocked.Increment(ref checks) <= failures) throw new TimeoutException();
                        if (password) LegacyCheck.CheckState(0x20000000);
                    }
                }
            };
            bool permanent = failures == int.MaxValue;
            int frames = password || permanent ? 0 : 1;
            try { await agent.Run(target, "检查画面", ct); throw new Exception("Privacy probe did not stop"); }
            catch (ObservationComplete) when (frames == 1) { }
            catch (InvalidOperationException ex) when (password && ex.Message.Contains("检测到密码框")) { }
            catch (InvalidOperationException) when (permanent && checks is >= 2 and <= 3) { }
            if ((!permanent && checks != failures + 1) || review.ControlCalls != (controls ? 1 : 0) ||
                review.ImageCalls != frames || agent.VisualRounds != frames || agent.Count != 0)
                throw new Exception($"Privacy retry checks={checks}, controls={review.ControlCalls}, frames={review.ImageCalls}, actions={agent.Count}");
        }
        await RetryPrivacy(1);
        await RetryPrivacy(2);
        await RetryPrivacy(1, controls: true);
        await RetryPrivacy(1, controls: true, wait: true);
        await RetryPrivacy(1, password: true);
        await RetryPrivacy(int.MaxValue);

        // Native providers can return success long after their caller gave
        // up. A second run must not overlap them or inherit that success.
        using (var release = new ManualResetEventSlim())
        {
            int count = 0;
            var isolated = new ControlReader
            {
                PrivacyBudget = TimeSpan.FromMilliseconds(150),
                CheckPrivacy = (_, _) =>
                {
                    if (Interlocked.Increment(ref count) == 1) release.Wait(ct);
                    else LegacyCheck.CheckState(0x20000000);
                }
            };
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    try { await isolated.Verify(target, ct); throw new Exception("Used expired privacy result"); }
                    catch (ImageCheckTimeout) { }
                }
                if (count != 1) throw new Exception("Concurrent privacy scans");
            }
            finally { release.Set(); }
            try { await isolated.Verify(target, ct); throw new Exception("Stale authorization"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("检测到密码框") && count == 2) { }
        }

        var off = new Agent(probe, _ => { })
        {
            Controls = new ControlReader { Inspect = (_, _) => throw new TimeoutException() }
        };
        try { await off.Run(target, "检查画面", ct); throw new InvalidOperationException("错误地启用了视觉"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("自动视觉已关闭") && off.VisualRounds == 0) { }

        // Force both orderings. No real click is sent in either case.
        foreach (bool started in new[] { false, true })
        {
            using var resume = new ManualResetEventSlim();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await PointerWindow.DispatchOnce(target, commit =>
                {
                    try
                    {
                        if (!started) resume.Wait(ct);
                        commit();
                        Interlocked.Increment(ref dispatched);
                        if (started) resume.Wait(ct);
                    }
                    finally { done.TrySetResult(); }
                }, TimeSpan.FromMilliseconds(200), ct);
                throw new InvalidOperationException("未触发超时");
            }
            catch (BeforeClickTimeout) when (!started) { }
            catch (InvalidOperationException ex) when (started && ex.Message.Contains("无法确认是否生效")) { }
            finally { resume.Set(); }
            await done.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            if (dispatched != (started ? 1 : 0)) throw new InvalidOperationException("超时后错误派发");
        }
    }

    sealed class PopupProbe : IPlanner
    {
        public Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
            var name = history.Count == 0 ? "展开选项" : t.Title == "子面板" ? "选择蓝色" : "检查结果";
            var button = view.Items.Single(i => i.Name == name);
            return Task.FromResult(new Plan([new Step("click", button.Id)], name == "检查结果"));
        }
    }
    static async Task CheckPopups(CancellationToken ct)
    {
        var open = new System.Windows.Controls.Button { Content = "展开选项" };
        var pick = new System.Windows.Controls.Button { Content = "选择蓝色" };
        var root = new Window { Title = "主面板", Width = 320, Height = 170, Content = open };
        var child = new Window { Title = "子面板", Width = 280, Height = 150, Content = pick };
        var sibling = new Window { Title = "同进程无关窗口", Width = 280, Height = 150 };
        bool done = false;
        open.Click += (_, _) =>
        {
            if (open.Content.Equals("检查结果")) done = true;
            else { child.Owner = root; child.Show(); }
        };
        pick.Click += (_, _) => { open.Content = "检查结果"; child.Close(); root.Activate(); };
        try
        {
            root.Show();
            var t = new Target(new WindowInteropHelper(root).Handle, Environment.ProcessId, "OpenSkydive.Win", root.Title);
            await FocusTest(t, ct);
            var agent = new Agent(new PopupProbe(), msg => File.AppendAllText("auto-trace.txt", msg + "\n"));
            await agent.Run(t, "查看选项", ct);
            if (!done || agent.Count != 3 || agent.ActiveTarget != t) throw new InvalidOperationException("未回到原窗口");
            var tracker = new PopupTracker();
            var late = new Window { Title = "延迟建立归属", Width = 240, Height = 125 };
            tracker.BeforeClick(t);
            late.Show();
            var transition = tracker.AfterClick(t, ct);
            await Task.Delay(125, ct);
            late.Owner = root;
            if ((await transition)?.Handle != new WindowInteropHelper(late).Handle)
                throw new InvalidOperationException("未跟随延迟就绪的弹窗");
            var anchor = ForegroundAnchor.Capture(new WindowInteropHelper(late).Handle, t.Pid);
            if (tracker.Root != t || anchor.Match([t]) != t)
                throw new InvalidOperationException("弹窗覆盖了原操作窗口的上下文");
            root.Activate();
            await FocusTest(t, ct);
            tracker = new PopupTracker();
            tracker.BeforeClick(t);
            late.Activate();
            try { await tracker.AfterClick(t, ct); throw new InvalidOperationException("未拦截原有弹窗"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("前台已切换")) { }
            late.Close();
            await FocusTest(t, ct);
            tracker.BeforeClick(t);
            sibling.Show();
            await Task.Delay(140, ct);
            try { await tracker.AfterClick(t, ct); throw new InvalidOperationException("未拦截无关窗口"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("前台已切换")) { }
        }
        finally { sibling.Close(); root.Close(); }
    }
}
