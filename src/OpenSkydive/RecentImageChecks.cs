using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenSkydive;
internal static partial class Acceptance
{
    static ImageCopy ScreenshotFixture(string seed,string goal,Decision d,CancellationToken ct,bool saved)
    {
        if(!d.EditImage || d.NewDocument || d.InsertDesktopImage || d.OpenOnly || !d.Visual ||
            d.Mode!="operate" || !RecentImage.CanEdit(goal)) throw new Exception("Expected an existing-image edit");
        if (saved)
        {
            // Replay the original request time. A diagnostic screenshot
            // taken afterwards must not replace its source in this test.
            var original = new FileInfo(seed);
            var pin=RecentImage.Pin(goal,null,default,default)! with {RequestedAt=original.LastWriteTimeUtc};
            var candidate=pin.LatestSaved(original.DirectoryName,ct);
            if (candidate?.FullName!=original.FullName) throw new Exception("Different source. Test stopped.");
            return pin.Materialize(false,null,candidate,ct);
        }
        var input=new BitmapImage(new Uri(seed));
        input.Freeze();
        var pinned=RecentImage.Pin(goal,null,default,DateTime.UtcNow)!;
        return pinned.Materialize(d.OpenOnly,input,null,ct);
    }

    internal static int ImageInputCheck(System.Windows.Application app,string mode)
    {
        app.ShutdownMode=System.Windows.ShutdownMode.OnExplicitShutdown;
        app.Startup+=async (_,_)=>{
            int code=1;
            var trace=mode[2..]+".txt";
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                if(mode=="--modal-test")
                {
                    await CheckModalHandoff(deadline.Token);
                    File.WriteAllText(trace,"modal=true");
                }
                else
                {
                    using var host=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Image fixture")
                        {WindowStyle=0,Width=1,Height=1});
                    var ct=deadline.Token;
                    await using var fixture=mode=="--clipboard-fixture-test" ? await ClipboardFixture(host.Handle,ct) : null;
                    var pin=RecentImage.Pin("打开剪贴板里的图片",null,default,DateTime.UtcNow)!;
                    using var image=await pin.Open(true,deadline.Token);
                    using var stream=File.OpenRead(image.File.FilePath);
                    var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
                    if (pin.Sequence!=RecentImage.GetClipboardSequenceNumber()) throw new Exception("Clipboard changed");
                    if (fixture!=null)
                    {
                        var sample=new byte[8];
                        new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0).CopyPixels(sample,8,0);
                        if (frame.PixelWidth!=2 || frame.PixelHeight!=1 || sample[3]!=255 || sample[7]!=255 ||
                            sample[2]!=251 || sample[4]!=250) throw new Exception("Opaque DIB roundtrip failed");
                    }
                    File.WriteAllText(trace,$"clipboard=unchanged size={frame.PixelWidth}x{frame.PixelHeight}");
                }
                code=0;
            }
            catch(Exception e){ File.WriteAllText(trace,e.ToString()); }
            finally{app.Shutdown(code);}
        };
        return app.Run();
    }

    static async Task<TemporaryClipboard> ClipboardFixture(nint owner,CancellationToken ct)
    {
        using var data=new MemoryStream();
        var bmp=new BmpBitmapEncoder();
        bmp.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2,1,96,96,PixelFormats.Bgr24,null,
            new byte[]{0,0,251,250,0,0,0,0},8)));
        bmp.Save(data);
        return await TemporaryClipboard.Place(new DesktopImage(owner,data.ToArray()[14..]),ct);
    }

    static void RecentImages()
    {
        static void Check(bool ok,string label) { if (!ok) throw new Exception("Existing image: "+label); }
        var capture=new Decision("operate", InsertDesktopImage:true);
        foreach(var goal in new[] {"把我最后一张截图里的人物抠图出来","裁剪上一张截屏","把刚截的图调亮","编辑刚才截的图",
            "Edit my last screenshot","open the most recent screenshot","crop the screenshot I just took"})
        {
            Check(RecentImage.Reference(goal)==ImageOrigin.Latest,goal);
            Check(!DesktopImage.Requested(goal,capture),"must never recapture "+goal);
        }
        foreach(var goal in new[] { @"打开 D:\上一张截图.png", "截取当前桌面", "删除最近的截图", "把上张截图发给朋友", "edit this file", "分享给我最后一张截图" })
            Check(!RecentImage.CanEdit(goal),goal);
        Check(DesktopImage.Requested("截取当前桌面放到新文档",capture),"new capture");
        Check(RecentImage.Reference("打开聊天里最后一张截图")==ImageOrigin.Conversation,"card");
        Check(RecentImage.Reference("crop the clipboard image")==ImageOrigin.Clipboard,"clipboard");
        Check(RecentImage.Reference("打开截图文件夹里最新的截图")==ImageOrigin.Saved,"saved");
        var dir=Directory.CreateTempSubdirectory("sky-image-check-");
        var source=BitmapSource.Create(2,1,96,96,PixelFormats.Bgra32,null,new byte[]{0,20,80,255,0,10,40,0},8);
        source.Freeze();
        var now=DateTime.UtcNow;
        var pin=new RecentImage(ImageOrigin.Latest,0,now,now.AddMinutes(-3),source,now.AddMinutes(-2));
        Check(pin.Choose(true,null)==ImageOrigin.Conversation,"card newer");
        Check((pin with {ClipboardAt=default}).Choose(true,null)==ImageOrigin.Conversation,"older clipboard at startup");
        var startup=pin with { Sequence=1, ClipboardAt=default, Card=null, CardAt=default };
        Check(startup.Choose(true,now.AddMinutes(-5))==ImageOrigin.Saved &&
            startup.Choose(true,null)==ImageOrigin.Clipboard,"undated clipboard only as fallback");
        int reads=0;
        Task<BitmapSource?> Changed(CancellationToken _) { reads++; throw new InvalidOperationException("changed"); }
        Check(startup.SelectClipboard(now,Changed,default).GetAwaiter().GetResult()==null && reads==0,
            "do not touch an older clipboard");
        var newer=pin with {Sequence=1,ClipboardAt=now};
        Check(newer.SelectClipboard(null,Changed,default).GetAwaiter().GetResult()==null && reads==1 &&
            newer.Choose(false,null)==ImageOrigin.Conversation,"stale auto clipboard falls back to pinned card");
        try
        {
            (newer with { Origin=ImageOrigin.Clipboard }).SelectClipboard(now,Changed,default).GetAwaiter().GetResult();
            throw new Exception("substituted for explicit clipboard");
        }
        catch (InvalidOperationException ex) when (ex.Message=="changed") { }
        try
        {
            newer.SelectClipboard(null,Changed,new CancellationToken(true)).GetAwaiter().GetResult();
            throw new Exception("ignored cancellation");
        }
        catch (OperationCanceledException) { }
        Check(pin.Choose(true,now.AddMinutes(-1))==ImageOrigin.Saved,"saved newer");
        Check((pin with { ClipboardAt=now }).Choose(true,now.AddMinutes(-1))==ImageOrigin.Clipboard,"clipboard newer");
        var a=Path.Combine(dir.FullName,"earlier.PNG");
        var b=Path.Combine(dir.FullName,"target.png");
        var c=Path.Combine(dir.FullName,"later.jpg");
        try
        {
            string scratch;
            using(var copy=pin.Materialize(false,null,null,default))
            {
                scratch=copy.File.FilePath;
                copy.File.Check();
                Check(copy.Origin==ImageOrigin.Conversation && !copy.File.Only,"open a working copy");
                File.Copy(scratch,a); File.Copy(scratch,b); File.Copy(scratch,c);
                File.SetLastWriteTimeUtc(a,now.AddMinutes(-4)); File.SetLastWriteTimeUtc(b,now.AddMinutes(-1));
                File.SetLastWriteTimeUtc(c,now.AddMinutes(1));
            }
            Check(!File.Exists(scratch),"temp cleanup");
            var found=pin.LatestSaved(dir.FullName,default);
            Check(found?.FullName==b,"pin saved before request");
            using var saved=pin.Materialize(true,null,found,default);
            Check(saved.File.FilePath!=b && saved.File.Only && saved.Origin==ImageOrigin.Saved,"saved copy");
            using var read=File.OpenRead(saved.File.FilePath);
            var png=new PngBitmapDecoder(read,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            Check(png.Frames[0].PixelWidth==2 && png.Frames[0].PixelHeight==1,"png dimensions");
            var pixels=new byte[8];
            new FormatConvertedBitmap(png.Frames[0],PixelFormats.Bgra32,null,0).CopyPixels(pixels,8,0);
            Check(pixels[3]==255 && pixels[7]==0,"alpha");
            try
            {
                using var wrong=(pin with {Origin=ImageOrigin.Clipboard}).Materialize(false,null,found,default);
                throw new Exception("unexpected fallback");
            }
            catch(InvalidOperationException) { }
        }
        finally { File.Delete(a); File.Delete(b); File.Delete(c); dir.Delete(); }
    }
}
