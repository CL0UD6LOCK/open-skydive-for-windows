namespace OpenSkydive;

// Navigation attempts live only for one unchanged view. A new frame,
// opened menu or different target invalidates earlier locations.
internal sealed class InputTrials
{
    readonly Dictionary<string, int> attempts = [];
    (nint Window, Uri? Location, string Signature, FrameWatch.Sample? Frame)? baseline;
    string? pending;
    int refusals;

    static string? Method(Step step, Snapshot view)
    {
        if (step.Op == "key" && step.Key.ToLowerInvariant() is "menu" or "pageup" or "pagedown")
            return step.Key.ToLowerInvariant();
        if (step.Op is not ("rightClick" or "scroll" or "hover")) return null;
        var area = step.Id > 0 ? view.Get(step.Id).Rect.ToString() : $"{step.X / 50},{step.Y / 50}";
        return $"{step.Op}:{step.Direction}:{area}";
    }

    void Reset()
    {
        attempts.Clear();
        baseline = null;
        pending = null;
        refusals = 0;
    }

    internal void Sent(Target target, Snapshot view, string signature, Step step)
    {
        pending = Method(step, view);
        if (pending == null) { Reset(); return; }
        baseline = (target.Handle, view.Location, signature, view.LocalFrame);
        attempts[pending] = attempts.GetValueOrDefault(pending) + 1;
    }

    internal void Observe(Target target, Snapshot view, string signature, List<string> history)
    {
        if (baseline is not { } prior) return;
        if (view.InMenu || prior.Window != target.Handle || prior.Location != view.Location || prior.Signature != signature)
        {
            Reset();
            return;
        }
        if (pending == null) return;
        history.Add("上次操作后控件和焦点未变。先核对画面是否有实际进展；若没有，考虑改用另一可见区域、菜单或键盘，勿重复同一无效操作。");
        pending = null;
    }

    internal bool Blocked(Step step, Snapshot view)
    {
        if (baseline == null) return false;
        if (baseline.Value.Frame is { } prior && view.LocalFrame is { } current && prior.Differs(current, null, true))
        {
            Reset();
            return false;
        }
        var method = Method(step, view);
        if (method == null) return false;
        if (attempts.Values.Sum() >= 4 || refusals >= 2)
            throw new InvalidOperationException("已尝试导航，但仍未观察到变化，已停止重复操作。");
        if (attempts.GetValueOrDefault(method) < (step.Op == "scroll" ? 2 : 1)) return false;
        refusals++;
        return true;
    }
}
