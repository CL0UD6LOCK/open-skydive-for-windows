using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// A short-lived contrast mask for a single repeated rule. Learn only from
// waiting -> dispatched stimulus -> return to waiting. Never infer click
// coordinates, colors, repeats or a clock-based trigger from previous trials.
internal sealed class CueProfile
{
    readonly List<int> sites=[];
    Sample? idle;
    int required;
    internal bool Confirmed { get; private set; }

    static int Distance(Sample a,Sample b,int i) =>
        Math.Abs(a.Pixels[i]-b.Pixels[i])+Math.Abs(a.Pixels[i+1]-b.Pixels[i+1])+
        Math.Abs(a.Pixels[i+2]-b.Pixels[i+2]);

    static bool Signal(Sample frame,Sample background,PointerRule rule,int i) =>
        Distance(frame,background,i)>130 && (rule.Color==null ||
            PointerProgram.IsColor(rule.Color,frame.Pixels[i+2],frame.Pixels[i+1],frame.Pixels[i]));

    internal void Dispatched(Sample? background,Sample frame,PointerRule rule)
    {
        if (background==null || idle!=null || frame.Width!=background.Width || frame.Height!=background.Height) return;
        int[] a=rule.Area;
        int l=a[0]*frame.Width/1000,t=a[1]*frame.Height/1000;
        int r=a[2]*frame.Width/1000,b=a[3]*frame.Height/1000;
        int total=0;
        for(int y=t;y<b;y+=Math.Max(1,(b-t)/24))
        for(int x=l;x<r;x+=Math.Max(1,(r-l)/24))
        {
            int i=(y*frame.Width+x)*3;
            total++;
            if(Signal(frame,background,rule,i)) sites.Add(i);
        }
        // Require a strong full-area example. Never feed a weaker match back
        // as a new template, which could shrink the mask on every iteration.
        if(sites.Count<24 || sites.Count<total*.55) { sites.Clear(); return; }
        // A full-area first example must not raise the original trigger threshold.
        required=(int)Math.Ceiling(Math.Min(sites.Count*.72,total*.55));
        idle=background;
    }

    internal bool Reset(Sample frame)
    {
        if(idle==null) return true;
        int restored=0;
        foreach(int i in sites)
            if(Distance(frame,idle,i)<85) restored++;
        if(restored<sites.Count*.88) return false;
        Confirmed=true;
        return true;
    }

    internal bool Matches(Sample frame,PointerRule rule)
    {
        if(!Confirmed) return false;
        int votes=0;
        foreach(int i in sites)
            if(Signal(frame,idle!,rule,i)) votes++;
        return votes>=required;
    }
}
