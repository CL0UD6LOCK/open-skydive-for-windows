using System.Text.RegularExpressions;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed record ClickFeedback(string Purpose, string Target, int[][] Tried, bool CanRetry);

// One series of visual attempts, scoped to an unchanged target. Never replay a
// message or a toggle. A fresh observation and the planner's judgement are both
// required before the executor can choose an alternative point.
internal sealed class PointAttempts
{
    const int Limit = 3;
    readonly List<Step> tried = [];
    readonly nint handle;
    readonly Box bounds;
    readonly Uri? location;
    readonly string signature;
    readonly FrameWatch.Sample? frame;
    readonly string context;
    FrameWatch.Sample? recentFrame;
    string recentControls;
    internal bool Exhausted => tried.Count >= Limit;
    readonly string? buttonName;
    readonly Box? area;
    readonly bool fixedControl;
    bool changed;
    internal static bool SingleAttempt(string goal) => Regex.IsMatch(goal,
        @"只(?:要|需)?(?:点|按)|(?:点|按).{0,30}?(?:[一1](?:次|下|遍))|(?:别|不要|不许|禁止|无需)(?:再|重复|重试|多次)|\b(once|single[ -]click|no retries|do not retry)\b",
        RegexOptions.IgnoreCase);
    static readonly Regex Toggle = new(@"收藏|喜爱|喜欢|点赞|关注|订阅|星标|加入|添加|分享|转发|暂停|停止|切换|勾选|移除|下单|确认|取消|下载|录制|\b(favou?rite|like|follow|subscribe|star|add|share|pause|toggle|stop|remove|download|record|cancel)\b", RegexOptions.IgnoreCase);

    internal static bool Eligible(Step s) => s.Op == "point" && s.Purpose is "open" or "focus" or "play" &&
        string.IsNullOrEmpty(s.Chat) && !string.IsNullOrWhiteSpace(s.Text) && SafeLabel(s.Text) && SafeLabel(s.Button?.Name);
    static bool SafeLabel(string? s) => s == null || !Agent.IsSensitive(s) && !Toggle.IsMatch(s);
    static bool SafeAt(Snapshot view, Pt pt) =>
        !view.Items.Any(i => i.Rect.Contains(pt) && (i.State is "On" or "Off" or "Indeterminate" ||
            i.Role is "CheckBox" or "RadioButton" || !SafeLabel(i.Name) || !SafeLabel(i.Function))) &&
        !view.Buttons.Any(b => b.Rect.Contains(pt) && !SafeLabel(b.Name));

    internal PointAttempts(Target target, Snapshot view, Step action, string? button, string controls)
    {
        handle = target.Handle;
        bounds = view.Bounds;
        location = view.Location;
        signature = recentControls = controls;
        frame = recentFrame = view.LocalFrame;
        buttonName = button;
        var pt = WindowImage.PointFor(bounds, action);
        context = Context(view, pt);
        area = action.Button?.Rect ?? view.Items.Where(i => i.Rect.Contains(pt) &&
            (i.Role is "Button" or "Hyperlink" || i.Editable) && i.Rect.Width <= 420 && i.Rect.Height <= 180)
            .OrderBy(i => i.Rect.Width * i.Rect.Height).FirstOrDefault()?.Rect;
        fixedControl = area != null;
        area ??= Region(action);
        changed = !SafeLabel(button) || !SafeAt(view, pt);
        tried.Add(action);
    }

    Box? Region(Step action)
    {
        if (action.Region is not [var l, var t, var r, var b] || l < 0 || t < 0 || r > 1000 || b > 1000 ||
            l >= r || t >= b || r - l > 450 || b - t > 400) return null;
        var start = WindowImage.PointFor(bounds, new Step("point", X:l, Y:t));
        var end = WindowImage.PointFor(bounds, new Step("point", X:r, Y:b));
        var box = new Box(start.X, start.Y, end.X, end.Y);
        return box.Contains(WindowImage.PointFor(bounds, action)) ? box : null;
    }

    static string Context(Snapshot view, Pt pt) => string.Join("|", view.Items
        .Where(i => i.Focused || i.Rect.Contains(pt))
        .Select(i => $"{i.Role}:{i.Name}:{i.Function}:{i.State}:{i.Link}:{i.Rect}:{i.Focused}"));

