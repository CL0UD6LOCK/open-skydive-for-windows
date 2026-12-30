using System.Text.RegularExpressions;

namespace OpenSkydive;

internal static class StrokeGeometry
{
    // A fresh proposal can include a prefix already dispatched before a
    // re-observation. Each M is an independent absolute path. Never apply
    // this to a cached continuation, a shape selection or an ordinary drag.
    internal static Step SkipRepeatedPrefix(Step first, IReadOnlyList<Step> recent)
    {
        var candidate=first;
        while (candidate is { Op:"drag",Points:not null,NextStroke:{Op:"drag",Points:not null} next } &&
            recent.Any(old=>Agent.SameTurnGesture(candidate,old)))
            candidate=next;
        // Keep a fully repeated group on the normal no-replay path.
        return candidate!=first && !recent.Any(old=>Agent.SameTurnGesture(candidate,old)) ? candidate : first;
    }

    // Closed paths can have identical endpoints. Retain their footprint
    // across palette changes without sending an entire path each round.
    internal static string Describe(Step step) => step.Points is { Length: > 0 } path
        ? $"{step.Text} [{path.Min(p=>p[0])},{path.Min(p=>p[1])},{path.Max(p=>p[0])},{path.Max(p=>p[1])}]"
        : step.Op=="drag"
            ? $"{step.Text} [{Math.Min(step.X,step.EndX)},{Math.Min(step.Y,step.EndY)},{Math.Max(step.X,step.EndX)},{Math.Max(step.Y,step.EndY)}]"
            : step.CanvasDab ? $"{step.Text} [{step.X},{step.Y},{step.X},{step.Y}]" : step.Text;

    // A move-to inside an absolute path lifts the pen. Parse the entire
    // group before the first press. Each segment still goes through the
    // ordinary single-drag validator and dispatch path on a fresh frame.
    internal static Step? Group(Step source, string data)
    {
        if (source is not { Op:"stroke", Id:0, Points:null, Mouse:"left", Retry:false } ||
            data.Length > 1600 || data.Count(c => c == 'M') is < 2 or > 8) return null;
        var parts = data.Split('M', StringSplitOptions.TrimEntries);
        if (parts[0].Length != 0) return null;
        Step? next = null;
        for (int i = parts.Length-1; i > 0; i--)
        {
            var path = "M " + parts[i];
            if (Parse(path) is not { } points) return null;
            next = source with { Op="drag", Points=points, PathData=path, NextStroke=next,
                X=points[0][0], Y=points[0][1], EndX=points[^1][0], EndY=points[^1][1] };
            if (!WindowImage.ValidStroke(next)) return null;
        }
        return next;
    }

    // A single press, with absolute coordinates in the observed viewport.
    // Reject the entire gesture before mouse-down on any malformed segment.
    internal static int[][]? Parse(string data)
    {
        if (data.Length is 0 or >400) return null;
        // Share the fixed screen-input knot allowance across curves. Small
        // paths keep full precision. Longer paths still include every corner.
        int curves = data.Count(c => c is 'C' or 'Q');
        int straight = data.Count(c => c is 'L' or 'Z');
        int samples = curves == 0 ? 0 : Math.Min(8, (47 - straight) / curves);
        if (straight > 47 || (curves > 0 && samples < 3)) return null;
        var tokens = Regex.Matches(data, @"[MLQCZ]|[0-9]+|[^\s,]");
        int i = 0;
        int Number() => i < tokens.Count && int.TryParse(tokens[i++].Value, out var n) && n <= 1000 ? n : -1;
        int[] Point() => [Number(), Number()];
        if (tokens.Count < 6 || tokens[i++].Value != "M") return null;
        var start = Point();
        if (start.Contains(-1)) return null;
        List<int[]> path = [start];
        void Add(int[] p)
        {
            if (!path[^1].SequenceEqual(p)) path.Add(p);
        }
        while (i < tokens.Count)
        {
            string op = tokens[i++].Value;
            if (op == "Z" && i == tokens.Count) { Add(start); break; }
            if (op is not ("L" or "Q" or "C")) return null;
            var from = path[^1];
            var a = Point();
            var b = op == "L" ? a : Point();
            var end = op == "C" ? Point() : b;
            if (a.Contains(-1) || b.Contains(-1) || end.Contains(-1)) return null;
            if (op != "L")
            {
                for (int j = 1; j < samples; j++)
                {
                    double t = j / (double)samples, u = 1 - t;
                    int At(int k) => (int)Math.Round(op == "Q"
                        ? u*u*from[k] + 2*t*u*a[k] + t*t*end[k]
                        : u*u*u*from[k] + 3*t*u*u*a[k] + 3*t*t*u*b[k] + t*t*t*end[k]);
                    Add([At(0), At(1)]);
                }
            }
            Add(end);
            if (path.Count > 48) return null;
        }
        return path.Count is >=2 and <=48 ? path.ToArray() : null;
    }
}


// Only the next part can be resumed. Any retry, switch, interruption or
// uncertain result discards the remainder and returns to visual planning.
internal sealed record StrokeContinuation(Target Target, Snapshot Before, Step Previous)
{
    internal Step? Resume(Target target, Snapshot view)
    {
        if (target.Handle != Target.Handle || target.Pid != Target.Pid || view.Bounds != Before.Bounds ||
            view.InMenu || view.InPopup || view.Page != null || view.Location != Before.Location ||
            Previous.NextStroke is not { Points: { } path } next || Previous.Points == null ||
            Before.LocalFrame is not { } prior || view.LocalFrame is not { } now ||
            prior.Width != now.Width || prior.Height != now.Height || prior.Differs(now, null) ||
            DrawingSurface.Estimate(now) is not { } sheet || DrawingSurface.Estimate(prior) != sheet ||
            path.Any(p => !sheet.Contains(new(p[0],p[1])))) return null;

        static IEnumerable<(string?,string,Native.Box)> Active(Snapshot v) =>
            v.Items.Where(c=>c.ToolGroup!=null && c.Selected==true).Select(c=>(c.ToolGroup,c.Name,c.Rect));
        var selected = Active(Before).ToArray();
        if (selected.Length == 0 || !selected.SequenceEqual(Active(view))) return null;

        // Require local evidence that the last gesture left ink. Toolbar
        // animations elsewhere cannot authorize the next stroke.
        foreach (var point in Previous.Points)
        {
            int x = (now.Width-1) * point[0] / 1000, y = (now.Height-1) * point[1] / 1000;
            for (int row = Math.Max(0,y-1); row <= Math.Min(now.Height-1,y+1); row++)
            for (int col = Math.Max(0,x-1); col <= Math.Min(now.Width-1,x+1); col++)
            {
                int i = (row * now.Width + col) * 3;
                int delta = Math.Abs(prior.Pixels[i] - now.Pixels[i]) +
                    Math.Abs(prior.Pixels[i+1] - now.Pixels[i+1]) + Math.Abs(prior.Pixels[i+2] - now.Pixels[i+2]);
                if (delta >= 60) return next;
            }
        }
        return null;
    }
}
