using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static void CheckReceipts()
    {
        var snapshot = new Snapshot(default, []) { Location = new Uri("https://example.org/work#start"), VisualDocument = "1" };
        if (!Browser.SamePage(snapshot, snapshot with { Image = "fresh" }) ||
            Browser.SamePage(snapshot, snapshot with { Location = new Uri("https://example.org/work#finish") }) ||
            Browser.SamePage(snapshot, snapshot with { VisualDocument = "2" }) ||
            new Browser(snapshot.Location).Allows(new Uri("https://example.com/work")))
            throw new Exception("Page identity or site boundary lost");
        static SubmissionReceipt Page(params (string Text, int X, int Y)[] parts) =>
            new(parts.Select(p => new SubmissionReceipt.Fragment(p.Text, new Box(p.X, p.Y, p.X + 36, p.Y + 20))));
        var before = Page(("Receipt", 0, 0), ("#41", 40, 0));
        var fresh = Page(("Receipt", 0, 0), ("#42", 40, 0));
        if (!fresh.Confirms(before, "Receipt #42") || before.Confirms(before, "Receipt #41") ||
            fresh.Confirms(before, "Receipt #4") || fresh.Confirms(before, "Receipt #43") ||
            Page(("Receipt", 0, 0), ("#42", 400, 0)).Confirms(before, "Receipt #42") ||
            Page(("Receipt", 0, 0), ("#42", 40, 40)).Confirms(before, "Receipt #42"))
            throw new Exception("Incorrect receipt number, freshness or layout match");
        var declined = Page(("未通过", 0, 0));
        if (declined.Confirms(before, "通过") || !declined.Confirms(before, "未通过") ||
            !Page(("通过", 0, 0)).Confirms(declined, "通过"))
            throw new Exception("Confused a status with its substring");
    }

    // Deliberately proposes premature completion, premature submit and duplicate submit.
    sealed class WorkProbe : IPlanner, IWebRequirements
    {
        int round, toggles;
        bool retried;
        bool requested;
        // Change the URL after controls were delivered but before requesting
        // pixels. No private page or external submission is involved.
        async Task<Plan> Navigate(Target t, Snapshot view, CancellationToken ct)
        {
            var next = view.Items.Single(i => i.Name == "Advance").Element;
            await Task.Run(() => ((System.Windows.Automation.InvokePattern)
                next.GetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern)).Invoke(), ct);
            for (int i = 0; i < 40 && !Title(t.Handle).Contains("ready"); ++i)
                await Task.Delay(50, ct);
            if (!Title(t.Handle).Contains("ready")) throw new Exception("Fixture navigation failed");
            return new Plan([], false, NeedVision:true);
        }
        public Task<WebRequirements> Requirements(string goal, CancellationToken ct) =>
            Task.FromResult(new WebRequirements(true, true));

        public Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (!requested)
            {
                requested = true;
                return Navigate(t, view, ct);
            }
            if (toggles == 0 && (view.Image == null || view.Location?.Query != "?ready=1" ||
                !history.Any(h => h.Contains("网页已更新"))))
                throw new Exception("Expected a new controls and image pair after navigation");
            if ((round >= 5) != view.CheckingSubmission) throw new Exception("Unexpected submission review mode");
            if (toggles == 0) CheckMaskedPreview(view);
            var picker = view.Items.Single(i => i.Name == "Format" && i.Role == "Button");
            if (picker.State != (toggles == 1 ? "Expanded" : "Collapsed"))
                throw new Exception($"Unexpected picker state: {picker.State} after {toggles} clicks");
            if (toggles < 2)
            {
                toggles++;
                return Task.FromResult(new Plan([new Step("click", picker.Id)], false));
            }
            var button = view.Items.Single(i => i.Name == "Submit" && i.Role == "Button");
            var submit = new Step("click", button.Id) { Purpose = "submit" };
            if (round == 2 && !retried)
            {
                retried = true;
                return Task.FromResult(new Plan([], true));
            }
            return Task.FromResult(++round switch
            {
                1 => new Plan([], true),
                2 => new Plan([submit], true),
                3 => new Plan([new Step("type", view.Items.Single(i => i.KeyboardOnly).Id,
                    "Header\n    中文 42\nFooter\n") { Purpose = "replace", Expected = "Header\n\nFooter" }], true),
                4 => new Plan([], true),
                5 or 6 => new Plan([submit], true),
                7 => new Plan([], true, Evidence: "Old receipt"),
                8 => new Plan([], true, Evidence: "通过", Detail: "66/66 个通过的测试用例"),
                _ => throw new Exception("No verified receipt")
            });
        }
    }

    internal static int WebWorkTest(Application app, BrowserKind kind)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var report = $"work-{kind.ToString().ToLowerInvariant()}-test.txt";
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            Target? target = null;
            int result = 1;
            try
            {
                CheckReceipts();
                using var timeout = new CancellationTokenSource(45000);
                var ct = timeout.Token;
                var folder = Directory.CreateDirectory(id).FullName;
                var file = Path.Combine(folder, "edit.html");
                var html = $$"""
                    <!doctype html><meta charset=utf-8><title>{{id}}</title>
                    <style>body{padding:64px}button{padding:18px}textarea{width:1px;height:2px;padding:0;border:0}</style>
                    <button id="picker" aria-haspopup="menu" aria-expanded="false" onclick="toggle(this)">Format</button>
                    <div id="options" role="menu" hidden><button role="menuitem">Plain text</button></div>
                    <textarea aria-label="Document" autofocus>Header&#10;&#10;Footer</textarea>
                    <button onclick="send()">Submit</button><button>Old receipt</button><button>通过</button>
                    <div id="receipt" style="display:flex;gap:8px;font-size:18px">Pending</div>
                    <button onclick="advance()">Advance</button>
                    <input type="password" style="background:red;height:34px" aria-label="Private field">
                    <script>
                    let count=0, edits=0;
                    const editor=document.querySelector("textarea");
                    if (location.search) document.title+=' ready';
                    function advance(){
                        if ({{(kind == BrowserKind.Chrome ? "true" : "false")}}) location.href='next.html?ready=1';
                        else { history.replaceState(null,'','?ready=1');document.title+=' ready';editor.focus(); }
                    }
                    function toggle(button){
                        const options=document.querySelector("#options");
                        options.hidden=!options.hidden;
                        button.setAttribute("aria-expanded",String(!options.hidden));
                        if(options.hidden) editor.focus();
                    }
                    editor.oninput=()=>edits++;
                    function send(){
                        count++;
                        setTimeout(()=>document.querySelector("#receipt").innerHTML=
                            "<strong>通过</strong><span>66</span><span>/</span><span>66</span><span>个通过的测试用例</span>", 850);
                        const ok=editor.value==="Header\n    中文 42\nFooter\n";
                        document.title="{{id}} "+ok+"/"+edits+"/"+count;
                    }
                    </script>
                    """;
                await File.WriteAllTextAsync(file, html, ct);
                await File.WriteAllTextAsync(Path.Combine(folder,"next.html"), html, ct);
                var url = new Uri(file);
                target = await Browser.Launch(url, ct, Path.Combine(folder, "profile"), kind, id);
                await FocusTest(target, ct);
                var page = kind == BrowserKind.Chrome ? new Browser(url) :
                    await Task.Run(() => Browser.Attach(target, ct, new Browser(url)), ct);
                var agent = new Agent(new WorkProbe(), s=>File.AppendAllText(report+".trace",s+"\n"), autoVision:true);
                var prior = Clipboard.GetText();
                await agent.Run(target, "填写模板并提交一次", ct, page);
                if (!Title(target.Handle).StartsWith(id + " true/1/1 ") || agent.Count != 4 || agent.ModelCalls != 13 ||
                    agent.Outcome?.Contains("66/66") != true || Clipboard.GetText() != prior ||
                    Agent.MatchesTemplate("Header\nmy draft\nFooter", "Header\n\nFooter") ||
                    string.IsNullOrWhiteSpace(UiLang.Diagnostic("")))
                    throw new Exception("Unexpected edit, clipboard, submission or status");
                File.WriteAllText(report, "ok=True navigationRecovered=True passwordMasked=True replans=3 expand=True collapse=True edit=1 submit=1 verified=True draftKept=True clipboard=True");
                result = 0;
            }
            catch (Exception ex) { File.WriteAllText(report, ex.ToString()); }
            finally
            {
                if (target != null && Pid(target.Handle) == target.Pid && Title(target.Handle).StartsWith(id))
                {
                    using var process = Process.GetProcessById(target.Pid);
                    if (process.MainWindowHandle == target.Handle) process.CloseMainWindow();
                }
                app.Shutdown(result);
            }
        };
        return app.Run();
    }
}
