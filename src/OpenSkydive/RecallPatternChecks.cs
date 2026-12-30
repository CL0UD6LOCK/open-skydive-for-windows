using System.IO;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // No window, model or game state is passed to the detector. The harness
    // knows the layout only to render each frame and judge proposed points.
    internal static int RecallPatternTest()
    {
        const string report = "recall-pattern-test.txt";
        try
        {
            var progress=new DeepSeek.VisualReview("more","", "inProgress",6,"Stage 6");
            if (progress.Meets(5,5)!=true || progress.Meets(6,6)!=false ||
                progress.Meets(null,5)!=null || progress.Meets(5,4)!=null ||
                (progress with {Reading="Stage 16"}).Meets(5,5)!=null ||
                (progress with {CounterKind="completed"}).Meets(6,6)!=true ||
                (progress with {CounterKind="completed"}).Meets(1,1)!=null ||
                progress.Meets(1,1)!=null)
                throw new Exception("Progress measurement did not match its unit");
            CheckRecallFrames(3, 3, 42, 8, 0x318ACA, 0x206398, 0xFFFFFF, [0, 4, 5]);
            CheckRecallFrames(4, 3, 31, 6, 0x77568F, 0x462D61, 0xFFF0CA, [1, 4, 6, 11]);
            File.WriteAllText(report, "ok=True layouts=2 points=7 feedback=True staleBlocked=True deferred=True repeated=True composed=True desktopActions=0");
            return 0;
        }
        catch (Exception e) { File.WriteAllText(report, e.ToString()); return 1; }
    }

    static void CheckRecallFrames(int columns, int rows, int size, int gap, int background, int idle, int lit, int[] targets)
    {
        const int width = 384, height = 240;
        int pitch = size + gap;
        int left = (width - columns * pitch + gap) / 2;
        int top = (height - rows * pitch + gap) / 2;
        string label = $"{columns}x{rows}";
        Sample Render(IEnumerable<int> highlights, int offset = 0, bool blank = false)
        {
            var data = new byte[width * height * 3];
            void Fill(int x, int y, int w, int h, int rgb)
            {
                for (int row = y; row < y + h; row++)
                for (int col = x; col < x + w; col++)
                {
                    int i = (row * width + col) * 3;
                    data[i] = (byte)(rgb & 255);
                    data[i + 1] = (byte)((rgb >> 8) & 255);
                    data[i + 2] = (byte)(rgb >> 16);
                }
            }
            Fill(0, 0, width, height, background);
            if (!blank)
                for (int id = 0; id < columns * rows; id++)
                    Fill(left + offset + id % columns * pitch, top + id / columns * pitch,
                        size, size, highlights.Contains(id) ? lit : idle);
            return new(width, height, data);
        }

        var visible = Render(targets);
        var hidden = Render([]);
        void ExpectQuiet(VisualEvents tracker, Sample frame, string phase)
        {
            for (int i = 0; i < 5; i++)
                if (tracker.Next(frame,0) != null)
                    throw new Exception($"{label} unexpected click during {phase} at frame {i}");
        }
        VisualEvents Learn()
        {
            var tracker = new VisualEvents(new("vanish",[100,100,900,900],Remember:"set",QuietMs:0));
            ExpectQuiet(tracker, visible, "exposure");
            return tracker;
        }
        Step NextPoint(VisualEvents tracker, Sample frame, int index)
        {
            for (int i = 0; i < 4; i++)
            {
                if (tracker.Next(frame,0) is not { } point) continue;
                if (point.Op != "point" || !tracker.ValidOn(frame))
                    throw new Exception($"{label} invalid proposal at {index}");
                return point;
            }
            throw new Exception($"{label} missing proposal at {index}");
        }
        var recall = Learn();
        var clicked = new HashSet<int>();
        foreach (int _ in targets)
        {
            var step = NextPoint(recall, Render(clicked), clicked.Count);
            recall.Commit();
            var p = WindowImage.PointFor(new(0, 0, width, height), step);
            int id = Array.FindIndex(targets, k =>
                Math.Abs(p.X - (left + k % columns * pitch + size / 2)) <= size / 3 &&
                Math.Abs(p.Y - (top + k / columns * pitch + size / 2)) <= size / 3);
            if (id < 0 || !clicked.Add(targets[id]))
                throw new Exception($"{label} unexpected or repeated target at {p.X},{p.Y}");
        }
        ExpectQuiet(recall, Render(clicked), "last selection");
        if (!recall.Finished)
            throw new Exception($"{label} final round was not confirmed");

        // Pick up a time-dependent rule *after* its flashes have ended.
        // Include a repeated position and require release between responses.
        var area=new[] {100,100,900,900};
        var ordered=new PointerRule("vanish",area,Remember:"sequence",Count:3,QuietMs:90);
        var late=new VisualEvents(ordered);
        var detector=new VisualRegions(area);
        long time=0;
        int[] sequence=[targets[1],targets[1],targets[0]];
        foreach (int pos in sequence)
        {
            foreach (var sample in new[]{Render([pos]),hidden})
            {
                for(int i=0;i<3;i++) late.Prime(detector.Detect(sample),width,height,time+=45);
            }
        }
        if (late.Recorded!=3) throw new Exception("Lost historical cue");
        foreach (int pos in sequence)
        {
            var move=late.Next(hidden,time+=500) ?? throw new Exception("Lost queued response");
            if (!late.ValidOn(hidden) || late.ValidOn(visible) || late.Finished)
                throw new Exception("Historical click skipped current verification");
            var where=WindowImage.PointFor(new(0,0,width,height),move);
            if (Math.Abs(where.X-(left+pos%columns*pitch+size/2))>2 ||
                Math.Abs(where.Y-(top+pos/columns*pitch+size/2))>2)
                throw new Exception("Wrong replay order");
            late.Commit();
            if (late.Next(Render([pos]),time+=60)!=null)
                throw new Exception("Did not wait for release");
        }
        if (!late.Finished) throw new Exception("Ordered rule did not finish");

        // A small status light governs a fixed response, then a movable
        // region governs a separate response in the very same program.
        var on=new PointerRule("appear",area,[500,500],QuietMs:0);
        var off=new PointerRule("vanish",area,QuietMs:0);
        var plan=new TurnDecision("program",StepBudget:2,Program:[on,off]);
        var composed=PointerProgram.Compile(hidden,plan,false) ?? throw new Exception("Rejected mixed rules");
        var signal=Render([0]);
        Step Trigger(Sample a,Sample b)
        {
            for(int i=0;i<3;i++) if (composed.Next(a,time+=30)!=null) throw new Exception("Early pulse");
            for(int i=0;i<4;i++) if (composed.Next(b,time+=30) is {} step) return step;
            throw new Exception("Missed transition");
        }
        if (Trigger(hidden,signal) is not {X:500,Y:500} || !composed.ValidOn(signal))
            throw new Exception("Missed fixed response");
        composed.Commit(signal);
        if (Trigger(signal,hidden) is not {X:<500,Y:<500} || composed.Finished)
            throw new Exception("Missed local response");
        composed.Commit(hidden);
        if (!composed.Finished || composed.CyclesDone!=1 ||
            PointerProgram.Compile(hidden,plan with {Program=[off with {Count=-1}]},false)!=null ||
            PointerProgram.Compile(hidden,plan with {Program=[on with {Click=[1,2]}]},false)!=null)
            throw new Exception("Invalid cycle accounting or validation");

        // Recording on the rising edge must not authorize an early click.
        var rising=new VisualEvents(new("appear",area,Remember:"set",QuietMs:0));
        ExpectQuiet(rising,hidden,"idle");
        ExpectQuiet(rising,visible,"recorded but still visible");
        NextPoint(rising,hidden,0);
        if (rising.Recorded!=targets.Length) throw new Exception("Missing rising edge");
        // Consecutive rounds may contain the same signal in the same
        // place. Only the return of the previous click is an echo.
        foreach (var edge in new[]{"appear","vanish"})
        {
            var again = new VisualEvents(new(edge,area,QuietMs:0));
            for (int round=0;round<2;round++)
            {
                if (round==1 && edge=="vanish")
                {
                    ExpectQuiet(again,signal,"own feedback");
                    ExpectQuiet(again,hidden,"own feedback released");
                }
                ExpectQuiet(again,edge=="appear" ? hidden : signal,"waiting for edge");
                NextPoint(again,edge=="appear" ? signal : hidden,round);
                again.Commit();
                again.Reset();
            }
        }
        recall.Reset();
        ExpectQuiet(recall,visible,"previous group");
        ExpectQuiet(recall,Render(targets.Skip(1)),"partial release");
        ExpectQuiet(recall,hidden,"end feedback");
        ExpectQuiet(recall,visible,"identical next group");
        NextPoint(recall,hidden,0);
        if (recall.Recorded!=targets.Length) throw new Exception("Dropped repeated group");
        var waiting = Learn();
        NextPoint(waiting, hidden, 0);
        waiting.Commit();
        ExpectQuiet(waiting, hidden, "missing feedback");
        if (waiting.Finished) throw new Exception($"{label} counted an unconfirmed round");
        foreach (var (phase, frame) in new[] {
            ("resized", new Sample(width - 24, height, new byte[(width - 24) * height * 3])),
            ("shifted", Render([], pitch / 2)),
            ("disappeared", Render([], blank: true))
        })
        {
            var stale = Learn();
            NextPoint(stale, hidden, 0);
            if (stale.ValidOn(frame)) throw new Exception($"{label} retained a target after layout {phase}");
            ExpectQuiet(stale, frame, phase);
        }
    }
}
