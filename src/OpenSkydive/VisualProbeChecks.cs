using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static RenderTargetBitmap ThinOutline()
    {
        var visual=new DrawingVisual();
        using (var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,218,206));
            dc.DrawEllipse(null,new Pen(Brushes.Black,2),new Point(109,103),97,91);
        }
        var art=new RenderTargetBitmap(218,206,96,96,PixelFormats.Pbgra32);
        art.Render(visual);
        return art;
    }

    // Synthetic window pixels and one locally rendered image. No clipboard,
    // SendInput, messaging client or other desktop action in either mode.
    internal static int ProbeTest(string mode)
    {
        var log=mode[2..]+".txt";
        File.WriteAllText(log,"");
        try
        {
            AttachmentChecks();
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct=stop.Token;
            var art=ThinOutline();
            var source=Sample.From(art);
            Snapshot Screen(int size,int hidden=0)
            {
                var image=MockChatImage(toolbar:true,draft:"",thumbnail:size==0?null:art,size:size,hiddenRows:hidden);
                using var stream=new MemoryStream(Convert.FromBase64String(image));
                var bmp=BitmapDecoder.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
                return new Snapshot(new(0,0,800,500),[],image) {LocalFrame=Sample.From(bmp)};
            }
            const string recipient="文件传输助手", name="example.png";
            var before=Screen(0);
            var now=Screen(28);
            var draft=new AttachmentView("draft",recipient,Single:true,Preview:[50,760,85,812],
                DraftBox:[25,742,690,962],Probes:["box","detail"]);
            var program=new VisualProbeProgram();
            using var jpg=new MemoryStream(Convert.FromBase64String(now.Image!));
            var detail=Sample.From(BitmapFrame.Create(jpg),1280);
            AttachmentPreview.Matches(source,detail,draft.Preview,out double best);
            File.AppendAllText(log,$"score={best:F3}\n");
            AttachmentView Match(AttachmentView d,Snapshot from,Snapshot to) =>
                d.GroundImage(recipient,name,source,from,to,false,program,ct);
            Step? Proposal(AttachmentView d,Snapshot v,bool attempted=false) =>
                d.ResolveSubmit(v,recipient,name,attempted,null,ct).GetAwaiter().GetResult();
            var tiny=Match(draft,before,now);
            if (!tiny.Matches(recipient,name) || program.LastHit!="detail" || program.Attempts!=2)
                throw new Exception($"Small thumbnail failure hit={program.LastHit} attempts={program.Attempts} identical={before.LocalFrame!.Identical(now.LocalFrame!)}");
            if (!Match(draft,before,now).Matches(recipient,name) || program.Attempts!=1)
                throw new Exception("Failed to prioritize successful method");
            File.AppendAllText(log,"tiny=detail probes=2->1\n");
            var file=Path.GetFullPath($"skills-{Guid.NewGuid():N}.dat");
            var training=new VisualProbeProgram(new SkillLibrary(file));
            if (!draft.GroundImage(recipient,name,source,before,now,false,training,ct).Matches(recipient,name) ||
                training.Attempts!=2) throw new Exception("Missing training example");
            training.Submitted();
            training.BeginObservation(); // A text-only receipt supplies no preview method.
            if (new SkillLibrary(file).Current.Entries.Length!=0) throw new Exception("Unverified dispatch trained the library");
            training.Verified();
            training.Verified();
            var learned=new SkillLibrary(file);
            if (learned.Current.Entries is not [{Passed:1,Code:{PreviewContext:"small draft",Steps:["detail"]}}])
                throw new Exception("Lost draft credit or gave duplicate credit");
            var replay=new VisualProbeProgram(learned);
            if (!draft.GroundImage(recipient,name,source,before,now,false,replay,ct).Matches(recipient,name) ||
                replay.Attempts!=1 || replay.LastHit!="detail" ||
                draft.GroundImage(recipient,name,source,now,now,false,replay,ct).Matches(recipient,name))
                throw new Exception("Cross-task draft lookup lost priority or trusted stale content");
            replay.FindNew(source,before,now,draft.Preview,null,false,draft.Probes,ct,false);
            if (replay.Attempts!=2) throw new Exception("Draft preference leaked into receipt");
            File.AppendAllText(log,"crossTask=2->1 receipt=independent unverified=0\n");
            var hit=Proposal(tiny,now);
            if (hit is not {Op:"point",Chat:"send",X:>=820 and <=990,Y:>=850 and <=980})
                throw new Exception("Failed to locate painted send button");
            if (Proposal(tiny,now,true)!=null || Proposal(tiny with {Single=false},now)!=null ||
                Proposal(tiny with {Recipient="Other"},now)!=null || Proposal(tiny with {Name="other.png"},now)!=null ||
                Match(draft,now,now).Matches(recipient,name))
                throw new Exception("Stale, duplicate or mismatched evidence");
            File.AppendAllText(log,"ocr=True rejected=5 dispatched=0\n");
            now=Screen(84);
            var noBox=draft with {Preview=null, Probes=["delta"]};
            if (!Match(noBox,before,now).Matches(recipient,name) || program.LastHit!="delta")
                throw new Exception("No recovery for missing preview inside a verified draft region");
            if (Match(noBox with {DraftBox=[600,100,800,500]},before,now).Matches(recipient,name))
                throw new Exception("Matched outside draft");
            File.AppendAllText(log,"delta=True confined=True\n");
            var scrolled=Screen(140,55);
            var partial=draft with {Preview=[48,728,224,883],DraftBox=[30,732,675,898]};
            if (!Match(partial,before,scrolled).Matches(recipient,name) ||
                Match(partial,scrolled,scrolled).Matches(recipient,name) ||
                Match(partial with {State="outgoing"},before,scrolled).Matches(recipient,name) ||
                Match(partial with {Single=false},before,scrolled).Matches(recipient,name) ||
                Match(partial,before,Screen(140,99)).Matches(recipient,name))
                throw new Exception("Clipped tile check failed");
            File.AppendAllText(log,"clipped draft recovered, stale/mixed/strip/partial receipt rejected\n");
            var slow=new SkillCode("preview",["box"]){PreviewContext="draft"};
            learned.Result(slow,true);
            var clipped=new VisualProbeProgram(learned);
            if(!partial.GroundImage(recipient,name,source,before,scrolled,false,clipped,ct).Matches(recipient,name) ||
                clipped.LastHit!="tile" || clipped.Attempts<2) throw new Exception("Expected tile recovery");
            int cold=clipped.Attempts;
            clipped.Submitted();
            if(clipped.FindNew(source,before,now,null,noBox.DraftBox,false,["delta"],ct,true)==null)
                throw new Exception("Intermediate observation failed");
            clipped.BeginObservation();
            if(clipped.FindNew(source,before,Screen(28),draft.Preview,null,false,draft.Probes,ct,false)==null)
                throw new Exception("Missing independent receipt");
            clipped.Verified();
            var reload=new SkillLibrary(file);
            if(reload.Current.Entries.Single(e=>e.Code.Id==slow.Id).Missed!=1 ||
                reload.Candidates("preview",c=>c.PreviewContext=="small receipt").Single().Probe!="detail" ||
                reload.Candidates("preview",c=>c.PreviewContext=="draft").First().Probe!="tile")
                throw new Exception("Wrong observation credited");
            var warm=new VisualProbeProgram(reload);
            if(!partial.GroundImage(recipient,name,source,before,scrolled,false,warm,ct).Matches(recipient,name) ||
                warm.Attempts!=1 || warm.LastHit!="tile" ||
                partial.GroundImage(recipient,name,source,scrolled,scrolled,false,warm,ct).Matches(recipient,name) ||
                (partial with { State="outgoing" }).GroundImage(recipient,name,source,before,scrolled,false,warm,ct).Matches(recipient,name))
                throw new Exception("Learned crop was not reusable or accepted an invalid receipt");
            File.AppendAllText(log,$"clipped probes={cold}->1 receipt=independent staleRejected=True\n");
            var broad=Match(draft with {DraftBox=[0,620,1000,1000],Preview=null,
                Label="发送(S)",X=902,Y=825},before,now);
            if (Proposal(broad,now) is not { X:>=820 and <=990,Y:>=850 and <=980 } ||
                Proposal(broad with { X=300 },now)!=null ||
                Proposal(broad with { Preview=[800,800,1000,1000] },now)!=null)
                throw new Exception("Nested submit control was misclassified");
            File.AppendAllText(log,"nestedButton=True conflictBlocked=True thumbnailBlocked=True\n");
            if (mode=="--probe-live")
            {
                program=new VisualProbeProgram();
                var api=File.Exists(ApiSettings.FilePath)?ApiSettings.Load(ApiSettings.FilePath):ApiSettings.Detect();
                var model=new DeepSeek(api.Key){Api=api};
                var d=model.InspectAttachment(recipient,name,before,now,false,ct).GetAwaiter().GetResult();
                var resolved=Match(d,before,now);
                var action=Proposal(resolved,now);
                File.AppendAllText(log,$"draftBox={string.Join(',',d.DraftBox??[])} matchBox={string.Join(',',resolved.Preview??[])} sendXY={d.X},{d.Y} label={DirectMessage.IsSendLabel(d.Label)}\n");
                File.AppendAllText(log,$"recipient={d.To(recipient)} single={d.Single} draft={d.State=="draft"} preview={d.Preview!=null} hit={program.LastHit} proposal={action?.Op} dispatched=0\n");
                if (action is not {Op:"point",X:>=820 and <=990,Y:>=850 and <=980})
                    throw new Exception("Live proposal missing or misplaced");
            }
            return 0;
        }
        catch(Exception e)
        {
            File.AppendAllText(log,mode=="--probe-live"?e.GetType().Name:e.ToString());
            return 1;
        }
    }
}
