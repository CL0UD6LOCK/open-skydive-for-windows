using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed class ImageCheckTimeout() : InvalidOperationException("检查密码框超时，未发送截图。");

// A timed-out provider can still be inside FindAll. Ignore its result and
// never run another scan concurrently with it.
internal sealed class ControlReader
{
    readonly Dictionary<(nint Handle, int Pid), Task> slow = [];
    readonly HashSet<(nint Handle, int Pid)> legacy = [];
    readonly HashSet<(nint Handle, int Pid)> classified = [];
    internal Func<Target, CancellationToken, Snapshot> Inspect { get; init; } =
        (target, token) => Desktop.Inspect(target, token);
    internal TimeSpan Budget { get; init; } = TimeSpan.FromMilliseconds(1200);
    internal TimeSpan PrivacyBudget { get; init; } = TimeSpan.FromMilliseconds(2200);
    internal Action<Target, CancellationToken> CheckPrivacy { get; init; } = Desktop.CheckImagePermission;

    internal bool UsesImages(Target target) => slow.ContainsKey((target.Handle, target.Pid)) || UsesLegacy(target);
    internal void Reconsider(Target target)
    {
        var key = (target.Handle, target.Pid);
        if (slow.TryGetValue(key, out var scan) && scan.IsCompleted) slow.Remove(key);
    }
    internal bool UsesLegacy(Target target) => legacy.Contains((target.Handle, target.Pid));

    internal async Task<Snapshot> Observe(Target target, bool autoVision, Action<string> status, CancellationToken ct)
    {
        var key = (target.Handle, target.Pid);
        if (!UsesImages(target))
        {
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = pending.Token;
            Task<Snapshot?>? scan = null;
            try
            {
                var classify = autoVision && classified.Add(key);
                var budget = autoVision && target.Process.ToLowerInvariant() is not ("msedge" or "chrome" or "firefox" or "brave")
                    ? Budget : TimeSpan.FromSeconds(3);
                scan = Task.Run(() =>
                    classify && LegacyCheck.Candidate(target, token) ? null : Inspect(target, token), token);
                var result = await scan.WaitAsync(budget, ct);
                if (result != null) return result;
                legacy.Add(key);
                status(UiLang.Pick("检测到自绘面板，直接检查窗口画面", "Custom UI detected. Checking screen."));
            }
            catch (TimeoutException)
            {
                pending.Cancel();
                target.Guard(ct);
                if (!autoVision) throw new InvalidOperationException("读取窗口控件超时。自动视觉已关闭，未发送截图。");
                slow[key] = scan ?? Task.CompletedTask;
                status(UiLang.Pick("读取控件超时，改用目标窗口画面", "Control timeout. Checking target image."));
            }
        }
        target.Guard(ct);
        try
        {
            var focused = await Task.Run(() => Desktop.ActiveMenu(target, ct) ??
                    new Snapshot(Bounds(target.Handle), Desktop.FocusedEditor(target, ct) is { } field ? [field] : []), ct)
                .WaitAsync(TimeSpan.FromMilliseconds(200), ct);
            target.Guard(ct);
            return focused;
        }
        catch (Exception ex) when (ex is TimeoutException or System.Windows.Automation.ElementNotAvailableException)
        {
            // Only a positively identified editor can be used for typing.
        }
        target.Guard(ct);
        return new Snapshot(Bounds(target.Handle), []);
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

    internal async Task<int> Verify(Target target, CancellationToken ct, List<VisualButton>? buttons = null,
        Action? waitForImage = null)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = pending.Token;
        try
        {
            var scan = Task.Run(() =>
            {
                // A launcher can replace a loading panel with a new provider
                // while retaining its top-level window. Recheck each frame.
                if (LegacyCheck.Candidate(target, token, wrappersOnly: false))
                    return LegacyCheck.Verify(target, token, buttons);
                CheckPrivacy(target, token);
                return 0;
            }, token);
            int nodes;
            try { nodes = await scan.WaitAsync(PrivacyBudget, ct); }
            catch (TimeoutException) when (waitForImage != null && !scan.IsFaulted)
            {
                // No useful controls to fall back to. Keep the same protected-state
                // walk alive instead of cancelling it and starting another one.
                target.Guard(ct);
                waitForImage();
                nodes = await scan.WaitAsync(TimeSpan.FromSeconds(6), ct);
            }
            if (nodes == 0) legacy.Remove((target.Handle, target.Pid));
            return nodes;
        }
        catch (TimeoutException)
        {
            pending.Cancel();
            target.Guard(ct);
            throw new ImageCheckTimeout();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            throw new InvalidOperationException("读取窗口保护状态失败，未发送截图。");
        }
    }

    internal async Task<Snapshot> WithImage(Target target, Snapshot view, CancellationToken ct, bool detail = false,
        Action<string>? status = null)
    {
        List<VisualButton> buttons = [];
        await Verify(target, ct, buttons, view.Items.Count == 0 || UsesLegacy(target)
            ? () => status?.Invoke(UiLang.Pick("正在检查窗口中的嵌套界面…", "Checking embedded window content…"))
            : null);
        target.Guard(ct);
        try
        {
            var snapshot = await Task.Run(() => WindowImage.Capture(target, view, ct, detail), ct)
                .WaitAsync(TimeSpan.FromSeconds(4), ct);
            // A host and its embedded document may expose the very same button.
            return snapshot with { Buttons = buttons.DistinctBy(b => (b.Rect, b.Name)).ToArray() };
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("目标窗口画面读取超时，未发送截图。");
        }
    }
}
