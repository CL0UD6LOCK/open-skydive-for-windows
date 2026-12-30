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
            if(view.Captions!=null) log("positions "+string.Join(" ",view.Captions.Where(c=>c.Y<30).Select(c=>$"{c.Text}/{c.X},{c.Y}")));
            if (view.Image!=null) File.WriteAllBytes($"observation-{turns}.jpg",Convert.FromBase64String(view.Image));
            var plan=await model.Next(goal,target,view,history,ct);
            log("proposal="+string.Join(",",plan.Actions.Select(a=>$"{a.Op}/{a.Key}/{a.Text}/{a.Label}/{a.Id}/{a.X},{a.Y}"))+
                $" detail={plan.Evidence} done={plan.Finish} vision={plan.NeedVision} issue={plan.Problem}");
            foreach(var a in plan.Actions)
            {
                if (view.InMenu && (a.Op=="dismissMenu" || a.Op=="key" && a.Key is "escape" or "esc")) continue;
                if (a.Op=="wait" || a.Op=="key" && a.Key is "ctrl+j" or "ctrl+0" or "ctrl+z" or "ctrl+d" or "enter") continue;
                var label = a.Id>0 ? view.Items.FirstOrDefault(i=>i.Id==a.Id)?.Name ?? "" : a.Text;
                if (a.Op=="point" && Agent.DescribesToggle(a,null) &&
                    System.Text.RegularExpressions.Regex.IsMatch(label,@"(?i)(图层|背景|layer).*(可见性|visibility)|visibility.*layer")) continue;
                if (a.Op is "hover" or "click" or "point" &&
                    !System.Text.RegularExpressions.Regex.IsMatch(label, @"(?i)文件|保存|删除|生成|关闭(?!背景|底[层图]|图层)|退出|上传|共享|导出|登录|扩展|帮助|save|close|delete|export|send|share|publish|cloud|generat")) continue;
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
                bool recent=mode is "--recent-live" or "--recent-saved-live" or "--recent-route";
                bool edit=recent || mode=="--portrait-live";
                bool find=mode=="--find-open-live";
                var seed=Environment.GetEnvironmentVariable("SKYDIVE_TEST_IMAGE");
                if(string.IsNullOrWhiteSpace(seed) || !Path.IsPathFullyQualified(seed) ||
                    Path.GetExtension(seed).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg"))
                    throw new Exception("Set SKYDIVE_TEST_IMAGE to a disposable JPEG or PNG.");
                var scratch=(edit ? "SkySubject-" : "Test image (copy) ")+Guid.NewGuid().ToString("N")[..6]+Path.GetExtension(seed);
                var source=Path.GetFullPath(scratch);
                if (find) { source=seed; scratch=Path.GetFileName(seed); }
                else if (!recent) File.Copy(seed, source);
                string goal=edit ? $"将\"{source}\"移动到ps，然后把人物抠图出来" : $"用画图打开\"{source}\"，仅打开";
                if (recent) goal="把我最后一张截图里的人物抠图出来";
                if (find)
                {
                    if (Path.GetDirectoryName(seed)!=FileFinder.DirectoryFor("screenshots") || Native.Windows().Any(w=>w.Process=="mspaint"))
                        throw new Exception("Test requires a screenshot file and no existing Paint window.");
                    goal=$"用画图打开系统截图文件夹里文件名带 {Path.GetFileNameWithoutExtension(seed).Split(' ')[^1]} 的那张截图，仅打开";
                }
                var model=Live();
                var apps=AppCatalog.Discover(goal,ct);
                var decision=await model.Decide(goal,ct,apps);
                Log($"route={decision.Mode}/{decision.App} openLocal={decision.OpenLocal} visual={decision.Visual} only={decision.OpenOnly} candidate={decision.Candidate}");
                using var copy=recent ? ScreenshotFixture(seed,goal,decision,ct,mode=="--recent-saved-live") : null;
                if (copy!=null) { source=copy.File.FilePath; scratch=copy.File.Name; }
                LocalDocument? file;
                if (find)
                {
                    if (decision.FindFile==null || !decision.OpenOnly || decision.LocateOnly) throw new Exception("Not routed to the file finder");
                    var hit=await model.LocateFile(goal,decision.FindFile,DateTime.UtcNow,ct);
                    file=new LocalDocument(hit.FilePath,true){BoundFile=hit};
                    file.Check();
                }
                else file=copy?.File ?? LocalDocument.From(goal, decision);
                if (file?.FilePath!=source || file.Only==edit) throw new Exception("File not bound");
                if (recent)
                {
                    Log("Windows image tool registered="+(WorkspaceApps.Registered("Photoshop")!=null));
                    foreach (var w in Native.Windows().Where(w=>w.Process=="Photoshop"))
                        Log($"window={w.Handle} enabled={IsWindowEnabled(w.Handle)} modal={PopupTracker.FindModal(w)?.Handle} owner={GetWindow(w.Handle,4)} style={GetWindowLongW(w.Handle,-16):X} ex={GetWindowLongW(w.Handle,-20):X} newcanvas={LocalDocument.IsNewCanvas(w.Title)}");
                }
                var selected=recent || find ? await AppCatalog.FileEditor(goal,apps,decision,null,file.FilePath,ct) :
                    await AppCatalog.ResolveOption(goal,apps,decision,ct);
                if (recent)
                {
                    Log($"editImage={decision.EditImage} tool={selected?.Name} source={copy!.Origin} file={scratch}");
                    if (selected?.Name!="Photoshop") throw new Exception("Test requires the installed editor");
                    if (mode=="--recent-route") { code=0; return; }
                }
                string process=edit?"Photoshop":"mspaint";
                if (!recent && !(edit?decision.App.Contains("Photoshop",StringComparison.OrdinalIgnoreCase):
                    decision.App.Contains("画图") || decision.App.Contains("paint",StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("Could not identify editor");
                var t=selected!=null ? await selected.Open(ct) : await new MainWindow().Resolve(decision.App,goal,ct,decision,resolver:model);
                if(!t.Process.Equals(process,StringComparison.OrdinalIgnoreCase))throw new Exception("Wrong app");
                await t.Activate(ct);
                var agent=new Agent(new CanvasProbe(model,scratch,Log),Log,true)
                    {Document=file,VisualFirst=decision.Visual};
                await agent.Run(t,goal,ct,opened:selected);
                Log($"steps={agent.Count} vision={agent.VisualRounds} outcome={agent.Outcome}");
                t=agent.ActiveTarget??t;
                if (!file.InTitle(Title(t.Handle))) throw new Exception("No longer on test canvas");
                if (!edit)
                {
                    if(agent.Count!=1 || agent.VisualRounds!=0) throw new Exception("Unexpected action after open.");
                    code=0;
                    return;
                }
                if(agent.Count<2 || agent.VisualRounds<2) throw new Exception("No edit and review");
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
