using System.Windows;
using System.Windows.Media;

namespace OpenSkydive;

public partial class Confirmation : Window
{
    internal Confirmation(string target, string action, Native.Pt? point)
    {
        InitializeComponent();
        TargetName.Text = target;
        ActionName.Text = action;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Loaded += (_, _) =>
        {
            if (point is { } p)
            {
                if (wpfBox is { } box)
                {
                    var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    var size = Native.Bounds(handle);
                    int x = box.Center.X - size.Width / 2;
                    int top = p.Y >= box.Center.Y ? box.Top + 4 : box.Bottom - size.Height - 4;
                    Native.SetWindowPos(handle, -1, x, top, 0, 0, 0x11);
                    Reject.Focus();
                    return;
                }
                var area = SystemParameters.WorkArea;
                var y = p.Y / VisualTreeHelper.GetDpi(this).DpiScaleY;
                Top = y >= area.Top + area.Height / 2 ? area.Top + 16 : area.Bottom - ActualHeight - 80;
            }
            Reject.Focus();
        };
    }
    Native.Box? wpfBox;
    internal void PlaceOver(Native.Box bounds)
    {
        wpfBox = bounds;
        ActionName.Text += "\n请用鼠标点击允许，随后将主鼠标留在这个窗口内。";
    }
    void Approve(object sender, RoutedEventArgs e) => DialogResult = true;
    internal bool Ask(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var cancel = ct.Register(() => Dispatcher.InvokeAsync(() => { if (IsVisible) Close(); }));
        var result = ShowDialog();
        ct.ThrowIfCancellationRequested();
        return result == true;
    }
}