    internal ClickFeedback Observe(Target target, Snapshot view, string controls)
    {
        // A delayed sidebar or banner needs a fresh stable observation. A
        // changed target or focus invalidates the whole series permanently.
        bool evolving = recentControls != controls || recentFrame == null || view.LocalFrame == null ||
            recentFrame.Differs(view.LocalFrame, null, true);
        recentControls = controls;
        recentFrame = view.LocalFrame;
        changed |= target.Handle != handle || bounds != view.Bounds || location != view.Location ||
            view.Page?.Playing == true || frame == null || view.LocalFrame == null ||
            context != Context(view, WindowImage.PointFor(bounds, tried[0])) ||
            tried[0].Purpose == "play" && (signature != controls || frame.Differs(view.LocalFrame, null, true)) ||
            tried.Any(p => frame.Differs(view.LocalFrame, p, true) || !SafeAt(view, WindowImage.PointFor(bounds, p)));
        return new(tried[0].Purpose!, tried[0].Text, tried.Select(p => new[] {p.X, p.Y}).ToArray(),
            !changed && !evolving && !Exhausted);
    }
    internal bool CanAdjust(Snapshot view, Step proposed) => !changed && view.Feedback?.CanRetry == true &&
        proposed.Retry && Eligible(proposed) && proposed.Purpose == tried[0].Purpose && view.Bounds == bounds &&
        (area != null || Region(proposed) != null);
    internal bool Repeats(Step s) => s.Op == "point" && (s.Retry || tried.Any(p => Agent.SamePoint(p, s)) ||
        s.Purpose == tried[0].Purpose && (area?.Contains(WindowImage.PointFor(bounds, s)) == true ||
            string.Equals(s.Text, tried[0].Text, StringComparison.OrdinalIgnoreCase)));
    internal void Record(Step adjusted) => tried.Add(adjusted);
    internal void CheckLabel(string? label)
    {
        if (!SafeLabel(label) || !string.Equals(buttonName, label, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("新落点对应的控件不同，未再次点击。");
    }
    internal Step Adjust(Snapshot view, Step proposed)
    {
        if (Exhausted) throw new InvalidOperationException("已尝试三个不同落点，未确认效果，已停止。");
        if (!CanAdjust(view, proposed))
            throw new InvalidOperationException("无法确认上次点击是否生效，未重复点击。");

        var first = WindowImage.PointFor(bounds, tried[0]);
        var next = WindowImage.PointFor(bounds, proposed);
        var region = area;
        // A hit on a caption may need to move to the artwork or icon within
        // the very same result. Require one enclosing row, not just a similar Y.
        if (!fixedControl && Region(proposed) is Box revised)
        {
            var rows = view.Items.Where(i => (i.Role is "ListItem" or "DataItem" or "TreeItem") &&
                i.Rect.Contains(first) && i.Rect.Contains(next) && i.Rect.Height < bounds.Height / 2).ToArray();
            if (revised.Contains(first) || rows.Length == 1 && rows[0].Rect.Contains(new Pt(revised.Left, revised.Top)) &&
                rows[0].Rect.Contains(new Pt(revised.Right - 1, revised.Bottom - 1)))
                region = revised;
        }
        if (region is not Box box || box.Width < 10 || box.Height < 10 ||
            !box.Contains(next) && !Agent.SamePoint(proposed, tried[0]))
            throw new InvalidOperationException("无法确定同一目标的可点范围，未再次点击。");
        // Use the model's new point first. If it returns the same center, try
        // the inner portion of the same hit area, never its border or a neighbour.
        var center = box.Center;
        int dx = Math.Min(24, box.Width / 4), dy = Math.Min(24, box.Height / 4);
        Pt[] choices = [WindowImage.PointFor(bounds, proposed with { Adjusted = true }), center,
            new(center.X + dx, center.Y), new(center.X - dx, center.Y),
            new(center.X, center.Y + dy), new(center.X, center.Y - dy)];
        foreach (var candidate in choices)
        {
            var adjusted = proposed with {
                Adjusted = true,
                X = (int)Math.Round((candidate.X - bounds.Left) * 1000d / (bounds.Width - 1)),
                Y = (int)Math.Round((candidate.Y - bounds.Top) * 1000d / (bounds.Height - 1))
            };
            var p = WindowImage.PointFor(bounds, adjusted);
            if (p.X < box.Left + 3 || p.X >= box.Right - 3 || p.Y < box.Top + 3 || p.Y >= box.Bottom - 3 ||
                adjusted.Button != null && !adjusted.Button.Rect.Contains(p) || !SafeAt(view, p)) continue;
            if (tried.All(old =>
            {
                var prev = WindowImage.PointFor(bounds, old);
                return double.Hypot(prev.X - p.X, prev.Y - p.Y) >= 5;
            })) return adjusted;
        }
        throw new InvalidOperationException("目标内没有其他可用落点，未重复点击。");
    }
}
