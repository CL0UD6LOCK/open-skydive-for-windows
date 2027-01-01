using System.Text.Json.Serialization;
using static OpenSkydive.Native;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// The model can compose a loop of visual events. Nothing here is executable
// source text: the only output is one proposal for the regular input gate.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PointerRule(string When, int[] Area, int[]? Click=null, string? Color=null, int TimeoutMs=6000,
    string? Remember=null, int Count=0, int? QuietMs=null);

internal sealed class PointerProgram
{
    Sample baseline;
    readonly PointerRule[] rules;
    readonly RepeatedTarget? tracker;
    RepeatedTarget? relocationProbe;
    internal bool Relocated { get; private set; }
    readonly CueProfile? cue;
    internal bool Calibrated => cue?.Confirmed==true;
    int[]? start;
    int index;
    int remaining;
    bool triggered;
    PointerRule? signal;
    Sample? waiting;
    bool learningBaseline;
    int stableFrames;
    int unexpectedFrames;
    bool continuing;
    readonly VisualEvents?[] events;
    int cyclesLeft;
    internal bool Dynamic => events.Length>0;
    internal int CyclesDone {get; private set;}
    internal bool Finished => Dynamic && cyclesLeft==0;
    internal bool NeedsReview => Relocated || unexpectedFrames>=3 || Dynamic && events[index]?.Invalid==true;
    internal bool Localizing => Dynamic && events[index]!=null;
    internal VisualEvents? ActiveEvents => Localizing ? events[index] : null;
#if DEVTOOLS
    internal void TraceEvents(Action<Sample,string>? trace)
    {
        foreach (var e in events) if (e!=null) e.Trace=trace;
    }
#endif
    internal string? Document { get; set; }
    internal bool Web { get; init; }
    internal int RuleIndex => index+1;
    internal bool ValidOn(Sample frame) => frame.Width==baseline.Width && frame.Height==baseline.Height &&
        (ActiveEvents?.ValidOn(frame) ?? tracker?.StillVisible(frame) ?? (signal==null || Ready(frame,signal)));

    PointerProgram(Sample frame, PointerRule[] sequence, int cycles, int[]? initial, RepeatedTarget? template)
    {
        baseline=frame;
        rules=sequence;
        cyclesLeft=cycles;
        events=sequence.Any(IsEvent) ? sequence.Select(r=>IsEvent(r) ? new VisualEvents(r) : null).ToArray() : [];
        remaining=Dynamic ? cycles : cycles*rules.Length;
        start=initial;
        tracker=template;
        if(cycles>1 && sequence is [{When:"color" or "change"}]) cue=new();
        if(cycles>1 && initial!=null && sequence is [{When:"change"} change])
            relocationProbe=RepeatedTarget.Learn(frame,change with {When="match",Click=initial});
    }

    internal int Actions => remaining==int.MaxValue ? remaining : remaining + (start==null ? 0 : 1);
    internal bool Tracking => tracker!=null;
    internal bool UseInitialFrame => tracker!=null || start!=null;
    internal int TimeoutMs => tracker!=null ? 550 : rules[index].TimeoutMs;
    static bool Point(int[]? pt) => pt is [>0 and <1000,>0 and <1000];

    static bool IsEvent(PointerRule r) => r.When is "appear" or "vanish";

