using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Exercise the regular route and foreground inputs. Read the score only
    // after Run returns. The client never receives the fixture layout or seed.
    internal static int RecallCheck(Application app, string mode)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            int code = 1, images = 0;
            var clock = Stopwatch.StartNew();
            var prefix = mode[2..];
            void Log(string text) => File.AppendAllText(prefix + ".txt", $"{clock.ElapsedMilliseconds}ms {text}\n");
            void Save(string name, Snapshot frame) =>
                File.WriteAllBytes($"{prefix}-{name}.jpg", Convert.FromBase64String(frame.Image!));
            var samples = new List<(FrameWatch.Sample Frame, string Note, long Time)>();
            var sequence = mode == "--sequence-test";
            var live = mode is "--recall-live" or "--recall-chrome-live";
            var kind = mode == "--recall-chrome-live" ? BrowserKind.Chrome : BrowserKind.Edge;
            var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
            var goal = sequence
                ? "完成当前页面的顺序记忆测试，等灯全部熄灭后用鼠标按原顺序完整重放，完成一轮就停止"
                : "完成当前页面的视觉记忆测试，过三关就停止，不要保存成绩";
            Target? page = null;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var ct = timeout.Token;
                var folder = Directory.CreateTempSubdirectory(id).FullName;
                var destination = new Uri("https://humanbenchmark.com/tests/memory");
                if (!live)
                {
                    string file = Path.Combine(folder, "practice.html");
                    await File.WriteAllTextAsync(file, sequence ? SequencePractice(id) : RecallPractice(id), ct);
                    destination = new Uri(file);
                }
                page = await Browser.Launch(destination, ct, Path.Combine(folder, "profile"), kind, live ? null : id);
                if (live)
                {
                    for (int i = 0; i < 48 && !Title(page.Handle).Contains("Human Benchmark", StringComparison.OrdinalIgnoreCase); i++)
                        await Task.Delay(250, ct);
                    if (!Title(page.Handle).Contains("Human Benchmark", StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Practice site did not open");
                    if (kind == BrowserKind.Chrome) ShowWindowAsync(page.Handle, 3);
                }
                // Exercise the panel-to-target handoff used by the installed
                // app, including cancellation if another window takes focus.
                var panel = new Window { Title="OpenSkydive · Visual check", Width=290, Height=68,
                    ShowInTaskbar=false, WindowStartupLocation=WindowStartupLocation.CenterScreen };
                try
                {
                    panel.Show();
                    var source=new System.Windows.Interop.WindowInteropHelper(panel).Handle;
                    if (!page.Active)
                    {
                        var origin=new Target(source,Environment.ProcessId,"OpenSkydive.Win",panel.Title);
                        panel.Activate();
                        await FocusTest(origin,ct);
                        Log("Launched from active panel");
                    }
                    var input=InputStamp();
                    await page.Activate(ct);
                    panel.Hide();
                    await page.CompleteHandoff(source,input,ct);
                }
                finally { panel.Close(); }
                page.Guard(ct);
                var browser = new Browser(destination);
                await browser.WaitReady(page, ct);
                async Task<Snapshot> InspectPage()
                {
                    var frame = await Task.Run(() => browser.Inspect(page, ct, false, false), ct)
                        .WaitAsync(TimeSpan.FromSeconds(8), ct);
                    if (frame.Location == null ||
                        frame.Location.AbsolutePath.TrimEnd('/') != destination.AbsolutePath.TrimEnd('/'))
                        throw new Exception("Unexpected page in the isolated browser");
                    return frame;
                }
                await InspectPage();
                await Task.Delay(live ? 850 : 180, ct);
                Save("start", WindowImage.Capture(page, new Snapshot(Bounds(page.Handle), []), ct));
                var model = Live();
                var route = await model.Decide(goal, ct);
                Log($"browser={kind} active={page.Active} route={route.Mode}@{route.App} turnBased={route.TurnBased} visual={route.Visual}");
                if (route.Mode != "operate" || !route.TurnBased || route.App is not ("current" or "last"))
                    throw new Exception("The model did not route to the current visual task");
                page.Guard(ct);
                var agent = new Agent(model, Log, true)
                {
                    TurnBased = route.TurnBased, VisualFirst = route.Visual, MotionTrace = Log,
                    SteeringFrame = s => Save($"view-{++images:00}", s),
                    RecallTrace = (frame, note) =>
                    {
                        if (samples.Count < 16) samples.Add((frame, note, clock.ElapsedMilliseconds));
                    }
                };
                try { await agent.Run(page, goal, ct); }
                finally
                {
                    Log($"calls={agent.ModelCalls} modelMs={agent.ModelMs} images={agent.VisualRounds} " +
                        $"actions={agent.Count} localFrames={agent.LocalFrames} captureMs={agent.CaptureMs} outcome={agent.Outcome}");
                    foreach (var (i, sample) in samples.Index())
                    {
                        Log($"sample={i+1} at={sample.Time}ms {sample.Note}");
                        var f = sample.Frame;
                        var bitmap = BitmapSource.Create(f.Width, f.Height, 96, 96, PixelFormats.Bgr24, null, f.Pixels, f.Width * 3);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var stream = File.Create($"{prefix}-sample-{i+1:00}.png");
                        encoder.Save(stream);
                    }
                    if (page.Active && !ct.IsCancellationRequested)
                    {
                        await Task.Delay(450, ct);
                        Save("result", WindowImage.Capture(page, new Snapshot(Bounds(page.Handle), []), ct));
                    }
                }
                page.Guard(ct);
                int rounds = sequence ? 1 : 3, hits = sequence ? 4 : 12;
                if (live)
                {
                    var result = await InspectPage();
                    var labels = await Task.Run(() => browser.VisibleLabels(page, result, ct), ct)
                        .WaitAsync(TimeSpan.FromSeconds(5), ct);
                    bool level4 = labels.Confirms(new SubmissionReceipt([]), "Level 4");
                    if (!level4)
                    {
                        // Some renderers split the counter across inaccessible
                        // nodes. Independently read the saved result pixels.
                        var bytes=await File.ReadAllBytesAsync($"{prefix}-result.jpg",ct);
                        var words=await CommandLabels.Decode(bytes,0,ct);
                        var counter=words.FirstOrDefault(w=>System.Text.RegularExpressions.Regex.IsMatch(
                            w.Text,@"(?i)level\s*4(?!\d)"));
                        Log($"counterFromImage={counter?.Text}");
                        level4=counter!=null;
                    }
                    Log($"level4Visible={level4}. Inspect {prefix}-result.jpg for the level and remaining lives.");
                    if (!level4) throw new Exception("Could not independently verify level 4 from visible text");
                }
                else if (!Title(page.Handle).StartsWith($"{id} rounds={rounds} hits={hits} errors=0.", StringComparison.Ordinal))
                    throw new Exception($"Expected {hits} trusted hits with no extra, wrong or premature clicks");
                if (agent.Count != 1 + hits || string.IsNullOrWhiteSpace(agent.Outcome))
                    throw new Exception($"Expected one start, {hits} selections and a verified stop");
                Log(sequence ? "PASS ordered sequence" : "PASS three rounds");
                code = 0;
            }
            catch (Exception ex)
            {
                var foreground=GetForegroundWindow();
                Log($"foreground={foreground} pid={Pid(foreground)} target={page?.Handle} pid={page?.Pid} self={Environment.ProcessId}");
                Log(ex.ToString());
            }
            finally
            {
                // Launch requires this exact PID in a fresh user-data directory.
                if (page != null && Pid(page.Handle) == page.Pid &&
                    Title(page.Handle).Contains(live ? "Human Benchmark" : id, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        using var opened = Process.GetProcessById(page.Pid);
                        if (opened.MainWindowHandle == page.Handle) opened.CloseMainWindow();
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
                }
                app.Shutdown(code);
            }
        };
        return app.Run();
    }

    static string SequencePractice(string id) => $$"""
        <!doctype html><meta charset="utf-8"><title>{{id}} practice</title>
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
        <style>
        body { margin:0; text-align:center; color:#eff7ff; background:#101b2c;
               font:600 2.7vmin/1.55 system-ui; user-select:none; overflow:hidden }
        h1 { margin:1vh 0; font-size:4.6vmin }
        main { position:relative; width:min(94vw,130vh); height:57vh; margin:1vh auto }
        i { position:absolute; transform:translate(-50%,-50%); border-radius:50%; background:#38506a;
            width:var(--size); height:var(--size) }
        i:nth-child(1) { left:12%; top:38%; --size:14vmin }
        i:nth-child(2) { left:37%; top:19%; --size:17vmin }
        i:nth-child(3) { left:47%; top:77%; --size:12vmin }
        i:nth-child(4) { left:66%; top:40%; --size:15vmin }
        i:nth-child(5) { left:87%; top:68%; --size:19vmin }
        .lit { background:#ffe56b }
        .hit { background:#50f3bd }
        footer { font-size:3.6vmin; line-height:10vh }
        button { font:inherit; line-height:1.4; border:none; padding:1vmin 6vmin; background:#50f3bd; border-radius:1vmin }
        </style>
        <h1>灯光顺序记忆 · 共一轮</h1>
        开始后先等 850 毫秒。每次只亮一盏灯，共亮 4 次，其中一盏会亮两次。<br>
        黄灯每次亮 380 毫秒，间隔 150 毫秒。看完 4 次，等灯全部熄灭。<br>
        用鼠标左键按原顺序点击 4 次。点对亮绿灯 180 毫秒，等绿灯灭了再点。
        <main><i></i><i></i><i></i><i></i><i></i></main>
        <footer><button>开始</button></footer>
        <script>
        (() => {
          const note=document.querySelector('footer'), start=document.querySelector('button');
          const pool=[...document.querySelectorAll('i')], order=[];
          const pick=n=>Math.floor(Math.random()*n);
          while(order.length<3) order.push(pool.splice(pick(pool.length),1)[0]);
          order.splice(pick(4),0,order[pick(3)]);
          let state='idle', hits=0, errors=0;
          const wait=ms=>new Promise(resolve=>setTimeout(resolve,ms));
          async function flash(pad,color,ms) {
            pad.className=color;
            await wait(ms);
            pad.className='';
          }
          function finish() {
            state='done';
            note.textContent=errors ? '测试失败，请停止' : '测试完成 · 4 / 4 次全部正确';
            document.title='{{id}} rounds=1 hits='+hits+' errors='+errors+'.';
          }
          function fail() {
            errors++;
            finish();
          }
          document.addEventListener('auxclick',fail);
          document.addEventListener('click',async e=>{
            if(!e.isTrusted || e.pointerType!=='mouse' || e.button!==0) return fail();
            if(state==='idle' && e.target===start) {
              state='preview';
              note.textContent='请观察，暂勿点击';
              await wait(850);
              for(let i=0;i<order.length;i++) {
                if(i) await wait(150);
                if(errors) return;
                await flash(order[i],'lit',380);
              }
              if(errors) return;
              state='answer';
              note.textContent='请按顺序点击';
              return;
            }
            if(state!=='answer' || e.target!==order[hits]) return fail();
            state='feedback';
            hits++;
            await flash(e.target,'hit',180);
            if(errors) return;
            if(hits===order.length) return finish();
            state='answer';
          });
        })();
        </script>
        """;

    static string RecallPractice(string id) => $$"""
        <!doctype html><meta charset="utf-8"><title>{{id}} practice</title>
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
        <style>
        body { margin:0; text-align:center; color:#f1f5ff; background:#241f36;
               font:600 3.6vmin system-ui; user-select:none; overflow:hidden }
        header { line-height:13vh }
        main { height:74vh; display:grid; place-items:center }
        h1 { font-size:7vmin; margin:0 }
        button { font:inherit; border:none; padding:2vmin 6vmin; background:#61edcf; border-radius:1vmin }
        article { display:grid; gap:1.5vmin }
        i { width:15vmin; height:15vmin; border-radius:1.6vmin; background:#524a70 }
        .lit { background:var(--cue) }
        </style>
        <header>回忆练习</header>
        <main><section><h1>视觉记忆测试</h1><p>记住同时亮起的方块，熄灭后逐个点击。共三轮。</p><button>开始</button></section></main>
        <footer></footer>
        <script>
        const main=document.querySelector('main'), note=document.querySelector('footer');
        let round=0, hits=0, errors=0, state='idle', remaining;
        function finish(){
          document.title='{{id}} rounds='+round+' hits='+hits+' errors='+errors+'.';
        }
        function show(){
          const cols=round===0?3:4, rows=round===2?4:3;
          const grid=document.createElement('article');
          grid.style.gridTemplateColumns='repeat('+cols+',1fr)';
          grid.style.setProperty('--cue',['#62ead7','#ffd265','#f9f3ff'][round]);
          grid.style.transform='translateX('+[0,-6,4][round]+'vw)';
          const tiles=Array.from({length:cols*rows},()=>document.createElement('i'));
          grid.append(...tiles);
          remaining=new Set();
          while(remaining.size<round+3) remaining.add(tiles[Math.floor(Math.random()*tiles.length)]);
          main.replaceChildren(grid);
          state='preview';
          note.textContent='第 '+(round+1)+' / 3 轮';
          setTimeout(()=>{
            remaining.forEach(tile=>tile.className='lit');
            setTimeout(()=>{
              remaining.forEach(tile=>tile.className='');
              state='answer';
            },[850,650,550][round]);
          },140);
        }
        document.addEventListener('click',e=>{
          if(!e.isTrusted || e.pointerType!=='mouse' || e.button!==0) return;
          if(state==='idle' && e.target.tagName==='BUTTON') return show();
          if(state!=='answer' || !remaining.delete(e.target)){
            errors++;
            if(state==='done') finish();
            return;
          }
          e.target.className='lit';
          hits++;
          if(remaining.size) return;
          state='transition';
          setTimeout(()=>{
            if(++round<3) return show();
            state='done';
            main.innerHTML='<h1>已完成 3 / 3 轮</h1>';
            note.textContent='命中 '+hits+' 次，失误 '+errors+' 次';
            finish();
          },240);
        });
        </script>
        """;
}
