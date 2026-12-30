namespace OpenSkydive;

// A plan's length is a forecast. Only observed changes renew the timeout.
// A local input program is different: its own batch must be explicitly bounded.
internal sealed class ActionBudget
{
    internal int? Estimate { get; private set; }
    int checkpoint;
    bool reviewed;
    readonly HashSet<int> scenes = [];
    int stagnant;

    internal void Observe(int used, bool changed, Action? renew)
    {
        if (!changed || used <= checkpoint) return;
        checkpoint = used;
        renew?.Invoke();
    }

    internal bool TrackScene(int scene, int used, bool acting, Action? renew)
    {
        bool advanced = scenes.Add(scene);
        if (advanced) stagnant = 0;
        else if (acting && ++stagnant > 8)
            throw new InvalidOperationException(UiLang.Pick("多轮观察没有新进展，已停止重复操作。",
                "No new progress after repeated observations. Stopped repeating actions."));
        Observe(used, advanced && scenes.Count > 1, renew);
        return advanced;
    }

    internal void Forecast(int? estimate)
    {
        if (estimate is > 0) Estimate = Math.Max(Estimate ?? 0, estimate.Value);
    }

    // One optional completion check, never a second planning call per action
    // when the original forecast is stale.
    internal bool ReviewDue(int used)
    {
        if (reviewed || Estimate is not int total || used < total) return false;
        reviewed = true;
        return true;
    }

    internal static int LocalBatch(int used, int actions, int? authorizedTotal) =>
        authorizedTotal is int total && total > used ? Math.Min(actions, total - used) : 0;

    internal object Context(int used) => new { used, estimatedTotal = Estimate, verifiedThrough = checkpoint,
        nextStep = used + 1 };
}
