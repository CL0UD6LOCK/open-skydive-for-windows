using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class HoverProbe(IPlanner? live, string report) : IPlanner
    {
        int rounds;
        bool hovered, clicked;
        PointerWindow? cursor;
        bool hidden;

        void CheckCursor(Target target, Snapshot view, CancellationToken ct)
        {
            var window = Application.Current.Windows.OfType<PointerWindow>().Single();
            if (cursor == null)
            {
                cursor = window;
                cursor.IsVisibleChanged += (_, _) => hidden |= !window.IsVisible;
            }
            if (cursor != window || hidden || !window.IsVisible || window.Opacity < .99 || window.IsActive || !target.Active)
                throw new Exception("Cursor disappeared, changed or stole focus during planning.");
            if (!hovered || clicked) return;

            // The fixture button is grayscale. The live blue arrow must let
            // mouse input through and stay out of the true model capture.
            var tip = window.PointToScreen(window.ArrowTip());
            var p = new Pt((int)tip.X + 4, (int)tip.Y + 12);
            if (!Hit(target.Handle, p)) throw new Exception("Cursor blocked the browser.");
            var frame = WindowImage.Frame(target, view.Bounds, int.MaxValue, ct);
            var box = new Int32Rect(p.X - view.Bounds.Left, p.Y - view.Bounds.Top, 8, 8);
            var pixels = new byte[8 * 8 * 3];
            frame.CopyPixels(box, pixels, 8 * 3, 0);
            for (int i = 0; i < pixels.Length; i += 3)
                if (pixels[i] - pixels[i+2] > 110 && pixels[i] - pixels[i+1] > 60)
                    throw new Exception("Cursor appeared in model capture.");
            File.AppendAllText(report, "continuousCursor=True clickThrough=True cleanCapture=True\n");
        }

        public async Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            CheckCursor(target, view, ct);
            if (++rounds > 4 || rounds > 1 && hovered && !clicked && view.Items.All(i=>i.Name!="密度预览")) throw new Exception("Hover menu did not appear.");
            var entry = view.Items.SingleOrDefault(c => c.Role == "Button" && c.Name == "查看工具");
            var child = view.Items.SingleOrDefault(c => c.Role == "Button" && c.Name == "密度预览");
            if (!hovered && child != null) throw new Exception("Menu was already open before hover.");
            Plan plan;
            if (live != null) plan = await live.Next(goal, target, view, history, ct);
            else if (!hovered && entry != null) plan = new([new Step("hover", entry.Id)], false);
            else if (!clicked && child != null) plan = new([new Step("click", child.Id)], true);
            else if (clicked) plan = new([], true);
            else plan = new([new Step("wait")], false);
            File.AppendAllText(report, $"round={rounds} entry={entry?.Id} child={child?.Id} plan=" +
                string.Join(",", plan.Actions.Select(s => $"{s.Op}/{s.Id}")) + $" finish={plan.Finish}\n");
            // Constrain the live test to this synthetic page. Never convert an
            // incorrect model decision into the expected action.
            switch (plan.Actions)
            {
                case [{ Op: "hover" } move] when !clicked && move.Id == entry?.Id:
                    hovered = true;
                    break;
                case [{ Op: "click" } click] when hovered && !clicked && click.Id == child?.Id:
                    clicked = true;
                    break;
                case [{ Op: "wait" }] or []:
                    break;
                default:
                    throw new Exception("Unexpected action outside hover test.");
            }
            return plan;
        }
    }

    internal static int HoverTest(Application app, string mode)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var hardware = mode.StartsWith("--hover-system");
            var kind = mode switch
            {
                "--hover-chrome-test" or "--hover-system-test" => BrowserKind.Chrome,
                "--hover-edge-test" => BrowserKind.Edge,
                _ => Browser.DefaultKind()
            };
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            var report = mode[2..] + ".txt";
            var result = 1;
            Target? target = null;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
                var ct = timeout.Token;
                File.WriteAllText(report, $"browser={kind} live={mode.EndsWith("-live")}\n");
                var folder = Directory.CreateTempSubdirectory(id).FullName;
                var file = Path.Combine(folder, "tools.html");
                // A real pointerenter arms the timer. CSS :hover must still be
                // active 220 ms later and throughout the move onto the child.
                await File.WriteAllTextAsync(file, $$"""
                    <!doctype html><meta charset="utf-8"><title>{{id}} ready</title>
                    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
                    <style>
                      body { margin:72px; font:18px system-ui; }
                      #tools { width:220px; }
                      button { display:block; width:100%; height:62px; font:inherit; background:#eee; color:#222; }
                      #preview { display:none; }
                      #tools:hover[data-open] #preview { display:block; }
                    </style>
                    <div id="tools">
                      <button id="entry" aria-expanded="false" aria-controls="preview">查看工具</button>
                      <button id="preview">密度预览</button>
                    </div>
                    <output></output>
                    <script>
                      const tools=document.querySelector('#tools'), entry=document.querySelector('#entry'),
                            child=document.querySelector('#preview');
                      let timer, enters=0, opens=0, clicks=0, picks=0, leave='', t=0;
                      function report(){
                        document.title='{{id}} '+[enters,opens,clicks,picks].join('/')+' '+leave;
                      }
                      entry.addEventListener('pointerenter',e=>{
                        if(!e.isTrusted || e.pointerType!=='mouse' || e.buttons!==0) return;
                        t=performance.now(); enters++; report();
                        clearTimeout(timer);
                        timer=setTimeout(()=>{
                          if(!entry.matches(':hover')) return;
                          tools.dataset.open=''; entry.setAttribute('aria-expanded','true');
                          if(child.getClientRects().length) {opens++; report();}
                        },220);
                      });
                      tools.addEventListener('pointerleave',()=>{
                        leave='left-after-'+Math.round(performance.now()-t)+'ms'; report();
                        clearTimeout(timer); delete tools.dataset.open;
                        entry.setAttribute('aria-expanded','false');
                      });
                      entry.addEventListener('click',()=>{clicks++; report();});
                      child.addEventListener('click',e=>{
                        if(!e.isTrusted || !child.getClientRects().length) return;
                        picks++; report(); document.querySelector('output').textContent='已显示密度预览';
                      });
                    </script>
                    """, ct);
                var url = new Uri(file);
                target = await Browser.Launch(url, ct, Path.Combine(folder, "profile"), kind, id);
                try { await FocusTest(target, ct); }
                catch (InvalidOperationException) { await target.Activate(ct); }
                if (!hardware && !Hit(target.Handle, Pointer()))
                {
                    ShowWindowAsync(target.Handle, 3);
                    await Task.Delay(500,ct);
                }
                File.AppendAllText(report, $"system={hardware} hardwareInWindow={Hit(target.Handle,Pointer())}\n");
                var page = await Task.Run(() => Browser.Attach(target, ct, new Browser(url)), ct);
                if (!Title(target.Handle).StartsWith(id + " ready ")) throw new Exception("Unexpected initial hover.");
                var pos = Pointer();
                var probe = new HoverProbe(mode.EndsWith("-live") ? Live() : null, report);
                var agent = new Agent(probe, _ => { }) { SystemMouse = hardware };
                await agent.Run(target, "鼠标悬停在「查看工具」上，不要点击它。等菜单展开后，单击「密度预览」一次。", ct, page);
                if (app.Windows.OfType<PointerWindow>().Any()) throw new Exception("Cursor left behind after completion.");
                bool Passed() => Title(target.Handle).StartsWith(id + " 1/1/0/1 ", StringComparison.Ordinal);
                for (int i = 0; i < 20 && !Passed(); i++) await Task.Delay(100, ct);
                if (!Passed() || Pointer() != pos) throw new Exception("Unexpected menu activity or primary pointer movement.");
                File.AppendAllText(report, "ok=True pointerenter=1 cssHover=True delayMs=220 entryClicks=0 childClicks=1 primaryUnchanged=True");
                result = 0;
            }
            catch (Exception ex)
            {
                var title = target == null ? "" : Title(target.Handle);
                if (title.StartsWith(id)) File.AppendAllText(report, $"enters/opens/entryClicks/childClicks={title[id.Length..]}\n");
                File.AppendAllText(report, ex.ToString());
            }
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
