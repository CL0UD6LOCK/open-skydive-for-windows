using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class TransientProbe : IPlanner
    {
        FrameWatch.Sample? before;
        internal VisualChangeSummary? Seen { get; private set; }

        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (view.Image == null || view.LocalFrame == null) throw new Exception("Missing verified visual input");
            if (before == null)
            {
                if (view.VisualChanges != null) throw new Exception("Unexpected feedback before the click");
                before = view.LocalFrame;
                var button = view.Items.Single(c => c.Role == "Button" && c.Name == "Preview");
                return Task.FromResult(new Plan([new Step("click", button.Id)], false));
            }
            if (Seen != null || before.Differs(view.LocalFrame, null, true))
                throw new Exception("Expected a single review of the restored window");
            var changes = view.VisualChanges ?? throw new Exception("Transient status missing at review");
            if (changes.After != "click" || changes.Samples < 2 || changes.PeakPermille < 20 ||
                changes.PeakPermille <= changes.CurrentPermille ||
                !changes.Regions.Any(r => r.Area[1] >= 416 && r.LastSample < changes.Samples))
                throw new Exception($"Unexpected feedback: {System.Text.Json.JsonSerializer.Serialize(changes)}");
            Seen = changes;
            return Task.FromResult(new Plan([], true));
        }
    }

    internal static int TransientTest(Application app)
    {
        var button = new Button { Content = "Preview", Width = 140, Height = 42, Focusable = false };
        var status = new Border { Width = 88, Height = 40, Margin = new Thickness(0, 30, 0, 0) };
        var window = new Window
        {
            Title = "Transient status test", Width = 400, Height = 180, Background = Brushes.White,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel { Margin = new Thickness(0, 22, 0, 0), Children = { button, status } }
        };
        int clicks = 0;
        button.Click += async (_, _) =>
        {
            clicks++;
            status.Background = Brushes.DodgerBlue;
            await Task.Delay(340);
            status.Background = null;
        };
        window.ContentRendered += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            int result = 1;
            try
            {
                using var timeout = new CancellationTokenSource(15000);
                var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "PreviewTest", window.Title);
                await FocusTest(target, timeout.Token);
                var probe = new TransientProbe();
                var agent = new Agent(probe, _ => { }, true) { VisualFirst = true };
                await agent.Run(target, "Click Preview and check the status indicator", timeout.Token);
                if (clicks != 1 || status.Background != null || agent.Count != 1 || agent.VisualRounds != 2 ||
                    agent.ModelCalls != 2 || probe.Seen is not { } seen)
                    throw new Exception($"clicks={clicks} actions={agent.Count} images={agent.VisualRounds} calls={agent.ModelCalls}");
                File.WriteAllText("transient-test.txt", $"ok=True clicks=1 images=2 calls=2 restored=True samples={seen.Samples} peak={seen.PeakPermille} current={seen.CurrentPermille}");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText("transient-test.txt", ex.ToString()); }
            finally { app.Shutdown(result); }
        };
        return app.Run(window);
    }
}
