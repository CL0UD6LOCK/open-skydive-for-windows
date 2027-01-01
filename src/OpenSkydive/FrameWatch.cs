using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenSkydive;

// Only the original, password-checked observation is submitted to the planner.
// Compare downsampled frames locally while the planner is working, without a queue.
internal static class FrameWatch
{
    // Use the same pre-JPEG source and scale for both observations. At 384px
    // a sidebar icon and neighbouring rows no longer share a large hit area.
    const int Size = 384;
    internal sealed record Sample(int Width, int Height, byte[] Pixels)
    {
        internal bool Identical(Sample other) => Width==other.Width && Height==other.Height &&
            Pixels.AsSpan().SequenceEqual(other.Pixels);

        public static Sample From(BitmapSource src, int maxSide = Size)
        {
            if (src.Format != PixelFormats.Bgr24) src = new FormatConvertedBitmap(src,PixelFormats.Bgr24,null,0);
            var scale = (double)maxSide / Math.Max(src.PixelWidth,src.PixelHeight);
            if (scale < 1) src = new TransformedBitmap(src,new ScaleTransform(scale,scale));
            var data = new byte[src.PixelWidth * src.PixelHeight * 3];
            src.CopyPixels(data, src.PixelWidth * 3, 0);
            return new(src.PixelWidth,src.PixelHeight,data);
        }
        // Ordinary interaction can change only a small mark between two
        // coarse motion samples. Scan every pixel of the existing thumbnail
        // locally, preserving colour while ignoring low-bit capture noise.
        internal int ContentKey()
        {
            var hash = new HashCode();
            hash.Add(Width);
            hash.Add(Height);
            for (int i = 0; i < Pixels.Length; i += 3)
                hash.Add((Pixels[i] >> 4) | (Pixels[i+1] & 240) | ((Pixels[i+2] & 240) << 4));
            return hash.ToHashCode();
        }

        public bool Differs(Sample other, Step? point, bool strict = false)
        {
            if (Width != other.Width || Height != other.Height) return true;
            int x = ((Width-1)*(point?.X ?? 0)+500)/1000, y = ((Height-1)*(point?.Y ?? 0)+500)/1000;
            int delta = 0, count = 0;
            int r = point == null ? Size : 5;
            for (int row = Math.Max(0,y-r); row <= Math.Min(Height-1,y+r); row++)
            for (int col = Math.Max(0,x-r); col <= Math.Min(Width-1,x+r); col++)
            {
                int i = (row*Width+col)*3;
                int diff = Math.Abs(Pixels[i]-other.Pixels[i])+Math.Abs(Pixels[i+1]-other.Pixels[i+1])+Math.Abs(Pixels[i+2]-other.Pixels[i+2]);
                if (diff > 98) delta++;
                count++;
            }
            return delta > count * (strict ? point == null ? .0015 : .05 : point == null ? .16 : .12);
        }

        // Boxes use the same 0..1000 coordinates as visual actions. An
        // invalid/tiny region is missing evidence, never an unchanged patch.
        internal bool StableRegion(Sample other, int[]? box, Native.Pt? inside = null)
        {
            if (Width != other.Width || Height != other.Height ||
                box is not [int l,int t,int r,int b] || l<0 || t<0 || r>1000 || b>1000 ||
                r<=l || b<=t || inside is { } p && (p.X<l || p.X>r || p.Y<t || p.Y>b)) return false;
            int left=l*Width/1000, top=t*Height/1000, right=(r*Width+999)/1000, bottom=(b*Height+999)/1000;
            if (right-left<5 || bottom-top<3) return false;
            // Cap the allowance so a large blank editor can't hide a newly
            // inserted word. Tolerate the blink of a narrow insertion caret.
            int remaining=Math.Clamp((right-left)*(bottom-top)/500, 2, 8);
            for (int y=top;y<bottom;y++)
            for (int i=(y*Width+left)*3;i<(y*Width+right)*3;i+=3)
                if (Math.Abs(Pixels[i]-other.Pixels[i])+Math.Abs(Pixels[i+1]-other.Pixels[i+1])+
                    Math.Abs(Pixels[i+2]-other.Pixels[i+2])>98 && --remaining<0) return false;
            return true;
        }
    }
    static Sample Reference(Snapshot view) => view.LocalFrame ??
        throw new InvalidOperationException("缺少本机画面，未执行坐标操作。");
    internal static Sample ReadNow(Target t, Native.Box bounds, CancellationToken ct) =>
        Sample.From(WindowImage.Frame(t, bounds, Size, ct));
    internal static Task<Sample> ReadLocal(Target t, Native.Box bounds, CancellationToken ct, IReadOnlyList<Native.Box>? masks = null) =>
        Task.Run(() => Sample.From(WindowImage.Frame(t, bounds, Size, ct, masks:masks)), ct)
            .WaitAsync(TimeSpan.FromSeconds(3), ct);

