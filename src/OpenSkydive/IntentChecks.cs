using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Inject an unavailable image exactly once, after the first action. All
    // subsequent decisions are made by the real model on synthetic controls.
    sealed class IntentProbe(DeepSeek model) : IPlanner
    {
        public bool Requested, Recovered;
        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (view.Image != null) throw new Exception("Unexpected screenshot");
            if (!Requested && view.Items.Any(i => i.Editable))
            {
                Requested = true;
                return Task.FromResult(new Plan([], false, NeedVision: true));
            }
            if (view.ControlsOnly) Recovered = true;
            return model.Next(goal, target, view, history, ct);
        }
    }
    sealed class MenuProbe(DeepSeek model) : IPlanner
    {
        bool selected;
        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (history.Count == 0)
                return Task.FromResult(new Plan([new Step("key", view.Items.Single(i => i.Focused).Id, Key:"menu")], false));
            if (selected) return Task.FromResult(new Plan([], true));
            selected = true;
            return model.Next(goal, target, view, history, ct);
        }
    }

    internal static int IntentTest(Application app)
    {
        var panel = new StackPanel { Margin = new Thickness(24) };
        var window = new Window { Content = panel, Width = 440, Height = 305,
            Title = "OpenSkydive · 模拟媒体库", WindowStartupLocation = WindowStartupLocation.CenterScreen };
        int wrong = 0, opens = 0, queries = 0, starts = 0, favorites = 0, checks = 0;
        Button Add(string label, Action click)
        {
            var button = new Button { Content = label, Height = 48 };
            button.Click += (_, _) => click();
            panel.Children.Add(button);
            return button;
        }
        void Results()
        {
            panel.Children.Clear();
            Add("试听 · 风筝桥 · 云港合唱团", () => wrong++);
            Add("试听 · 风筝桥 · 澄海乐队", () =>
            {
                starts++;
                panel.Children.Clear();
                Add("暂停 · 风筝桥 · 澄海乐队", () => wrong++);
                Add("关注艺人", () => wrong++);
                var favorite = new ToggleButton { Content = "加入喜爱曲目", Height = 48 };
                favorite.Checked += (_, _) => favorites++;
                favorite.Unchecked += (_, _) => wrong++;
                panel.Children.Add(favorite);
            });
        }
        var find = Add("导航项目", () =>
        {
            opens++;
            panel.Children.Clear();
            var field = new TextBox { Height = 48, Text = "旧搜索词" };
            field.CaretIndex = 1;
            AutomationProperties.SetName(field, "检索媒体库");
            field.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                queries++;
                if (!field.Text.Contains("风筝桥") || field.Text.IndexOfAny("旧搜索词".ToCharArray()) >= 0) { wrong++; return; }
                Results();
            };
            panel.Children.Add(field);
            field.Focus();
        });
        AutomationProperties.SetAutomationId(find, "FindContent_Button");
        Add("排行榜", () => wrong++);
        window.ContentRendered += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            int result = 1;
            var output = "intent-test.txt";
            try
            {
                using var timeout = new CancellationTokenSource(55000);
                var ct = timeout.Token;
                var model = Live();
                const string goal = "打开模拟媒体库，播放澄海乐队的《风筝桥》，然后把这首歌收藏起来";
                var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "MediaDemo", window.Title);
                var option = new AppOption("模拟媒体库", "运行中", _ => Task.FromResult(target));
                var route = await model.Decide(goal, ct, [option]);
                if (route.Mode != "operate") throw new Exception("Wrong route " + route.Mode);
                await FocusTest(target, ct);
                var probe = new IntentProbe(model);
                var agent = new Agent(probe, s => File.AppendAllText("intent-trace.txt",s+"\n"), true)
                {
                    Controls = new ControlReader
                    {
                        PrivacyBudget = TimeSpan.FromMilliseconds(50),
                        CheckPrivacy = (_, token) => { Interlocked.Increment(ref checks); token.WaitHandle.WaitOne(500); }
                    }
                };
                await agent.Run(target, goal, ct, opened: option);
                await Task.Delay(160, ct);
                var final = await Task.Run(() => Desktop.Inspect(target,ct),ct);
                if (!probe.Recovered || checks != 1 || agent.VisualRounds != 0 || opens != 1 || queries != 1 ||
                    starts != 1 || favorites != 1 || wrong != 0 || !final.Items.Any(i => i.State == "On"))
                    throw new Exception($"Unexpected outcome opens={opens} queries={queries} starts={starts} stars={favorites} wrong={wrong} privacy={checks}");
                panel.Children.Clear();
                int pinned = 0, menus = 0;
                var row = Add("项目周报", () => wrong++);
                row.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key != Key.Apps) return;
                    menus++;
                    e.Handled = true;
                    Add("Pin to top", () => pinned++);
                    Add("Share", () => wrong++);
                };
                window.UpdateLayout();
                row.Focus();
                await Task.Delay(150, ct);
                var menu = new Agent(new MenuProbe(Live()), s => File.AppendAllText("intent-trace.txt",s+"\n"));
                await menu.Run(target, "把项目周报固定在列表最上面", ct);
                if (menus != 1 || pinned != 1 || wrong != 0) throw new Exception($"Context menu failed menus={menus} pinned={pinned} wrong={wrong}");
                File.WriteAllText(output, $"ok=True semantic=True timeoutRecovered=True screenshots=0 query=1 correctItem=1 favorite=1 wrong=0 steps={agent.Count} menu=True pin=True");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText(output, ex.GetType().Name + " " + ex.Message); }
            finally { app.Shutdown(result); }
        };
        return app.Run(window);
    }
}
