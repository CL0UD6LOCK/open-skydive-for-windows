using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Deliberately proposes premature completion, premature submit and duplicate submit.
    sealed class WorkProbe : IPlanner, IWebRequirements
    {
        int round, toggles;
        public Task<WebRequirements> Requirements(string goal, CancellationToken ct) =>
            Task.FromResult(new WebRequirements(true, true));

        public Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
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
            return Task.FromResult(++round switch
            {
                1 => new Plan([], true),
                2 => new Plan([submit], true),
                3 => new Plan([new Step("type", view.Items.Single(i => i.KeyboardOnly).Id,
                    "Header\n    中文 42\nFooter\n") { Purpose = "replace", Expected = "Header\n\nFooter" }], true),
                4 => new Plan([], true),
                5 or 6 => new Plan([submit], true),
                7 => new Plan([], true, Evidence: "Old receipt"),
                8 => new Plan([], true, Evidence: "Received #1"),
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
                using var timeout = new CancellationTokenSource(45000);
                var ct = timeout.Token;
                var folder = Directory.CreateDirectory(id).FullName;
                var file = Path.Combine(folder, "edit.html");
                await File.WriteAllTextAsync(file, $$"""
                    <!doctype html><meta charset=utf-8><title>{{id}}</title>
                    <style>body{padding:64px}button{padding:18px}textarea{width:1px;height:2px;padding:0;border:0}</style>
                    <button id="picker" aria-haspopup="menu" aria-expanded="false" onclick="toggle(this)">Format</button>
                    <div id="options" role="menu" hidden><button role="menuitem">Plain text</button></div>
                    <textarea aria-label="Document" autofocus>Header&#10;&#10;Footer</textarea>
                    <button onclick="send()">Submit</button><button>Old receipt</button><button id="receipt">Pending</button>
                    <script>
                    let count=0, edits=0;
                    const editor=document.querySelector("textarea");
                    function toggle(button){
                        const options=document.querySelector("#options");
                        options.hidden=!options.hidden;
                        button.setAttribute("aria-expanded",String(!options.hidden));
                        if(options.hidden) editor.focus();
                    }
                    editor.oninput=()=>edits++;
                    function send(){
                        count++;
                        document.querySelector("#receipt").innerText="Received #"+count;
                        const ok=editor.value==="Header\n    中文 42\nFooter\n";
                        document.title="{{id}} "+ok+"/"+edits+"/"+count;
                    }
                    </script>
                    """, ct);
                var url = new Uri(file);
                target = await Browser.Launch(url, ct, Path.Combine(folder, "profile"), kind, id);
                await FocusTest(target, ct);
                var page = await Task.Run(() => Browser.Attach(target, ct, new Browser(url)), ct);
                var agent = new Agent(new WorkProbe(), _ => { });
                var prior = Clipboard.GetText();
                await agent.Run(target, "填写模板并提交一次", ct, page);
                if (!Title(target.Handle).StartsWith(id + " true/1/1 ") || agent.Count != 4 || agent.ModelCalls != 11 ||
                    agent.Outcome?.Contains("Received #1") != true || Clipboard.GetText() != prior ||
                    Agent.MatchesTemplate("Header\nmy draft\nFooter", "Header\n\nFooter") ||
                    string.IsNullOrWhiteSpace(UiLang.Diagnostic("")))
                    throw new Exception("Unexpected edit, clipboard, submission or status");
                File.WriteAllText(report, "ok=True expand=True collapse=True edit=1 submit=1 verified=True draftKept=True clipboard=True");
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
