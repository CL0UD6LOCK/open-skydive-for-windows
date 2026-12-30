using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static async Task<Target> NewPaintCanvas(Decision route, string goal, CancellationToken ct)
    {
        var names = AppCatalog.ProductNames(goal, route);
        var labels = names.Concat(names.SelectMany(WorkspaceApps.KnownNames)).ToArray();
        if (route is not { Mode:"operate", Drawing:true, Inferred:false } || !labels.Contains("mspaint") ||
            (await AppCatalog.RegisteredOption(labels, ct, false))?.Name is not ("Paint" or "画图"))
            throw new Exception("Expected an explicit Paint instruction.");

        // Normal activation may reuse an open document. Request a fresh
        // process for the fixture and refuse redirection to any older PID.
        var before = Process.GetProcessesByName("mspaint").Select(p => p.Id).ToHashSet();
        var priorHandles = Native.Windows().Where(t => t.Process == "mspaint").Select(t => t.Handle).ToHashSet();
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "mspaint.exe");
        var start = new ProcessStartInfo(File.Exists(alias) ? alias : Path.Combine(Environment.SystemDirectory, "mspaint.exe"))
            { UseShellExecute = false };
        ApiSettings.StripKeys(start);
        using var paint = Process.Start(start) ?? throw new Exception("Could not launch a new Paint instance.");
        return await LauncherReady.Wait(() =>
        {
            if (paint.HasExited || before.Contains(paint.Id))
                throw new Exception("Paint did not open an isolated process. No input sent.");
            return Native.Windows().SingleOrDefault(t => t.Pid == paint.Id && t.Process == "mspaint" &&
                !priorHandles.Contains(t.Handle) && t.Title is "Untitled - Paint" or "无标题 - 画图");
        }, ct);
    }

    static async Task ImplicitPaint(MainWindow main)
    {
        bool lines = Environment.GetCommandLineArgs() is [_, "--paint-lines-live"];
        string goal = lines ? "在画图里面画一条线条小狗" : "帮我用画笔画一个蓝色三角形";
        const string log = "paint-actions.txt";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(lines ? 120 : 90));
        var ct = timeout.Token;
        if (!lines && Process.GetProcessesByName("mspaint").Length != 0) throw new Exception("Existing drawing session.");
        var model = Live();
        var route = await model.Decide(goal, ct);
        File.WriteAllText(log, $"goal={goal} route={route.App} inferred={route.Inferred} drawing={route.Drawing}\n");
        if (!lines && (!route.Inferred || !route.Drawing || WorkspaceApps.Canonical(route.App) != "mspaint" ||
            (await AppCatalog.RegisteredOption(InferredTool.Names(route, goal), ct, false))?.Name is not ("Paint" or "画图")))
            throw new Exception("Expected the registered drawing application.");
        var target = lines ? await NewPaintCanvas(route, goal, ct) : await main.ResolveInferred(route, goal, ct);
        void Log(string s) => File.AppendAllText(log,s+"\n");
        Log($"pid={target.Pid} hwnd={target.Handle}");
        main.Hide();
        await FocusTest(target,ct);
        await Task.Delay(550, ct);
        if (target.Process != "mspaint" || Native.Title(target.Handle) is not ("Untitled - Paint" or "无标题 - 画图"))
            throw new Exception("Not a disposable canvas.");
        void SaveFrame(string path, CancellationToken token)
        {
            target.Guard(token);
            if (Native.Title(target.Handle).TrimStart('*') != target.Title) throw new Exception("Canvas title changed.");
            var image = WindowImage.Capture(target, new Snapshot(Native.Bounds(target.Handle), []), token, true);
            File.WriteAllBytes(path, Convert.FromBase64String(image.Image!));
        }
        if (lines) SaveFrame("canvas-start.jpg", ct);
        model.TraceCanvas = Log;
        var agent = new Agent(model, Log, true)
            { Drawing = route.Drawing, VisualFirst=route.Visual, SystemDragOnly=TogglePreference.Drag.Enabled,
              RenewTimeout=lines ? () => timeout.CancelAfter(TimeSpan.FromSeconds(120)) : null, MotionTrace=Log };
        try { await agent.Run(target, goal, ct); }
        finally
        {
            Log($"count={agent.Count} visual={agent.VisualRounds} calls={agent.ModelCalls} outcome={agent.Outcome} actions={string.Join(" | ",agent.Dispatched)}");
            using var capture = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (target.Active) SaveFrame("canvas.jpg", capture.Token);
        }
        if (agent.Count < 2) throw new Exception("Check the drawing in canvas.jpg");
    }

    static async Task ImplicitLive(MainWindow main, Process child)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        const string log = "implicit-live.txt";
        void Log(string s) => File.AppendAllText(log,s + "\n");
        CheckInferred();
        var t = await App.FindPractice(child, ct);
        await FocusTest(t, ct);
        await Task.Delay(280, ct);
        main.Activate();
        var panel = new WindowInteropHelper(main).Handle;
        if (Native.GetForegroundWindow() != panel)
            await Task.Run(() => AutomationElement.FromHandle(panel).SetFocus(), ct);
        await Task.Delay(180, ct);

        // Only this exact disposable test window receives input.
        const string goal = "在输入框填入 ABC，然后点击确认输入";
        var planner = new DeepSeek(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")!) { ForegroundTarget = t.Process };
        var decision = await planner.Decide(goal, ct);
        Log($"field={decision.Mode}@{decision.App}");
        if (decision is not { Mode:"operate", App:"current" }) throw new Exception("Expected a current-window action");
        var target = await main.Resolve(decision.App, goal, ct, decision);
        if (target.Handle != t.Handle || target.Pid != child.Id) throw new Exception("Wrong foreground binding");
        await target.Activate(ct);
        main.Hide();
        var agent = new Agent(planner, _ => {}, false);
        await agent.Run(target, goal, ct);
        var text = await Task.Run(() => AutomationElement.FromHandle(t.Handle).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "Result")).Current.Name, ct);
        Log($"input={text} actions={agent.Count}");
        if (text != "已确认 1 次 · ABC") throw new Exception("Missing or repeated confirmation");

        // Use real model and local registrations, without opening other apps.
        int failures = 0;
        foreach (var (prompt, front, recent, expected) in new (string,string?,string?,string)[] {
            ("把这页往下滚一屏", "msedge", "notepad", "current"),
            ("接着在末尾加一行日期", "chrome", "notepad", "last"),
            ("帮我用画笔画一个蓝色三角形", null, null, "tool"),
            ("新建一个纯文本草稿，写下明天的待办", null, null, "tool"),
            ("Show the desktop icons", "notepad", null, "desktop"),
            ("右键桌面，展开查看菜单", "chrome", null, "desktop"),
            ("怎么用画笔画圆？", "notepad", null, "reply") })
        {
            var model = new DeepSeek(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")!,
                recent == null ? null : [new("写一行测试文字到记事本", "已写入。")])
                { ForegroundTarget = front, RecentTarget = recent };
            var result = await model.Decide(prompt, ct);
            var names = InferredTool.Names(result, prompt);
            var local = names.Length == 0 ? null : await AppCatalog.RegisteredOption(names, ct, desktopOnly:false);
            bool ok = expected switch {
                "reply" => result.Mode == "reply",
                "tool" => local != null,
                "desktop" => result is { Mode:"operate", App:"desktop", Menu: not null },
                _ => result.Mode == "operate" && result.App == expected
            };
            Log($"{prompt} => {result.Mode}@{result.App} inferred={result.Inferred} local={local?.Name} menu={result.Menu?.Action} ok={ok}");
            if (!ok) failures++;
        }
        if (failures > 0) throw new Exception($"Failed {failures} implicit routes");
        Log("PASS");
    }
}
