using System.IO;
using System.Windows.Media.Imaging;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// Model-authored, bounded visual queries. Inputs are local snapshots, output
// is a candidate region. No instruction can inject input or access a path.
internal sealed class VisualProbeProgram(SkillLibrary? library=null)
{
    static readonly string[] Operations = ["box", "detail", "delta"];
    readonly Dictionary<string,string> preferredByContext=new();
    sealed record MatchEvidence(SkillCode Winner,SkillCode? Miss);
    MatchEvidence? currentMatch,submittedDraft;
    internal void BeginObservation() => currentMatch=null;
    internal void Submitted()
    {
        submittedDraft=currentMatch;
        currentMatch=null;
    }
    internal void Verified()
    {
        // Only a verified outgoing result supplies feedback. Draft and receipt
        // may require different methods, or the receipt may be text-only.
        foreach(var match in new[]{submittedDraft,currentMatch})
        {
            if(match==null) continue;
            if(match.Miss!=null) library?.Result(match.Miss,false);
            library?.Result(match.Winner,true);
        }
        currentMatch=submittedDraft=null;
    }
    internal string? LastHit { get; private set; }
    internal int Attempts { get; private set; }
#if DEVTOOLS
    internal int[]? Measured {get;private set;}
#endif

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

    // A white tile on a pale editor can have only a few levels of contrast.
    // Estimate its extent from dense changed rows/columns rather than ink.
    // Only inside a reviewed, single draft, with a matching pre-paste frame.
    static int[]? Tile(Sample before,Sample after,int[] area,CancellationToken ct)
    {
        int w=after.Width,h=after.Height;
        if (!Valid(area) || before.Width!=w || before.Height!=h) return null;
        int[] cols=new int[w],rows=new int[h];
        int count=0;
        for (int y=area[1]*h/1000;y<area[3]*h/1000;y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x=area[0]*w/1000;x<area[2]*w/1000;x++)
            {
                int i=3*(y*w+x);
                if (Math.Abs(after.Pixels[i]-before.Pixels[i])+Math.Abs(after.Pixels[i+1]-before.Pixels[i+1])+
                    Math.Abs(after.Pixels[i+2]-before.Pixels[i+2])<18) continue;
                cols[x]++; rows[y]++; count++;
            }
        }
        int cx=Math.Max(6,cols.Max()/4),cy=Math.Max(6,rows.Max()/4);
        int left=Array.FindIndex(cols,n=>n>=cx),right=Array.FindLastIndex(cols,n=>n>=cx)+1;
        int top=Array.FindIndex(rows,n=>n>=cy),bottom=Array.FindLastIndex(rows,n=>n>=cy)+1;
        int size=(right-left)*(bottom-top);
        if(left<0 || top<0 || right-left<20 || bottom-top<20 || count<size*.72 || count>size*1.08) return null;
        return [(left*1000+w/2)/w,(top*1000+h/2)/h,(right*1000+w/2)/w,(bottom*1000+h/2)/h];
    }

    // The last method that proved a match gets first try in this run. Every
    // invocation still recomputes both positive and negative evidence.
    internal int[]? FindNew(Sample reference, Snapshot before, Snapshot current, int[]? box,
        int[]? area, bool newSurface, string[]? probes, CancellationToken ct, bool draft)
    {
        BeginObservation();
        LastHit = null;
        Attempts = 0;
#if DEVTOOLS
        Measured=null;
#endif
        if (current.LocalFrame == null || !newSurface && (before.Bounds != current.Bounds ||
            before.LocalFrame == null || before.LocalFrame.Identical(current.LocalFrame))) return null;
        if (!Valid(box) && !Valid(area)) return null;
        bool small=Valid(box) && Math.Min((box![2]-box[0])*current.LocalFrame.Width,
            (box[3]-box[1])*current.LocalFrame.Height)<32000;
        string context=(small?"small ":"")+(draft?"draft":"receipt");
        var known=library?.Candidates("preview",c=>c.PreviewContext==context).FirstOrDefault();
        var preferred=preferredByContext.GetValueOrDefault(context) ?? known?.Probe ??
            library?.Candidates("preview",c=>c.PreviewContext==null).FirstOrDefault()?.Probe;
        bool triedKnown=false;
        void Matched(string op)
        {
            preferredByContext[context]=LastHit=op;
            var family=op switch {"tile"=>"delta","fit"=>"detail",_=>op};
            currentMatch=new(new SkillCode("preview",[family]){PreviewContext=context,Refinement=family==op?null:op},
                triedKnown && known?.Probe!=op ? known:null);
        }
        Sample? prior = null, detail = null;
        bool decoded = false;
        var order = (probes ?? []).Take(3).Where(p => Operations.Contains(p)).Concat(Operations)
            .Append("fit").Append("tile").Distinct().OrderByDescending(p => p == preferred);
        foreach (var op in order)
        {
            ct.ThrowIfCancellationRequested();
            if (op=="tile" ? newSurface || !draft :
                op=="delta" ? newSurface || !Valid(area) : !Valid(box)) continue;
            if (op != "box" && !decoded)
            {
                detail = Detail(current);
                prior = newSurface ? null : Detail(before);
                decoded = true;
            }
            bool high = op != "box" && detail != null && (newSurface || prior != null);
            if(op is "fit" or "tile")
            {
                if(newSurface || !high) continue;
                Attempts++;
                if(op==known?.Probe) triedKnown=true;
                var refined=Refine(reference,prior!,detail!,box,area,op,ct,out bool stale);
                if(stale) return null;
                if(refined==null) continue;
                Matched(op);
                return refined;
            }
            if (op == "detail" && !high) continue;
            var frame = high ? detail! : current.LocalFrame;
            var old = high ? prior : before.LocalFrame;
            var region = op == "delta" ? ChangedBox(old!, frame, area, ct) : box;
            if (region == null) continue;
            Attempts++;
            if(op==known?.Probe) triedKnown=true;
            if (!AttachmentPreview.Matches(reference,frame,region)) continue;
            if (!newSurface && (AttachmentPreview.Matches(reference,old!,region) ||
                AttachmentPreview.Matches(reference,before.LocalFrame!,region))) return null;
            Matched(op);
            return region;
        }
        return null;
    }

    int[]? Refine(Sample reference,Sample prior,Sample detail,int[]? box,int[]? area,
        string op,CancellationToken ct,out bool stale)
    {
        stale=false;
        bool Overlaps(int[] a,int[] b) => Math.Min(a[2],b[2])-Math.Max(a[0],b[0])>=(a[2]-a[0])*.55 &&
            Math.Min(a[3],b[3])-Math.Max(a[1],b[1])>=(a[3]-a[1])*.55;
        // Correct a compressed estimate around the reported center. Receipts
        // always require a full match, never a partially visible draft.
        if (op=="fit")
        {
            int width=box![2]-box[0],height=box[3]-box[1];
            double ratio=(double)reference.Height*detail.Width/(reference.Width*detail.Height);
            int x=(box[0]+box[2])/2,y=(box[1]+box[3])/2;
            foreach(var (w,h) in new[]{(width,(int)Math.Round(width*ratio)),((int)Math.Round(height/ratio),height)})
            {
                ct.ThrowIfCancellationRequested();
                if (Math.Abs(w-width)>width*.35 || Math.Abs(h-height)>height*.35) continue;
                int[] fit=[x-w/2,y-h/2,x+(w+1)/2,y+(h+1)/2];
                if (!Valid(fit) || !AttachmentPreview.Matches(reference,detail,fit)) continue;
                if (AttachmentPreview.Matches(reference,prior,fit)) { stale=true; return null; }
                return fit;
            }
            return null;
        }
        // For custom-painted editors the estimated bounds can cut through
        // the tile. Refine only near the declared preview, never scan history.
        List<int[]> regions=[];
        if (Valid(area)) regions.Add(area!);
        if (Valid(box) && (!Valid(area) || Overlaps(box!,area!)))
        {
            int dx=Math.Min(45,(box![2]-box[0])/3),dy=Math.Min(80,(box[3]-box[1])/2);
            regions.Add([Math.Max(0,box[0]-dx),Math.Max(0,box[1]-dy),Math.Min(1000,box[2]+dx),Math.Min(1000,box[3]+dy)]);
        }
        foreach(var bounds in regions)
        {
            if (Tile(prior,detail,bounds,ct) is not { } tile ||
                Valid(box) && !Overlaps(tile,box!) || Valid(area) && !Overlaps(tile,area!)) continue;
#if DEVTOOLS
            Measured=tile;
#endif
            var edge=Valid(area)?area!:box!;
            bool Match(Sample frame) => AttachmentPreview.Matches(reference,frame,tile) ||
                Math.Abs(tile[1]-edge[1])<=60 && AttachmentPreview.MatchesEdge(reference,frame,tile,true) ||
                Math.Abs(edge[3]-tile[3])<=60 && AttachmentPreview.MatchesEdge(reference,frame,tile,false);
            if (!Match(detail)) continue;
            if (Match(prior)) { stale=true; return null; }
            return tile;
        }
        return null;
    }
}
