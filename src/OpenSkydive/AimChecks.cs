using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y,
        int width, int height, nint parent, nint id, nint instance, nint data);
    delegate nint CanvasProc(nint hwnd, uint msg, nint wp, nint lp, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint hwnd, CanvasProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint hwnd, CanvasProc proc, nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint hwnd, uint msg, nint wp, nint lp);

    static async Task CheckDrag(Target target, PointerWindow pointer, CancellationToken ct, bool system = false)
    {
        var canvas = CreateWindowExW(0, "STATIC", "", 0x50000100, 60, 138, 285, 46, target.Handle, 303, 0, 0);
        int down = 0, up = 0, moves = 0, x = 0;
        int heldMoves = 0;
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        nint Draw(nint h, uint msg, nint wp, nint lp, nuint id, nuint data)
        {
            if (msg is 0x201 or 0x207) down++;
            if (msg == 0x200 && wp is 1 or 16)
            {
                moves++;
                if (Held(1)) heldMoves++;
                x = (int)lp & 65535;
                if (down == 2) interrupt.Cancel();
            }
            if (msg is 0x202 or 0x208) up++;
            return DefSubclassProc(h, msg, wp, lp);
        }
        CanvasProc proc = Draw;
        if (!SetWindowSubclass(canvas, proc, 1, 0)) throw new Exception("未创建测试画布");
        try
        {
            var bounds = Bounds(target.Handle);
            var rect = Bounds(canvas);
            var start = new Pt(rect.Left + 12, rect.Center.Y);
            var end = new Pt(rect.Left + 214, rect.Center.Y);
            await pointer.Move(start, bounds, ct);
            if (system)
            {
                var original = Pointer();
                await WindowImage.Drag(target, bounds, start, end, false, pointer, ct, true);
                await Task.Delay(90, ct);
                if (down != 1 || up != 1 || x != 214 || moves < 5 || heldMoves != moves || Held(1) || original != Pointer())
                    throw new Exception($"System drag failed: {down}/{up}, x={x}, held={heldMoves}/{moves}, restored={original == Pointer()}");
                try { await WindowImage.Drag(target, bounds, end, start, false, pointer, interrupt.Token, true); }
                catch (OperationCanceledException) when (interrupt.IsCancellationRequested) { }
                await Task.Delay(90, ct);
                if (!interrupt.IsCancellationRequested || down != 2 || up != 2 || x == 12 || Held(1) || original != Pointer())
                    throw new Exception("Interrupted system drag did not release or restore the pointer");
                return;
            }
            await WindowImage.Drag(target, bounds, start, end, true, pointer, ct);
            await Task.Delay(90, ct);
            if (down != 1 || up != 1 || x != 214 || moves < 10) throw new Exception($"中键拖动失败 {down}/{up} x={x} moves={moves}");
            try { await WindowImage.Drag(target, bounds, end, start, false, pointer, interrupt.Token); }
            catch (OperationCanceledException) when (interrupt.IsCancellationRequested) { }
            await Task.Delay(90, ct);
            if (down != 2 || up != 2 || x == 12) throw new Exception("取消拖动时未松开按键");
            pointer.Hide();
            int[] Relative(Pt p) => [(int)Math.Round((p.X - bounds.Left) * 1000d / (bounds.Width - 1)),
                (int)Math.Round((p.Y - bounds.Top) * 1000d / (bounds.Height - 1))];
            // No reaction to a click. A drag from that very same point must
            // reach the child with the button down. Do not replay it.
            moves = 0;
            var drag = new TurnDecision("drag", 8, Point: Relative(start), End: Relative(end), Label: "滑块", Evidence: "slider-at-12");
            bool beforeSent = false;
            var responses = new PlanReplies(new TurnDecision("choose", 8, Point: Relative(start)),
                drag with { End = null }, drag, drag, new TurnDecision("done", Evidence: "位置已更新"))
            {
                Inspect = (call, body) =>
                {
                    if (call == 4) beforeSent = body.Contains("windowMessages") && body.Contains("slider-at-12");
                }
            };
            using var client = new System.Net.Http.HttpClient(responses);
            var agent = new Agent(new DeepSeek("local-test", transport: client),
                line => File.AppendAllText("drag-trace.txt", line + "\n"), true) { TurnBased = true };
            await agent.Run(target, "把滑块移到目标位置", ct);
            if (!beforeSent) throw new Exception("缺少拖动方式或操作前的观察");
            if (agent.Count != 2 || responses.Calls != 5 || down != 4 || up != 4 || moves < 10 || Math.Abs(x - 214) > 1)
                throw new Exception($"Gesture failed: {agent.Count} steps, {responses.Calls} calls, {down}/{up}, x={x}, moves={moves}");
        }
        finally { RemoveWindowSubclass(canvas, proc, 1); }
    }

    sealed class PointProbe(Step step, bool stale) : IPlanner
    {
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            if (snapshot.LocalFrame == null || snapshot.Image == null)
                throw new Exception("首轮缺少画面");
            // Simulate the icon changing after planning. Only the test frame
            // is touched, never the system clipboard or actual screen.
            if (stale) Array.Fill(snapshot.LocalFrame.Pixels, (byte)0);
            return Task.FromResult(new Plan([step], true));
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool SetWindowTextW(nint hwnd, string text);

    sealed class MissProbe(Step point, List<Pt> hits, bool succeeds = false) : IPlanner
    {
        bool repeated;
        public Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (view.Image == null) return Task.FromResult(new Plan([], false, NeedVision:true));
            if (hits.Count == 0) return Task.FromResult(new Plan([point], true));
            if (view.Feedback is not { } f || f.Tried.Length != hits.Count || f.CanRetry != (hits.Count < 3))
                throw new Exception("落点反馈错误 " + hits.Count);
            if (succeeds && hits.Count == 3) return Task.FromResult(new Plan([], true));
            if (!repeated) { repeated = true; return Task.FromResult(new Plan([point], false)); }
            // Even if a planner keeps returning the same center, the last dispatch
            // must be blocked before the window receives a fourth click.
            return Task.FromResult(new Plan([point with { Retry = true }], true));
        }
    }
    sealed class DelayedProbe(Step step, nint canvas) : IPlanner
    {
        public Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (view.Image == null) return Task.FromResult(new Plan([], false, NeedVision: true));
            if (Title(canvas) == "Ready") return Task.FromResult(new Plan([], true));
            // Simulate a planner that keeps requesting the exact original
            // point while the application has not finished opening the panel.
            return Task.FromResult(new Plan([step], false));
        }
    }
    static async Task CheckMisses(Target target, CancellationToken ct)
    {
        var canvas = CreateWindowExW(0, "STATIC", "Preview", 0x50000100, 16, 15, 124, 48, target.Handle, 304, 0, 0);
        List<Pt> hits = [];
        bool acceptLeft = false;
        Task? delayed = null;
        bool simulateDelay = false;
        async Task RespondLater()
        {
            await Task.Delay(3700, ct);
            if (Pid(canvas) == Environment.ProcessId) SetWindowTextW(canvas, "Ready");
        }
        nint Record(nint h, uint msg, nint wp, nint lp, nuint id, nuint data)
        {
            if (msg == 0x201) hits.Add(new((int)lp & 65535, (int)(lp >> 16) & 65535));
            if (msg == 0x202 && simulateDelay) delayed ??= RespondLater();
            if (msg == 0x202 && acceptLeft && hits[^1].X < 48) SetWindowTextW(h, "Preview Opened");
            if (msg is 0x201 or 0x202) return 0;
            return DefSubclassProc(h, msg, wp, lp);
        }
        CanvasProc proc = Record;
        if (!SetWindowSubclass(canvas, proc, 1, 0)) throw new Exception("测试区域创建失败");
        try
        {
            var b = Bounds(target.Handle);
            var r = Bounds(canvas);
            int X(int x) => (x-b.Left)*1000/(b.Width-1);
            int Y(int y) => (y-b.Top)*1000/(b.Height-1);
            var first = new Step("point", Text:"打开预览", X:X(r.Center.X), Y:Y(r.Center.Y))
                { Purpose = "open", Region = [X(r.Left),Y(r.Top),X(r.Right),Y(r.Bottom)] };
            var agent = new Agent(new MissProbe(first, hits), _ => { }, true) { VisualFirst = true };
            try { await agent.Run(target, "打开预览", ct); throw new Exception("未限制点击次数"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("三个不同落点")) { }
            if (hits.Count != 3 || hits.Distinct().Count() != 3 || agent.Count != 3 ||
                hits.Any(p => p.X < 2 || p.Y < 2 || p.X >= r.Width - 2 || p.Y >= r.Height - 2))
                throw new Exception("未在同一区域内更换实际落点");
            hits.Clear();
            acceptLeft = true;
            var recovered = new Agent(new MissProbe(first, hits, true), _ => { }, true) { VisualFirst = true };
            await recovered.Run(target, "打开预览", ct);
            if (recovered.Count != 3 || hits.Count != 3 || Title(canvas) != "Preview Opened")
                throw new Exception("未在更换落点后完成操作");
            if (PointAttempts.Eligible(first with { Text = "添加收藏" }) ||
                PointAttempts.Eligible(first with { Chat = "send" }) || PointAttempts.Eligible(first with { Text = "付款" }))
                throw new Exception("误允许重试副作用操作");
            var snap = await Task.Run(() => Desktop.Inspect(target, ct, true), ct);
            var trial = new PointAttempts(target, snap, first, "", "same");
            var frame = snap.LocalFrame!;
            var changed = frame with { Pixels = frame.Pixels.Select(x => (byte)(255-x)).ToArray() };
            if (trial.Observe(target, snap with { LocalFrame = changed }, "same").CanRetry ||
                trial.Observe(target, snap, "same").CanRetry)
                throw new Exception("目标变化后不应再试");
            var other = new PointAttempts(target, snap, first, "", "same");
            var refreshed = frame with { Pixels = frame.Pixels.ToArray() };
            for (int i = refreshed.Pixels.Length * 9 / 10; i < refreshed.Pixels.Length; i++)
                refreshed.Pixels[i] = (byte)(255 - refreshed.Pixels[i]);
            var recent = snap with { LocalFrame = refreshed };
            if (other.Observe(target, recent, "updated").CanRetry || !other.Observe(target, recent, "updated").CanRetry)
                throw new Exception("背景刷新后没有等待目标稳定");
            hits.Clear();
            acceptLeft = false;
            simulateDelay = true;
            SetWindowTextW(canvas, "Preview");
            var slow = new Agent(new DelayedProbe(first, canvas), _ => { }, true) { VisualFirst = true };
            await slow.Run(target, "打开预览", ct);
            if (delayed?.IsCompletedSuccessfully != true || slow.Count != 1 || hits.Count != 1 || slow.ModelCalls < 3)
                throw new Exception("延迟响应时提前停止或重复点击");
        }
        finally { RemoveWindowSubclass(canvas, proc, 1); }
    }

    // A real native toolbar inside a throwaway window. Its buttons only
    // notify this test process. Only --system-drag-test moves the primary pointer.
    internal static int AimTest(Application app, bool system = false)
    {
        var window = new Window
        {
            Title = "本地落点测试",
            Width = 460,
            Height = 240,
            Content = new System.Windows.Controls.Grid(),
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var hits = new List<nint>();
        nint Record(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
        {
            if (msg == 0x111 && lp != 0 && (wp >> 16) == 0) hits.Add(lp);
            return 0;
        }
        window.Loaded += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            var pointer = new PointerWindow();
            int result = 1;
            try
            {
                using var timeout = new CancellationTokenSource(40000);
                var ct = timeout.Token;
                var h = new WindowInteropHelper(window).Handle;
                var target = new Target(h, Environment.ProcessId, "TestToolbar", window.Title);
                HwndSource.FromHwnd(h).AddHook(Record);
                var left = CreateWindowExW(0, "BUTTON", "收藏", 0x50000000, 140, 80, 38, 38, h, 301, 0, 0);
                var right = CreateWindowExW(0, "BUTTON", "表情", 0x50000000, 190, 80, 38, 38, h, 302, 0, 0);
                if (left == 0 || right == 0) throw new Exception("无法创建测试按钮");
                await FocusTest(target, ct);
                if (system)
                {
                    await CheckDrag(target, pointer, ct, true);
                    File.WriteAllText("system-drag-test.txt", "ok=True heldDuringMoves=True releaseOnCancel=True primaryRestored=True");
                    result = 0;
                    return;
                }
                var box = Bounds(h);
                var button = new VisualButton("表情", Bounds(right));
                var neighbor = new VisualButton("收藏", Bounds(left));
                var view = new Snapshot(box, []) { Buttons = [neighbor, button] };
                var center = button.Rect.Center;
                Step Offset(int dx, int dy) => new("point", Text: "打开表情面板", Chat: "compose",
                    X: (int)Math.Round((center.X + dx - box.Left) * 1000.0 / (box.Width - 1)),
                    Y: (int)Math.Round((center.Y + dy - box.Top) * 1000.0 / (box.Height - 1)));
                var wrong = Offset(-27, -27);
                if (VisualButton.Resolve(view, Offset(-50, 0)).Button != button ||
                    VisualButton.Resolve(view, Offset(-130, 0)).Button != null ||
                    VisualButton.Resolve(view with { Buttons = [button, neighbor with { Name = "表情" }] }, wrong).Button != null)
                    throw new Exception("相邻或同名按钮校验失败");
                var aim = VisualButton.Resolve(view, wrong);
                var p = WindowImage.PointFor(box, aim);
                if (p != center || aim.Button != button) throw new Exception("未对准中心");
                var primary = Pointer();
                await pointer.Move(p, box, ct);
                var tip = pointer.PointToScreen(pointer.ArrowTip());
                if (Math.Abs(tip.X - p.X) > 1 || Math.Abs(tip.Y - p.Y) > 1)
                    throw new Exception("指针与点击不同步");
                pointer.Hide();
                var step = Offset(0, 0) with { Text = "右侧图标", Chat = "" };
                var stale = new Agent(new PointProbe(step, true), _ => { }, true) { VisualFirst = true };
                try { await stale.Run(target, "点击右侧图标", ct); throw new Exception("没有拦截失效坐标"); }
                catch (TargetUnavailableException ex) when (ex.Message.Contains("画面已变化")) { }
                if (stale.Count != 0 || stale.Progress != "" || hits.Count != 0)
                    throw new Exception("失效坐标被记录为已尝试点击");
                var direct = new Agent(new PointProbe(step, false), _ => { }, true) { VisualFirst = true };
                await direct.Run(target, "点击右侧图标", ct);
                if (direct.ModelCalls != 1 || direct.VisualRounds != 1 || direct.Count != 1)
                    throw new Exception("首轮视觉直达失败");
                await Task.Delay(220, ct);
                if (hits.Count != 1 || hits[0] != right) throw new Exception("目标未收到单次点击");
                await CheckDrag(target, pointer, ct);
                pointer.Hide();
                await CheckMisses(target, ct);
                if (Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages.Any(l => l.LanguageTag.StartsWith("zh")))
                    await CheckLabelAim(ct);
                File.WriteAllText("aim-test.txt", $"ok=True centerError=0 tipErrorMax=1 hits=1 adjacentHits=0 visualFirst=True staleBlocked=True drag=True releaseOnCancel=True distinctAttempts=3 thirdSucceeded=True fourthBlocked=True changedBlocked=True backgroundRecovered=True delayed3700msHits=1 primaryUnchanged={primary == Pointer()}");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText(system ? "system-drag-test.txt" : "aim-test.txt", ex.ToString()); }
            finally { pointer.Close(); app.Shutdown(result); }
        };
        return app.Run(window);
    }
}
