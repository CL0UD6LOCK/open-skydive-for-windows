using System.Text.RegularExpressions;

namespace OpenSkydive;

internal static class StrokeGeometry
{
    // A single press, with absolute coordinates in the observed viewport.
    // Reject the entire gesture before mouse-down on any malformed segment.
    internal static int[][]? Parse(string data)
    {
        if (data.Length is 0 or >400) return null;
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
                for (int j = 1; j < 8; j++)
                {
                    double t = j / 8.0, u = 1 - t;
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
