using System.Text.RegularExpressions;

namespace OpenSkydive;

// A tool selected for its purpose is distinct from a reference to an
// existing window. Never turn "current disappeared" into "launch something".
internal static class InferredTool
{
    static bool Valid(string? label) =>
        !string.IsNullOrWhiteSpace(label) && label.Length is >= 2 and <= 64 &&
        Regex.IsMatch(label, @"^[\p{L}\p{N}][\p{L}\p{N} ._+()（）-]*\z") &&
        !label.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        !Native.IsBlocked(AppCatalog.Compact(label)) &&
        !Regex.IsMatch(AppCatalog.Compact(label),
            @"^(?:current|last|desktop|openskydive(?:\.win)?)$|unins|install|setup|update|terminal|console|script|shell|password|credential|卸载|安装程序|终端|命令提示符|密码管理",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string[] Names(Decision route, string goal)
    {
        if (!route.Inferred || route.Mode != "operate" || route.Candidate != 0 || route.CloseWindow ||
            route.FindFile != null || route.OpenLocal || route.EditImage || route.OpenOnly ||
            route.Workflow is { Length: > 0 } || route.Stages is { Length: > 0 } ||
            !string.IsNullOrWhiteSpace(route.Mention) || string.IsNullOrWhiteSpace(goal) ||
            Agent.SensitiveTurnGoal(goal) || DirectMessage.Parse(goal) != null) return [];
        var requested = new[] { route.App }.Concat((route.Aliases ?? []).Take(3)).ToArray();
        if (!requested.All(Valid)) return [];
        return requested.Concat(requested.Select(WorkspaceApps.Canonical))
            .Concat(requested.SelectMany(WorkspaceApps.KnownNames))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

public partial class MainWindow
{
    internal async Task<Target> ResolveInferred(Decision route, string goal, CancellationToken ct)
    {
        var names = InferredTool.Names(route, goal);
        if (names.Length == 0) throw new InvalidOperationException(UiLang.Pick(
            "无法安全确定所需工具。", "Could not safely identify a tool for this task."));
        var windows = Native.Windows();
        var existing = await Task.Run(() => AppCatalog.RunningProducts(windows, names, ct), ct);
        if (existing.Count != 0)
        {
            var match = WindowChoice.Choose(existing, goal, foregroundAnchor.Match(windows), previous, route.NewDocument);
            if (match == null) throw new InvalidOperationException(UiLang.Pick(
                "有多个同名窗口，无法确定操作目标。", "Multiple matching windows. Could not identify the target."));
            return await LauncherReady.Existing(match, ct);
        }
        // No title search, game library, URI, command line or raw executable.
        // Only local, validated Windows registrations may start an inferred tool.
        var app = await AppCatalog.RegisteredOption(names, ct, desktopOnly: false);
        if (app == null) throw new InvalidOperationException(UiLang.Pick(
            $"本机未找到可用的 {route.App}。", $"No installed copy of {route.App} was found."));
        ct.ThrowIfCancellationRequested();
        Inform(UiLang.Pick($"正在打开 {app.Name}…", $"Opening {app.Name}…"));
        return await app.Open(ct);
    }
}
