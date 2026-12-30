using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed partial class Agent
{
    // Only a verified minimize may leave our bound window in the background.
    // Other focus changes retain the usual stop-on-user-takeover behavior.
    Target? minimized;
    Target? followFrom;
    long followUntil;
    internal bool ExpectedFocusChange => Switching ||
        followUntil > Environment.TickCount64 && followFrom is { } parent &&
            popups.PendingOwnedDialog(GetForegroundWindow(), parent) ||
        minimized is { } t &&
        Pid(t.Handle) == t.Pid && IsIconic(t.Handle);

    internal async Task<string> SetWindowState(Target target, string op, CancellationToken ct)
    {
        const int SW_MINIMIZE = 6, SW_RESTORE = 9;
        var hwnd = target.Handle;
        ct.ThrowIfCancellationRequested();
        if (Pid(hwnd) != target.Pid || op is not ("maximize" or "minimize" or "restore"))
            throw new InvalidOperationException("无法核实要调整的窗口。");
        if (minimized == target && IsIconic(hwnd))
        {
            if (op == "minimize") return UiLang.Pick("窗口已最小化", "Window minimized");
            Switching = true;
            try
            {
                await target.Activate(ct);
                minimized = null;
                Count++;
                Dispatched.Add("已重新激活原窗口");
            }
            finally { Switching = false; }
        }
        target.Guard(ct);
        if (op == "maximize")
        {
            await MaximizeWindow(target, ct);
            return UiLang.Pick("窗口已最大化", "Window maximized");
        }
        var hide = op == "minimize";
        if (!hide && !IsZoomed(hwnd)) return UiLang.Pick("窗口已是普通大小", "Window already restored");
        var result = hide ? UiLang.Pick("窗口已最小化", "Window minimized") : UiLang.Pick("窗口已还原", "Window restored");
        Switching = hide;
        try
        {
            if (!ShowWindowAsync(hwnd, hide ? SW_MINIMIZE : SW_RESTORE))
                throw new InvalidOperationException("窗口未接受状态调整。");
            Count++;
            Dispatched.Add(hide ? "已请求最小化窗口" : "已请求还原窗口");
            for (int n = 0, stable = 0; n < 32; n++)
            {
                await Task.Delay(50, ct);
                if (Pid(hwnd) != target.Pid) throw new InvalidOperationException("目标窗口已关闭。");
                if (!hide) target.Guard(ct);
                bool observed = hide ? IsIconic(hwnd) : !IsIconic(hwnd) && !IsZoomed(hwnd);
                stable = observed ? stable + 1 : 0;
                if (stable < 3) continue;
                minimized = hide ? target : null;
                MadeProgress();
                return result;
            }
            throw new InvalidOperationException("窗口状态未达到预期，未继续操作。");
        }
        finally { Switching = false; }
    }
}
