using System.Text.RegularExpressions;
using System.Windows.Automation;
using static OpenSkydive.Native;

namespace OpenSkydive;

// A local start/stop pair on one accessible button. Never repeat a coordinate,
// toggle blindly, or wait for another inference while the action is active.
internal static class TimedControl
{
    internal static int? Seconds(string goal)
    {
        var hits = Regex.Matches(goal, @"(?<![\d.负零一二三四五六七八九十百-])(\d{1,2}|[一二两三四五六七八九十]|\b(?:" + UiLang.CardinalWords + @")\b)\s*(?:秒钟?|seconds?\b)", RegexOptions.IgnoreCase);
        if (hits.Count != 1) return null;
        var value = hits[0].Groups[1].Value;
        var seconds = int.TryParse(value, out var n) ? n : UiLang.Cardinal(value) ?? "零一二三四五六七八九十".IndexOf(value.Replace('两', '二'));
        return seconds is >= 1 and <= 60 ? seconds : null;
    }

    internal static string? StopLabel(ControlRef c)
    {
        if (c.Role != "Button" || c.Editable) return null;
        if (c.Name.StartsWith("开始", StringComparison.Ordinal)) return "停止" + c.Name[2..];
        if (c.Name.Equals("Start", StringComparison.OrdinalIgnoreCase) ||
            c.Name.StartsWith("Start ", StringComparison.OrdinalIgnoreCase)) return "Stop" + c.Name[5..];
        return null;
    }

    internal static async Task Run(Target target, ControlRef button, int seconds, PointerWindow pointer,
        Action<string> status, Action dispatched, CancellationToken ct)
    {
        var stop = StopLabel(button) ?? throw new InvalidOperationException("未找到可核验的开始按钮，未操作。");
        var point = await ControlReader.Locate(target, button, ct);
        await pointer.Move(point, Bounds(target.Handle), ct);
        var element = button.Element;
        bool Matches(string name)
        {
            var state = element.Current;
            return Pid(target.Handle) == target.Pid && state.ProcessId == target.Pid &&
                state.IsEnabled && !state.IsPassword && state.ControlType == ControlType.Button &&
                state.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase);
        }
        async Task<bool> WaitState(string name)
        {
            var until = Environment.TickCount64 + 3000;
            do
            {
                if (await Task.Run(() => Matches(name)).WaitAsync(TimeSpan.FromSeconds(1))) return true;
                await Task.Delay(35);
            } while (Environment.TickCount64 < until);
            return false;
        }
        status(UiLang.Pick($"{button.Name} · {seconds} 秒", $"{button.Name} · {seconds} s"));
        bool started = false;
        try
        {
            await PointerWindow.DispatchOnce(target, commit =>
            {
                if (!Matches(button.Name) || !element.TryGetCurrentPattern(InvokePattern.Pattern, out _))
                    throw new InvalidOperationException("开始按钮已变化或不能独立调用，未操作。");
                Desktop.ActAt(target, button, point, () => { commit(); started = true; }, ct);
            }, TimeSpan.FromSeconds(3), ct);
        }
        finally
        {
            if (started)
            {
                dispatched();
                try
                {
                    if (!await WaitState(stop)) throw new InvalidOperationException();
                    try { await Task.Delay(TimeSpan.FromSeconds(seconds), ct); }
                    catch (OperationCanceledException) { /* end this interval early */ }
                    // Even on cancellation, only release the exact control we started.
                    await Task.Run(() =>
                    {
                        if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke) || !Matches(stop))
                            throw new InvalidOperationException();
                        ((InvokePattern)invoke).Invoke();
                    }).WaitAsync(TimeSpan.FromSeconds(2));
                    dispatched();
                    if (!await WaitState(button.Name)) throw new InvalidOperationException();
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"未确认「{stop}」成功，请立即检查应用状态。", ex);
                }
            }
        }
        ct.ThrowIfCancellationRequested();
    }
}
