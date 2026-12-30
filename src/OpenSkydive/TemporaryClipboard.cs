using System.Runtime.InteropServices;

namespace OpenSkydive;

// Ctrl+V is scoped to a verified editor. Keep the previous formats locally and
// never overwrite a new copy made by the user while the paste is in progress.
internal sealed partial class TemporaryClipboard(nint owner) : IAsyncDisposable
{
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint h);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] static extern nint GlobalFree(nint h);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint h);
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint h);
    [DllImport("user32.dll")] static extern nint CopyImage(nint h, uint type, int width, int height, uint flags);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint h);

    const uint Dib = 8;
    readonly Dictionary<uint, byte[]> saved = [];
    uint sequence;
    nint originalBitmap;

    async Task Open(CancellationToken ct)
    {
        for (int i = 0; i < 20; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (OpenClipboard(owner)) return;
            await Task.Delay(40, ct);
        }
        throw new InvalidOperationException("其他程序正在占用剪贴板。");
    }

    void Snapshot()
    {
        long total = 0;
        List<uint> formats = [];
        for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f)) formats.Add(f);
        foreach (var f in formats)
        {
            if (f == 2) continue;
            if (f is 3 or 9 or 14 or >= 0x80 and < 0xC000)
                throw new InvalidOperationException("当前剪贴板有无法还原的特殊格式，未替换。");
            var handle = GetClipboardData(f);
            var size = GlobalSize(handle);
            if (handle == 0 || size == 0 || size > 128_000_000 || (total += (long)size) > 192_000_000)
                throw new InvalidOperationException("无法完整暂存剪贴板内容，未替换。");
            var data = GlobalLock(handle);
            if (data == 0) throw new InvalidOperationException("无法暂存剪贴板，未替换。");
            try
            {
                var bytes = new byte[(int)size];
                Marshal.Copy(data, bytes, 0, bytes.Length);
                saved.Add(f, bytes);
            }
            finally { GlobalUnlock(handle); }
        }
        // CF_BITMAP is a GDI handle. Re-synthesizing it from a DIB can change
        // the actual pixels, even if the source PNG was restored byte for byte.
        if (formats.Contains(2))
        {
            // Use a device-dependent bitmap. An LR_CREATEDIBSECTION copy
            // may stop being readable when the process exits.
            originalBitmap = CopyImage(GetClipboardData(2), 0, 0, 0, 0);
            if (originalBitmap == 0 && !saved.ContainsKey(Dib)) throw new InvalidOperationException("无法暂存剪贴板位图，未替换。");
        }
    }

    static void Put(uint format, byte[] bytes)
    {
        var h = GlobalAlloc(0x42, (nuint)bytes.Length);
        try
        {
            var data = GlobalLock(h);
            if (data == 0) throw new InvalidOperationException("剪贴板内存不足。");
            try { Marshal.Copy(bytes, 0, data, bytes.Length); }
            finally { GlobalUnlock(h); }
            if (SetClipboardData(format, h) == 0) throw new InvalidOperationException("无法写入剪贴板。");
            h = 0;
        }
        finally { if (h != 0) GlobalFree(h); }
    }

    void Restore()
    {
        if (!EmptyClipboard()) throw new InvalidOperationException("未能还原剪贴板。");
        if (originalBitmap != 0)
        {
            if (SetClipboardData(2, originalBitmap) == 0) throw new InvalidOperationException("未能还原剪贴板位图。");
            originalBitmap = 0;
        }
        foreach (var item in saved) Put(item.Key, item.Value);
    }

    void ReleaseBitmap()
    {
        if (originalBitmap != 0) DeleteObject(originalBitmap);
        originalBitmap = 0;
    }

    internal static Task<TemporaryClipboard> Place(DesktopImage image, CancellationToken ct) =>
        Place(image.Owner, Dib, image.Dib, ct);

    internal static Task<TemporaryClipboard> Text(nint owner, string text, CancellationToken ct) =>
        Place(owner, 13 /* CF_UNICODETEXT */, System.Text.Encoding.Unicode.GetBytes(text.Replace("\n", "\r\n") + "\0"), ct);

    static async Task<TemporaryClipboard> Place(nint owner, uint format, byte[] bytes, CancellationToken ct)
    {
        var clip = new TemporaryClipboard(owner);
        await clip.Open(ct);
        try
        {
            clip.Snapshot();
            ct.ThrowIfCancellationRequested();
            if (!EmptyClipboard()) throw new InvalidOperationException("无法准备临时剪贴板。");
            try
            {
                Put(RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"), [1, 0, 0, 0]);
                Put(RegisterClipboardFormat("CanIncludeInClipboardHistory"), [0, 0, 0, 0]);
                Put(RegisterClipboardFormat("CanUploadToCloudClipboard"), [0, 0, 0, 0]);
                Put(format, bytes);
            }
            catch { clip.Restore(); throw; }
        }
        catch { clip.ReleaseBitmap(); throw; }
        finally { CloseClipboard(); }
        // CloseClipboard synthesizes bitmap formats and may itself advance the sequence.
        clip.sequence = GetClipboardSequenceNumber();
        return clip;
    }

    internal void Check()
    {
        if (GetClipboardOwner() != owner || sequence != GetClipboardSequenceNumber()) throw new InvalidOperationException("剪贴板内容已改变，未粘贴。");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Open(CancellationToken.None);
            try { if (GetClipboardOwner() == owner && sequence == GetClipboardSequenceNumber()) Restore(); }
            finally { CloseClipboard(); }
        }
        finally { ReleaseBitmap(); }
    }
}
