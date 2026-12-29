using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static class WindowImage
{
    [DllImport("user32.dll")] static extern nint GetWindowDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("user32.dll")] static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out Box rect);
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint hwnd, ref Pt point);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd, uint message, nint wp, nint lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint hwnd, System.Text.StringBuilder name, int length);
    internal static bool IsWpf(nint hwnd)
    {
        var name = new System.Text.StringBuilder(256);
        return GetClassNameW(hwnd, name, name.Capacity) > 0 && name.ToString().StartsWith("HwndWrapper[", StringComparison.Ordinal);
    }
    // WPF's HwndMouseInputProvider checks the actual cursor before activating
    // an input source. Do not report a click when it will discard that input.
    internal static void CheckMouseSource(nint h)
    {
        if (IsWpf(h) && WindowFromPoint(Pointer()) != h)
            throw new InvalidOperationException("此 WPF 窗口要求主鼠标停在窗口内。未发送点击，主鼠标位置未改变。");
    }

    // Never fall back to copying the screen: other windows may overlap the target.
    internal static string Capture(Target t, Box b, CancellationToken ct, bool detail = false)
    {
        var src = Frame(t, b, detail ? 1920 : 1280, ct);
        var encoder = new JpegBitmapEncoder { QualityLevel = detail ? 95 : 86 };
        encoder.Frames.Add(BitmapFrame.Create(src));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        t.Guard(ct);
        return Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
    }
    internal static BitmapSource Frame(Target t, Box b, int size, CancellationToken ct)
    {
        t.Guard(ct);
        if (b.Width < 16 || b.Height < 16 || (long)b.Width * b.Height > 20000000 || Bounds(t.Handle) != b)
            throw new InvalidOperationException("窗口尺寸不适合截图。");
        var dc = GetWindowDC(t.Handle);
        if (dc == 0) throw new InvalidOperationException("无法访问目标窗口。");
        var mem = CreateCompatibleDC(dc);
        var bmp = CreateCompatibleBitmap(dc, b.Width, b.Height);
        try
        {
            if (mem == 0 || bmp == 0 || SelectObject(mem, bmp) is 0 or -1)
                throw new InvalidOperationException("创建截图失败。");
            t.Guard(ct);
            if (!PrintWindow(t.Handle, mem, 2) || Bounds(t.Handle) != b)
                throw new InvalidOperationException("目标无法截图或位置已改变。");
            t.Guard(ct);
            BitmapSource src = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
            double scale = (double)size / Math.Max(b.Width, b.Height);
            if (scale < 1) src = new TransformedBitmap(src, new ScaleTransform(scale, scale));
            var data = new byte[src.PixelWidth * src.PixelHeight * 3];
            src.CopyPixels(data, src.PixelWidth * 3, 0);
            if (data.AsSpan(3).SequenceEqual(data.AsSpan(0, data.Length - 3)))
                throw new InvalidOperationException("目标窗口只返回了空白图像，已停止。");
            t.Guard(ct);
            return src;
        }
        finally
        {
            if (mem != 0) DeleteDC(mem);
            if (bmp != 0) DeleteObject(bmp);
            ReleaseDC(t.Handle, dc);
        }
    }
    internal static Pt PointFor(Box b, Step s) => s.Button?.Rect.Center ??
        new Pt(b.Left + ((b.Width - 1) * s.X + 500) / 1000, b.Top + ((b.Height - 1) * s.Y + 500) / 1000);

    static Pt ClientPoint(nint h, Pt p)
    {
        if (!ScreenToClient(h, ref p) || !GetClientRect(h, out var b) || !b.Contains(p))
            throw new InvalidOperationException("落点不在窗口内容区。");
        return p;
    }
    internal static void Click(Target t, Box bounds, Pt p, CancellationToken ct, string? expectedButton = null, Action? commit = null)
    {
        var label = Desktop.CheckPixel(t, p, ct);
        if (expectedButton != null && label != expectedButton)
            throw new TargetUnavailableException("落点控件已改变，未执行点击。");
        ClientPoint(t.Handle, p);
        var h = WindowFromPoint(p);
        var local = ClientPoint(h, p);
        var packed = (nint)((local.Y << 16) | (local.X & 65535));
        t.Guard(ct);
        if (GetAncestor(h, 2) != t.Handle || Bounds(t.Handle) != bounds || h != WindowFromPoint(p))
            throw new InvalidOperationException("窗口或落点已改变。");
        commit?.Invoke();
        if (!PostMessageW(h, 0x200, 0, packed))
            throw new InvalidOperationException("目标拒绝鼠标移动消息。");
        // Let the target process its hover state before posting the button pair.
        if (ct.WaitHandle.WaitOne(70)) ct.ThrowIfCancellationRequested();
        t.Guard(ct);
        if (WindowFromPoint(p) != h || GetAncestor(h, 2) != t.Handle || Bounds(t.Handle) != bounds)
            throw new InvalidOperationException("落点发生变化，已停止。");
        CheckMouseSource(h);
        if (!PostMessageW(h, 0x201, 1, packed) || !PostMessageW(h, 0x202, 0, packed))
            throw new InvalidOperationException("目标拒绝鼠标消息，请检查窗口。");
    }
}
