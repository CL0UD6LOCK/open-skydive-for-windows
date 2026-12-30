using System.IO;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static void LocalSources()
    {
        static void Check(bool ok, string scenario)
        {
            if (!ok) throw new InvalidOperationException("Local source regression: " + scenario);
        }

        var screen = new Snapshot(new(0, 0, 800, 600), [], "frame");
        var stroke=new Step("drag",Text:"shape",X:400,Y:400,EndX:600,EndY:600){EqualSides=true};
        var strokes=new Plan([stroke,stroke],true);
        var next=DeepSeek.NormalizeGestures(strokes,screen);
        Check(!next.Finish && next.Actions is [{ X:425,EndX:575,Y:400,EndY:600 }] &&
            strokes.Actions.Length==2,"one gesture then observe, with equal pixel sides");
        Check(DeepSeek.NormalizeGestures(strokes,screen with {Image=null})==strokes,"no invented drawing geometry");
        var joined=DeepSeek.NormalizeGestures(new Plan([stroke with {Attach="top",Y=200,EndY=360}],false),
            screen with {LastDrag=stroke});
        Check(joined.Actions is [{X:440,EndX:560,Y:240,EndY:400}],"alignment respects pixel proportions");
        var mode = new ControlRef(1,"Button","Tint",new(10,10,40,40),null!,false,false)
            {State="Off",ToolGroup="Options"};
        var alternate=mode with {Id=2,Rect=new(45,10,75,40),Name="Inspect",State="On"};
        var offered=screen with {Items=[mode,alternate]};
        var active=screen with {Items=[mode with {State="On"},alternate with {State="Off"}]};
        var use=new Step("point",Text:"apply",X:500,Y:480){Purpose="apply"};
        var select=new Step("click",1);
        var batch=new Plan([select,use],true,Evidence:"premature");
        Check(DeepSeek.NormalizeGestures(batch,offered) is {Actions:[{Op:"click",Id:1}],Finish:false,Evidence:null},
            "activate a mode separately from applying it");
        Check(DeepSeek.NormalizeGestures(batch,active) is {Actions:[{Op:"point",X:500,Y:480}],Finish:false},
            "an already active mode can be applied immediately");
        Check(ToolSelection.IsChoice(active,active.Items[0]) &&
              ToolSelection.AlreadyActive(active,select,active.Items[0]) &&
              !ToolSelection.AlreadyActive(active,select with {Purpose="off"},active.Items[0]) &&
              !ToolSelection.IsChoice(active,active.Items[0] with {Role="CheckBox"}) &&
              !ToolSelection.IsChoice(active,active.Items[0] with {ToolGroup=null}) &&
              !ToolSelection.IsChoice(active with {InPopup=true},active.Items[0]) &&
              !ToolSelection.IsChoice(screen with {Items=[mode]},mode),"preserve genuine toggle semantics");
        Check(DeepSeek.NormalizeGestures(batch with { Actions=[select,use with {Chat="send"}]},offered).Actions.Length==2 &&
              DeepSeek.NormalizeGestures(batch,offered with {Image=null})==batch,"never split sends or unobserved targets");
        Check(DeepSeek.CanvasStep(offered,use,1,6,null) is {Preparing:not null,Actions:[{Op:"click",Id:1}], Finish:false}
            && DeepSeek.CanvasStep(active,use,1,6,null) is {Preparing:null,Actions:[{Op:"point",X:500,Y:480}],Finish:false}
            && DeepSeek.CanvasStep(active with {PendingMark="test"},null,0,null,"done")==null
            && DeepSeek.CanvasStep(active,null,0,null,"done") is {Actions:[],Finish:true}
            && DeepSeek.CanvasStep(active,use,9,null,null)==null
            && DeepSeek.CanvasStep(active,use with {Op="key"},1,null,null)==null
            && DeepSeek.CanvasStep(active,use with {X=1200},1,null,null)==null,
            "stage the tool, recheck the current target and never finish on a preparation");
        var dab=DeepSeek.CanvasStep(active,use,1,6,null)!.Actions.Single();
        Check(!dab.CanvasFill && DeepSeek.CanvasStep(active,use with {Purpose="fill"},1,6,null)
            is {Actions:[{CanvasDab:true,CanvasFill:true,Purpose:"apply"}]},"preserve fill intent across gesture normalization");
        Check(Agent.IsCanvasDab(active,dab,new(400,288)) &&
            !Agent.IsCanvasDab(active,use,new(400,288)) &&
            !Agent.IsCanvasDab(active,dab,new(25,25)) &&
            !Agent.IsCanvasDab(active with { InPopup=true },dab,new(400,288)),
            "only a prepared, unobstructed canvas point is a stationary brush stroke");
        var color=mode with {Id=3,Name="Red",Role="ListItem",ToolGroup="Palette",State=null};
        var slot=color with {Id=4,Name="Ink: Dark red",Role="RadioButton",State="Selected"};
        var palette=active with {Items=[..active.Items,color,slot]};
        var matching=active with {Items=[..active.Items,color,slot with {Name="Ink: Red"}]};
        Check(DeepSeek.CanvasStep(palette,use,1,9,null,3) is {Actions:[{Op:"click",Id:3}]} &&
              DeepSeek.CanvasStep(matching,use,1,9,null,3) is {Actions:[{Op:"point"}]} &&
              DeepSeek.CanvasStep(matching,use,2,9,null,3) is {Actions:[{Op:"click",Id:2}]} &&
              DeepSeek.CanvasStep(matching,use,0,9,null,3)==null,"distinguish tool changes from ink changes");
        var pixels=new byte[160*120*3];
        for (int y=30;y<105;y++) Array.Fill(pixels,(byte)235,(160*y+25)*3,110*3);
        Check(DrawingSurface.Estimate(new FrameWatch.Sample(160,120,pixels)) is { } sheet &&
            sheet.Contains(new(500,500)) && !sheet.Contains(new(500,100)) && !sheet.Contains(new(890,500)),
            "screen-relative page with off-center top and bottom margins");
        Check(DrawingSurface.Estimate(new FrameWatch.Sample(160,120,new byte[pixels.Length]))==null,
            "unbounded flat surface has no inferred edges");
        var pair = new Step("stroke",Text:"parallel")
            { PathData="M 300 400 L 300 600 M 600 400 L 600 600" };
        var board = new Snapshot(screen.Bounds, active.Items, "observed")
            { Drawing=true, LocalFrame=new FrameWatch.Sample(160,120,pixels) };
        var group = DeepSeek.NormalizeGestures(new Plan([pair],true),board);
        var firstLine = group.Actions.Single();
        Check(!group.Finish && firstLine is { Op:"drag", X:300, EndX:300, NextStroke:{ X:600, EndX:600, NextStroke:null } } &&
            StrokeGeometry.Group(pair,"M 300 400 L 300 600 M 600 400 Q 660")==null &&
            StrokeGeometry.Group(pair,"M 300 400 L 300 600 M 600 400 L 600 1010")==null,
            "separate paths never bridge pen lifts or accept partial invalid strokes");
        var surface = new Target(3,4,"surface","canvas");
        var pending = new StrokeContinuation(surface,board,firstLine);
        var marked = (byte[])pixels.Clone();
        Array.Clear(marked, (47*160+47)*3,3);
        var afterLine = board with {LocalFrame=new FrameWatch.Sample(160,120,marked)};
        Check(pending.Resume(surface,afterLine)==firstLine.NextStroke &&
            pending.Resume(surface,board)==null &&
            pending.Resume(surface,afterLine with {Items=offered.Items})==null &&
            pending.Resume(surface,afterLine with {InPopup=true})==null &&
            pending.Resume(surface,afterLine with {Bounds=new(10,10,810,610)})==null &&
            pending.Resume(surface with {Handle=7},afterLine)==null,
            "require visible ink, same tool, same canvas and same window before next stroke");
        var curve = new Step("stroke",Text:"outline") {PathData="M 300 400 Q 400 200 500 400 C 500 600 300 600 300 400 Z"};
        var traced=DeepSeek.NormalizeGestures(new Plan([curve],true),screen).Actions.Single();
        Check(traced.Op=="drag" && traced.Points is {Length:17} arc && arc[4] is [400,300] &&
              arc[12] is [400,550] && arc[0].SequenceEqual(arc[^1]),"sample curves with endpoints and closure");
        Check(new[]{"M 1 2 L 1001 500","M 1 2 Q 40 50 40","M 1 2 L -8 2","M 1 2 M 3 4","M 1 2 L 1 2",
                    "M 1 2 L 10.5 20", "M 0 1"+string.Concat(Enumerable.Repeat(" Q 10 10 50 50",17))}
              .All(s=>StrokeGeometry.Parse(s)==null),"invalid or oversized curves never dispatch");
        var longPath = "M 100 400" + string.Concat(Enumerable.Range(1,10)
            .Select(i => $" Q {75+i*50} 300 {100+i*50} 400")) + " Z";
        Check(StrokeGeometry.Parse(longPath) is {Length:42} curvePoints &&
            curvePoints[40] is [600,400] && curvePoints[41] is [100,400], "long curve keeps closure and endpoints");
        var loop=new Step("stroke",Text:"outline"){Points=[[300,300],[400,320],[400,430],[300,300]]};
        var line=DeepSeek.NormalizeGestures(new Plan([loop],true),screen);
        Check(!line.Finish && WindowImage.ValidStroke(line.Actions[0]),"close shapes in one stroke");
        Agent.Validate(line,screen,[]);
        var corners=new Native.Pt[]{new(10,10),new(60,20),new(40,80),new(10,10)};
        var strokePath=WindowImage.StrokePath(corners);
        Check(strokePath[^1]==corners[0] && corners.All(strokePath.Contains) && strokePath.Length<=168,"continuous path through all corners");
        Check(!WindowImage.ValidStroke(line.Actions[0] with {Points=[[300,300],[1001,450],[300,300]]}) &&
              !WindowImage.ValidStroke(line.Actions[0] with {Points=[[300,300],[300,300]]}) &&
              !WindowImage.ValidStroke(line.Actions[0] with {Mouse="middle"}),"invalid stroke rejected");
        var click = new Step("click", X: 420, Y: 610) { Label = "Canvas", Region = [380, 550, 480, 680] };
        var plan = new Plan([click], false, StepBudget: 12, Evidence: "observed");
        foreach (var tap in new[] { click, click with { X = 0, Y = 1000 }, click with { X = 1000, Y = 0 } })
        {
            var before = plan with { Actions = [tap] };
            var result = Agent.NormalizeClick(before, screen);
            Check(result.Actions.Length == 1 && result.Actions[0] == (tap with { Op = "point" }) &&
                (result with { Actions = before.Actions }) == before && before.Actions[0] == tap,
                $"coordinate click ({tap.X}, {tap.Y}) must preserve metadata and original plan");
        }

        static void Unchanged(Plan input, Snapshot view, string scenario)
        {
            var actions = input.Actions.ToArray();
            var result = Agent.NormalizeClick(input, view);
            Check(result.Actions.SequenceEqual(actions) && input.Actions.SequenceEqual(actions) &&
                (result with { Actions = input.Actions }) == input, scenario);
        }
        var item = new ControlRef(1, "MenuItem", "Item", screen.Bounds, null!, false, false) { Menu = new(null!, 0) };
        Unchanged(plan, screen with { Image = null }, "no screenshot");
        Unchanged(plan, screen with { Items = [item] }, "native menu");
        Unchanged(plan with { NeedVision = true }, screen, "new screenshot requested");
        Unchanged(plan with { Actions = [] }, screen, "no actions");
        Unchanged(plan with { Actions = [click, click] }, screen, "batch");
        foreach (var invalid in new[]
        {
            new Step("click"), click with { Id = 1 }, click with { Id = -1 }, click with { Op = "hover" },
            click with { Mouse = "right" }, click with { Mouse = "middle" }, click with { Key = "enter" },
            click with { X = -1 }, click with { Y = -1 }, click with { X = 1001 }, click with { Y = 1001 },
            click with { EndX = 0 }, click with { EndY = 0 }
        })
            Unchanged(plan with { Actions = [invalid] }, screen, $"ineligible action {invalid}");

        var crop = new System.Windows.Int32Rect(1457,884,300,198);
        var start = new Step("point",X:837,Y:820);
        var aimed = DeepSeek.MapAim(start,516,742,crop,1920,1206);
        Check(!aimed.Retry && !aimed.Adjusted && aimed.X==840 && aimed.Y==855,"map cropped detail to original without retry state");
        Check(DeepSeek.MapAim(start,-1,-1,crop,1920,1206)==start && DeepSeek.MapAim(start,0,0,crop,1920,1206)==start,
            "ignore unavailable and distant coordinates");
        Check(Agent.DescribesToggle(start with {Text="关闭标记的可见性"},null) &&
            !Agent.DescribesToggle(start with {Text="关闭文档"},null),"toggle vs closing a document");
        var edit = new Decision("operate", OpenLocal: true);
        void Reject(string goal, string scenario, Decision? route = null)
        {
            try { LocalDocument.From(goal, route ?? edit); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Unexpected local binding: " + scenario);
        }

        var dir = Directory.CreateTempSubdirectory("SkySources-");
        string Source(string name) => Path.Combine(dir.FullName, name);
        string[] valid = ["work.png", "Work [draft] (2).v1.3.JPG", "work.png copy.v2.jpg", "work.png原图.jpg"];
        string[] unsupported = ["work.png.exe", "work.png backup.exe", "work.png原图.exe"];
        var files = valid.Concat(unsupported).Select(Source).ToArray();
        try
        {
            // All prefixes and lookalikes exist. Only the full quoted filename may match.
            foreach (var path in files) File.WriteAllBytes(path, Array.Empty<byte>());
            foreach (var name in valid)
            {
                var path = Source(name);
                var file = LocalDocument.From($"在编辑器打开 \"{path}\" 并修改副本", edit);
                Check(file == new LocalDocument(path, false), $"full filename {name}");
                Check(file!.InTitle($"[{name}] • Editor") && !file.InTitle($"{name}.bak - Editor"), $"title {name}");
            }
            var source = Source(valid[0]);
            var goal = $"Open \"{source}\"";
            Check(LocalDocument.From(goal, edit with { Mode = "open" }) == new LocalDocument(source, true), "open mode");
            Check(LocalDocument.From(goal, edit with { OpenOnly = true }) == new LocalDocument(source, true), "open only");
            Check(LocalDocument.From("Open the editor", new Decision("operate")) == null &&
                LocalDocument.From(goal, edit with { OpenLocal = false }) == null &&
                LocalDocument.From(goal, edit with { Mode = "reply" }) == null, "plain commands");
            foreach (var name in unsupported) Reject($"Open \"{Source(name)}\"", name);
            Reject("Open the editor", "missing literal");
            Reject("Open work.png", "relative path");
            Reject(@"Open \\server\share\work.png", "network path");
            Reject($"Open \"{Source("missing.png")}\"", "missing file");
            var traversal = Path.Combine(dir.FullName, "..", dir.Name, valid[0]);
            Reject($"Open \"{traversal}\"", "traversal");
            Reject($"Open \"{source}:stream\"", "alternate stream");
            Reject($"{goal} and \"{Source(valid[1])}\"", "multiple files");
            Reject(goal, "new document", edit with { NewDocument = true });
            Reject(goal, "screenshot", edit with { InsertDesktopImage = true });
            Reject(goal, "close window", edit with { CloseWindow = true });
            Reject(goal, "staged command", edit with { Stages = [new TaskStage("open")] });
        }
        finally
        {
            foreach (var path in files) File.Delete(path);
            dir.Delete();
        }
    }
}