    internal static PointerProgram? Compile(Sample frame, TurnDecision plan, bool played, bool web=false, bool advanced=false)
    {
        if (plan.StepBudget is not >0 || plan.Repeat < 1 || plan.StopAfter is <=0) return null;
        if (plan.State!="program") return null;
        if (plan.Program is not { Length:>=1 and <=6 } rules ||
            plan.Start!=null && (played && !advanced || !Point(plan.Start))) return null;
        foreach (var rule in rules)
        {
            if (rule==null || rule.TimeoutMs is <100 or >15000 ||
                rule.Area is not [var l,var t,var r,var b] || l<0 || t<0 || r>1000 || b>1000 ||
                r-l<30 || b-t<30) return null;
            if (rule.Click is {Length:>0} && (!Point(rule.Click) || rule.Click[0]<=l || rule.Click[0]>=r ||
                rule.Click[1]<=t || rule.Click[1]>=b)) return null;
            if (IsEvent(rule))
            {
                if (rule.Remember is not (null or "set" or "sequence") || rule.Count is <0 or >256 ||
                    rule.QuietMs is <0 or >5000 || rule.QuietMs>=rule.TimeoutMs ||
                    rule.Color is not (null or "lighter" or "darker" or "red" or "green" or "blue" or "yellow" or "purple" or "orange" or "cyan") ||
                    rule.Click is {Length:2} && rule.Remember=="sequence") return null;
                continue;
            }
            if (!Point(rule.Click) || rule.Remember!=null || rule.QuietMs!=null || rule.Count!=0) return null;
            switch (rule.When)
            {
                case "match" when rules.Length==1 && rule.Color==null:
                    var tracker=RepeatedTarget.Learn(frame,rule);
                    if(tracker==null || plan.Start!=null && (played || !tracker.Contains(plan.Start))) return null;
                    // A lead click on the same marker is tracked like any other
                    // hit. Never click the old position twice.
                    int hits=Math.Min(plan.Repeat,plan.StopAfter ?? plan.Repeat);
                    int lead=plan.Start==null?0:1;
                    return new(frame,rules,Math.Min(hits,64-lead)+lead,null,tracker) { Web=web };
                case "color" when rule.Color is "red" or "green" or "blue" or "yellow" or "purple" or "orange" or "cyan":
                case "change" when rule.Color==null:
                    break;
                default: return null;
            }
        }
        if (rules.Any(IsEvent))
        {
            if (played && plan.Start!=null) return null;
            return new(frame,rules,Math.Min(plan.Repeat,plan.StopAfter ?? plan.Repeat),plan.Start,null) { Web=web, remaining=plan.StepBudget.Value };
        }
        return new(frame,rules,Math.Min(64,Math.Min(plan.Repeat,plan.StopAfter ?? plan.Repeat)),plan.Start,null) { Web=web, continuing=played };
    }

    internal Step? Next(Sample frame,long? at=null)
    {
        if (frame.Width!=baseline.Width || frame.Height!=baseline.Height || remaining<=0 || NeedsReview || Finished) return null;
        if (start is { } initial)
        {
            start=null;
            if (Localizing) return new("point",Text:UiLang.Pick("开始练习","Start exercise"),X:initial[0],Y:initial[1]);
            learningBaseline=rules[0].When=="change";
            triggered=Ready(frame,rules[0]);
            return new("point",Text:continuing ? UiLang.Pick("继续下一轮","Continue to next round") :
                UiLang.Pick("开始练习","Start exercise"),X:initial[0],Y:initial[1]);
        }
        if (Localizing) return events[index]!.Next(frame,at ?? Environment.TickCount64);
        if (tracker!=null)
        {
            if (triggered && !tracker.Advance(frame)) return null;
            triggered=true;
            remaining--;
            return tracker.Point;
        }
        var rule=rules[index];
        // A lead click may itself repaint the surface. The first stable waiting
        // frame after that transition is the reference for a change cue.
        if (learningBaseline)
        {
            if (!Ready(frame,rule))
            {
                // Evidence that the seed moved contradicts a large-area
                // change plan. Report it immediately, never click on inference.
                if(relocationProbe?.Advance(frame)==true) Relocated=true;
                waiting=null;
                stableFrames=0;
                return null;
            }
            relocationProbe=null;
            stableFrames=waiting==null || Ready(frame,rule,waiting) ? 1 : stableFrames+1;
            waiting=frame;
            if (stableFrames>=3)
            {
                baseline=frame;
                learningBaseline=false;
                triggered=false;
            }
            return null;
        }
        if (!Ready(frame,rule))
        {
            // A fading stimulus or one-frame occlusion cannot rearm a
            // dispatched cue. Wait for the original background to return.
            if(triggered && cue!=null && !cue.Reset(frame))
            {
                if(rule.When=="color" && waiting!=null && Ready(frame,rule,waiting)) unexpectedFrames++;
                return null;
            }
            // Learn the actual waiting surface, which can differ from the start
            // screen. A sustained third state can require a decision, not a click.
            if (rules.Length==1 && rule.When=="color")
            {
                if (signal==null) waiting=frame;
                else if (waiting!=null && Ready(frame,rule,waiting))
                {
                    unexpectedFrames++;
                    return null;
                }
                unexpectedFrames=0;
            }
            triggered=false;
            return null;
        }
        if (triggered) return null;
        // A repeated condition must go false before it can fire again.
        // For different conditions, the new one must first be absent.
        signal=rule;
        if (!Dynamic)
        {
            index=(index+1)%rules.Length;
            triggered=Ready(frame,rules[index]);
            remaining--;
        }
        return new("point",Text:UiLang.Pick("响应画面变化","Respond to visual cue"),X:rule.Click![0],Y:rule.Click[1]);
    }

