namespace OpenSkydive;

// A model may revise its total estimate as new work becomes visible. A new
// estimate does not reset the used count or relax individual action checks.
internal sealed class ActionBudget
{
    internal int? Limit { get; private set; }
    int checkpoint;
    int lastProgress = -1;
    int reminderAt = -1;
    internal void Observe(int used, bool changed, Action? renew)
    {
        if (!changed || used <= checkpoint) return;
        checkpoint = used;
        renew?.Invoke();
    }
    // If a new observation justifies revising a depleted estimate, let the
    // planner reconsider exactly once before another physical input.
    internal bool NeedsRevision(int used, int actions, int? estimate)
    {
        if (actions <= 0 || checkpoint == 0 || checkpoint != used || reminderAt == used ||
           Limit is not int max || used + (long)actions <= max || estimate >= used + (long)actions) return false;
        reminderAt = used;
        return true;
    }
    internal void Reserve(int used, int actions, int? estimate)
    {
        if (actions == 0) return;
        if (estimate is > 0 && (Limit == null || checkpoint > lastProgress))
        {
            Limit = estimate;
            lastProgress = checkpoint;
        }
        if (Limit is int max && used + (long)actions > max)
            throw new InvalidOperationException($"下一动作会超过模型给出的 {max} 步上限，未继续。");
    }
    internal object Context(int used) => new { used, stepBudget = Limit, verifiedThrough = checkpoint };
}
