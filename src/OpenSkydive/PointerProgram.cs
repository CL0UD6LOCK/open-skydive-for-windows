using System.Text.Json.Serialization;
using static OpenSkydive.Native;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

// The model can compose a loop of visual events. Nothing here is executable
// source text: the only output is one proposal for the regular input gate.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PointerRule(string When, int[] Area, int[] Click, string? Color=null, int TimeoutMs=6000);

internal sealed class PointerProgram
{
    Sample baseline;
    readonly PointerRule[] rules;
    readonly RepeatedTarget? tracker;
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
    internal bool NeedsReview => unexpectedFrames >= 3;
    internal string? Document { get; set; }
    internal bool Web { get; init; }
    internal int RuleIndex => index+1;
    internal bool ValidOn(Sample frame) => frame.Width==baseline.Width && frame.Height==baseline.Height &&
        (tracker?.StillVisible(frame) ?? (signal==null || Ready(frame,signal)));

    PointerProgram(Sample frame, PointerRule[] sequence, int cycles, int[]? initial, RepeatedTarget? template)
    {
        baseline=frame;
        rules=sequence;
        remaining=cycles*rules.Length;
        start=initial;
        tracker=template;
    }

    internal int Actions => remaining + (start==null ? 0 : 1);
    internal bool Tracking => tracker!=null;
    internal bool UseInitialFrame => tracker!=null || start!=null;
    internal int TimeoutMs => tracker!=null ? 550 : rules[index].TimeoutMs;
    static bool Point(int[]? pt) => pt is [>0 and <1000,>0 and <1000];

    internal static PointerProgram? Compile(Sample frame, TurnDecision plan, bool played, bool web=false, bool advanced=false)
    {
        if (plan.StepBudget is not >0 || plan.Repeat < 1 || plan.State!="program") return null;
        if (plan.Program is not { Length:>=1 and <=6 } rules ||
            plan.Start!=null && (played && !advanced || !Point(plan.Start))) return null;
        foreach (var rule in rules)
        {
            if (rule==null || rule.TimeoutMs is <100 or >15000 || !Point(rule.Click) ||
                rule.Area is not [var l,var t,var r,var b] || l<0 || t<0 || r>1000 || b>1000 ||
                r-l<30 || b-t<30 || rule.Click[0]<=l || rule.Click[0]>=r || rule.Click[1]<=t || rule.Click[1]>=b)
                return null;
            switch (rule.When)
            {
                case "match" when rules.Length==1 && plan.Start==null && rule.Color==null:
                    var tracker=RepeatedTarget.Learn(frame,rule);
                    return tracker==null ? null : new(frame,rules,Math.Min(plan.Repeat,64),null,tracker) { Web=web };
                case "color" when rule.Color is "red" or "green" or "blue" or "yellow" or "purple" or "orange" or "cyan":
                case "change" when rule.Color==null:
                    break;
                default: return null;
            }
        }
        return new(frame,rules,Math.Min(plan.Repeat,64),plan.Start,null) { Web=web, continuing=played };
    }

    internal Step? Next(Sample frame)
    {
        if (frame.Width!=baseline.Width || frame.Height!=baseline.Height || remaining<=0 || NeedsReview) return null;
        if (start is { } initial)
        {
            start=null;
            learningBaseline=rules[0].When=="change";
            triggered=Ready(frame,rules[0]);
            return new("point",Text:continuing ? UiLang.Pick("继续下一轮","Continue to next round") :
                UiLang.Pick("开始练习","Start exercise"),X:initial[0],Y:initial[1]);
        }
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
                waiting=null;
                stableFrames=0;
                return null;
            }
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
        index=(index+1)%rules.Length;
        triggered=Ready(frame,rules[index]);
        remaining--;
        return new("point",Text:UiLang.Pick("响应画面变化","Respond to visual cue"),X:rule.Click[0],Y:rule.Click[1]);
    }

    bool Ready(Sample frame, PointerRule rule, Sample? compare=null)
    {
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
            if (compare != null ? Differs(compare,i) : rule.Color switch
            {
                "red" => red>Math.Max(green,blue)+45 && green-blue<55,
                "green" => green>Math.Max(red,blue)+30,
                "blue" => blue>Math.Max(red,green)+30,
                "yellow" => Math.Min(red,green)>blue+50 && Math.Abs(red-green)<60,
                "purple" => Math.Min(red,blue)>green+40,
                "orange" => red>green+60 && green>blue+40,
                "cyan" => Math.Min(green,blue)>red+50 && Math.Abs(green-blue)<40,
                null => Differs(baseline,i),
                _ => false
            }) hits++;
        }
        return total>=9 && hits>=total*.55;

        bool Differs(Sample other,int i) => Math.Abs(frame.Pixels[i]-other.Pixels[i]) +
            Math.Abs(frame.Pixels[i+1]-other.Pixels[i+1]) + Math.Abs(frame.Pixels[i+2]-other.Pixels[i+2])>130;
    }
}
