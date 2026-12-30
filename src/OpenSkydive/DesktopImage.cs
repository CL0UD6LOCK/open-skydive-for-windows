using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

// A local output, deliberately separate from Snapshot.Image (model input).
internal sealed record DesktopImage(nint Owner, byte[] Dib)
{
    internal static bool Requested(string goal, Decision decision)
    {
        if (decision.Mode != "operate" || RecentImage.Reference(goal) != null ||
            Regex.IsMatch(goal, @"(?i)(?:别|不要|不用|禁止|无需|勿|do not|don't).{0,10}(?:截|capture|screenshot)|窗口|区域|局部|部分|选区|window\b|region\b|上传|发送|发给|分享|已有的?截图|之前的?截图|桌面上(?:的|保存)")) return false;
        if (!Regex.IsMatch(goal, @"(?i)截屏|屏幕快照|(?:桌面|屏幕|全屏).{0,12}截|截.{0,12}(?:桌面|屏幕|全屏)|\bscreen\s*shot\b|capture (?:the |my )?(?:desktop|screen)"))
            return false;
        return decision.InsertDesktopImage;
    }
}

public partial class MainWindow
{
    internal event Action? DesktopCaptured;
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    internal async Task<DesktopImage> CaptureDesktop(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Hide the pixels, not the active HWND. Hiding the window gives away
        // foreground activation rights before the destination even launches.
        var opacity = Opacity;
        Opacity = 0;
        ClipGlass();
        try
        {
            await Task.Delay(100, ct);
            DwmFlush();
            ct.ThrowIfCancellationRequested();
            var dib = WindowImage.DesktopDib(out var pixels);
            DesktopCaptured?.Invoke();
            CaptureThumb.Source = pixels;
            return new(hwnd, dib);
        }
        finally
        {
            Opacity = opacity;
            ClipGlass();
        }
    }
}

internal static partial class WindowImage
{
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint op);

    internal static byte[] DesktopDib(out BitmapSource pixels)
    {
        var area = VirtualScreen();
        if (area.Width <= 0 || area.Height <= 0 || (long)area.Width * area.Height > 48000000)
            throw new InvalidOperationException("桌面尺寸超出截图范围。");
        var dc = GetDC(0);
        if (dc == 0) throw new InvalidOperationException("无法读取当前桌面。");
        var mem = CreateCompatibleDC(dc);
        var bmp = CreateCompatibleBitmap(dc, area.Width, area.Height);
        try
        {
            var old = SelectObject(mem, bmp);
            if (old is 0 or -1 || !BitBlt(mem, 0, 0, area.Width, area.Height, dc, area.Left, area.Top, 0x40CC0020))
                throw new InvalidOperationException("桌面截图失败，未插入图片。");
            SelectObject(mem, old);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new BmpBitmapEncoder();
            pixels = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
            pixels.Freeze();
            encoder.Frames.Add(BitmapFrame.Create(pixels));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            // CF_DIB starts at BITMAPINFOHEADER, immediately after BITMAPFILEHEADER.
            return stream.GetBuffer().AsSpan(14, checked((int)stream.Length - 14)).ToArray();
        }
        finally
        {
            if (mem != 0) DeleteDC(mem);
            if (bmp != 0) DeleteObject(bmp);
            ReleaseDC(0, dc);
        }
    }
}

internal sealed partial class Agent
{
    DesktopImage? Image { get; set; }
    internal void UseDesktopImage(DesktopImage image)
    {
        Image = image;
        Count++;
        Dispatched.Add("已在本机截取桌面");
    }

    static int PictureCount(ControlRef body, bool checkSelection)
    {
        var e = body.Element;
        if (e.Current.IsPassword || !e.TryGetCurrentPattern(TextPattern.Pattern, out var raw))
            throw new InvalidOperationException("未找到可核实的图文编辑区。");
        var pattern = (TextPattern)raw;
        if (checkSelection && pattern.GetSelection().Any(r => r.GetText(1).Length > 0))
            throw new InvalidOperationException("正文已有选区，未覆盖原内容。");
        var range = pattern.DocumentRange;
        var objects = range.GetText(65536).Count(c => c is '\uFFFC' or '\u0001');
        var pictures = range.GetChildren().Count(c => c.Current.ControlType == ControlType.Image);
        return Math.Max(objects, pictures);
    }

    async Task InsertImage(Target target, Snapshot view, DesktopImage image, CancellationToken ct)
    {
        if (BodyOf(view) is not { } body || newBody != null && newBody != target.Handle + ":" + Identity(body))
            throw new InvalidOperationException("已截取桌面，但未找到文档正文，未粘贴。");
        status(UiLang.Pick("正在将桌面截图插入正文", "Inserting screenshot into document"));
        var before = await Read(() =>
        {
            Desktop.CheckKeyboard(target, body, ct);
            if (newBody != null && Desktop.ReadText(body) != "") throw new InvalidOperationException("新文档已更改，未粘贴。");
            return PictureCount(body, true);
        }, ct);
        target.Guard(ct);
        await using var clip = await TemporaryClipboard.Place(image, ct);
        await Read(() => Desktop.CheckKeyboard(target, body, ct), ct);
        target.Guard(ct);
        clip.Check();
        PasteShortcut();
        Count++;
        Dispatched.Add("已按一次 Ctrl+V 插入桌面截图");
        Progress = " 已粘贴一次，请核实正文中的图片。";
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(i < 4 ? 120 : 250, ct);
            target.Guard(ct);
            if (await Read(() => PictureCount(body, false), ct) <= before) continue;
            DidWrite = true;
            Progress = "";
            Outcome = newBody == null ? UiLang.Pick("已在正文中核实新增的桌面截图。", "Verified the screenshot in the document.") : UiLang.Pick("已新建文档并核实正文中的桌面截图。", "Created a document and verified the screenshot inside.");
            return;
        }
        throw new InvalidOperationException("未能核实新增图片，未重复粘贴。");
    }
}
