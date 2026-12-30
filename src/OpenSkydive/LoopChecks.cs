using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // A transient error occurs after text has already been sent.
    sealed class FlakyPlanner : HttpMessageHandler
    {
        public int Attempts;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Attempts++;
            if (Attempts is 2 or 3) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            using var input = JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var controls = input.RootElement.GetProperty("controls").EnumerateArray();
            var name = Attempts == 1 ? "练习内容" : "确认输入";
            var id = controls.Single(c => c.GetProperty("name").GetString() == name).GetProperty("id").GetInt32();
            var step = Attempts == 1 ? new Step("type", id, "ABC") : new Step("click", id);
            // Underestimate on the first input. Even after transport retries,
            // the second fresh observation should finish without replaying it.
            var content = JsonSerializer.Serialize(new Plan([step], Attempts != 1, StepBudget:Attempts == 1 ? 1 : null));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } })
            };
        }
    }
    static async Task Transport(MainWindow main, Process child)
    {
        var t = await App.FindPractice(child, CancellationToken.None);
        await FocusTest(t, CancellationToken.None);
        main.SelectTarget(t);
        var handler = new FlakyPlanner();
        using var http = new HttpClient(handler);
        await main.Start("输入 ABC 后点确认输入", new DeepSeek("fixture", transport: http));
        var result = await Task.Run(() => System.Windows.Automation.AutomationElement.FromHandle(t.Handle).FindFirst(
            System.Windows.Automation.TreeScope.Descendants, new System.Windows.Automation.PropertyCondition(
                System.Windows.Automation.AutomationElement.AutomationIdProperty, "Result"))?.Current.Name);
        if (main.Completed != 2 || handler.Attempts != 4 || result != "已确认 1 次 · ABC")
            throw new InvalidOperationException(main.LastNotice);
        File.WriteAllText("transport-test.txt", "ok=True attempts=4 transient500=2 inputs=1 confirmations=1 estimate=1 steps=2");
    }
    static async Task Transfer(MainWindow main, Process child)
    {
        if (Process.GetProcessesByName("notepad").Length > 0) throw new InvalidOperationException("记事本正在使用。");
        using var stop = new CancellationTokenSource(80000);
        var ct = stop.Token;
        var id = "sky-transfer-" + Guid.NewGuid().ToString("N");
        var path = Path.Combine(Path.GetTempPath(), id + ".txt");
        await File.WriteAllTextAsync(path, "", ct);
        var note = await MainWindow.LaunchNotepad(ct, path);
        var practice = await App.FindPractice(child, ct);
        try
        {
            await FocusTest(practice, ct);
            var pos = Pointer();
            main.SelectTarget(practice);
            await main.Start("在练习场的练习内容里输入“木星”，不要确认。然后切换到记事本，在文档里输入“土星”。不要保存。");
            var one = await Task.Run(() => System.Windows.Automation.AutomationElement.FromHandle(practice.Handle).FindFirst(
                System.Windows.Automation.TreeScope.Descendants, new System.Windows.Automation.PropertyCondition(
                    System.Windows.Automation.AutomationElement.AutomationIdProperty, "Entry")).GetCurrentPattern(
                        System.Windows.Automation.ValuePattern.Pattern) as System.Windows.Automation.ValuePattern, ct);
            main.Hide();
            if (!Title(note.Handle).Contains(id)) throw new InvalidOperationException("测试文档已更改。");
            await FocusTest(note, ct);
            var edit = await Task.Run(() => Desktop.Inspect(note, ct).Items.Single(i => i.Role == "Document"), ct);
            var actual = await Task.Run(() => Desktop.ReadText(edit), ct);
            if (actual == "土星")
            {
                await Task.Run(() => Desktop.CheckKeyboard(note, edit, ct), ct);
                note.Guard(ct);
                Key("ctrl+s");
                await Task.Delay(650, ct);
            }
            if (one?.Current.Value != "木星" || actual != "土星" || main.Completed != 3)
                throw new InvalidOperationException("跨应用校验失败 " + main.LastNotice);
            File.WriteAllText("transfer-test.txt", $"ok=True primaryUnchanged={pos == Pointer()} steps={main.Completed} bothEditorsVerified=True");
        }
        finally
        {
            if (Pid(note.Handle) == note.Pid && Title(note.Handle).Contains(id) && !Title(note.Handle).Contains('*'))
            {
                using var p = Process.GetProcessById(note.Pid);
                if (p.MainWindowHandle == note.Handle && p.CloseMainWindow() && p.WaitForExit(1600)) File.Delete(path);
            }
        }
    }
}
