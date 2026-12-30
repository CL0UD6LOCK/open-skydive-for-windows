using System.IO;
using System.Windows;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static int FocusHandoffTest(Application app)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            int code = 1;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ct = timeout.Token;
            static Window Fixture(string title) => new()
            {
                Title = title, Width = 320, Height = 170,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            var window = Fixture("Focus target");
            var panel = Fixture("Panel");
            var other = Fixture("Unrelated same-process window");
            try
            {
                window.Show();
                var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "OpenSkydive.Win", window.Title);
                await FocusTest(target, ct);
                target.Guard(ct);
                var watch = new ForegroundWatch();
                if (watch.Lost(target, 0, 0) || watch.Lost(target, 0, 100) ||
                    watch.Lost(target, target.Handle, 110) || watch.Lost(target, 0, 200) ||
                    !watch.Lost(target, 0, 350))
                    throw new Exception("Transient or sustained NULL was misclassified.");

                panel.Show();
                panel.Activate();
                var h = new WindowInteropHelper(panel).Handle;
                if (Native.GetForegroundWindow() != h) throw new Exception("Panel fixture did not activate.");
                async Task ExpectStop(nint foreground, uint? input)
                {
                    try { await target.CompleteHandoff(h, input, ct); }
                    catch (ForegroundChangedException) when (Native.GetForegroundWindow() == foreground) { return; }
                    throw new Exception("Lost focus was not respected.");
                }
                try { target.Guard(ct); throw new Exception("Input guard accepted an inactive window."); }
                catch (ForegroundChangedException) { }
                await ExpectStop(h, null);
                await ExpectStop(h, Native.InputStamp() ^ 1u);
                using var cancelled = new CancellationTokenSource();
                var pending = target.CompleteHandoff(h, Native.InputStamp(), cancelled.Token);
                cancelled.Cancel();
                try { await pending; throw new Exception("Cancellation was ignored."); }
                catch (OperationCanceledException) when (Native.GetForegroundWindow() == h) { }
                await target.CompleteHandoff(h, Native.InputStamp(), ct);
                target.Guard(ct);

                other.Show();
                other.Activate();
                var sibling = new WindowInteropHelper(other).Handle;
                if (Native.GetForegroundWindow() != sibling || !watch.Lost(target, sibling, 400))
                    throw new Exception("A different window must stop the monitor immediately.");
                await ExpectStop(sibling, Native.InputStamp());
                File.WriteAllText("focus-handoff-test.txt", "ok=True handoff=True nullGap=True guard=True unrelatedWindow=True userInput=True cancellation=True");
                code = 0;
            }
            catch (Exception ex) { File.WriteAllText("focus-handoff-test.txt", ex.ToString()); }
            finally { other.Close(); panel.Close(); window.Close(); app.Shutdown(code); }
        };
        return app.Run();
    }
}
