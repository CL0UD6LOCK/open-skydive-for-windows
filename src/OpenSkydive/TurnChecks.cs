using System.IO;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static void LocalRepeatChecks()
    {
        static FrameWatch.Sample Image(params int[] positions)
        {
            const int width=200, height=110;
            var pixels=new byte[width*height*3];
            foreach (var pos in positions)
                for (int y=48;y<62;y++)
                for (int x=pos-8;x<pos+8;x++)
                {
                    int i=(y*width+x)*3;
                    pixels[i]=145;
                    pixels[i+1]=90;
                }
            return new(width,height,pixels);
        }
        var first = Image(50);
        var rule=new PointerRule("match",[100,150,900,850],[250,500]);
        var plan = new TurnDecision("program", StepBudget:5, Repeat:5, Program:[rule]);
        var tracker = PointerProgram.Compile(first,plan,false) ?? throw new Exception("Missing visual template");
        var offer=SkillLibrary.BuiltIns.Single(s=>s.Signals is [{When:"match"}]);
        var compact=plan with {Program=null,Point=[250,500],Area=rule.Area,SkillId=offer.Id};
        var bound=DeepSeek.BindSignals(compact,[offer]);
        if(PointerProgram.Compile(first,bound,false)?.Next(first)?.X!=250 ||
            PointerProgram.Compile(first,DeepSeek.BindSignals(compact with {Point=null},[offer]),false)!=null ||
            PointerProgram.Compile(first,DeepSeek.BindSignals(compact,[]),false)!=null ||
            PointerProgram.Compile(first,bound with { Start=[800,500] },false)!=null)
            throw new Exception("A shipped program must bind a fresh, unique seed");
        var lead=PointerProgram.Compile(first,bound with {Start=[250,500],StepBudget=3,StopAfter=2},false)!;
        if(lead.Actions!=3 || lead.Next(first)?.X!=250 || lead.Next(first)!=null ||
            lead.Next(Image(120))?.X!=600 || lead.Next(first)?.X!=250 || lead.Next(Image(130))!=null)
            throw new Exception("A lead must not double-click or exceed the new limit");
        var mistaken=PointerProgram.Compile(first,plan with {Start=[250,500],Program=[rule with {When="change"}]},false)!;
        if(mistaken.Next(first)==null || mistaken.Next(Image(120))!=null || !mistaken.Relocated ||
            !mistaken.NeedsReview || mistaken.Next(first)!=null)
            throw new Exception("A relocated cue must interrupt an incompatible fixed rule without sending input");
        if (PointerProgram.Compile(Image(50,100),plan,false)!=null ||
            PointerProgram.Compile(first,plan with { Program=[rule with { Area=[-50,0,900,810] }] },false)!=null ||
            PointerProgram.Compile(first,plan with { Program=[rule with { When="run" }] },false)!=null ||
            PointerProgram.Compile(first,plan with { State="setup" },false)!=null ||
            PointerProgram.Compile(first,plan with { Repeat=0 },false)!=null ||
            PointerProgram.Compile(first,plan with { Start=[250,500] },true)!=null)
            throw new Exception("Invalid or ambiguous visual proposal accepted");
        if (tracker.Next(first)?.X!=250 || tracker.Next(first)!=null || tracker.Next(Image())!=null ||
            tracker.Next(Image(100,140))!=null || tracker.Next(Image(188))!=null || tracker.Next(Image(50,140))!=null ||
            tracker.Next(new FrameWatch.Sample(20,20,new byte[1200]))!=null)
            throw new Exception("Unverified second target");
        if (tracker.Next(Image(177))?.X!=885 || tracker.Next(Image(177))!=null || tracker.Next(Image(50))?.X!=250)
            throw new Exception("Lost moving target near a region edge");
        var changed=Image(120);
        Array.Fill(changed.Pixels,(byte)255,0,200*45*3);
        if (tracker.Next(changed)!=null) throw new Exception("Retained target across a scene change");
        var adjacent=Image(110);
        for (int x=103; x<=117; x++)
            for (int y=62; y<95; y++)
                adjacent.Pixels[(y*200+x)*3+2]=255;
        if (tracker.Next(adjacent) is not { X:>=540 and <=560 } || !tracker.ValidOn(adjacent) || tracker.ValidOn(first))
            throw new Exception("Template failed against a touching neighbour or stale frame");
        var layered=Image(50);
        for (int y=39; y<71; y++)
        for (int x=34; x<66; x++)
            if (x<37 || x>=63 || y<42 || y>=68) layered.Pixels[(y*200+x)*3+1]=200;
        var nested=PointerProgram.Compile(layered,plan with {Program=[rule with {Area=[100,40,900,960]}]},false);
        if (nested?.Next(layered)?.X!=250 || nested.ValidOn(first))
            throw new Exception("Nested layers of one graphic must share a hit point");
        var green=Image();
        for (int i=1;i<green.Pixels.Length;i+=3) green.Pixels[i]=220;
        var onGreen=rule with { When="color", Color="green" };
        var program=PointerProgram.Compile(first,plan with { Repeat=2, Program=[onGreen] },false)!;
        if (program.Next(first)!=null || program.Next(green)==null || program.Next(green)!=null ||
            program.Next(first)!=null || program.Next(green)==null || program.Next(first)!=null || program.Next(green)!=null)
            throw new Exception("Cue did not re-arm exactly once or exceeded its budget");
        program=PointerProgram.Compile(green,plan with { Start=[250,500], Program=[onGreen] },false)!;
        if (program.Next(green)==null || program.Next(green)!=null || program.Next(first)!=null ||
            program.Next(green)==null || !program.ValidOn(green) || program.ValidOn(first))
            throw new Exception("Startup frame fired twice or outdated signal accepted");
        program=PointerProgram.Compile(first,plan with { Program=[rule with {When="change"},onGreen] },false)!;
        var white=Image();
        Array.Fill(white.Pixels,(byte)255);
        if (program.Next(first)!=null || program.Next(white)==null || program.Next(white)!=null || program.Next(green)==null)
            throw new Exception("Event sequence was not executed in order");

        // Manual continuation and automatic rearming can have the same cue
        // and coordinates. A score panel may even have the start screen's color.
        var manual=plan with { Start=[250,500], Program=[onGreen] };
        if (PointerProgram.Compile(white,manual,true)!=null)
            throw new Exception("Replayed the lead click without an observed change");
        program=PointerProgram.Compile(white,manual,true,advanced:true)!;
        if (program.Next(white)==null || program.Next(first)!=null || program.Next(green)==null ||
            program.Next(white)!=null || program.NeedsReview || program.Next(white)!=null ||
            program.Next(white)!=null || !program.NeedsReview || program.Next(green)!=null)
            throw new Exception("A persistent intermission needs review before another click");
        program=PointerProgram.Compile(first,plan with { Program=[onGreen] },false)!;
        if (program.Next(first)!=null || program.Next(green)==null || program.Next(white)!=null ||
            program.Next(first)!=null || program.NeedsReview || program.Next(green)==null)
            throw new Exception("A single transition frame broke automatic rearming");
        program=PointerProgram.Compile(white,manual with { Program=[rule with { When="change" }] },false)!;
        if (program.Next(white)==null || program.Next(white)!=null ||
            Enumerable.Range(0,5).Any(_=>program.Next(first)!=null) ||
            program.Next(green)==null || !program.ValidOn(green) || program.ValidOn(first))
            throw new Exception("The lead click's own repaint triggered an early response");
        var clicks=new TurnClicks();
        var point=new Step("point",X:250,Y:500);
        var outside=green with { Pixels=(byte[])green.Pixels.Clone() };
        Array.Fill(outside.Pixels,(byte)255,0,200*30*3);
        for (int i=0;i<5;i++)
        {
            if (clicks.Tried(7,point)) throw new Exception("New round blocked by identical earlier cue");
            clicks.Record(7,point,green);
            clicks.Observe(green);
            clicks.Observe(outside);
            if (!clicks.Tried(7,point with { X=252 }) || clicks.Advanced)
                throw new Exception("Unrelated repaint cleared the current turn");
            clicks.Observe(first);
            clicks.Observe(green);
            if (!clicks.Advanced) throw new Exception("Lost a locally observed transition");
        }
        if (Agent.SensitiveTurnGoal("完成练习，不要登录或保存成绩") ||
            Agent.SensitiveTurnGoal("Finish the exercise. Do not sign in or save the score.") ||
            !Agent.SensitiveTurnGoal("不要登录，保存成绩") || !Agent.SensitiveTurnGoal("完成练习后提交结果") ||
            !Agent.SensitiveTurnGoal("Finish the exercise and save the score.") || !Agent.IsSensitive("保存"))
            throw new Exception("Misclassified a turn request or weakened control checks");
    }
    static void CueChecks()
    {
        static FrameWatch.Sample Band(int left,int right,int channel=1)
        {
            byte[] data=new byte[240*120*3];
            for(int y=0;y<120;y++)
            for(int x=left;x<right;x++) data[(y*240+x)*3+channel]=220;
            return new(240,120,data);
        }
        var idle=Band(0,0);
        var first=Band(0,150);
        var narrow=Band(0,120);
        var plan=new TurnDecision("program",StepBudget:2,Repeat:2,
            Program:[new("color",[0,0,1000,1000],[250,500],"green")]);
        var cold=PointerProgram.Compile(idle,plan,false)!;
        if(cold.Next(narrow)!=null || cold.Next(idle)!=null || cold.Next(first)==null ||
            cold.Next(idle)!=null || cold.Calibrated || cold.Next(narrow)!=null)
            throw new Exception("Learned a cue without dispatch");
        foreach(bool change in new[]{false,true})
        {
            var series=PointerProgram.Compile(idle,change ? plan with {
                Program=[new("change",[0,0,1000,1000],[250,500])] } : plan,false)!;
            if(series.Next(idle)!=null || series.Next(first)==null) throw new Exception("Initial cue missed");
            series.Commit(first);
            if(series.Next(narrow)!=null || series.Next(first)!=null || series.Calibrated ||
                series.Next(idle)!=null || !series.Calibrated || series.Next(Band(90,240))!=null)
                throw new Exception("Rearmed during fade or accepted unrelated region");
            var next=change ? Band(0,120,0) : narrow;
            if(series.Next(next)==null || !series.ValidOn(next) || series.ValidOn(idle) ||
                series.Next(idle)!=null || series.Next(first)!=null || series.Actions!=0)
                throw new Exception("Incorrect calibrated cue, stale click or extra response");
        }
        if(PointerProgram.Compile(idle,plan,false)!.Next(narrow)!=null)
            throw new Exception("Cue mask escaped the active program");
    }

    static void TurnChecks()
    {
        CueChecks();
        VisualChangeChecks();
        LocalRepeatChecks();
        var gesture = new Step("drag", X: 300, Y: 720, EndX: 680, EndY: 260);
        if (Agent.CanvasAlternative([gesture], gesture) ||
            !Agent.CanvasAlternative([gesture], gesture with { EndY = 470 }) ||
            !Agent.CanvasAlternative([gesture], new Step("wait")) ||
            !Agent.CanvasAlternative([gesture], new Step("point", Text: "方向图标", X: 400, Y: 250)) ||
            Agent.CanvasAlternative([gesture], new Step("type", Text: "example")))
            throw new Exception("Canvas alternatives must not replay a failed gesture");
        if (new TurnDecision("drag", Point: [10, 20]).Gesture(true) != null ||
            new TurnDecision("drag", Point: [10, 20], End: [10, 20]).Gesture(true) != null ||
            new TurnDecision("drag", Point: [10, 20], End: [12, 1100]).Gesture(true) != null ||
            new TurnDecision("rightClick", Point: [80, 90]).Gesture(true) is not { Op: "rightClick" } ||
            new TurnDecision("scroll", Point: [80, 90], Direction: "down", Notches: 2).Gesture(true) is not { Op: "scroll", Notches: 2 } ||
            new TurnDecision("key", Key: "right").Gesture(true) is not { Op: "key", Key: "right" } ||
            new TurnDecision("key", Key: "right").Gesture(false) != null ||
            new TurnDecision("key", Key: "ctrl+w").Gesture(true) != null)
            throw new Exception("Unexpected turn gesture validation");
        if (Agent.SameTurnGesture(gesture, gesture with { Op = "point" }) ||
            Agent.SameTurnGesture(gesture, gesture with { EndX = 120 }) ||
            !Agent.SameTurnGesture(gesture, gesture with { Y = 723, EndX = 677 }))
            throw new Exception("Gesture identity must include both endpoints and button action");
        foreach (var n in new[] { 4, 6, 8, 10 })
        {
            var data = new byte[384 * 284 * 3];
            var f = new FrameWatch.Sample(384, 284, data);
            int width = 240, x = 53, y = 27;
            for (int j = 0; j < width; j++) for (int i = 0; i < width; i++)
                {
                    int p = ((y + j) * 384 + x + i) * 3;
                    data[p] = data[p + 1] = data[p + 2] = (byte)(((i * n / width + j * n / width) % 2) * 80 + 110);
                }
            var fit = GridLayout.Fit(f, n, n, [131, 106, 772, 950]) ?? throw new Exception("fit " + n);
            var loose = GridLayout.Fit(f, n, n, [128, 90, 780, 1000]);
            if (!fit.SameGeometry(loose)) throw new Exception($"padding {n} {loose}");
            var reversed = new TurnDecision("play", Rows: n, Columns: n, RowLabels: Enumerable.Range(1, n).Reverse().Select(x => x.ToString()).ToArray(),
                ColumnLabels: Enumerable.Range(0, n).Select(x => ((char)('A' + x)).ToString()).Reverse().ToArray(), Targets: ["A1"]);
            var lastCell = fit.Positions(f, reversed).Single();
            if (lastCell with { Text = "" } != fit.Cell(f, [n, n]) with { Text = "" }) throw new Exception("reverse");
            var step = fit.Cell(f, [n, 2]);
            var pt = WindowImage.PointFor(new Box(0, 0, 384, 284), step);
            if (Math.Abs(pt.X - x - 360 / n) > 2 || Math.Abs(pt.Y - y - width + 120 / n) > 2) throw new Exception($"point {n} {pt}");
            var changed = (byte[])data.Clone();
            int size = width / n;
            for (int j = y; j < y + size; j++)
                for (int i = x; i < x + size; i++)
                {
                    int offset = (j * f.Width + i) * 3;
                    changed[offset] = changed[offset + 1] = changed[offset + 2] = 0;
                }
            var selected = f with { Pixels = changed };
            if (fit.Feedback(f, selected, fit.Cell(f, [1, 1]), reversed).Count != 0)
                throw new Exception("highlight leaked into adjacent cell");
            for (int j = y + size / 3; j < y + size * 2 / 3; j++)
                for (int i = x + size + size / 3; i < x + size + size * 2 / 3; i++)
                {
                    int offset = (j * f.Width + i) * 3;
                    changed[offset] = changed[offset + 1] = changed[offset + 2] = 0;
                }
            var hint = fit.Feedback(f, selected, fit.Cell(f, [1, 1]), reversed).Single();
            if (hint != fit.Marks(selected, reversed).Single().Cell)
                throw new Exception("feedback mismatch");
            Array.Clear(data);
            if (GridLayout.Fit(f, n, n, [131, 106, 772, 950]) != null) throw new Exception("empty grid");
        }
        var budget = new ActionBudget();
        var probe = new SelectionFeedback();
        var one = new Step("point", Text: "one", X: 100, Y: 200);
        var two = new Step("point", Text: "two", X: 200, Y: 200);
        var third = new Step("point", Text: "third", X: 300, Y: 200);
        probe.Filter(10, one, []);
        probe.Observe(10);
        List<Step> change = [one with { X = 102 }];
        if (SelectionFeedback.SameCell(one, one with { X = 120 })) throw new Exception("wrong location");
        probe.Filter(11, two, change);
        if (change.Count != 0 || probe.Tried.Count() != 2) throw new Exception("old highlight treated as target");
        probe.Observe(11);
        change = [two, third];
        probe.Filter(12, one, change);
        if (change.Single() != third || probe.Tried.Any()) throw new Exception("new hint lost");
        probe.Filter(13, one, []);
        probe.Filter(14, two, [one], false);
        if (probe.Tried.Count() != 2) throw new Exception("lost probes on deselection");
        probe.Observe(15);
        if (probe.Tried.Any()) throw new Exception("stale probe");
        foreach (int[] heights in new[] { new[] { 30, 30, 45, 15, 30, 30 }, new[] { 30, 30, 16, 44, 30, 30 } })
        {
            var pixels = new byte[240 * 240 * 3];
            var f = new FrameWatch.Sample(240, 240, pixels);
            int top = 30;
            for (int row = 0; row < heights.Length; row++)
            {
                for (int y = top; y < top + heights[row]; y++)
                    for (int x = 30; x < 210; x++)
                    {
                        int i = 3 * (y * 240 + x);
                        pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)((x / 30 + row) % 2 == 0 ? 110 : 220);
                    }
                top += heights[row];
            }
            var layout = GridLayout.Fit(f, 6, 6, [125, 125, 875, 875]);
            if (layout == null || layout.Y[3] != 90 + heights[2]) throw new Exception("variable height");
        }
        var fine = new FrameWatch.Sample(384, 200, new byte[384 * 200 * 3]);
        int renew = 0;
        for (int i = 0; i < 100; i++)
        {
            // Every change falls between the coarse four-pixel motion samples.
            fine.Pixels[(384 * 3 + 2 * i + 1) * 3] = 240;
            budget.Forecast(i == 0 ? 4 : i % 2 == 0 ? 1 : null);
            if (!budget.TrackScene(fine.ContentKey(),i,true,() => renew++))
                throw new Exception("Lost fine-grained visual progress");
            if (budget.ReviewDue(i) != (i == 4)) throw new Exception("Repeated estimate review");
        }
        if (renew != 99 || budget.Estimate != 4) throw new Exception("Progress or estimate regression");
        budget.Forecast(200);
        for (int i = 0; i < 12; i++) budget.TrackScene(fine.ContentKey(),100,false,() => renew++);
        if (renew != 99) throw new Exception("New forecast or waiting renewed a stalled task");
        for (int i = 0; i < 8; i++) budget.TrackScene(fine.ContentKey(),100+i,true,() => renew++);
        try { budget.TrackScene(fine.ContentKey(),108,true,null); throw new Exception("Unbounded stagnant actions"); }
        catch (InvalidOperationException) { }
        if (ActionBudget.LocalBatch(101,30,105) != 4 || ActionBudget.LocalBatch(101,2,130) != 2 ||
            ActionBudget.LocalBatch(101,30,null) != 0 || ActionBudget.LocalBatch(101,1,4) != 0)
            throw new Exception("Local program exceeded its own allowance");
        var closed = new Step("drag",Text:"shape"){Points=[[30,45],[180,40],[90,220],[30,45]]};
        if (StrokeGeometry.Describe(closed)!="shape [30,40,180,220]") throw new Exception("Closed path lost its extent");
        File.WriteAllText("turn-test.txt", "ok=True grids=4,6,8,10 reverse=True padding=True variable=True blankRejected=True actions=100 stalledRenewalBlocked=True softEstimate=True localBound=True fineChange=True repeatedCue=True intermission=True noReplay=True visualChanges=True");
    }
}
