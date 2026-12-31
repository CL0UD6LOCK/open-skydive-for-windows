using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed class OpenFillException() : TargetUnavailableException(UiLang.Pick(
    "填色会越过轮廓，未落笔。", "Fill would spill outside the outline. No click sent."));

// A sheet can be larger than the viewport. Anchor the crop to the actual
// gestures, not the viewport edges, and copy only pixels that were blank
// before the first mark. Both frames must come from the same window.
internal static class DrawingCapture
{
    internal sealed class Incomplete(string message) : InvalidOperationException(message);
    static InvalidOperationException Unverified() => new(UiLang.Pick(
        "未能从空白画布核实本次绘图，未发送窗口截图。",
        "Could not isolate the new drawing on a blank canvas. No window screenshot was sent."));

    static Pt[] Trace(int w,int h, Step step)
    {
        Pt Pixel(int x,int y)
        {
            if (x is <0 or >1000 || y is <0 or >1000) throw Unverified();
            return new(((w-1)*x+500)/1000,((h-1)*y+500)/1000);
        }
        return step switch
        {
            { Mouse:"left", Button:null, Op:"point", CanvasDab:true } s => [Pixel(s.X,s.Y)],
            { Mouse:"left", Button:null, Op:"drag", Points:null } s => [Pixel(s.X,s.Y), Pixel(s.EndX,s.EndY)],
            _ when WindowImage.ValidStroke(step) => step.Points!.Select(p=>Pixel(p[0],p[1])).ToArray(),
            _ => throw Unverified()
        };
    }

    // Check the proposed footprint against the original sheet before
    // pressing the button. Don't mistake our own earlier strokes for old ink.
    internal static Int32Rect ClearArea(BitmapSource before,Int32Rect prior,Step step)
    {
        int w=before.PixelWidth,h=before.PixelHeight;
        var path=Trace(w,h,step);
        int l=path.Min(p=>p.X)-4,t=path.Min(p=>p.Y)-4,r=path.Max(p=>p.X)+5,b=path.Max(p=>p.Y)+5;
        if (!prior.IsEmpty)
        {
            l=Math.Min(l,prior.X); t=Math.Min(t,prior.Y);
            r=Math.Max(r,prior.X+prior.Width); b=Math.Max(b,prior.Y+prior.Height);
        }
        var area=new Int32Rect(l,t,r-l,b-t);
        if (area==prior) return prior;
        if (l>=0 && t>=0 && r<=w && b<=h)
        {
            var bytes=Read(before,area);
            if (bytes.AsSpan(3).SequenceEqual(bytes.AsSpan(0,bytes.Length-3))) return area;
        }
        throw new TargetUnavailableException(UiLang.Pick("所选范围已有内容，请在空白区域重新布局。","Place the drawing in a blank area."));
    }

    static byte[] Read(BitmapSource src,Int32Rect rect)
    {
        if (src.Format!=PixelFormats.Bgr24) src=new FormatConvertedBitmap(src,PixelFormats.Bgr24,null,0);
        var data=new byte[rect.Width*rect.Height*3];
        src.CopyPixels(rect,data,rect.Width*3,0);
        return data;
    }

    // Check an interior fill at native resolution. A single missing pixel
    // can connect its seed to the margin even when the preview looks closed.
    internal static void CheckFill(BitmapSource frame, Int32Rect area, Step step, int[]? observed=null)
    {
        int w=frame.PixelWidth, h=frame.PixelHeight;
        var seed=Trace(w,h,step).Single();
        int width=area.Width, height=area.Height;
        var data=Read(frame,area);
        int start=(seed.Y-area.Y)*width+seed.X-area.X;
        var seen=new bool[width*height];
        Queue<int> queue=new();
        void Visit(int i)
        {
            if (seen[i] || !data.AsSpan(3*i,3).SequenceEqual(data.AsSpan(3*start,3))) return;
            seen[i]=true;
            queue.Enqueue(i);
        }
        Visit(start);
        while (queue.TryDequeue(out int i))
        {
            if (i<width || i>=width*(height-1) || i%width==0 || i%width==width-1)
            {
                if (observed!=null) throw Unverified();
                throw new OpenFillException();
            }
            Visit(i-1); Visit(i+1); Visit(i-width); Visit(i+width);
        }
        if (observed==null) return;
        // A later stroke can divide the region or cover the seed. Remember
        // only the exact pixels reachable immediately after this fill.
        int color=data[3*start] | data[3*start+1]<<8 | data[3*start+2]<<16;
        for (int i=0;i<seen.Length;i++)
            if (seen[i]) observed[(area.Y+i/width)*w+area.X+i%width]=color+1;
    }

