using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint SendMessageW(nint hwnd, uint msg, nint wp, string lp);

    sealed class ActivationProbe(IPlanner? live) : IPlanner
    {
        public bool Selected, Distinct, Verified;
        public async Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            var row = view.Items.Single(i => i.Name == "样本乙" && i.CanActivate);
            var options = view.Items.Where(i => i.Name == "显示网格").ToArray();
            if (options.Length == 2 && options.Any(i => i.Owner == "样本甲") && options.Any(i => i.Owner == "样本乙"))
                Distinct = true;
            if (history.Count == 0) return new Plan([new Step("click", row.Id) { Purpose = "open" }], false);
            Selected |= view.Interaction is { SelectionOnly: true, Action: "click" };
            Verified |= view.Interaction is { DesiredStateReached: true };
            if (live != null) return await live.Next(goal, target, view, history, ct);
            if (view.Interaction?.Action == "click" && !Verified && Selected && !Distinct)
                return new Plan([new Step("doubleClick", row.Id) { Purpose = "open" }], true);
            if (view.Interaction?.Action == "doubleClick" && Distinct)
                return new Plan([new Step("click", options.Single(i => i.Owner == "样本乙").Id) { Purpose = "on" }], true);
            if (Verified) return new Plan([], true);
            throw new Exception($"unexpected feedback {view.Interaction}, owners={string.Join(',', options.Select(i => i.Owner))}");
        }
    }

    internal static int ActivationTest(Application app, bool live)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 130, 16, 10) };
        var w = new Window { Title = "本地列表激活测试", Content = panel, Width = 460, Height = 390,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        int opens = 0, right = 0, wrong = 0;
        void AddOption(string name, bool wanted)
        {
            var toggle = new ToggleButton { Content = "显示网格", Height = 38 };
            toggle.Checked += (_, _) => { if (wanted) right++; else wrong++; };
            toggle.Unchecked += (_, _) => wrong++;
            panel.Children.Add(new GroupBox { Header = name, Content = toggle });
        }
        w.ContentRendered += async (_, _) =>
        {
            if (w.Tag != null) return;
            w.Tag = true;
            var file = live ? "activation-live.txt" : "activation-test.txt";
            int result = 1;
            try
            {
                using var timeout = new CancellationTokenSource(40000);
                var ct = timeout.Token;
                var h = new WindowInteropHelper(w).Handle;
                var target = new Target(h, Environment.ProcessId, "ListDemo", w.Title);
                var list = CreateWindowExW(0, "LISTBOX", "", 0x50800001, 18, 14, 305, 108, h, 470, 0, 0);
                if (list == 0) throw new Exception("无法创建原生列表");
                SendMessageW(list, 0x180, 0, "样本甲");
                SendMessageW(list, 0x180, 0, "样本乙");
                nint Notify(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
                {
                    if (msg == 0x111 && lp == list && (wp >> 16) == 2) // LBN_DBLCLK
                    {
                        if (SendMessageW(list, 0x188, 0, "") != 1) { wrong++; return 0; }
                        if (++opens == 1) { AddOption("样本甲", false); AddOption("样本乙", true); }
                    }
                    return 0;
                }
                HwndSource.FromHwnd(h).AddHook(Notify);
                await FocusTest(target, ct);
                var original = Pointer();
                var probe = new ActivationProbe(live ? Live() : null);
                var agent = new Agent(probe, s => File.AppendAllText("activation-trace.txt", s + "\n"));
                await agent.Run(target, "打开样本乙，开启它的显示网格选项", ct);
                if (!probe.Selected || !probe.Distinct || !probe.Verified || opens != 1 || right != 1 || wrong != 0 || agent.Count != 3)
                    throw new Exception($"selected={probe.Selected} owner={probe.Distinct} verified={probe.Verified} opened={opens} right={right} wrong={wrong} steps={agent.Count}");
                File.WriteAllText(file, $"ok=True selectionOnly=True nativeDoubleClick=1 correctOwner=True verified=True otherHits=0 primaryUnchanged={original == Pointer()}");
                result = 0;
            }
            catch (Exception e) { File.WriteAllText(file, e.ToString()); }
            finally { app.Shutdown(result); }
        };
        return app.Run(w);
    }
}
