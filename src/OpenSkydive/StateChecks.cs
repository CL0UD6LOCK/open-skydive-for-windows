using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class RangePlanner : IPlanner
    {
        int turn;
        public Task<Plan> Next(string goal,Target target,Snapshot view,List<string> history,CancellationToken ct)
        {
            var control=view.Items.Single(c=>c.Name=="偏移量");
            if(++turn==1 && control.Range is {Min:-50,Max:50,Value:0})
                return Task.FromResult(new Plan([new Step("setRange",control.Id){Value=-12.5}],true));
            if(turn==2 && control.Range?.Value==-12.5)
                return Task.FromResult(new Plan([],true,Evidence:"偏移量 -12.5"));
            throw new Exception("Missing range readback");
        }
    }

    static async Task StateWindows(string log,bool live,CancellationToken ct)
    {
        var panel=new StackPanel{Margin=new Thickness(20)};
        var window=new Window{Title="Layout options",Width=400,Height=300,Content=panel,Left=140,Top=150};
        var slider=new Slider{Minimum=-50,Maximum=50,Value=0,Height=50};
        AutomationProperties.SetName(slider,"偏移量");
        panel.Children.Add(slider);
        var api=live?(File.Exists(ApiSettings.FilePath)?ApiSettings.Load(ApiSettings.FilePath):ApiSettings.Detect()):null;
        void Log(string message)=>File.AppendAllText(log,message+Environment.NewLine);
        try
        {
            window.Show();
            var target=new Target(new WindowInteropHelper(window).Handle,Environment.ProcessId,"Layout",window.Title);
            await FocusTest(target,ct);
            var start=await Task.Run(()=>Desktop.Inspect(target,ct),ct);
            var item=start.Items.Single(c=>c.Role=="Slider");
            if(Desktop.CanSetRange(item,double.NaN) || Desktop.CanSetRange(item,50.01) ||
                Desktop.CanSetRange(item with {Role="ProgressBar"},30)) throw new Exception("Invalid range");
            slider.Value=1;
            bool committed=false;
            try
            {
                await Task.Run(()=>Desktop.SetRange(target,item,item.Rect.Center,-20,()=>committed=true,ct),ct);
                throw new Exception("Accepted a stale value");
            }
            catch(TargetUnavailableException) when(!committed && slider.Value==1) {}
            slider.Value=0;
            int changes=0;
            slider.ValueChanged+=(_,_)=>changes++;
            var agent=new Agent(api==null?new RangePlanner():new DeepSeek(api.Key){Api=api},Log){MotionTrace=Log};
            await agent.Run(target,"将偏移量滑块设为 -12.5，确认数值。",ct);
            Log($"range={slider.Value} changes={changes} actions={agent.Count} calls={agent.ModelCalls}");
            if(slider.Value!=-12.5 || changes!=1 || agent.Count!=1 || agent.ModelCalls!=2)
                throw new Exception("Wrong value or repeated action");
            if(live) return;

            panel.Children.Clear();
            string[] labels=["标注","网格","对齐"];
            var boxes=labels.Select(s=>new CheckBox{Content=s,Height=50,FontSize=18}).ToArray();
            boxes[0].IsChecked=true;
            var events=new List<string>();
            foreach(var box in boxes)
            {
                panel.Children.Add(box);
                box.Checked+=(_,_)=>events.Add("+"+box.Content);
                box.Unchecked+=(_,_)=>events.Add("-"+box.Content);
            }
            Task refresh=Task.CompletedTask;
            async Task Refresh()
            {
                panel.Children.Remove(boxes[2]);
                await Task.Delay(1050,ct);
                panel.Children.Insert(0,boxes[2]);
            }
            boxes[1].Checked+=(_,_)=>refresh=Refresh();
            window.UpdateLayout();
            var path=Path.GetFullPath($"state-{Guid.NewGuid():N}.dat");
            var library=new SkillLibrary(path);
            using var transport=new HttpClient(new RoutineTransport(labels,null));
            var batch=new Agent(new DeepSeek("fake",transport:transport){Skills=library},Log){MotionTrace=Log};
            await batch.Run(target,"依次勾选标注、网格、对齐",ct);
            await refresh;
            Log($"events={string.Join(',',events)} calls={batch.ModelCalls} actions={batch.Count}");
            if(!events.SequenceEqual(["+网格","+对齐"]) || batch.Count!=2 || batch.ModelCalls!=2 ||
                library.Current.Entries.Length!=0) throw new Exception("Delayed batch failed");
            using var repeat=new HttpClient(new RoutineTransport(labels,null));
            var unchanged=new Agent(new DeepSeek("fake",transport:repeat){Skills=library},Log);
            await unchanged.Run(target,"依次勾选标注、网格、对齐",ct);
            if(!unchanged.ResultObserved || unchanged.Count!=0 || events.Count!=2 || library.Current.Entries.Length!=0)
                throw new Exception("Already satisfied batch was replayed");
            Log("All states already satisfied, zero inputs");
        }
        finally {window.Close();}
    }
}
