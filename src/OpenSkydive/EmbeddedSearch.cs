using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed partial class Agent
{
    sealed class QueryMismatchException() : TargetUnavailableException(
        UiLang.Pick("未确认查询词，未提交。", "Could not verify the search term. Nothing submitted."));

    internal static bool QueryMatches(string goal, Step action, bool desktopSearch, string? previous = null)
    {
        var text = action.Text;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (goal.Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
        if (!desktopSearch) return false;
        static string Compact(string s) => string.Concat(s.Where(c => !" -—:：·".Contains(c)));
        var terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms is { Length: >= 1 and <= 6 } && terms.All(t => goal.Contains(t, StringComparison.OrdinalIgnoreCase))) return true;
        var query = Compact(text);
        if (query.Length >= 2 && Compact(goal).Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        // Only try a translated title for a known object after searching its
        // original name. A label from the page alone cannot authorize a query.
        return action.Op == "search" && action.Mention is { Length: >= 2 and <= 80 } mention &&
            goal.Contains(mention, StringComparison.OrdinalIgnoreCase) &&
            previous != null && Compact(previous).Equals(Compact(mention), StringComparison.OrdinalIgnoreCase) &&
            text.Length <= 96 && query.Length >= 2 && !text.Contains("://") && !text.Contains('@') &&
            !IsSensitive(text) && text.All(c => char.IsLetterOrDigit(c) || " .-+&'’():：".Contains(c));
    }

    async Task WriteQuery(Target target, LegacyTarget field, string query, string id, bool submit, CancellationToken ct)
    {
        async Task<string?> Current() => await Read(() => LegacyCheck.ReadQuery(target, field, ct), ct);
        string? before = null;
        // Input focus can settle after pointer-up. Only observations are
        // retried. Never replay a write or submit after an ambiguous result.
        foreach (var delay in new[] { 0, 45, 90, 180, 260 })
        {
            if (delay > 0) await Task.Delay(delay, ct);
            if ((before = await Current()) != null) break;
        }
        if (before == null)
            throw new FocusPendingException();
        if (before != query)
        {
            if (before.Length > 0)
            {
                target.Guard(ct);
                Key("ctrl+a");
                await Task.Delay(65, ct);
                if (await Current() != before)
                    throw new TargetUnavailableException(UiLang.Pick("搜索框已变化，重新观察。", "Search field changed. Rechecking."));
            }
            target.Guard(ct);
            writesStarted++;
            Text(query);
            DidWrite = true;
        }
        foreach (var delay in new[] { 0, 45, 90, 180, 260, 400 })
        {
            if (delay > 0) await Task.Delay(delay, ct);
            if (await Current() != query) continue;
            target.Guard(ct);
            written[id] = query;
            if (submit) Key("enter");
            return;
        }
        throw new InvalidOperationException(UiLang.Pick("未能回读完整搜索词，未提交。", "Could not verify the query. Nothing submitted."));
    }
}
