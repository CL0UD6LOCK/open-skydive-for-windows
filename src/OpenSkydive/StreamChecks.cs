using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenSkydive;

public partial class MainWindow
{
    internal (Action<Native.Pt> avoid, Action reveal, Action<nint> begin, Action end) ExerciseOverlay()
    {
        live = true;
        return (Avoid, RevealPanel, BeginPanelControl, EndPanelControl);
    }
}

internal static partial class Acceptance
{
    sealed class InterruptPlan(MainWindow main, string words) : IPlanner
    {
        public string? Received;
        public async Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (goal == words)
            {
                Received = goal;
                return new Plan([new Step("type", view.Items.Single(c => c.Editable).Id, "B", Append: true)], true);
            }
            if (words == "追加B")
            {
                var edit = view.Items.Single(c => c.Editable);
                if (history.Count == 0)
                {
                    if (Math.Abs(main.Left - 67) > 1 || Math.Abs(main.Top - 71) > 1) throw new Exception("执行时自动停靠");
                    main.Left = 94;
                    main.Top = 87;
                    return new Plan([new Step("type", edit.Id, "A")], false);
                }
                if (!main.IsVisible || main.Goal.IsReadOnly || main.Goal.Text != "") throw new Exception("输入框不可用");
                main.Goal.Text = words;
                main.Send.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                // A stale plan can finish even after cancellation. It must not be sent.
                return new Plan([new Step("type", edit.Id, "STALE")], true);
            }
            using var audio = await Task.Run(() => TestAudio(words), ct);
            var recognizer = await Task.Run(Speech.Recognizer, ct);
            main.Listen(recognizer, audio);
            await Task.Delay(5000, ct);
            throw new InvalidOperationException("未取消后续动作");
        }
    }
    static MemoryStream TestAudio(string words)
    {
        var audio = new MemoryStream();
        using (var speaker = Speech.Speaker())
        {
            speaker.SetOutputToWaveStream(audio);
            speaker.Speak(words);
            speaker.SetOutputToNull();
        }
        audio.Position = 0;
        return audio;
    }
    static async Task StreamTest(MainWindow main, Process child)
    {
        using var timeout = new CancellationTokenSource(45000);
        var ct = timeout.Token;
        if (!Speech.IsStop("停止。") || Speech.IsStop("不要停止")) throw new InvalidOperationException("停止词错误");
        var t = await App.FindPractice(child, ct);
        main.ShowActivated = false;
        main.Show();
        await FocusTest(t, ct);
        main.SelectTarget(t);
        var mainHandle = new WindowInteropHelper(main).Handle;
        var dpi = VisualTreeHelper.GetDpi(main);
        var action = await Task.Run(() => Desktop.Inspect(t, ct).Items.First(c => c.Name == "确认输入" && c.Role == "Button"), ct);
        var targetCenter = action.Rect.Center;
        main.Left = targetCenter.X / dpi.DpiScaleX - main.ActualWidth / 2;
        main.Top = targetCenter.Y / dpi.DpiScaleY - main.ActualHeight / 2;
        await Task.Delay(120, ct);
        var obstruction = Native.Bounds(mainHandle);
        if (Native.Hit(t.Handle, obstruction.Center)) throw new Exception("未复现浮窗遮挡");
        var overlay = main.ExerciseOverlay();
        // Continuous interaction keeps the actual native surface exposed between
        // gestures. A differently placed bar must remain available for editing.
        overlay.begin(t.Handle);
        overlay.reveal();
        await Task.Delay(60, ct);
        if (main.IsVisible || !Native.Hit(t.Handle, action.Rect.Center)) throw new Exception("连续操作被浮窗遮挡");
        var testPointer = new PointerWindow { Avoid = overlay.avoid };
        try
        {
            await testPointer.Click(t, action, ct);
            // Empty practice entry updates the title without incrementing the count.
            if (!Native.Title(t.Handle).Contains("已确认 0 次")) throw new Exception("浮窗下的按钮点击失败");
        }
        finally { testPointer.Close(); overlay.end(); }
        await Task.Delay(80, ct);
        if (!t.Active || !main.IsVisible || Native.Bounds(mainHandle) != obstruction) throw new Exception("连续操作未原位恢复");
        overlay.avoid(new Native.Pt(obstruction.Right + 90, obstruction.Bottom + 90));
        if (!main.IsVisible) throw new Exception("无重叠时误隐藏");
        overlay.avoid(obstruction.Center);
        await Task.Delay(65, ct);
        if (main.IsVisible || !Native.Hit(t.Handle, obstruction.Center)) throw new Exception("浮窗未让开");
        overlay.reveal();
        await Task.Delay(80, ct);
        if (!t.Active || !main.IsVisible || Native.Bounds(mainHandle) != obstruction) throw new Exception("恢复时位置或焦点改变");
        main.HideDuringControl.IsChecked = true;
        overlay.begin(0);
        overlay.reveal();
        await Task.Delay(65, ct);
        if (main.IsVisible || !Native.Hit(t.Handle, obstruction.Center)) throw new Exception("持续隐藏时提前恢复");
        overlay.end();
        await Task.Delay(80, ct);
        if (!t.Active || !main.IsVisible || Native.Bounds(mainHandle) != obstruction) throw new Exception("持续隐藏结束后未原位恢复");
        main.HideDuringControl.IsChecked = false;
        var below = new Native.Pt(obstruction.Center.X, obstruction.Bottom + (int)(30 * dpi.DpiScaleY));
        overlay.avoid(below);
        if (!main.IsVisible) throw new Exception("进度换行前误隐藏");
        main.Inform("一行\n二行\n三行\n四行");
        await Task.Delay(120, ct);
        if (main.IsVisible || !Native.Hit(t.Handle, below)) throw new Exception("进度换行时未避让");
        main.Notice.Visibility = Visibility.Collapsed;
        overlay.end();
        await Task.Delay(80, ct);
        // Park just above the target. A taller status should trigger continuous
        // avoidance even before the planner has supplied the next coordinate.
        main.Top = Native.Bounds(t.Handle).Top / dpi.DpiScaleY - main.ActualHeight - 26;
        await Task.Delay(80, ct);
        overlay.begin(t.Handle);
        if (!main.IsVisible) throw new Exception("未重叠时隐藏了输入框");
        main.Inform("一行\n二行\n三行\n四行");
        await Task.Delay(120, ct);
        overlay.reveal();
        if (main.IsVisible) throw new Exception("连续操作中布局改变后未保持避让");
        main.Notice.Visibility = Visibility.Collapsed;
        overlay.end();
        main.Left = 67;
        main.Top = 71;
        await Task.Delay(100, ct);
        var original = Native.Bounds(new WindowInteropHelper(main).Handle);
        await main.Start("测试停止", new InterruptPlan(main, "停止"), interactive: true);
        var after = Native.Bounds(new WindowInteropHelper(main).Handle);
        if (original.Left != after.Left || original.Top != after.Top) throw new Exception("发送后输入框移动");
        if (main.Completed != 0 || !main.LastNotice.Contains("已停止")) throw new InvalidOperationException(main.LastNotice);
        var typed = new InterruptPlan(main, "追加B");
        await main.Start("测试键盘修改", typed, interactive: true);
        if (typed.Received == null || main.Completed != 1) throw new InvalidOperationException("文字补充失败 " + main.LastNotice);
        if (Math.Abs(main.Left - 94) > 1 || Math.Abs(main.Top - 87) > 1) throw new Exception("执行后覆盖了用户位置");
        var spoken = new InterruptPlan(main, "打开记事本");
        await main.Start("测试补充", spoken, interactive: true);
        if (spoken.Received == null || main.Completed != 1) throw new InvalidOperationException("语音补充失败 " + main.LastNotice);
        var value = await Task.Run(() => Desktop.ReadText(Desktop.Inspect(t, ct).Items.Single(c => c.Editable)), ct);
        if (value != "ABB") throw new InvalidOperationException("旧动作被重放或补充遗漏 " + value);
        MainWindow.RenderWindow(main, "interrupt.png", 2);
        main.Hide();
        var win = new Surface();
        try
        {
            win.Show();
            var handle = new WindowInteropHelper(win).Handle;
            var target = new Target(handle, Environment.ProcessId, "OpenSkydive.Win", win.Title);
            await FocusTest(target, ct);
            var view = await Task.Run(() => Desktop.Inspect(target, ct, true), ct);
            var point = new Step("point", X: 500, Y: 100);
            if (await Task.Run(() => FrameWatch.Changed(target, view, point, ct), ct)) throw new InvalidOperationException("静止画面误报");
            var waiting = new TaskCompletionSource<Plan>();
            var watch = FrameWatch.Monitor(target, view, waiting.Task, ct);
            await Task.Delay(420, ct);
            var timer = Stopwatch.StartNew();
            var paint = FrameWatch.WaitForPaint(target, view, Environment.TickCount64 + 1000, ct);
            var canvas = (System.Windows.Controls.Canvas)win.Content;
            var originalBrush = canvas.Background;
            canvas.Background = Brushes.Black;
            if (!await paint) throw new Exception("未在本机观察到画面刷新");
            File.WriteAllText("paint.txt", $"stableMs={timer.ElapsedMilliseconds}");
            if (!await watch.WaitAsync(TimeSpan.FromSeconds(3), ct) ||
                !await Task.Run(() => FrameWatch.Changed(target, view, point, ct, settle: true), ct))
                throw new InvalidOperationException("未发现画面变化");
            var transient = Task.Run(() => FrameWatch.Changed(target, view, point, ct, settle: true), ct);
            await Task.Delay(55, ct);
            canvas.Background = originalBrush;
            if (await transient) throw new Exception("短暂动画消退后未重新核对原画面");
        }
        finally { win.Close(); }
        File.WriteAllText("stream-test.txt", "ok=True yield=True coveredClick=True resize=True continuous=True position=True stop=True typed=True correction=True noReplay=True sceneChange=True stalePoint=True syntheticSpeech=" + spoken.Received);
    }
}
