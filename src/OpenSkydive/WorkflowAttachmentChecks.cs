using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Live model and actual desktop input. Both ends are in this process.
    // Clip the top of the image as a scrolled rich editor would.
    static async Task ClippedDelivery(string log,CancellationToken ct,bool stall=false)
    {
        const string to="Studio";
        const string goal="打开采样台开始采样，在当前窗口画圆，打开消息台把这幅画发给Studio，最后停止采样";
        var phases=WorkPhase.Bind(goal,[
            new("start",App:"采样台",Through:1),new("operate",App:"current",Drawing:true,Through:2),
            new("deliver",App:"消息台",From:2,Recipient:to,Kind:"image",Through:3),new("stop",Reuse:1,Through:4)]);
        int starts=0,stops=0;
        var toggle=new Button {Content="Start sampling",Margin=new Thickness(12)};
        var sampler=new Window {Title="Local sampler",Width=320,Height=160,Content=toggle};
        toggle.Click+=(_,_)=>{
            if(toggle.Content.Equals("Start sampling")) {starts++;toggle.Content="Stop sampling";}
            else {stops++;toggle.Content="Start sampling";}
        };
        var input=new TextBox {Height=86,Background=Brushes.WhiteSmoke,FontSize=18};
        System.Windows.Automation.AutomationProperties.SetName(input,"Message input");
        var title=new TextBlock {Text=to,FontSize=25,Margin=new Thickness(12)};
        var preview=new Image {Width=132,Height=125,HorizontalAlignment=HorizontalAlignment.Left,
            VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(6,-54,0,5),IsHitTestVisible=false};
        var sent=new Image {Width=132,Height=125,HorizontalAlignment=HorizontalAlignment.Right};
        var status=new TextBlock {Height=32,HorizontalAlignment=HorizontalAlignment.Right};
        var button=new Button {Content="Send",Height=40,Width=130,HorizontalAlignment=HorizontalAlignment.Right};
        var list=new ListBox {Width=130,Items={to,"Others"},SelectedIndex=0};
        var editor=new Grid {Height=86,ClipToBounds=true,Children={input,preview}};
        var chat=new StackPanel {Margin=new Thickness(8),Children={title,sent,status,editor,button}};
        var window=new Window {Title="Local test",Width=820,Height=412,FontSize=17,
            Content=new DockPanel {Children={list,chat}}};
        var art=ThinOutline();
        var pointer=new PointerWindow();
        int pastes=0,sends=0;
        using var copy=ImageCopy.Write(art,ImageOrigin.Drawing,false,ct,null);
        input.PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.V || Keyboard.Modifiers!=ModifierKeys.Control) return;
            e.Handled=true;
            var paths=Clipboard.GetFileDropList();
            if(paths.Count!=1 || !File.ReadAllBytes(paths[0]!).AsSpan().SequenceEqual(File.ReadAllBytes(copy.Attachment!.Path))) return;
            pastes++;
            preview.Source=art;
        };
        button.Click+=(_,_)=>{
            sends++;
            if(list.SelectedIndex!=0 || preview.Source==null || input.Text!="") return;
            sent.Source=preview.Source;
            preview.Source=null;
            status.Text="You sent an image";
        };
        try
        {
            var api=File.Exists(ApiSettings.FilePath)?ApiSettings.Load(ApiSettings.FilePath):ApiSettings.Detect();
            var library=new SkillLibrary(Path.GetFullPath($"draft-{Guid.NewGuid():N}.dat"));
            IPlanner model=stall ? new AttachmentFixture(_=>Task.CompletedTask,()=>{},_=>Task.CompletedTask,null,true)
                : new DeepSeek(api.Key){Api=api,Skills=library};
            sampler.Show();
            var source=new Target(new WindowInteropHelper(sampler).Handle,Environment.ProcessId,sampler.Title,sampler.Title);
            await FocusTest(source,ct);
            var start=(await Task.Run(()=>Desktop.Inspect(source,ct),ct)).Items.Single(PairedControl.CanStart);
            var pair=PairedControl.Bind(source,start);
            pointer.Begin(source);
            await pair.Start(pointer,()=>{},ct);
            window.Show();
            window.Activate();
            var target=new Target(new WindowInteropHelper(window).Handle,Environment.ProcessId,window.Title,window.Title);
            await FocusTest(target,ct);
            input.Focus();
            pointer.Begin(target);
            var timer=System.Diagnostics.Stopwatch.StartNew();
            void Log(string s)=>File.AppendAllText(log,$"{timer.ElapsedMilliseconds}ms {s}\n");
            var worker=new Agent(model,Log,true){MotionTrace=Log,SharedPointer=pointer,
                DeliveryBudget=TimeSpan.FromSeconds(stall?4:65)};
            var state=new WorkflowState();
            art.Freeze();
            state.Images.Add(2,art);
            var resume=new WorkflowPause(goal,phases,target,[source,target],["sampling","drawing"],
                new(){{1,pair}},new CloseBudget(),false,true,state);
            try {await worker.RunWorkflow(target,goal,phases,(_,_)=>throw new Exception("Unexpected lookup"),ct,resume);}
            catch(InvalidOperationException e) when(stall && e.InnerException is DeliveryException {Reason:DeliveryObstacle.Preview})
            {
                if (pastes!=1 || sends!=0 || stops!=1 || starts!=1 || ct.IsCancellationRequested || pair.Running) throw;
                Log("delivery timeout isolated, paired operation stopped once");
                return;
            }
            if(stall || !worker.DeliveryVerified || sent.Source==null || pastes!=1 || sends!=1 || starts!=1 || stops!=1 || pair.Running)
                throw new Exception("Missing or repeated dispatch");
            var previews=library.Current.Entries.Where(e=>e.Code.Kind=="preview").ToArray();
            Log($"verified calls={worker.ModelCalls} stops={stops} learned={string.Join(",",previews.Select(e=>e.Code.PreviewContext+"/"+e.Code.Description))}");
        }
        finally
        {
            File.AppendAllText(log,$"pastes={pastes} sends={sends}\n");
            pointer.Close();
            window.Close();
            sampler.Close();
        }
    }
    // Explicit, opt-in check against a visible client. No text entry,
    // clipboard access or submit. Do not log names, chats or screenshots.
    internal static int AttachmentFocusLive(Application app,int pid,string recipient,string sample)
    {
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        app.Startup+=async (_,_)=>{
            const string log="attachment-focus-live.txt";
            using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(80));
            var pointer=new PointerWindow();
            int exit=1;
            try
            {
                var target=Native.Windows().Single(w=>w.Pid==pid);
                await target.Activate(timer.Token);
                pointer.Begin(target);
                var agent=new Agent(Live(),s=>{
                    if (s.Contains("正在重新定位")) File.AppendAllText(log,"refresh\n");
                },true) { AttachmentFocusOnly=true,MotionTrace=s=>File.AppendAllText(log,s+"\n") };
                var result=await agent.SendAttachment(target,WorkflowOutput.TestFile(sample,kind:"image"),recipient,pointer,timer.Token);
                if (result!="focus-only" || agent.DeliveryVerified) throw new Exception("Unexpected result");
                File.AppendAllText(log,$"PASS focus-only actions={agent.Count} calls={agent.ModelCalls} frames={agent.VisualRounds}\n");
                exit=0;
            }
            catch (Exception ex) { File.AppendAllText(log,ex.GetType().Name+" "+ex.Message+"\n"+ex.StackTrace); }
            finally { pointer.Close();app.Shutdown(exit); }
        };
        return app.Run();
    }

    internal static void AttachmentChecks()
    {
        CheckInlineAttachment();
        const string file = @"C:\测试\sample.mp4";
        var data=TemporaryClipboard.FileDrop(file);
        var send=new ControlRef(1,"Button","发送",new(5,5,20,20),null!,false,false);
        var view=new Snapshot(new(0,0,50,50),[send]);
        var draft=new AttachmentView("draft","Studio","sample.mp4",1,Single:true);
        var contact=send with { Id=2, Role="ListItem", Name="Studio", State="Selected" };
        var request=new DirectMessage("Studio","");
        var empty=view with { Items=[contact] };
        var key=draft with {Key="enter"};
        if (key.Shortcut(view,"Studio","sample.mp4",false,"click") is not {Op:"key",Key:"enter"} ||
            key.Shortcut(view with {Items=[send with {Shortcut="Ctrl+Enter"}]},"Studio","sample.mp4",false,null)?.Key!="ctrl+enter" ||
            key.Shortcut(view,"Other","sample.mp4",false,null)!=null ||
            key.Shortcut(view,"Studio","sample.mp4",true,null)!=null ||
            key.Shortcut(view with {InPopup=true},"Studio","sample.mp4",false,null)!=null ||
            (key with {Key="shift+enter"}).Shortcut(view,"Studio","sample.mp4",false,null)!=null ||
            (key with {Single=false}).Shortcut(view,"Studio","sample.mp4",false,null)!=null)
            throw new Exception("Invalid attachment submit shortcut");
        var receipt=view with { Items=[contact,send with { Name="You sent a file: sample.mp4" }] };
        bool Received(Snapshot before,Snapshot after) =>
            MessageEvidence.NewOutgoing(before,after,request,"sample.mp4",attachment:true);
        if (!Received(empty,receipt) || Received(receipt,receipt) || Received(view,receipt) ||
            Received(empty,receipt with { Items=[..receipt.Items, send with { Name="发送失败" }] }) ||
            Received(empty,receipt with { Items=[contact,send with { Name="Me: sample.mp4" }] }) ||
            Received(empty,receipt with { Items=[contact,send with { Name="我已发送文件：old-sample.mp4" }] }))
            throw new Exception("Wrong attachment or stale receipt");
        if (BitConverter.ToInt32(data)!=20 || BitConverter.ToInt32(data,16)!=1 ||
            Encoding.Unicode.GetString(data,20,data.Length-20)!=file+"\0\0" ||
            !WorkflowAttachment.Authorizes("把视频文件发给微信里的文件传输助手","文件传输助手","微信") ||
            !WorkflowAttachment.Authorizes("send the recording to Studio on Messenger","Studio","Messenger") ||
            WorkflowAttachment.Authorizes("不要把视频发给小蓝","小蓝","") ||
            WorkflowAttachment.Authorizes("把视频文件发给小蓝二号","小蓝","") ||
            WorkflowAttachment.Authorizes("把视频文件发给甲和乙","乙","") ||
            WorkflowAttachment.Authorizes("send hello to Studio","Studio","") ||
            draft.Submit(view,"Studio","sample.mp4",false)?.Id!=1 ||
            draft.Submit(view,"Studio","sample.mp4",true)!=null ||
            draft.Submit(view,"Studio X","sample.mp4",false)!=null ||
            draft.Submit(view,"Studio","other.mp4",false)!=null ||
            (draft with {Single=false}).Submit(view,"Studio","sample.mp4",false)!=null ||
            (draft with {State="outgoing"}).Submit(view,"Studio","sample.mp4",false)!=null)
            throw new Exception("Attachment scope or duplicate submit regression");
    }

    static void CheckInlineAttachment()
    {
        // Single thumbnail at half scale. The planner may report its approximate
        // bounds, never its identity. No network, desktop or clipboard involved.
        const string name="art.png", recipient="Studio";
        static FrameWatch.Sample Canvas(int w,int h,int x,int y,int scale,bool different=false)
        {
            var pixels=Enumerable.Repeat((byte)243,w*h*3).ToArray();
            for (int i=0;i<60*scale;i++)
            for (int j=0;j<40*scale;j++)
            {
                int dx=i/scale, dy=j/scale;
                int pos=((j+y)*w+i+x)*3;
                if (different ? dy==36-dx/2 || dy==9 : dy==dx/2+2 || dx==17 && dy>10 || dx==42 && dy>9)
                    pixels.AsSpan(pos,3).Clear();
            }
            return new(w,h,pixels);
        }
        var recovery=new SubmissionRecovery();
        if(recovery.BeforeInputFailure("click",new DraftChangedException())!=null ||
            recovery.BeforeInputFailure("click",new MovedPointException())!=null ||
            recovery.BeforeInputFailure("click",new MovedPointException())!="click" ||
            recovery.BeforeInputFailure("key",new FocusPendingException())!="key")
            throw new Exception("A stale draft must not retire a usable control or cause unbounded retries");
        var source=Canvas(120,80,0,0,2);
        var before=new Snapshot(new(0,0,200,160),[]) { LocalFrame=Canvas(200,160,4,13,1,true) };
        var now=before with { LocalFrame=Canvas(200,160,100,80,1) };
        var other=before with { LocalFrame=Canvas(200,160,100,80,1,true) };
        var draft=new AttachmentView("draft",recipient,Single:true,Preview:[495,495,805,755]);
        bool Verified(AttachmentView v, Snapshot from, Snapshot to,bool popup=false) =>
            v.GroundImage(recipient,name,source,from,to,popup).Matches(recipient,name);
        if (!Verified(draft,before,now) || !Verified(draft with {State="outgoing"},before,now) ||
            !Verified(draft,before with {LocalFrame=null},now,true) || Verified(draft,now,now) ||
            Verified(draft,before,before) || Verified(draft,before,other) || Verified(draft,before with {LocalFrame=null},now) ||
            Verified(draft with {Single=false},before,now) || Verified(draft with {Name="other.png"},before,now) ||
            Verified(draft with {Recipient="Other"},before,now) || Verified(draft with {Preview=null},before,now) ||
            Verified(draft with {Preview=[0,0,1001,995]},before,now) ||
            Verified(draft with {State="outgoing"},before,now,true))
            throw new Exception("Inline image attachment evidence mismatch");

        // Same contact and draft, busy sidebar. Moving the title or replacing
        // the attachment must invalidate the decision even on a quiet screen.
        int[] title=[220,20,500,105];
        var anchored=draft with { TitleBox=title,DraftBox=[470,470,920,830] };
        var composer=new ComposerCheck(recipient,true,true,true,title,anchored.DraftBox);
        var point=new Native.Pt(620,670);
        FrameWatch.Sample WithChange(int x,int y,int width=12,int height=10)
        {
            var changed=now.LocalFrame! with { Pixels=[..now.LocalFrame.Pixels] };
            for (int j=y;j<y+height;j++) changed.Pixels.AsSpan((j*changed.Width+x)*3,width*3).Clear();
            return changed;
        }
        var sidebar=WithChange(10,10);
        var renamed=WithChange(53,6,5,4);
        var replaced=WithChange(118,90);
        var identical=now.LocalFrame! with { Pixels=[..now.LocalFrame.Pixels] };
        var badDraft=anchored with {TitleBox=[],DraftBox=[0,0,0,0]};
        int reads=0;
        var transient=WithChange(118,90,4,4);
        if(!anchored.RecheckControl(now,true,_=>++reads==1?transient:identical) || reads!=2 ||
            anchored.RecheckControl(now,true,_=>transient) ||
            anchored.RecheckControl(now,true,delay=>delay==0?renamed:identical) ||
            draft.RecheckControl(now,false,delay=>delay==0?transient:identical))
            throw new Exception("Transient draft recheck lost its original evidence or ignored a changed recipient");
        var badBody=composer with {BodyBox=[0,0,30,30]};
        // Optional rectangles supplied by a visual planner are sometimes
        // empty or miss the point. Never expand the drift allowance for them.
        if (!badDraft.DraftCurrent(now,identical,false) || !badBody.StillCurrent(now.LocalFrame,identical,point) ||
            badDraft.DraftCurrent(now,sidebar,false) || badBody.StillCurrent(now.LocalFrame,sidebar,point))
            throw new Exception("Optional boxes rejected identical frames or admitted a changed surface");
        if (now.LocalFrame!.Differs(renamed,null,true) || anchored.DraftCurrent(now,renamed,true) ||
            !anchored.DraftCurrent(now,sidebar,false) || anchored.DraftCurrent(now,renamed,false) ||
            anchored.DraftCurrent(now,replaced,true) || draft.DraftCurrent(now,sidebar,false) ||
            !composer.StillCurrent(now.LocalFrame!,sidebar,point) || composer.StillCurrent(now.LocalFrame!,renamed,point) ||
            composer.StillCurrent(now.LocalFrame!,replaced,point) ||
            composer.StillCurrent(now.LocalFrame!,sidebar,new(5,5)))
            throw new Exception("Changed recipient, changed content or peripheral repaint misclassified");
    }

    sealed class AttachmentFixture(Func<Snapshot,Task> onDraft, Action onPending, Func<CancellationToken,Task> onWaiting,
        string? shortcut,bool stall) : IPlanner, IAttachmentReview, IComposerReview
    {
        public Task<ComposerCheck> ReviewComposer(Snapshot view, Native.Pt at, CancellationToken ct) =>
            Task.FromResult(new ComposerCheck("Studio",true,MessageEvidence.Editor(view)?.Focused==true,true));
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct) =>
            throw new Exception("An attachment cannot fall through to a free-form text plan");
        public async Task<AttachmentView> InspectAttachment(string to,string name,Snapshot? before,Snapshot view,bool submitted,CancellationToken ct)
        {
            if (before==null) return new("composer",to,Id:MessageEvidence.Editor(view)?.Id);
            if (stall) await Task.Delay(Timeout.Infinite,ct);
            if (view.Items.SingleOrDefault(i=>i.Name=="Image tile") is {} tile)
            {
                var b=view.Bounds;
                int X(int x)=>(x-b.Left)*1000/b.Width;
                int Y(int y)=>(y-b.Top)*1000/b.Height;
                // Only the draft area is supplied. No filename or thumbnail
                // coordinates. The local program must locate the actual file.
                return new("draft",to,Single:true,Probes:["delta"],Key:shortcut,DraftBox:
                    [X(tile.Rect.Left),Y(tile.Rect.Top),X(tile.Rect.Right),Y(tile.Rect.Bottom)]);
            }
            var row = view.Items.FirstOrDefault(i=>i.Name.EndsWith(name,StringComparison.Ordinal));
            var state = row?.Name=="Draft: "+name ? "draft" : row?.Name=="Sent: "+name ? "outgoing" : "wait";
            if (state=="draft" && !submitted) await onDraft(view);
            if (state=="draft" && submitted) onPending();
            if (state=="wait" && before!=null && !submitted) await onWaiting(ct);
            return new AttachmentView(state,to,name,Single:true,Key:shortcut);
        }
    }

    // A local-only test window consumes a real CF_HDROP with Ctrl+V.
    // No messaging client, network connection or real file is involved.
    internal static async Task AttachmentWindowCheck(CancellationToken ct,bool repaint=false,bool reflow=false,bool delayedDialog=false,bool navigate=false,bool image=false,
        string? shortcut=null,bool stall=false,bool loseFocus=false)
    {
        var name=Guid.NewGuid().ToString("N")+(image?".png":".mp4");
        var path=Path.Combine(Path.GetTempPath(),name);
        var list=new ListBox { Height=54, Items={"Studio"}, SelectedIndex=0 };
        int switches=0;
        if(navigate)
        {
            list.Items.Insert(0,"Other");
            list.SelectedIndex=0;
            list.SelectionChanged+=(_,_)=>switches++;
        }
        var editor=new TextBox { Height=48 };
        System.Windows.Automation.AutomationProperties.SetName(editor,"Message input");
        var submit=new Button { Content="Send", Height=42 };
        if (shortcut!=null) submit.Visibility=Visibility.Hidden;
        var row=new Button { Height=32 };
        var activity=new Border { Height=20,Width=90,HorizontalAlignment=HorizontalAlignment.Left,Background=Brushes.White };
        var window=new Window { Title="Local test",Width=465,Height=300,
            Content=new StackPanel { Children={activity,list,editor,row,submit} } };
        if (image)
        {
            window.Height=390;
            row.Height=112;
            row.Background=Brushes.White;
        }
        int pastes=0, sends=0, moves=0, pending=0, reviews=0;
        Window? confirmation=null;
        long pasted=0;
        CancellationToken staleReview=default;
        async Task ShowAfterReviewStarted(CancellationToken review)
        {
            if (!delayedDialog || confirmation!=null) return;
            await Task.Delay(100,review);
            var send=new Button { Content="Send", Height=40 };
            confirmation=new Window { Owner=window,Title="Confirm",Height=180,Width=490,
                Content=new StackPanel { Children={new Button {Content="Draft: "+name,Height=36},send} } };
            send.Click+=(_,_)=> { sends++; row.Content="Sent: "+name; confirmation.Close(); };
            confirmation.Show();
            confirmation.Activate();
            var h=Native.GetForegroundWindow();
            var owner=new Target(new WindowInteropHelper(window).Handle,Environment.ProcessId,window.Title,window.Title);
            File.AppendAllText("dialog-timing.txt",$"afterPaste={Environment.TickCount64-pasted}ms active={h==new WindowInteropHelper(confirmation).Handle} owned={PopupTracker.OwnedBy(h,owner)} cloaked={Native.IsCloaked(h)}\n");
            // Outlast the handoff deadline if the already stale review
            // isn't cancelled independently of the rest of the task.
            staleReview=review;
            await Task.Delay(3000,review);
        }
        int keys=0;
        window.PreviewKeyDown+=(_,e)=>{
            if (e.Key!=Key.Enter) return;
            keys++;
            e.Handled=true;
            if (!editor.IsKeyboardFocused || pastes!=1 || shortcut==null ||
                Keyboard.Modifiers!=(shortcut=="enter" ? ModifierKeys.None : ModifierKeys.Control)) return;
            sends++;
            row.Content="Sent: "+name;
            if (image) System.Windows.Automation.AutomationProperties.SetName(row,"Sent: "+name);
        };
        editor.PreviewKeyDown+=(_,e)=>
        {
            if (e.Key!=Key.V || Keyboard.Modifiers!=ModifierKeys.Control) return;
            e.Handled=true;
            var drop=Clipboard.GetFileDropList();
            if (list.SelectedItem?.ToString()=="Studio" && drop.Count==1 && drop[0]==path)
            {
                pasted=Environment.TickCount64;
                if (image)
                {
                    using var input=File.OpenRead(path);
                    row.Content=new Image {Source=System.Windows.Media.Imaging.BitmapFrame.Create(input,
                        System.Windows.Media.Imaging.BitmapCreateOptions.None,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad),Width=84};
                    System.Windows.Automation.AutomationProperties.SetName(row,"Image tile");
                }
                else if (!delayedDialog) row.Content="Draft: "+name;
                pastes++;
                if (loseFocus) list.Focus();
            }
        };
        submit.Click+=(_,_)=> {
            sends++;
            if (image) System.Windows.Automation.AutomationProperties.SetName(row,"Sent: "+name);
            if (!reflow) row.Content="Sent: "+name;
        };
        void Pending()
        {
            if (reflow && ++pending==3) row.Content="Sent: "+name;
        }
        var pointer=new PointerWindow();
        if (image)
        {
            using var stream=File.Create(path);
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(ThinOutline()));
            png.Save(stream);
        }
        else File.WriteAllBytes(path,[1,2,3,4]);
        try
        {
            window.Show();
            window.Activate();
            await window.Dispatcher.InvokeAsync(()=>editor.Focus(),System.Windows.Threading.DispatcherPriority.ApplicationIdle,ct);
            var t=new Target(new WindowInteropHelper(window).Handle,Environment.ProcessId,window.Title,window.Title);
            await FocusTest(t,ct);
            pointer.Begin(t);
            // The sidebar changes while the planner is inspecting the draft.
            // Require a real frame change that would trip the whole-window guard.
            bool repainted=false;
            async Task OnDraft(Snapshot view)
            {
                reviews++;
                if (reflow && moves<3)
                {
                    // A reflow in the draft area also moves the send button.
                    // Require three separate preflight misses before stability.
                    row.Height=++moves%2==1 ? 64 : 32;
                    row.Background=moves%2==1 ? Brushes.Pink : Brushes.LightBlue;
                    await Task.Delay(90,ct);
                    return;
                }
                if (!repaint || repainted) return;
                var frame=view.LocalFrame ?? throw new Exception("Missing attachment review frame");
                var center=view.Items.Single(MessageReceipt.SendButton).Rect.Center;
                var point=new Step("point",X:(center.X-view.Bounds.Left)*1000/view.Bounds.Width,
                    Y:(center.Y-view.Bounds.Top)*1000/view.Bounds.Height);
                activity.Background=Brushes.Navy;
                for (int i=0;i<10;i++)
                {
                    await Task.Delay(35,ct);
                    var fresh=await FrameWatch.ReadLocal(t,view.Bounds,ct);
                    if (!frame.Differs(fresh,null,true) || frame.Differs(fresh,point,true)) continue;
                    repainted=true;
                    return;
                }
                throw new Exception("Expected a repaint away from the send button");
            }
            int renewals=0;
            var worker=new Agent(new AttachmentFixture(OnDraft,Pending,ShowAfterReviewStarted,shortcut,stall),_=>{},autoVision:repaint||reflow||image)
                {RenewTimeout=()=>renewals++,DeliveryBudget=TimeSpan.FromSeconds(stall?3:65)};
            try { await worker.SendAttachment(t,WorkflowOutput.TestFile(path,kind:image?"image":"video"),"Studio",pointer,ct); }
            catch(DeliveryException ex) when (stall && ex.Reason==DeliveryObstacle.Preview || loseFocus && ex.Reason==DeliveryObstacle.SubmitButton)
            {
                if(ct.IsCancellationRequested || pastes!=1 || keys!=0 || sends!=0 || worker.DeliveryVerified) throw;
                return;
            }
            if (stall || loseFocus || keys!=(shortcut==null?0:1) || renewals!=4)
                throw new Exception($"Unexpected delivery transitions keys={keys} renewals={renewals}");
            if (switches!=(navigate?1:0) || pastes!=1 || sends!=1 || !worker.DeliveryVerified || repaint!=repainted ||
                reflow && (moves!=3 || reviews<4 || pending!=3) || repaint && reviews!=1 ||
                delayedDialog && (confirmation==null || confirmation.IsVisible || reviews!=1 || !staleReview.IsCancellationRequested))
                throw new Exception($"Unexpected dispatch: pastes={pastes} sends={sends} moved={moves} reviewed={reviews} pending={pending}");
        }
        finally { pointer.Close(); window.Close(); File.Delete(path); }
    }
}
