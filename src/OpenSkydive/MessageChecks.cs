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
        CheckSubmitChoices();
        var receipt = System.Text.Json.JsonSerializer.Deserialize<MessageReceipt>(
            """{"State":"outgoing","Recipient":"小蓝","Kind":"text","Evidence":"new","SendId":null,"X":null,"Y":null}""");
        if (receipt?.State != "outgoing") throw new Exception("Optional fields broke receipt verification");
        var numeric = System.Text.Json.JsonSerializer.Deserialize<MessageReceipt>(
            """{"State":"draft","Recipient":"A","Kind":"text","Draft":1798609138123456789}""");
        if (numeric?.Draft != "1798609138123456789" || !DirectMessage.IsSubmitFollowup("继续发送"))
            throw new Exception("Numeric draft or continue intent lost");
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

    // The API sees a generated fixture only. No contact or desktop is accessed.
    internal static int ReviewSyntheticMessage()
    {
        const string report = "message-review-live.txt";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var request = new DirectMessage("文件传输助手", "一个当前的时间戳");
            const string text = "1798609138";
            var model = Live();
            var window = new Box(0, 0, 800, 500);
            var draft = new Snapshot(window, [], MockChatImage(toolbar:true, draft:text));
            var receipt = model.ReviewMessage(request, text, new Snapshot(window, []), draft,
                false, ComposerState.Matches, timeout.Token).GetAwaiter().GetResult().Ground(request, ComposerState.Matches, text);
            // Exercise the production resolver, including local text detection
            // relative to the composer, before evaluating the final landing.
            var send = receipt.ResolveSubmit(request, draft, text, false, null, ComposerState.Matches,
                new Pt(315,390), timeout.Token).GetAwaiter().GetResult();
            if (send == null || send.Op == "point" && !new Box(658,426,789,490).Contains(WindowImage.PointFor(window, send)))
                throw new Exception($"No valid submit action. state={receipt.State} kind={receipt.Kind} action={send?.Op} x={send?.X} y={send?.Y}");
            var sent = new Snapshot(window, [], MockChatImage(toolbar:true, sent:text));
            var result = model.ReviewMessage(request, text, draft, sent, true, ComposerState.Empty, timeout.Token)
                .GetAwaiter().GetResult().Ground(request, ComposerState.Empty, text);
            if (!result.Matches(request) || result.State != "outgoing" || result.Submit(request, sent, text, true) != null)
                throw new Exception($"Invalid result. state={result.State}, kind={result.Kind}");
            var shortRequest = new DirectMessage(request.To, "到了");
            var painted = new Snapshot(window, [], MockChatImage(toolbar:true, draft:shortRequest.Content));
            var visual = model.ReviewMessage(shortRequest, shortRequest.Content, new Snapshot(window, []), painted,
                false, ComposerState.Unavailable, timeout.Token).GetAwaiter().GetResult()
                .Ground(shortRequest, ComposerState.Unavailable, shortRequest.Content);
            if (!visual.Matches(shortRequest) || visual.State != "draft" || visual.Draft != shortRequest.Content)
                throw new Exception("Short visual draft was not read correctly");
            var point = visual.ResolveSubmit(shortRequest, painted, shortRequest.Content, false, null,
                ComposerState.Unavailable, new Pt(315, 390), timeout.Token).GetAwaiter().GetResult();
            if (point == null || !new Box(658,426,789,490).Contains(WindowImage.PointFor(window, point)))
                throw new Exception("No verified visual submit for short draft");
            File.WriteAllText(report, $"ok=True draft={send.Op} key={send.Key} x={send.X} y={send.Y} outgoing=True shortVisual=True desktopActions=0");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(report, ex.Message); return 1; }
    }

    static string MockChatImage(bool toolbar = false, bool popup = false, bool category = false,
        string? draft = null, string? sent = null, BitmapSource? thumbnail = null, int size = 84, int hiddenRows=0)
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
                if (draft != null || sent != null)
                {
                    if (thumbnail != null)
                    {
                        if (hiddenRows>0) dc.PushClip(new RectangleGeometry(new Rect(40,380,size,120)));
                        dc.DrawImage(thumbnail, new Rect(40,380-hiddenRows,size,Math.Round(size*thumbnail.PixelHeight/(double)thumbnail.PixelWidth)));
                        if (hiddenRows>0) dc.Pop();
                    }
                    dc.DrawRoundedRectangle(Brushes.LightGray, null, new Rect(658, 426, 131, 64), 6, 6);
                    TextAt("发送(S)", 688, 445, 20);
                    if (draft != null) TextAt(draft, 32, 378, 20);
                    if (sent != null)
                    {
                        dc.DrawRoundedRectangle(Brushes.LightGreen, null, new Rect(547, 228, 222, 61), 7, 7);
                        TextAt("我：" + sent, 563, 243, 22);
                    }
                }
                else TextAt("发送", 695, 445, 20);
            }
            else
            {
                if (!popup) TextAt("表情包   ·   点击贴纸直接发送", 35, 180, 23);
                dc.DrawRoundedRectangle(Brushes.LightYellow, new Pen(Brushes.Orange, 2), new Rect(40, 230, 220, 200), 12, 12);
                // The sticker fixture needs custom artwork. The old plain yellow
                // emoji contradicted the request. The Emoji tab remains a negative test.
                var outline = new Pen(Brushes.MidnightBlue, 4) { LineJoin = PenLineJoin.Round };
                dc.DrawGeometry(Brushes.LightSkyBlue, outline, Geometry.Parse(
                    "M88,284 L82,244 L126,265 Q150,258 174,265 L218,244 L212,284 C254,396 46,396 88,284 Z"));
                dc.DrawEllipse(Brushes.Pink, null, new Point(112, 317), 10, 5);
                dc.DrawEllipse(Brushes.Pink, null, new Point(188, 317), 10, 5);
                dc.DrawEllipse(Brushes.Black, null, new Point(130, 295), 6, 6);
                dc.DrawEllipse(Brushes.Black, null, new Point(170, 295), 6, 6);
                dc.DrawGeometry(null, new Pen(Brushes.Black, 4), Geometry.Parse("M125,325 Q150,357 175,325"));
                TextAt("收到啦！", 102, 375, 26);
                if (popup) TextAt("搜索       收藏", 35, 455, 20);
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

    sealed class TextMessageProbe(bool visual, bool missSearch, string text, bool missNotes = false) : IPlanner, IMessageReview
    {
        internal int Points;
        int attempts;

        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (visual && view.Image == null) return Task.FromResult(new Plan([], false, NeedVision: true));
            // Simulate a first visual estimate landing in search. A fresh observation
            // gives the planner a corrected point without using application-specific IDs.
            var first = attempts++ == 0;
            var field = view.Items.Single(i => i.Editable &&
                (missSearch && first ? i.SearchField : missNotes && first ? i.Name == "备忘" :
                    i.Name == "消息输入框" || i.Role == "Document"));
            if (!visual)
                return Task.FromResult(new Plan([new Step("type", field.Id, text, Chat: "compose", Recipient: "小蓝")], false));
            Points++;
            var p = field.Rect.Center;
            var step = new Step("point", Text: "消息输入框", Chat: "compose", Recipient: "小蓝",
                X: (p.X - view.Bounds.Left) * 1000 / view.Bounds.Width,
                Y: (p.Y - view.Bounds.Top) * 1000 / view.Bounds.Height) { Purpose = "body", Expected = text };
            return Task.FromResult(new Plan([step], false));
        }
        public Task<MessageReceipt> ReviewMessage(DirectMessage request, string? body, Snapshot? before,
            Snapshot current, bool attempted, ComposerState composer, CancellationToken ct)
        {
            if (!attempted || composer != ComposerState.Empty || !visual && current.Image != null ||
                !current.Items.Any(c => c.Name == "本地文本回执"))
                throw new InvalidOperationException("正文、选中会话或本地回执未通过验证");
            return Task.FromResult(new MessageReceipt("outgoing", request.To, "text", "本地文本回执"));
        }
    }

    static async Task CheckTextComposer(StackPanel panel, Target target, CancellationToken ct)
    {
        panel.Children.Clear();
        var search = new TextBox { Text = "原有关键词", Height = 34 };
        System.Windows.Automation.AutomationProperties.SetName(search, "搜索");
        var list = new ListBox { Height = 60 };
        list.Items.Add("小蓝");
        list.SelectedIndex = 0;
        var box = new TextBox { Height = 45 };
        System.Windows.Automation.AutomationProperties.SetName(box, "消息输入框");
        var notes = new TextBox { Text = "别处的草稿", Height = 34 };
        System.Windows.Automation.AutomationProperties.SetName(notes, "备忘");
        var submit = new Button { Content = "发送", Height = 40 };
        panel.Children.Add(search);
        panel.Children.Add(list);
        panel.Children.Add(box);
        panel.Children.Add(submit);

        var sent = new List<string>();
        bool otherEdited = false, editedBeforeSubmit = false, stale = false;
        search.TextChanged += (_, _) => otherEdited = true;
        notes.TextChanged += (_, _) => otherEdited = true;
        box.TextChanged += (_, _) => { if (sent.Count == 0) editedBeforeSubmit = true; };
        submit.Click += (_, _) =>
        {
            sent.Add(box.Text);
            if (stale) return; // No UI acknowledgement. A second click would send twice.
            submit.Content = "本地文本回执";
            box.Clear();
            box.Focus();
        };

        async Task Run(bool visual, string initial, bool same = false, bool withNotes = false,
            bool missSearch = false, bool noReceipt = false, bool missNotes = false)
        {
            sent.Clear();
            stale = noReceipt;
            submit.Content = "发送";
            box.Text = initial;
            editedBeforeSubmit = false;
            if (withNotes) { panel.Children.Add(notes); notes.Focus(); }
            else search.Focus();
            await Task.Delay(140, ct);
            var goal = same ? $"给小蓝发送“{initial}”" : "给小蓝发送一个当前的时间戳";
            var probe = new TextMessageProbe(visual, missSearch, same ? initial : "{{timestamp}}", missNotes);
            var agent = new Agent(probe, _ => { }, visual);
            var start = DateTimeOffset.Now.ToUnixTimeSeconds();
            var scenario = $"visual={visual} initial={initial} missSearch={missSearch} stale={stale}";
            bool stopped = false;
            try { await agent.Run(target, goal, ct); }
            catch (InvalidOperationException ex) when (stale && ex.Message.Contains("未重发")) { stopped = true; }
            catch (Exception ex) { throw new Exception($"{scenario}: {ex.Message}", ex); }
            if (withNotes) panel.Children.Remove(notes);
            if (otherEdited || visual && probe.Points == 0 || stopped != stale ||
                agent.DeliveryVerified == stopped || sent.Count != 1)
                throw new Exception($"输入区或发送状态错误 {scenario}, submits={sent.Count}, points={probe.Points}");
            if (same && editedBeforeSubmit)
                throw new Exception($"已有正文被重写 {scenario}");
            if (same ? sent[0] != initial : !long.TryParse(sent[0], out var time) ||
                time < start || time > DateTimeOffset.Now.ToUnixTimeSeconds())
                throw new Exception($"发送正文错误 {scenario}");
            if (stale && (agent.UnsentDraft != null || box.Text != sent[0]))
                throw new Exception($"回执不确定时错误地改动或保留了可重发操作 {scenario}");
            if (!visual && !stale && initial.Length == 0 && agent.Count != 2)
                throw new Exception("原生正文输入未沿用两步路径");
        }

        foreach (bool visual in new[] { false, true })
        {
            await Run(visual, "");
            await Run(visual, "🙂");
            await Run(visual, "原样发送", same: true);
            await Run(visual, "未完成的文字🙂", withNotes: true);
            await Run(visual, "", noReceipt: true);
        }
        await Run(true, "", missSearch: true);
        await Run(false, "🙂", withNotes: true, missNotes: true);
        await Run(true, "🙂", withNotes: true, missNotes: true);

        // The title/selection can change as a result of the focus click.
        sent.Clear();
        submit.Content = "发送";
        search.Focus();
        box.Text = "其他会话的草稿";
        list.Items.Add("小青");
        void Switch(object s, RoutedEventArgs _) => list.SelectedIndex = 1;
        box.GotFocus += Switch;
        await Task.Delay(120, ct);
        try
        {
            await new Agent(new TextMessageProbe(false, false, "正文"), _ => { }).Run(target, "给小蓝发送“正文”", ct);
            throw new Exception("未检测到收件人切换");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("会话")) { }
        if (box.Text != "其他会话的草稿" || list.SelectedIndex != 1 || sent.Count != 0) throw new Exception("编辑了其他会话");
        box.GotFocus -= Switch;
        list.SelectedIndex = 0;
        box.Text = "🙂";
        var pick = new Button { Content = "图片贴纸", Height = 30 };
        panel.Children.Insert(panel.Children.IndexOf(submit), pick);
        int picks = 0;
        pick.Click += (_, _) => { picks++; box.AppendText("[图片]"); pick.Content = "图片已插入"; };
        await Task.Delay(120, ct);
        var picker = new Agent(new StickerProbe(), _ => { });
        await picker.Run(target, "给小蓝发个表情包", ct);
        if (!picker.DeliveryVerified || picks != 1 || sent is not ["[图片]"]) throw new Exception("旧表情混入贴纸或重复发送");

        panel.Children.Remove(pick);
        int index = panel.Children.IndexOf(box);
        panel.Children.Remove(box);
        var rich = new RichTextBox { Height = 52 };
        panel.Children.Insert(index, rich);
        System.Windows.Documents.TextRange Document() => new(rich.Document.ContentStart, rich.Document.ContentEnd);
        var received = new List<string>();
        panel.Children.Remove(submit);
        var richSubmit = new Button { Content = "发送", Height = 40 };
        panel.Children.Add(richSubmit);
        richSubmit.Click += (_, _) =>
        {
            received.Add(Document().Text.TrimEnd('\r', '\n'));
            rich.Document.Blocks.Clear();
            richSubmit.Content = "本地文本回执";
            rich.Focus();
        };
        foreach (var initial in new[] { "", "🙂" })
        {
            Document().Text = initial;
            search.Focus();
            richSubmit.Content = "发送";
            await Task.Delay(120, ct);
            var agent = new Agent(new TextMessageProbe(false, false, "新正文"), _ => { });
            try { await agent.Run(target, "给小蓝发送“新正文”", ct); }
            catch (Exception ex) { throw new Exception($"rich text case {received.Count} editor length {Document().Text.Length}", ex); }
            if (!agent.DeliveryVerified) throw new Exception("富文本消息未核实");
        }
        if (received is not ["新正文","新正文"]) throw new Exception("富文本草稿或空行混入正文");
    }

    enum TextReviewCase { UnknownThenPartial, WrongRecipient, MisreadTimestamp, Enter, CtrlEnter, NoButton, StaleId, KeyAndButton }

    // A conversation header without a UIA selection forces review of the draft.
    // The first two observations see exactly the same editor and Send button.
    sealed class ReceiptRecoveryProbe(TextReviewCase scenario) : IPlanner, IMessageReview
    {
        internal int Plans, DraftReviews, OutgoingReviews;
        internal string? ExpectedBody;

        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (++Plans != 1) throw new Exception("回执不明时重复规划输入");
            var box = view.Items.Single(c => c.Editable && c.Focused);
            return Task.FromResult(new Plan([new Step("type", box.Id, "{{timestamp}}",
                Chat: "compose", Recipient: "小蓝")], false));
        }

        public Task<MessageReceipt> ReviewMessage(DirectMessage request, string? body, Snapshot? before,
            Snapshot current, bool attempted, ComposerState composer, CancellationToken ct)
        {
            if (before == null || !before.Items.Any(c => c.Name == "小蓝") ||
                !current.Items.Any(c => c.Name == "小蓝") || MessageEvidence.Selected(current, request) != null ||
                body == null || (ExpectedBody ??= body) != body)
                throw new Exception("回执检查丢失目标会话或已输入正文");
            if (attempted)
            {
                OutgoingReviews++;
                if (composer != ComposerState.Empty || !current.Items.Any(c => c.Name == "本地文本回执"))
                    throw new Exception("未出现本地文本回执");
                return Task.FromResult(new MessageReceipt("outgoing", request.To, "text", "本地文本回执"));
            }
            if (composer != ComposerState.Matches) throw new Exception("回执复查时正文已变化");
            DraftReviews++;
            int? send = current.Items.SingleOrDefault(MessageReceipt.SendButton)?.Id;
            if (DraftReviews > 1 && current.ReviewHint == null) throw new Exception("缺少重新决策的反馈");
            return Task.FromResult(scenario switch
            {
                TextReviewCase.StaleId => new MessageReceipt("draft", request.To, "text", "verified", body, SendId: 700),
                TextReviewCase.KeyAndButton => new MessageReceipt("draft", request.To, "text", "verified", body, SendId: 0, Key: "enter"),
                TextReviewCase.Enter or TextReviewCase.CtrlEnter =>
                    new MessageReceipt("draft", request.To, "text", "", Key: scenario == TextReviewCase.Enter ? "enter" : "ctrl+enter"),
                TextReviewCase.NoButton when DraftReviews == 1 =>
                    new MessageReceipt("draft", request.To, "text", "", SendId: -2),
                TextReviewCase.NoButton => new MessageReceipt("draft", request.To, "text", "", Key: "enter"),
                TextReviewCase.UnknownThenPartial when DraftReviews == 1 =>
                    new MessageReceipt("unknown", "", "text", ""),
                TextReviewCase.UnknownThenPartial =>
                    new MessageReceipt("draft", request.To, "text", "", SendId: send),
                TextReviewCase.WrongRecipient =>
                    new MessageReceipt("draft", "小青", "text", "另一会话", body, send),
                _ => new MessageReceipt("draft", request.To, "text", "时间戳草稿", "1234567890", send)
            });
        }
    }

    static async Task CheckDraftAim(CancellationToken ct)
    {
        if (Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages.Any(l => l.LanguageTag.StartsWith("zh")))
        {
            var sample = new Snapshot(new Box(0, 0, 800, 500), [], MockChatImage(toolbar:true, draft:"1798609138"));
            var req = new DirectMessage("文件传输助手", "一个当前的时间戳");
            var proposal = new MessageReceipt("draft", req.To, "text", "local", "1798609138", X:904, Y:833, SendLabel:"发送");
            var aim = await LabelAim.Resolve(sample, proposal.Submit(req, sample, "1798609138", false)!, ct);
            if (!new Box(658,426,789,490).Contains(WindowImage.PointFor(sample.Bounds, aim)))
                throw new Exception($"发送按钮文字未校正落点 {aim.X} {aim.Y}");
        }
    }

    static async Task CheckReceiptRecovery(StackPanel panel, Target target, CancellationToken ct, bool quick = false)
    {
        panel.Children.Clear();
        panel.Children.Add(new Button { Content = "小蓝", Height = 40, Focusable = false });
        var box = new TextBox { Height = 45 };
        System.Windows.Automation.AutomationProperties.SetName(box, "消息输入框");
        var submit = new Button { Content = "发送", Height = 40 };
        panel.Children.Add(box);
        panel.Children.Add(submit);
        var sent = new List<string>();
        int edits = 0;
        box.TextChanged += (_, e) =>
        {
            if (sent.Count == 0) edits += e.Changes.Sum(c => c.AddedLength + c.RemovedLength);
        };
        submit.Click += (_, _) =>
        {
            sent.Add(box.Text);
            box.Clear();
            submit.Content = "本地文本回执";
        };
        foreach (var scenario in Enum.GetValues<TextReviewCase>())
        {
            if (quick && scenario is not (TextReviewCase.StaleId or TextReviewCase.KeyAndButton or TextReviewCase.WrongRecipient)) continue;
            box.Clear();
            sent.Clear();
            edits = 0;
            bool keyboard = scenario is TextReviewCase.Enter or TextReviewCase.CtrlEnter or TextReviewCase.NoButton;
            submit.Content = keyboard ? "等待键盘提交" : "发送(S)";
            void KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
            {
                if (e.Key != System.Windows.Input.Key.Enter) return;
                if (!keyboard || (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control) !=
                    (scenario == TextReviewCase.CtrlEnter)) throw new Exception("错误按键");
                e.Handled = true;
                sent.Add(box.Text);
                box.Clear();
                submit.Content = "本地文本回执";
            }
            box.PreviewKeyDown += KeyDown;
            box.Focus();
            await Task.Delay(140, ct);
            var start = DateTimeOffset.Now.ToUnixTimeSeconds();
            var probe = new ReceiptRecoveryProbe(scenario);
            var agent = new Agent(probe, _ => { });
            bool wrong = scenario == TextReviewCase.WrongRecipient;
            try { await agent.Run(target, "给小蓝发送一个当前的时间戳", ct); }
            catch (InvalidOperationException) when (wrong && probe.DraftReviews > 0) { }
            catch (Exception ex) { throw new Exception($"回执复查 {scenario}", ex); }
            finally { box.PreviewKeyDown -= KeyDown; }
            if (probe.Plans != 1 || probe.DraftReviews < (scenario == TextReviewCase.UnknownThenPartial ? 2 : 1) ||
                !long.TryParse(probe.ExpectedBody, out var time) || time < start ||
                time > DateTimeOffset.Now.ToUnixTimeSeconds() || edits != probe.ExpectedBody!.Length ||
                agent.DeliveryVerified == wrong || sent.Count != (wrong ? 0 : 1) ||
                probe.OutgoingReviews != sent.Count || (wrong ? box.Text : sent[0]) != probe.ExpectedBody)
                throw new Exception($"回执复查 {scenario} edits={edits} drafts={probe.DraftReviews} submits={sent.Count} outgoing={probe.OutgoingReviews}");
        }
    }

    // The planner skips the preparation step on purpose.
    sealed class StickerProbe : IPlanner, IMessageReview
    {
        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct) =>
            Task.FromResult(new Plan([new Step("click", view.Items.Single(i => i.Name == "图片贴纸").Id,
                Chat: "send", Recipient: "小蓝") { Purpose = "sticker" }], false));

        public Task<MessageReceipt> ReviewMessage(DirectMessage request, string? body, Snapshot? before, Snapshot current,
            bool attempted, ComposerState composer, CancellationToken ct) =>
            Task.FromResult(attempted && current.Items.Any(x => x.Name == "本地文本回执")
                ? new MessageReceipt("outgoing", "小蓝", "sticker", "新贴纸")
                : new MessageReceipt("draft", "小蓝", "sticker", "图片草稿", "[图片]", current.Items.Single(x => x.Name == "发送").Id));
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
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(85));
                var ct = timeout.Token;
                await CheckDraftAim(ct);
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
                await CheckTextComposer(panel, target, ct);
                await CheckReceiptRecovery(panel, target, ct);
                File.WriteAllText("message-test.txt", "ok=True recipientParsing=True direct=True localHits=1 mismatchBlocked=True detailRetry=True separatePopup=True draft=True emojiBlocked=True noReplay=True timestamp=True nativeComposer=True followup=True visualComposer=True searchUntouched=True replaceTargetOnly=True reuseMatchingBody=True notesUntouched=True recipientSwitch=True mediaDraft=True richText=True reviewSameDraft=True reviewWrongRecipientBlocked=True reviewClockReadback=True");
                app.Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText("message-test.txt", ex.ToString()); app.Shutdown(1); }
        };
        return app.Run(window);
    }
}
