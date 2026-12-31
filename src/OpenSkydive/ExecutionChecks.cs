using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class DelayedEvidence : IResultCheck
    {
        internal int Calls;
        public Task<string?> Unmet(Target target,Snapshot view,CancellationToken ct) =>
            Task.FromResult<string?>(++Calls==1?"结果还在同步，先观察。":null);
    }

    sealed class Reroute(IPlanner? live,Action<string> log) : IPlanner, IOutcomeReviewer
    {
        int turn;
        public bool Reviewed;
        public int Reviews;
        public Task<Finding> Reassess(string goal, Snapshot view, CancellationToken ct)
        {
            if (view.Execution!=null) throw new Exception("Independent reviewer saw the attempted plan");
            Reviews++;
            if (live is IOutcomeReviewer reviewer) return reviewer.Reassess(goal,view,ct);
            return Task.FromResult(new Finding(true,"当前区域：已就绪"));
        }
        public async Task<Plan> Next(string goal,Target target,Snapshot view,List<string> history,CancellationToken ct)
        {
            var state=view.Execution??throw new Exception("No model feedback");
            log($"round={++turn} change={state.Change} obstacle={state.Obstacle} verify={state.CheckResult}");
            if (turn>10) throw new Exception("Unbounded replanning");
            if (view.Items.Any(i=>i.Name=="当前区域：已就绪")) Reviewed=true;
            if (live!=null) return await live.Next(goal,target,view,history,ct);
            Plan Click(int id) => new([new Step("click",id)],true)
                {Move=new("准备区域","启用","区域已就绪")};
            if (turn==1) return Click(98765);
            if (turn==2 && state is {Obstacle:"MissingControl",Recent:[{Result:"skipped"}]})
                return Click(view.Items.Single(c=>c.Name=="启用区域").Id);
            if (turn==3 && state.CheckResult && state.Recent[^1] is {Result:"dispatched",Move.Expected:"区域已就绪"} &&
                state.Change=="controls") return Click(view.Items.Single(c=>c.Name=="备用入口").Id);
            if (turn==4 && state.CheckResult && Reviewed) return new([],true);
            if (turn==5 && Reviewed && state.Obstacle=="InsufficientEvidence") return new([],true,Evidence:"当前区域：已就绪");
            if (turn==6 && Reviewed && state.Obstacle=="UnverifiedResult" && state.CheckResult &&
                state.Reassessment?.Contains("已就绪")==true)
                return new([],true,Evidence:"当前区域：已就绪");
            throw new Exception("Observation not carried across attempts: "+turn);
        }
    }

    static async Task CheckExecution(string path,bool live,CancellationToken ct)
    {
        void Log(string text)=>File.AppendAllText(path,text+Environment.NewLine);
        var probe=new ExecutionLoop();
        var t=new Target(1,2,"Sample","Sample");
        var frame=new Snapshot(new(0,0,600,500),[new(1,"Button","Control",new(5,5,50,30),null!,false,false)])
            { LocalFrame=new FrameWatch.Sample(1,1,[0,0,0]) };
        probe.Dispatched(t,frame,new([],false),new("click",1),true);
        var renumbered=frame with { Items=[frame.Items[0] with {Id=9}] };
        if (probe.Observe(t,renumbered).Change!="unchanged" ||
            probe.Observe(t,frame with {LocalFrame=null}).PixelsChanged!=null ||
            probe.Observe(t,frame with {LocalFrame=new(1,1,[255,0,0])}).Change!="pixels" ||
            probe.Observe(t with {Handle=3},frame).Change!="window")
            throw new Exception("Scene delta incorrect");
        for(int i=0;i<4;i++)
            if(!probe.TryReplan(Obstacle.MissingControl,null,null) || probe.Observe(t,frame).ReviewDue!=(i==1))
                throw new Exception("Early stop or redundant review");
        if(probe.TryReplan(Obstacle.RepeatedInput,null,null) || !probe.Verifying)
            throw new Exception("Dispatch status lost or unlimited attempts");
        probe.Dispatched(t,frame,new([],false){Move=new(Observe:"detail")},new("click",1));
        bool image=false,detail=false;
        probe.SelectObservation(true,ref image,ref detail);
        if(!image || !detail || !probe.TryReplan(Obstacle.RepeatedInput,"click",null) ||
            !probe.Observe(t,frame).ReviewDue || !probe.TryReplan(Obstacle.RepeatedInput,"click",null) ||
            probe.Observe(t,frame).ReviewDue) throw new Exception("Repeat review or observation selection failed");
        image=detail=false;
        probe.Dispatched(t,frame,new([],false){Move=new(Observe:"vision")},new("click",1));
        probe.SelectObservation(false,ref image,ref detail);
        if(image || detail) throw new Exception("Planner overrode capture permission");
        Log("renumbering, control-only, pixels, window, bounded recovery and observation permissions passed");

        var field=frame with { LocalFrame=new(100,100,new byte[30000]) };
        var drag=new Step("drag",X:400,Y:300,EndX:600,EndY:500);
        var other=drag with {X=700,EndX=800};
        for(int i=0;i<2;i++)
        {
            probe.Dispatched(t,field,new([],false),drag);
            probe.Dispatched(t,field,new([],false),other);
        }
        var changed=new byte[30000];
        Array.Fill(changed,(byte)255,12000,300);
        var elsewhere=new byte[30000];
        Array.Fill(elsewhere,(byte)255,0,300);
        if (!probe.Cyclic(t,field with {LocalFrame=new(100,100,elsewhere)},drag) ||
            probe.Cyclic(t,field with {LocalFrame=new(100,100,changed)},drag) ||
            probe.Cyclic(t with {Handle=2},field,drag) || probe.Cyclic(t,field,drag with {Mouse="right"}))
            throw new Exception("Cycle detection ignored target region, method or window");
        Log("alternating gestures, background animation and target changes passed");

        var box=new StackPanel {Margin=new Thickness(26)};
        var primary=new Button{Content="启用区域",Height=54};
        var alternate=new Button{Content="备用入口",Height=54,Visibility=Visibility.Collapsed};
        var state=new TextBlock{Text="当前区域：未就绪",FontSize=22,Margin=new Thickness(0,12,0,12)};
        box.Children.Add(state);box.Children.Add(primary);box.Children.Add(alternate);
        var window=new Window{Title="区域控制台",Content=box,Width=480,Height=300,WindowStartupLocation=WindowStartupLocation.CenterScreen};
        int one=0,two=0;
        primary.Click+=(_,_)=>{
            one++;
            primary.IsEnabled=false;
            state.Text="当前区域：主入口离线";
            alternate.Visibility=Visibility.Visible;
        };
        alternate.Click+=(_,_)=>{two++;state.Text="当前区域：已就绪";alternate.Content=state.Text;};
        try
        {
            window.Show();
            var target=new Target(new WindowInteropHelper(window).Handle,Environment.ProcessId,window.Title,window.Title);
            await FocusTest(target,ct);
            var planner=new Reroute(live?Live():null,Log);
            var validator=live?null:new DelayedEvidence();
            var agent=new Agent(planner,Log,live){ ResultCheck=validator };
            await agent.Run(target,"让当前区域进入就绪状态，核实状态后结束。",ct);
            Log($"primary={one} alternate={two} reviewed={planner.Reviewed} inputs={agent.Count} reassessed={planner.Reviews}");
            if (one!=1 || two!=1 || !planner.Reviewed || agent.Count!=2 || validator is {Calls:not 2} ||
                !live && planner.Reviews!=1)
                throw new Exception("Missing observation or repeated dispatch");
        }
        finally {window.Close();}
    }
}
