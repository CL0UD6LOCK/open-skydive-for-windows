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

    sealed class FixedSelection(ItemSelection choice) : IPlanner, IItemSelector
    {
        public Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
            => throw new Exception("不应重新规划关闭动作");
        public Task<ItemSelection> SelectItem(string goal, string collection, string[] names, int current, CancellationToken ct)
            => Task.FromResult(choice);
    }

    static void CheckItemRanks()
    {
        string[] names = ["首页", "周报 B", "日程", "周报 A", "尾页"];
        int[] reverse = [4, 2];
        if (new ItemSelection("name", reverse, 1).Resolve("关闭第一个周报", names, 3) != 1 ||
            new ItemSelection("name", reverse).Resolve("关闭第二个周报", names, 3) != 3 ||
            new ItemSelection("name", reverse, -1, Position: "最后一个").Resolve("关闭倒数第1个周报", names, 3) != 3 ||
            ItemSelection.UniqueName(names, "周报", -2) != 1 ||
            ItemSelection.UniqueName(names, "周报", 2) != 3 ||
            ItemRank.Read("倒数第十二个") != -12 ||
            ItemRank.Read("Chrome第 2 个") != 2 || ItemRank.Read("FirstAid") != null ||
            TabCloseRequest.FromDecision("帮忙把第 2 个周报那页关了吧", new("tabClose", "current", Title: "周报")).Rank != 2 ||
            TabCloseRequest.FromDecision("关闭Chrome里报表右边第一个标签页", new("tabClose", "chrome", Title: "报表")).Rank != 0)
            throw new Exception("筛选或排序错误");
        foreach (var (goal, rank) in new[] { ("关闭第三个周报", 3), ("关闭第二个周报", 1), ("关闭周报", 1) })
        {
            try { new ItemSelection("name", reverse, rank).Resolve(goal, names, 3); throw new Exception("未拦截无效序号"); }
            catch (InvalidOperationException) { }
        }
    }

    internal static int TabNames(Application app, bool live, bool ranked = false, bool narrow = false, bool covered = false)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var log = ranked ? (live ? "rank-live.txt" : "rank-test.txt") : live ? "tab-live.txt" : "tab-name-test.txt";
            if (narrow) log = live ? "narrow-live.txt" : "narrow-test.txt";
            if (covered) log = "covered-tab-test.txt";
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            var stage = "selection";
            int result = 1;
            Target? t = null;
            try
            {
                using var timeout = new CancellationTokenSource(90000);
                var ct = timeout.Token;
                CheckItemRanks();
                string[] names = ranked
                    ? ["新标签页", "Google Gemini", "马特达蒙出演的电影 - 搜索", "新标签页", "gpt pro", "Google Gemini", "新标签页", "DeepSeek"]
                    : ["新标签页", "Google Gemini", "马特达蒙出演的电影 - 搜索", "新标签页", "周末去哪里徒步"];
                if (!ranked && (ItemSelection.UniqueName(names, "gemini") != 1 ||
                    Agent.TabName("测试页 - 内存用量 - 19.4 MB") != "测试页" ||
                    Agent.TabName("测试页 - 附件 - 19 MB") != "测试页 - 附件 - 19 MB" ||
                    new ItemSelection("name", [1], -1, Position: "最后").Resolve("关掉最后一个新标签页", names, 2) != 3 ||
                    new ItemSelection("current", Offset: -1, Position: "左边").Resolve("关掉左边那页", names, 2) != 1))
                    throw new Exception("目标定位错误");
                foreach (var invalid in new ItemSelection[] { new("name", [1]), new("name", [0]), new("name", [99]),
                    new("name", [2, 4]), new("name", [1], 1, Position: "首个"), new("current", Offset: 1), new("many"), new("none") })
                {
                    try { invalid.Resolve("关闭新标签页", names, 2); throw new Exception("错误选择没有被拦截"); }
                    catch (InvalidOperationException) { }
                }
                var goal = ranked ? "关闭chrome的第一个Gemini标签页" : "关闭谷歌浏览器里的gemini标签页";
                if (narrow) goal = "关闭chrome的第二个Gemini标签页";
                var model = live ? Live() : null;
                stage = "routing";
                var route = model == null ? new Decision("tabClose", "chrome", Title: "gemini") : await model.Decide(goal, ct);
                if (route.Mode != "tabClose" || route.App != "chrome") throw new Exception($"unexpected {route.Mode} {route.App}");
                var request = TabCloseRequest.FromDecision(goal, route);
                const string topicGoal = "帮我关了谷歌浏览器里刚才查影星参演作品的那一页";
                const string relativeGoal = "把浏览器里徒步攻略左边那页关了";
                async Task<TabCloseRequest> Route(string text)
                {
                    if (model == null) return new("chrome", null);
                    var decision = await model.Decide(text, ct);
                    if (decision.Mode != "tabClose") throw new Exception($"unexpected route {decision.Mode} for {text}");
                    return TabCloseRequest.FromDecision(text, decision);
                }
                var topicRequest = ranked ? null : await Route(topicGoal);
                var adjacentRequest = ranked ? null : await Route(relativeGoal);
                var dir = Directory.CreateDirectory(id).FullName;
                List<Uri> pages = [];
                foreach (var (i, title) in names.Index())
                {
                    var path = Path.Combine(dir, $"{i}.html");
                    await File.WriteAllTextAsync(path, $"<meta charset='utf-8'><title>{id} {title}</title><input>", ct);
                    pages.Add(new Uri(path));
                }
                stage = "launch";
                t = await Browser.Launch(pages[0], ct, Path.Combine(dir, "profile"), BrowserKind.Chrome, id, pages.Skip(1).ToArray(), narrow);
                await FocusTest(t, ct);
                if (request.Resolve((t.Handle, t.Pid)).Handle != t.Handle) throw new Exception("错误的窗口");
                async Task<Agent.Strip> Snapshot() => await Task.Run(() => Agent.ReadStrip(t, ct), ct);
                var initial = await Snapshot();
                if (initial.Tabs.Length != names.Length || !initial.Names.Zip(names).All(p => p.First.Contains(p.Second)))
                    throw new Exception("测试页顺序不匹配");
                stage = "ambiguous";
                var duplicate = new Agent(new RepeatClose(), _ => { });
                try
                {
                    await duplicate.Run(t, "关闭新标签页", ct, tabClose: new("chrome", null, "新标签页"));
                    throw new Exception("未拦截同名歧义");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("都匹配")) { }
                if (!initial.Same(await Snapshot()) || duplicate.Closures.Used) throw new Exception("同名标签被关闭");
                if (ranked)
                {
                    stage = "rank";
                    int targetIndex = narrow ? 5 : 1;
                    var originalSize = Bounds(t.Handle);
                    if (narrow)
                    {
                        if (initial.Current != 7) initial = await Agent.SelectTab(t, initial, 7, ct);
                        var tab = initial.Tabs[targetIndex].Element;
                        var info = await Task.Run(() => (width: tab.Current.BoundingRectangle.Width,
                            selectable: tab.TryGetCurrentPattern(System.Windows.Automation.SelectionItemPattern.Pattern, out _),
                            buttons: tab.FindAll(System.Windows.Automation.TreeScope.Descendants,
                                new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,
                                    System.Windows.Automation.ControlType.Button)).Count), ct);
                        stage = $"narrow current={initial.Current} {info}";
                        if (initial.Current != 7 || info.buttons != 0 || !info.selectable) throw new Exception("需要未选中且关闭按钮隐藏的目标标签");
                    }
                    Window? blocker = null;
                    void Cover(Pt point)
                    {
                        if (!covered || blocker != null) return;
                        blocker = new Window { Width = 52, Height = 52, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                            Topmost = true, ShowActivated = false, ShowInTaskbar = false, Title = "遮挡测试" };
                        blocker.Show();
                        SetWindowPos(new WindowInteropHelper(blocker).Handle, -1, point.X - 38, point.Y - 38, 76, 76, 0x10);
                    }
                    var chosen = new Agent((IPlanner?)model ?? new RepeatClose(), _ => { }) { Avoid = Cover };
                    try { await chosen.Run(t, goal, ct, tabClose: request); }
                    finally { blocker?.Close(); }
                    if (covered && (blocker == null || !IsZoomed(t.Handle))) throw new Exception("遮挡时未最大化");
                    if (!covered && Bounds(t.Handle) != originalSize) throw new Exception("无遮挡时不应调整大小");
                    var seven = await Snapshot();
                    if (!initial.RemovedOnly(seven, initial.Tabs[targetIndex].Id) || chosen.Count != 1)
                        throw new Exception("未正确保留其他标签");
                    if (narrow && (seven.Current < 0 || seven.Tabs[seven.Current].Id != initial.Tabs[initial.Current].Id))
                        throw new Exception("未恢复原先查看的标签");
                    stage = "out of range";
                    var invalidGoal = "关闭Chrome的第二个Gemini标签页";
                    var invalidRequest = TabCloseRequest.FromDecision(invalidGoal, new Decision("tabClose", "chrome", Title: "Gemini"));
                    try
                    {
                        await new Agent(new RepeatClose(), _ => { }).Run(t, invalidGoal, ct, tabClose: invalidRequest);
                        throw new Exception("越界后仍关闭了剩余标签页");
                    }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("超出")) { }
                    if (!seven.Same(await Snapshot())) throw new Exception("越界后其他页面发生变化");
                    File.WriteAllText(log, $"ok=True live={live} rank={request.Rank} extraCalls={chosen.ModelCalls} original=8 remaining=7 removedOnly={targetIndex+1} hiddenButton={narrow} focusRestored={narrow} covered={covered} maximized={IsZoomed(t.Handle)} outOfRangeBlocked=True missingPosition=True reversedIds=True");
                    result = 0;
                    return;
                }
                stage = "title";
                var exact = new Agent((IPlanner?)model ?? new RepeatClose(), _ => { });
                await exact.Run(t, goal, ct, tabClose: request);
                var four = await Snapshot();
                if (!initial.RemovedOnly(four, initial.Tabs[1].Id) || exact.Count != 1) throw new Exception("名称没有命中第二项");
                stage = "semantic";
                var topic = new Agent((IPlanner?)model ?? new FixedSelection(new("name", [2])), _ => { });
                await topic.Run(t, topicGoal, ct, tabClose: topicRequest);
                var three = await Snapshot();
                if (!four.RemovedOnly(three, four.Tabs[1].Id) || topic.Count != 1) throw new Exception("主题定位失败");
                stage = "relative";
                var adjacent = new Agent((IPlanner?)model ?? new FixedSelection(new("name", [3], Offset: -1, Position: "左边")), _ => { });
                await adjacent.Run(t, relativeGoal, ct, tabClose: adjacentRequest);
                if (!three.RemovedOnly(await Snapshot(), three.Tabs[1].Id) || adjacent.Count != 1) throw new Exception("相对位置错误");
                File.WriteAllText(log, $"ok=True live={live} browser={route.App} title={route.Title} exactExtraCalls={exact.ModelCalls} removedOnlyOriginalSecond=True duplicateBlocked=True topic=True relative=True");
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

    internal static int ChoiceTest(Application app)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            var stage = "setup";
            var log = "choice-live.txt";
            int result = 1;
            Target? t = null;
            var main = new MainWindow();
            try
            {
                using var timeout = new CancellationTokenSource(90000);
                var ct = timeout.Token;
                var model = Live();
                const string original = "关闭chrome里Gemini的标签页";
                var route = await model.Decide(original, ct);
                if (route.Mode != "tabClose" || route.MatchCount != null)
                    throw new Exception("单次请求被扩大或误路由");
                const string direct = "把Chrome里两个周报标签页都关掉";
                var groupDecision = await model.Decide(direct, ct);
                var named = TabCloseRequest.FromDecision(direct, groupDecision);
                if (named.MatchCount != 2 || named.Title != "周报") throw new Exception($"未识别限定范围的多项请求 {groupDecision}");
                main.Show();
                var dir = Directory.CreateDirectory(id).FullName;
                List<Uri> pages = [];
                string[] names = ["周报 1", "Google Gemini", "首页", "Google Gemini", "周报 2", "测试文档"];
                foreach (var (i, name) in names.Index())
                {
                    var file = Path.Combine(dir, $"{i}.html");
                    await File.WriteAllTextAsync(file, $"<meta charset='utf-8'><title>{id} {name}</title><input>", ct);
                    pages.Add(new Uri(file));
                }
                stage = "launch";
                t = await Browser.Launch(pages[0], ct, Path.Combine(dir, "profile"), BrowserKind.Chrome, id, pages.Skip(1).ToArray());
                await FocusTest(t, ct);
                main.SelectTarget(t);
                async Task<Agent.Strip> Snapshot() => await Task.Run(() => Agent.ReadStrip(t, ct), ct);
                var six = await Snapshot();
                if (!six.Names.SequenceEqual(names.Select(n => id + " " + n))) throw new Exception("意外窗口");
                stage = "first turn";
                await main.Start(original, model, interactive: true);
                if (main.PendingChoice is not { } pending || !pending.Candidates.SequenceEqual([1,3]) ||
                    main.Completed != 0 || !six.Same(await Snapshot())) throw new Exception(main.LastNotice);
                stage = "validation";
                if (pending.Bind("右边那个", new("one", 4)).Ids.Single() != six.Order[3]) throw new Exception("单选错误");
                foreach (var (answer, choice) in new (string, ChoiceReply)[] {
                    ("三个都关", new("all", Count: 3)), ("3个都关", new("all")), ("两个都删了", new("one", 2)),
                    ("都不要关", new("all")), ("标签页", new("all")), ("第三页", new("one", 3)) })
                {
                    try { pending.Bind(answer, choice); throw new Exception("未拦截 " + answer); }
                    catch (InvalidOperationException) { }
                }
                stage = "continuation";
                await main.Start("两个都删了", new RepeatClose(), interactive: true);
                if (main.PendingChoice != null || main.Completed != 2) throw new Exception(main.LastNotice);
                var four = await Snapshot();
                if (!four.Order.SequenceEqual(new[] { six.Order[0], six.Order[2], six.Order[4], six.Order[5] }))
                    throw new Exception("错误的标签被关闭");
                stage = "stale";
                var stale = pending.Bind("都关了", new("all"));
                try
                {
                    await new Agent(new RepeatClose(), _ => { }).Run(t, "都关了", ct, tabClose: new("chrome", null, Selection: stale));
                    throw new Exception("重复提交未拦截");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("已变化")) { }
                if (!four.Same(await Snapshot())) throw new Exception("旧候选被重用");
                stage = "direct";
                await new Agent(new RepeatClose(), _ => { }).Run(t, direct, ct, tabClose: named);
                if (!(await Snapshot()).Order.SequenceEqual(new[] { six.Order[2], six.Order[5] })) throw new Exception("直接多选错误");
                File.WriteAllText(log, "ok=True firstTurn=6->6 followup=6->4 onlyOriginal2and4=True staleBlocked=True directNamed=4->2");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText(log, $"stage={stage} {ex}"); }
            finally
            {
                main.Close();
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
