using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class QueryProbe(params Step[] steps) : IPlanner
    {
        int index;
        public Action? OnFirstSnapshot { get; init; }
        public Task<Plan> Next(string goal, Target t, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            var field = snapshot.Items.Single(i => i.Editable);
            if (index == 0) OnFirstSnapshot?.Invoke();
            if (index == steps.Length) return Task.FromResult(new Plan([], true));
            var next = steps[index++] with { Id = field.Id };
            return Task.FromResult(new Plan([next], next.Op == "type"));
        }
    }

    internal static int QueryTest(Application app)
    {
        var box = new TextBox { Height = 46, Text = "上次关键词" };
        AutomationProperties.SetName(box, "搜索");
        var window = new Window { Title = "搜索框输入测试", Content = box, Width = 380, Height = 135,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        List<string> submissions = [];
        bool ignoreSelectAll = false;
        box.PreviewKeyDown += (_, e) =>
        {
            if (ignoreSelectAll && e.Key == Key.A && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) e.Handled = true;
            if (e.Key == Key.Enter) { submissions.Add(box.Text); e.Handled = true; }
        };
        window.ContentRendered += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            int result = 1;
            try
            {
                using var timeout = new CancellationTokenSource(45000);
                var ct = timeout.Token;
                var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "QueryTest", window.Title);
                await FocusTest(target, ct);
                box.Focus();
                box.Select(1, 2);
                await Task.Delay(100, ct);
                var fallback = await Task.Run(() => Desktop.FocusedEditor(target, ct), ct);
                if (fallback?.SearchField != true) throw new Exception("快速焦点识别漏掉搜索框");
                Task Run(params Step[] steps) => new Agent(new QueryProbe(steps), _ => { })
                    .Run(target, "先搜索星空，再搜索星空地图", ct);
                var first = new Step("search", Text: "星空");
                await Run(first, new Step("search", Text: "星空地图"));
                await Run(new Step("search", Text: "星空地图"));
                if (!submissions.SequenceEqual(["星空", "星空地图", "星空地图"]))
                    throw new Exception("残留查询、重复拼接或多次提交");
                await Run(new Step("type", Text: "新查询"));
                if (box.Text != "新查询") throw new Exception("搜索框 type 未替换旧查询");
                ignoreSelectAll = true;
                box.Select(box.Text.Length, 0);
                try { await Run(first); throw new Exception("未阻止错误搜索"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("未被完整选中")) { }
                if (submissions.Count != 3 || box.Text != "新查询") throw new Exception("选区不完整时误输入或提交");
                bool corrupt = true;
                box.TextChanged += (_, _) =>
                {
                    if (corrupt && box.Text == "星空") { corrupt = false; box.Text = "旧词星空"; }
                };
                ignoreSelectAll = false;
                try { await Run(first); throw new Exception("错误回读未阻止回车"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("回读有差异")) { }
                if (submissions.Count != 3 || corrupt) throw new Exception("搜索词不匹配仍提交");
                AutomationProperties.SetName(box, "普通编辑框");
                box.Text = "草稿";
                box.Select(box.Text.Length, 0);
                await Run(new Step("type", Text: "保留"));
                if (box.Text != "草稿保留") throw new Exception("误清空普通编辑框");
                var step = new Step("type", Text: "地图");
                var reflow = new QueryProbe(step, step)
                {
                    OnFirstSnapshot = () => window.Dispatcher.Invoke(() => window.Width += 100)
                };
                var agent = new Agent(reflow, _ => { });
                await agent.Run(target, "在原输入框输入地图", ct);
                if (agent.ModelCalls != 2 || agent.Count != 1 || box.Text != "草稿保留地图")
                    throw new Exception($"Relocation failed: plans={agent.ModelCalls} writes={agent.Count}");
                File.WriteAllText("query-test.txt", "ok=True partialSelection=True changedQuery=True sameQuery=True focusedSearch=True type=True wrongQueryBlocked=True draftKept=True reflow=True");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText("query-test.txt", ex.ToString()); }
            finally { app.Shutdown(result); }
        };
        return app.Run(window);
    }
}
