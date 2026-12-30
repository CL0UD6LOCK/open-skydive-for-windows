using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Test only. Launch a locally installed editor on a newly generated
    // calibration chart. No scripting API, file save or export is allowed.
    const string Chart = "SkyCalibration-";
    static string NewChart()
    {
        var path = Path.GetFullPath(Chart + Guid.NewGuid().ToString("N") + ".bmp");
        const int width = 720, height = 480;
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 3;
                var v = y < 120 ? 32 : y < 360 ? 140 : 224;
                pixels[i] = (byte)(x < 240 ? 208 : v);
                pixels[i + 1] = (byte)(x is >= 240 and < 480 ? 230 : v / 2);
                pixels[i + 2] = (byte)(x >= 480 ? 240 : v / 4);
            }
        var bitmap = BitmapSource.Create(width,height,96,96,PixelFormats.Bgr24,null,pixels,width*3);
        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Open(path,FileMode.CreateNew);
        encoder.Save(file);
        return path;
    }

    sealed class EditingProbe(IPlanner model, Action<string> log) : IPlanner
    {
        public readonly HashSet<string> Used = new(StringComparer.OrdinalIgnoreCase);
        int rounds;
        public async Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (++rounds > 9) throw new Exception("Test round limit");
            target.Guard(ct);
            var plan = await model.Next(goal,target,view,history,ct);
            log($"round={rounds} image={view.Image!=null} elements={view.Items.Count} plan=" +
                string.Join(",",plan.Actions.Select(a=>a.Op+"/"+a.Key))+" finish="+plan.Finish+" problem="+plan.Problem);
            if (plan.Actions is [] or [{Op:"wait"}]) return plan;
            if (plan.Actions is not [{Op:"key"} key] ||
                key.Key.ToLowerInvariant() is not ("ctrl+j" or "ctrl+i" or "ctrl+shift+u" or "ctrl+0" or "ctrl+1") ||
                !Used.Add(key.Key)) throw new Exception("Outside the test's editing boundary");
            target.Guard(ct);
            return plan;
        }
    }

    sealed class DialogProbe(IPlanner model, Target root, Action<string> log) : IPlanner
    {
        public bool Entered, Auto, Confirmed;
        int rounds;
        public async Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (++rounds > 9 || !Title(root.Handle).StartsWith(Chart) || target.Pid != root.Pid) throw new Exception("Fixture changed");
            target.Guard(ct);
            var plan = await model.Next(goal,target,view,history,ct);
            log($"round={rounds} popup={view.InPopup} image={view.Image!=null} elements={view.Items.Count} plan=" +
                string.Join(",",plan.Actions.Select(a=>a.Op+"/"+a.Key+"/"+a.Text+"/"+a.Id))+" finish="+plan.Finish+" problem="+plan.Problem);
            if (plan.Actions is [] or [{Op:"wait"}]) return plan;
            if (plan.Actions is not [var a]) throw new Exception("One action per round");
            if (target.Handle == root.Handle && a.Op=="key" && a.Key=="ctrl+l" && !Entered) { Entered=true; return plan; }
            if (!view.InPopup || !PopupTracker.OwnedBy(target.Handle,root) ||
                !(Title(target.Handle).Contains("色阶") || Title(target.Handle).Contains("Levels"))) throw new Exception("Unexpected window");
            var name = a.Op=="click" ? view.Get(a.Id).Name : a.Op=="point" ? a.Text : "";
            log("option="+name);
            if (!Auto && (name.Contains("自动") || name.Contains("Auto"))) { Auto=true; return plan; }
            if (Auto && !Confirmed && (name.Contains("确定") || name.Contains("OK") || a is { Op:"key", Key:"enter" }))
            { Confirmed=true; return plan; }
            throw new Exception("Outside dialog test");
        }
    }

    const string Photo = "SkyStudy-";
    sealed class PhotoProbe(IPlanner model, Target root, Action<string> log) : IPlanner
    {
        int calls;
        readonly HashSet<string> used = new();
        public bool Applied;
        public async Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (++calls > 14 || !Title(root.Handle).StartsWith(Photo) || root.Pid != t.Pid)
                throw new Exception("Photo fixture changed");
            t.Guard(ct);
            if (view.Image != null && t == root)
                File.WriteAllBytes("photo-view-" + calls + ".jpg",Convert.FromBase64String(view.Image));
            if (view.InPopup)
                log("controls=" + string.Join(" ", view.Items.Select(i=>$"{i.Id}.{i.Role}.{i.Name}.{i.Editable}")));
            var plan = await model.Next(goal,t,view,history,ct);
            log($"model={calls} image={view.Image!=null} popup={view.InPopup} plan=" +
                string.Join(",",plan.Actions.Select(a=>$"{a.Op}/{a.Key}/{a.Id}/{a.Text}"))+" done="+plan.Finish+" issue="+plan.Problem);
            if (plan.Actions is [] or [{Op:"wait"}]) return plan;
            if (plan.Actions is not [var a]) throw new Exception("One action per round");
            if (t.Handle == root.Handle && a.Op=="key" && a.Key is "ctrl+u" or "ctrl+j" or "ctrl+0"
                && (a.Key!="ctrl+u" || used.Contains("ctrl+j")) && used.Add(a.Key)) return plan;
            if (!view.InPopup || !PopupTracker.OwnedBy(t.Handle,root) ||
                !(Title(t.Handle).Contains("饱和度") || Title(t.Handle).Contains("Saturation"))) throw new Exception("Outside working dialog");
            if (a.Op == "type" && int.TryParse(a.Text,out var number) && Math.Abs(number)<=50) return plan;
            if (a.Op == "click" && view.Get(a.Id).Editable) return plan;
            if (a.Op is "point" or "drag" && a.X is > 60 and < 740 && a.Y is > 100 and < 760) return plan;
            if (a is {Op:"key",Key:"enter"} || a.Op=="click" && (view.Get(a.Id).Name.Contains("确定") || view.Get(a.Id).Name.Contains("OK")))
            { Applied=true;return plan; }
            throw new Exception("Outside photo test");
        }
    }

    internal static int Creative(Application app, string mode)
    {
        var output = mode[2..] + ".txt";
        void Log(string s) => File.AppendAllText(output, s + "\n");
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_,_) =>
        {
            int exit = 1;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(110));
                var ct = timeout.Token;
                if (mode is "--creative-fixture" or "--photo-fixture")
                {
                    if (mode=="--creative-fixture" && Process.GetProcessesByName("Photoshop").Length > 0) throw new Exception("Editor already open");
                    var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Adobe");
                    var exe = Directory.GetDirectories(installed,"Adobe Photoshop *").Select(d=>Path.Combine(d,"Photoshop.exe"))
                        .Where(File.Exists).OrderDescending().First();
                    var info = new ProcessStartInfo(exe) { UseShellExecute=false };
                    var chart = mode == "--photo-fixture" ? Path.GetFullPath(Photo + Guid.NewGuid().ToString("N") + ".jpg") : NewChart();
                    if (mode=="--photo-fixture")
                        File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Web","Screen","img102.jpg"),chart);
                    info.ArgumentList.Add(chart);
                    ApiSettings.StripKeys(info);
                    using var launched = Process.Start(info);
                    Log("Opened test chart " + Path.GetFileName(chart));
                }
                else
                {
                    var t = Native.Windows().Single(w => w.Process.Equals("Photoshop",StringComparison.OrdinalIgnoreCase) && w.Active);
                    if (mode=="--photo-live")
                    {
                        var photo = new PhotoProbe(Live(), t, Log);
                        var editor = new Agent(photo,Log,true){VisualFirst=true};
                        await editor.Run(t,"在当前照片上复制背景图层，保留原图。对副本打开色相/饱和度对话框，将饱和度提高到 +25，确定应用，回到画布。优先用快捷键和数值框，每轮做一个动作，先观察再操作。不保存，不关闭。",ct);
                        if (!photo.Applied || !t.Active || editor.Count < 4) throw new Exception("Edit unconfirmed");
                        Log("applied=True steps="+editor.Count);
                        exit=0;
                        return;
                    }
                    if (!Title(t.Handle).Contains(Chart)) throw new Exception("No active test chart in title");
                    if (mode=="--dialog-live")
                    {
                        var checks = new DialogProbe(Live(), t, Log);
                        var editor = new Agent(checks,Log,true) { VisualFirst=true };
                        await editor.Run(t,"在当前测试图层打开色阶对话框（用快捷键），点击自动调整，然后点确定应用，回到画布后结束。不保存，不关闭文档。每轮只操作一步。",ct);
                        if (!checks.Entered || !checks.Auto || !checks.Confirmed || !t.Active || editor.Count != 3)
                            throw new Exception("未完成临时图层调整");
                        Log("ok=True returnedToCanvas=True");
                        exit=0;
                        return;
                    }
                    var model = new EditingProbe(Live(), Log);
                    var agent = new Agent(model, Log, true) { VisualFirst = true };
                    var goal = "在当前临时测试图中保留原背景，复制当前图层，对副本去色并反相，最后让画布适合屏幕显示。只用软件的常用键盘快捷键，一步一轮，观察结果。不要保存、导出或关闭文件。";
                    await agent.Run(t, goal, ct);
                    if (agent.Count != 4 || !model.Used.SetEquals(["ctrl+j","ctrl+i","ctrl+shift+u","ctrl+0"]) ||
                        !model.Used.First().Equals("ctrl+j",StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Not all editing operations completed");
                    Log("allChordsSent=True visualRounds="+agent.VisualRounds);
                }
                exit=0;
            }
            catch(Exception e) { Log(e.ToString()); }
            finally { app.Shutdown(exit); }
        };
        return app.Run();
    }
}
