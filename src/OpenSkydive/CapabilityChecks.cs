using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    const string CaptureGoal = "通过steam打开obsstudio然后录屏一秒钟结束";

    // Only synthetic controls and public application names. No launch or capture.
    internal static int Capabilities(Application app)
    {
        var button = new Button { Content = "开始录制", Height = 52 };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new Button { Content = "开始直播", Height = 52 });
        panel.Children.Add(button);
        panel.Children.Add(new Button { Content = "开始虚拟摄像机", Height = 52 });
        var window = new Window { Title = "模拟控制台", Content = panel, Width = 355, Height = 260, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        int clicks = 0;
        var timer = new Stopwatch();
        button.Click += (_, _) =>
        {
            if (++clicks == 1) { timer.Start(); button.Content = "停止录制"; }
            else { timer.Stop(); button.Content = "开始录制"; }
        };
        window.ContentRendered += async (_, _) =>
        {
            if (window.Tag != null) return;
            window.Tag = true;
            var output = "capability-test.txt";
            try
            {
                using var ttl = new CancellationTokenSource(75000);
                var ct = ttl.Token;
                var model = Live();
                static Task<Target> Never(CancellationToken _) => throw new Exception("Unexpected launch");
                AppOption[] options = [new("Steam", "运行中", Never), new("OBS Studio", "Steam", Never)];
                var route = await model.Decide(CaptureGoal, ct, options);
                if (route.Mode != "operate" || AppCatalog.Select(options, route) != options[1])
                    throw new Exception("Launch choice " + route);
                AppOption[] other = [new("Aster Lab", "晨光中心", Never), new("晨光中心", "运行中", Never)];
                const string task = "麻烦从晨光中心启动 Aster Lab，再让采样跑 2 秒后停下";
                var different = await model.Decide(task, ct, other);
                if (different.Mode != "operate" || AppCatalog.Select(other, different) != other[0])
                    throw new Exception("Alternative choice " + different);
                AppOption[] catalog = [new("Aster Lab", "晨光中心", Never, Library: true), other[1]];
                foreach (var inApp in new[] { "打开晨光中心下载 Aster Lab", "In 晨光中心, look up Aster Lab and check its size." })
                {
                    var browse = await model.Decide(inApp, ct, catalog);
                    File.AppendAllText("capability-trace.txt", $"mode={browse.Mode} inApp={browse.InApp} app={browse.App} id={browse.Candidate}\n");
                    if (browse.Mode != "operate" || !browse.InApp || AppCatalog.Select(catalog, browse) != catalog[1])
                        throw new Exception("Content mistaken for application " + browse);
                }
                foreach (var question in new[] { "怎么从晨光中心启动Aster Lab？", "先别启动 Aster Lab，解释一下采样是什么意思" })
                    if ((await model.Decide(question, ct, other)).Mode != "reply") throw new Exception("Unexpected operation");
                if (TimedControl.Seconds("1秒和2秒") != null || TimedControl.Seconds(task) != 2 ||
                    AppCatalog.Mentions("打开其他应用", "OBS Studio") || !AppCatalog.Mentions(CaptureGoal, "OBS Studio"))
                    throw new Exception("Goal matching failed");
                var target = new Target(new WindowInteropHelper(window).Handle, Environment.ProcessId, "ControlDemo", window.Title);
                await FocusTest(target, ct);
                var screen = await Task.Run(() => Desktop.Inspect(target, ct), ct);
                var source = screen.Items.Single(c => c.Name == "开始录制");
                var alternative = await model.Next(task, target,
                    new Snapshot(screen.Bounds, [source with { Name = "开始采样" }]) { Application = other[0].Name }, [], ct);
                if (alternative.Actions is not [{ Op: "timed" } a] || a.Id != source.Id)
                    throw new Exception("Different button " + System.Text.Json.JsonSerializer.Serialize(alternative));
                var revised = new DeepSeek(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")!,
                    revisions: [new("先在编辑区输入 A，最后点击确认", "ControlDemo", ["输入到 编辑区 已输入：A"], "")]);
                var revisedPlan = await revised.Next("改成在末尾追加 B，别点确认", target,
                    new Snapshot(screen.Bounds, [source with { Name = "编辑区", Role = "Edit", Editable = true }]), [], ct);
                if (revisedPlan.Actions is not [{ Op: "type", Text: "B", Append: true }])
                    throw new Exception("Revision " + System.Text.Json.JsonSerializer.Serialize(revisedPlan));
                var agent = new Agent(model, s => File.AppendAllText("capability-trace.txt",s+"\n"));
                await FocusTest(target, ct);
                await agent.Run(target, CaptureGoal, ct, opened: options[1]);
                if (clicks != 2 || agent.Count != 2 || timer.ElapsedMilliseconds is < 980 or > 1800)
                    throw new Exception($"Timed hits={clicks} ms={timer.ElapsedMilliseconds}");
                File.WriteAllText(output, $"ok=True source=True alternateApp=True questionsBlocked=True revision=True timerMs={timer.ElapsedMilliseconds} hits={clicks} syntheticOnly=True");
                app.Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText(output, ex.ToString()); app.Shutdown(1); }
        };
        return app.Run(window);
    }
}
