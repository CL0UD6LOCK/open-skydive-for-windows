using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Isolate the local visual feedback and mouse dispatch pipeline. This is
    // intentionally not a measurement of planner or network latency.
    internal static int ReactionTest(Application app, string mode)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            const int trials = 5;
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            var report = mode[2..] + ".txt";
            var kind = mode == "--reaction-chrome-test" ? BrowserKind.Chrome : BrowserKind.Edge;
            Target? target = null;
            var result = 1;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var ct = timeout.Token;
                var folder = Directory.CreateTempSubdirectory(id).FullName;
                var file = Path.Combine(folder, "reaction.html");
                File.WriteAllText(report, $"browser={kind} localVisualLoop=True modelCalls=0 trials={trials}\n");
                // Only the final score (or failure) is exposed in the window
                // title. No cue time or page state is communicated to the driver.
                await File.WriteAllTextAsync(file, $$"""
                    <!doctype html><meta charset="utf-8"><title>{{id}} ready</title>
                    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
                    <style>
                      body { margin:0; }
                      button { width:100vw; height:100vh; border:0; background:#bf3341; color:white; font:600 36px system-ui; }
                      button.go { background:#168550; }
                    </style>
                    <button aria-label="{{id}}">Click to start</button>
                    <script>
                      const surface=document.querySelector('button'), scores=[];
                      let phase='start', start;
                      function finish(message) {
                        phase='done'; surface.textContent=message; document.title='{{id}} '+message;
                      }
                      surface.addEventListener('click', e=>{
                        if(!e.isTrusted || e.pointerType!=='mouse' || e.button!==0) return finish('invalid');
                        if(phase==='go') scores.push(Math.round(performance.now()-start));
                        else if(phase!=='start') return finish('premature');
                        if(scores.length==={{trials}}) return finish('scores='+scores.join(','));
                        phase='wait'; surface.className=''; surface.textContent='Wait for green';
                        setTimeout(()=>requestAnimationFrame(()=>{
                          if(phase!=='wait') return;
                          surface.className='go'; surface.textContent='Click now';
                          phase='go'; start=performance.now();
                        }),900+Math.random()*1900);
                      });
                    </script>
                    """, ct);
                target = await Browser.Launch(new Uri(file), ct, Path.Combine(folder, "profile"), kind, id);
                try { await FocusTest(target, ct); }
                catch (InvalidOperationException) { await target.Activate(ct); }
                var bounds = Bounds(target.Handle);
                var primary = Pointer();
                var baseline = await FrameWatch.ReadLocal(target, bounds, ct);
                var frames = 0;
                void Check()
                {
                    target.Guard(ct);
                    if (!Title(target.Handle).StartsWith(id + " ready ") || Pointer() != primary)
                        throw new Exception("Pointer moved, active page changed or an unexpected click was received.");
                }
                // Keep clear of Chromium's static text child in the middle.
                var point = new Pt(bounds.Left + bounds.Width / 4, bounds.Top + bounds.Height * 3 / 4);
                Task Click() => Task.Run(() => WindowImage.Click(target, bounds, point, ct,
                    expectedButton: id, beforeDown: Check), ct);
                async Task WaitForChange(bool changed)
                {
                    var deadline = Environment.TickCount64 + 5000;
                    do
                    {
                        Check();
                        var current = await FrameWatch.ReadLocal(target, bounds, ct);
                        frames++;
                        if (baseline.Differs(current, null) == changed) return;
                        await Task.Delay(5, ct);
                    } while (Environment.TickCount64 < deadline);
                    throw new TimeoutException(changed ? "No visual cue detected." : "No visual reset detected.");
                }
                Check();
                await Click();
                for (var i = 0; i < trials; i++)
                {
                    // Wait for the previous cue to disappear before rearming.
                    if (i > 0) await WaitForChange(false);
                    await WaitForChange(true);
                    await Click();
                }
                var prefix = id + " scores=";
                for (int i = 0; i < 20 && !Title(target.Handle).StartsWith(prefix); i++) await Task.Delay(100, ct);
                var title = Title(target.Handle);
                if (!title.StartsWith(prefix) || Pointer() != primary) throw new Exception("No verified final score.");
                var times = title[prefix.Length..].Split(' ')[0].Split(',').Select(int.Parse).ToArray();
                if (times.Length != trials || times.Any(t => t <= 0)) throw new Exception("Incomplete measurements.");
                File.AppendAllText(report, $"ok=True trustedClicks={trials + 1} premature=0 frames={frames} primaryUnchanged=True " +
                    $"rafToClickMs={string.Join(",",times)} medianMs={times.Order().ElementAt(trials/2)} meanMs={times.Average():F1}");
                result = 0;
            }
            catch (Exception ex) { File.AppendAllText(report, ex.ToString()); }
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
