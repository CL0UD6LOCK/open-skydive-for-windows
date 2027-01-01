using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class WindowImage
{
    [DllImport("user32.dll")] static extern nint GetWindowDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool PatBlt(nint dc, int x, int y, int width, int height, uint op);
    [DllImport("user32.dll")] static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out Box rect);
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint hwnd, ref Pt point);
    [DllImport("user32.dll")] internal static extern bool PostMessageW(nint hwnd, uint message, nint wp, nint lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint hwnd, System.Text.StringBuilder name, int length);
    internal static bool IsWpf(nint hwnd)
    {
        var name = new System.Text.StringBuilder(256);
        return GetClassNameW(hwnd, name, name.Capacity) > 0 && name.ToString().StartsWith("HwndWrapper[", StringComparison.Ordinal);
    }
    // WPF's HwndMouseInputProvider checks the actual cursor before activating
    // an input source. Do not report a click when it will discard that input.
    internal static bool SupportsVirtualClick(nint h) => !IsWpf(h) || WindowFromPoint(Pointer()) == h;
    internal static void CheckMouseSource(nint h)
    {
        if (!SupportsVirtualClick(h))
            throw new InvalidOperationException("此 WPF 窗口要求主鼠标停在窗口内。未发送点击，主鼠标位置未改变。");
    }

    // Never fall back to copying the screen: other windows may overlap the target.
    internal static Snapshot Capture(Target t, Snapshot view, CancellationToken ct, bool detail = false, bool labels = false)
    {
        FrameWatch.Sample? baseline = null;
        byte[]? header = null;
        var src = Frame(t, view.Bounds, detail ? 1920 : 1280, ct, raw =>
        {
            baseline = FrameWatch.Sample.From(raw);
            if (labels)
                header = CommandLabels.Header(raw);
        }, masks:view.Masks);
        var encoder = new JpegBitmapEncoder { QualityLevel = detail ? 95 : 80 };
        encoder.Frames.Add(BitmapFrame.Create(src));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        t.Guard(ct);
        return view with { Image = Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length), LocalFrame = baseline, Header = header };
    }
    internal static BitmapSource Frame(Target t, Box b, int size, CancellationToken ct, Action<BitmapSource>? sample = null,
        nint menu = 0, IReadOnlyList<Box>? masks = null)
    {
        var surface = menu == 0 ? t.Handle : menu;
        void Guard()
        {
            t.Guard(ct);
            if (menu != 0 && MenuOf(t) != menu) throw new TargetUnavailableException("菜单已切换，未取图。");
        }
        Guard();
        if (b.Width < 16 || b.Height < 16 || (long)b.Width * b.Height > 20000000 || Bounds(surface) != b)
            throw new InvalidOperationException("窗口尺寸不适合截图。");
        var dc = GetWindowDC(surface);
        if (dc == 0) throw new InvalidOperationException("无法访问目标窗口。");
        var mem = CreateCompatibleDC(dc);
        var bmp = CreateCompatibleBitmap(dc, b.Width, b.Height);
        try
        {
            if (mem == 0 || bmp == 0 || SelectObject(mem, bmp) is 0 or -1)
                throw new InvalidOperationException("创建截图失败。");
            Guard();
            if (!PrintWindow(surface, mem, 2) || Bounds(surface) != b)
                throw new InvalidOperationException("目标无法截图或位置已改变。");
            Guard();
            // Mask physical pixels before resampling, local OCR, thumbnails or encoding.
            if (masks != null)
                foreach (var rect in masks)
                {
                    var left = Math.Max(rect.Left, b.Left);
                    var top = Math.Max(rect.Top, b.Top);
                    var width = Math.Min(rect.Right, b.Right) - left;
                    var height = Math.Min(rect.Bottom, b.Bottom) - top;
                    const uint Blackness = 0x00000042;
                    if (width <= 0 || height <= 0 ||
                        !PatBlt(mem, left-b.Left-5, top-b.Top-5, width+10, height+10, Blackness))
                        throw new InvalidOperationException(UiLang.Pick("无法遮盖受保护区域，未发送截图。",
                            "Cannot mask a protected area. No screenshot sent."));
                }
            BitmapSource src = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
            sample?.Invoke(src);
            double scale = (double)size / Math.Max(b.Width, b.Height);
            if (scale < 1) src = new TransformedBitmap(src, new ScaleTransform(scale, scale));
            var data = new byte[src.PixelWidth * src.PixelHeight * 3];
            src.CopyPixels(data, src.PixelWidth * 3, 0);
            if (data.AsSpan(3).SequenceEqual(data.AsSpan(0, data.Length - 3)))
                throw new InvalidOperationException("目标窗口只返回了空白图像，已停止。");
            Guard();
            return src;
        }
        finally
        {
            if (mem != 0) DeleteDC(mem);
            if (bmp != 0) DeleteObject(bmp);
            ReleaseDC(surface, dc);
        }
    }
    internal static Pt PointFor(Box b, Step s) => !s.Adjusted && s.Button != null ? s.Button.Rect.Center :
        new Pt(b.Left + ((b.Width - 1) * s.X + 500) / 1000, b.Top + ((b.Height - 1) * s.Y + 500) / 1000);

    internal static Pt ClientPoint(nint h, Pt p)
    {
        if (!ScreenToClient(h, ref p) || !GetClientRect(h, out var b) || !b.Contains(p))
            throw new InvalidOperationException("落点不在窗口内容区。");
        return p;
    }
    internal static Pt[] DragPath(Pt start, Pt end)
    {
        var count = Math.Clamp((int)(double.Hypot(end.X - start.X, end.Y - start.Y) / 10), 14, 80);
        return Enumerable.Range(1, count).Select(i => new Pt(
            start.X + (end.X - start.X) * i / count, start.Y + (end.Y - start.Y) * i / count)).ToArray();
    }

    internal static bool ValidStroke(Step action) =>
        action is {Op:"drag",Id:0,Mouse:"left",Points:{Length: >=2 and <=48} pts,Retry:false,Button:null} &&
        string.IsNullOrEmpty(action.Chat) && string.IsNullOrEmpty(action.Key) &&
        pts.All(p=>p is [>=0 and <=1000,>=0 and <=1000]) &&
        pts[0][0]==action.X && pts[0][1]==action.Y && pts[^1][0]==action.EndX && pts[^1][1]==action.EndY &&
        pts.Any(p=>p[0]!=action.X || p[1]!=action.Y);

    // Respect every corner, including closed paths. Bound the number of input
    // events by the arc length in screen pixels, not the number of segments.
    internal static Pt[] StrokePath(Pt[] knots)
    {
        if (knots.Length is <2 or >48) throw new ArgumentOutOfRangeException(nameof(knots));
        var lengths=knots.Zip(knots.Skip(1),(a,b)=>double.Hypot(a.X-b.X,a.Y-b.Y)).ToArray();
        double spacing=Math.Max(5,lengths.Sum()/120);
        var path=new List<Pt>();
        for (int j=0;j<lengths.Length;j++)
        {
            var a=knots[j];
            var b=knots[j+1];
            int n=(int)Math.Ceiling(lengths[j]/spacing);
            for (int i=1;i<=n;i++)
                path.Add(new(a.X+(b.X-a.X)*i/n,a.Y+(b.Y-a.Y)*i/n));
        }
        if (path.Count==0) throw new TargetUnavailableException("笔画位置重合，未落笔。");
        return path.ToArray();
    }

    internal static async Task Drag(Target target, Box box, Pt start, Pt end, bool middle,
        PointerWindow pointer, CancellationToken ct, bool system = false, Pt[]? stroke = null)
    {
        var h = WindowFromPoint(start);
        if (!system) CheckMouseSource(h);
        var mask = middle ? 0x10 : 1;
        nint Pack(Pt p)
        {
            target.Guard(ct);
            if (Bounds(target.Handle) != box || WindowFromPoint(p) != h || GetAncestor(h, 2) != target.Handle)
                throw new InvalidOperationException("拖动区域被遮挡或窗口已改变。");
            ClientPoint(target.Handle, p);
            var local = ClientPoint(h, p);
            return (nint)((local.Y << 16) | (local.X & 65535));
        }
        void Send(int msg, int flags, nint point)
        {
            if (!PostMessageW(h, (uint)msg, flags, point)) throw new InvalidOperationException("应用拒绝拖动消息。");
        }
        var path = stroke ?? DragPath(start, end);
        foreach (var p in path) Pack(p);
        if (system)
        {
            await SystemPath(target, box, h, start, path, middle, pointer, ct);
            return;
        }
        var last = Pack(start);
        Send(0x200, 0, last);
        await Task.Delay(55, ct);
        Send(middle ? 0x207 : 0x201, mask, Pack(start));
        try
        {
            await Task.Delay(48, ct);
            foreach (var p in path)
            {
                await Task.Delay(14, ct);
                last = Pack(p);
                pointer.Place(p);
                Send(0x200, mask, last);
            }
            await Task.Delay(32, ct);
        }
        finally
        {
            // Release only the original recipient, even on cancellation.
            if (Pid(h) == target.Pid && GetAncestor(h, 2) == target.Handle)
                Send(middle ? 0x208 : 0x202, 0, last);
        }
    }

    static async Task SystemPath(Target target, Box box, nint h, Pt start, Pt[] path, bool middle,
        PointerWindow pointer, CancellationToken ct)
    {
        var original = Pointer();
        var expected = original;
        bool pressed = false;
        void Check(Pt next)
        {
            ct.ThrowIfCancellationRequested();
            if (Held(27) || ModifierHeld() || Held(2) || Held(middle ? 1 : 4) ||
                Held(middle ? 4 : 1) != pressed || Pointer() != expected)
                throw new InvalidOperationException("检测到鼠标或键盘输入，已中断拖动。");
            if (!target.Active || Bounds(target.Handle) != box || WindowFromPoint(next) != h ||
                GetAncestor(h, 2) != target.Handle)
                throw new InvalidOperationException("拖动目标已改变，已停止。");
        }
        try
        {
            Check(start);
            MouseInput(1, start);
            expected = start;
            await Task.Delay(90, ct);
            Check(start);
            MouseInput(middle ? 0x20u : 2u);
            pressed = true;
            // Keep the initial press and the drop visible across rendered frames.
            // Schedule against elapsed time: individual Task.Delay calls can round
            // up to an entire extra timer tick on Windows.
            await Task.Delay(65, ct);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int duration = Math.Clamp(path.Length * 8, 220, 600);
            for (int i = 0; i < path.Length; i++)
            {
                var p = path[i];
                Check(p);
                MouseInput(1, p);
                expected = p;
                pointer.Place(p);
                int remaining = (i + 1) * duration / path.Length - (int)clock.ElapsedMilliseconds;
                if (remaining > 0) await Task.Delay(remaining, ct);
            }
            await Task.Delay(65, ct);
            Check(path[^1]);
        }
        finally
        {
            if (pressed)
            {
                MouseInput(middle ? 0x40u : 4u);
                // Give the receiving viewport time to release cursor capture.
                await Task.Delay(95);
            }
            if (Pointer() == expected && target.Active && !Held(1) && !Held(2) && !Held(4))
                MouseInput(1, original);
        }
    }

    internal static async Task CanvasKey(Target target, Box box, string key, Pt? hover, CancellationToken ct)
    {
        var original = Pointer();
        try
        {
            if (hover is Pt pt)
            {
                target.Guard(ct);
                if (!Hit(target.Handle, pt) || Held(4)) throw new InvalidOperationException("视口被遮挡，未按键。");
                ClientPoint(target.Handle, pt);
                MouseInput(1, pt);
                await Task.Delay(130, ct);
            }
            await Task.Run(() =>
            {
                var focus = Desktop.CheckKeyboard(target, null, ct);
                if (focus.Current.ControlType == System.Windows.Automation.ControlType.Edit ||
                    focus.Current.ControlType == System.Windows.Automation.ControlType.Document)
                    throw new InvalidOperationException("焦点在编辑区，未发送画布快捷键。");
            }, ct).WaitAsync(TimeSpan.FromSeconds(2), ct);
            target.Guard(ct);
            if (Bounds(target.Handle) != box || Pointer() != (hover ?? original) || Held(4))
                throw new InvalidOperationException("鼠标或窗口位置已变化，未发送快捷键。");
            Key(key);
            await Task.Delay(120, ct);
        }
        finally
        {
            if (hover is Pt pt && Pointer() == pt && target.Active && !Held(1) && !Held(2) && !Held(4))
                MouseInput(1, original);
        }
    }

    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern uint GetClassLongW(nint h, int index);

    // One dispatch gate per gesture. Recheck ownership after hover and
    // between presses. Wheel coordinates are in screen space, unlike clicks.
    internal static void PointerGesture(Target t, ControlRef? item, Snapshot view, Step step, Pt p, bool system,
        Action commit, Action attempted, CancellationToken ct, string? label = null)
    {
        var bounds = view.Bounds;
        bool twice = step.Op == "doubleClick", right = step.Op == "rightClick";
        if (!twice && !right && step.Op != "scroll" && !(system && step.Op == "point")) throw new ArgumentException("未知鼠标动作");
        var h = WindowFromPoint(p);
        var original = Pointer();
        var local = ClientPoint(h, p);
        var packed = (nint)((local.Y << 16) | (local.X & 65535));
        var interval = GetDoubleClickTime();
        bool special = (GetClassLongW(h, -26) & 8) != 0; // CS_DBLCLKS
        void Verify()
        {
            if (twice) Desktop.CheckActivation(t, item!, p, ct);
            else if (item != null) Desktop.CheckPointerTarget(t, item, p, ct);
            else
            {
                var button=Desktop.CheckPixel(t, p, ct);
                if (step.Op=="point" && label!=null && button!=label)
                    throw new TargetUnavailableException("落点控件已改变，未执行点击。");
                if (FrameWatch.Changed(t, view, step, ct))
                    throw new TargetUnavailableException("目标区域已变化，需重新定位。");
            }
        }
        void Check(bool second)
        {
            t.Guard(ct);
            if (Bounds(t.Handle) != bounds || GetAncestor(h, 2) != t.Handle || WindowFromPoint(p) != h ||
                ClientPoint(h, p) != local || system && Pointer() != p)
                throw new InvalidOperationException("操作期间窗口或鼠标已移动，已停止。");
            try { Verify(); }
            catch (Exception e) when (second && e is TargetUnavailableException or System.Windows.Automation.ElementNotAvailableException)
            {
                throw new InvalidOperationException("第一次点击后项目已变化，未发送第二次点击。");
            }
        }
        void Press(bool second)
        {
            if (system) { MouseClick(right); return; }
            uint down = right ? 0x204u : second && special ? 0x203u : 0x201u;
            if (!PostMessageW(h, down, right ? 2 : 1, packed) ||
                !PostMessageW(h, right ? 0x205u : 0x202u, 0, packed))
                throw new InvalidOperationException("目标未接受完整的鼠标消息。");
        }
        t.Guard(ct);
        if (GetAncestor(h, 2) != t.Handle || Bounds(t.Handle) != bounds)
            throw new TargetUnavailableException("项目已被遮挡。");
        if (!system && IsWpf(h) && WindowFromPoint(original) != h)
            throw new TargetUnavailableException("该窗口不接受独立鼠标消息，可尝试相应键盘操作。");
        Verify();
        if (system && Pointer() != original) throw new InvalidOperationException("检测到手动移动鼠标，已停止。");
        commit();
        try
        {
            if (system) MouseInput(1, p);
            else if (!PostMessageW(h, 0x200, 0, packed)) throw new InvalidOperationException("无法移动到目标项目。");
            if (ct.WaitHandle.WaitOne(65)) ct.ThrowIfCancellationRequested();
            Check(false);
            attempted();
            if (step.Op == "scroll")
            {
                int delta = (step.Direction == "up" ? 120 : -120) * step.Notches;
                var screen = (nint)(((p.Y & 65535) << 16) | (p.X & 65535));
                if (system) Wheel(delta);
                else if (!PostMessageW(h, 0x20A, (nint)(delta << 16), screen))
                    throw new InvalidOperationException("目标拒绝滚轮消息。");
                return;
            }
            var started = Environment.TickCount64;
            Press(false);
            if (!twice) return;
            if (ct.WaitHandle.WaitOne((int)Math.Clamp(interval / 5, 25u, 65u))) ct.ThrowIfCancellationRequested();
            Check(true);
            if (Environment.TickCount64 - started >= interval)
                throw new InvalidOperationException("复核耗时超过双击间隔，未再次点击。");
            Press(true);
        }
        finally
        {
            if (system && Pointer() == p && t.Active && !Held(1) && !Held(2) && !Held(4))
                MouseInput(1, original);
        }
    }

    internal static void Click(Target t, Box bounds, Pt p, CancellationToken ct, string? expectedButton = null,
        Action? commit = null, Action? attempted = null, LegacyTarget? legacy = null, Action? beforeDown = null, bool rapid = false)
    {
        var label = legacy == null ? Desktop.CheckPixel(t, p, ct) : legacy.Name;
        if (expectedButton != null && label != expectedButton)
            throw new TargetUnavailableException("落点控件已改变，未执行点击。");
        ClientPoint(t.Handle, p);
        var h = WindowFromPoint(p);
        var local = ClientPoint(h, p);
        var packed = (nint)((local.Y << 16) | (local.X & 65535));
        t.Guard(ct);
        if (GetAncestor(h, 2) != t.Handle || Bounds(t.Handle) != bounds || h != WindowFromPoint(p))
            throw new InvalidOperationException("窗口或落点已改变。");
        if (legacy == null) commit?.Invoke();
        if (!PostMessageW(h, 0x200, 0, packed))
            throw new InvalidOperationException("目标拒绝鼠标移动消息。");
        // Let the target process its hover state before posting the button pair.
        if (ct.WaitHandle.WaitOne(rapid ? 8 : 70)) ct.ThrowIfCancellationRequested();
        if (legacy != null && !LegacyCheck.Matches(legacy, p)) throw new MovedPointException();
        beforeDown?.Invoke();
        t.Guard(ct);
        if (WindowFromPoint(p) != h || GetAncestor(h, 2) != t.Handle || Bounds(t.Handle) != bounds)
            throw new InvalidOperationException("落点发生变化，已停止。");
        CheckMouseSource(h);
        // Late native hit tests must still lose the dispatch gate on timeout.
        if (legacy != null) commit?.Invoke();
        if (!PostMessageW(h, 0x201, 1, packed))
            throw new InvalidOperationException("目标拒绝鼠标按下消息，未点击。");
        attempted?.Invoke();
        if (!PostMessageW(h, 0x202, 0, packed))
            throw new InvalidOperationException("目标拒绝鼠标消息，请检查窗口。");
    }
}
