using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static int EditorTest(Application app)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            const string log = "editor-test.txt";
            var id = "Layout-" + Guid.NewGuid().ToString("N");
            var path = Path.GetFullPath(id + ".html");
            using var timeout = new CancellationTokenSource(60000);
            var ct = timeout.Token;
            int result = 1;
            try
            {
                await File.WriteAllTextAsync(path, $$"""
                    <!DOCTYPE html><meta charset=utf-8><title>{{id}}</title>
                    <style>
                    [contenteditable],textarea {display:block;position:relative;margin:12px;padding:12px;border:1px solid;font:18px sans-serif}
                    p {margin:0}
                    .empty:before {content:attr(data-hint);position:absolute;color:#888;pointer-events:none}
                    .floating:before {content:attr(data-hint);float:left;color:#999;height:0;pointer-events:none}
                    </style>
                    <div role=textbox aria-label="A" contenteditable=true class=empty data-hint="Write here"><p><br></p></div>
                    <div role=textbox aria-label="B" contenteditable=true><p>Write here</p></div>
                    <div role=textbox aria-label="C" contenteditable=true><p class=floating data-hint="写点什么"><br></p></div>
                    <div role=textbox aria-label="D" contenteditable=true><p>写点什么<br></p></div>
                    <textarea aria-label="E" placeholder="Write here"></textarea>
                    <div role=textbox aria-label="F" contenteditable=true><p><br></p></div>
                    <div role=textbox aria-label="G" contenteditable=true onkeydown="event.preventDefault()"
                        onfocus="getSelection().selectAllChildren(this.firstChild.firstChild);getSelection().collapseToEnd()"><p>Keep this<br></p></div>
                    """, ct);
                foreach (var kind in new[] { BrowserKind.Chrome, BrowserKind.Edge })
                {
                    var url = new Uri(path);
                    var t = await Browser.Launch(url, ct, Path.GetFullPath(id + kind), kind, id);
                    try
                    {
                        await FocusTest(t, ct);
                        var browser = Browser.Attach(t, ct, new Browser(url));
                        var view = await Task.Run(() => browser.Inspect(t, ct, false, false), ct);
                        var editors = view.Items.Where(b => b.Editable).OrderBy(b => b.Rect.Top).ToArray();
                        if (editors.Length != 7) throw new Exception($"{kind} editor count={editors.Length}");
                        foreach (var box in editors)
                        {
                            t.Guard(ct);
                            await Task.Run(() => box.Element.SetFocus(), ct);
                            await Task.Delay(130, ct);
                            var before = await Task.Run(() => EditorContent.Raw(box), ct);
                            var state = await Agent.InspectEditor(t, box, () => browser.Check(t, view, box), ct);
                            var after = await Task.Run(() => EditorContent.Raw(box), ct);
                            var expected = box.Name switch { "B" => "Write here", "D" => "写点什么", "G" => "Keep this", _ => "" };
                            if (state.Value != expected || before != after || (box.Name is "A" or "C") != (state.Decoration != null))
                                throw new Exception($"{kind} case={box.Name} actualLength={state.Value?.Length} expected={expected.Length} decoration={state.Decoration != null}");
                        }
                        File.AppendAllText(log, $"ok=True browser={kind} fields=7 generated=2 matchingDraftsPreserved=2 nativeAndBlank=2 ignoredKeysDraftPreserved=True unchanged=True\n");
                    }
                    finally
                    {
                        if (Pid(t.Handle) == t.Pid && Title(t.Handle).Contains(id))
                        {
                            using var p = Process.GetProcessById(t.Pid);
                            if (p.MainWindowHandle == t.Handle) p.CloseMainWindow();
                        }
                    }
                }
                result = 0;
            }
            catch (Exception ex) { File.AppendAllText(log, ex.ToString()); }
            finally { app.Shutdown(result); }
        };
        return app.Run();
    }
}
