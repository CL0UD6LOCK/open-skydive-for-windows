using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Manual opt-in only. Supply the exact disposable window and its title.
    internal static int InteractiveWindowCheck(Application app,string mode)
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
                bool play=mode=="--play-window-live";
                var title=Environment.GetEnvironmentVariable("SKYDIVE_GAME_TITLE");
                var t=Native.Windows().Single(w=>w.Handle.ToString()==Environment.GetEnvironmentVariable("OPENSKYDIVE_TEST_HWND") &&
                    w.Title==title && (play ? w.Process is "chrome" or "msedge" : w.Process=="mspaint" && w.Title is "Untitled - Paint" or "无标题 - 画图"));
                string goal=play ? "在当前网页中手动低速玩这款3D驾驶游戏约20秒，尽量保持在每小时15公里左右，根据画面实时控制车辆尽量沿路行驶，不使用自动驾驶，不切换页面。"
                    : "在当前空白画布中间画一座简单的简笔画小房子，有方形墙体、三角屋顶和一扇门，使用画图工具绘制，不要输入文字、保存或关闭。";
                if (!play && Environment.GetEnvironmentVariable("SKYDIVE_TEST_VARIANT")=="1")
                    goal="在当前空白画布中央画一个简单雪人，用大小两个圆圈上下相接，头上画两个眼睛，不写字、不保存。";
                bool brush=!play && Environment.GetEnvironmentVariable("SKYDIVE_TEST_VARIANT")=="brush";
                if (brush) goal="用画笔在当前画布上手绘一幅简单风景，一笔连绵的山峰，天空中一个太阳，山下三条水波。只用画笔，不能用几何形状或直线工具，不写字、不保存。";
                if(!play && Environment.GetEnvironmentVariable("SKYDIVE_TEST_VARIANT")=="color")
                    goal=Environment.GetEnvironmentVariable("SKYDIVE_DRAW_TASK") ?? "打开画图，画一个黄色的笑脸";
                void Save(string name)
                {
                    t.Guard(ct);
                    if (Title(t.Handle).TrimStart('*')!=title) throw new Exception("Window changed");
                    var snap=WindowImage.Capture(t,new Snapshot(Bounds(t.Handle),[]),ct,true);
                    File.WriteAllBytes(name+".jpg",Convert.FromBase64String(snap.Image!));
                }
                var model=Live();
                if(!play) model.TraceCanvas=Log;
                var route=await model.Decide(goal,ct);
                Log($"mode={route.Mode} app={route.App} track={route.TrackMotion} visual={route.Visual} drawing={route.Drawing}");
                if (route.Mode!="operate" || play!=route.TrackMotion) throw new Exception("Unexpected route");
                await FocusTest(t,ct);
                Save("start");
                using var panel = !play && Environment.GetEnvironmentVariable("SKYDIVE_TEST_OVERLAY")=="1"
                    ? await OverlayCheck.Open(t,goal,ct) : null;
                int frames=0;
                var agent=new Agent(model,Log,true){
                    Avoid=panel==null ? null : panel.Avoid, Reveal=panel==null ? null : panel.Reveal,
                    SystemDragOnly=!play && Environment.GetEnvironmentVariable("SKYDIVE_TEST_MOUSE")=="drag",
                    SystemMouse=!play && Environment.GetEnvironmentVariable("SKYDIVE_TEST_MOUSE")=="1",TrackMotion=route.TrackMotion,VisualFirst=route.Visual,Drawing=route.Drawing,MotionTrace=s=>Log(s.Split(" marks=")[0]),
                    SteeringFrame=s=>File.WriteAllBytes($"scene-{++frames:00}.jpg",Convert.FromBase64String(s.Image!))};
                try {await agent.Run(t,goal,ct);}
                finally
                {
                    Log($"count={agent.Count} visual={agent.VisualRounds} outcome={agent.Outcome} actions={string.Join(" | ",agent.Dispatched)}");
                    if(panel!=null) { Log(panel.Report); panel.End(); }
                    if(t.Active) Save("result");
                }
                if (agent.Count<2) throw new Exception("No sustained interaction");
                Log("Inspect start and result images before reporting success.");
                code=0;
            }
            catch(Exception ex){Log(ex.ToString());}
            finally{app.Shutdown(code);}
        };
        return app.Run();
    }
}
