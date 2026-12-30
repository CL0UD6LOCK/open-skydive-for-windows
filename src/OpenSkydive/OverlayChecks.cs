using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using static OpenSkydive.Native;

namespace OpenSkydive;

public partial class MainWindow
{
    internal void ExpandFixture(string goal)
    {
        Message(goal, true);
        SetConversation(true);
        Inform("Checking the target");
        HideDuringControl.IsChecked = false;
    }

    internal bool GlassShowing => layer is { IsDisposed:false } && IsWindowVisible(layer.Handle);
}

// Exercise the actual expanded panel, including its native backdrop, over a
// disposable target. Never change user preferences to force a passing result.
internal sealed class OverlayCheck : IDisposable
{
    readonly MainWindow main;
    readonly Action<Pt> avoid;
    readonly Action reveal, end;
    int yields;
    internal string Report => $"overlayYields={yields} visible={main.IsVisible} glass={main.GlassShowing}";
    internal bool Visible => main.IsVisible;
    internal Box Area => Bounds(new WindowInteropHelper(main).Handle);
    internal bool GlassVisible => main.GlassShowing;

    OverlayCheck(MainWindow main)
    {
        this.main = main;
        var overlay = main.ExerciseOverlay();
        avoid = overlay.avoid;
        reveal = overlay.reveal;
        end = overlay.end;
        overlay.begin(0);
    }

    internal static async Task<OverlayCheck> Open(Target t, string goal, CancellationToken ct)
    {
        var panel = new MainWindow { ShowActivated = false };
        try
        {
            panel.Show();
            panel.ExpandFixture(goal);
            panel.UpdateLayout();
            var h = new WindowInteropHelper(panel).Handle;
            await Task.Delay(150, ct);
            if (!t.Active && GetForegroundWindow() == h) await Acceptance.FocusTest(t, ct);
            int stable = 0;
            for (int i = 0; i < 12; i++)
            {
                var p = Bounds(t.Handle).Center;
                var size = Bounds(h);
                // Test commands may be launched with STARTF_USESHOWWINDOW /
                // SW_HIDE. Explicitly show our first HWND without activation.
                SetWindowPos(h, -1, p.X - size.Width / 2, p.Y - size.Height / 2, 0, 0, 0x51);
                await Task.Delay(90, ct);
                if (GetForegroundWindow() == h && i == 0) await Acceptance.FocusTest(t, ct);
                t.Guard(ct);
                if (panel.Conversation.IsVisible && panel.IsVisible && IsWindowVisible(h) && Hit(h, p))
                {
                    if (++stable == 2) return new OverlayCheck(panel);
                }
                else stable = 0;
            }
            var point = Bounds(t.Handle).Center;
            var top = WindowFromPoint(point);
            throw new Exception($"The expanded overlay did not cover the target center. target={t.Handle} at {point}, " +
                $"panel={h} area={Bounds(h)} visible={panel.IsVisible}/{IsWindowVisible(h)} chat={panel.Conversation.IsVisible} " +
                $"state={panel.WindowState} style={GetWindowLongW(h,-20):X8} glass={panel.GlassShowing} hit={top} root={GetAncestor(top,2)}.");
        }
        catch { panel.Close(); throw; }
    }

    internal void Avoid(Pt p)
    {
        bool before = main.IsVisible;
        avoid(p);
        if (before && !main.IsVisible) yields++;
    }
    internal void Reveal() => reveal();
    internal void End() => end();
    public void Dispose()
    {
        end();
        main.Close();
    }
}

internal static partial class Acceptance
{
    internal static int OverlayTest(Application app)
    {
        int code = 1;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = timeout.Token;
            var button = new Button
            {
                Content = "Covered target", Width = 120, Height = 35,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            int hits = 0;
            button.Click += (_, _) => hits++;
            var target = new Window
            {
                Title = "Overlay fixture", Width = 780, Height = 510,
                Content = button,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Brushes.DarkGreen
            };
            try
            {
                target.Show();
                var h = new WindowInteropHelper(target).Handle;
                var t = new Target(h, Environment.ProcessId, "OpenSkydive.Win", target.Title);
                await FocusTest(t, ct);
                var control = await Task.Run(() => Desktop.Inspect(t, ct).Items.Single(c => c.Name == "Covered target"), ct);
                using var overlay = await OverlayCheck.Open(t, "Test the center of the canvas", ct);
                var center = control.Rect.Center;
                var original = overlay.Area;
                // The planner must receive the target's pixels, even with the
                // expanded panel above it and before the next action is known.
                var rect = Bounds(h);
                var rgb = new byte[3];
                await Task.Run(() =>
                {
                    var frame = WindowImage.Frame(t, rect, 2048, ct);
                    frame.CopyPixels(new Int32Rect(frame.PixelWidth * 2 / 3, frame.PixelHeight / 2, 1, 1), rgb, 3, 0);
                }, ct);
                if (rgb[0] > 8 || rgb[2] > 8 || rgb[1] is < 90 or > 110)
                    throw new Exception("Panel found in target frame.");
                var pointer = new PointerWindow { Avoid = overlay.Avoid };
                try { await pointer.Click(t, control, ct); }
                finally { pointer.Close(); }
                if (hits != 1) throw new Exception("The obscured button did not receive exactly one click.");
                if (overlay.Visible || overlay.GlassVisible || !Hit(h, center))
                    throw new Exception("Panel blocked the intended point.");
                overlay.Reveal();
                await Task.Delay(80, ct);
                if (overlay.Visible) throw new Exception("Panel returned before the target finished processing.");
                overlay.Avoid(center);
                await Task.Delay(450, ct);
                if (overlay.Visible) throw new Exception("Panel returned during the next gesture.");
                overlay.Reveal();
                await Task.Delay(550, ct);
                if (!overlay.Visible || !t.Active || overlay.Area != original)
                    throw new Exception("Panel did not return between actions.");
                overlay.Avoid(center);
                overlay.Reveal();
                overlay.End();
                await Task.Delay(100, ct);
                if (!t.Active || !overlay.Visible || overlay.Area != original)
                    throw new Exception("The panel failed to restore in place.");
                File.WriteAllText("overlay-test.txt", "ok=True cleanCapture=True coveredClick=True overlap=True restored=True " + overlay.Report);
                code = 0;
            }
            catch (Exception ex) { File.WriteAllText("overlay-test.txt", ex.ToString()); }
            finally { target.Close(); app.Shutdown(code); }
        };
        return app.Run();
    }
}
