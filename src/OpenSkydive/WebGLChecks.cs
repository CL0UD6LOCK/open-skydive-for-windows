using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Live, public, stationary-until-dragged scene. No DOM, WebGL or camera API.
    static readonly Uri OrbitDemo = new("https://threejs.org/examples/misc_controls_orbit.html");

    sealed class OrbitProbe(IPlanner model, Action<string> log) : IPlanner
    {
        int calls;
        public async Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (++calls > 7 || view.Location != OrbitDemo) throw new Exception("Outside the orbit demo.");
            var plan = await model.Next(goal,t,view,history,ct);
            log($"model={calls} image={view.Image != null} actions=" +
                string.Join(",",plan.Actions.Select(a=>$"{a.Op}({a.X},{a.Y})->({a.EndX},{a.EndY})")) +
                $" vision={plan.NeedVision} finish={plan.Finish} issue={plan.Problem}");
            // Never substitute coordinates for the model or leave the canvas.
            if (plan.Actions is [] or [{ Op: "wait" }]) return plan;
            if (plan.Actions is not [{ Op: "drag", Mouse: "left", X: >= 150 and <= 850,
                EndX: >= 150 and <= 850, Y: >= 320 and <= 850, EndY: >= 320 and <= 850 }] ||
                history.Any(h => h.StartsWith("2 号光标拖动") || h.StartsWith("主鼠标拖动") ||
                    h.StartsWith("Secondary drag") || h.StartsWith("System drag")))
                throw new Exception("Only one drag in the 3D viewport is authorized.");
            return plan;
        }
    }

    // Exclude browser chrome, the page heading and the margins. A cursor,
    // toolbar repaint or focus change alone cannot satisfy this threshold.
    static double SceneDelta(FrameWatch.Sample a, FrameWatch.Sample? b = null)
    {
        if (b != null && (a.Width != b.Width || a.Height != b.Height)) throw new Exception("Window resized.");
        int[] histogram = new int[256];
        int changed = 0, total = 0;
        for (int y = a.Height / 3; y < 9 * a.Height / 10; y++)
        for (int x = a.Width / 10; x < 9 * a.Width / 10; x++)
        {
            int i = (y * a.Width + x) * 3;
            if (b == null) histogram[(a.Pixels[i] + a.Pixels[i+1] + a.Pixels[i+2]) / 3]++;
            else if (Math.Abs(a.Pixels[i] - b.Pixels[i]) + Math.Abs(a.Pixels[i+1] - b.Pixels[i+1]) +
                Math.Abs(a.Pixels[i+2] - b.Pixels[i+2]) > 72) changed++;
            total++;
        }
        if (b != null) return (double)changed / total;
        int background = Array.IndexOf(histogram, histogram.Max());
        return (double)histogram.Where((_, value) => Math.Abs(value - background) > 24).Sum() / total;
    }

    internal static int WebGL(Application app, string mode)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var result = 1;
            var prefix = mode[2..];
            var hardware = mode == "--webgl-system-live";
            void Log(string s) => File.AppendAllText(prefix + ".txt", s + "\n");
            Target? target = null;
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                var ct = deadline.Token;
                var profile = Directory.CreateTempSubdirectory("SkyOrbit-").FullName;
                Log($"origin={OrbitDemo} systemDrag={hardware}");
                target = await Browser.Launch(OrbitDemo, ct, profile, Browser.DefaultKind());
                try { await FocusTest(target, ct); }
                catch (InvalidOperationException) { await target.Activate(ct); }
                await new Browser(OrbitDemo).WaitReady(target, ct);
                var site = await Task.Run(() => Browser.Attach(target, ct), ct);
                async Task<Snapshot> Observe()
                {
                    var view = await Task.Run(() => site.Inspect(target, ct, true, false), ct);
                    if (view.Location != OrbitDemo || view.LocalFrame == null) throw new Exception("Demo unavailable.");
                    return view;
                }
                // Wait out module fetch and shader compilation. A blank region
                // (including a disabled GPU) must not count as a ready scene.
                var before = await Observe();
                for (int i = 0; ; i++)
                {
                    await Task.Delay(400, ct);
                    var next = await Observe();
                    var frame = next.LocalFrame!;
                    var noise = SceneDelta(before.LocalFrame!, frame);
                    before = next;
                    if (SceneDelta(frame) > .01 && noise < .001)
                    {
                        Log($"baselineDelta={noise:F5}");
                        break;
                    }
                    if (i >= 39) throw new Exception("WebGL frame did not settle or stayed blank.");
                }
                File.WriteAllBytes(prefix + "-before.jpg", Convert.FromBase64String(before.Image!));
                var start = Pointer();
                var agent = new Agent(new OrbitProbe(Live(),Log),Log,true) { SystemDragOnly = hardware };
                await agent.Run(target, "先看图，在网页中间的三维画布上用鼠标左键水平向右拖动一次，让相机绕场景旋转。松开后观察新视角，完成后停止。", ct, site);
                await Task.Delay(1250, ct);
                var after = await Observe();
                File.WriteAllBytes(prefix + "-after.jpg", Convert.FromBase64String(after.Image!));
                var change = SceneDelta(before.LocalFrame!, after.LocalFrame!);
                Log($"count={agent.Count} visualRounds={agent.VisualRounds} changedFraction={change:F5} primaryUnchanged={start == Pointer()}");
                if (agent.Count != 1 || agent.VisualRounds < 2 || change < .01 || start != Pointer())
                    throw new Exception("Camera change not verified.");
                Log("ok=True");
                result = 0;
            }
            catch (Exception e) { Log(e.ToString()); }
            finally
            {
                if (target != null && Pid(target.Handle) == target.Pid)
                {
                    using var process = Process.GetProcessById(target.Pid);
                    if (process.MainWindowHandle == target.Handle) process.CloseMainWindow();
                }
                app.Shutdown(result);
            }
        };
        return app.Run();
    }
}
