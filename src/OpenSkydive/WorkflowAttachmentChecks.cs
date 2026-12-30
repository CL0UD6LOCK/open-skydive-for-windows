using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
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
    }

    sealed class AttachmentFixture : IPlanner, IAttachmentReview
    {
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct) =>
            throw new Exception("An attachment cannot fall through to a free-form text plan");
        public Task<AttachmentView> InspectAttachment(string to,string name,Snapshot? before,Snapshot view,bool submitted,CancellationToken ct)
        {
            var row = view.Items.FirstOrDefault(i=>i.Name.EndsWith(name,StringComparison.Ordinal));
            var state = row?.Name=="Draft: "+name ? "draft" : row?.Name=="Sent: "+name ? "outgoing" : "wait";
            return Task.FromResult(new AttachmentView(state,to,name,Single:true));
        }
    }

    // A local-only test window consumes a real CF_HDROP with Ctrl+V.
    // No messaging client, network connection or real file is involved.
    internal static async Task AttachmentWindowCheck(CancellationToken ct)
    {
        var name=Guid.NewGuid().ToString("N")+".mp4";
        var path=Path.Combine(Path.GetTempPath(),name);
        var list=new ListBox { Height=54, Items={"Studio"}, SelectedIndex=0 };
        var editor=new TextBox { Height=48 };
        System.Windows.Automation.AutomationProperties.SetName(editor,"Message input");
        var submit=new Button { Content="Send", Height=42 };
        var row=new Button { Height=32 };
        var window=new Window { Title="Local test",Width=465,Height=300,
            Content=new StackPanel { Children={list,editor,row,submit} } };
        int pastes=0, sends=0;
        editor.PreviewKeyDown+=(_,e)=>
        {
            if (e.Key!=Key.V || Keyboard.Modifiers!=ModifierKeys.Control) return;
            e.Handled=true;
            var drop=Clipboard.GetFileDropList();
            if (drop.Count==1 && drop[0]==path)
            {
                row.Content="Draft: "+name;
                pastes++;
            }
        };
        submit.Click+=(_,_)=> { sends++; row.Content="Sent: "+name; };
        var pointer=new PointerWindow();
        File.WriteAllBytes(path,[1,2,3,4]);
        try
        {
            window.Show();
            var t=new Target(new WindowInteropHelper(window).Handle,Environment.ProcessId,window.Title,window.Title);
            await FocusTest(t,ct);
            pointer.Begin(t);
            var worker=new Agent(new AttachmentFixture(),_=>{});
            await worker.SendAttachment(t,WorkflowOutput.TestFile(path),"Studio",pointer,ct);
            if (pastes!=1 || sends!=1 || !worker.DeliveryVerified) throw new Exception("Unexpected attachment dispatch count");
        }
        finally { pointer.Close(); window.Close(); File.Delete(path); }
    }
}
