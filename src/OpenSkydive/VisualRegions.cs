using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// Local geometric observations. No action, application, or rule is required
// to sample them. The same representation is used for live and past frames.
internal sealed class VisualRegions(int[] area)
{
    int[] queue=[];
    byte[] seen=[];
    internal readonly record struct Patch(int X, int Y, int W, int H, int Color)
    {
        public bool Same(Patch p) => Math.Abs(X-p.X)<=2 && Math.Abs(Y-p.Y)<=2 &&
            Math.Abs(W-p.W)<=Math.Max(2,W/5) && Math.Abs(H-p.H)<=Math.Max(2,H/5);
        public bool Matches(Patch p) => Same(p) && Delta(Color,p.Color)<36;
    }

    static int Color(Sample frame, int at)
    {
        int i = at * 3;
        var a = frame.Pixels;
        return a[i] | (a[i+1] << 8) | (a[i+2] << 16);
    }

    internal static int Delta(int a, int b) => Math.Abs((a & 255) - (b & 255)) +
        Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a >> 16) - (b >> 16));

    // Locate distinct solid regions at any position. Neighbouring pixels near
    // an antialiased edge can move independently, so take colour at the centre.
    internal List<Patch> Detect(Sample frame)
    {
        int w = frame.Width, h = frame.Height;
        // The region constrains actionable centres. A narrow proposal must
        // not crop the edges of the patches used to validate those centres.
        const int left=0,top=0;
        int right=w,bottom=h;
        if (seen.Length != w*h) { seen = new byte[w*h]; queue = new int[w*h]; }
        else Array.Clear(seen);
        List<Patch> tiles = [];
        for (int y = top; y < bottom; y++)
        for (int x = left; x < right; x++)
        {
            int origin = y*w+x;
            if (seen[origin] != 0) continue;
            int l=x, r=x, t=y, b=y, n=1;
            int color = Color(frame,origin);
            seen[origin]=1;
            queue[0]=origin;
            for (int j=0; j<n; j++)
            {
                int id=queue[j], px=id%w, py=id/w;
                l=Math.Min(l,px); r=Math.Max(r,px);
                t=Math.Min(t,py); b=Math.Max(b,py);
                if (px>left) Add(id-1);
                if (px+1<right) Add(id+1);
                if (py>top) Add(id-w);
                if (py+1<bottom) Add(id+w);
            }
            void Add(int id)
            {
                if (seen[id] != 0 || Delta(Color(frame,id),color)>14) return;
                seen[id]=1;
                queue[n++]=id;
            }
            int tw=r-l+1, th=b-t+1;
            if (tw<6 || th<6 || tw>th*6 || th>tw*6 || n<tw*th*.54 ||
                l==left || r==right-1 || t==top || b==bottom-1) continue;
            int cx=(l+r)/2, cy=(t+b)/2;
            if (!Inside(cx,cy,w,h) || Delta(Color(frame,cy*w+cx),color)>22) continue;
            tiles.Add(new(cx,cy,tw,th,Color(frame,cy*w+cx)));
            if (tiles.Count>320) return [];
        }
        return tiles;
    }

    internal bool Inside(int x,int y,int w,int h) => x*1000>area[0]*w && x*1000<area[2]*w &&
        y*1000>area[1]*h && y*1000<area[3]*h;
}
