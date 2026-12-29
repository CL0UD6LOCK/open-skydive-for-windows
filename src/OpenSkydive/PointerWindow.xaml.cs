using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static OpenSkydive.Native;

namespace OpenSkydive;

public partial class PointerWindow : Window
{
    nint handle;
    Pt? last;
    public PointerWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => { handle = new WindowInteropHelper(this).Handle; Overlay(handle); };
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
        var start = last ?? new Pt(bounds.Left + Math.Min(70, bounds.Width / 4), bounds.Top + 60);
        var duration = Math.Clamp(60 + double.Hypot(to.X - start.X, to.Y - start.Y) * 0.12, 85, 215);
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < duration)
        {
            ct.ThrowIfCancellationRequested();
            double t = 1 - Math.Pow(1 - clock.Elapsed.TotalMilliseconds / duration, 3);
            Place(new((int)(start.X + (to.X - start.X) * t), (int)(start.Y + (to.Y - start.Y) * t)));
            await Task.Delay(12, ct);
        }
        Place(to);
        await Task.Delay(20, ct);
        Place(to);
    }
    internal async Task Click(Target target, ControlRef control, CancellationToken ct, Pt? verifiedPoint = null, Action? attempted = null)
    {
        var p = verifiedPoint ?? control.Rect.Center;
        target.Guard(ct);
        if (!(control.Menu?.Hit(target, p) ?? Hit(target.Handle, p)))
            throw new TargetUnavailableException("落点被其他窗口遮挡，已停止。");
        Pulse.Visibility = Visibility.Visible;
        try
        {
            await DispatchOnce(target, commit => Desktop.ActAt(target, control, p, () => { commit(); attempted?.Invoke(); }, ct), TimeSpan.FromSeconds(3), ct);
            await Task.Delay(120, ct);
            if (control.Editable)
            {
                try { await Task.Run(() => Desktop.CheckKeyboard(target, control, ct), ct).WaitAsync(TimeSpan.FromSeconds(3), ct); }
                catch (TimeoutException) { throw new InvalidOperationException("已尝试聚焦，但核对输入框超时，未输入文字。"); }
            }
        }
        finally { Pulse.Visibility = Visibility.Hidden; }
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
