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
    const string MessageGoal = "打开微信，给文件传输助手随便发一个表情包";

    static void CheckMessageParsing()
    {
        var receipt = System.Text.Json.JsonSerializer.Deserialize<MessageReceipt>(
            """{"State":"outgoing","Recipient":"小蓝","Kind":"text","Evidence":"new","SendId":null,"X":null,"Y":null}""");
        if (receipt?.State != "outgoing") throw new Exception("Optional fields broke receipt verification");
        ControlRef Item(string name) => new(2,"ListItem",name,default,null!,false,false);
        var contact = Item("Test") with { State = "Selected" };
        var before = new Snapshot(default, [contact]);
        var after = new Snapshot(default, [contact, Item("You: hello")]);
        var req = new DirectMessage("Test","hello");
        if (!MessageEvidence.NewOutgoing(before,after,req,"hello") ||
            MessageEvidence.NewOutgoing(after,after,req,"hello") ||
            MessageEvidence.NewOutgoing(before,after,req,"ello") ||
            MessageEvidence.NewOutgoing(before,new(default,[contact, Item("Someone: hello")]),req,"hello") ||
            MessageEvidence.NewOutgoing(before,after with { Items = [.. after.Items, Item("发送失败")] }, req,"hello"))
            throw new Exception("Outgoing text evidence confused with history, wrong author, or failed message");
        (string Goal, string To, string Body)[] cases =
        [
            (MessageGoal, "文件传输助手", "一个表情包"),
            ("打开微信，给文件传输助手发个表情包", "文件传输助手", "个表情包"),
            ("给小蓝，随机发送一张贴纸", "小蓝", "一张贴纸"),
            ("向 Alex 随意发一个表情", "Alex", "一个表情"),
            ("给「开发组」随便发个表情包", "开发组", "个表情包"),
            ("给“张随便”发你好", "张随便", "你好"),
            ("给随便发你好", "随便", "你好"),
            ("给小蓝发随便", "小蓝", "随便"),
            ("把你好发给张随便", "张随便", "你好")
        ];
        foreach (var (goal, to, body) in cases)
            if (DirectMessage.Parse(goal) != new DirectMessage(to, body))
                throw new InvalidOperationException("消息解析错误 " + goal);
        if (DirectMessage.Parse("不要给小蓝随便发一个表情包") != null ||
            DirectMessage.Parse("给他随便发一个表情包") != null ||
            DirectMessage.Parse(MessageGoal)!.Matches(new Step("point", Recipient: "文件传输助手随便")))
            throw new InvalidOperationException("收件人限制失效");
        var stamp = DirectMessage.Parse("打开聊天给小蓝发送一个当前的时间戳")!;
        if (stamp.Body("{{timestamp}}", DateTimeOffset.UnixEpoch.AddSeconds(23)) != "23" ||
            DirectMessage.Parse("send an emoji to Alex")?.Kind != "emoji" ||
            !DirectMessage.IsSubmitFollowup("点发送啊") || DirectMessage.IsSubmitFollowup("别发送"))
            throw new InvalidOperationException("时钟、类别或跟进错误");
        var sticker = DirectMessage.Parse(MessageGoal)!;
        if (sticker.CanPick(new Step("point", Text: "emoji") { Purpose = "emoji" }, "") ||
            sticker.CanPick(new Step("click") { Purpose = "sticker" }, "发送"))
            throw new InvalidOperationException("错误选择了普通表情或发送按钮");
    }

    static string MockChatImage(bool toolbar = false, bool popup = false, bool category = false)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            void TextAt(string text, int x, int y, int size) => dc.DrawText(new FormattedText(text,
                System.Globalization.CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), size, Brushes.Black, 1), new Point(x, y));
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 800, 500));
            dc.DrawRectangle(Brushes.AliceBlue, null, new Rect(0, 0, 800, 80));
            TextAt(popup ? "添加的单个表情" : "文件传输助手", 35, 19, 30);
            if (category)
            {
                TextAt("表情符号 Emoji", 38, 125, 24);
                for (var i = 0; i < 6; i++)
                {
                    var x = 85 + 110*i;
                    dc.DrawEllipse(Brushes.Gold, null, new Point(x, 228), 36, 36);
                    dc.DrawEllipse(Brushes.Black, null, new Point(x-11, 218), 4, 4);
                    dc.DrawEllipse(Brushes.Black, null, new Point(x+11, 218), 4, 4);
                    dc.DrawLine(new Pen(Brushes.Black, 3), new Point(x-10, 239), new Point(x+10, 239));
                }
                dc.DrawRectangle(Brushes.LightBlue, null, new Rect(35, 400, 240, 68));
                TextAt("Emoji", 97, 415, 26);
                dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(390, 400, 300, 68));
                TextAt("收藏的贴纸", 475, 415, 26);
            }
            else if (toolbar)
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
                if (!popup) TextAt("表情包   ·   点击贴纸直接发送", 35, 180, 23);
                dc.DrawRoundedRectangle(Brushes.LightYellow, new Pen(Brushes.Orange, 2), new Rect(40, 230, 220, 200), 12, 12);
                dc.DrawEllipse(Brushes.Gold, null, new Point(150, 310), 60, 60);
                dc.DrawEllipse(Brushes.Black, null, new Point(130, 295), 6, 6);
                dc.DrawEllipse(Brushes.Black, null, new Point(170, 295), 6, 6);
                dc.DrawGeometry(null, new Pen(Brushes.Black, 4), Geometry.Parse("M125,325 Q150,357 175,325"));
                if (!popup) TextAt("笑脸贴纸", 105, 382, 22);
                else TextAt("搜索       收藏", 35, 455, 20);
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

    sealed class MessageProbe(bool mismatch) : IPlanner, IMessageReview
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
            if (!mismatch && send && (!snapshot.InPopup || snapshot.PopupRecipient != "文件传输助手"))
                throw new InvalidOperationException("未保留弹窗对应的会话");
            var id = snapshot.Items.Single(c => c.Name == (!mismatch && send ? "笑脸贴纸" : "表情面板")).Id;
            return Task.FromResult(new Plan([new Step("click", id, Chat: send ? "send" : "compose",
                Recipient: mismatch ? "其他会话" : "文件传输助手")], false));
        }
        public Task<MessageReceipt> ReviewMessage(DirectMessage request, string? body, Snapshot? before,
            Snapshot current, bool attempted, ComposerState composer, CancellationToken ct)
        {
            if (attempted || !current.Items.Any(i => i.Name == "本地已发贴纸") || current.Image == null)
                throw new InvalidOperationException("发送后未返回对话窗口核实");
            return Task.FromResult(new MessageReceipt("outgoing", request.To, "sticker", "本地新贴纸"));
        }
    }

    sealed class DraftProbe(bool stale, bool noButton = false) : IPlanner, IMessageReview
    {
        int calls;
        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            var name = calls++ == 0 ? "emoji" : "笑脸贴纸";
            var id = view.Items.Single(c => c.Name == name).Id;
            return Task.FromResult(new Plan([new Step("click", id, Chat: "send", Recipient: "文件传输助手")
                { Purpose = name == "emoji" ? "emoji" : "sticker" }], true));
        }
        public Task<MessageReceipt> ReviewMessage(DirectMessage request, string? body, Snapshot? before,
            Snapshot current, bool attempted, ComposerState composer, CancellationToken ct)
        {
            var send = current.Items.Single(c => c.Name == "发送").Id;
            var draft = new MessageReceipt("draft", request.To, "sticker", "已有草稿", "测试图片", send);
            if (draft.Submit(request, current, null, true) != null ||
                draft.Submit(request, current, "别的草稿", false) != null ||
                (draft with { Recipient = "其他人" }).Submit(request, current, null, false) != null ||
                (draft with { Kind = "emoji" }).Submit(request, current, null, false) != null)
                throw new InvalidOperationException("草稿范围错误");
            return Task.FromResult(noButton ? draft with { SendId = 0 } :
                attempted && !stale ? draft with { State = "outgoing" } : draft);
        }
    }

    sealed class TextMessageProbe : IPlanner, IMessageReview
    {
        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            var field = view.Items.Single(i => i.Editable);
            return Task.FromResult(new Plan([new Step("type", field.Id, "{{timestamp}}", Chat: "compose", Recipient: "小蓝")], false));
        }
        public Task<MessageReceipt> ReviewMessage(DirectMessage request, string? body, Snapshot? before,
            Snapshot current, bool attempted, ComposerState composer, CancellationToken ct)
        {
            if (!attempted || composer != ComposerState.Empty || current.Image != null ||
                !current.Items.Any(c => c.Name == "本地文本回执"))
                throw new InvalidOperationException("原生正文、选中会话或本地回执未通过验证");
            return Task.FromResult(new MessageReceipt("outgoing", request.To, "text", "本地文本回执"));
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
        int opens = 0, sends = 0;
        var window = new Window { Content = panel, Width = 490, Height = 320, Title = "本地模拟会话", WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var popup = new Window { Content = sticker, Width = 280, Height = 160, WindowStyle = WindowStyle.None, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        show.Click += (_, _) => { opens++; popup.Owner = window; popup.Show(); };
        sticker.Click += (_, _) => { sends++; show.Content = "本地已发贴纸"; popup.Close(); };
        window.ContentRendered += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            try
            {
                CheckMessageParsing();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var ct = timeout.Token;
                var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "Demo", window.Title);
                await FocusTest(target, ct);
                var wrong = new Agent(new MessageProbe(true), _ => { }, true);
                try { await wrong.Run(target, MessageGoal, ct); throw new Exception("错误收件人未被拦截"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("收件人「文件传输助手」不一致") &&
                    opens == 0 && sends == 0) { }
                var live = new Agent(new MessageProbe(false), _ => { }, true);
                await live.Run(target, MessageGoal, ct);
                await Task.Delay(200, ct);
                if (opens != 1 || sends != 1 || live.VisualRounds != 3 || live.Count != 2 ||
                    !live.DeliveryVerified || live.ActiveTarget?.Handle != target.Handle)
                    throw new Exception($"opens={opens} sends={sends} frames={live.VisualRounds}");
                panel.Children.Remove(show);
                var emoji = new Button { Content = "emoji", Height = 40 };
                var choose = new Button { Content = "笑脸贴纸", Height = 40 };
                var send = new Button { Content = "发送", Height = 40 };
                int picks = 0, submits = 0, bad = 0;
                emoji.Click += (_, _) => bad++;
                choose.Click += (_, _) => { picks++; choose.Content = "已选择贴纸"; };
                send.Click += (_, _) => { submits++; choose.Content = "本地回执"; };
                panel.Children.Add(emoji);
                panel.Children.Add(choose);
                panel.Children.Add(send);
                foreach (bool stale in new[] { false, true })
                {
                    choose.Content = "笑脸贴纸";
                    await Task.Delay(140, ct);
                    var test = new Agent(new DraftProbe(stale), _ => { });
                    try { await test.Run(target, MessageGoal, ct); }
                    catch (InvalidOperationException ex) when (stale && ex.Message.Contains("未重发")) { }
                    if (test.DeliveryVerified == stale || test.Count != 2 || test.UnsentDraft != null)
                        throw new Exception("发送回执错误");
                }
                if (bad != 0 || picks != 2 || submits != 2) throw new Exception($"emoji={bad} picks={picks} submits={submits}");
                choose.Content = "笑脸贴纸";
                await Task.Delay(100, ct);
                var unsent = new Agent(new DraftProbe(false, noButton: true), _ => { });
                try { await unsent.Run(target, MessageGoal, ct); }
                catch (InvalidOperationException) when (unsent.UnsentDraft != null) { }
                var turns = new List<Turn> { new(MessageGoal, "待发送") };
                var model = new DeepSeek("", turns);
                model.RememberDraft(unsent, turns[0]);
                if (submits != 2 || model.PendingSend("点发送啊")?.Window != target) throw new Exception("跟进未定位草稿");
                turns.Add(new("新任务", "已完成"));
                if (model.PendingSend("点发送啊") != null) throw new Exception("跨任务重复发送");
                panel.Children.Clear();
                var list = new ListBox { Height = 60 };
                list.Items.Add("小蓝");
                list.SelectedIndex = 0;
                var box = new TextBox { Height = 45 };
                var submitText = new Button { Content = "发送", Height = 40 };
                panel.Children.Add(list);
                panel.Children.Add(box);
                panel.Children.Add(submitText);
                string? message = null;
                submitText.Click += (_, _) => { message = box.Text; submitText.Content = "本地文本回执"; box.Clear(); };
                await Task.Delay(140, ct);
                var start = DateTimeOffset.Now.ToUnixTimeSeconds();
                var native = new Agent(new TextMessageProbe(), _ => { });
                await native.Run(target, "给小蓝发送一个当前的时间戳", ct);
                if (!native.DeliveryVerified || !long.TryParse(message, out var time) ||
                    time < start || time > DateTimeOffset.Now.ToUnixTimeSeconds() || native.Count != 2)
                    throw new Exception("未核实本地时钟正文");
                File.WriteAllText("message-test.txt", "ok=True recipientParsing=True direct=True localHits=1 mismatchBlocked=True detailRetry=True separatePopup=True draft=True emojiBlocked=True noReplay=True timestamp=True nativeComposer=True followup=True");
                app.Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText("message-test.txt", ex.Message); app.Shutdown(1); }
        };
        return app.Run(window);
    }
}
