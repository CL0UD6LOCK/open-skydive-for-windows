using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // The browser is the foreground window before the first phase. The only
    // observable result used by the fixture is the title after three trusted
    // hits. Neither target locations nor click counts go to the action loop.
    internal static async Task WorkflowPointerCheck(string log, CancellationToken ct, bool handoff=false)
    {
        var goal = handoff ? "打开录像台，开始录屏然后完成当前浏览器页面的aim trainer，最后结束录屏，把视频文件发给消息台里的小蓝"
            : "打开采样器开始采样，然后完成当前浏览器里依次出现的全部靶点点击训练，最后停止采样";
        var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
        var folder = Directory.CreateTempSubdirectory(id).FullName;
        var file = Path.Combine(folder, "practice.html");
        await File.WriteAllTextAsync(file, $$"""
            <!doctype html><meta charset="utf-8"><title>{{id}} practice</title>
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
            <style>
              body { margin:0; background:#174d84; color:white; font:600 4vmin system-ui; text-align:center; }
              header { padding-top:3vh; }
              #arena { position:relative; margin:4vh auto 0; width:96vw; height:82vh; background:#2464a0; }
              #cue { position:absolute; width:18vmin; height:18vmin; transform:translate(-50%,-50%);
                     border-radius:50%; background:radial-gradient(white 18%,#2464a0 19% 32%,white 33% 48%,#2464a0 49% 57%,white 58%); }
              strong { display:block; padding-top:30vh; font-size:8vmin; }
            </style>
            <header>点击靶心 · 剩余 <span id="count">3</span> 个</header>
            <div id="arena"><div id="cue"></div></div>
            <script>
              const cue=document.querySelector('#cue'), count=document.querySelector('#count');
              let hits=0, x=0, y=0;
              function place(){
                let a,b;
                do { a=16+68*Math.random(); b=19+62*Math.random(); }
                while(Math.hypot(a-x,b-y)<26);
                x=a; y=b; cue.style.left=x+'%'; cue.style.top=y+'%';
              }
              cue.addEventListener('click', e=>{
                if(!e.isTrusted || e.pointerType!=='mouse' || e.button!==0) return;
                count.textContent=3-++hits;
                if(hits<3) return place();
                document.querySelector('#arena').innerHTML='<strong>训练完成 · 3 / 3</strong>';
                document.title='{{id}} finished';
              });
              place();
            </script>
            """, ct);
        Target? page = null;
        var startLabel=handoff ? "开始录制" : "开始采样";
        var toggle = new Button { Content=startLabel, Margin=new Thickness(16) };
        var sampler = new Window { Title=handoff ? "录像台" : "采样器", Content=toggle, Width=325, Height=170 };
        // This window accepts one real file drop locally. Never start a real
        // recording, access contacts, or send anything to a messaging client.
        var destination=new ListBox { Height=50,Items={"小蓝"},SelectedIndex=0 };
        var composer=new TextBox { Height=45 };
        System.Windows.Automation.AutomationProperties.SetName(composer,"消息输入框");
        var draft=new Button { Content="无附件",Height=44 };
        var send=new Button { Content="发送",Height=45 };
        var receiver=new Window { Title="消息台",Width=480,Height=320,
            Content=new StackPanel { Children={destination,composer,draft,send} } };
        string path=Path.Combine(folder,"trial-"+Guid.NewGuid().ToString("N")[..8]+".mp4");
        var events = new List<string>();
        FileStream? writer=null;
        composer.PreviewKeyDown+=(_,e)=>{
            if (e.Key!=System.Windows.Input.Key.V || System.Windows.Input.Keyboard.Modifiers!=System.Windows.Input.ModifierKeys.Control) return;
            e.Handled=true;
            var files=Clipboard.GetFileDropList();
            events.Add(files.Count==1 && files[0]==path ? "paste" : "wrong file");
            draft.Content="待发送附件："+Path.GetFileName(path);
        };
        send.Click+=(_,_)=>{ events.Add("submit"); draft.Content="我已发送文件："+Path.GetFileName(path); };
        if (handoff) Environment.SetEnvironmentVariable("OPENSKYDIVE_OUTPUT_FOLDERS",folder);
        var watch = Stopwatch.StartNew();
        void Log(string status) => File.AppendAllText(log, $"{watch.ElapsedMilliseconds}ms {status}\n");
        try
        {
            // Establish the same foreground ownership as the interactive
            // panel before launching a new browser from a hidden test host.
            sampler.Show();
            var first = new Target(new WindowInteropHelper(sampler).Handle, Environment.ProcessId, sampler.Title, sampler.Title);
            await FocusTest(first,ct);
            page = await Browser.Launch(new Uri(file), ct, Path.Combine(folder, "profile"), Browser.DefaultKind(), id);
            await FocusTest(page, ct);
            var original = page;
            var model = Live();
            var route = await model.Decide(goal, ct);
            var phases = WorkPhase.Bind(goal, route.Workflow);
            Log(string.Join(" / ", phases.Select(p => $"{p.Op}@{p.App} turns={p.TurnBased} {p.Text}")));
            var state = new WorkflowState();
            state.Pin(phases,Native.Windows(),ForegroundAnchor.Capture(original.Handle,original.Pid),null);
            if (phases is not [{ Op:"start" },{ Op:"operate", App:"current", TurnBased:true },{ Op:"stop", Reuse:1 }, ..] ||
                handoff && phases is not [_,_,_,{ Op:"deliver",From:1,Recipient:"小蓝",Kind:"video" }])
                throw new Exception("Missing original-page pointer phase");
            bool Finished() => Pid(original.Handle)==original.Pid && Title(original.Handle).StartsWith(id+" finished");
            toggle.Click += (_,_) =>
            {
                var starting = toggle.Content.Equals(startLabel);
                if (handoff)
                {
                    if (starting)
                    {
                        writer=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                        writer.WriteByte(1);
                        writer.Flush();
                    }
                    else { writer!.WriteByte(2); writer.Dispose(); writer=null; }
                }
                events.Add(starting ? "start" : Finished() ? "stop" : "early-stop");
                toggle.Content = starting ? (handoff ? "停止录制" : "停止采样") : startLabel;
            };
            await FocusTest(first, ct);
            var agent = new Agent(model, Log, true) {WorkflowState=state};
            Task<Target> Locate(WorkPhase phase, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (handoff && phase.Op=="deliver" && events is ["start","original","stop"])
                {
                    if (!receiver.IsVisible) throw new InvalidOperationException("fixture receiver unavailable");
                    return Task.FromResult(new Target(new WindowInteropHelper(receiver).Handle,Environment.ProcessId,receiver.Title,receiver.Title));
                }
                if (phase.App!="current" || events is not ["start"]) throw new Exception("Unexpected handoff");
                events.Add("original");
                return Task.FromResult(state.Origins[(phase.App,phase.Browser)]);
            }
            try { await agent.RunWorkflow(first, goal, phases, Locate, ct); }
            catch (InvalidOperationException e) when (handoff && e.InnerException?.Message == "fixture receiver unavailable")
            {
                if (agent.PausedWorkflow is not { RetryLookup:true, Results.Length:3, Entered:false, Uncertain:false } retry ||
                    retry.State.Files[1].Path != path || events is not ["start","original","stop"])
                    throw new Exception("Lost verified handoff at lookup failure");
                Log($"lookup checkpoint at 3/4 calls={agent.ModelCalls} images={agent.VisualRounds} actions={agent.Count}");
                sampler.Hide();
                receiver.Show();
                var resumed = await retry.ResolveRetry(Locate, ct);
                await FocusTest(resumed.Foreground, ct);
                agent = new Agent(model, Log, true) { Closures = resumed.Closures, WorkflowState = resumed.State };
                await agent.RunWorkflow(resumed.Foreground, resumed.Goal, resumed.Phases, Locate, ct, resumed);
            }
            Log($"calls={agent.ModelCalls} images={agent.VisualRounds} actions={agent.Count} outcome={agent.Outcome}");
            if (handoff)
            {
                if (!Finished() || !agent.DeliveryVerified || events is not ["start","original","stop","paste","submit"])
                    throw new Exception("Incomplete workflow or duplicate file delivery");
            }
            else if (!first.Active || !Finished() || agent.LastWorker is not { Count:>=3, Outcome.Length:>0 } ||
                events is not ["start","original","stop"]) throw new Exception("Incomplete pointer workflow");
        }
        finally
        {
            Log(string.Join("/",events));
            writer?.Dispose();
            receiver.Close();
            sampler.Close();
            if (page!=null && Pid(page.Handle)==page.Pid && Title(page.Handle).StartsWith(id))
            {
                using var process = Process.GetProcessById(page.Pid);
                if (process.MainWindowHandle == page.Handle) process.CloseMainWindow();
            }
        }
    }
}
