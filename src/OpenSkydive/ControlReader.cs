using static OpenSkydive.Native;

namespace OpenSkydive;

// A provider can block inside FindAll. Never schedule another full walk for
// that window in this task, or accept the result after we have switched modes.
internal sealed class ControlReader
{
    readonly HashSet<(nint Handle, int Pid)> slow = [];
    readonly HashSet<(nint Handle, int Pid)> legacy = [];
    readonly HashSet<(nint Handle, int Pid)> classified = [];
    internal Func<Target, CancellationToken, Snapshot> Inspect { get; init; } =
        (target, token) => Desktop.Inspect(target, token);
    internal TimeSpan Budget { get; init; } = TimeSpan.FromMilliseconds(1200);

    internal bool UsesImages(Target target) => slow.Contains((target.Handle, target.Pid)) || UsesLegacy(target);
    internal bool UsesLegacy(Target target) => legacy.Contains((target.Handle, target.Pid));

    internal async Task<Snapshot> Observe(Target target, bool autoVision, Action<string> status, CancellationToken ct)
    {
        var key = (target.Handle, target.Pid);
        if (!UsesImages(target))
        {
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = pending.Token;
            try
            {
                var classify = autoVision && classified.Add(key);
                var budget = autoVision && target.Process.ToLowerInvariant() is not ("msedge" or "chrome" or "firefox" or "brave")
                    ? Budget : TimeSpan.FromSeconds(3);
                var result = await Task.Run(() =>
                    classify && LegacyCheck.Candidate(target, token) ? null : Inspect(target, token), token)
                    .WaitAsync(budget, ct);
                if (result != null) return result;
                legacy.Add(key);
                status("检测到自绘面板，直接检查窗口画面");
            }
            catch (TimeoutException)
            {
                pending.Cancel();
                target.Guard(ct);
                if (!autoVision) throw new InvalidOperationException("读取窗口控件超时。自动视觉已关闭，未发送截图。");
                slow.Add((target.Handle, target.Pid));
                status("读取控件超时，改用目标窗口画面");
            }
        }
        target.Guard(ct);
        ControlRef? editor = null;
        try
        {
            editor = await Task.Run(() => Desktop.FocusedEditor(target, ct), ct)
                .WaitAsync(TimeSpan.FromMilliseconds(200), ct);
        }
        catch (Exception ex) when (ex is TimeoutException or System.Windows.Automation.ElementNotAvailableException)
        {
            // Only a positively identified editor can be used for typing.
        }
        target.Guard(ct);
        return new Snapshot(Bounds(target.Handle), editor == null ? [] : [editor]);
    }

    internal static async Task<Pt> Locate(Target target, ControlRef item, CancellationToken ct)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = pending.Token;
        try
        {
            return await Task.Run(() => Desktop.Locate(target, item, token), token)
                .WaitAsync(TimeSpan.FromSeconds(2), ct);
        }
        catch (TimeoutException)
        {
            pending.Cancel();
            target.Guard(ct);
            throw new BeforeClickTimeout("查找控件落点超时，尚未点击。");
        }
    }

    internal async Task<int> Verify(Target target, CancellationToken ct, List<VisualButton>? buttons = null)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = pending.Token;
        bool native = UsesLegacy(target);
        try
        {
            var nodes = await Task.Run(() =>
            {
                if (native || LegacyCheck.Candidate(target, token)) return LegacyCheck.Verify(target, token, buttons);
                Desktop.CheckImagePermission(target, token);
                return 0;
            }, token).WaitAsync(TimeSpan.FromMilliseconds(2200), ct);
            if (nodes > 0) legacy.Add((target.Handle, target.Pid));
            return nodes;
        }
        catch (TimeoutException)
        {
            pending.Cancel();
            throw new InvalidOperationException("无法及时检查密码框，未发送截图。");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            throw new InvalidOperationException("读取窗口保护状态失败，未发送截图。");
        }
    }

    internal async Task<Snapshot> WithImage(Target target, Snapshot view, CancellationToken ct, bool detail = false)
    {
        List<VisualButton> buttons = [];
        await Verify(target, ct, buttons);
        target.Guard(ct);
        try
        {
            var image = await Task.Run(() => WindowImage.Capture(target, view.Bounds, ct, detail), ct)
                .WaitAsync(TimeSpan.FromSeconds(4), ct);
            return view with { Image = image, Buttons = buttons };
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("目标窗口画面读取超时，未发送截图。");
        }
    }
}
