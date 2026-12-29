using System.Diagnostics;
using static OpenSkydive.Native;
using static OpenSkydive.MotionVision;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// Measure the leading edge across the actor's silhouette. Background, speed and
// trigger distance are estimated from successive frames, not a game clock.
internal sealed class EdgeArrival
{
    int previous = -1, samples;
    double speed;
    long lastTime, lastFire = -1000;
    internal double Speed => speed;
    internal int Distance { get; private set; } = -1;

    internal bool Observe(Sample image, Box actor, bool left, int lead, long time)
    {
        int low = actor.Top + actor.Height / 10, high = actor.Top + actor.Height * 8 / 10;
        int origin = left ? actor.Right : actor.Left, sign = left ? 1 : -1;
        int length = left ? image.Width - origin : origin + 1;
        if (length < 20 || high <= low) return false;
        int Luma(int x, int y)
        {
            int k = (y * image.Width + x) * 3;
            return (image.Pixels[k] + image.Pixels[k + 1] * 2 + image.Pixels[k + 2]) / 4;
        }
        var bg = new int[length];
        for (int i = 0; i < length; i++) bg[i] = Luma(origin + sign * i, (low + high) / 2);
        Array.Sort(bg);
        int baseValue = bg[length / 2];
        int edge = -1, span = 0;
        for (int x = Math.Max(2, actor.Width / 5); x < length; x++)
        {
            int strength = 0;
            for (int y = low; y <= high; y++)
                if (Math.Abs(Luma(origin + sign * x, y) - baseValue) > 50) strength++;
            span = strength >= Math.Max(2, (high - low) / 6) ? span + 1 : 0;
            if (span >= 2) { edge = x - 1; break; }
        }
        Distance = edge;
        if (edge < 0 || previous < 0 || edge > previous + 2 || time - lastTime > 180)
        {
            previous = edge; lastTime = time; samples = 0; speed = 0;
            return false;
        }
        if (edge >= previous || time == lastTime) return false;
        double instantaneous = (previous - edge) / (double)(time - lastTime);
        previous = edge; lastTime = time;
        speed = samples++ == 0 ? instantaneous : .75 * speed + .25 * instantaneous;
        if (samples < 3 || time - lastFire < 390 || edge > speed * lead || edge < speed * 25) return false;
        lastFire = time;
        return true;
    }
}

internal sealed partial class Agent
{
    static Box ViewArea(int[]? points, Sample f)
    {
        if (points is not [var l, var t, var r, var b] || l < 0 || t < 0 || r > 1000 || b > 1000 || r - l < 8 || b - t < 12)
            throw new InvalidOperationException("没有可靠的跟踪区域。");
        return new(l * f.Width / 1000, t * f.Height / 1000, r * f.Width / 1000, b * f.Height / 1000);
    }

    async Task ReactToMotion(Target t, Box bounds, Guide guide, Action check, Action<string> press, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var edge = new EdgeArrival();
        long changedAt = 0;
        Sample? last = null;
        int reactions = 0;
        int lead = Math.Clamp(guide.LeadMs, 80, 350);
        status("观察运动 · 预测到达时间");
        while (clock.Elapsed.TotalSeconds < Math.Clamp(guide.Seconds, 1, 45) && Count < 78)
        {
            check();
            var start = clock.ElapsedMilliseconds;
            var frame = await FrameWatch.ReadLocal(t, bounds, ct);
            LocalFrames++;
            var area = ViewArea(guide.Area, frame);
            if (last == null || last.Differs(frame, null, true)) changedAt = start;
            if (start - changedAt > 1500) throw new InvalidOperationException($"画面停止变化，已响应 {reactions} 次，提前结束。");
            last = frame;
            var ms = clock.ElapsedMilliseconds - start;
            MaxReadMs = Math.Max(ms, MaxReadMs);
            var fire = edge.Observe(frame, area, guide.Flow == "left", lead + (int)ms, start);
            if (edge.Distance >= 0 && (fire || LocalFrames % 6 == 0)) MotionTrace?.Invoke($"{start} x={edge.Distance} speed={edge.Speed:F2} key={fire}");
            if (fire)
            {
                if (guide.Key == "up")
                {
                    Count++;
                    Dispatched.Add("按住 up 175ms");
                    var hold = Native.HoldArrow("up", 175, check, ct);
                    MaxKeyMs = Math.Max(MaxKeyMs, clock.ElapsedMilliseconds - start);
                    await hold;
                }
                else
                {
                    press(guide.Key!);
                    MaxKeyMs = Math.Max(MaxKeyMs, clock.ElapsedMilliseconds - start);
                }
                reactions++;
            }
            await Task.Delay(5, ct);
        }
        if (reactions == 0) throw new InvalidOperationException("没有看到足够稳定的接近运动，未触发反应按键。");
        Outcome = $"运动接近时按键 {reactions} 次 · 本机 {LocalFrames} 帧 · {clock.Elapsed.TotalSeconds:0.0} 秒。";
    }

    // Learn the sign and scale of camera movement from short keyboard pulses.
    // Never continue a hold across a cancellation or a focus handoff.
    async Task CenterOnMark(Target t, Box bounds, Guide guide, Mark target, Detector detector, Action check, CancellationToken ct)
    {
        double? gain = null;
        var last = target.Center;
        int? before = null;
        int pulse = 65;
        status("正在校准视角方向和移动幅度");
        for (int i = 0; i < 12; i++)
        {
            check();
            var frame = await FrameWatch.ReadLocal(t, bounds, ct);
            LocalFrames++;
            var area = ViewArea(guide.Area, frame);
            var current = Track(detector.Detect(frame), target, last, area, area.Width / 3)
                ?? throw new InvalidOperationException("已失去目标，已松开按键。");
            last = current.Center;
            int error = area.Center.X - last.X;
            if (Math.Abs(error) <= Math.Max(3, area.Width / 45))
            {
                Outcome = $"已核实目标位于视口中央附近 · 水平误差 {100.0 * Math.Abs(error) / area.Width:0.0}%";
                return;
            }
            if (before is int x)
            {
                if (Math.Abs(last.X - x) < 2) throw new InvalidOperationException("短按后未观察到位移，已松开按键。");
                gain = (last.X - x) / (double)pulse;
            }
            pulse = gain.HasValue ? (int)Math.Clamp(error / gain.Value * .85, -165, 165) : 65;
            pulse = Math.Sign(pulse) * Math.Max(28, Math.Abs(pulse));
            string key = pulse > 0 ? "right" : "left";
            before = last.X;
            check();
            Count++;
            Dispatched.Add($"按住 {key} {Math.Abs(pulse)}ms");
            await Native.HoldArrow(key, Math.Abs(pulse), check, ct);
            await Task.Delay(50, ct);
        }
        throw new InvalidOperationException("视角校准未收敛，已停止。");
    }
}
