using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class CanvasProbe(IPlanner model, string name, Action<string> log) : IPlanner
    {
        int turns;
        public async Task<Plan> Next(string goal,Target target,Snapshot view,List<string> history,CancellationToken ct)
        {
            if (++turns>15 || !Title(target.Handle).Contains(name,StringComparison.OrdinalIgnoreCase))
                throw new Exception("Outside the temporary document");
            log($"view={turns} image={view.Image!=null} menu={view.InMenu} controls={view.Items.Count} "+
                string.Join(" ",view.Items.Where(x=>x.Role=="MenuItem"||x.Role=="Button").Take(45).Select(x=>$"{x.Id}.{x.Name}")));
            if (view.Image!=null) File.WriteAllBytes($"observation-{turns}.jpg",Convert.FromBase64String(view.Image));
            var plan=await model.Next(goal,target,view,history,ct);
            log("proposal="+string.Join(",",plan.Actions.Select(a=>$"{a.Op}/{a.Key}/{a.Text}/{a.Id}/{a.X},{a.Y}"))+
                $" done={plan.Finish} vision={plan.NeedVision} issue={plan.Problem}");
            foreach(var a in plan.Actions)
            {
                if (a.Op=="wait" || a.Op=="key" && a.Key is "ctrl+j" or "ctrl+0" or "ctrl+z" or "ctrl+d" or "enter") continue;
                var label = a.Id>0 ? view.Items.FirstOrDefault(i=>i.Id==a.Id)?.Name ?? "" : a.Text;
                if (a.Op is "hover" or "click" or "point" &&
                    !System.Text.RegularExpressions.Regex.IsMatch(label, @"(?i)文件|保存|删除|生成|关闭|退出|上传|共享|导出|登录|扩展|帮助|save|close|delete|export|send|share|publish|cloud|generat")) continue;
                throw new Exception("Outside local editing test");
            }
            return plan;
        }
    }

    internal static int DocumentOpenCheck(Application app,string mode)
    {
        int code=1;
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        app.Startup+=async (_,_)=>{
            var time=Stopwatch.StartNew();
            void Log(string s)=>File.AppendAllText(mode[2..]+".txt",$"{time.ElapsedMilliseconds}ms {s}\n");
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(115));
                var ct=deadline.Token;
                var seed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"President_Barack_Obama.jpg");
                string goal=$"讲我桌面上的\"{seed}\"移动到ps，然后把奥巴马给抠图出来";
                var model=Live();
                var apps=AppCatalog.Discover(goal,ct);
                var decision=await model.Decide(goal,ct,apps);
                Log($"route={decision.Mode}/{decision.App} openLocal={decision.OpenLocal} visual={decision.Visual} only={decision.OpenOnly} candidate={decision.Candidate}");
                if(LocalDocument.From(goal,decision) is not {Only:false} file || file.FilePath!=seed) throw new Exception("File not bound");
                var selected=await AppCatalog.ResolveOption(goal,apps,decision,ct);
                if(selected==null || !selected.Name.Contains("Photoshop",StringComparison.OrdinalIgnoreCase)) throw new Exception("Could not identify editor");
                var t=await selected.Open(ct);
                if(!t.Process.Equals("Photoshop",StringComparison.OrdinalIgnoreCase))throw new Exception("Wrong app");
                await t.Activate(ct);
                bool resume=mode=="--portrait-resume";
                string scratch;
                if (resume)
                {
                    scratch=Title(t.Handle).Split(" @ ")[0];
                    if(!scratch.StartsWith("SkySubject-") || !scratch.EndsWith(".jpg")) throw new Exception("No test image active");
                }
                else
                {
                    scratch="SkySubject-"+Guid.NewGuid().ToString("N")[..6]+".jpg";
                    File.Copy(seed,Path.GetFullPath(scratch));
                }
                var agent=new Agent(new CanvasProbe(model,scratch,Log),Log,true)
                    {Document=resume?null:new LocalDocument(Path.GetFullPath(scratch),false),VisualFirst=true};
                await agent.Run(t,resume?"在当前已打开的照片上将前景人物抠出，背景透明，不保存不关闭。":goal,ct,opened:selected);
                Log($"steps={agent.Count} vision={agent.VisualRounds} outcome={agent.Outcome}");
                if (!Title(t.Handle).Contains(scratch))throw new Exception("No longer on test canvas");
                var after=WindowImage.Capture(t,new Snapshot(Bounds(t.Handle),[]),ct,true);
                File.WriteAllBytes("result.jpg",Convert.FromBase64String(after.Image!));
                Log("Check image and layers before declaring a pass.");
                code=0;
            }
            catch(Exception ex){Log(ex.ToString());}
            finally{app.Shutdown(code);}
        };
        return app.Run();
    }
}
