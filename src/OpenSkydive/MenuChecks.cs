using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class FlyoutProbe(IPlanner? live, bool mouse, bool recovery) : IPlanner
    {
        internal ControlRef? Chosen;
        public async Task<Plan> Next(string goal, Target t, Snapshot v, List<string> history, CancellationToken ct)
        {
            if (mouse && !v.InMenu && Chosen == null)
            {
                if (recovery && history.Count == 0) return new Plan([new Step("key", Key: "pagedown")], false);
                if (live != null) return await live.Next(goal, t, v, history, ct);
                var area = v.Items.Single(i => i.Name.Contains("列表第"));
                if (history.Count == 0)
                {
                    var trials = new InputTrials();
                    var wheel = new Step("scroll", area.Id) { Direction = "down", Notches = 1 };
                    trials.Sent(t, v, "same", wheel);
                    if (trials.Blocked(wheel, v)) throw new Exception("未给滚轮第二次机会");
                    trials.Sent(t, v, "same", wheel);
                    if (!trials.Blocked(wheel, v)) throw new Exception("未阻止重复滚动");
                    trials.Observe(t, v, "changed", []);
                    if (trials.Blocked(wheel, v)) throw new Exception("界面变化后未开放新尝试");
                    return new Plan([new Step("key", Key: "pagedown")], false);
                }
                if (!history.Any(s => s.Contains("控件和焦点未变"))) throw new Exception("缺少无响应反馈");
                return new Plan([area.Name.Contains("样本乙") ? new Step("rightClick", area.Id) :
                    new Step("scroll", area.Id) { Direction = "down", Notches = 2 }], false);
            }
            if (!mouse && history.Count == 0)
                return new Plan([new Step("click", v.Items.Single(i => i.Name == "样本乙 · 更多").Id)], false);
            if (Chosen != null && !v.InMenu && v.Items.Any(i => i.Name == "正在运行样本乙"))
                return new Plan([], true);
            if (!v.InMenu || v.Image != null || v.Items.Any(i => i.Role != "MenuItem"))
                throw new Exception("菜单没有独立识别 " + string.Join(",", v.Items.Select(i => i.Role + "/" + i.Name)));
            var chosen = v.Items.Single(i => i.Name.Contains("Run “乙”"));
            if (chosen.Menu!.Handle == t.Handle || Hit(t.Handle, chosen.Rect.Center))
                throw new Exception("未创建独立菜单窗口");
            Chosen = chosen;
            if (live != null) return await live.Next(goal, t, v, history, ct);
            return new Plan([new Step("click", chosen.Id)], false);
        }
    }

    internal static int MenuTest(Application app, bool live, bool mouse = false, bool recovery = false)
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        var w = new Window { Title = "本地弹出菜单测试", Content = panel, Width = 420, Height = 220,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        int opens = 0, right = 0, wrong = 0;
        var more = new Button { Content = mouse ? "项目列表" : "样本乙 · 更多", Height = 45 };
        var behind = new Button { Content = "运行所有项目", Height = 80 };
        panel.Children.Add(more);
        if (!mouse) panel.Children.Add(behind);
        behind.Click += (_, _) => wrong++;
        var menu = new ContextMenu { PlacementTarget = more, Placement = PlacementMode.Bottom, MinWidth = 230 };
        var first = new MenuItem { Header = "Add to Library" };
        first.Click += (_, _) => wrong++;
        menu.Items.Add(first);
        var run = new MenuItem { Header = "Run “乙”" };
        run.Click += (_, _) => { right++; more.Content = "正在运行样本乙"; };
        menu.Items.Add(run);
        foreach (var name in new[] { "Run Next", "Add to Queue", "Properties" })
        {
            var other = new MenuItem { Header = name };
            other.Click += (_, _) => wrong++;
            menu.Items.Add(other);
        }
        void OpenMenu()
        {
            opens++;
            menu.IsOpen = true;
            menu.Dispatcher.BeginInvoke(() => first.Focus());
        }
        more.Click += (_, _) => { if (!mouse) OpenMenu(); else wrong++; };
        int wheels = 0, downs = 0, ups = 0, delta = 0;
        nint list = 0;
        nint Listen(nint h, uint msg, nint wp, nint lp, nuint id, nuint data)
        {
            if (msg == 0x20A)
            {
                var pt = new Pt(unchecked((short)lp), unchecked((short)(lp >> 16)));
                if (!Bounds(h).Contains(pt)) wrong++;
                wheels++;
                delta = unchecked((short)(wp >> 16));
                if (delta < 0) SetWindowTextW(h, "列表第 2/2 页 · 样本乙");
                return 0;
            }
            if (msg == 0x204) { downs++; return 0; }
            if (msg == 0x205)
            {
                ups++;
                if (Title(h).Contains("样本乙")) w.Dispatcher.BeginInvoke(OpenMenu);
                else wrong++;
                return 0;
            }
            return DefSubclassProc(h, msg, wp, lp);
        }
        CanvasProc proc = Listen;
        w.ContentRendered += async (_, _) =>
        {
            if (w.Tag != null) return;
            w.Tag = true;
            var file = recovery ? "recovery-live.txt" : (mouse ? "mouse-" : "menu-") + (live ? "live.txt" : "test.txt");
            int result = 1;
            try
            {
                using var timeout = new CancellationTokenSource(35000);
                var ct = timeout.Token;
                var target = new Target(new WindowInteropHelper(w).Handle, Environment.ProcessId, "Demo", w.Title);
                if (mouse)
                {
                    list = CreateWindowExW(0, "BUTTON", "列表第 1/2 页 · 样本甲（可滚动）", 0x50000000, 15, 94, 300, 60, target.Handle, 472, 0, 0);
                    if (!SetWindowSubclass(list, proc, 1, 0)) throw new Exception("无法初始化测试区域");
                }
                await FocusTest(target, ct);
                var original = Pointer();
                var probe = new FlyoutProbe(live ? Live() : null, mouse, recovery);
                var agent = new Agent(probe, s => File.AppendAllText("menu-trace.txt", s + "\n"), true);
                await agent.Run(target, mouse ? "在项目列表中找到样本乙，通过它的上下文菜单立即运行它" :
                    "打开样本乙的更多菜单，然后立即运行样本乙", ct);
                if (mouse && (wheels != 1 || downs != 1 || ups != 1 || delta >= 0 || !live && delta != -240))
                    throw new Exception($"滚轮或右键消息错误 wheels={wheels} delta={delta} down={downs} up={ups}");
                if (probe.Chosen == null || !mouse && agent.Count != 2 || opens != 1 || right != 1 || wrong != 0 || menu.IsOpen)
                    throw new Exception($"菜单结果错误 opens={opens} right={right} wrong={wrong} steps={agent.Count}");
                try { await Task.Run(() => Desktop.Locate(target, probe.Chosen, ct), ct); throw new Exception("菜单关闭后仍可定位"); }
                catch (TargetUnavailableException) { }
                File.WriteAllText(file, $"ok=True detached=True activeParent=True command=1 otherHits=0 closedBlocked=True primaryUnchanged={original == Pointer()} wheels={wheels} delta={delta} right={ups}");
                result = 0;
            }
            catch (Exception e) { File.WriteAllText(file, e.ToString()); }
            finally
            {
                if (list != 0) RemoveWindowSubclass(list, proc, 1);
                menu.IsOpen = false;
                app.Shutdown(result);
            }
        };
        return app.Run(w);
    }
}
