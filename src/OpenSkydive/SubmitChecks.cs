using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Only resolve a proposal. Never dispatch an input or touch a real chat.
    private static void CheckSubmitChoices()
    {
        const string body = "到了";
        var request = new DirectMessage("小蓝", body);
        var draft = new MessageReceipt("draft", request.To, "text", "Verified draft", body);
        var send = new ControlRef(7, "Button", "发送(S)", new(760, 480, 860, 520), null!, false, false);
        var other = send with { Id = 9, Role = "SplitButton", Name = "Send", Rect = new(600, 480, 700, 520) };
        var unrelated = send with { Id = 4, Name = "取消", Rect = new(300, 480, 400, 520) };
        var native = new Snapshot(new(100, 50, 900, 550), [unrelated, send]);
        var visible = new VisualButton(send.Name, send.Rect);
        var painted = native with { Items = [], Image = "fixture", Buttons = [visible] };
        var multiple = native with { Items = [send, other] };
        var multiplePainted = painted with { Buttons = [visible, new VisualButton(other.Name, other.Rect)] };
        Step? Choose(MessageReceipt receipt, Snapshot view) => receipt.Submit(request, view, body, false);

        // Includes an ID that was recycled for an unrelated control.
        foreach (int? id in new int?[] { null, 0, -1, 91, unrelated.Id })
        {
            var proposal = draft with { SendId = id };
            if (Choose(proposal, multiple) != null || Choose(proposal, multiplePainted) != null)
                throw new Exception($"Ambiguous send button selected for ID {id}");
            foreach (var choice in new[] { proposal, proposal with { Key = "enter" } })
            {
                if (Choose(choice, native) is not { Op: "click", Id: 7, Chat: "send", Recipient: "小蓝" })
                    throw new Exception($"Unique send control missed for ID {id}");
                if (Choose(choice, painted) is not { Op: "point", Chat: "send", Purpose: "submit" } point ||
                    !send.Rect.Contains(WindowImage.PointFor(painted.Bounds, point)))
                    throw new Exception($"Unique visual send target missed for ID {id}");
            }
        }
        if (Choose(draft with { SendId = other.Id, Key = "enter" }, multiple) is not { Op: "click", Id: 9 } ||
            Choose(draft with { Key = "ctrl+enter" }, native with { Items = [unrelated] }) is not { Op: "key", Key: "ctrl+enter" })
            throw new Exception("Explicit send control or keyboard fallback lost");

        var submit = draft with { SendId = send.Id, Key = "enter" };
        var submitPoint = Choose(draft, painted)!;
        if (!DirectMessage.SameSubmitLabel(submitPoint, "发送(S)", "发送") ||
            DirectMessage.SameSubmitLabel(submitPoint, "发送(S)", "发送给别人") ||
            DirectMessage.SameSubmitLabel(submitPoint with { Purpose = null }, "发送(S)", "发送") ||
            (submit with { Key = "enter" }).Submit(request, native, body, false, "click")?.Op != "key")
            throw new Exception("Send mnemonic or preflight fallback failed");
        if (Choose(submit with { Recipient = "小青" }, native) != null ||
            Choose(submit with { Draft = "不同的正文" }, native) != null ||
            Choose(submit with { State = "outgoing" }, native) != null ||
            submit.Submit(request, native, body, true) != null ||
            Choose(submit, native with { InPopup = true }) != null ||
            Choose(submit, native with { Items = [send with { Menu = new MenuSurface(null!, 1) }] }) != null)
            throw new Exception("Submission authorized outside the confirmed draft");
    }

    // Read only a fixture supplied by the test runner. No network, mouse or keyboard.
    internal static int SubmitImageTest()
    {
        const string report = "submit-image-test.txt";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var path = Environment.GetEnvironmentVariable("SKYDIVE_BUTTON_IMAGE");
            var image = path == null ? MockChatImage(toolbar: true, draft: "到了") :
                Convert.ToBase64String(File.ReadAllBytes(path));
            using var stream = new MemoryStream(Convert.FromBase64String(image));
            var bitmap = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var bounds = new Box(0, 0, bitmap.PixelWidth, bitmap.PixelHeight);
            var view = new Snapshot(bounds, [], image);
            var anchor = new Pt(bounds.Width / 2, path == null ? 380 : bounds.Height / 2);
            var request = new DirectMessage("Demo", "到了");
            var proposal = new MessageReceipt("draft", request.To, "text", "fixture", request.Content, SendId: 0);
            Step? Resolve(MessageReceipt draft, bool attempted = false) => draft.ResolveSubmit(request, view,
                request.Content, attempted, null, ComposerState.Unavailable, anchor, timeout.Token).GetAwaiter().GetResult();
            if (Resolve(proposal, true) != null || Resolve(proposal with { Recipient = "Other" }) != null ||
                Resolve(proposal with { Draft = "Other" }) != null)
                throw new Exception("Visual fallback bypassed the draft check");
            var result = Resolve(proposal);
            if (result == null || !DirectMessage.IsSendLabel(result.Text))
                throw new Exception("No unique Send label. OCR languages: " + string.Join(",",
                    Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag)));
            var p = WindowImage.PointFor(bounds, result);
            foreach (var other in new[] { proposal with { Key = "enter" },
                proposal with { X = 30, Y = 80, SendLabel = "发送" } })
                if (Resolve(other) is not { Op: "point" } corrected || corrected.X != result.X || corrected.Y != result.Y)
                    throw new Exception("Unusable key or offset point not recovered");
            if (path == null && !new Box(658,426,789,490).Contains(p)) throw new Exception("Missed Submit");
            File.WriteAllText(report, $"ok=True image={bounds.Width}x{bounds.Height} button={p.X},{p.Y} recovered=3 blocked=3 desktopActions=0");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(report, ex.ToString()); return 1; }
    }

    internal static int SubmitWindowTest(Application app)
    {
        const string report = "submit-window-test.txt";
        var panel = new StackPanel();
        var window = new Window { Title = "Local draft test", Width = 450, Height = 300,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = panel };
        window.ContentRendered += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var t = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "Demo", window.Title);
                await FocusTest(t, timeout.Token);
                await CheckReceiptRecovery(panel, t, timeout.Token, quick: true);
                File.WriteAllText(report, "ok=True staleId=True keyAndButton=True wrongRecipientBlocked=True oneSubmit=True");
                app.Shutdown(0);
            }
            catch (Exception e) { File.WriteAllText(report, e.ToString()); app.Shutdown(1); }
        };
        return app.Run(window);
    }
}
