using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static void CheckCaptureDocument()
    {
        const string goal="打开录制台录屏，把当前页面截图然后放到一个新建的文档编辑器文档里面，保存后打开消息台发给测试甲，最后关闭录屏";
        WorkPhase[] plan=[
            new("start",App:"录制台",Through:1),
            new("document",App:"文档编辑器",Through:3),
            new("deliver",App:"消息台",Through:4,From:2,Kind:"document",Recipient:"测试甲"),
            new("stop",Through:5,Reuse:1)];
        var phases=WorkPhase.Bind(goal,plan);
        if (!WorkPhase.MissingPair(goal) || !WorkPhase.Bind(goal,phases).SequenceEqual(phases) ||
            !WorkPhase.SaveRequested(phases[2].Text) || WorkPhase.SaveRequested(phases[1].Text))
            throw new Exception("Lost a capture, save or delivery dependency");
        void Reject(string request,WorkPhase delivery)
        {
            try { WorkPhase.Bind(request,[plan[0],plan[1],delivery,plan[3]]); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Invalid document handoff was accepted");
        }
        Reject(goal,plan[2] with {From=1});
        Reject(goal,plan[2] with {Kind="video"});
        Reject(goal,plan[2] with {Recipient="测试乙"});
        Reject(goal.Replace("保存后","别保存"),plan[2]);
        Reject(goal.Replace("发给","把录像发给"),plan[2]);
        Reject(goal.Replace("发给","把合同发给"),plan[2]);
        Reject(goal.Replace("当前页面截图","之前的截图"),plan[2]);
        if (!WorkflowAttachment.Authorizes("Save and send it to Alex via Messenger","Alex","Messenger",true,true) ||
            WorkflowAttachment.Authorizes("Save and send it to Alex via Messenger","Alex","Messenger",true,false))
            throw new Exception("Ambiguous document reference");
        var root=Directory.CreateTempSubdirectory("SkyDocument-").FullName;
        var outputs=new List<string>();
        try
        {
            foreach (var (width,height) in new[] { (160,90),(90,160) })
            {
                var bytes=new byte[width*height*3];
                for (int i=0;i<bytes.Length;i++) bytes[i]=(byte)(i%251);
                var pixels=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr24,null,bytes,width*3);
                pixels.Freeze();
                var output=CaptureDocument.Save(pixels,CancellationToken.None,root);
                outputs.Add(output.Path);
                if (output.Kind!="document" || !output.ProducerVerified || Path.GetExtension(output.Path)!=".docx" ||
                    Directory.GetFiles(root).Length!=outputs.Count)
                    throw new Exception("Unexpected capture output");
                using (var zip=ZipFile.OpenRead(output.Path))
                {
                    static XDocument Read(ZipArchive archive,string path)
                    {
                        using var stream=archive.GetEntry(path)!.Open();
                        return XDocument.Load(stream);
                    }
                    var xml=Read(zip,"word/document.xml");
                    var link=Read(zip,"word/_rels/document.xml.rels").Root!.Elements().Single(e=>((string?)e.Attribute("Type"))?.EndsWith("/image")==true);
                    var ext=xml.Descendants().Single(e=>e.Name.LocalName=="extent");
                    var page=xml.Descendants().Single(e=>e.Name.LocalName=="pgSz");
                    var blip=xml.Descendants().Single(e=>e.Name.LocalName=="blip");
                    if (zip.Entries.Count!=6 || (string?)link.Attribute("Target")!="media/capture.png" ||
                        blip.Attributes().Single(a=>a.Name.LocalName=="embed").Value!=(string?)link.Attribute("Id") ||
                        page.Attributes().Single(a=>a.Name.LocalName=="orient").Value!=(width>height ? "landscape" : "portrait") ||
                        Math.Abs((long)ext.Attribute("cx")!*height-(long)ext.Attribute("cy")!*width)>width+height)
                        throw new Exception("Invalid image relationship, page orientation or aspect ratio");
                    using var stream=zip.GetEntry("word/media/capture.png")!.Open();
                    using var png=new MemoryStream();
                    stream.CopyTo(png);
                    png.Position=0;
                    var decoded=new PngBitmapDecoder(png,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
                    var actual=new byte[bytes.Length];
                    new FormatConvertedBitmap(decoded,PixelFormats.Bgr24,null,0).CopyPixels(actual,width*3,0);
                    if (!actual.AsSpan().SequenceEqual(bytes)) throw new Exception("Screenshot pixels changed");
                }
                using (var editor=new FileStream(output.Path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
                    output.Verify();
                var timestamp=File.GetLastWriteTimeUtc(output.Path);
                using (var edit=File.OpenWrite(output.Path)) edit.WriteByte(0);
                File.SetLastWriteTimeUtc(output.Path,timestamp);
                try { output.Verify(); throw new Exception("Same-size document replacement accepted"); }
                catch (InvalidOperationException) { }
                try { CaptureDocument.Save(pixels,new CancellationToken(true),root); throw new Exception("Cancellation ignored"); }
                catch (OperationCanceledException) { }
                if (Directory.GetFiles(root).Length!=outputs.Count) throw new Exception("Left a partial document");
            }
        }
        finally
        {
            foreach (var file in outputs) File.Delete(file);
            Directory.Delete(root);
        }
    }
}
