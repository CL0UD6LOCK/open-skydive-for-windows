using static OpenSkydive.Native;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// A focus highlight moving from one cell to another is not an invitation
// to click the first one again. Forget these probes on unrelated repaints.
internal sealed class SelectionFeedback
{
    int? expected;
    Step? previous;
    readonly HashSet<string> tried = new();
    internal IEnumerable<string> Tried => tried;
    internal void Observe(int scene)
    {
        if (expected == scene) return;
        previous = null;
        tried.Clear();
        expected = null;
    }
    internal void Filter(int scene, Step source, List<Step> changes, bool sourceChanged = true)
    {
        if (previous != null) changes.RemoveAll(c => SameCell(c, previous));
        if (changes.Count != 0)
        {
            previous = null;
            tried.Clear();
            expected = null;
            return;
        }
        tried.Add(source.Text);
        previous = sourceChanged ? source : null;
        expected = scene;
    }
    internal static bool SameCell(Step a, Step b) =>
        a.Text.Equals(b.Text, StringComparison.OrdinalIgnoreCase) &&
        Math.Abs(a.X - b.X) <= 4 && Math.Abs(a.Y - b.Y) <= 4;
}

// Fit monotone edge sequences to line contrasts. The model supplies an approximate
// region and dimensions, never screen handles or a game's internal coordinates.
internal sealed record GridLayout(int[] X, int[] Y)
{
    internal int Rows => Y.Length - 1;
    internal int Columns => X.Length - 1;
    internal Box Region => new(X[0], Y[0], X[^1], Y[^1]);
    internal static GridLayout? Fit(Sample f, int rows, int columns, int[]? area)
    {
        if (area is not [var l, var t, var r, var b] || l < 0 || t < 0 || r > 1000 || b > 1000 ||
            rows is < 3 or > 24 || columns is < 3 or > 24 || r <= l || b <= t) return null;
        int x = l * f.Width / 1000, y = t * f.Height / 1000, right = r * f.Width / 1000, bottom = b * f.Height / 1000;
        int[]? Lines(int first, int end, int across, int until, int count, bool vertical)
        {
            double pitch = (end - first) / (double)count;
            int size = vertical ? f.Width : f.Height;
            if (pitch < 6 || until - across < 18) return null;
            var profile = new double[size + 1];
            for (int i = 1; i < size; i++)
            {
                int sum = 0;
                for (int j = across; j < until; j++)
                {
                    int a = 3 * (vertical ? j * f.Width + i : i * f.Width + j), prev = a - (vertical ? 3 : 3 * f.Width);
                    int d = Math.Abs(f.Pixels[a] - f.Pixels[prev]) + Math.Abs(f.Pixels[a + 1] - f.Pixels[prev + 1]) + Math.Abs(f.Pixels[a + 2] - f.Pixels[prev + 2]);
                    sum += Math.Min(100, d);
                }
                profile[i] = sum / (double)(until - across);
            }
            // A content-sized row can grow at the expense of empty rows.
            // Keep the actual edges, using average pitch only as a soft prior.
            double Edge(int p) => profile[p] + (p > 0 && p < size ? .42 * (profile[p - 1] + profile[p + 1]) : 0);
            var parent = new int[count + 1, size + 1];
            double[] scores = Array.Empty<double>();
            for (int k = 0; k <= count; k++)
            {
                var next = Enumerable.Repeat(double.NegativeInfinity, size + 1).ToArray();
                double predicted = first + k * pitch;
                int radius = (int)Math.Min(1.2 * pitch, Math.Max(8, size * .12));
                for (int p = Math.Max(0, (int)predicted - radius); p <= Math.Min(size, (int)predicted + radius); p++)
                {
                    double merit = Math.Min(110, Edge(p)) - Math.Abs(p - predicted) / pitch * 12;
                    if (k == 0) { next[p] = merit; continue; }
                    for (int q = Math.Max(0, p - (int)(pitch * 1.65)); q <= p - Math.Max(5, (int)(pitch * .45)); q++)
                    {
                        double error = (p - q) / pitch - 1;
                        double candidate = scores[q] + merit - 70 * error * error;
                        if (candidate > next[p]) { next[p] = candidate; parent[k, p] = q; }
                    }
                }
                scores = next;
            }
            if (!double.IsFinite(scores.Max())) return null;
            var lines = new int[count + 1];
            lines[count] = Array.IndexOf(scores, scores.Max());
            for (int k = count; k > 0; k--) lines[k - 1] = parent[k, lines[k]];
            return lines[1..^1].Count(p => Edge(p) >= 24) * 4 >= 3 * (count - 1) ? lines : null;
        }
        var horizontal = Lines(x, right, y, bottom, columns, true);
        var vertical = Lines(y, bottom, x, right, rows, false);
        if (horizontal is not { } h || vertical is not { } v) return null;
        return new(h, v);
    }

