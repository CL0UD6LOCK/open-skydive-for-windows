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
    readonly SemaphoreSlim privacyScan = new(1, 1);
    internal Func<Target, CancellationToken, Snapshot> Inspect { get; init; } =
        (target, token) => Desktop.Inspect(target, token);
    internal TimeSpan Budget { get; init; } = TimeSpan.FromMilliseconds(1200);
    internal TimeSpan PrivacyBudget { get; init; } = TimeSpan.FromMilliseconds(2200);
    internal Action<Target, CancellationToken>? CheckPrivacy { get; init; }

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
                // Reading native controls is available even when the user
                // has disabled sending screenshots.
                var classify = classified.Add(key);
                var budget = autoVision && target.Process.ToLowerInvariant() is not ("msedge" or "chrome" or "firefox" or "brave")
                    ? Budget : TimeSpan.FromSeconds(3);
                scan = Task.Run(() =>
                    classify && LegacyCheck.Candidate(target, token) ? null : Inspect(target, token), token);
                var result = await scan.WaitAsync(budget, ct);
                if (result != null) return result;
                legacy.Add(key);
                status(UiLang.Pick("正在读取嵌入界面的可见控件", "Reading visible controls in the embedded view."));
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
        Snapshot? focused = null;
        try
        {
            focused = await Task.Run(() => Desktop.ActiveMenu(target, ct) ??
                    new Snapshot(Bounds(target.Handle), Desktop.FocusedEditor(target, ct) is { } field ? [field] : []), ct)
                .WaitAsync(TimeSpan.FromMilliseconds(200), ct);
            target.Guard(ct);
            if (focused.InMenu || !UsesLegacy(target)) return focused;
        }
        catch (Exception ex) when (ex is TimeoutException or System.Windows.Automation.ElementNotAvailableException)
        {
            // Only a positively identified editor can be used for typing.
        }
        target.Guard(ct);
        if (UsesLegacy(target))
        {
            using var pass = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = pass.Token;
            var bounds = Bounds(target.Handle);
            try
            {
                var items = await Task.Run(() => LegacyCheck.ReadVisible(target, token, 1500), token)
                    .WaitAsync(TimeSpan.FromMilliseconds(2800), ct);
                target.Guard(ct);
                if (Bounds(target.Handle) == bounds && items.Count > 0)
                {
                    // Keep search results visible while the editor retains
                    // focus. Keep its search semantics if UIA omitted the label.
                    if (focused?.Bounds == bounds && focused.Items.FirstOrDefault() is { } field)
                    {
                        var overlapping = items.Where(c => c.Role == "Input" && c.Rect.Contains(field.Rect.Center)).ToArray();
                        if (overlapping is [{ SearchField: true }] && field.Role == "Edit")
                            field = field with { SearchField = true };
                        items.RemoveAll(c => overlapping.Contains(c));
                        items.Insert(0, field);
                        for (var i = 0; i < items.Count; i++) items[i] = items[i] with { Id = i + 1 };
                    }
                    return new Snapshot(bounds, items);
                }
            }
            catch (Exception ex) when (ex is TimeoutException or System.Runtime.InteropServices.COMException or
                System.Windows.Automation.ElementNotAvailableException)
            {
                pass.Cancel();
                target.Guard(ct);
            }
        }
        var current = Bounds(target.Handle);
        return focused?.Bounds == current ? focused : new Snapshot(current, []);
    }

    internal static async Task<Pt> Locate(Target target, ControlRef item, CancellationToken ct)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = pending.Token;
        try
        {
            return await Task.Run(async () =>
            {
                // UIA can report a control before DWM finishes raising its
                // window. Retry only the hit test, never the click or send.
                for (int attempt=0;;attempt++)
                {
                    try { return Desktop.Locate(target,item,token); }
                    catch (ObscuredTargetException) when (attempt<2 && item.Menu==null)
                    {
                        await Task.Delay(attempt==0 ? 85 : 165,token);
                        target.Guard(token);
                    }
                }
            },token).WaitAsync(TimeSpan.FromSeconds(2),ct);
        }
        catch (TimeoutException)
        {
            pending.Cancel();
            target.Guard(ct);
            throw new BeforeClickTimeout("查找控件落点超时，尚未点击。");
        }
    }

    internal async Task<int> Verify(Target target, CancellationToken ct, List<VisualButton>? buttons = null,
        Action? waitForImage = null, List<Box>? masks = null)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = pending.Token;
        var projected = false;
        try
        {
            var scan = Task.Run(async () =>
            {
                // A native call can outlive cancellation. Serialize across
                // retries but never share a previous frame's permissions.
                await privacyScan.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (LegacyCheck.Candidate(target, token, wrappersOnly: false))
                    {
                        Volatile.Write(ref projected, true);
                        return LegacyCheck.Verify(target, token, buttons, masks);
                    }
                    if (CheckPrivacy != null) CheckPrivacy(target, token);
                    else Desktop.CheckImagePermission(target, token, masks);
                    token.ThrowIfCancellationRequested();
                    return 0;
                }
                finally { privacyScan.Release(); }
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
            else if (slow.ContainsKey((target.Handle, target.Pid))) legacy.Add((target.Handle, target.Pid));
            return nodes;
        }
        catch (TimeoutException)
        {
            pending.Cancel();
            target.Guard(ct);
            if (Volatile.Read(ref projected) && slow.ContainsKey((target.Handle, target.Pid)))
                legacy.Add((target.Handle, target.Pid));
            throw new ImageCheckTimeout();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            throw new InvalidOperationException("读取窗口保护状态失败，未发送截图。");
        }
    }

    internal async Task<Snapshot> WithImage(Target target, Snapshot view, CancellationToken ct, bool detail = false,
        Action<string>? status = null, bool extendCheck = true, bool labels = false)
    {
        List<VisualButton> buttons = [];
        List<Box> masks = [];
        // A retry needs every protection flag but no optional button metadata.
        await Verify(target, ct, extendCheck ? buttons : null, extendCheck && (view.Items.Count == 0 || UsesLegacy(target))
            ? () => status?.Invoke(UiLang.Pick("正在检查窗口中的嵌套界面…", "Checking embedded window content…"))
            : null, masks);
        view = view with { Masks = masks };
        target.Guard(ct);
        try
        {
            var snapshot = await Task.Run(() => WindowImage.Capture(target, view, ct, detail, labels), ct)
                .WaitAsync(TimeSpan.FromSeconds(4), ct);
            // A host and its embedded document may expose the very same button.
            return snapshot with { ControlsOnly = false, Buttons = buttons.DistinctBy(b => (b.Rect, b.Name)).ToArray() };
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("目标窗口画面读取超时，未发送截图。");
        }
    }
}
