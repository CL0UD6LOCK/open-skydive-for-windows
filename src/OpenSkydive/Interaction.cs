namespace OpenSkydive;

// Preserve evidence across a wait, even if the provider renumbers controls
// when a row receives focus. Never infer activation from selection alone.
internal sealed record InteractionResult(string Action, string? Purpose, string Target, string? Owner,
    int? CurrentId, string? Before, string? After, string? CurrentName, bool SelectionOnly, bool OtherChanges,
    bool? DesiredStateReached);

internal sealed class Interaction(Step step, ControlRef original, Snapshot before)
{
    // Selecting one row usually deselects another. That alone doesn't mean
    // the application navigated to new content.
    static string? EffectState(ControlRef i) =>
        i.CanActivate && i.State is "Selected" or "Unselected" ? null : i.State;
    static string[] Surroundings(Snapshot view, ControlRef? target) => view.Items
        .Where(i => i != target).Select(i => $"{i.Role}|{i.Name}|{i.Owner}|{i.Function}|{EffectState(i)}|{i.Rect}")
        .Order(StringComparer.Ordinal).ToArray();
    readonly string[] surroundings = Surroundings(before, original);

    internal InteractionResult Compare(Snapshot view)
    {
        var matches = view.Items.Where(i => i.Role == original.Role && i.Rect.Contains(original.Rect.Center) &&
            i.ProviderId == original.ProviderId && (i.Owner == null || original.Owner == null || i.Owner == original.Owner)).ToArray();
        var current = matches.Length == 1 ? matches[0] : null;
        bool otherChanges = !surroundings.SequenceEqual(Surroundings(view, current));
        bool selectionOnly = current is { CanActivate: true } && current.Name == original.Name &&
            (current.Focused || current.State == "Selected") && !otherChanges;
        bool? reached = step.Purpose is "on" or "off" && current?.State is "On" or "Off"
            ? current.State.Equals(step.Purpose, StringComparison.OrdinalIgnoreCase) : null;
        return new(step.Op, step.Purpose, original.Name, original.Owner, current?.Id, original.State,
            current?.State, current?.Name, selectionOnly, otherChanges, reached);
    }
}
