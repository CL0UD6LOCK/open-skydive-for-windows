using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateFontW(int height, int width, int angle, int orientation, int weight,
        uint italic, uint underline, uint strike, uint charset, uint precision, uint clip, uint quality,
        uint pitch, string face);
    [DllImport("gdi32.dll", EntryPoint = "DeleteObject")] static extern bool DeleteTestFont(nint font);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern nint SetTestFont(nint h, uint msg, nint font, nint redraw);

    sealed class EmbeddedProbe : IPlanner
    {
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            if (snapshot.Image != null || snapshot.Items is not [{ Legacy: not null } item])
                throw new Exception("Expected the embedded control before vision");
            return Task.FromResult(new Plan([new Step("click", item.Id)], true));
        }
    }

    static async Task CheckLabelAim(CancellationToken ct)
    {
        var window = new Window { Title = "Local label check", Width = 680, Height = 500,
            Left = 24, Top = 24, WindowStartupLocation = WindowStartupLocation.Manual };
        var font = CreateFontW(-26, 0, 0, 0, 500, 0, 0, 0, 1, 0, 0, 4, 0, "Microsoft YaHei UI");
        try
        {
            window.Show();
            var h = new WindowInteropHelper(window).Handle;
            var target = new Target(h, Environment.ProcessId, "LabelDemo", window.Title);
            var button = CreateWindowExW(0, "BUTTON", "了解了", 0x50000000, 230, 290, 180, 48, h, 411, 0, 0);
            SetTestFont(button, 0x30, font, 1);
            int hits = 0;
            nint Receive(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
            {
                if (msg == 0x111 && lp == button && (wp >> 16) == 0) hits++;
                return 0;
            }
            HwndSourceHook hook = Receive;
            HwndSource.FromHwnd(h).AddHook(hook);
            await FocusTest(target, ct);
            var box = Bounds(h);
            var center = Bounds(button).Center;
            var wrong = new Step("point", Text: "确认提示", X: (center.X - box.Left) * 1000 / box.Width,
                Y: (center.Y - 40 - box.Top) * 1000 / box.Height) { Label = "了解了" };
            if (Bounds(button).Contains(WindowImage.PointFor(box, wrong))) throw new Exception("Expected a miss");
            var view = await new ControlReader().WithImage(target, new Snapshot(box, []), ct);
            var far = wrong with { X = 50 };
            if (await LabelAim.Resolve(view, far, ct) != far) throw new Exception("Snapped to a distant label");
            var aim = await LabelAim.Resolve(view, wrong, ct);
            if (!Bounds(button).Contains(WindowImage.PointFor(box, aim))) throw new Exception($"Missed label {wrong.Y} -> {aim.Y}");
            var agent = new Agent(new PointProbe(wrong, false), s => System.IO.File.AppendAllText("label-trace.txt",s+"\n"), true) { VisualFirst = true };
            await agent.Run(target, "点一下确认提示", ct);
            await Task.Delay(220, ct);
            GC.KeepAlive(hook);
            if (hits != 1 || agent.Count != 1) throw new Exception($"Label hit count {hits}, steps={agent.Count}, y={aim.Y}, action={agent.Dispatched.LastOrDefault()}");

            // Exercise the native hit test and message pair only in our
            // disposable window, including a stale label at the same point.
            var native = new LegacyTarget(43, "了解了", Bounds(button), "了解了");
            var host = System.Windows.Automation.AutomationElement.FromHandle(h);
            var item = new ControlRef(1, "Button", native.Name, native.Rect, host, false, false) { Legacy = native };
            if (await Task.Run(() => LegacyCheck.Matches(native with { OriginalLabel = "不同操作" }, center), ct))
                throw new Exception("Accepted a stale native label");
            var embedded = new Agent(new EmbeddedProbe(), _ => { }, true)
            {
                VisualFirst = true,
                Controls = new ControlReader
                {
                    Inspect = (_, _) => new Snapshot(box, [item]),
                    CheckPrivacy = (_, _) => throw new Exception("Unexpected screenshot")
                }
            };
            await embedded.Run(target, "点一下确认提示", ct);
            await Task.Delay(200, ct);
            GC.KeepAlive(hook);
            if (hits != 2 || embedded.Count != 1 || embedded.VisualRounds != 0)
                throw new Exception($"Native hits={hits}, steps={embedded.Count}, images={embedded.VisualRounds}");
        }
        finally { window.Close(); DeleteTestFont(font); }
    }
}