    internal static BitmapSource Extract(BitmapSource before, BitmapSource after, IReadOnlyList<Step> marks,
        Pt? hover=null, int[]? observed=null)
    {
        int w=before.PixelWidth, h=before.PixelHeight;
        if (marks.Count==0 || after.PixelWidth!=w || after.PixelHeight!=h || (long)w*h>20_000_000)
            throw Unverified();
        var traces=marks.Select(s=>Trace(w,h,s)).ToArray();
        var all=traces.SelectMany(t=>t).ToArray();
        int l=all.Min(p=>p.X), r=all.Max(p=>p.X), t=all.Min(p=>p.Y), b=all.Max(p=>p.Y);
        int span=Math.Max(r-l,b-t);
        int pad=Math.Min(Math.Clamp(span/10,16,160),Math.Min(Math.Min(l,t),Math.Min(w-r-1,h-b-1)));
        if (pad<4) throw Unverified();
        var region=new Int32Rect(l-pad,t-pad,r-l+1+2*pad,b-t+1+2*pad);
        int width=region.Width, height=region.Height;
        var paper=Read(before,region);
        var ink=Read(after,region);
        static int Color(byte[] a,int i) => a[3*i] | a[3*i+1]<<8 | a[3*i+2]<<16;
        int background=Color(paper,pad*width+pad);
        int Index(Pt p) => (p.Y-region.Y)*width+p.X-region.X;
        // Shrink the optional whitespace if the initial view has a nearby
        // toolbar or border. A prior mark *inside* the drawing is never OK.
        int trim=0;
        for (int i=0;i<width*height;i++)
        {
            if (Color(paper,i)==background) continue;
            int x=i%width, y=i/width;
            trim=Math.Max(trim,1+Math.Min(Math.Min(x,width-1-x),Math.Min(y,height-1-y)));
            if (pad-trim<4) throw Unverified();
        }

        var allowed=new bool[width*height];
        int radius=Math.Clamp(Math.Min(w,h)/70,5,24);
        bool ChangedNear(Pt p)
        {
            int x=p.X-region.X, y=p.Y-region.Y;
            int reach=Math.Min(radius,pad-trim);
            for (int row=y-reach;row<=y+reach;row++)
            for (int col=x-reach;col<=x+reach;col++)
                if (Color(ink,row*width+col)!=background) return true;
            return false;
        }
        void Cover(Pt a,Pt z)
        {
            int left=Math.Max(0,Math.Min(a.X,z.X)-region.X-radius);
            int right=Math.Min(width-1,Math.Max(a.X,z.X)-region.X+radius);
            int top=Math.Max(0,Math.Min(a.Y,z.Y)-region.Y-radius);
            int bottom=Math.Min(height-1,Math.Max(a.Y,z.Y)-region.Y+radius);
            for (int y=top;y<=bottom;y++) Array.Fill(allowed,true,y*width+left,right-left+1);
        }
        for (int k=0;k<traces.Length;k++)
        {
            var trace=traces[k];
            // A finished outline must not hide a missed interior stroke.
            // For a shape tool the endpoints only describe its bounding
            // box (an ellipse needn't leave ink at either corner).
            if ((marks[k].Points!=null || trace.Length==1) && trace.Count(ChangedNear)*2<trace.Length)
                throw new Incomplete($"第 {k+1} 笔附近未见预期内容。核对当前成品，只补缺失部分，不重复已生效的操作。");
            if (marks[k].Points==null) Cover(trace[0],trace[^1]); // shape bounds or a single dab
            else
            {
                Pt previous=trace[0];
                foreach (var p in WindowImage.StrokePath(trace))
                {
                    Cover(previous,p);
                    previous=p;
                }
            }
        }
        // A fill may reach far from its click. Only the connected region
        // of that exact new colour may extend beyond the stroke corridor.
        bool[]? filled=null;
        foreach (var dab in traces.Where(path=>path.Length==1))
        {
            int start=Index(dab[0]), color=Color(ink,start);
            if (color==background || filled?[start]==true) continue;
            filled ??= new bool[allowed.Length];
            filled[start]=true;
            Queue<int> todo=new();
            todo.Enqueue(start);
            void Visit(int i)
            {
                if (filled[i] || Color(ink,i)!=color) return;
                filled[i]=true;
                allowed[i]=true;
                todo.Enqueue(i);
            }
            while (todo.TryDequeue(out int i))
            {
                if (i%width==0 || i%width==width-1 || i<width || i>=width*(height-1)) throw Unverified();
                Visit(i-1); Visit(i+1); Visit(i-width); Visit(i+width);
            }
        }
        // Some editors render a small brush preview under the restored
        // system pointer even in a window-only capture. Only discard it
        // over previously blank pixels, outside all dispatched marks.
        if (hover is { } cursor)
        {
            int cx=cursor.X-region.X,cy=cursor.Y-region.Y;
            const int radiusLimit=6;
            if (cx>=radiusLimit && cy>=radiusLimit && cx<width-radiusLimit && cy<height-radiusLimit &&
                Color(ink,cy*width+cx)!=background)
            {
                bool isolated=true;
                for(int y=cy-radiusLimit;y<=cy+radiusLimit && isolated;y++)
                for(int x=cx-radiusLimit;x<=cx+radiusLimit;x++)
                {
                    int i=y*width+x;
                    if (allowed[i] || Color(paper,i)!=background ||
                        (Math.Abs(x-cx)==radiusLimit || Math.Abs(y-cy)==radiusLimit) && Color(ink,i)!=background)
                    { isolated=false; break; }
                }
                if (isolated)
                    for(int y=cy-radiusLimit;y<=cy+radiusLimit;y++)
                    {
                        int offset=(y*width+cx-radiusLimit)*3;
                        Buffer.BlockCopy(paper,offset,ink,offset,(radiusLimit*2+1)*3);
                    }
            }
        }
        int count=0, leftmost=w, rightmost=0, topmost=h, bottommost=0;
        for (int y=trim;y<height-trim;y++)
        for (int x=trim;x<width-trim;x++)
        {
            int i=y*width+x;
            if (Color(ink,i)==background) continue;
            if ((!allowed[i] && observed?[(region.Y+y)*w+region.X+x]!=Color(ink,i)+1) ||
                x<=trim+1 || y<=trim+1 || x>=width-trim-2 || y>=height-trim-2)
                throw Unverified();
            count++;
            leftmost=Math.Min(leftmost,x);
            rightmost=Math.Max(rightmost,x);
            topmost=Math.Min(topmost,y);
            bottommost=Math.Max(bottommost,y);
        }
        // A pointer preview or a single stray dot isn't a completed drag.
        if (count<Math.Max(3,span/4) || leftmost>pad+radius || topmost>pad+radius ||
            rightmost<width-1-pad-radius || bottommost<height-1-pad-radius)
            throw new Incomplete($"成品范围与操作不符，核对缺失或未生效的部分，勿重复已有内容。预期边界像素 [{l},{t},{r},{b}]，实际 [{region.X+leftmost},{region.Y+topmost},{region.X+rightmost},{region.Y+bottommost}]。");
        int cw=width-2*trim, ch=height-2*trim;
        if (trim!=0)
            for (int row=0;row<ch;row++)
                Buffer.BlockCopy(ink,((row+trim)*width+trim)*3,ink,row*cw*3,cw*3);
        var result=BitmapSource.Create(cw,ch,96,96,PixelFormats.Bgr24,null,ink,cw*3);
        result.Freeze();
        return result;
    }
}
