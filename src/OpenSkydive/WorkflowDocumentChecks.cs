using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Exercise the real planner and the original-window capture after a focus
    // change. Only local WPF fixtures can receive the toggle and the file drop.
    internal static async Task WorkflowDocumentCheck(string log, CancellationToken ct, bool cold)
    {
        const string goal="打开obs录屏，把当前页面截图然后放到一个新建的word里面，保存后打开微信发给文件传输助手，最后关闭录屏";
        const string recipient="文件传输助手";
        var watch=Stopwatch.StartNew();
        void Log(string status) => File.AppendAllText(log,$"{watch.ElapsedMilliseconds}ms {status}\n");
        var model=Live();
        var options=await Task.Run(()=>AppCatalog.Discover(goal,ct),ct);
        var route=await model.Decide(goal,ct,options);
        var phases=WorkPhase.Bind(goal,route.Workflow);
        Log(string.Join(" / ",phases.Select(p=>$"{p.Op}@{p.App} {p.Text}")));
        if (phases is not [{Op:"start"},{Op:"document"},{Op:"deliver",Kind:"document",From:2,Recipient:recipient},{Op:"stop",Reuse:1}])
            throw new Exception("Unexpected live document plan");

        var main=new MainWindow();
        // Check the installed-app path independently, even when the user
        // already has the editor open. Do not close their documents.
        var step=phases[1];
        var installed=await AppCatalog.ResolveOption(step.Text,[],step.TargetDecision,ct);
        if (installed==null || installed.Source=="运行中")
            throw new Exception("No installed editor was resolved without a running window");
        Log($"Installed editor: {installed.Name} ({installed.Source})");
        var id="SkyTabs-"+Guid.NewGuid().ToString("N");
        var folder=Directory.CreateTempSubdirectory(id).FullName;
        var file=Path.Combine(folder,"source.html");
        var profile=Path.Combine(folder,"profile");
        var state=new WorkflowState { DocumentFolder=folder };
        var events=new List<string>();
        Target? page=null;
        var toggle=new Button { Content="开始录制", Margin=new Thickness(16) };
        var sampler=new Window { Title="录像台", Width=325, Height=170, Content=toggle };
        var contacts=new ListBox { Height=50, Items={recipient}, SelectedIndex=0 };
        var composer=new TextBox { Height=45 };
        System.Windows.Automation.AutomationProperties.SetName(composer,"消息输入框");
        var draft=new Button { Content="无附件", Height=44 };
        var send=new Button { Content="发送", Height=45 };
        var receiver=new Window { Title="消息台", Width=560, Height=320,
            Content=new StackPanel { Children={contacts,composer,draft,send} } };
        Target Fixture(Window window) => new(new WindowInteropHelper(window).Handle,
            Environment.ProcessId,window.Title,window.Title);
        toggle.Click+=(_,_)=>{
            bool start=toggle.Content.Equals("开始录制");
            events.Add(start ? "start" : "stop");
            toggle.Content=start ? "停止录制" : "开始录制";
        };
        string? pasted=null;
        composer.PreviewKeyDown+=(_,e)=>{
            if (e.Key!=System.Windows.Input.Key.V || Keyboard.Modifiers!=ModifierKeys.Control) return;
            e.Handled=true;
            var drop=Clipboard.GetFileDropList();
            if (drop.Count!=1 || !state.Files.TryGetValue(2,out var output) || drop[0]!=output.Path)
            {
                events.Add("wrong file");
                return;
            }
            pasted=output.Path;
            events.Add("paste");
            draft.Content="待发送附件："+Path.GetFileName(pasted);
        };
        send.Click+=(_,_)=>{
            events.Add(pasted!=null && contacts.SelectedItem as string==recipient ? "submit" : "wrong submission");
            draft.Content="我已发送文件："+Path.GetFileName(pasted);
        };
        async Task<Target> Locate(WorkPhase phase,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (phase.Op=="document" && events is ["start"])
            {
                var editor=await main.ResolvePhase(phase,state,options,model,token);
                if (!editor.Process.Equals("WINWORD",StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Wrong editor selected by production resolver");
                Log("Resolved editor: "+editor.Process);
                events.Add("document");
                return editor;
            }
            if (phase.Op=="deliver" && events is ["start","document"])
            {
                var output=state.VerifiedFile(phase);
                Log("document="+output.Path);
                if (Path.GetDirectoryName(output.Path)!=folder || Path.GetExtension(output.Path)!=".docx")
                    throw new Exception("Document was not produced in the isolated folder");
                CheckSourceImage(output.Path);
                events.Add("deliver");
                if (cold) receiver.Show();
                return Fixture(receiver);
            }
            throw new Exception("Unexpected destination or handoff order");
        }
        try
        {
            await File.WriteAllTextAsync(file,$$"""
                <!doctype html><meta charset="utf-8"><title>{{id}} source</title>
                <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
                <style>body { background:linear-gradient(90deg,#1279e0 33%,#25b86d 33% 67%,#ef6042 67%); }</style>
                """,ct);
            if (!cold) receiver.Show();
            sampler.Show();
            var first=Fixture(sampler);
            await FocusTest(first,ct);
            page=await Browser.Launch(new Uri(file),ct,profile,BrowserKind.Edge);
            await FocusTest(page,ct);
            page=Native.Windows().Single(w=>w.Pid==page.Pid && w.Handle==page.Handle && w.Title.StartsWith(id));
            state.Pin(phases,Native.Windows(),ForegroundAnchor.Capture(page.Handle,page.Pid),null);
            if (!state.Origins.TryGetValue(("current",false),out var source) ||
                source.Handle!=page.Handle || source.Pid!=page.Pid)
                throw new Exception("The workflow did not pin the original Edge window");
            sampler.Activate();
            await FocusTest(first,ct);
            var agent=new Agent(model,Log,true) { WorkflowState=state };
            await agent.RunWorkflow(first,goal,phases,Locate,ct);
            Log($"calls={agent.ModelCalls} images={agent.VisualRounds} actions={agent.Count} outcome={agent.Outcome}");
            if (!agent.DeliveryVerified || state.Files.Count!=1 || pasted!=state.VerifiedFile(phases[2]).Path ||
                events is not ["start","document","deliver","paste","submit","stop"])
                throw new Exception("Incomplete workflow or duplicate document delivery");
        }
        finally
        {
            receiver.Close();
            sampler.Close();
            Log(string.Join("/",events)+" folder="+folder);
            // Keep the new document open for inspection. Do not touch any
            // other browser window, Word document, or the user's profile.
            if (page!=null && Pid(page.Handle)==page.Pid && Title(page.Handle).StartsWith(id,StringComparison.Ordinal))
            {
                using var process=Process.GetProcessById(page.Pid);
                if (process.MainWindowHandle==page.Handle && process.CloseMainWindow() &&
                    await Task.Run(()=>process.WaitForExit(2500)))
                {
                    try { Directory.Delete(profile,true); }
                    catch (IOException) { Log("Temporary browser profile still in use"); }
                    catch (UnauthorizedAccessException) { Log("Temporary browser profile still in use"); }
                }
            }
            File.Delete(file);
        }
    }

    static void CheckSourceImage(string path)
    {
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        using var image=zip.Entries.Single(e=>e.FullName=="word/media/capture.png").Open();
        using var png=new MemoryStream();
        image.CopyTo(png);
        png.Position=0;
        var frame=new PngBitmapDecoder(png,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
        var rgb=new FormatConvertedBitmap(frame,PixelFormats.Rgb24,null,0);
        bool Band(int sixth,int r,int g,int b)
        {
            var sample=new byte[3];
            rgb.CopyPixels(new Int32Rect(rgb.PixelWidth*sixth/6,rgb.PixelHeight*2/3,1,1),sample,3,0);
            return Math.Abs(sample[0]-r)<16 && Math.Abs(sample[1]-g)<16 && Math.Abs(sample[2]-b)<16;
        }
        if (!Band(1,18,121,224) || !Band(3,37,184,109) || !Band(5,239,96,66))
            throw new Exception("The embedded image does not show the original Edge fixture");
    }
}
