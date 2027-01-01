using System.IO;
using System.Windows.Media.Imaging;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// Model-authored, bounded visual queries. Inputs are local snapshots, output
// is a candidate region. No instruction can inject input or access a path.
internal sealed class VisualProbeProgram
{
    static readonly string[] Operations = ["box", "detail", "delta"];
    string? preferred;
    internal string? LastHit { get; private set; }
    internal int Attempts { get; private set; }

    internal static bool Valid(int[]? box) => box is [int l,int t,int r,int b] &&
        l >= 0 && t >= 0 && r <= 1000 && b <= 1000 && l < r && t < b;

    static Sample? Detail(Snapshot view)
    {
        if (view.Image == null) return null;
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(view.Image));
            var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            return Sample.From(bitmap, 1280);
        }
        catch (Exception e) when (e is FormatException or IOException or NotSupportedException or
            ArgumentException or System.Runtime.InteropServices.COMException) { return null; }
    }

    // Restrict the search to a supplied area. A change is only a proposal,
    // never a match. Disjoint changes enlarge the candidate and fail closed.
    static int[]? ChangedBox(Sample before, Sample after, int[]? area, CancellationToken ct)
    {
        if (!Valid(area) || before.Width != after.Width || before.Height != after.Height) return null;
        int w = after.Width, h = after.Height;
        int left = w, right = 0, top = h, bottom = 0, count = 0;
        for (int y = area![1]*h/1000; y < area[3]*h/1000; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = area[0]*w/1000; x < area[2]*w/1000; x++)
            {
                int i = (y*w+x)*3;
                int diff = 0;
                for (int c = i; c < i+3; c++) diff += Math.Abs(after.Pixels[c]-before.Pixels[c]);
                if (diff < 120) continue;
                left = Math.Min(left,x); right = Math.Max(right,x+1);
                top = Math.Min(top,y); bottom = Math.Max(bottom,y+1);
                count++;
            }
        }
        if (count < 24 || right-left < 14 || bottom-top < 14) return null;
        return [left*1000/w,top*1000/h,(right*1000+w-1)/w,(bottom*1000+h-1)/h];
    }

    // The last method that proved a match gets first try in this run. Every
    // invocation still recomputes both positive and negative evidence.
    internal int[]? FindNew(Sample reference, Snapshot before, Snapshot current, int[]? box,
        int[]? area, bool newSurface, string[]? probes, CancellationToken ct)
    {
        LastHit = null;
        Attempts = 0;
        if (current.LocalFrame == null || !newSurface && (before.Bounds != current.Bounds ||
            before.LocalFrame == null || before.LocalFrame.Identical(current.LocalFrame))) return null;
        if (!Valid(box) && !Valid(area)) return null;
        Sample? prior = null, detail = null;
        bool decoded = false;
        var order = (probes ?? []).Take(3).Where(p => Operations.Contains(p)).Concat(Operations)
            .Distinct().OrderByDescending(p => p == preferred);
        foreach (var op in order)
        {
            ct.ThrowIfCancellationRequested();
            if (op == "delta" ? newSurface || !Valid(area) : !Valid(box)) continue;
            if (op != "box" && !decoded)
            {
                detail = Detail(current);
                prior = newSurface ? null : Detail(before);
                decoded = true;
            }
            bool high = op != "box" && detail != null && (newSurface || prior != null);
            if (op == "detail" && !high) continue;
            var frame = high ? detail! : current.LocalFrame;
            var old = high ? prior : before.LocalFrame;
            var region = op == "delta" ? ChangedBox(old!, frame, area, ct) : box;
            if (region == null) continue;
            Attempts++;
            if (!AttachmentPreview.Matches(reference,frame,region)) continue;
            if (!newSurface && (AttachmentPreview.Matches(reference,old!,region) ||
                AttachmentPreview.Matches(reference,before.LocalFrame!,region))) return null;
            preferred = LastHit = op;
            return region;
        }
        return null;
    }
}
