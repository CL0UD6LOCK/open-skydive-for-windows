using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenSkydive;

internal enum ImageOrigin { Latest, Clipboard, Conversation, Saved, Drawing }

// A reference is resolved only for a local editing request. Never use the
// agent's observation frames, clipboard history or a new desktop capture.
internal sealed record RecentImage(ImageOrigin Origin, uint Sequence, DateTime RequestedAt,
    DateTime ClipboardAt, BitmapSource? Card, DateTime CardAt)
{
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] internal static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool RemoveClipboardFormatListener(nint hwnd);

    static readonly Regex Previous = new(
        @"(?:上一?张|上次|之前|刚才?|最近|最新|最后|已有|先前).{0,12}?(?:截图|截屏|屏幕快照|截的图|截下的图)|(?:刚刚?|上次)截[取过了]?的(?:那张)?(?:图|屏)|(?:last|latest|previous|most recent|earlier|existing)\s+(?:desktop\s+)?screen\s*(?:shot|capture)\b|screen\s*shot (?:i |you )?(?:just |last )?(?:took|captured)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Clip = new(@"(?:剪[贴切]板|clipboard).{0,12}(?:图|截屏|image|picture|screen\s*shot|photo)|(?:图[片像]?|截屏|image|picture|screen\s*shot|photo).{0,15}(?:剪[贴切]板|clipboard)",RegexOptions.IgnoreCase);

    internal static ImageOrigin? Reference(string goal)
    {
        if (Regex.IsMatch(goal, @"[a-zA-Z]:\\|\\\\|https?://",RegexOptions.IgnoreCase)) return null;
        if (Clip.IsMatch(goal)) return ImageOrigin.Clipboard;
        if (!Previous.IsMatch(goal)) return null;
        if (Regex.IsMatch(goal, @"(?i)本次对话|对话[中里]|聊天[中里]|你截|in (?:this |the )?(?:conversation|chat)|you (?:just )?(?:took|captured)"))
            return ImageOrigin.Conversation;
        if (Regex.IsMatch(goal, @"(?i)文件夹|已保存|截图目录|screenshots (?:folder|directory)|saved (?:screen|on)"))
            return ImageOrigin.Saved;
        return ImageOrigin.Latest;
    }

    internal static bool CanEdit(string goal) => Reference(goal) != null &&
        !Regex.IsMatch(goal, @"(?i)不要用|别用|不要打开|不要编辑|不许|禁止|上传|发给|发送|分享给|删除|(?:do not|don't|never|upload|send|share|delete)\b");

    internal static RecentImage? Pin(string goal, BitmapSource? card, DateTime cardAt, DateTime clipboardAt) =>
        Reference(goal) is { } origin ? new(origin,GetClipboardSequenceNumber(),DateTime.UtcNow,clipboardAt,card,cardAt) : null;

    internal FileInfo? LatestSaved(string? folder, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder) || folder[1] != ':' ||
            new DriveInfo(folder[..3]).DriveType != DriveType.Fixed) return null;
        try
        {
            FileInfo? best = null;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
            {
                ct.ThrowIfCancellationRequested();
                if (file.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp") ||
                    (file.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Hidden|FileAttributes.System)) != 0 ||
                    file.LastWriteTimeUtc > RequestedAt || file.Length == 0) continue;
                if (best == null || file.LastWriteTimeUtc > best.LastWriteTimeUtc) best = file;
            }
            return best;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static BitmapSource Decode(Stream stream)
    {
        if (stream.Length is <=0 or > 67108864) throw Missing();
        var frame = BitmapDecoder.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand).Frames[0];
        CheckSize(frame);
        return new WriteableBitmap(frame);
    }

    static void CheckSize(BitmapSource image)
    {
        if ((long)image.PixelWidth*image.PixelHeight > 32_000_000 || image.PixelWidth < 1 || image.PixelHeight < 1)
            throw new InvalidOperationException(UiLang.Pick("请使用 3200 万像素以内的图片。","Use an image up to 32 megapixels."));
    }

    static InvalidOperationException Missing() => new(UiLang.Pick(
        "没有找到这张截图。请复制原图或提供图片路径。","Screenshot unavailable. Copy the image or specify its file path."));

    async Task<BitmapSource?> ReadClipboard(CancellationToken ct)
    {
        if (Sequence == 0) return null;
        if (Sequence != GetClipboardSequenceNumber()) throw Missing();
        var read = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A delayed-rendering clipboard owner may block. Do not block WPF or
        // accidentally bind an image copied while the model was deciding.
        var thread = new Thread(() =>
        {
            try
            {
                if (Sequence != GetClipboardSequenceNumber() || ct.IsCancellationRequested) throw Missing();
                BitmapSource? image = null;
                if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream png)
                {
                    using (png) { png.Position=0; image=Decode(png); }
                }
                else if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } bitmap)
                {
                    CheckSize(bitmap);
                    // Classic CF_BITMAP has no alpha channel. Don't interpret
                    // its unused high byte as fully transparent.
                    image = new WriteableBitmap(new FormatConvertedBitmap(bitmap,PixelFormats.Bgr24,null,0));
                }
                image?.Freeze();
                if (Sequence != GetClipboardSequenceNumber()) throw Missing();
                read.TrySetResult(image);
            }
            catch (Exception ex) { read.TrySetException(ex); }
        }) { IsBackground=true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { return await read.Task.WaitAsync(TimeSpan.FromSeconds(2),ct); }
        catch (Exception ex) when (ex is TimeoutException or COMException) { throw Missing(); }
    }

    internal ImageOrigin? Choose(bool hasClipboard, DateTime? savedAt)
    {
        if (Origin != ImageOrigin.Latest) return Origin;
        // Clipboard contents present before startup have no known time. They
        // are a last resort, never newer than a dated capture by assumption.
        if (hasClipboard && (ClipboardAt == default ? Card==null && !savedAt.HasValue :
            (Card==null || ClipboardAt >= CardAt) && !(savedAt > ClipboardAt)))
            return ImageOrigin.Clipboard;
        if (Card != null && !(savedAt > CardAt)) return ImageOrigin.Conversation;
        return savedAt.HasValue ? ImageOrigin.Saved : null;
    }

    internal async Task<BitmapSource?> SelectClipboard(DateTime? savedAt,
        Func<CancellationToken,Task<BitmapSource?>> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Choose(Sequence != 0, savedAt) != ImageOrigin.Clipboard) return null;
        try { return await read(ct); }
        catch (Exception ex) when (Origin == ImageOrigin.Latest && (Card!=null || savedAt.HasValue) &&
            ex is InvalidOperationException or COMException or IOException or NotSupportedException or FormatException or ArgumentException)
        {
            // The clipboard may be unavailable or have changed while planning.
            // Do not bind its new contents, or substitute for an explicit source.
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal Task<ImageCopy> Open(bool only, CancellationToken ct) =>
        Task.Run(async () =>
        {
            var file = Origin is ImageOrigin.Latest or ImageOrigin.Saved ? LatestSaved(FileFinder.DirectoryFor("screenshots"), ct) : null;
            var clip = await SelectClipboard(file?.LastWriteTimeUtc,ReadClipboard,ct);
            return Materialize(only,clip,file,ct);
        },ct);

    internal ImageCopy Materialize(bool only, BitmapSource? clip, FileInfo? file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var source = Choose(clip!=null, file?.LastWriteTimeUtc);
        var image = source switch
        {
            ImageOrigin.Clipboard => clip,
            ImageOrigin.Conversation => Card,
            ImageOrigin.Saved when file!=null => ReadFile(file),
            _ => null
        };
        if (image==null) throw Missing();
        CheckSize(image);
        var original = source==ImageOrigin.Saved && file!=null
            ? new FileHit(file.FullName,"screenshots",file.LastWriteTimeUtc,file.Length) : null;
        return ImageCopy.Write(image,source!.Value,only,ct,original);
    }

    BitmapSource ReadFile(FileInfo file)
    {
        using var input = file.OpenRead();
        file.Refresh();
        if (file.LastWriteTimeUtc > RequestedAt || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Missing();
        return Decode(input);
    }
}

internal sealed class ImageCopy : IDisposable
{
    internal LocalDocument File { get; }
    internal ImageOrigin Origin { get; }
    internal FileHit? Original { get; private init; }
    internal WorkflowOutput? Attachment { get; private init; }
    internal string Description => Origin switch
    {
        ImageOrigin.Clipboard => UiLang.Pick("正在打开剪贴板图片副本…","Opening a copy of the clipboard image…"),
        ImageOrigin.Conversation => UiLang.Pick("正在打开本轮对话截图副本…","Opening a copy of the chat screenshot…"),
        _ => UiLang.Pick("正在打开系统截图副本…","Opening a copy of the saved screenshot…")
    };
    readonly DateTime written;
    ImageCopy(string path, ImageOrigin origin, bool only)
    {
        File = new(path,only);
        Origin = origin;
        written = System.IO.File.GetLastWriteTimeUtc(path);
    }

    internal static ImageCopy Write(BitmapSource source, ImageOrigin origin, bool only, CancellationToken ct, FileHit? original)
    {
        var path = Path.Combine(Path.GetTempPath(), $"SkyImage-{Guid.NewGuid():N}.png");
        bool drawing = origin == ImageOrigin.Drawing;
        if (drawing && !OutputStamp.SafeDirectory(Path.GetDirectoryName(path) ?? ""))
            throw new IOException(UiLang.Pick("无法准备本地图片附件。","Cannot prepare a local image attachment."));
        var output = new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        try
        {
            byte[]? digest = null;
            using (output)
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                encoder.Save(output);
                if (drawing)
                {
                    output.Position=0;
                    digest=System.Security.Cryptography.SHA256.HashData(output);
                }
            }
            ct.ThrowIfCancellationRequested();
            WorkflowOutput? attachment=null;
            if (drawing)
            {
                var stamp=OutputStamp.Read(path,true) ?? throw new IOException("Cannot verify the new PNG.");
                attachment=new(path,"image",stamp,true,digest);
                attachment.Verify();
            }
            return new(path,origin,only) {Original=original,Attachment=attachment};
        }
        catch { Remove(path); throw; }
    }

    static void Remove(string path)
    {
        try { System.IO.File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        // Leave an explicitly saved edit alone.
        try
        {
            if (System.IO.File.GetLastWriteTimeUtc(File.FilePath) == written) Remove(File.FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
