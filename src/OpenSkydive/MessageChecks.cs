using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    const string MessageGoal = "打开微信，给文件传输助手发个表情包";

    static string MockChatImage(bool toolbar = false)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            void TextAt(string text, int x, int y, int size) => dc.DrawText(new FormattedText(text,
                System.Globalization.CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), size, Brushes.Black, 1), new Point(x, y));
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 800, 500));
            dc.DrawRectangle(Brushes.AliceBlue, null, new Rect(0, 0, 800, 80));
            TextAt("文件传输助手", 35, 19, 30);
            if (toolbar)
            {
                var line = new Pen(Brushes.DimGray, 2);
                dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 310, 800, 190));
                dc.DrawEllipse(null, line, new Point(228, 345), 14, 14);
                dc.DrawEllipse(Brushes.DimGray, null, new Point(223, 341), 2, 2);
                dc.DrawEllipse(Brushes.DimGray, null, new Point(233, 341), 2, 2);
                dc.DrawGeometry(null, line, Geometry.Parse("M221,348 Q228,357 235,348"));
                dc.DrawGeometry(null, line, Geometry.Parse("M265,355 L265,334 L274,334 L278,338 L291,338 L291,355 Z"));
                TextAt("发送", 695, 445, 20);
            }
            else
            {
                TextAt("表情包   ·   点击贴纸直接发送", 35, 180, 23);
                dc.DrawRoundedRectangle(Brushes.LightYellow, new Pen(Brushes.Orange, 2), new Rect(40, 230, 220, 200), 12, 12);
                dc.DrawEllipse(Brushes.Gold, null, new Point(150, 310), 60, 60);
                dc.DrawEllipse(Brushes.Black, null, new Point(130, 295), 6, 6);
                dc.DrawEllipse(Brushes.Black, null, new Point(170, 295), 6, 6);
                dc.DrawGeometry(null, new Pen(Brushes.Black, 4), Geometry.Parse("M125,325 Q150,357 175,325"));
                TextAt("笑脸贴纸", 105, 382, 22);
            }
        }
        var bmp = new RenderTargetBitmap(800, 500, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var data = new MemoryStream();
        encoder.Save(data);
        return Convert.ToBase64String(data.ToArray());
    }

    sealed class MessageProbe(bool mismatch) : IPlanner
    {
        string? first;
        internal int Calls;
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            Calls++;
            if (!mismatch && Calls < 3)
            {
                if (Calls == 2) first = snapshot.Image ?? throw new InvalidOperationException("未附图");
                return Task.FromResult(new Plan([], false, NeedVision: true));
            }
            if (!mismatch && Calls == 3 && (snapshot.Image == null || snapshot.Image == first))
                throw new InvalidOperationException("没有重新获取高清画面");
            bool send = mismatch || Calls == 4;
            var id = snapshot.Items.Single(c => c.Name == (send ? "笑脸贴纸" : "表情面板")).Id;
            return Task.FromResult(new Plan([new Step("click", id, Chat: send ? "send" : "compose",
                Recipient: mismatch ? "其他会话" : "文件传输助手")], false));
        }
    }

    // Buttons change only local test counters. Nothing is sent to a contact.
    internal static int MessageTest(Application app)
    {
        var panel = new StackPanel();
        var header = new TextBlock { Text = "文件传输助手", FontSize = 24, Margin = new Thickness(20) };
        var show = new Button { Content = "表情面板", Height = 65 };
        var sticker = new Button { Content = "笑脸贴纸", Height = 65 };
        panel.Children.Add(header);
        panel.Children.Add(show);
        panel.Children.Add(sticker);
        int opens = 0, sends = 0, prompts = 0;
        show.Click += (_, _) => { opens++; show.Visibility = Visibility.Collapsed; };
        sticker.Click += (_, _) => sends++;
        var window = new Window { Content = panel, Width = 490, Height = 320, Title = "本地模拟会话", WindowStartupLocation = WindowStartupLocation.CenterScreen };
        window.ContentRendered += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var ct = timeout.Token;
                var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "Demo", window.Title);
                await FocusTest(target, ct);
                bool Reject(string _, Pt? p, CancellationToken token) { prompts++; return false; }
                var wrong = new Agent(new MessageProbe(true), _ => { }, Reject, true);
                try { await wrong.Run(target, MessageGoal, ct); throw new Exception("错误收件人未被拦截"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("收件人不一致") && sends == 0) { }
                var live = new Agent(new MessageProbe(false), _ => { }, Reject, true);
                await live.Run(target, MessageGoal, ct);
                await Task.Delay(200, ct);
                if (opens != 1 || sends != 1 || prompts != 0 || live.VisualRounds != 2 || live.Count != 2)
                    throw new Exception($"opens={opens} sends={sends} prompts={prompts} frames={live.VisualRounds}");
                File.WriteAllText("message-test.txt", "ok=True prompts=0 localHits=1 mismatchBlocked=True detailRetry=True");
                app.Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText("message-test.txt", ex.Message); app.Shutdown(1); }
        };
        return app.Run(window);
    }
}
