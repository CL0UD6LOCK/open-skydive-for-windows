using System.Diagnostics;
using System.IO;
using static OpenSkydive.Native;
using static OpenSkydive.MotionVision;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static void MotionCheck()
    {
        if (!new Movement(["w","left"],950,130).Valid || !new Movement([],100).Valid ||
            new Movement(["w","down"],200).Valid || new Movement(["f"],200).Valid || new Movement(["q","d"],100,Hint:"reset position").Valid ||
            !new Movement(["h"],100,Hint:"restore view").Auxiliary || new Movement(["h"],600,Hint:"restore view").Valid ||
            new Movement(["up","left"],200,1501).Valid || new Movement(["left"],0).Valid ||
            new Movement(["ctrl","w"],100).Valid || new Movement(["d","a"],100).Valid)
            throw new Exception("Invalid movement key validation");
        // Two unrelated synthetic frames: alternate palette, shifted origin,
        // a vertical barrier, and a distractor outside the tracking area.
        var pixels = new byte[200 * 150 * 3];
        var view = new FrameWatch.Sample(200, 150, pixels);
        void Paint(int x, int y, int w, int h, byte r, byte g, byte b)
        {
            for (int j = y; j < y + h; j++) for (int i = x; i < x + w; i++)
                {
                    int n = (j * 200 + i) * 3;
                    pixels[n] = b; pixels[n + 1] = g; pixels[n + 2] = r;
                }
        }
        var detector = new Detector(200, 150);
        Box area = new(20, 10, 165, 135);
        Paint(110, 40, 10, 10, 255, 200, 0);
        Paint(30, 40, 10, 10, 60, 80, 250);
        Paint(15, 40, 5, 10, 60, 80, 250);
        Paint(45, 10, 10, 70, 255, 255, 255);
        var marks = detector.Detect(view);
        var actor = marks.Single(m => m.Center == new Pt(35, 45));
        var goal = marks.Single(m => m.Center == new Pt(115, 45));
        if (MotionPath.Next(view, area, actor.Center, goal.Center, 10, 10, null) != "down") throw new Exception("未绕开障碍");
        Paint(30, 40, 10, 10, 0, 0, 0);
        Paint(30, 50, 10, 10, 59, 77, 245);
        if (Track(detector.Detect(view), actor, actor.Center, area, 25)?.Center != new Pt(35, 55)) throw new Exception("对象跟踪错误");
        foreach (bool left in new[] { true, false })
        {
            var arrival = new EdgeArrival();
            int fired = 0;
            for (int i = 0; i < 22; i++)
            {
                Array.Clear(pixels);
                Paint(left ? 181 - 3 * i : 9 + 3 * i, 40, 7, 8, 245, 245, 245);
                if (arrival.Observe(view, new Box(90, 40, 110, 60), left, 115, 20 * i)) fired++;
            }
            if (fired != 1) throw new Exception("接近判断异常");
        }
        File.WriteAllText("motion-test.txt", "ok=True shifted=True contrast=True barrier=True bidirectional=True");
    }

    static async Task MotionTrial(Process? child, string mode)
    {
        bool alignment = mode == "--alignment-live";
        var goal = mode switch
        {
            "--camera-live" or "--inverse-live" => "在当前三维视口中，用左右方向键旋转视角，把橙色方块对准画面正中央。",
            "--reaction-live" => "玩当前窗口的跑酷游戏，用空格开始，自动判断障碍接近时按向上键跳跃，持续15秒。",
            "--alignment-live" => "在当前动态画布上用方向键实时控制自动移动的蓝色方块，避开障碍，到达橙色标记后停止。",
            _ => "用实时模式玩贪吃蛇，吃到三个果子后暂停。"
        };
        using var timer = new CancellationTokenSource(50000);
        var ct = timer.Token;
        var model = Live();
        var route = await model.Decide(goal, ct);
        if (route.Mode != "operate" || !route.TrackMotion) throw new Exception($"route={route.Mode} track={route.TrackMotion}");
        var t = child != null ? await App.FindPractice(child, ct) : Native.Windows().Single(w =>
            w.Process == "chrome" && w.Title.StartsWith("chrome://dino/") &&
            w.Handle.ToString() == Environment.GetEnvironmentVariable("OPENSKYDIVE_TEST_HWND"));
        if (alignment)
        {
            ShowWindowAsync(t.Handle, 6);
            await Task.Delay(250, ct);
            if (t.Active) throw new Exception("没有复现失焦");
            await t.Activate(ct);
        }
        else await FocusTest(t, ct);
        var log = new List<string>();
        var agent = new Agent(model, log.Add, true) { TrackMotion = route.TrackMotion, MotionTrace = log.Add };
        var watch = Stopwatch.StartNew();
        try
        {
            await agent.Run(t, goal, ct);
            string expected = mode switch { "--camera-live" or "--inverse-live" => "视口中央", "--reaction-live" => "运动接近", _ => alignment ? "触达 1 个" : "触达 3 个" };
            if (agent.LocalFrames == 0 || agent.Outcome?.Contains(expected) != true) throw new Exception("未确认全部目标");
            File.WriteAllText(mode[2..] + ".txt", $"ok=True restored={alignment} elapsed={watch.ElapsedMilliseconds}ms frames={agent.LocalFrames} capture={agent.CaptureMs}ms model={agent.ModelMs}ms maxRead={agent.MaxReadMs:F1}ms maxKey={agent.MaxKeyMs:F1}ms {string.Join(' ', agent.Dispatched)} {agent.Outcome}");
        }
        finally { File.WriteAllLines("motion-trace.txt", log.Concat(agent.Dispatched)); }
    }
}
