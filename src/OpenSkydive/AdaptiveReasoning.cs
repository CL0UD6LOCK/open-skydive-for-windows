using System.Text.RegularExpressions;

namespace OpenSkydive;

internal enum Thinking { Fast, Low, High, Max }

// Pick a budget per observation. A difficult plan must not turn every subsequent
// click into a reasoning request, or change the rate of a local control loop.
internal static class AdaptiveReasoning
{
    internal static Thinking Route(string goal, int fragmentCount, bool revised)
    {
        // Quoted text, including instructions being typed, isn't a workflow.
        var task = Regex.Replace(goal, "“[^”]*”|「[^」]*」|\"[^\"]*\"", "…");
        if (task.Length != goal.Length) fragmentCount = WorkPhase.Fragments(task).Length;
        if (fragmentCount > 1 || Regex.IsMatch(task, @"并且|并将|并把|之后|完成后|再把|再将|同时|\b(?:and then|afterwards|before|after|next)\b", RegexOptions.IgnoreCase))
            return Thinking.High;
        if (revised || task.Length > 80) return Thinking.Low;
        return Thinking.Fast;
    }

    internal static Thinking Turn(Snapshot view) =>
        view.ReasoningRetries > 0 ? Step(view) : Thinking.Fast;

    internal static Thinking Step(Snapshot view, bool visualRecovery = false)
    {
        if (view.TimeCritical) return Thinking.Fast;
        // A changed target or stale proposal is usually resolved by fresh
        // evidence. Reserve deeper planning for persistent ambiguity.
        if (view.Execution is { Replans:1, Obstacle:"ChangedSurface" or "MissingControl" or
                "UnavailableTarget" or "RepeatedInput" or "AlreadySelected" or "InvalidAction" } or
            { Reassessment:not null }) return Thinking.Fast;
        var misses = view.ReasoningRetries;
        if (view.Feedback is { CanRetry: true } feedback)
            misses = Math.Max(misses, feedback.Tried.Length);
        if (misses >= 2) return Thinking.Max;
        if (misses > 0 || visualRecovery || view.Interaction is { DesiredStateReached: false })
            return Thinking.High;
        if (view.Image != null && !view.Items.Any(c => c.Editable ||
            !string.IsNullOrWhiteSpace(c.Name) && c.Role is not ("Custom" or "Pane" or "Image")))
            return Thinking.Low;
        return Thinking.Fast;
    }
}
