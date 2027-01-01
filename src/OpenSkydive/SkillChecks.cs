using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal const string ImplicitFlow = "打开obs录屏，然后画个图，把图片发给文件传输助手，最后关闭录屏";
    internal static int SkillTest(string mode)
    {
        var log=mode[2..]+".txt";
        File.WriteAllText(log,"");
        try
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(110));
            CheckSkills(log);
            if(mode=="--skills-live")
            {
                var api=File.Exists(ApiSettings.FilePath)?ApiSettings.Load(ApiSettings.FilePath):ApiSettings.Detect();
                var model=new DeepSeek(api.Key){Api=api};
                foreach(var goal in new[]{ImplicitFlow, "开始计时台采样，然后新建一张图画一个三角形，最后停止采样", ImplicitFlow})
                {
                    var decision=model.Decide(goal,stop.Token).GetAwaiter().GetResult();
                    var parts=WorkPhase.Bind(goal,decision.Workflow);
                    File.AppendAllText(log,string.Join(" ",parts.Select(p=>$"{p.Op}/{p.App}/{p.Inferred}/{p.From}/{p.Reuse}"))+"\n");
                    if(goal==ImplicitFlow && parts is not [{Op:"start"},{ProducesDrawing:true,Inferred:true},
                        {Op:"deliver",From:2,Recipient:"文件传输助手"},{Op:"stop",Reuse:1}]) throw new Exception("Broken implicit plan");
                }
            }
            File.AppendAllText(log,"OK\n");
            return 0;
        }
        catch(Exception e)
        {
            File.AppendAllText(log,$"{e.GetType().Name} {e.Data["binding"]} {e.StackTrace}");
            return 1;
        }
    }

    static void CheckSkills(string log)
    {
        WorkPhase[] flow=[new("start",App:"OBS Studio",Mention:"obs",Through:1),
            new("operate",App:"Paint",Drawing:true,Through:2){Inferred=true},
            new("deliver",App:"WeChat",From:2,Recipient:"文件传输助手",Kind:"image",Through:3){Inferred=true,ServiceInbox=true},
            new("stop",Reuse:1,Through:4)];
        var bound=WorkPhase.Bind(ImplicitFlow,flow);
        if(!WorkPhase.Bind(ImplicitFlow,bound).SequenceEqual(bound)) throw new Exception("Binding drift");
        void Reject(WorkPhase item)
        {
            try{ WorkPhase.Bind(ImplicitFlow,[flow[0],flow[1],item,flow[3]]); }
            catch(InvalidOperationException){return;}
            throw new Exception("Unexpected authorization");
        }
        Reject(flow[2] with {ServiceInbox=false});
        Reject(flow[2] with {ServiceInbox=false,Inferred=false,Mention=flow[2].Recipient});
        Reject(flow[2] with {Recipient="错的人"});
        Reject(flow[2] with {App="cmd"});
        Reject(flow[2] with {From=1});
        string path=Path.GetFullPath("isolated-"+Guid.NewGuid()+".dat");
        var lib=new SkillLibrary(path);
        const string goal="打开 Layout，勾选 Highlight";
        Target t=new(10,20,"local","sample");
        Snapshot View(bool one,bool two,int second=2) => new(new(0,0,500,500),[
            new(1,"TabItem","Layout",new(30,40,120,70),null!,false,false){State=one?"Selected":"Unselected"},
            new(second,"CheckBox","Highlight",new(30,80,160,120),null!,false,false){State=two?"On":"Off"}]);
        var start=View(false,false);
        var plan=new Plan([],false){Routine=["selected","on"],Args=["Layout","Highlight"]};
        ControlRoutine Make(Plan p) => ControlRoutine.Compile(lib,goal,t,start,p)??throw new Exception("Compile");
        var run=Make(plan);
        var satisfied=View(true,false);
        var noChange=Make(plan);
        if(noChange.Next(goal,t,View(true,true))!=null || !noChange.AlreadySatisfied)
            throw new Exception("Ignored satisfied batch");
        var mixed=start with {Items=[start.Items[1],start.Items[1] with {Id=3,Name="Guides",State="On"}]};
        var on=new Step("click",2){Purpose="on"};
        if(ControlRoutine.Normalize(new([on,on with {Id=3}],false),mixed).Routine is not ["on","on"])
            throw new Exception("Changed intent");
        try
        {
            ControlRoutine.Normalize(new([new("click",2),new("click",3)],false),mixed);
            throw new Exception("Inverted mixed controls");
        }
        catch(ObserveAgain ex) when(ex.Reason==Obstacle.InvalidAction) { }
        var byId=ControlRoutine.Compile(lib,goal,t,satisfied,plan with {Args=null,TargetIds=[1,2]});
        if(byId?.Next(goal,t,satisfied)?.Actions is not [{Id:2}]) throw new Exception("Reversed selection");
        var linked=Make(plan);
        linked.Sent(linked.Next(goal,t,start)!.Actions[0]);
        if(linked.Next(goal,t,View(true,true))!=null || lib.Current.Entries.Length!=0)
            throw new Exception("Replayed or learned automatic change");
        var lag=Make(plan);
        lag.Sent(lag.Next(goal,t,start)!.Actions[0]);
        if(lag.Next(goal,t,start)?.Actions is not [{Op:"wait",WaitFor:{} until}] ||
            until.Matches(start) || !until.Matches(satisfied) || lag.Next(goal,t,View(true,false,29))?.Actions is not [{Id:29}])
            throw new Exception("Delayed transition");
        var gone=new WaitCondition("Highlight",Gone:true);
        var absent=start with {Items=[start.Items[0]]};
        if(gone.Matches(start) || !gone.Matches(absent) || gone.Matches(absent with {Omitted=1}) ||
            gone.Matches(absent with {PageCount=2}) || gone.Matches(absent with {Items=[]}) ||
            (gone with {State="On"}).Valid) throw new Exception("False disappearance");
        if(run.Next(goal,t,start)?.Actions[0].Id!=1 || run.Next(goal,t,View(true,false))!=null ||
            lib.Current.Entries.Length!=0) throw new Exception("Learned without dispatch");
        run=Make(plan);
        var step=run.Next(goal,t,start)!.Actions[0]; run.Sent(step);
        if(run.Next(goal,t with {Pid=21},View(true,false))!=null) throw new Exception("Lost target");
        run=Make(plan);
        run.Sent(run.Next(goal,t,start)!.Actions[0]);
        var fresh=View(true,false,33);
        var second=run.Next(goal,t,fresh)!.Actions[0];
        if(second.Id!=33 || lib.Current.Entries.Length!=0) throw new Exception("Cached reference");
        run.Sent(second);
        run.Next(goal,t,View(true,true,35));
        lib=new(path);
        var code=lib.Candidates("controls").Single();
        var reuse=plan with {SkillId=code.Id,Routine=null};
        var adapted=Make(reuse with {Routine=["use","focused"]});
        adapted.Sent(adapted.Next(goal,t,start)!.Actions[0]);
        var textView=View(true,false);
        textView.Items[1]=textView.Items[1] with {Role="Edit",State=null,Editable=true};
        adapted.Sent(adapted.Next(goal,t,textView)!.Actions[0]);
        textView.Items[1]=textView.Items[1] with {Focused=true};
        adapted.Next(goal,t,textView);
        if(lib.Candidates("controls").Length!=2 || !lib.Configure(true,new HashSet<string>{
            lib.Candidates("controls").Single(c=>c.Id!=code.Id).Id})) throw new Exception("Adaptation replaced original");
        if(Make(reuse).Next(goal,t,start)==null || Make(reuse with {Routine=["on","on"]}).Next(goal,t,start)!=null ||
            ControlRoutine.Compile(lib,goal,t,start,plan with {Routine=["shell","on"]})!=null ||
            ControlRoutine.Compile(lib,goal,t,start,plan with {Args=["Layout","hidden"]})!=null ||
            Make(reuse).Next(goal,t,start with {Items=[..start.Items,start.Items[0]]})!=null)
            throw new Exception("Program scope");
        for(int i=0;i<2;i++){
            run=Make(reuse); run.Sent(run.Next(goal,t,start)!.Actions[0]);
            if(run.Next(goal,t,start)?.Actions is not [{Op:"wait",WaitFor.State:"Selected"}] ||
                run.Next(goal,t,start)!=null) throw new Exception("Replayed");
        }
        if(lib.Candidates("controls").Length!=0) throw new Exception("Stale code");
        lib.Result(code,true);
        var signal=SkillCode.Pointer([new("color",[100,200,500,600],[350,450],"green")]);
        lib.Result(signal,true);
        lib.Result(SkillCode.Flow(bound),true);
        var request=new TurnDecision("program",StepBudget:4,Program:[new("use",[10,20,900,950],[400,600])]){SkillId=signal.Id};
        var compiled=DeepSeek.BindSignals(request,new SkillLibrary(path).Candidates("signals"));
        if(compiled.Program is not [{When:"color",Color:"green",Click:[400,600]}] ||
            DeepSeek.BindSignals(request,[]).Program!=null) throw new Exception("Lost signal arguments");
        var unpacked=System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(path),null,
            System.Security.Cryptography.DataProtectionScope.CurrentUser);
        var json=System.Text.Encoding.UTF8.GetString(unpacked);
        if(new[]{"Highlight","Layout","WeChat","OBS","Area","Paint","Recipient","Click"}.Any(json.Contains))
            throw new Exception("Persisted a parameter");
        lib.Configure(false,new HashSet<string>{code.Id});
        lib=new(path);
        if(lib.Current.Enabled || lib.Candidates("signals").Length!=0 || lib.Current.Entries.Length!=2) throw new Exception("Settings");
        File.WriteAllText(path,"broken");
        lib=new(path); lib.Result(code,true);
        if(!lib.ReadFailed || File.ReadAllText(path)!="broken") throw new Exception("Corruption");
        File.Delete(path);
        File.AppendAllText(log,"binding, fresh IDs, verified learning, reload, adaptation, stale variants, isolated storage OK\n");
    }

    sealed class RoutineTransport(string[] names,string? id):HttpMessageHandler
    {
        int n;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var payload=await request.Content!.ReadAsStringAsync(ct);
            if(id!=null && n==0 && !payload.Contains(id)) throw new Exception("No skill offered");
            var reply=n++==0 ? new Plan([],false){Args=names,Routine=id==null?["on","on","on"]:null,SkillId=id}
                : new Plan([],true,Evidence:"all checked");
            return new(System.Net.HttpStatusCode.OK){Content=JsonContent.Create(new {choices=new[]{new{message=new{content=JsonSerializer.Serialize(reply)}}}})};
        }
    }

    static async Task SkillWindows(string log,bool live,CancellationToken ct)
    {
        string path=Path.GetFullPath("window-"+Guid.NewGuid()+".dat");
        var api=live?(File.Exists(ApiSettings.FilePath)?ApiSettings.Load(ApiSettings.FilePath):ApiSettings.Detect()):null;
        for(int n=0;n<3;n++)
        {
            string[] labels=n==0?["横线","边框","标尺"]:n==1?["图例","刻度","阴影"]:["预览","参考线"];
            var box=new StackPanel{Margin=new Thickness(20)};
            var window=new Window{Title="Options "+n,Width=350,Height=260,Content=box,Left=160,Top=140};
            List<string> events=[];
            foreach(var name in n==0?labels:labels.Reverse())
            {
                var option=new CheckBox{Content=name,Height=52,FontSize=18};
                option.Checked+=(_,_)=>events.Add(name);
                option.Unchecked+=(_,_)=>events.Add("-"+name);
                box.Children.Add(option);
            }
            try
            {
                window.Show();
                var t=new Target(new WindowInteropHelper(window).Handle,Environment.ProcessId,"Options",window.Title);
                await FocusTest(t,ct);
                var library=new SkillLibrary(path);
                var id=library.Candidates("controls").SingleOrDefault()?.Id;
                using var transport=new HttpClient(new RoutineTransport(labels,id));
                var model=api==null ? new DeepSeek("fake",transport:transport){Skills=library}
                    : new DeepSeek(api.Key){Api=api,Skills=library};
                var agent=new Agent(model,s=>File.AppendAllText(log,s+"\n"))
                    {MotionTrace=s=>File.AppendAllText(log,s+"\n")};
                await agent.Run(t,"依次勾选"+string.Join("、",labels),ct);
                var passed=new SkillLibrary(path).Current.Entries.SingleOrDefault()?.Passed;
                File.AppendAllText(log,$"window={n} actions={agent.Count} calls={agent.ModelCalls} passed={passed} reused={agent.ReusedSkills} events={string.Join(',',events)}\n");
                if(!labels.SequenceEqual(events) || passed!=n+1 || agent.ModelCalls!=2 || agent.ReusedSkills!=(n==0?0:1))
                    throw new Exception("Unexpected local program outcome");
            }
            finally {window.Close();}
        }
        File.Delete(path);
    }
}
