using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // An unrelated session already offers an identically labelled stop
    // button. Replace our provider after an asynchronous start transition.
    internal static async Task CheckPairedControls(CancellationToken ct)
    {
        const string begin = "Start sampling (S)", end = "Stop sampling (Q)";
        var panel = new StackPanel { Margin = new Thickness(20) };
        var window = new Window { Title = "Synthetic sampler", Content = panel, Width = 360, Height = 215,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var pointer = new PointerWindow();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(270) };
        int starts = 0, stops = 0, others = 0, dispatched = 0;
        static Button Make(string label, string id)
        {
            var button = new Button { Content = label, Height = 60 };
            AutomationProperties.SetAutomationId(button, id);
            return button;
        }
        var unrelated = Make(end, "other");
        unrelated.Click += (_, _) => others++;
        var source = Make(begin, "sample");
        source.Click += (_, _) => { starts++; timer.Start(); };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var replacement = Make(end, "sample");
            replacement.Click += (_, _) => { stops++; replacement.Content = begin; };
            panel.Children.Remove(source);
            panel.Children.Add(replacement);
        };
        panel.Children.Add(unrelated);
        panel.Children.Add(source);
        static async Task Reject(Func<Task> action)
        {
            try { await action(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Unexpected repeated transition.");
        }
        try
        {
            window.Show();
            var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "Synthetic", window.Title);
            await FocusTest(target, ct);
            var view = await Task.Run(() => Desktop.Inspect(target, ct), ct);
            var existing = view.Items.Single(i => i.ProviderId == "other");
            try { PairedControl.Bind(target, existing); throw new Exception("Claimed an unrelated session."); }
            catch (InvalidOperationException) { }
            var sourceRef = view.Items.Single(i => i.ProviderId == "sample");
            if (!PairedControl.CanStart(sourceRef with { Name = "开始采样(&S)" }) ||
                PairedControl.CanStart(sourceRef with { Name = "Startup options" }) ||
                PairedControl.CanStart(sourceRef with { Name = "Start upload" }))
                throw new Exception("Incorrect pair candidate.");
            var pair = PairedControl.Bind(target, sourceRef, view.Items);
            Task Start() => pair.Start(pointer, () => dispatched++, ct);
            Task Stop() => pair.Stop(pointer, () => dispatched++, ct);
            await Reject(Stop);
            await Start();
            if (!pair.Running || starts != 1 || dispatched != 1 || others != 0) throw new Exception("Start evidence missing.");
            await Reject(Start);
            await Stop();
            await Reject(Stop);
            await Reject(Start);
            if (pair.Running || starts != 1 || stops != 1 || dispatched != 2 || others != 0)
                throw new Exception($"Pair ownership or replay error {starts}/{stops}/{dispatched}/{others}.");
        }
        finally { timer.Stop(); pointer.Close(); window.Close(); }
    }
}
