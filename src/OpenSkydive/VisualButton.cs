using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Accessibility;
using static OpenSkydive.Native;

namespace OpenSkydive;

// Keep provider objects and labels local. The planner only proposes a point
// and a description; the actual pixel is computed from this frame's buttons.
internal sealed record VisualButton(string Name, Box Rect, IAccessible? Node = null, int Child = 0)
{
    internal static void Collect(List<VisualButton> list, IAccessible node, int child, Box window)
    {
        try
        {
            if (node.get_accRole(child) is not (43 or 44 or 45 or 56 or 62)) return;
            var box = Location(node, child);
            if (box.Width is < 12 or > 180 || box.Height is < 12 or > 100 ||
                box.Left < window.Left || box.Top < window.Top || box.Bottom > window.Bottom || box.Right > window.Right) return;
            if (node.get_accName(child)?.Trim() is { Length: > 0 and <= 48 } name)
                list.Add(new(name, box, node, child));
        }
        catch (COMException) { } // Optional geometry must not interrupt the protected-state walk.
    }

    static Box Location(IAccessible node, int child)
    {
        node.accLocation(out int x, out int y, out int width, out int height, child);
        return new(x, y, x + width, y + height);
    }

    static string Label(string text)
    {
        var s = Regex.Replace(text.Trim(), @"\s*[(（](?:ctrl|alt|shift|快捷键)[^)）]*[)）]$", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"[\s“”「」『』""'，,。]+", "");
        var trimmed = Regex.Replace(s, @"^(?:点按|点击|单击|打开|展开|选择|切换到)+|(?:按钮|图标|面板|菜单|控件)+$", "");
        return trimmed.Length >= 2 ? trimmed : s;
    }

    internal static Step Resolve(Snapshot view, Step step)
    {
        if (step.Op != "point" || view.Buttons.Count == 0) return step;
        var hint = Label(step.Text);
        if (step.Chat == "compose" && hint is "表情包" or "笑脸" or "emoji") hint = "表情";
        if (hint.Length < 2) return step;
        var b = view.Bounds;
        var p = WindowImage.PointFor(b, step);
        var matches = view.Buttons.Where(button =>
        {
            var name = Label(button.Name);
            if (name.Length < 2) return false;
            if (step.Chat == "send" ? !hint.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                !DirectMessage.SameSubmitLabel(step, hint, name) : !hint.EndsWith(name, StringComparison.OrdinalIgnoreCase)) return false;
            var c = button.Rect.Center;
            var radius = Math.Clamp(3 * Math.Max(button.Rect.Width, button.Rect.Height), 48, 144);
            return double.Hypot(p.X - c.X, p.Y - c.Y) <= radius;
        }).ToList();
        if (matches.Count == 0) return step;
        var exact = matches.Where(v => Label(v.Name).Equals(hint, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count != 0) matches = exact;
        if (matches.Count > 1) matches = matches.Where(v => v.Rect.Contains(p)).ToList();
        if (matches.Count != 1) return step;
        var button = matches[0];
        var center = button.Rect.Center;
        return step with
        {
            Button = button,
            X = (int)Math.Round((center.X - b.Left) * 1000.0 / (b.Width - 1)),
            Y = (int)Math.Round((center.Y - b.Top) * 1000.0 / (b.Height - 1))
        };
    }

    internal void Recheck()
    {
        try
        {
            if (Node != null && Node.get_accState(Child) is int state && (state & 0x20018001) == 0 &&
                Location(Node, Child) == Rect && Node.get_accName(Child)?.Trim() == Name) return;
        }
        catch (COMException) { }
        throw new TargetUnavailableException("按钮位置或状态已改变，未点击。");
    }
}
