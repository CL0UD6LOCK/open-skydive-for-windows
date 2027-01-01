using System.Diagnostics;
using System.Windows.Automation;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed record WaitCondition(string? Name = null, string? Role = null, bool Focused = false,
    string? State = null, bool Gone = false)
{
    internal bool Exact { get; init; }
    internal bool Valid => Name is not { Length: > 96 } && Role is not { Length: > 32 } &&
        State is null or "On" or "Off" or "Selected" or "Unselected" or "Expanded" or "Collapsed" &&
        (!Gone || !string.IsNullOrWhiteSpace(Name) && State==null && !Focused) &&
        (Focused || !string.IsNullOrWhiteSpace(Name) || !string.IsNullOrWhiteSpace(Role));
    bool Present(Snapshot view) => view.Items.Any(c => (!Focused || c.Focused) && (State==null || c.State==State) &&
        (string.IsNullOrWhiteSpace(Role) || c.Role.Equals(Role.Trim(), StringComparison.OrdinalIgnoreCase)) &&
        (string.IsNullOrWhiteSpace(Name) || (Exact ? c.Name.Equals(Name,StringComparison.OrdinalIgnoreCase)
            : c.Name.Contains(Name.Trim(), StringComparison.OrdinalIgnoreCase))));
    internal bool Matches(Snapshot view) => Valid && !view.Loading && (Gone ?
        view.Items.Count>0 && view.Omitted==0 && view.PageCount==1 && !Present(view) : Present(view));

    internal async Task<bool> Poll(Snapshot start, Func<Task<Snapshot>> observe, long deadline, CancellationToken ct)
    {
        if (!Valid || Gone && !Present(start)) return false;
        int hits=0;
        // A switch of surface requires a fresh plan. It does not prove success.
        for (int delay = 65; Environment.TickCount64 < deadline; delay = Math.Min(320, delay + 45))
        {
            await Task.Delay((int)Math.Clamp(deadline - Environment.TickCount64, 1, delay), ct);
            if (Environment.TickCount64 >= deadline) break;
            Snapshot current;
            try { current = await observe(); }
            catch (ElementNotAvailableException) { hits=0; continue; }
            ct.ThrowIfCancellationRequested();
            if (current.Bounds != start.Bounds || current.Location != start.Location ||
                current.InMenu != start.InMenu || current.InPopup != start.InPopup) return true;
            if (!Matches(current)) hits=0;
            else if (!Gone || ++hits>=2) return true;
        }
        return false;
    }
}

internal sealed partial class Agent
{
    internal int WaitBudgetMs { get; init; } = 30000;
    long waitStarted;
    int waitCount;
    int quietWaits;
    void MadeProgress()
    {
        waitStarted = 0;
        waitCount = 0;
        quietWaits = 0;
    }

    static bool JustStarted(Target target)
    {
        if (target.Pid == Environment.ProcessId) return false;
        try
        {
            using var process = Process.GetProcessById(target.Pid);
            return DateTime.Now - process.StartTime < TimeSpan.FromSeconds(10);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    // Poll locally while the provider is loading. Idle polls spend neither an
    // action nor a model request. A visual sample is only taken when the prior
    // observation already passed the screenshot checks.
    async Task<bool> WaitForUi(Target t, Browser? browser, Snapshot start, CancellationToken ct,
        bool startup = false, int graceMs = 0, VisualChanges? changes = null, WaitCondition? until = null)
    {
        t.Guard(ct);
        long now = Environment.TickCount64;
        if (!startup && graceMs == 0)
        {
            if (waitCount++ == 0) waitStarted = now;
            if (now - waitStarted >= WaitBudgetMs || waitCount > 14)
                throw new InvalidOperationException("等待应用响应超时，已保留当前进度，未重复操作。");
        }
        var duration = startup ? 2500 : graceMs > 0 ? graceMs : start.Loading ? 6000 :
            Math.Min(6000, 900 << Math.Min(3, quietWaits));
        if (until != null) duration = Math.Max(2400, duration);
        var deadline = now + duration;
        if (waitCount > 0) deadline = Math.Min(deadline, waitStarted + WaitBudgetMs);
        var previous = start;
        var frame = start.LocalFrame;
        long stableSince = now;
        bool changed = false;
        int polls = 0;
        status(startup ? "正在等应用启动完成…" : "正在等界面响应，不会重复点击…");
        async Task<Snapshot> Observe()
        {
            t.Guard(ct);
            var snapshot = browser == null ? await Controls.Observe(t, autoVision, status, ct) :
                await Read(() => browser.Inspect(t, ct, false, false), ct);
            t.Guard(ct);
            return snapshot;
        }
        if (until != null)
        {
            var ready = await until.Poll(start, Observe, deadline, ct);
            quietWaits = ready ? 0 : quietWaits + 1;
            return ready;
        }
        if (frame != null && !startup && !start.Loading &&
            await FrameWatch.WaitForPaint(t, start, Math.Min(deadline, now + 320), ct,
                changes == null ? null : changes.Observe))
        {
            // This is a re-observation signal only. The next round still reads
            // current controls and verifies origin, focus and any click target.
            quietWaits = 0;
            return true;
        }
        while (Environment.TickCount64 < deadline)
        {
            await Task.Delay((int)Math.Clamp(deadline - Environment.TickCount64, 1, Math.Min(500, 145 + polls++ * 55)), ct);
            t.Guard(ct);
            if (Bounds(t.Handle) != start.Bounds) { quietWaits = 0; return true; }
            Snapshot current;
            try { current = await Observe(); }
            catch (ElementNotAvailableException) { changed = true; stableSince = Environment.TickCount64; continue; }
            if (current.Bounds != start.Bounds || current.Location != start.Location) { quietWaits = 0; return true; }
            bool evolving = current.Loading != previous.Loading || Signature(current) != Signature(previous);
            if (frame != null && !current.Loading)
            {
                var next = await FrameWatch.ReadLocal(t, current.Bounds, ct);
                changes?.Observe(next);
                evolving |= frame.Differs(next, null, true) || start.Feedback?.Tried.Any(p =>
                    frame.Differs(next, new Step("point", X: p[0], Y: p[1]), true)) == true;
                frame = next;
            }
            t.Guard(ct);
            previous = current;
            now = Environment.TickCount64;
            if (evolving || current.Loading)
            {
                stableSince = now;
                changed |= evolving;
            }
            else if ((startup || changed) && now - stableSince >= (startup ? 450 : 180)) break;
        }
        if (changed) quietWaits = 0;
        else if (!startup && graceMs == 0) quietWaits++;
        return changed;
    }
}
