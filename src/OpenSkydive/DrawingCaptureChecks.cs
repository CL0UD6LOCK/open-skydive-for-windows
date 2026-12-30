using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenSkydive;

internal static class DrawingCaptureChecks
{
    internal static void Run()
    {
        const int w=401,h=301;
        static BitmapSource Frame(byte[] data) =>
            BitmapSource.Create(w,h,96,96,PixelFormats.Bgr24,null,data,w*3);
        static void Reject(BitmapSource start,BitmapSource end,Step[] marks,string test)
        {
            try { DrawingCapture.Extract(start,end,marks); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Unexpected drawing export: "+test);
        }
        static void Paint(byte[] data,int x,int y,int width,int height,byte color)
        {
            for (int row=y;row<y+height;row++) Array.Fill(data,color,3*(row*w+x),3*width);
        }
        // Sheet extends below and to the right of the viewport. A floating
        // palette lies in the ideal whitespace, not inside the new art.
        byte[] blank=new byte[w*h*3];
        Paint(blank,35,80,w-35,h-80,255);
        Paint(blank,50,90,80,170,80);
        var start=Frame(blank);
        var line=new Step("drag",X:350,Y:400,EndX:350,EndY:400)
            { Points=[[350,400],[750,400],[750,800],[350,800],[350,400]] };
        var ink=blank.ToArray();
        Paint(ink,140,120,161,2,0);
        Paint(ink,140,239,161,2,0);
        Paint(ink,140,120,2,121,0);
        Paint(ink,299,120,2,121,0);
        Paint(ink,40,15,30,10,150); // unrelated title/toolbar changes
        var outline=Frame(ink);
        var crop=DrawingCapture.Extract(start,outline,[line]);
        var group=StrokeGeometry.Group(new Step("stroke",Text:"details"),
            "M 400 500 L 400 520 M 600 500 L 600 520 M 450 600 L 550 600")!;
        var first=group with {NextStroke=null};
        var second=group.NextStroke! with {NextStroke=null};
        if (StrokeGeometry.SkipRepeatedPrefix(group,[first])!=group.NextStroke ||
            StrokeGeometry.SkipRepeatedPrefix(group,[first,second])!=group.NextStroke!.NextStroke ||
            StrokeGeometry.SkipRepeatedPrefix(group,[first,second,group.NextStroke.NextStroke!])!=group ||
            StrokeGeometry.SkipRepeatedPrefix(group,[second])!=group)
            throw new Exception("Repeated prefix discarded new absolute strokes or replayed a whole group");
        var data=new byte[crop.PixelWidth*crop.PixelHeight*3];
        crop.CopyPixels(data,crop.PixelWidth*3,0);
        if (!crop.IsFrozen || crop.PixelWidth<=161 || crop.PixelHeight<=121 ||
            data.Any(c=>c is not (0 or 255)) || data.Count(c=>c==0)!=3*(161*4+117*4))
            throw new Exception("Drawing export included UI or clipped a mark");
        var fill=new Step("point",X:500,Y:500){ CanvasDab=true };
        if (!StrokeGeometry.Describe(fill).EndsWith("[500,500,500,500]") ||
            !StrokeGeometry.Describe(new Step("drag",X:610,Y:200,EndX:360,EndY:760)).EndsWith("[360,200,610,760]"))
            throw new Exception("Canvas actions lost their locations across tool changes.");
        var filled=ink.ToArray();
        Paint(filled,142,122,157,117,112);
        _=DrawingCapture.Extract(start,Frame(filled),[line,fill]);
        _=DrawingCapture.Extract(start,outline,[line with { Points=null, EndX=750,EndY=800 }]);
        Reject(start,outline,[line,fill],"missing interior mark");
        Reject(start,Frame(filled),[line],"unexpected interior content");
        Reject(start,start,[line],"blank");
        Reject(start,outline,[],"no marks");
        Reject(start,outline,[line with { Mouse="middle" }],"pan");
        Reject(start,crop,[line],"geometry changed");
        var original=blank.ToArray();
        Paint(original,190,165,1,1,0);
        var area=DrawingCapture.ClearArea(start,default,line);
        DrawingCapture.CheckFill(outline,area,fill);
        var gap=ink.ToArray();
        Paint(gap,201,120,1,2,255);
        try { DrawingCapture.CheckFill(Frame(gap),area,fill); throw new Exception("Missed single pixel leak"); }
        catch (OpenFillException) { }
        var observed=new int[w*h];
        DrawingCapture.CheckFill(Frame(filled),area,fill,observed);
        var divided=filled.ToArray();
        Paint(divided,200,120,1,121,0);
        var divider=new Step("drag",X:500,Y:400,EndX:500,EndY:800);
        _=DrawingCapture.Extract(start,Frame(divided),[line,fill,divider],observed:observed);
        Paint(divided,165,164,10,10,80);
        try { DrawingCapture.Extract(start,Frame(divided),[line,fill,divider],observed:observed);
            throw new Exception("Old fill authorized unrelated content"); }
        catch (InvalidOperationException) { }
        if (area.IsEmpty || DrawingCapture.ClearArea(start,area,fill)!=area) throw new Exception("Lost blank area");
        try { DrawingCapture.ClearArea(Frame(original),default,line); throw new Exception("Drawing over existing work"); }
        catch (TargetUnavailableException) { }
        Reject(Frame(original),outline,[line],"pre-existing ink");
        var popup=ink.ToArray();
        Paint(popup,160,156,20,40,53);
        Reject(start,Frame(popup),[line],"unrelated popup");
        var hover=ink.ToArray();
        Paint(hover,209,159,4,4,0);
        Reject(start,Frame(hover),[line],"unrelated dot");
        var clean=DrawingCapture.Extract(start,Frame(hover),[line],new(211,161));
        var check=new byte[data.Length];
        clean.CopyPixels(check,clean.PixelWidth*3,0);
        if (!data.AsSpan().SequenceEqual(check)) throw new Exception("Leaked pointer preview");
        try { DrawingCapture.Extract(start,Frame(popup),[line],new(166,165)); throw new Exception("Removed actual content"); }
        catch (InvalidOperationException) { }
        var partial=blank.ToArray();
        Paint(partial,140,120,161,2,0);
        Reject(start,Frame(partial),[line],"partial drag");
        Paint(ink,140,120,1,h-120,0);
        Reject(start,Frame(ink),[line],"clipped stroke");
    }
}
