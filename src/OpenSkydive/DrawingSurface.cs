namespace OpenSkydive;

// Look for a large, mostly flat sheet surrounded by contrasting UI. This is a
// planning hint and a stroke boundary, never evidence for clicking a control.
internal static class DrawingSurface
{
    internal static Native.Box? Estimate(FrameWatch.Sample? frame)
    {
        if (frame == null || frame.Width < 64 || frame.Height < 64) return null;
        int w=frame.Width,h=frame.Height;
        var data=frame.Pixels;
        int Pixel(int x,int y)
        {
            int offset=(y*w+x)*3;
            return data[offset] | data[offset+1]<<8 | data[offset+2]<<16;
        }
        int[] seeds=[Pixel(w/2,h/2),Pixel(2*w/5,h/2),Pixel(3*w/5,h/2),
            Pixel(w/2,2*h/5),Pixel(w/2,3*h/5)];
        int color=seeds.OrderByDescending(c=>seeds.Count(s=>s==c)).First();
        bool Same(int x,int y)
        {
            int p=Pixel(x,y);
            return Math.Abs((p&255)-(color&255))<10 && Math.Abs(((p>>8)&255)-((color>>8)&255))<10 &&
                Math.Abs((p>>16)-(color>>16))<10;
        }
        bool Row(int y) => Enumerable.Range(w/3,w/3).Count(x=>Same(x,y))>w/5;
        bool Column(int x) => Enumerable.Range(h/3,h/3).Count(y=>Same(x,y))>h/5;
        static int Edge(int length,int dir,Func<int,bool> matches)
        {
            int misses=0;
            for (int i=length/2;i>=0 && i<length;i+=dir)
            {
                misses=matches(i) ? 0 : misses+1;
                if (misses==4) return i-dir*4;
            }
            return -1;
        }
        int l=Edge(w,-1,Column),r=Edge(w,1,Column),t=Edge(h,-1,Row),b=Edge(h,1,Row);
        if(l<1 || t<1 || r-l<w/3 || b-t<h/3) return null;
        int filled=0;
        for(int y=t;y<b;y+=2)
        for(int x=l;x<r;x+=2) if(Same(x,y)) filled++;
        if(filled*4 < (r-l)*(b-t)*0.75) return null;
        return new Native.Box(1000*(l+2)/w,1000*(t+2)/h,1000*(r-1)/w,1000*(b-1)/h);
    }
}
