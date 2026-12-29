using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class RepeatClose : IPlanner
    {
        public Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
            => throw new Exception("关闭任务不应交给模型重新选择目标");
    }

    sealed class CloseBatch : IPlanner
    {
        public Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
            var ids = view.Items.Where(i => i.Role == "Button" && i.Name == "关闭").Select(i => i.Id).ToArray();
            if (ids.Length != 2) throw new Exception("关闭后不应重新规划");
            return Task.FromResult(new Plan([new("click", ids[0]), new("click", ids[1])], false));
        }
    }

    static async Task TestCloseBatch(CancellationToken ct)
    {
        var panel = new StackPanel { Margin = new Thickness(20) };
        var window = new Window { Width = 320, Height = 200, Title = "测试单次关闭", Content = panel, WindowStyle = WindowStyle.None };
        for (int i = 0; i < 2; i++)
        {
            var button = new Button { Content = "关闭", Height = 60 };
            button.Click += (_, _) => panel.Children.Remove(button);
            panel.Children.Add(button);
        }
        window.Show();
        try
        {
            var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "OpenSkydive.Win", window.Title);
            await FocusTest(target, ct);
            var agent = new Agent(new CloseBatch(), _ => { });
            await agent.Run(target, "关掉第一项", ct);
            await Task.Delay(250, ct);
            if (panel.Children.Count != 1 || agent.Count != 1 || !agent.Closures.Used)
                throw new Exception("模型批量关闭没有在第一次操作后停止");
        }
        finally { window.Close(); }
    }

    internal static int TabTest(Application app, bool edge)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            int result = 1;
            var log = edge ? "edge-tab-test.txt" : "tab-test.txt";
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            Target? t = null;
            string stage = "setup";
            try
            {
                using var timeout = new CancellationTokenSource(45000);
                var ct = timeout.Token;
                var name = edge ? "Edge" : "Chrome";
                await TestCloseBatch(ct);
                var goal = $"关闭{name}的倒数第一个标签页";
                if (TabCloseRequest.Parse(goal)?.Ordinal != -1 ||
                    TabCloseRequest.Parse("把Chrome最后一个标签页关掉")?.Ordinal != -1 ||
                    TabCloseRequest.Parse("close the last tab in Chrome")?.Ordinal != -1 ||
                    TabCloseRequest.Parse("请关闭倒数第2个标签页")?.Ordinal != -2 ||
                    TabCloseRequest.Parse("关闭当前标签页")?.Ordinal != 0 ||
                    TabCloseRequest.Parse("关闭第一个标签页")?.Ordinal != 1)
                    throw new Exception("标签位置解析失败");
                foreach (var text in new[] { "不要关闭最后一个标签页", "怎么关闭最后一个标签页", "关闭所有标签页",
                    "关闭右侧所有标签页", "关闭最后两个标签页", "输入关闭最后一个标签页", "关闭第0个标签页" })
                    if (TabCloseRequest.Parse(text) != null) throw new Exception("误识别为单标签操作");
                var dir = Directory.CreateDirectory(id).FullName;
                List<Uri> pages = [];
                for (int n = 0; n < 5; ++n)
                {
                    var file = Path.Combine(dir, n + ".html");
                    // Identical titles and a page-level tab strip must not
                    // affect the identity of the browser's real tabs.
                    await File.WriteAllTextAsync(file, $"<title>{id}</title><h1>test {n}</h1><input><div role='tablist'><button role='tab'>close tab</button></div>", ct);
                    pages.Add(new Uri(file));
                }
                t = await Browser.Launch(pages[0], ct, Path.Combine(dir, "profile"),
                    edge ? BrowserKind.Edge : BrowserKind.Chrome, id, pages.Skip(1).ToArray());
                await FocusTest(t, ct);
                async Task<Agent.Strip> Snapshot() => await Task.Run(() => Agent.ReadStrip(t, ct), ct);
                var initial = await Snapshot();
                if (initial.Tabs.Length != 5) throw new Exception($"标签数量异常 {initial.Tabs.Length}");
                var original = Pointer();
                var budget = new CloseBudget();
                var agent = new Agent(new RepeatClose(), _ => { }, true) { VisualFirst = true, Closures = budget };
                stage = "last";
                await agent.Run(t, goal, ct);
                await Task.Delay(650, ct);
                var four = await Snapshot();
                if (agent.Count != 1 || agent.ModelCalls != 0 || !initial.RemovedOnly(four, initial.Tabs[4].Id) ||
                    initial.RemovedOnly(four, initial.Tabs[3].Id) || initial.RemovedOnly(initial, initial.Tabs[4].Id))
                    throw new Exception("关闭最后一个标签后保留集合不正确");
                var replay = new Agent(new RepeatClose(), _ => { }, true) { Closures = budget };
                try { await replay.Run(t, goal, ct); throw new Exception("未阻止同一任务再次关闭"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("未重复关闭")) { }
                if (!four.Same(await Snapshot())) throw new Exception("同一任务派发了第二次关闭");
                var second = new Agent(new RepeatClose(), _ => { });
                stage = "second last";
                await second.Run(t, $"关闭{name}倒数第二个标签页", ct);
                var three = await Snapshot();
                if (!four.RemovedOnly(three, four.Tabs[2].Id) || initial.RemovedOnly(three, initial.Tabs[4].Id))
                    throw new Exception("倒数第二个标签身份核对失败");
                try { await new Agent(new RepeatClose(), _ => { }).Run(t, "关闭倒数第六个标签页", ct); throw new Exception("越界未拦截"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("指定位置")) { }
                if (!three.Same(await Snapshot())) throw new Exception("越界改变了标签集合");
                stage = "first";
                await new Agent(new RepeatClose(), _ => { }).Run(t, "关闭第一个标签页", ct);
                var two = await Snapshot();
                if (!three.RemovedOnly(two, three.Tabs[0].Id)) throw new Exception("首个标签身份核对失败");
                stage = "current";
                await new Agent(new RepeatClose(), _ => { }).Run(t, "关闭当前标签页", ct);
                var one = await Snapshot();
                if (one.Tabs.Length != 1) throw new Exception("未保留另一个标签页");
                try { await new Agent(new RepeatClose(), _ => { }).Run(t, goal, ct); throw new Exception("未保护最后的浏览器窗口"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("仅剩一个")) { }
                if (!one.Same(await Snapshot())) throw new Exception("最后一个标签页被关闭");
                File.WriteAllText(log, $"ok=True browser={name} batchStopped=True lastOnly=5->4 replayBlocked=True secondLastOnly=4->3 firstOnly=3->2 currentOnly=2->1 finalWindowKept=True identicalTitles=True webTabsIgnored=True outOfRangeBlocked=True primaryUnchanged={original == Pointer()}");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText(log, $"stage={stage} {ex}"); }
            finally
            {
                if (t != null && Pid(t.Handle) == t.Pid && Title(t.Handle).Contains(id))
                {
                    using var proc = Process.GetProcessById(t.Pid);
                    if (proc.MainWindowHandle == t.Handle) proc.CloseMainWindow();
                }
                app.Shutdown(result);
            }
        };
        return app.Run();
    }
}
