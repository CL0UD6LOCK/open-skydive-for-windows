using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // This page rebuilds the search input as suggestions arrive. The title is
    // a test assertion only. The agent interacts through UIA and real key events.
    internal static int DynamicQuery(Application app, BrowserKind kind)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var report = $"query-{kind.ToString().ToLowerInvariant()}-test.txt";
            int result = 1;
            try
            {
                File.WriteAllText(report, "");
                foreach (var scenario in new[] { "search", "edit", "blur", "other", "draft" })
                {
                    await RunFieldCase(kind, scenario);
                    File.AppendAllText(report, scenario + " passed\n");
                }
                File.AppendAllText(report, "ok=True");
                result = 0;
            }
            catch (Exception ex) { File.AppendAllText(report, ex.ToString()); }
            finally { app.Shutdown(result); }
        };
        return app.Run();
    }

    static async Task RunFieldCase(BrowserKind kind, string scenario)
    {
        var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
        var folder = Directory.CreateDirectory(id).FullName;
        Target? target = null;
        bool search = scenario != "edit", blocked = scenario is "other" or "draft";
        var text = search ? "移动零" : "report";
        try
        {
            using var timeout = new CancellationTokenSource(40000);
            var ct = timeout.Token;
            var file = Path.Combine(folder, "search.html");
            await File.WriteAllTextAsync(file, $$"""
                <!doctype html><meta charset="utf-8"><title>{{id}}</title>
                <style>body{padding:60px;font:18px system-ui}input{font:inherit;padding:12px;width:60%}</style>
                <input type="{{(search ? "search" : "text")}}" id="entry" aria-label="{{(search ? "Search" : "Project name")}}" autofocus value="{{(search ? "old query" : "")}}">
                <div id="suggestions"></div>
                <span role="link" tabindex="0" onclick="document.querySelector('input').focus()">Find</span>
                <a href="https://example.org/">External</a>
                <script>
                let replacements=0, submits=0;
                const render=()=>document.title='{{id}} '+replacements+'/'+submits+' '+document.querySelector('input').value;
                document.addEventListener('input',e=>{
                  const el=e.target, value=el.value;
                  document.querySelector('#suggestions').textContent='Results for '+value;
                  if(value.length===2||value.length==={{text.Length}}) {
                    const next=el.cloneNode(); next.autofocus=false; next.value=value;
                    next.className='state-'+value.length;
                    if ('{{scenario}}'==='edit') next.style.marginLeft='90px';
                    if ('{{scenario}}'==='other') next.id='unrelated';
                    if ('{{scenario}}'==='draft') next.value='private draft';
                    el.replaceWith(next);
                    replacements++;
                    if ('{{scenario}}'!=='blur') next.focus();
                    next.setSelectionRange(0,0);
                  }
                  render();
                });
                document.addEventListener('keydown',e=>{
                  if(e.key==='Enter'){e.preventDefault();submits++;render();}
                });
                </script>
                """, ct);
            var url = new Uri(file);
            target = await Browser.Launch(url, ct, Path.Combine(folder, "profile"), kind, id);
            await FocusTest(target, ct);
            var page = await Task.Run(() => Browser.Attach(target, ct, new Browser(url)), ct);
            if (scenario == "search") await Task.Run(() =>
            {
                var snapshot = page.Inspect(target, ct, false, false);
                var local = snapshot.Items.Single(i => i.Role == "Hyperlink" && i.Name == "Find");
                var remote = snapshot.Items.Single(i => i.Role == "Hyperlink" && i.Name == "External");
                page.Check(target, snapshot, local);
                foreach (var link in new[] { remote, remote with { Link = local.Link }, local with { Name = "Changed" } })
                {
                    try { page.Check(target, snapshot, link); }
                    catch (InvalidOperationException) { continue; }
                    throw new Exception("Unverified link was accepted");
                }
            }, ct);
            var agent = new Agent(new QueryProbe(new Step(search ? "search" : "type", Text: text)), _ => { });
            try
            {
                await agent.Run(target, search ? "搜索移动零" : "在当前输入框输入 report", ct, page);
                if (blocked) throw new Exception("Unexpected success");
            }
            catch (InvalidOperationException ex) when (blocked &&
                (ex.Message.Contains("未能核实原输入框") || ex.Message.Contains("original field"))) { }
            await Task.Delay(250, ct);
            var expected = scenario switch
            {
                "other" => "1/0 移动",
                "draft" => "1/0 private draft",
                "edit" => "2/0 report",
                _ => "2/1 移动零"
            };
            // Chromium coalesces title updates, especially after a blocked write.
            bool Matches() => Title(target.Handle).StartsWith(id + " " + expected + " ", StringComparison.Ordinal);
            for (int i = 0; !Matches() && i < 25; i++) await Task.Delay(100, ct);
            if (!Matches())
                throw new Exception("Expected " + expected);
        }
        catch (Exception ex)
        {
            string title = target == null ? "" : Title(target.Handle);
            throw new Exception(scenario + (title.StartsWith(id) ? title[id.Length..] : ""), ex);
        }
        finally
        {
            if (target != null && Pid(target.Handle) == target.Pid && Title(target.Handle).StartsWith(id))
            {
                using var proc = Process.GetProcessById(target.Pid);
                if (proc.MainWindowHandle == target.Handle) proc.CloseMainWindow();
            }
        }
    }
}
