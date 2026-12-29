using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Automation;
using System.Runtime.InteropServices;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static async Task CreateCloseLive(MainWindow main)
    {
        const string goal = "新建一个word文件，然后关闭它（不保存）";
        if (!SavePrompt.DiscardRequested(goal) || !SavePrompt.DiscardRequested("关闭它 (不保存)") ||
            SavePrompt.DiscardRequested("关闭它（不保存到云端）")) throw new Exception("括号限定错误");
        if (Process.GetProcessesByName("WINWORD").Any()) throw new Exception("Word 正在使用，跳过测试");
        main.Activate();
        await Task.Delay(450);
        await main.Start(goal, new BodyProbe(), interactive: true);
        if (main.TestError != null) throw new Exception(main.TestError.ToString());
        if (main.TestImageTarget is not { } target || !target.Process.Equals("winword", StringComparison.OrdinalIgnoreCase)
            || !main.LastNotice.Contains("已新建") || !main.LastNotice.Contains("新文档窗口已关闭") ||
            Native.Windows().Any(t => t.Pid == target.Pid))
            throw new Exception("新建与关闭结果错误 " + main.LastNotice);
        File.WriteAllText("create-close-live.txt", "ok=True cold=True " + main.LastNotice);
    }

    static async Task CloseLive(MainWindow main)
    {
        const string goal = "关闭当前窗口，别保存";
        foreach (var denied in new[] { "关闭当前窗口", "保存后关闭", "别关闭，不保存", "如何关闭窗口，不保存？", "关闭标签页，别保存", "关闭窗口，别保存到云端", "不要关闭窗口，别保存" })
            if (SavePrompt.DiscardRequested(denied)) throw new Exception("不应允许放弃修改 " + denied);
        if (!SavePrompt.DiscardRequested(goal) || !SavePrompt.DiscardRequested("关掉这个文档不要保存") || !SavePrompt.DiscardRequested("Close this window without saving") ||
            !SavePrompt.DiscardButton("不保存(N)") || !SavePrompt.DiscardButton("Don’t Save") || SavePrompt.DiscardButton("保存"))
            throw new Exception("保存提示解析失败");
        if (Process.GetProcessesByName("WINWORD").Any(p => p.MainWindowHandle != 0)) throw new Exception("Word 正在使用，跳过测试");
        using var timeout = new CancellationTokenSource(45000);
        var ct = timeout.Token;
        var route = await Live().Decide(goal, ct);
        if (route.Mode != "operate" || !route.CloseWindow || route.App is not ("current" or "last"))
            throw new Exception($"关闭意图错误 {route.Mode} {route.App} {route.CloseWindow}");
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID("Word.Application", true)!)!;
        if (app.Documents.Count != 0) throw new Exception("测试实例非空。");
        const string sample = "OpenSkydive unsaved test 9328";
        Target? target = null;
        try
        {
            dynamic seed = app.Documents.Add();
            app.Visible = true;
            dynamic temporary = app.Documents.Add();
            temporary.Content.Text = sample;
            await Task.Delay(1400, ct);
            var h = GetAncestor((nint)(int)app.ActiveWindow.Hwnd, 2);
            target = Native.Windows().Single(w => w.Handle == h && w.Process.Equals("winword", StringComparison.OrdinalIgnoreCase));
            if (!target.Active)
                await Task.Run(() => AutomationElement.FromHandle(h).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)).SetFocus(), ct);
            await FocusTest(target, ct);
            var agent = new Agent(new BodyProbe(), _ => { }) { CloseWindow = route.CloseWindow };
            try { await agent.Run(target, goal, ct); }
            catch (Exception e) { throw new Exception($"steps={agent.Count} " + e); }
            if (agent.Count != 2 || !agent.Closures.Used || app.Documents.Count != 1 ||
                seed.Content.Text.Trim() != "" || agent.Outcome?.Contains("不保存") != true) throw new Exception("没有只关闭临时文档 " + agent.Outcome);
            var compound = new Agent(new BodyProbe(), _ => { });
            var prior = Native.Windows().Single(w => w.Handle == GetAncestor((nint)(int)seed.ActiveWindow.Hwnd, 2));
            await FocusTest(prior, ct);
            await compound.Run(prior, "创建一个文档，写入sample，再关掉它（不保存）", ct,
                stages: [new("createDocument", Part: 1), new("operate", Part: 2), new("closeWindow", Part: 3)]);
            if (compound.Count != 4 || !compound.DidWrite || app.Documents.Count != 1 || seed.Content.Text.Trim() != "" ||
                compound.Outcome?.Contains("不保存") != true) throw new Exception("组合操作错误 " + compound.Outcome);
            await TestCloseBatch(ct);
            await CheckSaveChoice(false, ct);
            await CheckSaveChoice(true, ct);
            File.WriteAllText("close-live.txt", $"ok=True steps={agent.Count} composed={compound.Count} originalIntact=True singleClose=True choiceRequired=True englishDialog=True " + agent.Outcome);
        }
        finally
        {
            await Task.Delay(800);
            if (target != null && Pid(target.Handle) == target.Pid && !IsWindowEnabled(target.Handle))
            {
                var cancel = AutomationElement.FromHandle(target.Handle).FindFirst(TreeScope.Descendants,
                    new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "取消"), new PropertyCondition(AutomationElement.NameProperty, "Cancel"))));
                if (cancel?.TryGetCurrentPattern(InvokePattern.Pattern, out var p) == true) ((InvokePattern)p).Invoke();
                await Task.Delay(1000);
            }
            bool own = app.Documents.Count <= 2;
            foreach (dynamic doc in app.Documents)
                if (doc.Path != "" || doc.InlineShapes.Count != 0 || ((string)doc.Content.Text).Trim() is not ("" or sample)) own = false;
            if (own) app.Quit(0);
        }
    }

    static async Task CheckSaveChoice(bool discard, CancellationToken ct)
    {
        var window = new Window { Title = "Unsaved sample", Width = 470, Height = 230 };
        Window? dialog = null;
        bool cleanup = false;
        int clicks = 0;
        window.Closing += (_, e) =>
        {
            if (cleanup) return;
            var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            dialog = new Window
            {
                Owner = window,
                Title = "Save changes?",
                Content = row,
                Width = 410,
                Height = 150,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            foreach (var label in new[] { "Save", "Don't Save", "Cancel" })
            {
                var b = new System.Windows.Controls.Button { Content = label, Width = 118, Height = 48 };
                b.Click += (_, _) => { clicks++; dialog.DialogResult = label == "Don't Save"; };
                row.Children.Add(b);
            }
            e.Cancel = dialog.ShowDialog() != true;
        };
        try
        {
            window.Show();
            var t = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "OpenSkydive.Win", window.Title);
            await FocusTest(t, ct);
            var agent = new Agent(new BodyProbe(), _ => { }) { CloseWindow = true };
            try { await agent.Run(t, discard ? "Close this window without saving" : "关闭当前窗口", ct); }
            catch (InvalidOperationException ex) when (!discard && ex.Message.Contains("未丢弃")) { }
            if (discard ? clicks != 1 || window.IsVisible : clicks != 0 || dialog?.IsVisible != true)
                throw new Exception("保存选择有误");
        }
        finally
        {
            cleanup = true;
            if (dialog?.IsVisible == true) dialog.Close();
            if (window.IsVisible) await window.Dispatcher.InvokeAsync(window.Close);
        }
    }

    [DllImport("oleaut32.dll", PreserveSig = false)]
    static extern void GetActiveObject(ref Guid clsid, nint reserved, [MarshalAs(UnmanagedType.IUnknown)] out object obj);

    static async Task ImageTest(MainWindow main, string mode)
    {
        bool cold = mode == "--image-cold";
        var goal = cold ? "把当前桌面截图然后放进一个新建word文件" : "把桌面截图然后把图片放进一个新建的word里面";
        var decision = new Decision("operate", InsertDesktopImage: true);
        if (!DesktopImage.Requested(goal, decision) || DesktopImage.Requested("不要截屏", decision) ||
            DesktopImage.Requested("把窗口截图插入文档", decision) || DesktopImage.Requested("写一篇文档", decision))
            throw new Exception("截屏范围错误");
        if (Process.GetProcessesByName("WINWORD").Length > 0) throw new Exception("已有 Word 打开，跳过隔离测试。");
        using var timer = new CancellationTokenSource(65000);
        var ct = timer.Token;
        dynamic app = null!, seed = null!;
        var wordType = Type.GetTypeFromProgID("Word.Application", true)!;
        var cover = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Background = new LinearGradientBrush(Colors.SteelBlue, Colors.LightSkyBlue, 25),
            Content = new System.Windows.Controls.TextBlock
            {
                Text = "OpenSkydive  ·  屏幕截图测试",
                FontSize = 42,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        try
        {
            if (!cold)
            {
                app = Activator.CreateInstance(wordType)!;
                if (app.Documents.Count != 0) throw new Exception("测试实例非空。");
                seed = app.Documents.Add();
                app.Visible = true;
                await Task.Delay(700, ct);
                var h = GetAncestor((nint)(int)app.ActiveWindow.Hwnd, 2);
                var target = Native.Windows().Single(t => t.Handle == h && t.Process.Equals("winword", StringComparison.OrdinalIgnoreCase));
                await FocusTest(target, ct);
                var fileTab = await Task.Run(() => AutomationElement.FromHandle(h).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "FileTabButton")), ct);
                ((InvokePattern)fileTab.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                await Task.Delay(850, ct);
                var start = await Task.Run(() => Desktop.Inspect(target, ct), ct);
                if (Agent.BodyOf(start) != null || !start.Items.Any(i => i.Editable && i.ProviderId == "HomePageSearchBox"))
                    throw new Exception("未进入带搜索框的主页。");
            }
            var prior = Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
            var originalPixels = prior == null ? null : Pixels(prior);
            var area = VirtualScreen();
            cover.Show();
            SetWindowPos(new WindowInteropHelper(cover).Handle, -1, area.Left, area.Top, area.Width, area.Height, 0x40);
            main.Show();
            main.Activate();
            var panel = new WindowInteropHelper(main).Handle;
            if (GetForegroundWindow() != panel)
                await Task.Run(() => AutomationElement.FromHandle(panel).SetFocus(), ct);
            await Task.Delay(450, ct);
            if (GetForegroundWindow() != panel) throw new Exception("测试面板未激活。");
            var captured = false;
            main.DesktopCaptured += () => { captured = true; cover.Hide(); };
            await main.Start(goal, new BodyProbe(), interactive: true);
            if (cold)
            {
                if (main.TestImageTarget is not { } launched || !launched.Process.Equals("winword", StringComparison.OrdinalIgnoreCase))
                    throw new Exception("未打开目标 " + main.LastNotice);
                var fg = GetForegroundWindow();
                var focus = $"old={launched.Handle} alive={Pid(launched.Handle) == launched.Pid} current={fg} same={Pid(fg) == launched.Pid} panel={fg == panel} visible={IsWindowVisible(launched.Handle)}";
                main.Activate();
                await Task.Delay(650, ct);
                var clsid = wordType.GUID;
                GetActiveObject(ref clsid, 0, out var instance);
                dynamic candidate = instance;
                if (Process.GetProcessesByName("WINWORD") is not [var word] || word.Id != launched.Pid ||
                    candidate.Documents.Count > 0 && Pid((nint)(int)candidate.ActiveWindow.Hwnd) != launched.Pid)
                    throw new Exception("测试进程不唯一");
                app = candidate;
                if (main.TestError != null) throw new Exception(focus + " docs=" + app.Documents.Count + " " + main.TestError);
            }
            if (main.TestError != null) throw new Exception(main.LastNotice + " " + main.TestError);
            var count = (int)app.ActiveDocument.InlineShapes.Count;
            var total = (int)app.Documents.Count;
            if (!captured || count != 1 || total != (cold ? 1 : 2) || !cold && (seed.InlineShapes.Count != 0 || seed.Content.Text.Trim() != "") ||
                !main.LastNotice.Contains("核实正文")) throw new Exception($"capture={captured} docs={total} pictures={count} {main.LastNotice}");
            var image = app.ActiveDocument.InlineShapes[1];
            if (main.LastCapture is not { } preview || preview.PixelWidth != area.Width || preview.PixelHeight != area.Height)
                throw new Exception("缺少完整截图预览");
            await Task.Delay(200, ct);
            main.RenderTo("capture-panel.png");
            if (Math.Abs((double)image.Width / image.Height - (double)area.Width / area.Height) > .02)
                throw new Exception("截图比例不符");
            if (prior != null && (Clipboard.GetImage() is not { } after || prior.PixelWidth != after.PixelWidth || prior.PixelHeight != after.PixelHeight ||
                !originalPixels!.SequenceEqual(Pixels(after))))
                throw new Exception("剪贴板图片没有还原");
            static byte[] Pixels(System.Windows.Media.Imaging.BitmapSource source)
            {
                var rgb = new System.Windows.Media.Imaging.FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
                byte[] pixels = new byte[3 * rgb.PixelWidth * rgb.PixelHeight];
                rgb.CopyPixels(pixels, 3 * rgb.PixelWidth, 0);
                return pixels;
            }
            File.WriteAllText(mode[2..] + ".txt", $"ok=True desktop={area.Width}x{area.Height} cold={cold} pictures={count} docs={total} clipboardImageRestored={prior != null} " + main.LastNotice);
        }
        finally
        {
            cover.Close();
            if (app != null)
            {
                bool own = app.Documents.Count <= 2;
                foreach (dynamic doc in app.Documents)
                {
                    var onlyPicture = doc.InlineShapes.Count == 1 && doc.Content.Start == doc.InlineShapes[1].Range.Start &&
                        doc.Content.End == doc.InlineShapes[1].Range.End + 1;
                    if (doc.Path != "" || doc.Shapes.Count != 0 || !onlyPicture && ((string)doc.Content.Text).Trim() != "") own = false;
                }
                if (own) app.Quit(0);
            }
        }
    }

    sealed class BodyProbe : IPlanner
    {
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            if (goal.Contains("计算器")) throw new Exception("未能从新文档中找到正文");
            var editor = Agent.BodyOf(snapshot) ?? throw new Exception("没有正文");
            return Task.FromResult(new Plan([new Step("type", editor.Id, "sample")], true));
        }
    }

    // COM creates and inspects only the disposable test fixture. All actions under
    // test go through the foreground agent, never the document object model.
    static async Task DocumentTest(string mode)
    {
        const string goal = "打开计算器计算根号30的结果乘20除1.77，然后把算出来的结果保留四位小数写进一个新建的word";
        using var timeout = new CancellationTokenSource(80000);
        var ct = timeout.Token;
        bool routed = false;
        if (mode == "--document-live")
        {
            var d = await Live().Decide(goal, ct, AppCatalog.Discover(goal, ct));
            if (d.Mode != "operate" || !d.App.Contains("word", StringComparison.OrdinalIgnoreCase) || !d.NewDocument || d.Stages != null)
                throw new Exception($"route={d.Mode}/{d.App} newDocument={d.NewDocument}");
            routed = d.NewDocument;
        }
        if (Process.GetProcessesByName("WINWORD").Length != 0) throw new Exception("已有 Word 打开，跳过隔离测试。");
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID("Word.Application", true)!)!;
        if (app.Documents.Count != 0) throw new Exception("测试实例非空。");
        var agent = new Agent(new BodyProbe(), _ => { }, autoVision: true) { NewDocument = routed };
        var pos = Pointer();
        try
        {
            dynamic seed = app.Documents.Add();
            app.Visible = true;
            await Task.Delay(700, ct);
            var h = GetAncestor((nint)(int)app.ActiveWindow.Hwnd, 2);
            var target = Native.Windows().Single(t => t.Handle == h && t.Process.Equals("winword", StringComparison.OrdinalIgnoreCase));
            await FocusTest(target, ct);
            app.CommandBars.ExecuteMso("FileNew");
            await Task.Delay(800, ct);
            var start = await Task.Run(() => Desktop.Inspect(target, ct), ct);
            if (Agent.BodyOf(start) != null || !start.Items.Any(c => c.Editable))
                throw new Exception("未复现无正文的模板页");
            await agent.Run(target, goal, ct);
            if (app.Documents.Count != 2 || app.ActiveDocument.Content.Text.Trim() != "61.8896" || seed.Content.Text.Trim() != "" ||
                !agent.DidWrite || agent.Outcome?.Contains("61.8896") != true) throw new Exception("新文档结果错误 " + agent.Outcome);
            dynamic first = app.ActiveDocument;
            var next = new Agent(new BodyProbe(), _ => { }) { NewDocument = true };
            await next.Run(agent.ActiveTarget!, "另起一份文档写入 sample", ct);
            if (app.Documents.Count != 3 || app.ActiveDocument.Content.Text.Trim() != "sample" || first.Content.Text.Trim() != "61.8896" ||
                seed.Content.Text.Trim() != "" || !next.DidWrite || pos != Pointer()) throw new Exception("另一份文档验证失败");
            File.WriteAllText(mode[2..] + ".txt", $"ok=True liveRoute={routed} primaryUnchanged=True previousIntact=True " + agent.Outcome);
        }
        catch (Exception e) { throw new Exception(e.ToString()); }
        finally
        {
            if (agent.NewCalculator != null) await Task.Run(() => Calculator.CloseTestWindow(agent.NewCalculator));
            bool own = app.Documents.Count <= 3;
            foreach (dynamic doc in app.Documents)
                if (doc.Path != "" || ((string)doc.Content.Text).Trim() is not ("" or "61.8896" or "sample")) own = false;
            if (own) app.Quit(0);
        }
    }
}
