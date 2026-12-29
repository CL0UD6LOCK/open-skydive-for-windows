using System.Diagnostics;
using System.IO;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class BodyProbe : IPlanner
    {
        public Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            if (goal.Contains("计算器")) throw new Exception("未能从新文档中找到正文");
            var editor = Agent.BodyOf(snapshot) ?? throw new Exception("没有正文");
            return Task.FromResult(new Plan([new Step("type", editor.Id, "sample")], true));
        }
    }

    // COM creates and inspects only the disposable test fixture. All actions under
    // test go through the foreground agent, never the document object model.
    static async Task DocumentTest(string mode)
    {
        const string goal = "打开计算器计算根号30的结果乘20除1.77，然后把算出来的结果保留四位小数写进一个新建的word";
        using var timeout = new CancellationTokenSource(80000);
        var ct = timeout.Token;
        bool routed = false;
        if (mode == "--document-live")
        {
            var d = await Live().Decide(goal, ct, AppCatalog.Discover(goal, ct));
            if (d.Mode != "operate" || !d.App.Contains("word", StringComparison.OrdinalIgnoreCase) || !d.NewDocument || d.Stages != null)
                throw new Exception($"route={d.Mode}/{d.App} newDocument={d.NewDocument}");
            routed = d.NewDocument;
        }
        if (Process.GetProcessesByName("WINWORD").Length != 0) throw new Exception("已有 Word 打开，跳过隔离测试。");
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID("Word.Application", true)!)!;
        if (app.Documents.Count != 0) throw new Exception("测试实例非空。");
        var agent = new Agent(new BodyProbe(), _ => { }, autoVision: true) { NewDocument = routed };
        var pos = Pointer();
        try
        {
            dynamic seed = app.Documents.Add();
            app.Visible = true;
            await Task.Delay(700, ct);
            var h = GetAncestor((nint)(int)app.ActiveWindow.Hwnd, 2);
            var target = Native.Windows().Single(t => t.Handle == h && t.Process.Equals("winword", StringComparison.OrdinalIgnoreCase));
            await FocusTest(target, ct);
            app.CommandBars.ExecuteMso("FileNew");
            await Task.Delay(800, ct);
            var start = await Task.Run(() => Desktop.Inspect(target, ct), ct);
            if (Agent.BodyOf(start) != null || !start.Items.Any(c => c.Editable))
                throw new Exception("未复现无正文的模板页");
            await agent.Run(target, goal, ct);
            if (app.Documents.Count != 2 || app.ActiveDocument.Content.Text.Trim() != "61.8896" || seed.Content.Text.Trim() != "" ||
                !agent.DidWrite || agent.Outcome?.Contains("61.8896") != true) throw new Exception("新文档结果错误 " + agent.Outcome);
            dynamic first = app.ActiveDocument;
            var next = new Agent(new BodyProbe(), _ => { }) { NewDocument = true };
            await next.Run(agent.ActiveTarget!, "另起一份文档写入 sample", ct);
            if (app.Documents.Count != 3 || app.ActiveDocument.Content.Text.Trim() != "sample" || first.Content.Text.Trim() != "61.8896" ||
                seed.Content.Text.Trim() != "" || !next.DidWrite || pos != Pointer()) throw new Exception("另一份文档验证失败");
            File.WriteAllText(mode[2..] + ".txt", $"ok=True liveRoute={routed} primaryUnchanged=True previousIntact=True " + agent.Outcome);
        }
        catch (Exception e) { throw new Exception(e.ToString()); }
        finally
        {
            if (agent.NewCalculator != null) await Task.Run(() => Calculator.CloseTestWindow(agent.NewCalculator));
            bool own = app.Documents.Count <= 3;
            foreach (dynamic doc in app.Documents)
                if (doc.Path != "" || ((string)doc.Content.Text).Trim() is not ("" or "61.8896" or "sample")) own = false;
            if (own) app.Quit(0);
        }
    }
}
