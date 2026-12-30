using static OpenSkydive.Native;

namespace OpenSkydive;

// Collect geometry, not a queue of screenshots, while waiting for the
// next decision. Only the immediately preceding interaction is relevant.
internal sealed class TurnObservations : IDisposable
{
    readonly List<(long At,List<VisualRegions.Patch> Patches)> frames=[];
    CancellationTokenSource? stop;
    VisualChanges? feedback;
    int w,h;
    long began;
    Box bounds;
    string? document;

    internal void Begin(Target target,Snapshot view,string? doc,CancellationToken ct)
    {
        Dispose();
        if (view.LocalFrame is not { } source || view.Image==null || view.Loading ||
            view.InMenu || view.InPopup || view.Items.Any(c=>c.Focused && c.Editable)) return;
        feedback=VisualChanges.Begin(target,view with { VisualDocument=doc },"point");
        began=Environment.TickCount64;
        w=source.Width; h=source.Height;
        bounds=view.Bounds;
        document=doc;
        stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        _=Collect(target,stop.Token);
    }

    async Task Collect(Target target,CancellationToken token)
    {
        var detector=new VisualRegions([0,0,1000,1000]);
        try
        {
            while (Environment.TickCount64-began<6500 && frames.Count<120)
            {
                var data=await FrameWatch.ReadLocal(target,bounds,token);
                token.ThrowIfCancellationRequested();
                if (data.Width!=w || data.Height!=h) { Dispose(); return; }
                feedback?.Observe(data);
                frames.Add((Environment.TickCount64,detector.Detect(data)));
                await Task.Delay(18,token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) Dispose(); }
    }

    internal VisualChangeSummary? ReadFeedback(Target target, Snapshot view, string? doc)
    {
        if (doc==null || !Available(view.Bounds,doc)) { Dispose(); return null; }
        var summary=feedback?.Finish(target,view with { VisualDocument=doc });
        feedback=null;
        return summary;
    }

    internal bool HasSamples => Available(bounds,document);
    bool Available(Box b,string? doc) => stop!=null && !stop.IsCancellationRequested &&
        b==bounds && doc==document && Environment.TickCount64-began<15000 && frames.Count>=2;

    internal int Prime(VisualEvents receiver,Box b,string? doc)
    {
        if (!Available(b,doc)) return 0;
        foreach (var pair in frames) receiver.Prime(pair.Patches,w,h,pair.At);
        return frames.Count;
    }

    public void Dispose()
    {
        stop?.Cancel();
        stop?.Dispose();
        stop=null;
        feedback=null;
        frames.Clear();
    }
}
