using System.Diagnostics;
using System.Windows.Automation;
using static OpenSkydive.Native;
using static OpenSkydive.MotionVision;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

internal sealed partial class Agent
{
    internal bool TrackMotion { get; set; }

    // Focus repair is only allowed on the original foreground window.
    // A real switch to another app remains a takeover, not permission to type.
    static async Task<nint> EnsureKeyboard(Target t, CancellationToken ct, bool canvas = false)
    {
        t.Guard(ct);
        return await Read(() =>
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                t.Guard(ct);
                if (FocusOwner(t.Handle) != 0)
                {
                    try
                    {
                        var focus = Desktop.CheckKeyboard(t, null, ct);
                        var kind = focus.Current.ControlType;
                        if (canvas && (kind == ControlType.Edit || kind == ControlType.Document && !TabCloseRequest.BrowserWindow(t) ||
                            kind == ControlType.MenuItem || kind == ControlType.Button || kind == ControlType.ComboBox))
                            throw new InvalidOperationException("键盘焦点不在画布，未发送方向键。");
                        t.Guard(ct);
                        if (FocusOwner(t.Handle) is var h && h != 0) return h;
                    }
                    catch (FocusPendingException) when (attempt < 2) { }
                }
                if (attempt == 1)
                {
                    t.Guard(ct);
                    if (IsWindowEnabled(t.Handle))
                        AutomationElement.FromHandle(t.Handle).SetFocus();
                }
                Thread.Sleep(35);
            }
            throw new InvalidOperationException("目标窗口没有获得键盘焦点，未输入。");
        }, ct);
    }

    internal int LocalFrames { get; private set; }
    internal double MaxReadMs { get; private set; }
    internal double MaxKeyMs { get; private set; }
    internal Action<string>? MotionTrace { get; init; }

    async Task<bool> TrackVisualTarget(DeepSeek model, Target t, string goal, PointerWindow pointer, CancellationToken ct)
    {
        var bounds = Bounds(t.Handle);
        bool web = TabCloseRequest.BrowserWindow(t);
        string originalTitle = Title(t.Handle);
        var focus = await EnsureKeyboard(t, ct, true);
        void Check()
        {
            t.Guard(ct);
            if (FocusOwner(t.Handle) != focus || Bounds(t.Handle) != bounds || web && Title(t.Handle) != originalTitle)
                throw new InvalidOperationException("画布或键盘焦点改变，未继续。");
        }
        void Press(string key)
        {
            if (key is not ("up" or "down" or "left" or "right" or "tab" or "space") || Count >= 80)
                throw new InvalidOperationException("实时操作已达到限定范围。");
            Check();
            Key(key);
            Count++;
            Dispatched.Add("按键 " + key);
        }
        for (int pass = 0; pass < 2; pass++)
        {
            var then = Stopwatch.GetTimestamp();
            var view = await WithImage(t, null, new Snapshot(bounds, []), false, ct);
            CaptureMs += (long)Stopwatch.GetElapsedTime(then).TotalMilliseconds;
            var frame = view.LocalFrame!;
            var detector = new Detector(frame.Width, frame.Height);
            var marks = detector.Detect(frame);
            status(UiLang.Pick("正在识别运动区域和目标", "Identifying movement and targets"));
            then = Stopwatch.GetTimestamp();
            ModelCalls++;
            var guide = await model.LocateMotion(goal, view, marks, Dispatched, ct);
            ModelMs += (long)Stopwatch.GetElapsedTime(then).TotalMilliseconds;
            MotionTrace?.Invoke($"guide={System.Text.Json.JsonSerializer.Serialize(guide)} marks={System.Text.Json.JsonSerializer.Serialize(marks)}");
            Check();
            if (guide is { Continuous:true, Setup:null, Reason:null })
            {
                await SteerVisually(model,t,goal,guide.Seconds,view,Check,pointer,ct);
                return true;
            }
            if ((guide.Flow is "left" or "right" || web) && guide.Setup == "space" && pass == 0)
            {
                Press("space");
                await Task.Delay(1450, ct);
                continue;
            }
            if (guide.Flow is "left" or "right" && guide.Key is "up" or "space" && guide.Setup == null)
            {
                await ReactToMotion(t, bounds, guide, Check, Press, ct);
                return true;
            }
            if (guide.Axis == "horizontal" && guide.Destination > 0 && guide.Destination <= marks.Count)
            {
                await CenterOnMark(t, bounds, guide, marks[guide.Destination - 1], detector, Check, ct);
                return true;
            }
            if (web) throw new InvalidOperationException("当前画面无法锁定运动区域，未继续按键。");
            if (guide.Setup is "tab" or "space" && pass == 0 && guide.Area == null)
            {
                Press(guide.Setup);
                await Task.Delay(150, ct);
                continue;
            }
            if (guide.Reason is { Length: > 0 } || guide.Area is not [var left, var top, var right, var bottom] ||
                guide.Area.Any(c => c < 0 || c > 1000) || guide.Mover < 1 || guide.Mover > marks.Count ||
                guide.Destination < 1 || guide.Destination > marks.Count || guide.Destination == guide.Mover)
                return Count == 0 ? false : throw new InvalidOperationException("切换后未能识别运动目标，未重放按键。");
            var area = new Box(left * frame.Width / 1000, top * frame.Height / 1000, right * frame.Width / 1000, bottom * frame.Height / 1000);
            var moving = marks[guide.Mover - 1];
            var destination = marks[guide.Destination - 1];
            if (!area.Contains(moving.Center) || !area.Contains(destination.Center) ||
                area.Width < moving.Size * 3 || area.Height < moving.Size * 3)
                throw new InvalidOperationException("无法核实活动区域内的两个对象。");

            var count = Math.Clamp(guide.Count, 1, 10);
            int hits = 0, misses = 0;
            var clock = Stopwatch.StartNew();
            var last = moving.Center;
            var aim = destination.Center;
            int step = 0;
            string? heading = null;
            long movedAt = 0;
            bool started = false;
            bool recovered = false;
            bool pause = guide.Pause == "space";
            status(UiLang.Pick("本机实时跟踪 · Esc 停止", "Local tracking · Esc to stop"));
            try
            {
                while (clock.ElapsedMilliseconds < 30000 && Count < 78)
                {
                    Check();
                    then = Stopwatch.GetTimestamp();
                    var current = await FrameWatch.ReadLocal(t, bounds, ct);
                    var candidates = detector.Detect(current);
                    var readMs = Stopwatch.GetElapsedTime(then).TotalMilliseconds;
                    MaxReadMs = Math.Max(MaxReadMs, readMs);
                    LocalFrames++;
                    var actor = Track(candidates, moving, last, area, started ? Math.Max(step * 2, moving.Size * 3) : area.Width);
                    var marker = Track(candidates, destination, aim, area, Math.Max(4, destination.Size));
                    if (actor?.Center != last || marker == null || LocalFrames % 12 == 0) MotionTrace?.Invoke($"{clock.ElapsedMilliseconds}ms at={actor?.Center} aim={marker?.Center}");
                    if (actor == null)
                    {
                        if (++misses > 2) throw new InvalidOperationException("移动对象已不可见，停止控制。");
                        await Task.Delay(12, ct);
                        continue;
                    }
                    misses = 0;
                    bool changed = actor.Distance(last) > Math.Max(2, moving.Size / 4);
                    if (changed || !started)
                    {
                        if (started)
                        {
                            step = step == 0 ? actor.Distance(last) : Math.Min(step, actor.Distance(last));
                            heading = MotionPath.Direction(last, actor.Center);
                        }
                        last = actor.Center;
                        movedAt = clock.ElapsedMilliseconds;
                    }
                    if (marker == null)
                    {
                        if (!started || actor.Distance(aim) > Math.Max(3, moving.Size / 2))
                            throw new InvalidOperationException("目标位置已改变，未沿旧路线继续。");
                        hits++;
                        if (hits >= count) break;
                        var alternatives = candidates.Where(m => destination.Like(m) && area.Contains(m.Center)).ToArray();
                        if (alternatives.Length != 1) throw new InvalidOperationException("无法唯一定位下一目标，停止控制。");
                        marker = alternatives[0];
                        changed = true;
                    }
                    aim = marker.Center;
                    if (!started || changed)
                    {
                        var direction = MotionPath.Next(current, area, last, aim, step, moving.Size, heading);
                        if (direction == null) throw new InvalidOperationException("没有找到可见的通行方向。");
                        if (!started && guide.Setup == "space") Press("space");
                        if (direction != heading)
                        {
                            Press(direction);
                            MaxKeyMs = Math.Max(MaxKeyMs, Stopwatch.GetElapsedTime(then).TotalMilliseconds);
                        }
                        heading = direction;
                        started = true;
                    }
                    if (step == 0 && clock.ElapsedMilliseconds - movedAt > 460 && !recovered)
                    {
                        recovered = true;
                        Check();
                        await Read(() => { t.Guard(ct); AutomationElement.FromHandle(t.Handle).SetFocus(); return true; }, ct);
                        focus = await EnsureKeyboard(t, ct, true);
                        var verify = await FrameWatch.ReadLocal(t, bounds, ct);
                        if (!current.Differs(verify, null, true) && heading != null)
                            Press(heading);
                    }
                    if (clock.ElapsedMilliseconds - movedAt > 1050)
                        throw new InvalidOperationException("没有观察到持续移动，已停止按键。");
                    await Task.Delay(Math.Clamp(24 - (int)readMs, 4, 20), ct);
                }
            }
            finally
            {
                // Do not press a toggle after losing the scene or control.
                if (pause && hits > 0 && started && step > 0 && !ct.IsCancellationRequested && t.Active &&
                    misses == 0 && clock.ElapsedMilliseconds - movedAt < 500 && FocusOwner(t.Handle) == focus)
                    Press("space");
            }
            if (hits < count) throw new InvalidOperationException($"本轮跟踪结束，观察到 {hits} 次触达。");
            Outcome = UiLang.English ? $"Reached {hits} targets{(pause ? ", pause key sent" : "")}.\nLocal frames: {LocalFrames} · Max sample-to-key delay: {MaxKeyMs:0} ms" : $"实时跟踪已触达 {hits} 个目标{(pause ? "，已按暂停键" : "")}。\n本机 {LocalFrames} 帧 · 采样到转向最慢 {MaxKeyMs:0} 毫秒";
            return true;
        }
        return false;
    }
}

