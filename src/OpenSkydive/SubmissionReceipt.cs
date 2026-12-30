using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using static OpenSkydive.Native;

namespace OpenSkydive;

// Local only. Retain both standalone labels and adjacent fragments on the
// same visual line. Do not join across columns, rows or unrelated panels.
internal sealed class SubmissionReceipt
{
    internal readonly record struct Fragment(string Text, Box Rect);
    readonly HashSet<string> labels = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> lines = new(StringComparer.OrdinalIgnoreCase);

    static string Compact(string text) => Regex.Replace(text.Normalize(NormalizationForm.FormKC),
        @"[\s\u200b\u200e\u200f,，、:：;；|「」“”""。]+", "");

    internal SubmissionReceipt(IEnumerable<Fragment> visible)
    {
        var rows = new List<List<Fragment>>();
        foreach (var part in visible.Where(p => !string.IsNullOrWhiteSpace(p.Text) && p.Text.Length <= 300)
                     .OrderBy(p => p.Rect.Center.Y).ThenBy(p => p.Rect.Left))
        {
            labels.Add(Compact(part.Text));
            var box = part.Rect;
            if (box.Height <= 0 || box.Width <= 0 || part.Text.Contains('\n')) continue;
            var row = rows.LastOrDefault();
            if (row == null || box.Center.Y - row[0].Rect.Center.Y > Math.Min(box.Height, row[0].Rect.Height) * .45)
                rows.Add([part]);
            else row.Add(part);
        }
        foreach (var row in rows)
        {
            var line = new StringBuilder();
            Box? last = null;
            foreach (var part in row.OrderBy(p => p.Rect.Left).ThenBy(p => p.Rect.Width))
            {
                var box = part.Rect;
                if (last is Box prev)
                {
                    // Chromium often exposes both a control name and its text child.
                    if (box.Left < prev.Right - 2) continue;
                    if (box.Left - prev.Right > Math.Min(box.Height, prev.Height) * 2)
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                    }
                }
                line.Append(Compact(part.Text));
                last = box;
            }
            if (line.Length > 0) lines.Add(line.ToString());
        }
    }

    internal bool Confirms(SubmissionReceipt before, string? proof)
    {
        if (string.IsNullOrWhiteSpace(proof) || proof.Length > 200) return false;
        var key = Compact(proof);
        return key.Length >= 2 && !before.Matches(key) && Matches(key);
    }

    bool Matches(string key)
    {
        if (labels.Contains(key) || lines.Contains(key)) return true;
        // Never accept a positive substring inside a negative label, or
        // a partial digit sequence inside a different count.
        return lines.Any(s => s.StartsWith(key, StringComparison.OrdinalIgnoreCase) &&
            s.Length > key.Length && !(char.IsDigit(key[^1]) && char.IsDigit(s[key.Length])) &&
            key.Any(char.IsDigit) && key.Any(char.IsLetter));
    }
}

internal sealed partial class Agent
{
    async Task VerifySubmission(WebWork work, Browser? browser, Target target, string goal, CancellationToken ct)
    {
        status(UiLang.Pick("已点击提交，正在核对页面反馈…", "Checking the submission result…"));
        Outcome = UiLang.Pick("已点击一次提交，尚未确认页面结果。未重复提交。",
            "Clicked Submit once. Result not yet verified. No repeat submission.");
        if (browser == null || work.BeforeSubmit is not { } before) return;
        List<string> feedback = ["已提交一次，请读取本次结果。"];
        foreach (var delay in new[] { 300, 600, 1100, 2000, 3400 })
        {
            await Task.Delay(delay, ct);
            target.Guard(ct);
            Snapshot snapshot;
            SubmissionReceipt current;
            try
            {
                snapshot = await Read(() => browser.Inspect(target, ct, autoVision, false), ct);
                if (snapshot.Loading) continue;
                current = await Read(() => browser.VisibleLabels(target, snapshot, ct), ct);
            }
            catch (ElementNotAvailableException) { continue; }
            catch (TimeoutException) { continue; }
            if (snapshot.Image != null) VisualRounds++;
            var review = await PlanNext(goal, target, snapshot with { CheckingSubmission = true }, feedback, ct);
            target.Guard(ct);
            if (review is not { Finish: true, Actions.Length: 0 } ||
                string.IsNullOrWhiteSpace(review.Evidence)) continue;

            var proof = review.Evidence.Trim();
            var detail = review.Detail?.Trim();
            if (!string.IsNullOrEmpty(detail) && current.Confirms(before, proof + " " + detail))
                proof += " " + detail;
            else if (!current.Confirms(before, proof))
            {
                feedback.Add("未匹配到新回执。请引用本次结果区域中原始状态和同一行的完整统计或编号。");
                continue;
            }
            if (!string.IsNullOrWhiteSpace(review.Problem))
                throw new InvalidOperationException(UiLang.Pick($"页面反馈“{proof}”，未重复提交。", $"Page reported “{proof}”. No repeat submission."));
            Outcome = UiLang.Pick($"已提交一次。页面反馈为“{proof}”", $"Submitted once. Page feedback “{proof}”");
            return;
        }
    }
}
