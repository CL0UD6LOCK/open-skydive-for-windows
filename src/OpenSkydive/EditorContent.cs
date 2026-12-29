using System.Windows.Automation;
using System.Windows.Automation.Text;
using static OpenSkydive.Native;

namespace OpenSkydive;

// This observation belongs only to the current focused control and input
// attempt. Never infer emptiness from a prompt's wording or accessible name.
internal sealed record EditorContent(string? Value, string? Decoration = null)
{
    internal static string? Raw(ControlRef field)
    {
        var e = field.Element;
        if (!field.Editable || e.Current.IsPassword || !e.Current.IsEnabled) return null;
        var value = e.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
            ? ((ValuePattern)pattern).Current.Value : Desktop.ReadText(field);
        return value?.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    internal static string? Text(ControlRef field) => Raw(field)?.TrimEnd('\n', '\u200b');

    internal bool Cleared(ControlRef field, string sent)
    {
        var raw = Raw(field);
        if (raw == null) return false;
        var value = raw.TrimEnd('\n', '\u200b');
        return value.Trim().Length == 0 || raw == Decoration && value != sent;
    }

    // Some providers include a generated text node before an empty paragraph.
    // The same shape is possible for real text followed by a line break, so
    // this only decides whether to probe. It cannot authorize typing.
    internal static TextPatternRange? Candidate(ControlRef field, string raw)
    {
        if (raw.Length is < 2 or > 512 || raw[^1] != '\n' || raw[..^1].Contains('\n') ||
            !field.Element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
        var tp = (TextPattern)pattern;
        if (tp.SupportedTextSelection == SupportedTextSelection.None ||
            tp.DocumentRange.GetText(513).Replace("\r\n", "\n").Replace('\r', '\n') != raw) return null;
        var nodes = field.Element.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        var runs = nodes.Cast<AutomationElement>().Select(n => n.Current).ToArray();
        if (runs.Length == 0 || runs.Any(n => n.ControlType != ControlType.Text || n.IsKeyboardFocusable) ||
            string.Concat(runs.Select(n => n.Name)).TrimEnd('\r', '\n') != raw[..^1]) return null;
        var selection = tp.GetSelection();
        return selection.Length == 1 && selection[0].GetText(1).Length == 0 ? selection[0].Clone() : null;
    }

    internal static bool AtEmptyBoundary(ControlRef field, string expected)
    {
        if (Raw(field) != expected || !field.Element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return false;
        var tp = (TextPattern)pattern;
        var selection = tp.GetSelection();
        if (selection.Length != 1 || selection[0].GetText(1).Length != 0) return false;
        var prefix = tp.DocumentRange;
        prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection[0], TextPatternRangeEndpoint.Start);
        return prefix.GetText(513) == expected[..^1];
    }
}

internal sealed partial class Agent
{
    internal static async Task<EditorContent> InspectEditor(Target target, ControlRef box, Action? validate, CancellationToken ct)
    {
        void Check()
        {
            validate?.Invoke();
            Desktop.CheckKeyboard(target, box, ct);
        }
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (attempt != 0) await Task.Delay(100 * attempt, ct);
            var raw = await Read(() => { Check(); return EditorContent.Raw(box); }, ct);
            if (raw == null) continue;
            var value = raw.TrimEnd('\n', '\u200b');
            if (string.IsNullOrWhiteSpace(value)) return new(value);
            var original = await Read(() => EditorContent.Candidate(box, raw), ct);
            if (original == null) return new(value);

            // Use a collapsed UIA range as well as keyboard navigation. An
            // editor that swallows navigation keys must not hide real text.
            await PointerWindow.DispatchOnce(target, commit =>
            {
                Check();
                if (EditorContent.Raw(box) != raw)
                    throw new InvalidOperationException("输入框内容已变化，未输入。");
                var start = ((TextPattern)box.Element.GetCurrentPattern(TextPattern.Pattern)).DocumentRange;
                start.MoveEndpointByRange(TextPatternRangeEndpoint.End, start, TextPatternRangeEndpoint.Start);
                commit();
                start.Select();
            }, TimeSpan.FromSeconds(2), ct);
            foreach (var key in new[] { "", "ctrl+end", "left" })
            {
                if (key.Length != 0)
                {
                    await Read(() => { Check(); return true; }, ct);
                    target.Guard(ct);
                    Key(key);
                }
                await Task.Delay(100, ct);
                if (await Read(() => { Check(); return EditorContent.AtEmptyBoundary(box, raw); }, ct)) continue;
                await PointerWindow.DispatchOnce(target, commit =>
                {
                    Check();
                    if (EditorContent.Raw(box) != raw) return;
                    commit();
                    original.Select();
                }, TimeSpan.FromSeconds(2), ct);
                return new(value);
            }
            return new("", raw);
        }
        return new(null);
    }
}
