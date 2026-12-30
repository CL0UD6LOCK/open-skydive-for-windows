using System.IO;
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
    // and materially different colours. Exclude the outer rim of rounded tiles.
    const int Grid=14;
    static bool Describe(Sample s,int left,int top,int w,int h,Span<double> cells,Span<double> means)
    {
        means.Clear();
        int n=0;
        for (int y=1;y<Grid-1;y++)
        for (int x=1;x<Grid-1;x++)
        {
            int l=left+x*w/Grid, t=top+y*h/Grid, r=left+(x+1)*w/Grid, b=top+(y+1)*h/Grid;
            int p=0,q=0,u=0;
            for (int j=t;j<b;j++)
            for (int i=(j*s.Width+l)*3,end=(j*s.Width+r)*3;i<end;i+=3)
            {
                p+=s.Pixels[i]; q+=s.Pixels[i+1]; u+=s.Pixels[i+2];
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
    {
        if (box is not [int l,int t,int r,int b] || l<0 || t<0 || r>1000 || b>1000 || r<=l || b<=t ||
            source.Width<Grid || source.Height<Grid) return false;
        double w=(r-l)*view.Width/1000d, h=(b-t)*view.Height/1000d;
        if (w<Grid || h<Grid || w/h*source.Height/source.Width is <.78 or >1.28) return false;
        const int size=(Grid-2)*(Grid-2)*3;
        Span<double> refCells=stackalloc double[size], cells=stackalloc double[size];
        Span<double> refMeans=stackalloc double[3], means=stackalloc double[3];
        if (!Describe(source,0,0,source.Width,source.Height,refCells,refMeans)) return false;
        double cx=(l+r)*view.Width/2000d, cy=(t+b)*view.Height/2000d;
        // Bound both the search and location error to the reported preview.
        for (int scale=-2;scale<=2;scale++)
        for (int dx=-2;dx<=2;dx++)
        for (int dy=-2;dy<=2;dy++)
        {
            int width=(int)Math.Round(w*(1+scale*.05)),height=(int)Math.Round(h*(1+scale*.05));
            int left=(int)Math.Round(cx+dx*w*.04-width/2d), top=(int)Math.Round(cy+dy*h*.04-height/2d);
            if (width<Grid || height<Grid || left<0 || top<0 || left+width>view.Width || top+height>view.Height ||
                !Describe(view,left,top,width,height,cells,means) ||
                Math.Abs(means[0]-refMeans[0])+Math.Abs(means[1]-refMeans[1])+Math.Abs(means[2]-refMeans[2])>72)
                continue;
            double correlation=0;
            for (int i=0;i<size;i++) correlation+=refCells[i]*cells[i];
            if (correlation>=.79) return true;
        }
        return false;
    }
}
