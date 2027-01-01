using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// A thumbnail is evidence only when its content matches the one file we
// pasted. Neither a generic image icon nor a change anywhere in the chat
// qualifies. The reference pixels never enter the model request.
internal static class AttachmentPreview
{
    internal static Sample? Load(string path)
    {
        try
        {
            using var stream=File.OpenRead(path);
            var frame=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
            return (long)frame.PixelWidth*frame.PixelHeight<=20_000_000 ? Sample.From(frame) : null;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FormatException or
            ArgumentException or System.Runtime.InteropServices.COMException) { return null; }
    }

    // Mean colour per cell preserves thin marks better than sampling points.
    // Compare contrast independently of brightness, but reject a blank image
    // and materially different colours. Mask the corners of rounded tiles
    // but keep marks near the middle of each edge.
    const int MinimumSide=14;
    static bool Describe(Sample s,int left,int top,int w,int h,int grid,Span<double> cells,Span<double> means)
    {
        means.Clear();
        int n=0;
        for (int y=0;y<grid;y++)
        for (int x=0;x<grid;x++)
        {
            if ((y==0 || y==grid-1) && (x==0 || x==grid-1)) continue;
            // Fractional coverage prevents an entire stroke moving to a
            // different bin when the thumbnail is only 1-2 pixels per cell.
            int l=x*w, t=y*h, r=l+w, b=t+h;
            long p=0,q=0,u=0;
            for (int j=t/grid;j*grid<b;j++)
            for (int i=l/grid;i*grid<r;i++)
            {
                var weight=(Math.Min((i+1)*grid,r)-Math.Max(i*grid,l))*
                    (Math.Min((j+1)*grid,b)-Math.Max(j*grid,t));
                int offset=((top+j)*s.Width+left+i)*3;
                p+=weight*s.Pixels[offset]; q+=weight*s.Pixels[offset+1]; u+=weight*s.Pixels[offset+2];
            }
            double count=(r-l)*(b-t);
            means[0]+=cells[n++]=p/count;
            means[1]+=cells[n++]=q/count;
            means[2]+=cells[n++]=u/count;
        }
        for (int c=0;c<3;c++) means[c]/=n/3;
        double energy=0;
        for (int i=0;i<n;i++)
        {
            cells[i]-=means[i%3];
            energy+=cells[i]*cells[i];
        }
        if (energy<2*n) return false;
        double length=Math.Sqrt(energy);
        for (int i=0;i<n;i++) cells[i]/=length;
        return true;
    }

    internal static bool Matches(Sample source,Sample view,int[]? box)
        => Matches(source,view,box,out _);
    internal static bool Matches(Sample source,Sample view,int[]? box,out double best)
        => Compare(source,view,box,.79,out best);

    // A scrollable editor may expose only the top or bottom of a tile.
    // Use the original aspect ratio to infer the hidden part. Never search
    // arbitrary subimages or accept a narrow strip of a larger attachment.
    internal static bool MatchesEdge(Sample source,Sample view,int[] box,bool bottom)
    {
        double w=(box[2]-box[0])*view.Width/1000d, h=(box[3]-box[1])*view.Height/1000d;
        double visible=h*source.Width/(w*source.Height);
        if (w<32 || h<24 || visible is <.5 or >=.98) return false;
        int rows=(int)Math.Round(source.Height*visible);
        int bytes=source.Width*3*rows;
        var part=new Sample(source.Width,rows,source.Pixels.AsSpan(bottom?source.Pixels.Length-bytes:0,bytes).ToArray());
        return Compare(part,view,box,.88,out _);
    }

    static bool Compare(Sample source,Sample view,int[]? box,double minimum,out double best)
    {
        best = 0;
        if (box is not [int l,int t,int r,int b] || l<0 || t<0 || r>1000 || b>1000 || r<=l || b<=t ||
            source.Width<MinimumSide || source.Height<MinimumSide) return false;
        double w=(r-l)*view.Width/1000d, h=(b-t)*view.Height/1000d;
        if (w<MinimumSide || h<MinimumSide || w/h*source.Height/source.Width is <.78 or >1.28) return false;
        int grid=Math.Clamp((int)Math.Min(w,h)/3,8,14);
        int size=(grid*grid-4)*3;
        Span<double> refCells=stackalloc double[size], cells=stackalloc double[size];
        Span<double> refMeans=stackalloc double[3], means=stackalloc double[3];
        // Match the renderer's bandwidth when it shrinks a large image to a
        // tiny tile. Area averages alone leave thin edges artificially sharp.
        if (Math.Max(w,h)<72 && source.Width>2*w && source.Height>2*h)
        {
            var bitmap=BitmapSource.Create(source.Width,source.Height,96,96,PixelFormats.Bgr24,null,source.Pixels,source.Width*3);
            source=Sample.From(new TransformedBitmap(bitmap,
                new ScaleTransform(Math.Round(w)/source.Width,Math.Round(h)/source.Height)));
        }
        if (!Describe(source,0,0,source.Width,source.Height,grid,refCells,refMeans)) return false;
        double cx=(l+r)*view.Width/2000d, cy=(t+b)*view.Height/2000d;
        // Bound both the search and location error to the reported preview.
        ReadOnlySpan<int> offsets=[0,-1,1,-2,2];
        foreach (int scale in offsets)
        foreach (int dx in offsets)
        foreach (int dy in offsets)
        {
            int width=(int)Math.Round(w*(1+scale*.05)),height=(int)Math.Round(h*(1+scale*.05));
            int left=(int)Math.Round(cx+dx*w*.04-width/2d), top=(int)Math.Round(cy+dy*h*.04-height/2d);
            if (width<MinimumSide || height<MinimumSide || left<0 || top<0 || left+width>view.Width || top+height>view.Height ||
                !Describe(view,left,top,width,height,grid,cells,means) ||
                Math.Abs(means[0]-refMeans[0])+Math.Abs(means[1]-refMeans[1])+Math.Abs(means[2]-refMeans[2])>72)
                continue;
            double correlation=0;
            for (int i=0;i<size;i++) correlation+=refCells[i]*cells[i];
            best=Math.Max(best,correlation);
            if (correlation>=minimum) return true;
        }
        return false;
    }
}
