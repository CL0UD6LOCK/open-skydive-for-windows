using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace OpenSkydive;

// Standalone, keyboard-driven visual test. No score, grid lines or feedback
// channel to the controller. A collision ends the trial.
internal sealed class AlignmentSurface : Window
{
    public AlignmentSurface()
    {
        Title = "动态画布 · 对齐测试";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var surface = new Canvas { Width = 720, Height = 420, Background = Brushes.WhiteSmoke, Focusable = true };
        Content = surface;
        surface.Children.Add(new TextBlock { Text = "    方向键控制蓝色标记连续移动，避开灰色区域，移动到橙色标记。", FontSize = 18, Margin = new Thickness(0, 14, 0, 0) });
        Rectangle Draw(int x, int y, int w, int h, Brush brush)
        {
            var rect = new Rectangle { Width = w, Height = h, Fill = brush };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            surface.Children.Add(rect);
            return rect;
        }
        Draw(0, 52, 720, 368, Brushes.White);
        Draw(320, 52, 60, 232, Brushes.DimGray);
        int x = 580, y = 120, dx = 0, dy = 0;
        var marker = Draw(100, 180, 30, 30, Brushes.DarkOrange);
        var cursor = Draw(x, y, 30, 30, Brushes.RoyalBlue);
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(155) };
        clock.Tick += (_, _) =>
        {
            x += dx; y += dy;
            if (x < 0 || x + 30 > 720 || y < 52 || y + 30 > 420 || (x + 30 > 320 && x < 380 && y < 284))
            {
                clock.Stop();
                surface.Background = Brushes.MistyRose;
                return;
            }
            Canvas.SetLeft(cursor, x);
            Canvas.SetTop(cursor, y);
            if (x == 100 && y == 180)
            {
                clock.Stop();
                marker.Visibility = Visibility.Hidden;
                surface.Background = Brushes.Honeydew;
            }
        };
        Activated += (_, _) => surface.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
            (dx, dy) = e.Key switch { Key.Left => (-30, 0), Key.Right => (30, 0), Key.Up => (0, -30), _ => (0, 30) };
            clock.Start();
            e.Handled = true;
        };
        Closed += (_, _) => clock.Stop();
    }
}
