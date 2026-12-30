using System.IO;
using System.Windows;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Even in the live routing test, an unexpected fall-through to the
    // ordinary desktop planner must never be allowed to propose a gesture.
    sealed class ShellCheckPlanner : IPlanner
    {
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot,
            List<string> history, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected free-form planning on the real desktop.");
    }

    internal static int ShellTest(Application app, bool live)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            const string goal = "右键桌面，显示桌面图标";
            string report = live ? "shell-live.txt" : "shell-test.txt";
            File.WriteAllText(report, $"live={live}\n");
            void Log(string text) => File.AppendAllText(report, text + "\n");
            var panel = new Window { Title = "OpenSkydive · Shell check", Width = 280, Height = 70,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            var model = new ShellCheckPlanner();
            Target? desktop = null;
            Target? origin = null;
            bool? initial = null;
            int code = 1;

            async Task Verify(Target target, string task, bool expected, string phase, CancellationToken ct)
            {
                target.Guard(ct);
                var agent = new Agent(model, Log, true);
                await agent.Run(target, task, ct);
                // Check the shell itself rather than trusting the model or
                // the label on the menu that was just dismissed.
                await Task.Delay(250, ct);
                target.Guard(ct);
                bool visible = ShellDesktop.IconsVisible(target);
                Log($"{phase} steps={agent.Count} visible={visible} outcome={agent.Outcome}");
                if (visible != expected) throw new Exception($"Unexpected icon visibility after {phase}.");
            }

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var ct = timeout.Token;
                panel.Show();
                panel.Activate();
                var handle = new WindowInteropHelper(panel).Handle;
                origin = new Target(handle, Environment.ProcessId, "OpenSkydive.Win", panel.Title);
                await FocusTest(origin, ct);
                var decision = live ? await Live().Decide(goal, ct) :
                    new Decision("operate", "desktop") { Menu = new MenuGoal(["查看", "显示桌面图标"], "on") };
                Log($"route={decision.Mode}@{decision.App}");
                if (decision is not { Mode: "operate", App: "desktop", Menu: { } menu })
                    throw new Exception("The model did not route to a desktop menu.");
                var (path, state) = menu;
                if (state != "on" || path is not [var parent, var leaf] ||
                    !(parent == "查看" && leaf == "显示桌面图标" ||
                      string.Equals(parent, "View", StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(leaf, "Show desktop icons", StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("Menu action outside the allowed visibility test.");
                Log($"path={parent} > {leaf} requested={state}");
                desktop = ShellDesktop.Bind(decision, new(0,0,[]), null) ?? throw new Exception("Missing binding");
                var follow = new Decision("operate","last") { Menu = new MenuGoal([], "show") };
                if (ShellDesktop.Bind(follow, new(0,0,[]), desktop)?.Shell?.Goal != follow.Menu ||
                    ShellDesktop.Bind(follow with { CloseWindow=true },new(0,0,[]),desktop) != null)
                    throw new Exception("Incorrect desktop follow-up binding.");
                origin.Guard(ct);
                var input = Native.InputStamp();
                await desktop.Activate(ct);
                panel.Hide();
                await desktop.CompleteHandoff(handle, input, ct);
                initial = ShellDesktop.IconsVisible(desktop);
                Log($"initial={initial}");
                await Verify(desktop, goal, true, "show", ct);
                await Verify(desktop, goal, true, "showAgain", ct);
                code = 0;
            }
            catch (Exception ex) { Log(ex.ToString()); }
            finally
            {
                try
                {
                    if (desktop != null && initial is bool visible)
                    {
                        if (ShellDesktop.IconsVisible(desktop) != visible)
                        {
                            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                            var ct = cleanup.Token;
                            var restore = ShellDesktop.Resolve(new MenuGoal(["查看", "显示桌面图标"], visible ? "on" : "off"));
                            if (restore.Handle != desktop.Handle || restore.Pid != desktop.Pid ||
                                !desktop.Active && origin?.Active != true)
                                throw new Exception("Desktop identity or focus changed. Skipped restoration.");
                            await restore.Activate(ct);
                            await Verify(restore, visible ? goal : "右键桌面，隐藏桌面图标", visible, "restore", ct);
                        }
                        Log($"restored=True visible={visible}");
                    }
                }
                catch (Exception ex) { code = 1; Log(ex.ToString()); }
                Log($"ok={code == 0}");
                panel.Close();
                app.Shutdown(code);
            }
        };
        return app.Run();
    }
}
