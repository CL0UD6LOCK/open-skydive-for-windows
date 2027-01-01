using System.Text;
using System.Text.RegularExpressions;

namespace OpenSkydive;

// All pages refer to one observation. Never reassign IDs, perform input, or
// gather another screenshot just to expose additional controls.
internal partial record Snapshot
{
    internal const int PageSize = 128;
    internal int PageNumber { get; init; } = 1;
    internal int PageCount { get; init; } = 1;
    internal int[]? UnseenPages { get; init; }

    // Rank only. These tokens cannot authorize a selection. Keep numbers
    // whole, so a request for 12 won't promote 112 or 120. Split mixed-script
    // product names, file names and identifiers at their natural boundaries.
    [GeneratedRegex(@"\p{Nd}+|[a-zA-Z]+|[\p{L}\p{M}-[a-zA-Z]]+")]
    private static partial Regex Terms();

    static IEnumerable<string> Tokens(string text)
    {
        // A provider may have truncated a label inside a surrogate pair.
        string normalized;
        try { normalized = Ascii.IsValid(text) ? text : text.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { normalized = text; }
        foreach (Match match in Terms().Matches(normalized))
        {
            var token = match.Value;
            if (token.Length > 1 || char.IsDigit(token[0])) yield return token;
        }
    }

    internal Snapshot[] Pages(string goal)
    {
        if (Items.Count <= PageSize) return [this];
        var frequency = Items.CountBy(c => c.Role).ToDictionary();
        var terms = Tokens(goal).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Ignore boilerplate repeated throughout a table. A shared column
        // label should not crowd out the unique toolbar or the current edit.
        var matches = Items.Select(c => Tokens(c.Name).Where(terms.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()).ToArray();
        var occurrences = matches.SelectMany(m => m).CountBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(k => k.Key, k => k.Value, StringComparer.OrdinalIgnoreCase);
        double Rank(int index)
        {
            var name = Items[index].Name;
            var exact = name.Length >= 2 && goal.Contains(name, StringComparison.OrdinalIgnoreCase);
            return (exact ? 2 : 0) + matches[index].Sum(t => occurrences[t] > PageSize / 2 ? 0 : 1d / occurrences[t]);
        }
        var chunks = Items.Index().OrderByDescending(p => p.Item.Focused)
            .ThenByDescending(p => Rank(p.Index))
            .ThenByDescending(p => p.Item.Editable || p.Item.Selected == true)
            .ThenBy(p => frequency[p.Item.Role]).Chunk(PageSize).ToArray();
        return chunks.Select((chunk, i) => this with
        {
            Items = chunk.OrderBy(p => p.Index).Select(p => p.Item).ToList(),
            PageNumber = i + 1, PageCount = chunks.Length
        }).ToArray();
    }

    internal object ModelControls()
    {
        if (Items.Count <= 20 && PageCount == 1 && Omitted == 0 && ScrollAreas.Count == 0)
            return Items.Select(c => c.Describe(Bounds));
        return new
        {
            columns = new[] { "id", "role", "name", "x", "y", "attributes?" },
            rows = Items.Select(c => c.Describe(Bounds, compact: true)),
            page = PageNumber, pages = PageCount, unseenPages = UnseenPages, omitted = Omitted,
            scrollAreas = ScrollAreas.Count == 0 ? null : ScrollAreas
        };
    }

    internal async Task<Plan> ReviewPages(string goal, Func<Snapshot,Task<Plan>> propose, CancellationToken ct)
    {
        var pages = Pages(goal);
        var page = pages[0];
        HashSet<int> seen = [1];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var plan = await propose(page with { UnseenPages = Enumerable.Range(1, pages.Length).Except(seen).ToArray() });
            if (plan.InspectPage is not int next)
            {
                if (pages.Length > 1 && plan.Actions?.Any(a => a is { Id: > 0 } && !page.Items.Any(c => c.Id == a.Id)) == true)
                    throw new ObserveAgain(Obstacle.MissingControl, "该编号不在当前控件页，未执行。请依据当前可见的编号重新定位。");
                return plan;
            }
            if (next < 1 || next > pages.Length || !seen.Add(next) ||
                plan.Actions is { Length: > 0 } || plan.Finish || plan.NeedVision)
                throw new ObserveAgain(Obstacle.InvalidAction, "查看其他控件页时只指定未看过的有效页码，不同时执行动作。");
            page = pages[next - 1];
        }
    }
}
