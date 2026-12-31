using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenSkydive;

internal sealed partial class DeepSeek
{
    sealed record ProbeAnswer(string? Order);

    // No screen capture, clipboard, conversation, or task input. Match the
    // JPEG transport used by the planner and withhold the answer from it.
    internal static (string Image,string Order,int Width,int Height) VisionSample()
    {
        const int side=88;
        const string alphabet="RGBYKW";
        byte[][] colors=[[255,0,0],[0,190,0],[0,0,255],[255,255,0],[0,0,0],[255,255,255]];
        int[] indices=[0,1,2,3,4,5];
        Random.Shared.Shuffle(indices);
        int width=side*indices.Length;
        var pixels=new byte[width*side*3];
        for(int y=0;y<side;y++)
        for(int x=0;x<width;x++)
            colors[indices[x/side]].CopyTo(pixels,(y*width+x)*3);
        var source=BitmapSource.Create(width,side,96,96,PixelFormats.Rgb24,null,pixels,width*3);
        var jpeg=new JpegBitmapEncoder {QualityLevel=90};
        jpeg.Frames.Add(BitmapFrame.Create(source));
        using var stream=new MemoryStream();
        jpeg.Save(stream);
        return (Convert.ToBase64String(stream.ToArray()), new string(indices.Select(i=>alphabet[i]).ToArray()), width, side);
    }

    internal async Task TestVision(CancellationToken ct)
    {
        var sample=VisionSample();
        object[] input=[
            new {type="text",text="Read the six colored blocks from left to right."},
            new {type="image_url",image_url=new {url="data:image/jpeg;base64,"+sample.Image}}
        ];
        var answer=(await Request<ProbeAnswer>(
            """Report the order as JSON {"order":"..."} with exactly six letters, no punctuation. R red, G green, B blue, Y yellow, K black, W white. Do not describe the image.""",input,ct)).Value;
        string order=string.Concat((answer.Order ?? "").Where(c=>!char.IsWhiteSpace(c)));
        if (!string.Equals(order,sample.Order,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(UiLang.Pick("模型未正确读出测试图，请核对模型和视觉支持。","Incorrect image result. Check model ID and vision support."));
    }
}
