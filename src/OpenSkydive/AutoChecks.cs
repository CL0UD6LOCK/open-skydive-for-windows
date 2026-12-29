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
    // Exercise real model routing without showing windows, reading desktop pixels or sending input.
    internal static int RoutingTest()
    {
        try
        {
            foreach (var label in new[] { "打开", "新建工作簿", "播放", "Open", "New" })
                if (Agent.NeedsApproval("EXCEL", "打开", new Step("click"), label)) throw new InvalidOperationException("普通操作被误拦截");
            foreach (var label in new[] { "删除", "覆盖已有文件", "确认付款", "发送", "Delete", "Overwrite" })
                if (!Agent.NeedsApproval("EXCEL", "打开", new Step("click"), label)) throw new InvalidOperationException("高风险操作未拦截");
            if (Agent.NeedsApproval("EXCEL", "新建", new Step("point"), "空白工作簿") ||
                !Agent.NeedsApproval("Demo", "给联系人发第一个表情包", new Step("click"), "贴纸 1") ||
                !Agent.NeedsApproval("Demo", "发给联系人", new Step("point"), "打开") ||
                !Agent.NeedsApproval("EXCEL", "打开", new Step("point"), "") ||
                !Agent.NeedsApproval("EXCEL", "删除文件", new Step("click"), "确定"))
                throw new InvalidOperationException("坐标或确认按钮的风险判断有误");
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
                if (route is not { Mode: "operate", App: "current" }) throw new InvalidOperationException("未选择当前窗口");
                var first = await model.Next(goal, target, view, [], ct);
                if (!first.NeedVision || first.Actions is { Length: > 0 }) throw new InvalidOperationException("控件不足时模型未请求看图");
                var visual = await model.Next(goal, target, view with { Image = image }, [], ct);
                if (visual.Actions is not [{ Op: "point", X: > 580 and < 920, Y: > 300 and < 675 }])
                    throw new InvalidOperationException("未定位蓝色区域");
                var direct = await model.Next("点击帮助按钮", target, view, [], ct);
                if (direct.NeedVision || direct.Actions is not [{ Op: "click", Id: 1 }]) throw new InvalidOperationException("标准按钮未直接操作");
            }).GetAwaiter().GetResult();
            File.WriteAllText("routing-test.txt", "ok=True current=True requestedVision=True bluePoint=True directControl=True riskChecks=True");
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

    static async Task AutoTest(MainWindow main, Process child)
    {
        var p = new Step("point", X: 300, Y: 500);
        if (!Agent.SamePoint(p, p with { X = 305, Text = "another label" }) || Agent.SamePoint(p, p with { X = 680 }))
            throw new InvalidOperationException("视觉重复点击判定错误");
        Target a = new(1, 11, "notepad", "周报.txt - Notepad"), b = new(2, 22, "notepad", "记录.txt - Notepad");
        Target[] pair = [a, b];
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
        var agent = new Agent(probe, status => File.AppendAllText("auto-trace.txt", status + "\n"), (_, _, _) => false, autoVision: true);
        await agent.Run(t, "输入 ABC 并确认输入", ct);
        var label = await Task.Run(() => AutomationElement.FromHandle(t.Handle).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "Result")).Current.Name, ct);
        if (label != "已确认 1 次 · ABC" || probe.Calls != 5 || agent.VisualRounds != 1 || agent.Count != 2)
            throw new InvalidOperationException("自动视觉结果错误");
        var off = new ObserveProbe(true);
        File.AppendAllText("auto-trace.txt", "checking controls-only mode\n");
        try
        {
            await new Agent(off, _ => { }, (_, _, _) => false).Run(t, "查看", ct);
            throw new InvalidOperationException("设置未阻止截图");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("已关闭自动视觉") && off.Calls == 1) { }
        var password = new Window { Width = 320, Height = 140, Content = new System.Windows.Controls.PasswordBox { Margin = new Thickness(20) } };
        File.AppendAllText("auto-trace.txt", "checking password field\n");
        try
        {
            password.Show();
            var target = new Target(new WindowInteropHelper(password).Handle, Environment.ProcessId, "OpenSkydive.Win", "密码框测试");
            await FocusTest(target, ct);
            var blocked = new Agent(new ObserveProbe(true), _ => { }, (_, _, _) => false, true);
            try
            {
                await blocked.Run(target, "查看", ct);
                throw new InvalidOperationException("未阻止密码截图");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("检测到密码框") && blocked.VisualRounds == 0) { }
        }
        finally { password.Close(); }
        await CheckPopups(ct);
        File.WriteAllText("auto-test.txt", "ok=True windowMatch=True activated=True controlsFirst=True visualRounds=1 resumedControls=True noReplay=True optOut=True passwordBlocked=True ownedPopup=True siblingBlocked=True");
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
            var agent = new Agent(new PopupProbe(), msg => File.AppendAllText("auto-trace.txt", msg + "\n"), (_, _, _) => false);
            await agent.Run(t, "查看选项", ct);
            if (!done || agent.Count != 3 || agent.ActiveTarget != t) throw new InvalidOperationException("未回到原窗口");
            var tracker = new PopupTracker();
            tracker.BeforeClick(t);
            sibling.Show();
            await Task.Delay(140, ct);
            try { await tracker.AfterClick(t, ct); throw new InvalidOperationException("未拦截无关窗口"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("前台已切换")) { }
        }
        finally { sibling.Close(); root.Close(); }
    }
}