    internal Step Cell(Sample frame, int[]? cell)
    {
        if (cell is not [var row, var col] || row < 1 || col < 1 || row > Rows || col > Columns)
            throw new ArgumentOutOfRangeException(nameof(cell));
        int x = (int)Math.Round(500.0 * (X[col - 1] + X[col]) / frame.Width);
        int y = (int)Math.Round(500.0 * (Y[row - 1] + Y[row]) / frame.Height);
        return new("point", Text: $"第 {row} 行第 {col} 列", X: x, Y: y);
    }
    internal IEnumerable<Step> Positions(Sample f, TurnDecision plan)
    {
        if (plan.Targets is { Length: > 0 })
        {
            if (plan.RowLabels?.Length != Rows || plan.ColumnLabels?.Length != Columns) throw new ArgumentOutOfRangeException(nameof(plan));
            var labels = new Dictionary<string, Step>(StringComparer.OrdinalIgnoreCase);
            for (int row = 0; row < Rows; row++)
                for (int col = 0; col < Columns; col++)
                {
                    var label = plan.ColumnLabels[col] + plan.RowLabels[row];
                    if (label.Length is 0 or > 10 || !label.All(char.IsLetterOrDigit) ||
                        !labels.TryAdd(label, Cell(f, [row + 1, col + 1]) with { Text = label }))
                        throw new ArgumentOutOfRangeException(nameof(plan));
                }
            foreach (string name in plan.Targets)
                if (name != null && labels.TryGetValue(name, out var step)) yield return step;
                else throw new ArgumentOutOfRangeException(nameof(plan));
        }
        else foreach (var cell in plan.Cells ?? []) yield return Cell(f, cell);
    }
    internal int[] Area(Sample f) => [Region.Left * 1000 / f.Width, Region.Top * 1000 / f.Height, Region.Right * 1000 / f.Width, Region.Bottom * 1000 / f.Height];
    // Only describe contrast inside each cell. The planner, not the sampler,
    // decides whether a mark is a piece, a hint, text, or irrelevant decoration.
    internal IEnumerable<(Step Cell, string Tone)> Marks(Sample f, TurnDecision plan)
    {
        for (int row = 0; row < Rows; row++)
            for (int col = 0; col < Columns; col++)
            {
                int w = X[col + 1] - X[col], h = Y[row + 1] - Y[row];
                int lo = 0, hi = 0, n = 0, min = 255, max = 0;
                for (int y = Y[row] + Math.Max(1, h / 6); y < Y[row + 1] - Math.Max(1, h / 6); y++)
                    for (int x = X[col] + Math.Max(1, w / 6); x < X[col + 1] - Math.Max(1, w / 6); x++)
                    {
                        int i = 3 * (y * f.Width + x);
                        int v = (f.Pixels[i] + 2 * f.Pixels[i + 1] + f.Pixels[i + 2]) / 4;
                        if (v < 65) lo++;
                        if (v > 225) hi++;
                        min = Math.Min(v, min);
                        max = Math.Max(v, max);
                        n++;
                    }
                if (max - min < 65) continue;
                var cell = Cell(f, [row + 1, col + 1]);
                if (plan.Targets is { Length: > 0 }) cell = cell with { Text = plan.ColumnLabels![col] + plan.RowLabels![row] };
                yield return (cell, hi > n / 7 ? "亮" : lo > n / 7 ? "暗" : "其他");
            }
    }
    internal List<Step> Feedback(Sample before, Sample after, Step source, TurnDecision plan)
    {
        var choices = new List<Step>();
        for (int row = 1; row <= Rows; row++)
            for (int col = 1; col <= Columns; col++)
            {
                var cell = Cell(before, [row, col]);
                if (cell.X == source.X && cell.Y == source.Y || !Changed(before, after, cell)) continue;
                if (plan.Targets is { Length: > 0 }) cell = cell with { Text = plan.ColumnLabels![col - 1] + plan.RowLabels![row - 1] };
                choices.Add(cell);
            }
        return choices;
    }
    internal bool SameGeometry(GridLayout? other)
    {
        if (other == null || Rows != other.Rows || Columns != other.Columns) return false;
        int tolerance = Math.Max(1, Math.Min(Region.Width / Columns, Region.Height / Rows) / 8);
        return X.Zip(other.X).Concat(Y.Zip(other.Y)).All(p => Math.Abs(p.First - p.Second) <= tolerance);
    }
    // Repeated sampling of the very same edge can alternate between adjacent
    // pixels, especially when the selection tint changes. Anchor the geometry
    // for this observation, but never reuse it across a detected layout change.
    internal GridLayout? Refit(Sample frame)
    {
        var fit = Fit(frame, Rows, Columns, Area(frame));
        return SameGeometry(fit) ? this : fit;
    }
    // Selection usually changes the cell border or highlight behind a piece.
    // The centre can remain entirely unchanged.
    internal bool Changed(Sample before, Sample after, Step s)
    {
        if (before.Width != after.Width || before.Height != after.Height) return false;
        int x = s.X * before.Width / 1000, y = s.Y * before.Height / 1000;
        int col = Array.FindIndex(X, p => p > x), row = Array.FindIndex(Y, p => p > y);
        if (col < 1 || row < 1) return false;
        // Use the measured cell edges. Rounding a normalised centre and
        // expanding from it can attribute a neighbour's highlight to this cell.
        int left = X[col - 1] + 1, right = X[col] - 1, top = Y[row - 1] + 1, bottom = Y[row] - 1;
        int count = 0;
        for (int j = top; j < bottom; j++)
            for (int i = left; i < right; i++)
            {
                int p = (j * before.Width + i) * 3;
                int delta = 0;
                for (int c = p; c < p + 3; c++) delta += Math.Abs(before.Pixels[c] - after.Pixels[c]);
                if (delta > 48) count++;
            }
        return count > Math.Max(2, (right - left) * (bottom - top) / 36);
    }
}
