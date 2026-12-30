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
