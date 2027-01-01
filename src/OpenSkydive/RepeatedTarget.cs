using static OpenSkydive.Native;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// A short-lived template from one model-selected graphic on a plain surface.
// There is deliberately no application identity, predefined colour or shape.
internal sealed class RepeatedTarget
{
    readonly Sample original;
    readonly Box area;
    readonly int background;
    readonly int[] queue;
    readonly bool[] seen;
    Box template, previous;

    RepeatedTarget(Sample frame, Box region, int bg)
    {
        original = frame;
        area = region;
        background = bg;
        queue = new int[frame.Width * frame.Height];
        seen = new bool[queue.Length];
    }

    static int Colour(Sample s, int n) =>
        s.Pixels[n * 3] | s.Pixels[n * 3 + 1] << 8 | s.Pixels[n * 3 + 2] << 16;
    static int Difference(int a, int b) =>
        Math.Abs((a & 255) - (b & 255)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a >> 16) - (b >> 16));

    internal static RepeatedTarget? Learn(Sample frame, PointerRule rule)
    {
        if (rule is not { When:"match", Click:[var x,var y], Area:[var l,var t,var r,var b] } ||
            l < 0 || t < 0 || r > 1000 || b > 1000 ||
            x <= l || x >= r || y <= t || y >= b) return null;
        var region = new Box(l*frame.Width/1000, t*frame.Height/1000, r*frame.Width/1000, b*frame.Height/1000);
        if (region.Width < 32 || region.Height < 32) return null;
        var counts = new Dictionary<int,int>();
        int samples = 0, best = 0, bg = 0;
        for (int j=region.Top; j<region.Bottom; j+=3)
        for (int i=region.Left; i<region.Right; i+=3)
        {
            var colour = Colour(frame,j*frame.Width+i);
            int k = colour & 0xf8f8f8;
            int n = counts[k] = counts.GetValueOrDefault(k)+1;
            if (n > best) { best=n; bg=colour; }
            samples++;
        }
        if (best < samples * .65) return null;
        var tracker = new RepeatedTarget(frame,region,bg);
        var seed = new Pt(x*frame.Width/1000, y*frame.Height/1000);
        var objects = tracker.Components(frame);
        var near = objects.Where(box => Math.Abs(seed.X-box.Center.X) <= box.Width*.6 &&
            Math.Abs(seed.Y-box.Center.Y) <= box.Height*.6).ToArray();
        if (near.Length==0) return null;
        // One marker may be made of several disconnected layers. Only
        // collapse fully nested shapes that share the same centre.
        var selected=near.MaxBy(b=>b.Width*b.Height);
        if (near.Any(b=>b.Left<selected.Left || b.Right>selected.Right || b.Top<selected.Top ||
            b.Bottom>selected.Bottom || Math.Abs(b.Center.X-selected.Center.X)>1 ||
            Math.Abs(b.Center.Y-selected.Center.Y)>1)) return null;
        tracker.template = tracker.previous = selected;
        if (objects.Count(box => tracker.Matches(frame,box)) != 1) return null;
        return tracker;
    }

    // Foreground components include both filled shapes and thin outlines.
    List<Box> Components(Sample frame)
    {
        Array.Clear(seen);
        // Region estimates describe legal centres. Read across the
        // boundary to measure the whole graphic, never click outside it.
        int width = frame.Width, height = frame.Height;
        var boxes = new List<Box>();
        for (int y=0; y<height; y++)
        for (int x=0; x<width; x++)
        {
            int count = 0;
            void Add(int n)
            {
                if (seen[n]) return;
                seen[n] = true;
                if (Difference(Colour(frame,n),background) > 62) queue[count++] = n;
            }
            Add(y*width+x);
            if (count == 0) continue;
            int left=x, right=x, bottom=y;
            for (int i=0;i<count;i++)
            {
                int p=queue[i], col=p%width, row=p/width;
                left=Math.Min(left,col); right=Math.Max(right,col); bottom=Math.Max(bottom,row);
                if (col>0) Add(p-1);
                if (col+1<width) Add(p+1);
                if (row>0) Add(p-width);
                if (row+1<height) Add(p+width);
            }
            var box = new Box(left,y,right+1,bottom+1);
            if (!area.Contains(box.Center) || left==0 || y==0 || right+1==width || bottom+1==height ||
                box.Width < 6 || box.Height < 6 || box.Width*3 > area.Width || box.Height*3 > area.Height ||
                count < box.Width*box.Height*.14) continue;
            boxes.Add(box);
        }
        return boxes;
    }

    bool Matches(Sample frame, Box box)
    {
        if (Math.Abs(box.Width-template.Width)>Math.Max(2,template.Width/8) ||
            Math.Abs(box.Height-template.Height)>Math.Max(2,template.Height/8)) return false;
        int errors = 0, foreground=0;
        for (int y=0;y<template.Height;y++)
        for (int x=0;x<template.Width;x++)
        {
            int a=Colour(original,(template.Top+y)*original.Width+template.Left+x);
            int b=Colour(frame,(box.Top+(2*y+1)*box.Height/(2*template.Height))*frame.Width+
                box.Left+(2*x+1)*box.Width/(2*template.Width));
            if (Difference(a,background)>62 || Difference(b,background)>62) foreground++;
            if (Difference(a,b)>105) errors++;
        }
        return foreground>0 && errors <= foreground*.30;
    }

    internal bool StillVisible(Sample frame)
    {
        if (Matches(frame,previous)) return true;
        // At preview resolution a rounding difference of one pixel can
        // move the outline of a thin graphic across several samples.
        for (int dy=-1;dy<=1;dy++)
        for (int dx=-1;dx<=1;dx++)
        {
            if (dx==0 && dy==0) continue;
            var offset=new Box(previous.Left+dx,previous.Top+dy,previous.Right+dx,previous.Bottom+dy);
            if (offset.Left>=0 && offset.Top>=0 && offset.Right<=frame.Width && offset.Bottom<=frame.Height &&
                Matches(frame,offset)) return true;
        }
        return false;
    }

    // At low resolution, a shape next to a label or panel can merge
    // with it. Search for the learned patch independently of connectivity.
    // Accept only one distinct cluster and keep its centre inside the area.
    Box? LocatePatch(Sample frame)
    {
        int w=template.Width, h=template.Height;
        int left=Math.Max(w/2,area.Left), right=Math.Min(frame.Width-w+w/2+1,area.Right);
        int top=Math.Max(h/2,area.Top), bottom=Math.Min(frame.Height-h+h/2+1,area.Bottom);
        Box? best=null;
        int bestScore=int.MaxValue;
        for (int y=top;y<bottom;y++)
        for (int x=left;x<right;x++)
        {
            var box=new Box(x-w/2,y-h/2,x-w/2+w,y-h/2+h);
            int errors=0, score=0;
            for (int j=0;j<6 && errors<=5;j++)
            for (int i=0;i<6;i++)
            {
                int dx=(2*i+1)*w/12, dy=(2*j+1)*h/12;
                int a=Colour(original,(template.Top+dy)*original.Width+template.Left+dx);
                int b=Colour(frame,(box.Top+dy)*frame.Width+box.Left+dx);
                int d=Difference(a,b);
                score+=d;
                if (d>115 && ++errors>5) break;
            }
            if (errors>5 || score>2700 || !Matches(frame,box)) continue;
            if (best is { } found && !found.Contains(box.Center)) return null;
            if (score<bestScore) { bestScore=score; best=box; }
        }
        return best;
    }

    internal bool Contains(int[] point) => template.Contains(new(point[0]*original.Width/1000,point[1]*original.Height/1000));
    internal Step Point => new("point", Text:UiLang.Pick("同类目标","Matching target"),
        X:(previous.Left+previous.Right)*500/original.Width, Y:(previous.Top+previous.Bottom)*500/original.Height);

    // Never learn from a later detection. A score change, another object
    // appearing, or a stationary target alone cannot authorize a second hit.
    internal bool Advance(Sample frame)
    {
        if (frame.Width!=original.Width || frame.Height!=original.Height) return false;
        int changed=0;
        for (int y=area.Top;y<area.Bottom;y+=2)
        for (int x=area.Left;x<area.Right;x+=2)
            if (Difference(Colour(frame,y*frame.Width+x),Colour(original,y*frame.Width+x))>85) changed++;
        if (changed*4 > area.Width*area.Height*.12) return false;
        if (StillVisible(frame)) return false;
        var matches=Components(frame).Where(box=>Matches(frame,box)).Take(2).ToArray();
        if (matches.Length>1) return false;
        var candidate=matches.Length==1 ? matches[0] : LocatePatch(frame);
        if (candidate is not { } next || Math.Abs(previous.Center.X-next.Center.X) <= Math.Max(2,previous.Width/4) &&
            Math.Abs(previous.Center.Y-next.Center.Y) <= Math.Max(2,previous.Height/4)) return false;
        int cleared=0, total=0;
        for (int y=previous.Top;y<previous.Bottom;y++)
        for (int x=previous.Left;x<previous.Right;x++)
        {
            if (next.Contains(new(x,y))) continue;
            int p=y*frame.Width+x;
            total++;
            if (Difference(Colour(frame,p),background)<55) cleared++;
        }
        if (cleared < total*.75) return false;
        previous=next;
        return true;
    }
}
