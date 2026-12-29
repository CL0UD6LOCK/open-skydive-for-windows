using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class WaitProbe : IPlanner
    {
        public int Calls;
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            if (snapshot.Loading) throw new Exception("加载时不应调用模型");
            ++Calls;
            if (Calls == 1) return Task.FromResult(new Plan([], false, "页面正在加载"));
            if (Calls <= 4) return Task.FromResult(new Plan([new Step("wait")], false));
            var ready = snapshot.Items.Single(i => i.Name == "下一步");
            return Task.FromResult(new Plan([new Step("click", ready.Id)], true));
        }
    }

    internal static int PatienceTest(Application app)
    {
        var bar = new ProgressBar { Height = 24, IsIndeterminate = true };
        AutomationProperties.SetName(bar, "正在加载");
        var button = new Button { Content = "准备中", Height = 45 };
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        var window = new Window {
            Title = "本地延迟加载测试", Height = 170, Width = 360,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel { Children = { bar, button } }
        };
        window.ContentRendered += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            int result = 1;
            using var timeout = new CancellationTokenSource(26000);
            var ct = timeout.Token;
            try
            {
                var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "Test", window.Title);
                await FocusTest(target, ct);
                if (!(await Task.Run(() => Desktop.Inspect(target, ct), ct)).Loading)
                    throw new Exception("未读取到启动指示器");
                var probe = new WaitProbe();
                async Task Load()
                {
                    await Task.Delay(1300, ct);
                    bar.IsIndeterminate = false;
                    AutomationProperties.SetName(bar, "播放进度");
                    await Task.Delay(8300, ct);
                    button.Content = "下一步";
                }
                var load = Load();
                var agent = new Agent(probe, _ => { });
                await agent.Run(target, "等待并继续", ct);
                await Task.Delay(150, ct);
                if (!load.IsCompletedSuccessfully || probe.Calls != 5 || clicks != 1 || agent.Count != 1)
                    throw new Exception($"延迟加载失败 calls={probe.Calls} clicks={clicks}");

                AutomationProperties.SetName(bar, "正在加载");
                var stalled = new Agent(probe, _ => { }) { WaitBudgetMs = 550 };
                try { await stalled.Run(target, "等待", ct); throw new Exception("等待未超时"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("等待应用响应超时")) { }
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var cancel = new Agent(probe, s => { if (s.StartsWith("正在等界面")) stop.CancelAfter(80); });
                try { await cancel.Run(target, "等待", stop.Token); throw new Exception("等待未取消"); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested && !ct.IsCancellationRequested) { }
                if (probe.Calls != 5 || clicks != 1 || stalled.Count != 0 || cancel.Count != 0)
                    throw new Exception("等待期间意外调用模型或点击");
                File.WriteAllText("patience-test.txt", "ok=True loading=True playbackIgnored=True waits=4 nextClicks=1 timeout=True canceled=True");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText("patience-test.txt", ex.ToString()); }
            finally { app.Shutdown(result); }
        };
        return app.Run(window);
    }
}
