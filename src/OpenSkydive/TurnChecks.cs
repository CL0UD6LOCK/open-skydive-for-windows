using System.IO;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static void TurnChecks()
    {
        var gesture = new Step("drag", X: 300, Y: 720, EndX: 680, EndY: 260);
        if (Agent.CanvasAlternative([gesture], gesture) ||
            !Agent.CanvasAlternative([gesture], gesture with { EndY = 470 }) ||
            !Agent.CanvasAlternative([gesture], new Step("wait")) ||
            !Agent.CanvasAlternative([gesture], new Step("point", Text: "方向图标", X: 400, Y: 250)) ||
            Agent.CanvasAlternative([gesture], new Step("type", Text: "example")))
            throw new Exception("Canvas alternatives must not replay a failed gesture");
        if (new TurnDecision("drag", Point: [10, 20]).Gesture(true) != null ||
            new TurnDecision("drag", Point: [10, 20], End: [10, 20]).Gesture(true) != null ||
            new TurnDecision("drag", Point: [10, 20], End: [12, 1100]).Gesture(true) != null ||
            new TurnDecision("rightClick", Point: [80, 90]).Gesture(true) is not { Op: "rightClick" } ||
            new TurnDecision("scroll", Point: [80, 90], Direction: "down", Notches: 2).Gesture(true) is not { Op: "scroll", Notches: 2 } ||
            new TurnDecision("key", Key: "right").Gesture(true) is not { Op: "key", Key: "right" } ||
            new TurnDecision("key", Key: "right").Gesture(false) != null ||
            new TurnDecision("key", Key: "ctrl+w").Gesture(true) != null)
            throw new Exception("Unexpected turn gesture validation");
        if (Agent.SameTurnGesture(gesture, gesture with { Op = "point" }) ||
            Agent.SameTurnGesture(gesture, gesture with { EndX = 120 }) ||
            !Agent.SameTurnGesture(gesture, gesture with { Y = 723, EndX = 677 }))
            throw new Exception("Gesture identity must include both endpoints and button action");
        foreach (var n in new[] { 4, 6, 8, 10 })
        {
            var data = new byte[384 * 284 * 3];
            var f = new FrameWatch.Sample(384, 284, data);
            int width = 240, x = 53, y = 27;
            for (int j = 0; j < width; j++) for (int i = 0; i < width; i++)
                {
                    int p = ((y + j) * 384 + x + i) * 3;
                    data[p] = data[p + 1] = data[p + 2] = (byte)(((i * n / width + j * n / width) % 2) * 80 + 110);
                }
            var fit = GridLayout.Fit(f, n, n, [131, 106, 772, 950]) ?? throw new Exception("fit " + n);
            var loose = GridLayout.Fit(f, n, n, [128, 90, 780, 1000]);
            if (!fit.SameGeometry(loose)) throw new Exception($"padding {n} {loose}");
            var reversed = new TurnDecision("play", Rows: n, Columns: n, RowLabels: Enumerable.Range(1, n).Reverse().Select(x => x.ToString()).ToArray(),
                ColumnLabels: Enumerable.Range(0, n).Select(x => ((char)('A' + x)).ToString()).Reverse().ToArray(), Targets: ["A1"]);
            var lastCell = fit.Positions(f, reversed).Single();
            if (lastCell with { Text = "" } != fit.Cell(f, [n, n]) with { Text = "" }) throw new Exception("reverse");
            var step = fit.Cell(f, [n, 2]);
            var pt = WindowImage.PointFor(new Box(0, 0, 384, 284), step);
            if (Math.Abs(pt.X - x - 360 / n) > 2 || Math.Abs(pt.Y - y - width + 120 / n) > 2) throw new Exception($"point {n} {pt}");
            var changed = (byte[])data.Clone();
            int size = width / n;
            for (int j = y; j < y + size; j++)
                for (int i = x; i < x + size; i++)
                {
                    int offset = (j * f.Width + i) * 3;
                    changed[offset] = changed[offset + 1] = changed[offset + 2] = 0;
                }
            var selected = f with { Pixels = changed };
            if (fit.Feedback(f, selected, fit.Cell(f, [1, 1]), reversed).Count != 0)
                throw new Exception("highlight leaked into adjacent cell");
            for (int j = y + size / 3; j < y + size * 2 / 3; j++)
                for (int i = x + size + size / 3; i < x + size + size * 2 / 3; i++)
                {
                    int offset = (j * f.Width + i) * 3;
                    changed[offset] = changed[offset + 1] = changed[offset + 2] = 0;
                }
            var hint = fit.Feedback(f, selected, fit.Cell(f, [1, 1]), reversed).Single();
            if (hint != fit.Marks(selected, reversed).Single().Cell)
                throw new Exception("feedback mismatch");
            Array.Clear(data);
            if (GridLayout.Fit(f, n, n, [131, 106, 772, 950]) != null) throw new Exception("empty grid");
        }
        var budget = new ActionBudget();
        var probe = new SelectionFeedback();
        var one = new Step("point", Text: "one", X: 100, Y: 200);
        var two = new Step("point", Text: "two", X: 200, Y: 200);
        var third = new Step("point", Text: "third", X: 300, Y: 200);
        probe.Filter(10, one, []);
        probe.Observe(10);
        List<Step> change = [one with { X = 102 }];
        if (SelectionFeedback.SameCell(one, one with { X = 120 })) throw new Exception("wrong location");
        probe.Filter(11, two, change);
        if (change.Count != 0 || probe.Tried.Count() != 2) throw new Exception("old highlight treated as target");
        probe.Observe(11);
        change = [two, third];
        probe.Filter(12, one, change);
        if (change.Single() != third || probe.Tried.Any()) throw new Exception("new hint lost");
        probe.Filter(13, one, []);
        probe.Filter(14, two, [one], false);
        if (probe.Tried.Count() != 2) throw new Exception("lost probes on deselection");
        probe.Observe(15);
        if (probe.Tried.Any()) throw new Exception("stale probe");
        foreach (int[] heights in new[] { new[] { 30, 30, 45, 15, 30, 30 }, new[] { 30, 30, 16, 44, 30, 30 } })
        {
            var pixels = new byte[240 * 240 * 3];
            var f = new FrameWatch.Sample(240, 240, pixels);
            int top = 30;
            for (int row = 0; row < heights.Length; row++)
            {
                for (int y = top; y < top + heights[row]; y++)
                    for (int x = 30; x < 210; x++)
                    {
                        int i = 3 * (y * 240 + x);
                        pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)((x / 30 + row) % 2 == 0 ? 110 : 220);
                    }
                top += heights[row];
            }
            var layout = GridLayout.Fit(f, 6, 6, [125, 125, 875, 875]);
            if (layout == null || layout.Y[3] != 90 + heights[2]) throw new Exception("variable height");
        }
        int renew = 0;
        for (int i = 0; i < 100; i++)
        {
            budget.Observe(i, true, () => renew++);
            budget.Reserve(i, 1, (i / 10 + 1) * 10);
        }
        if (renew != 99) throw new Exception("progress");
        budget.Observe(100, false, () => renew++);
        try { budget.Reserve(100, 1, 200); throw new Exception("renewed without evidence"); }
        catch (InvalidOperationException) { }
        budget.Observe(100, true, () => renew++);
        if (!budget.NeedsRevision(100, 2, 100) || budget.NeedsRevision(100, 2, 100)) throw new Exception("revision");
        budget.Reserve(100, 2, 125);
        File.WriteAllText("turn-test.txt", "ok=True grids=4,6,8,10 reverse=True padding=True variable=True blankRejected=True actions=100 stalledRenewalBlocked=True revised=True");
    }
}
