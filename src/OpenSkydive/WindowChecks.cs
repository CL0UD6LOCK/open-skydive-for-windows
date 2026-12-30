using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using static OpenSkydive.Native;

namespace OpenSkydive;

// In hybrid mode a stale automation button sits behind the painted surface.
internal sealed class Surface : Window
{
    public Surface(bool hybrid = false)
    {
        Width = 620; Height = 400; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        Title = "OpenSkydive · Canvas"; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var canvas = new System.Windows.Controls.Canvas { Background = Brushes.White };
        Content = canvas;
        if (hybrid)
        {
            var old = new System.Windows.Controls.Button { Content = "橙色色块", Width = 190, Height = 100, Focusable = false };
            System.Windows.Controls.Canvas.SetTop(old, 130);
            System.Windows.Controls.Canvas.SetLeft(old, 55);
            old.Click += (_, _) => Title = "Canvas WRONG CONTROL";
            canvas.Children.Add(old);
        }
        foreach (var (x, color) in new[] { (42, Brushes.DarkOrange), (352, Brushes.RoyalBlue) })
        {
            var rect = new System.Windows.Shapes.Rectangle { Width = 218, Height = 140, Fill = color, RadiusX = 15, RadiusY = 15 };
            System.Windows.Controls.Canvas.SetTop(rect, 115);
            System.Windows.Controls.Canvas.SetLeft(rect, x);
            canvas.Children.Add(rect);
            UIElement hit = rect;
            if (hybrid)
            {
                var painted = new System.Windows.Controls.TextBlock { Text = " ", Background = Brushes.Transparent, Width = 208, Height = 130 };
                System.Windows.Controls.Canvas.SetTop(painted, 120);
                System.Windows.Controls.Canvas.SetLeft(painted, x + 5);
                canvas.Children.Add(painted);
                hit = painted;
            }
            hit.MouseLeftButtonUp += (_, _) =>
            {
                if (!hybrid) Title = color == Brushes.RoyalBlue ? "Canvas OK" : "Canvas MISSED";
                else if (Title == "OpenSkydive · Canvas" && color == Brushes.DarkOrange)
                {
                    rect.Fill = Brushes.ForestGreen;
                    Title = "Canvas ONE";
                }
                else if (Title == "Canvas ONE" && color == Brushes.RoyalBlue)
                {
                    rect.Fill = Brushes.ForestGreen;
                    Title = "Canvas OK";
                }
                else Title = "Canvas MISSED";
            };
        }
    }
}