    // Variable-size rules consume one unit only when the input gate has
    // dispatched the proposal. A rejected final click never completes a cycle.
    internal void Commit(Sample frame)
    {
        if(cue!=null && signal!=null && remaining>0)
            cue.Dispatched(signal.When=="change"?baseline:waiting,frame,signal);
        if (!Dynamic || Finished) return;
        remaining--;
        if (events[index] is {} memory)
        {
            memory.Commit();
            if (!memory.Finished) return;
            memory.Reset();
        }
        signal=null;
        index=(index+1)%rules.Length;
        if (index==0) { cyclesLeft--; CyclesDone++; }
        baseline=frame;
        triggered=!Localizing && Ready(frame,rules[index]);
    }

    bool Ready(Sample frame, PointerRule rule, Sample? compare=null)
    {
        if(compare==null && Calibrated) return cue!.Matches(frame,rule);
        var a=rule.Area;
        int l=a[0]*frame.Width/1000,t=a[1]*frame.Height/1000;
        int r=a[2]*frame.Width/1000,b=a[3]*frame.Height/1000;
        int hits=0,total=0;
        for (int y=t;y<b;y+=Math.Max(1,(b-t)/24))
        for (int x=l;x<r;x+=Math.Max(1,(r-l)/24))
        {
            int i=(y*frame.Width+x)*3;
            int blue=frame.Pixels[i], green=frame.Pixels[i+1], red=frame.Pixels[i+2];
            total++;
            if (compare!=null ? Differs(compare,i) : rule.Color==null ? Differs(baseline,i) :
                IsColor(rule.Color,red,green,blue)) hits++;
        }
        return total>=9 && hits>=total*.55;

        bool Differs(Sample other,int i) => Math.Abs(frame.Pixels[i]-other.Pixels[i]) +
            Math.Abs(frame.Pixels[i+1]-other.Pixels[i+1]) + Math.Abs(frame.Pixels[i+2]-other.Pixels[i+2])>130;
    }

    internal static bool IsColor(string color,int red,int green,int blue) => color switch
    {
        "red" => red>Math.Max(green,blue)+45 && green-blue<55,
        "green" => green>Math.Max(red,blue)+30,
        "blue" => blue>Math.Max(red,green)+30,
        "yellow" => Math.Min(red,green)>blue+50 && Math.Abs(red-green)<60,
        "purple" => Math.Min(red,blue)>green+40,
        "orange" => red>green+60 && green>blue+40,
        "cyan" => Math.Min(green,blue)>red+50 && Math.Abs(green-blue)<40,
        _ => false
    };
}