// Four-way visual navigation. Estimate spacing from observed displacement,
// use background contrast to avoid obstacles and replan on every movement.
internal static class MotionPath
{
    static readonly (string key, int x, int y)[] Directions = [("left", -1, 0), ("right", 1, 0), ("up", 0, -1), ("down", 0, 1)];
    internal static string Direction(Pt from, Pt to) => Math.Abs(to.X - from.X) > Math.Abs(to.Y - from.Y) ?
        to.X > from.X ? "right" : "left" : to.Y > from.Y ? "down" : "up";
    internal static string? Next(Sample image, Box area, Pt from, Pt to, int step, int size, string? heading)
    {
        var pitch = step == 0 ? Math.Max(4, size) : step;
        var p = image.Pixels;
        int Brightness(Pt a)
        {
            var index = (a.Y * image.Width + a.X) * 3;
            return (p[index] + p[index + 1] + p[index + 2]) / 3;
        }
        var values = new List<int>();
        for (int y = area.Top; y < area.Bottom; y += 6)
            for (int x = area.Left; x < area.Right; x += 6) values.Add(Brightness(new(x, y)));
        values.Sort();
        int bg = values[values.Count / 2];
        int Delta(Pt a) => Math.Max(Math.Abs(a.X - to.X), Math.Abs(a.Y - to.Y));
        var frontier = new Queue<(Pt pos, string? first)>();
        var seen = new HashSet<Pt> { from };
        frontier.Enqueue((from, null));
        while (frontier.TryDequeue(out var node) && seen.Count < 4000)
        {
            var at = node.pos;
            foreach (var (key, x, y) in Directions.OrderByDescending(d => d.key == Direction(at, to)).ThenByDescending(d => d.key == heading))
            {
                var q = new Pt(at.X + x * pitch, at.Y + y * pitch);
                if (!area.Contains(q) || !seen.Add(q)) continue;
                var first = node.first ?? key;
                if (Delta(q) <= pitch * .6) return first;
                int half = Math.Max(1, size / 2 - 1);
                if (q.X - half < area.Left || q.X + half >= area.Right || q.Y - half < area.Top || q.Y + half >= area.Bottom) continue;
                bool blocked = false;
                for (int dy = -half; dy <= half && !blocked; dy += half)
                    for (int dx = -half; dx <= half; dx += half)
                    {
                        var probe = new Pt(q.X + dx, q.Y + dy);
                        if (Delta(probe) > pitch / 2 && Math.Abs(Brightness(probe) - bg) > 55) { blocked = true; break; }
                    }
                if (blocked) continue;
                frontier.Enqueue((q, first));
            }
        }
        return null;
    }
}
