using Sample = OpenSkydive.FrameWatch.Sample;

using static OpenSkydive.VisualRegions;

namespace OpenSkydive;

// Short-lived observations for one rule. A patch is an object that stayed
// in place across a colour transition. No grid, site or application state.
internal sealed class VisualEvents(PointerRule rule)
{
    readonly VisualRegions detector=new(rule.Area);
    List<Patch> previous=[];
    readonly List<(Patch Value,long At)> stable=[];
    readonly List<Patch> saved=[];
    readonly List<Patch> echo=[];
    long? restoredAt;
    int restingFrames;
    int sent, quietFrames;
    long firstEvent, lastEvent;
    bool awaiting, playback, responded;
    int width, height;
    internal int Recorded => saved.Count;
    internal bool Finished => playback && sent>0 && sent==(rule.Click is { Length:2 } ? 1 : saved.Count);
#if DEVTOOLS
    internal Action<Sample,string>? Trace {get; set;}
    Sample? priorFrame;
#endif

    bool Transition(Patch from, Patch to)
    {
        if (Delta(from.Color,to.Color)<86) return false;
        if (rule.When=="appear") (from,to)=(to,from);
        if (rule.Color is "lighter" or "darker" or null)
        {
            static int Light(int c) => (c & 255)+2*(c>>8 & 255)+(c>>16);
            int diff=Light(from.Color)-Light(to.Color);
            return rule.Color=="darker" ? diff < -105 : diff > 105;
        }
        static bool Match(Patch p,string color) =>
            PointerProgram.IsColor(color,p.Color>>16,p.Color>>8 & 255,p.Color & 255);
        return Match(from,rule.Color) && !Match(to,rule.Color);
    }

    void Observe(List<Patch> current,long now,Sample? frame)
    {
        // Retain the last stable appearance through brief animations.
        stable.RemoveAll(p=>now-p.At>700);
        // A batch of clicks can trigger one collective release animation.
        // Re-arm the whole set together. A replacement layout also releases
        // the old objects. Discarding by coordinates alone would lose a
        // genuine second flash in exactly the same places.
        if (rule.Remember!=null && echo.Count>0)
        {
            bool released = !echo.Any(p=>current.Any(q=>p.Same(q) && !p.Matches(q)));
            restingFrames=released ? restingFrames+1 : 0;
            if (restingFrames<2) { previous=current; return; }
            echo.Clear();
        }
        bool added=false;
        foreach (var p in current)
        {
            if (!previous.Any(p.Matches)) continue;
            // A previously clicked object returning to its resting state is
            // feedback. A new pulse after that is independent, even at the
            // exact same coordinates and in a different order.
            if (echo.RemoveAll(p.Matches)>0)
            {
                stable.RemoveAll(x=>x.Value.Same(p));
            }
            int index=stable.FindIndex(x=>x.Value.Same(p));
            if (index<0) { if (stable.Count<320) stable.Add((p,now)); continue; }
            var old=stable[index].Value;
            // During zoom/flip transitions, keep the full stable extent.
            // Do not let a chain of small size changes walk the reference
            // away from the same object on the other side of the animation.
            if (old.Matches(p) && p.W*p.H < old.W*old.H)
            {
                stable[index]=(old,now);
                continue;
            }
            stable[index]=(p,now);
            if (!Transition(old,p) || rule.Remember!="sequence" && saved.Any(p.Same)) continue;
            if (saved.Count>=256) { Invalid=true; return; }
            // A saved signal may be recorded on rising or falling edges.
            // Its resting appearance is the one required at replay time.
            saved.Add(rule.When=="appear" && rule.Remember!=null ? old : p);
            if (saved.Count==1) firstEvent=now;
            lastEvent=now;
            added=true;
        }
        previous=current;
        if (added)
        {
            quietFrames=0;
            restoredAt=null;
#if DEVTOOLS
            if (frame!=null)
            {
                if (priorFrame!=null) Trace?.Invoke(priorFrame,"prior");
                Trace?.Invoke(frame,$"recorded={saved.Count}");
            }
#endif
        }
#if DEVTOOLS
        if (Trace!=null && frame!=null && !added) priorFrame=frame;
#endif
        if (saved.Count==0 || ++quietFrames<2 || now-lastEvent<QuietTime) return;
        if (rule.Count>0 && saved.Count!=rule.Count)
        {
            if (saved.Count>rule.Count) Invalid=true;
            return;
        }
        if (!saved.All(p=>current.Any(p.Matches))) { restoredAt=null; return; }
        // The falling edge can be a single animation frame. Start the
        // settling interval when the last object actually returns, not
        // when the first one lights up.
        restoredAt ??= now;
        if (rule.When=="appear" && rule.Remember!=null &&
            now-restoredAt<Math.Min(QuietTime,100)) return;
        playback=true;
    }

    // A rule may be chosen after an observation. Reprocess only the local
    // patch trace since the last input, never dispatch from an old frame.
    internal void Prime(List<Patch> patches,int w,int h,long at)
    {
        if (Invalid || playback || width!=0 && (width!=w || height!=h)) return;
        width=w; height=h;
        Observe(patches.Where(p=>detector.Inside(p.X,p.Y,w,h)).ToList(),at,null);
    }

    int QuietTime => rule.QuietMs ?? (rule.Remember=="sequence" && rule.Count==0 ? 600 : 85);
    internal bool Invalid { get; private set; }

    bool Ready(List<Patch> current)
    {
        // Only previously clicked locations may animate. All unconsumed
        // positions must still have their observed shapes and colours.
        for (int i=sent;i<saved.Count;i++)
            if (!current.Any(saved[i].Matches)) return false;
        return true;
    }

    internal bool ValidOn(Sample frame) => awaiting && !Invalid &&
        width==frame.Width && height==frame.Height && Ready(detector.Detect(frame));

    internal Step? Next(Sample frame,long now)
    {
        if (Finished || Invalid || awaiting) return null;
        if (width==0) { width=frame.Width; height=frame.Height; }
        if (width!=frame.Width || height!=frame.Height) { Invalid=true; return null; }
        var current=detector.Detect(frame);
        if (!playback) Observe(current,now,frame);
        if (!playback || Invalid) return null;
        if (sent>0)
        {
            var last=saved[sent-1];
            if (current.Any(p=>last.Same(p) && Delta(last.Color,p.Color)>75)) responded=true;
            // Simultaneous changes can stay highlighted after a hit. For a
            // temporal sequence, wait until the previous response releases.
            if (!responded || rule.Remember=="sequence" && lastEvent-firstEvent>90 &&
                !current.Any(last.Matches)) return null;
        }
        if (!Ready(current)) return null;
        awaiting=true;
        var patch=saved[sent];
        return new("point",Text:UiLang.Pick("响应画面变化","Respond to visual cue"),
            X:rule.Click is [var x,_] ? x : (patch.X*1000+(width-1)/2)/(width-1),
            Y:rule.Click is [_,var y] ? y : (patch.Y*1000+(height-1)/2)/(height-1));
    }

    internal void Commit()
    {
        if (!awaiting) return;
        awaiting=responded=false;
        sent++;
    }

    internal void Reset()
    {
        echo.Clear();
        if ((rule.Remember!=null || rule.When=="vanish") && rule.Click is not {Length:2}) echo.AddRange(saved);
        restingFrames=0;
        restoredAt=null;
        sent=quietFrames=0;
        saved.Clear();
        stable.Clear();
        previous.Clear();
        playback=awaiting=responded=false;
    }
}
