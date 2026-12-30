using System.IO;
using System.Windows.Media.Imaging;
using Windows.Media.Ocr;
using W = Windows.Graphics.Imaging;

namespace OpenSkydive;

internal sealed record CommandLabel(string Text, int X, int Y);

// Transient hints from the same, already approved pixels. They never
// create independent clickable controls or grant permission to type.
internal static class CommandLabels
{
    internal static byte[] Header(BitmapSource raw) =>
        Encode(new CroppedBitmap(raw,new System.Windows.Int32Rect(0,0,raw.PixelWidth,Math.Min(120,raw.PixelHeight))));

    internal static Task<CommandLabel[]> Read(BitmapSource frame, CancellationToken ct) =>
        Decode(Encode(frame),0,ct);

    static byte[] Encode(BitmapSource frame)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    internal static async Task<CommandLabel[]> Decode(byte[] bytes,int fullHeight,CancellationToken ct)
    {
        var strip=fullHeight>0;
        var language=OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l=>l.LanguageTag.StartsWith(UiLang.English?"en":"zh",StringComparison.OrdinalIgnoreCase));
        var engine=language==null?OcrEngine.TryCreateFromUserProfileLanguages():OcrEngine.TryCreateFromLanguage(language);
        if(engine==null) return [];
        using var memory=new MemoryStream(bytes);
        using var stream=memory.AsRandomAccessStream();
        var decoder=await W.BitmapDecoder.CreateAsync(stream);
        uint scale=Math.Clamp(OcrEngine.MaxImageDimension/Math.Max(decoder.PixelWidth,decoder.PixelHeight),1u,strip?3u:2u);
        uint width=scale*decoder.PixelWidth, height=scale*decoder.PixelHeight;
        var transform=new W.BitmapTransform
        {
            ScaledWidth=width,ScaledHeight=height,InterpolationMode=W.BitmapInterpolationMode.Cubic,
            Bounds=new W.BitmapBounds {Width=width,Height=height}
        };
        using var bitmap=await decoder.GetSoftwareBitmapAsync(W.BitmapPixelFormat.Bgra8,W.BitmapAlphaMode.Ignore,
            transform,W.ExifOrientationMode.IgnoreExifOrientation,W.ColorManagementMode.DoNotColorManage);
        ct.ThrowIfCancellationRequested();
        var result=await engine.RecognizeAsync(bitmap);
        var hints=new List<CommandLabel>();
        foreach(var line in result.Lines)
        {
            if(line.Words.Count==0)continue;
            var words=line.Words;
            var rect=words[0].BoundingRect;
            string name=words[0].Text;
            for(int i=1;i<=words.Count;i++)
            {
                if(i<words.Count && (!strip || words[i].BoundingRect.Left-rect.Right < rect.Height*0.50))
                {
                    rect.Union(words[i].BoundingRect);
                    name+=words[i].Text;
                    continue;
                }
                if(name.Length is >=2 and <=64)
                {
                    double x=(rect.X+rect.Width/2)/scale, y=(rect.Y+rect.Height/2)/scale;
                    if(strip) { x=x*1000/decoder.PixelWidth; y=y*1000/fullHeight; }
                    hints.Add(new(name,(int)Math.Round(x),(int)Math.Round(y)));
                }
                if (i==words.Count) break;
                name=words[i].Text;
                rect=words[i].BoundingRect;
            }
        }
        return hints.ToArray();
    }
}
