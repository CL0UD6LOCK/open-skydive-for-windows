using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenSkydive;

public partial class MainWindow
{
    // Keep only the last full-resolution capture, outside of the model's chat history.
    Button? captureCard;
    internal BitmapSource? LastCapture => captureCard?.Tag as BitmapSource;

    void AddCaptureCard(BitmapSource pixels)
    {
        captureAt = DateTime.UtcNow;
        if (captureCard != null) Messages.Children.Remove(captureCard);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var thumb = new Image { Source = pixels, Width = 106, Height = 66, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(thumb, BitmapScalingMode.HighQuality);
        row.Children.Add(thumb);
        var label = new StackPanel { Margin = new Thickness(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock
        {
            Text = UiLang.Pick($"桌面截图  ·  {pixels.PixelWidth} × {pixels.PixelHeight}", $"Screenshot  ·  {pixels.PixelWidth} × {pixels.PixelHeight}"),
            FontWeight = FontWeights.SemiBold,
            Foreground = Foreground,
            FontSize = 13
        });
        label.Children.Add(new TextBlock
        {
            Text = UiLang.Pick("查看原图  ↗", "View full size  ↗"),
            Margin = new Thickness(0, 5, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(30, 87, 202))
        });
        row.Children.Add(label);
        captureCard = new Button
        {
            Content = row,
            Tag = pixels,
            Padding = new Thickness(12, 9, 10, 9),
            Margin = new Thickness(0, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Color.FromArgb(223, 255, 255, 255)),
            ToolTip = UiLang.Pick("查看或另存为 PNG", "View or save as PNG")
        };
        System.Windows.Automation.AutomationProperties.SetName(captureCard, UiLang.Pick("查看桌面截图", "View desktop screenshot"));
        captureCard.Click += (_, _) => { if (!Busy) ShowCapture(pixels); };
        Messages.Children.Add(captureCard);
        ThreadView.ScrollToEnd();
    }

    void ShowCapture(BitmapSource pixels)
    {
        var layout = new DockPanel();
        var viewer = new Window
        {
            Owner = this,
            Title = UiLang.Pick($"桌面截图  ·  {pixels.PixelWidth} × {pixels.PixelHeight}", $"Screenshot  ·  {pixels.PixelWidth} × {pixels.PixelHeight}"),
            Width = Math.Min(1080, SystemParameters.WorkArea.Width * .86),
            Height = Math.Min(760, SystemParameters.WorkArea.Height * .85),
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = new SolidColorBrush(Color.FromRgb(26, 30, 39)),
            Content = layout
        };
        var save = new Button
        {
            Content = UiLang.Pick("另存为 PNG…", "Save as PNG…"),
            Padding = new Thickness(14, 6, 14, 6),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12)
        };
        DockPanel.SetDock(save, Dock.Bottom);
        layout.Children.Add(save);
        layout.Children.Add(new Image { Source = pixels, Stretch = Stretch.Uniform });
        viewer.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) viewer.Close(); };
        save.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.SaveFileDialog
            {
                FileName = UiLang.Pick($"桌面截图-{DateTime.Now:yyyyMMdd-HHmmss}.png", $"Desktop-{DateTime.Now:yyyyMMdd-HHmmss}.png"),
                Filter = UiLang.Pick("PNG 图片|*.png","PNG image|*.png"),
                DefaultExt = ".png"
            };
            if (picker.ShowDialog(viewer) != true) return;
            try
            {
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(pixels));
                using var file = picker.OpenFile();
                png.Save(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(viewer, e.Message, UiLang.Pick("未能保存图片", "Could not save image"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        viewer.ShowDialog();
    }
}
