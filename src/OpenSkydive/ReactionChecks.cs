using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // The baseline isolates the local feedback loop. Program mode starts from
    // a natural-language request and never gets the baseline's click helper.
    internal static int ReactionTest(Application app, string mode)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            const int trials = 5;
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            var report = mode[2..] + ".txt";
            var kind = mode.Contains("-chrome-") ? BrowserKind.Chrome : BrowserKind.Edge;
            bool adaptive=mode.Contains("-adaptive-");
            int center=kind==BrowserKind.Chrome ? 55 : 46;
            string color=adaptive && kind==BrowserKind.Chrome ? "blue" : "green";
            bool rounds = mode == "--reaction-rounds-test";
            bool program = adaptive || rounds || mode == "--reaction-program-test";
            int expectedClicks = rounds ? 2 * trials : trials + 1;
            var watch = Stopwatch.StartNew();
            void Log(string line) => File.AppendAllText(report, $"{watch.ElapsedMilliseconds}ms {line}\n");
            Target? target = null;
            var result = 1;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(program ? 95 : 45));
                var ct = timeout.Token;
                var folder = Directory.CreateTempSubdirectory(id).FullName;
                var file = Path.Combine(folder, "reaction.html");
                File.WriteAllText(report, program ? $"browser={kind} program=True trials={trials}\n" :
                    $"browser={kind} localVisualLoop=True modelCalls=0 trials={trials}\n");
                // Only the final score (or failure) is exposed in the window
                // title. No cue time or page state is communicated to the driver.
                await File.WriteAllTextAsync(file, $$"""
                    <!doctype html><meta charset="utf-8"><title>{{id}} ready</title>
                    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
                    <style>
                      body { margin:0; }
                      button { width:100vw; height:100vh; border:0; background:#bf3341; color:white; font:600 36px system-ui; }
                      button.go { background:#168550; }
                      button.done { background:#294160; }
                      button.intermission { background:#2988c9; }
                    </style>
                    <button aria-label="{{id}}">Click to start · {{trials}} rounds</button>
                    <script>
                      const surface=document.querySelector('button'), scores=[];
                      const rounds={{(rounds ? "true" : "false")}};
                      let phase='start', start;
                      if(rounds) {
                        surface.className='intermission';
                        surface.textContent='Reaction time · {{trials}} rounds · Click to start, then click when green';
                      }
                      function finish(message) {
                        phase='done'; surface.className=rounds ? 'intermission' : 'done';
                        surface.textContent=message.startsWith('scores=') ? 'Complete · {{trials}} / {{trials}}' : message;
                        document.title='{{id}} '+message;
                      }
                      surface.addEventListener('click', e=>{
                        if(!e.isTrusted || e.pointerType!=='mouse' || e.button!==0) return finish('invalid');
                        if(phase==='done') return finish('extra');
                        if(phase==='go') {
                          surface.style.background='';
                          scores.push(Math.round(performance.now()-start));
                          if(scores.length==={{trials}}) return finish('scores='+scores.join(','));
                          if(rounds) {
                            phase='continue'; surface.className='intermission';
                            surface.textContent=scores.at(-1)+' ms · '+scores.length+' / {{trials}} · Click to continue';
                            return;
                          }
                        } else if(phase!=='start' && phase!=='continue') return finish('premature');
                        phase='wait'; surface.className=''; surface.textContent='Wait for {{color}} · '+scores.length+' / {{trials}}';
                        setTimeout(()=>requestAnimationFrame(()=>{
                          if(phase!=='wait') return;
                          surface.className='go'; surface.textContent='Click now';
                          if({{(adaptive?"true":"false")}}) {
                            const half=scores.length ? 20.5 : 26, c={{center}};
                            surface.style.background=`linear-gradient(to right,#bf3341 ${c-half}%,{{color}} ${c-half}% ${c+half}%,#bf3341 ${c+half}%)`;
                          }
                          phase='go'; start=performance.now();
                        }),900+Math.random()*1900);
                      });
                    </script>
                    """, ct);
                target = await Browser.Launch(new Uri(file), ct, Path.Combine(folder, "profile"), kind, id);
                try { await FocusTest(target, ct); }
                catch (InvalidOperationException) { await target.Activate(ct); }
                var primary = Pointer();
                int frames;
                if (program)
                {
                    string goal = rounds ? "完成当前网页的反应速度练习" :
                        $"完成当前网页的反应速度训练。先点击一次开始，然后每次等背景变绿立即点击一次，恢复红色后自动进入下一轮，共 {trials} 次变绿，完成后停下。";
                    // Fixed planner replies isolate the real capture/dispatch loop.
                    // The page independently verifies trusted clicks and timing.
                    int[] point=[center*10,770];
                    using var client=new System.Net.Http.HttpClient(new PlanReplies(new TurnDecision("manual"),
                        new TurnDecision("program",StepBudget:expectedClicks,Start:point,Repeat:trials,
                            Program:[new("color",[100,450,900,930],point,color)]),
                        new TurnDecision("done",Evidence:"End of visual sequence")));
                    if(adaptive) goal=$"Click once to start and once when {color} appears for each of five rounds.";
                    var model = adaptive ? new DeepSeek("local-test",transport:client) : ConfiguredPlanner();
                    var route = adaptive ? new Decision("operate","current",TurnBased:true,Visual:true) : await model.Decide(goal, ct);
                    Log($"route={route.Mode}@{route.App} turnBased={route.TurnBased} scriptedPlanner={adaptive} cue={color}");
                    if (route.Mode != "operate" || !route.TurnBased) throw new Exception("Missing visual reaction route");
                    bool learned=false;
                    var agent = new Agent(model, Log, true) { TurnBased=route.TurnBased, VisualFirst=route.Visual,
                        MotionTrace=line=>{ Log(line); learned|=line.Contains("calibrated=True"); } };
                    var run = Stopwatch.StartNew();
                    try { await agent.Run(target, goal, ct); }
                    finally
                    {
                        Log($"runMs={run.ElapsedMilliseconds} calls={agent.ModelCalls} modelMs={agent.ModelMs} " +
                            $"images={agent.VisualRounds} actions={agent.Count} outcome={agent.Outcome}");
                    }
                    if (agent.Count != expectedClicks || string.IsNullOrWhiteSpace(agent.Outcome))
                        throw new Exception($"Expected exactly {expectedClicks} actions and a final result");
                    if (adaptive && !learned) throw new Exception("Missing calibrated response");
                    if (!rounds && agent.ModelCalls is < 1 or > 4) throw new Exception("Expected local execution between cues");
                    frames = agent.LocalFrames;
                    await Task.Delay(200, ct);
                }
                else
                {
                    frames = await ReactionBaseline(target, id, primary, trials, ct);
                }
                var prefix = id + " scores=";
                for (int i = 0; i < 20 && !Title(target.Handle).StartsWith(prefix); i++) await Task.Delay(100, ct);
                var title = Title(target.Handle);
                if (!title.StartsWith(prefix) || Pointer() != primary) throw new Exception("No verified final score.");
                var times = title[prefix.Length..].Split(' ')[0].Split(',').Select(int.Parse).ToArray();
                if (times.Length != trials || times.Any(t => t <= 0)) throw new Exception("Incomplete measurements.");
                File.AppendAllText(report, $"ok=True trustedClicks={expectedClicks} premature=0 extra=0 frames={frames} primaryUnchanged=True " +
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

    static async Task<int> ReactionBaseline(Target target, string id, Pt primary, int trials, CancellationToken ct)
    {
        var bounds = Bounds(target.Handle);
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
        return frames;
    }
}