internal static partial class Acceptance
{
    sealed class ReflowPlan(string name) : IPlanner
    {
        public Task<Plan> Next(string goal, Target target, Snapshot view, List<string> history, CancellationToken ct)
        {
            if (Title(target.Handle).Contains(name + "1")) return Task.FromResult(new Plan([], true));
            var item = view.Items.Single(i => i.Name == name);
            return Task.FromResult(new Plan([new Step("click", item.Id)], true));
        }
    }
    static async Task CheckReflow(Target target, Browser browser)
    {
        using var timeout = new CancellationTokenSource(18000);
        var ct = timeout.Token;
        var h = target.Handle;
        if (IsZoomed(h)) { ShowWindowAsync(h, 9); await Task.Delay(450, ct); }
        SetWindowPos(h, 0, 30, 30, 720, 630, 0x14);
        await Task.Delay(500, ct);
        var small = Bounds(h);
        foreach (var name in new[] { "直接定位", "扩大定位" })
        {
            var agent = new Agent(new ReflowPlan(name), _ => { });
            await agent.Run(target, "点击" + name, ct, browser);
            bool expand = name == "扩大定位";
            if (IsZoomed(h) != expand || !expand && Bounds(h) != small || agent.Count != 1 ||
                !Title(h).Contains(name + "1") || agent.ModelCalls != (expand ? 3 : 2))
                throw new InvalidOperationException($"{name} 检查失败 zoom={IsZoomed(h)} steps={agent.Count} plans={agent.ModelCalls}");
        }
    }
    static async Task ReflowTest(MainWindow main)
    {
        var id = "Layout-" + Guid.NewGuid().ToString("N");
        var page = Path.GetFullPath(id + ".html");
        await File.WriteAllTextAsync(page, $$"""
            <!doctype html><meta charset="utf-8"><title>{{id}}</title>
            <style>button{font:22px sans-serif;padding:12px}</style>
            <div style="position:fixed;top:10px;left:12px">
              <button id="clear">直接定位</button>
              <span style="position:relative;display:inline-block"><button id="narrow">扩大定位</button>
                <span id="mask" role="img" aria-label="窄屏遮挡" style="position:absolute;inset:0;background:silver"></span></span>
            </div>
            <script>
              const resize=()=>document.getElementById('mask').hidden=innerWidth>screen.availWidth*0.85;
              addEventListener('resize',resize);resize();
              for (const btn of document.querySelectorAll('#clear,#narrow')){
                let hits=0;
                btn.onclick=()=>{document.title='{{id}} OK '+btn.innerText+(++hits); btn.innerText+='完成'};
              }
            </script>
            """);
        var url = new Uri(page);
        foreach (var kind in new[] { BrowserKind.Edge, BrowserKind.Chrome })
        {
            using var timeout = new CancellationTokenSource(25000);
            main.Show();
            main.Activate();
            var t = await Browser.Launch(url, timeout.Token, Path.GetFullPath(id + kind), kind, id);
            try
            {
                await FocusTest(t, timeout.Token);
                main.Hide();
                var browser = new Browser(url);
                await browser.WaitReady(t, timeout.Token);
                await CheckReflow(t, browser);
                File.AppendAllText("reflow-test.txt", $"ok=True browser={kind} visibleUnchanged=True reflow=True singleClick=True\n");
            }
            finally
            {
                if (Pid(t.Handle) == t.Pid && Title(t.Handle).Contains(id))
                {
                    using var proc = Process.GetProcessById(t.Pid);
                    if (proc.MainWindowHandle == t.Handle) proc.CloseMainWindow();
                }
            }
        }
    }
    static async Task BrowserCheck(MainWindow main, bool chrome)
    {
        var goal = (chrome ? "用 Chrome " : "") + "打开b站，搜索“抽象带篮子”然后点击第一个视频播放";
        if (Destination.FromGoal(goal) is not { OpenOnly: false } || Destination.FromGoal("打开B站")?.Address?.Host != "www.bilibili.com" ||
            Destination.FromGoal("打开B站搜索 Chrome") is not { Preferred: null } ||
            Destination.FromGoal("打开 Chrome 然后打开 B 站") is not { Preferred: BrowserKind.Chrome, OpenOnly: true } ||
            Destination.FromGoal("用谷歌浏览器打开知乎") is not { Preferred: BrowserKind.Chrome } ||
            Destination.FromGoal("用 Edge 打开B站") is not { Preferred: BrowserKind.Edge } ||
            Destination.FromGoal("打开 Edge，然后打开 B 站随便点进播放一个视频") is not { OpenOnly: false } ||
            Destination.FromGoal("打开https://example.org")?.Address?.Host != "example.org" ||
            Destination.FromGoal("用Edge打开知乎，找一个问题")?.Address?.Host != "www.zhihu.com" ||
            Destination.FromGoal("为什么打开Edge后不能打开B站？") != null || Destination.FromGoal("不要打开edge") != null ||
            Destination.FromGoal("打开https://127.0.0.1") != null ||
            new Browser(new Uri("https://www.example.org")).Allows(new Uri("https://www.example.org.other.org")))
            throw new InvalidOperationException("浏览器指令或地址校验失败。");
        var id = "SkyMedia-" + Guid.NewGuid().ToString("N");
        var dir = Directory.CreateDirectory(id).FullName;
        var home = Path.Combine(dir, "index.html");
        await File.WriteAllTextAsync(home, $$"""
            <!doctype html><meta charset="utf-8"><title>{{id}} home</title>
            <style>a{display:block;margin:30px;padding:24px;background:#e8ecff;font-size:22px}</style>
            <div style="position:relative;width:370px">
              <input class="nav-search-input" value="旧搜索词" style="font-size:24px;width:340px;padding:12px">
              <span role="img" aria-label="装饰" style="position:absolute;left:120px;top:4px;width:122px;height:44px;background:#dfe7ff">搜索提示</span>
            </div>
            <div id="results"><a href="wrong.html">推荐视频</a></div>
            <script>
            document.querySelector('input').onkeydown=e=>{
              if(e.key!=='Enter'||e.target.value!=='抽象带篮子')return;
              document.title='{{id}} 搜索结果';
              document.querySelector('#results').innerHTML='正在加载';
              setTimeout(()=>document.querySelector('#results').innerHTML=
                  '<a href="wrong.html">广告</a><a target="_blank" href="video.html">抽象带篮子 视频 1</a><a href="wrong.html">抽象带篮子 视频 2</a>',800);
            }
            </script>
            """);
        await File.WriteAllTextAsync(Path.Combine(dir, "video.html"), $$"""
            <!doctype html><meta charset="utf-8"><title>{{id}} video</title>
            <video muted width=450></video><button style="font-size:30px;padding:14px">播放</button><p>00:00 / 01:00</p>
            <div style="position:relative;width:200px;height:40px"><button style="width:100%;height:100%">遮挡测试</button>
            <div role="img" aria-label="遮层" style="position:absolute;inset:0;background:white"></div></div>
            <script>
              const v=document.querySelector('video'), b=document.querySelector('button'), c=document.createElement('canvas');
              const ctx=c.getContext('2d');
              setInterval(()=>{ctx.fillStyle='#1d54dd';ctx.fillRect(0,0,300,150);ctx.fillStyle='white';
                ctx.fillRect(20+Math.floor(performance.now()/20)%240,70,14,14)},80);
              v.srcObject=c.captureStream(12);
              b.onclick=async()=>{await v.play();b.innerText='暂停'};
              v.ontimeupdate=()=>{document.querySelector('p').innerText='00:'+String(Math.floor(v.currentTime)).padStart(2,'0')+' / 01:00';
                 if(v.currentTime>=1)document.title='{{id}} OK'};
            </script>
            """);
        var pos = Pointer();
        try
        {
            await main.Start(goal, webFixture: new Uri(home));
            var t = main.TestBrowser;
            if (t == null || !main.LastNotice.Contains("进度正在前进") || !Title(t.Handle).Contains(id + " OK"))
                throw new InvalidOperationException("本地视频验证失败 " + main.LastNotice);
            if (t.Process != (chrome ? "chrome" : "msedge")) throw new InvalidOperationException("浏览器选择错误。");
            await FocusTest(t, CancellationToken.None);
            await Task.Run(() =>
            {
                var view = new Browser(new Uri(home)).Inspect(t, CancellationToken.None, false, false);
                var blocked = view.Items.Single(c => c.Name == "遮挡测试");
                try { Desktop.Locate(t, blocked, CancellationToken.None); }
                catch (TargetUnavailableException) { return; }
                throw new InvalidOperationException("未拦截完全遮挡的按钮。");
            });
            File.WriteAllText(chrome ? "chrome-test.txt" : "web-test.txt", $"ok=True browser={t.Process} primaryUnchanged={pos == Pointer()} route=True search=True delayedLink=True newTab=True videoTimeAdvanced=True coveredBlocked=True");
        }
        finally
        {
            if (main.TestBrowser is { } t && Pid(t.Handle) == t.Pid && Title(t.Handle).Contains(id))
            {
                using var browser = Process.GetProcessById(t.Pid);
                if (browser.MainWindowHandle == t.Handle) browser.CloseMainWindow();
            }
        }
    }
    static DeepSeek Live() => new(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY") ?? throw new InvalidOperationException("缺少密钥"));
    internal static async Task FocusTest(Target t, CancellationToken ct)
    {
        await Task.Delay(650, ct);
        if (!t.Active && (t.Title.StartsWith("SkyMedia-") || t.Title.StartsWith("Layout-") || t.Title.StartsWith("SkyTabs-")) && Pid(t.Handle) == t.Pid)
        {
            // Focus a real field or button in the isolated local test document.
            await Task.Run(async () =>
            {
                var root = AutomationElement.FromHandle(t.Handle);
                var query = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
                // The document can exist before its body (or expose only
                // plain text). Poll for the field as well as its container.
                for (int i = 0; !t.Active && i < 10; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var doc = root.FindFirst(TreeScope.Descendants, query);
                    var control = doc?.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.IsKeyboardFocusableProperty, true));
                    if (control != null && Pid(t.Handle) == t.Pid)
                    {
                        control.SetFocus();
                        break;
                    }
                    await Task.Delay(150, ct);
                }
            }, ct).WaitAsync(TimeSpan.FromSeconds(4), ct);
            await Task.Delay(230, ct);
        }
        // Chromium's top-level window may reject UIA focus even when
        // its document will accept it. Let the production activator choose.
        await t.Activate(ct);
        await Task.Delay(350, ct);
    }
    sealed class FallbackProbe(IPlanner live) : IPlanner
    {
        int calls;
        public async Task<Plan> Next(string goal, Target t, Snapshot view, List<string> history, CancellationToken ct)
        {
            calls++;
            if (calls == 1)
            {
                var bad = view.Items.Single(i => i.Name == "橙色色块");
                if (view.Image != null) throw new InvalidOperationException("提前看图");
                return new Plan([new Step("click", bad.Id)], false);
            }
            if (view.Image == null || calls == 2 && view.Items.Any(i => i.Name == "橙色色块"))
                throw new InvalidOperationException("未切换视觉或仍在推荐失效控件");
            var plan = await live.Next(goal, t, view, history, ct);
            File.AppendAllText("fallback-trace.txt", $"round={calls} {string.Join(",", plan.Actions.Select(a => a.Op))} finish={plan.Finish}\n");
            return plan;
        }
    }
    static async Task CheckFallback(Target t, Pt pos, CancellationToken ct)
    {
        var agent = new Agent(new FallbackProbe(Live()), msg => File.AppendAllText("fallback-trace.txt", msg + "\n"), true);
        await agent.Run(t, "先点橙色色块，等变成绿色后再点击蓝色色块。两个色块各点一次，都变成绿色就完成。", ct);
        await Task.Delay(300, ct);
        if (Title(t.Handle) != "Canvas OK" || agent.Count != 2 || agent.VisualRounds < 2 || pos != Pointer())
            throw new InvalidOperationException($"画布验证失败 {Title(t.Handle)} steps={agent.Count}");
        File.WriteAllText("fallback-test.txt", $"ok=True unusableControlExcluded=True twoHits=True primaryUnchanged=True visualRounds={agent.VisualRounds}");
    }
    static async Task Vision(Process child, bool hybrid = false)
    {
        using var timeout = new CancellationTokenSource(45000);
        var ct = timeout.Token;
        var t = await App.FindPractice(child, ct);
        await FocusTest(t, ct);
        var pos = Pointer();
        // Test both WPF preconditions without moving the system pointer.
        bool blocked = false;
        if (WindowFromPoint(pos) != t.Handle)
        {
            try { WindowImage.CheckMouseSource(t.Handle); }
            catch (InvalidOperationException) { blocked = true; }
            if (!blocked) throw new InvalidOperationException("WPF 窗外保护未触发。");
            var bounds = Bounds(t.Handle);
            var dpi = VisualTreeHelper.GetDpi(Application.Current.MainWindow);
            var area = SystemParameters.WorkArea;
            int left = Math.Clamp(pos.X - bounds.Width / 2, (int)(area.Left * dpi.DpiScaleX), (int)(area.Right * dpi.DpiScaleX) - bounds.Width);
            int top = Math.Clamp(pos.Y - bounds.Height / 2, (int)(area.Top * dpi.DpiScaleY), (int)(area.Bottom * dpi.DpiScaleY) - bounds.Height);
            SetWindowPos(t.Handle, 0, left, top, 0, 0, 0x15);
            await Task.Delay(250, ct);
        }
        var trace = new List<string>();
        trace.Add($"test cursor inside: {Bounds(t.Handle).Contains(pos)}");
        if (hybrid)
        {
            await CheckFallback(t, pos, ct);
            return;
        }
        var agent = new Agent(Live(), trace.Add, true);
        var elapsed = Stopwatch.StartNew();
        await agent.Run(t, "点击蓝色色块中心一次。", ct);
        elapsed.Stop();
        await Task.Delay(350, ct);
        if (Title(t.Handle) != "Canvas OK" || agent.Count != 1 || agent.VisualRounds != 1) throw new InvalidOperationException($"画布未收到单次正确点击。{Title(t.Handle)} steps={agent.Count} {string.Join(" / ", trace)}");
        File.WriteAllText("vision-test.txt", $"ok=True primaryUnchanged={pos == Pointer()} blueHit=True outsideGuardTested={blocked} visualRounds={agent.VisualRounds} calls={agent.ModelCalls} observeMs={agent.ObserveMs} captureMs={agent.CaptureMs} modelMs={agent.ModelMs} totalMs={elapsed.ElapsedMilliseconds}");
    }

    // Send only labels from the local HTML fixture, excluding Edge's browser controls.
    sealed class FormPlanner : IPlanner
    {
        public async Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            var form = snapshot with { Items = snapshot.Items.Where(c => c.Name is "测试文本" or "应用示例").ToList() };
            if (form.Items.Count != 2) throw new InvalidOperationException($"网页控件数 {form.Items.Count} / {snapshot.Items.Count}");
            var plan = await Live().Next(goal, target, form, history, ct);
            foreach (var s in plan.Actions)
                if (s.Op is not ("type" or "click") || form.Get(s.Id).Name is not ("测试文本" or "应用示例"))
                    throw new InvalidOperationException("超出网页测试范围。");
            return plan;
        }
    }
    static async Task Edge()
    {
        var id = "SkyWeb-" + Guid.NewGuid().ToString("N");
        var page = Path.GetFullPath(id + ".html");
        await File.WriteAllTextAsync(page, $$"""
            <!doctype html><meta charset="utf-8"><title>{{id}}</title>
            <style>body{margin:10%;font:22px sans-serif}input,button{font:inherit;padding:12px}</style>
            <input aria-label="测试文本" id="entry">
            <button onclick="if(document.getElementById('entry').value==='你好 Windows 42')document.title='{{id}}-OK'">应用示例</button>
            <canvas style="position:fixed;left:10%;bottom:5%;width:80%;height:36%;background:royalblue"
              onclick="if(document.title==='{{id}}-OK')document.title+='-CANVAS'"></canvas>
            """);
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe");
        var info = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var arg in new[]{"--user-data-dir="+Path.GetFullPath(id+"-profile"),"--app="+new Uri(page).AbsoluteUri,
            "--no-first-run","--no-default-browser-check","--disable-sync","--disable-extensions",
            "--disable-background-networking","--window-size=930,660"})
            info.ArgumentList.Add(arg);
        ApiSettings.StripKeys(info);
        using var proc = Process.Start(info)!;
        using var timeout = new CancellationTokenSource(45000);
        var ct = timeout.Token;
        Target? t = null;
        while (t == null)
        {
            await Task.Delay(180, ct);
            t = Native.Windows().FirstOrDefault(w => w.Process.Equals("msedge", StringComparison.OrdinalIgnoreCase) && w.Title.Contains(id));
        }
        try
        {
            await FocusTest(t, ct);
            var pos = Pointer();
            var agent = new Agent(new FormPlanner(), _ => { });
            await agent.Run(t, "在测试文本中输入“你好 Windows 42”，然后点击“应用示例”", ct);
            await Task.Delay(400, ct);
            if (!Title(t.Handle).Contains(id + "-OK")) throw new InvalidOperationException("网页未确认收到正确输入和点击。");
            var bounds = Bounds(t.Handle);
            var point = WindowImage.PointFor(bounds, new Step("point", X: 500, Y: 800));
            var pointer = new PointerWindow();
            try
            {
                await pointer.Move(point, bounds, ct);
                await Task.Run(() => WindowImage.Click(t, bounds, point, ct), ct);
                await Task.Delay(400, ct);
                if (!Title(t.Handle).Contains(id + "-OK-CANVAS")) throw new InvalidOperationException("网页画布没有收到窗口点击消息。");
            }
            finally { pointer.Close(); }
            File.WriteAllText("edge-test.txt", $"ok=True primaryUnchanged={pos == Pointer()} steps={agent.Count} pageVerified=True canvas=True");
        }
        finally
        {
            if (Pid(t.Handle) == t.Pid && Title(t.Handle).Contains(id))
            {
                using var browser = Process.GetProcessById(t.Pid);
                if (browser.MainWindowHandle == t.Handle) browser.CloseMainWindow();
            }
        }
    }
}
