using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // The test observes trusted mouse clicks in a disposable Edge window. Only
    // read the scoreboard after Run returns. Never feed coordinates to the agent.
    internal static int RepeatPointerCheck(Application app, string mode)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            int code = 1;
            var clock = Stopwatch.StartNew();
            void Log(string line) => File.AppendAllText(mode[2..] + ".txt", $"{clock.ElapsedMilliseconds}ms {line}\n");
            string id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            bool shape = mode == "--repeat-pointer-shape-test";
            bool chrome = mode == "--reaction-rounds-chrome-live";
            bool reaction = chrome || mode == "--reaction-rounds-live";
            bool live = reaction || mode == "--repeat-pointer-live";
            string goal = chrome ? "完成当前页面的反应速度测试" :
                reaction ? "完成当前浏览器页面的反应速度测试，尽可能快，做完五轮后停下，不要登录或保存成绩。" :
                shape ? "完成当前网页中依次出现的全部黄色方块点击训练" : "完成当前浏览器页面的 aim trainer";
            Target? page = null;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(110));
                var ct = timeout.Token;
                string folder = Directory.CreateTempSubdirectory(id).FullName;
                string path = Path.Combine(folder, "practice.html");
                if (!live) await File.WriteAllTextAsync(path, $$"""
                    <!doctype html><meta charset="utf-8"><title>{{id}} practice</title>
                    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
                    <style>
                      body { margin:0; font:600 4vmin system-ui; text-align:center; color:#29374a; user-select:none }
                      header,footer { line-height:10vh }
                      main { position:relative; height:80vh; color:white; background:#2a88c9; outline:none }
                      #counter { padding-top:2vh }
                      #cue { position:absolute; width:14vmin; height:14vmin; transform:translate(-50%,-50%); border-radius:50%;
                             background:linear-gradient(transparent 48.8%,white 49% 51%,transparent 51.2%),
                             linear-gradient(90deg,transparent 48.8%,white 49% 51%,transparent 51.2%),
                             radial-gradient(circle closest-side,#fff7 27%,white 28% 31%,#fff7 32% 60%,white 61% 64%,#fff7 65% 95%,white 96%); }
                      main.alt { background:#433252 }
                      main.alt #cue { background:#ffcb52; border-radius:12%; width:11vmin; height:11vmin }
                      aside { position:absolute; left:2vw; bottom:2vh; opacity:0.8 }
                      h1 { margin:0; padding-top:25vh }
                      button { font:inherit; margin:2vmin; padding:1vmin 3vmin }
                    </style>
                    <header>Pointer practice</header>
                    <main class="{{(shape ? "alt" : "")}}" tabindex="0">
                      <div id="counter">Remaining <span>30</span></div>
                      <div id="cue"></div><aside>♫</aside>
                    </main>
                    <footer>Click each target once</footer>
                    <script>
                      const board=document.querySelector("main"), cue=document.querySelector("#cue");
                      let hits=0, mistakes=0, start, elapsed, x, y;
                      function place() {
                        let a,b;
                        do { a=10+80*Math.random(); b=23+64*Math.random(); }
                        while(Math.hypot(a-x,b-y)<24);
                        x=a; y=b;
                        cue.style.left=x+"%"; cue.style.top=y+"%";
                      }
                      document.addEventListener("click", e=>{
                        if(!e.isTrusted || e.pointerType!=="mouse" || e.button!==0) return;
                        if(e.target!==cue || hits===30) mistakes++;
                        else {
                          if(!hits) start=performance.now();
                          document.querySelector("#counter span").textContent=30-++hits;
                          if(hits<30) return place();
                          elapsed=Math.round(performance.now()-start);
                          board.innerHTML="<h1>Complete · 30 / 30</h1><button>Save score</button><button>Try again</button>";
                          document.querySelector("footer").textContent="Practice finished";
                        }
                        if(hits===30) document.title="{{id}} hits="+hits+" mistakes="+mistakes+" elapsed="+elapsed+"ms";
                      });
                      place();
                    </script>
                    """, ct);
                page = await Browser.Launch(live ? new Uri("https://humanbenchmark.com/tests/" + (reaction ? "reactiontime" : "aim")) : new Uri(path),
                    ct, Path.Combine(folder, "profile"), chrome ? BrowserKind.Chrome : BrowserKind.Edge, live ? null : id);
                if (live)
                {
                    for (int i=0; i<40 && !Title(page.Handle).Contains("Human Benchmark",StringComparison.OrdinalIgnoreCase); i++)
                        await Task.Delay(300,ct);
                    if (!Title(page.Handle).Contains("Human Benchmark",StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Practice site did not open");
                    if (chrome) ShowWindowAsync(page.Handle,3);
                    await Task.Delay(1200,ct);
                }
                try { await FocusTest(page, ct); }
                catch (InvalidOperationException) { await page.Activate(ct); }
                var configured=ConfiguredPlanner();
                var skillPath=Path.GetFullPath("practice-skills.dat");
                var library=new SkillLibrary(skillPath);
                var model = new DeepSeek(configured.Api.Key){Api=configured.Api,Skills=library};
                var route = await model.Decide(goal, ct);
                Log($"route={route.Mode}@{route.App} turnBased={route.TurnBased} routingCalls=1");
                if (route.Mode != "operate" || !route.TurnBased) throw new Exception("Missing visual pointer route");
                int frames=0;
                var agent = new Agent(model, Log, true) { TurnBased=route.TurnBased, VisualFirst=route.Visual, MotionTrace=Log,
                    SteeringFrame=live ? s=>File.WriteAllBytes($"frame-{++frames:00}.jpg",Convert.FromBase64String(s.Image!)) : null };
                try { await agent.Run(page, goal, ct); }
                finally
                {
                    Log($"signals={string.Join(",",new SkillLibrary(skillPath).Candidates("signals").Select(c=>c.Description))}");
                    Log($"calls={agent.ModelCalls} modelMs={agent.ModelMs} images={agent.VisualRounds} " +
                        $"actions={agent.Count} localFrames={agent.LocalFrames} outcome={agent.Outcome}");
                }
                await Task.Delay(220, ct);
                if (live)
                {
                    page.Guard(ct);
                    var result = WindowImage.Capture(page, new Snapshot(Bounds(page.Handle),[]),ct);
                    if (reaction)
                    {
                        File.WriteAllBytes("reaction-result.jpg", Convert.FromBase64String(result.Image!));
                        // One start, four continuations and five responses. Independently
                        // check the result screen only after the agent has stopped.
                        var ended = await Task.Run(() => ReactionResultsVisible(page, ct), ct)
                            .WaitAsync(TimeSpan.FromSeconds(5), ct);
                        if (!ended || agent.Count != 10 || string.IsNullOrWhiteSpace(agent.Outcome))
                            throw new Exception($"Expected five rounds and the results screen. resultsVisible={ended}");
                        Log("PASS five rounds. Inspect reaction-result.jpg for the final score.");
                        code = 0;
                        return;
                    }
                    File.WriteAllBytes("practice-result.jpg", Convert.FromBase64String(result.Image!));
                    if (agent.Count < 30 || agent.ModelCalls > 8 || string.IsNullOrWhiteSpace(agent.Outcome))
                        throw new Exception("Incomplete live practice or too many visual rounds");
                    Log("Inspect practice-result.jpg to confirm the final screen.");
                    code = 0;
                    return;
                }
                var score = Regex.Match(Title(page.Handle), $@"^{id} hits=30 mistakes=0 elapsed=(\d+)ms");
                if (Pid(page.Handle) != page.Pid || !score.Success || agent.Count != 30 || string.IsNullOrWhiteSpace(agent.Outcome))
                    throw new Exception("Expected 30 trusted hits, no misses and no extra actions");
                int elapsed = int.Parse(score.Groups[1].Value);
                Log($"trustedHits=30 mistakes=0 firstToLastMs={elapsed} meanIntervalMs={elapsed/29.0:F1}");
                if (agent.ModelCalls is < 1 or > 6) throw new Exception("Expected at most six execution-time model calls");
                Log("PASS");
                code = 0;
            }
            catch (Exception ex) { Log(ex.ToString()); }
            finally
            {
                if (page != null && Pid(page.Handle) == page.Pid && (live || Title(page.Handle).StartsWith(id)))
                {
                    using var process = Process.GetProcessById(page.Pid);
                    if (process.MainWindowHandle == page.Handle) process.CloseMainWindow();
                }
                app.Shutdown(code);
            }
        };
        return app.Run();
    }

    static bool ReactionResultsVisible(Target target, CancellationToken ct)
    {
        var browser = new Browser(new Uri("https://humanbenchmark.com/tests/reactiontime"));
        var view = browser.Inspect(target, ct, false, false);
        if (view.Location?.AbsolutePath.TrimEnd('/') != "/tests/reactiontime") return false;
        var labels = browser.VisibleLabels(target, view, ct);
        var empty = new SubmissionReceipt([]);
        return labels.Confirms(empty, "Save score") && labels.Confirms(empty, "Try again");
    }
}
