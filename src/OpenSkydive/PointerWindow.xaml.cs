using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static OpenSkydive.Native;

namespace OpenSkydive;

public partial class PointerWindow : Window
{
    nint handle;
    internal Action<Pt>? Avoid { get; init; }
    Pt? last;
    public PointerWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => { handle = new WindowInteropHelper(this).Handle; Overlay(handle); };
    }
    // This is a separate non-activating, click-through HWND. PrintWindow
    // captures the target HWND only, so keep the pointer visible even during
    // observation. Moving an overlay unnecessarily can dismiss a hover menu.
    internal void Begin(Target target)
    {
        var b = Bounds(target.Handle);
        var screen = VirtualScreen();
        int left = Math.Max(b.Left, screen.Left), top = Math.Max(b.Top, screen.Top);
        int width = Math.Min(b.Right, screen.Right) - left;
        int height = Math.Min(b.Bottom, screen.Bottom) - top;
        if (width <= 0 || height <= 0) return;
        if (IsVisible && last is { } p && b.Contains(p) && screen.Contains(p)) return;
        Place(new Pt(left + Math.Min(70, width / 4), top + Math.Min(60, height / 4)));
    }
    internal void Place(Pt p)
    {
        if (!IsVisible) { Opacity = 0; Show(); }
        var dpi = VisualTreeHelper.GetDpi(this);
        var tip = ArrowTip();
        SetWindowPos(handle, -1, p.X - (int)Math.Round(tip.X * dpi.DpiScaleX), p.Y - (int)Math.Round(tip.Y * dpi.DpiScaleY), 0, 0, 0x11);
        Opacity = 1;
        last = p;
    }
    internal Point ArrowTip() => ((FrameworkElement)Arrow.Content).TranslatePoint(new Point(9.2, 4.6), this);
    internal async Task Move(Pt to, Box bounds, CancellationToken ct)
    {
        Avoid?.Invoke(to);
        var start = last ?? new Pt(bounds.Left + Math.Min(70, bounds.Width / 4), bounds.Top + 60);
        var duration = Math.Clamp(60 + double.Hypot(to.X - start.X, to.Y - start.Y) * 0.12, 85, 215);
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < duration)
        {
            ct.ThrowIfCancellationRequested();
            double t = 1 - Math.Pow(1 - clock.Elapsed.TotalMilliseconds / duration, 3);
            var next = new Pt((int)(start.X + (to.X - start.X) * t), (int)(start.Y + (to.Y - start.Y) * t));
            Avoid?.Invoke(next);
            Place(next);
            await Task.Delay(12, ct);
        }
        Place(to);
        await Task.Delay(20, ct);
        Avoid?.Invoke(to);
        Place(to);
    }
    internal async Task Click(Target target, ControlRef control, CancellationToken ct, Pt? verifiedPoint = null,
        Action? attempted = null, Action? validate = null, Action? retrying = null)
    {
        // Reacquire the same live element. Never replay a dispatched operation,
        // even if its provider throws after entering Invoke or SetFocus.
        int dispatched = 0;
        for (int attempt = 0; ; attempt++)
        {
            target.Guard(ct);
            Avoid?.Invoke(verifiedPoint ?? control.Rect.Center);
            var p = verifiedPoint ?? await ControlReader.Locate(target, control, ct);
            if (verifiedPoint == null && last != p) await Move(p, Bounds(target.Handle), ct);
            try
            {
                if (!(control.Menu?.Hit(target, p) ?? Hit(target.Handle, p))) throw new MovedPointException();
                Pulse.Visibility = Visibility.Visible;
                await DispatchOnce(target, commit =>
                {
                    validate?.Invoke();
                    Desktop.ActAt(target, control, p, () =>
                    {
                        commit();
                        Interlocked.Exchange(ref dispatched, 1);
                        attempted?.Invoke();
                    }, ct);
                }, TimeSpan.FromSeconds(3), ct);
                break;
            }
            catch (MovedPointException) when (Volatile.Read(ref dispatched) == 0 && attempt < 4 && control.Menu == null)
            {
                verifiedPoint = null;
                retrying?.Invoke();
                await Task.Delay(80 << attempt, ct);
            }
            catch (System.Windows.Automation.ElementNotAvailableException) when (Volatile.Read(ref dispatched) == 0)
            {
                throw new TargetUnavailableException("原控件已被替换，尚未点击。");
            }
            finally { Pulse.Visibility = Visibility.Hidden; }
        }
        await Task.Delay(120, ct);
        if (!control.Editable) return;
        // Focus can lag the visual transition. Only observe it; do not click again.
        var wait = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                await Task.Run(() => Desktop.CheckKeyboard(target, control, ct), ct).WaitAsync(TimeSpan.FromSeconds(3), ct);
                return;
            }
            catch (FocusPendingException) when (wait.ElapsedMilliseconds < 1600) { await Task.Delay(90, ct); }
            catch (TimeoutException) { throw new InvalidOperationException("已尝试聚焦，但核对输入框超时，未输入文字。"); }
        }
    }

    // WaitAsync cannot stop an in-flight UIA call. Timeout and the first side
    // effect compete for the same gate so a late worker cannot click on retry.
    internal static async Task DispatchOnce(Target target, Action<Action> operation, TimeSpan budget, CancellationToken ct)
    {
        int claimed = 0;
        void Commit()
        {
            target.Guard(ct);
            if (Interlocked.CompareExchange(ref claimed, 1, 0) != 0)
                throw new OperationCanceledException();
        }
        try { await Task.Run(() => operation(Commit), ct).WaitAsync(budget, ct); }
        catch (TimeoutException)
        {
            if (Interlocked.CompareExchange(ref claimed, 1, 0) == 0)
                throw new BeforeClickTimeout("点按前校验超时，尚未点击。");
            throw new InvalidOperationException("已向控件发起操作，响应超时，无法确认是否生效。为避免重复，未重试。");
        }
    }
}
