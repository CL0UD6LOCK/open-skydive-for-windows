using System.Numerics;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenSkydive;

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct QueueOptions { public int Size, ThreadType, Apartment; }
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(QueueOptions options, out nint controller);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int key, ref int value, int size);
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICompositorDesktopInterop
    {
        void CreateDesktopWindowTarget(nint window, [MarshalAs(UnmanagedType.Bool)] bool topmost, out nint target);
    }
    HwndSource? layer;
    nint queue;
    Compositor? compositor;
    DesktopWindowTarget? backdrop;
    SpriteVisual? glass;
    CompositionRoundedRectangleGeometry? shape;

    void EnableGlass()
    {
        if (SystemParameters.HighContrast) return;
        try
        {
            // DComp visuals sit above WPF on the same HWND. Give the blur its own
            // non-activating, click-through surface immediately beneath the text.
            layer = new HwndSource(new HwndSourceParameters("OpenSkydive.Glass")
            {
                WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = 0x080000A8,
                UsesPerPixelOpacity = true,
                Width = 1,
                Height = 1
            });
            layer.RootVisual = new System.Windows.Controls.Border { Background = Brushes.Transparent };
            int on = 1;
            if (DwmSetWindowAttribute(layer.Handle, 17, ref on, sizeof(int)) != 0) throw new NotSupportedException();
            if (Windows.System.DispatcherQueue.GetForCurrentThread() == null)
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new QueueOptions { Size = 12, ThreadType = 2, Apartment = 2 }, out queue));
            compositor = new Compositor();
            compositor.As<ICompositorDesktopInterop>().CreateDesktopWindowTarget(layer.Handle, false, out var raw);
            try { backdrop = DesktopWindowTarget.FromAbi(raw); }
            finally { Marshal.Release(raw); }
            glass = compositor.CreateSpriteVisual();
            glass.Brush = compositor.CreateHostBackdropBrush();
            shape = compositor.CreateRoundedRectangleGeometry();
            glass.Clip = compositor.CreateGeometricClip(shape);
            backdrop.Root = glass;
            Frost.Background = new SolidColorBrush(Color.FromArgb(104, 231, 244, 255));
            // SizeToContent raises WPF SizeChanged before the HWND has its new
            // bounds. Read the native rectangle only once Windows applies the size.
            HwndSource.FromHwnd(hwnd).AddHook(GlassWindowMessage);
            LocationChanged += (_, _) => ClipGlass();
            IsVisibleChanged += (_, _) => ClipGlass();
            StateChanged += (_, _) => ClipGlass();
            ContentRendered += (_, _) => ClipGlass();
            Loaded += (_, _) => ClipGlass();
            DpiChanged += (_, _) => Dispatcher.InvokeAsync(ClipGlass);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException or EntryPointNotFoundException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        Closed += (_, _) =>
        {
            backdrop?.Dispose();
            layer?.Dispose();
            glass?.Dispose();
            shape?.Dispose();
            compositor?.Dispose();
            if (queue != 0) Marshal.Release(queue);
        };
    }
    nint GlassWindowMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_SIZE = 0x0005, SIZE_MINIMIZED = 1;
        if (message == WM_SIZE && wParam != SIZE_MINIMIZED) ClipGlass();
        return 0;
    }
    void ClipGlass()
    {
        if (glass == null || shape == null || layer == null || layer.IsDisposed) return;
        if (!IsVisible || WindowState == WindowState.Minimized || !Native.GetWindowRect(hwnd, out var rect))
        {
            Native.SetWindowPos(layer.Handle, 0, 0, 0, 0, 0, 0x97);
            return;
        }
        Native.SetWindowPos(layer.Handle, hwnd, rect.Left, rect.Top, rect.Width, rect.Height, 0x50);
        var scale = (float)VisualTreeHelper.GetDpi(this).DpiScaleX;
        shape.Size = glass.Size = new Vector2(rect.Width, rect.Height);
        shape.CornerRadius = new Vector2(34 * scale);
    }
    void Lens_Move(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(Pane);
        if (Pane.ActualWidth <= 0 || Pane.ActualHeight <= 0) return;
        Glint.Center = Glint.GradientOrigin = new Point(point.X / Pane.ActualWidth, point.Y / Pane.ActualHeight * .32);
    }
    void Lens_Leave(object sender, MouseEventArgs e) => Glint.Center = Glint.GradientOrigin = new Point(.23, 0);
    void More_Click(object sender, RoutedEventArgs e)
    {
        Tools.Visibility = Tools.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        Goal.Focus();
    }
}
