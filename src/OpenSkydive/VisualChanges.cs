using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// Only this bounded, coarse description can accompany the next verified image.
// An intermediate repaint is evidence of activity, never proof of a successful input.
internal sealed record VisualChangeSummary(string After, int Samples, int PeakPermille, int CurrentPermille,
    VisualChangeRegion[] Regions);
internal sealed record VisualChangeRegion(int[] Area, int FirstSample, int LastSample);

internal sealed class VisualChanges
{
    const int Columns = 16, Rows = 12;
    readonly Target owner;
    readonly Native.Box bounds;
    readonly string? page;
    readonly string? document;
    readonly string after;
    readonly Sample baseline;
    readonly int[] first = new int[Columns * Rows], last = new int[Columns * Rows];
    int samples, peak, current;
    bool invalid;

    VisualChanges(Target target, Snapshot view, string op)
    {
        owner = target;
        bounds = view.Bounds;
        page = view.Location?.OriginalString;
        document = view.VisualDocument;
        baseline = view.LocalFrame!;
        after = op;
    }

    static bool Eligible(Target target, Snapshot view) =>
        view is { Image: not null, LocalFrame: not null, ControlsOnly: false, Loading: false,
            InMenu: false, InPopup: false, CheckingSubmission: false } &&
        !view.Items.Any(c => c.Focused && c.Editable) &&
        (view.Location != null && view.Page != null && !string.IsNullOrEmpty(view.VisualDocument) ||
            view.Location == null && view.Page == null && (!TabCloseRequest.BrowserWindow(target) || !string.IsNullOrEmpty(view.VisualDocument)));

    internal static VisualChanges? Begin(Target target, Snapshot view, string op) =>
        (op is "point" or "click" or "doubleClick" or "drag" or "scroll" or "hover" or "key" or "wait") &&
        Eligible(target, view) ? new(target, view, op) : null;

    // Borrow part of an existing settle delay or popup check. Never wait for a
    // late sample, queue frames, or take over the caller's handoff decision.
    internal async Task SampleDuring(Task settling, CancellationToken ct)
    {
        if (invalid || settling.IsCompleted || await Task.WhenAny(settling, Task.Delay(35, ct)) == settling) return;
        ct.ThrowIfCancellationRequested();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var read = FrameWatch.ReadLocal(owner, bounds, stop.Token);
        if (await Task.WhenAny(settling, read) == settling)
        {
            invalid = true;
            stop.Cancel();
            return;
        }
        try { Observe(await read); }
        catch (ForegroundChangedException) { invalid = true; }
        catch (TimeoutException) { invalid = true; }
        catch (InvalidOperationException)
        {
            // A blank or resized intermediate surface must not abort a handoff.
            invalid = true;
            if (owner.Active) owner.Guard(ct);
        }
    }

    internal void Observe(Sample frame)
    {
        int w = baseline.Width, h = baseline.Height;
        if (invalid || frame.Width != w || frame.Height != h) { invalid = true; return; }
        Span<int> counts = stackalloc int[Columns * Rows];
        counts.Clear();
        int changed = 0;
        var a = baseline.Pixels;
        var b = frame.Pixels;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * 3;
            if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i+1] - b[i+1]) + Math.Abs(a[i+2] - b[i+2]) <= 98) continue;
            counts[y * Rows / h * Columns + x * Columns / w]++;
            changed++;
        }
        samples++;
        current = (changed * 1000 + w*h/2) / (w*h);
        peak = Math.Max(peak, current);
        int threshold = Math.Max(8, w*h / (Columns * Rows * 12));
        for (int i = 0; i < counts.Length; i++)
            if (counts[i] >= threshold)
            {
                if (first[i] == 0) first[i] = samples;
                last[i] = samples;
            }
    }

    internal VisualChangeSummary? Finish(Target target, Snapshot view)
    {
        if (invalid || target.Handle != owner.Handle || target.Pid != owner.Pid || view.Bounds != bounds ||
            page != view.Location?.OriginalString || document != view.VisualDocument || !Eligible(target, view))
        {
            invalid = true;
            return null;
        }
        Observe(view.LocalFrame!);
        if (invalid) return null;
        invalid = true;
        // Don't imply precise targets for a full-page repaint or scrolling.
        var regions = Enumerable.Range(0, first.Length).Where(i => first[i] != 0).ToArray();
        if (regions.Length == 0) return null;
        return new(after, samples, peak, current, regions.Length > 24 ? [] : regions
            .OrderBy(i => last[i] == samples).ThenBy(i => first[i]).Take(4).Select(i =>
            {
                int x = i % Columns, y = i / Columns;
                return new VisualChangeRegion([x*1000/Columns, y*1000/Rows, (x+1)*1000/Columns, (y+1)*1000/Rows],
                    first[i], last[i]);
            }).ToArray());
    }
}
