using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Real model, isolated Paint, actual foreground input and clipboard.
    // Both endpoints are local fixtures. Never touch a recorder or chat client.
    static async Task WorkflowDrawingCheck(string log,CancellationToken ct,bool implicitTools=false)
    {
        string goal=implicitTools?ImplicitFlow:"打开OBS录屏，在画图里面画一只粉色的肥猪，然后把画好的图片发给微信里的文件传输助手，最后关闭录屏";
        const string recipient="文件传输助手";
        var watch=Stopwatch.StartNew();
        void Log(string s)=>File.AppendAllText(log,$"{watch.ElapsedMilliseconds}ms {s}\n");
        var api=File.Exists(ApiSettings.FilePath)?ApiSettings.Load(ApiSettings.FilePath):ApiSettings.Detect();
        string libraryPath=Path.GetFullPath("skills-"+Guid.NewGuid()+".dat");
        var model=implicitTools?new DeepSeek(api.Key){Api=api,Skills=new(libraryPath)}:Live();
        var options=await Task.Run(()=>AppCatalog.Discover(goal,ct),ct);
        var route=await model.Decide(goal,ct,options);
        var plan=WorkPhase.Bind(goal,route.Workflow);
        var main=new MainWindow();
        Log(string.Join(" / ",plan.Select(p=>$"{p.Op}@{p.App} {p.Kind} from={p.From} {p.Text}")));
        if (plan is not [{Op:"start"},{ProducesDrawing:true},..,{Op:"deliver",From:2,Kind:"image",
            Recipient:recipient},{Op:"stop",Reuse:1}] || plan.Skip(2).SkipLast(2).Any(p=>p.Op!="open") ||
            !plan[^2].App.Equals("WeChat",StringComparison.OrdinalIgnoreCase) && plan[^2].App!="微信")
            throw new Exception("Unexpected dependencies");
        var events=new List<string>();
        var toggle=new Button {Content="开始录制",Margin=new Thickness(14)};
        var sampler=new Window {Title="录像台",Height=154,Width=320,Content=toggle};
        toggle.Click+=(_,_)=>{
            bool start=toggle.Content.Equals("开始录制");
            toggle.Content=start?"停止录制":"开始录制";
            events.Add(start?"start":"stop");
        };
        var contact=new ListBox {Height=40,Items={recipient},SelectedIndex=0};
        var input=new TextBox {Height=70,FontSize=17};
        System.Windows.Automation.AutomationProperties.SetName(input,"消息输入框");
        var sent=new Image {Height=158,HorizontalAlignment=HorizontalAlignment.Right};
        var preview=new Image {Height=145,HorizontalAlignment=HorizontalAlignment.Left};
        var status=new TextBlock {Height=32,HorizontalAlignment=HorizontalAlignment.Right};
        var button=new Button {Content="发送",Height=44,Width=120,HorizontalAlignment=HorizontalAlignment.Right};
        var busy=new Border {Width=26,Background=Brushes.LightSteelBlue};
        var panel=new DockPanel { Children={busy,new StackPanel {Margin=new Thickness(12),Children={contact,sent,status,preview,input,button}}}};
        var receiver=new Window {Title="本机附件测试",Width=600,Height=576,Background=Brushes.LightGray,FontSize=17,Content=panel};
        var animation=new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(290) };
        animation.Tick+=(_,_)=> busy.Background=busy.Background==Brushes.LightSteelBlue ? Brushes.SlateGray : Brushes.LightSteelBlue;
        Target Test(Window w)=>new(new WindowInteropHelper(w).Handle,Environment.ProcessId,w.Title,w.Title);
        BitmapSource? expected=null;
        string? path=null;
        input.PreviewKeyDown+=(_,e)=>{
            if (e.Key!=Key.V || Keyboard.Modifiers!=ModifierKeys.Control) return;
            e.Handled=true;
            var drop=Clipboard.GetFileDropList();
            if (drop.Count!=1 || drop[0]==null || expected==null || !File.Exists(drop[0]) ||
                Path.GetExtension(drop[0])!=".png") { events.Add("invalid");return; }
            path=drop[0]!;
            using var stream=File.OpenRead(path);
            var image=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            static byte[] Pixels(BitmapSource s)
            {
                var bytes=new byte[s.PixelWidth*s.PixelHeight*3];
                new FormatConvertedBitmap(s,PixelFormats.Bgr24,null,0).CopyPixels(bytes,s.PixelWidth*3,0);
                return bytes;
            }
            if (image.PixelWidth!=expected.PixelWidth || image.PixelHeight!=expected.PixelHeight ||
                !Pixels(image).AsSpan().SequenceEqual(Pixels(expected))) { events.Add("wrong pixels");return; }
            File.Copy(path,"received.png");
            events.Add("paste");
            preview.Source=image;
        };
        button.Click+=(_,_)=>{
            events.Add(preview.Source!=null && contact.SelectedItem as string==recipient && input.Text==""?"submit":"wrong");
            sent.Source=preview.Source;
            preview.Source=null;
            status.Text="我已发送图片";
        };
        Target? editor=null;
        async Task<Target> Locate(WorkPhase phase,CancellationToken token)
        {
            if (phase.ProducesDrawing && events is ["start"])
            {
                // Use the production resolver, never the test launcher or
                // an already-open document. Refuse input on redirection.
                var resolved=phase.Inferred ?
                    await AppCatalog.RegisteredOption(InferredTool.Names(phase.TargetDecision,phase.Text),token,desktopOnly:false) :
                    await AppCatalog.ResolveOption(phase.Text,[],phase.TargetDecision,token,includePackages:true);
                if (Process.GetProcessesByName("mspaint").Length!=0 || resolved?.Name is not ("Paint" or "画图"))
                    throw new Exception("Expected a cold start of the installed drawing tool.");
                editor=await main.ResolvePhase(phase,new WorkflowState(),options,model,token);
                if (editor.Process!="mspaint" || editor.Title is not ("Untitled - Paint" or "无标题 - 画图"))
                    throw new Exception("Unexpected editor or existing work. No input sent.");
                Log($"paint pid={editor.Pid} hwnd={editor.Handle}");
                events.Add("edit");
                return editor;
            }
            if (phase.Op is "open" or "deliver" && events is ["start","edit","image"])
            {
                animation.Start();
                return Test(receiver);
            }
            throw new Exception("Unexpected handoff");
        }
        try
        {
            receiver.Show();
            sampler.Show();
            var first=Test(sampler);
            await FocusTest(first,ct);
            var agent=new Agent(model,Log,true) {
                MotionTrace=Log,
                SystemDragOnly=TogglePreference.Drag.Enabled,
                PreviewDrawing=image=>{
                    events.Add("image");
                    expected=image;
                    Log($"image={image.PixelWidth}x{image.PixelHeight}");
                    var png=new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    using var f=File.Create("drawing.png");
                    png.Save(f);
                }
            };
            await agent.RunWorkflow(first,goal,plan,Locate,ct);
            Log($"count={agent.Count} calls={agent.ModelCalls} outcome={agent.Outcome}");
            if (!agent.DeliveryVerified || events is not ["start","edit","image","paste","submit","stop"] ||
                path==null || File.Exists(path)) throw new Exception("Failed handoff or temp file cleanup");
            if(implicitTools && new SkillLibrary(libraryPath).Candidates("workflow").Length!=1)
                throw new Exception("Verified workflow not retained");
        }
        finally
        {
            Log(string.Join("/",events));
            animation.Stop();
            receiver.Close();
            sampler.Close();
        }
    }
}