    // Desktop surfaces and pages often repaint without changing the control
    // tree. Wait for a real change and a quiet pair of frames before inspecting
    // again. A slow capture never creates a backlog of old frames.
    internal static async Task<bool> WaitForPaint(Target t, Snapshot view, long deadline, CancellationToken ct,
        Action<Sample>? observe = null)
    {
        var previous = Reference(view);
        long changedAt = 0;
        int quiet = 0;
        while (Environment.TickCount64 < deadline)
        {
            await Task.Delay(changedAt == 0 ? 45 : 25, ct);
            t.Guard(ct);
            if (Native.Bounds(t.Handle) != view.Bounds) return true;
            var next = await ReadLocal(t, view.Bounds, ct, view.Masks);
            observe?.Invoke(next);
            if (previous.Differs(next, null, true) || view.Feedback?.Tried.Any(p =>
                previous.Differs(next, new Step("point", X:p[0], Y:p[1]), true)) == true)
            {
                changedAt = Environment.TickCount64;
                quiet = 0;
            }
            else if (changedAt != 0 && ++quiet >= 2 && Environment.TickCount64 - changedAt >= 70) return true;
            previous = next;
        }
        return false;
    }
    // Runs on a worker before committing input. Only a return to the original
    // observation can clear a transient change. Never adopt the new frame here.
    internal static bool Changed(Target t, Snapshot view, Step point, CancellationToken ct,
        bool settle = false, Step? destination = null, PointerProgram? program = null)
    {
        var first = Reference(view);
        for (int attempt = 0; ; attempt++)
        {
            var current = Sample.From(WindowImage.Frame(t, view.Bounds, Size, ct, masks:view.Masks));
            if (program is { Tracking:true })
            {
                // A new graphic can be scaling or fading in. Recheck the
                // whole learned patch instead of a fixed 11px centre sample.
                if (program.ValidOn(current)) return false;
                if (attempt>=2) return true;
                if (ct.WaitHandle.WaitOne(12)) ct.ThrowIfCancellationRequested();
                continue;
            }
            if (program != null && !program.ValidOn(current)) return true;
            if (!first.Differs(current, point) && (destination == null || !first.Differs(current, destination)) &&
                !(point.Op=="drag" && point.Points?.Any(p=>p is [int x,int y] &&
                    first.Differs(current,point with {X=x,Y=y}))==true))
                return point.Adjusted && (first.Differs(current, null, true) ||
                    view.Feedback?.Tried.Any(p => first.Differs(current, point with { X = p[0], Y = p[1] }, true)) == true);
            if (!settle || point.Adjusted || attempt >= 2) return true;
            if (ct.WaitHandle.WaitOne(attempt == 0 ? 55 : 95)) ct.ThrowIfCancellationRequested();
        }
    }

    internal static async Task<bool> Monitor(Target t, Snapshot view, Task<Plan> pending, CancellationToken ct)
    {
        Sample? first = null;
        while (!pending.IsCompleted)
        {
            if (await Task.WhenAny(pending,Task.Delay(300,ct)) == pending) break;
            ct.ThrowIfCancellationRequested();
            try
            {
                var changed = await Task.Run(() =>
                {
                    first ??= Reference(view);
                    return first.Differs(Sample.From(WindowImage.Frame(t,view.Bounds,Size,ct,masks:view.Masks)),null);
                },ct).WaitAsync(TimeSpan.FromSeconds(3),ct);
                if (changed) return true;
            }
            catch (TimeoutException)
            {
                throw new InvalidOperationException("监测目标窗口画面超时，未使用旧画面点击。");
            }
        }
        return false;
    }
}
