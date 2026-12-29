using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using static OpenSkydive.Native;

namespace OpenSkydive;

// All interactive checks use a fresh private practice process. Never select a user's app.
internal static class Acceptance
{
    internal static int Run(Application app, string mode)
    {
        using var child = mode is "--preview" or "--notepad-test" ? null : App.OpenPractice();
        var main = new MainWindow();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        main.ContentRendered += async (_, _) =>
        {
            if (main.Tag != null) return;
            main.Tag = "testing";
            var code = 0;
            try
            {
                if (mode == "--notepad-test") { main.Hide(); await Notepad(); }
                else if (child == null) main.RenderTo("panel.png");
                else
                {
                    var t = await App.FindPractice(child, CancellationToken.None);
                    await Task.Delay(650);
                    if (!t.Active && Pid(t.Handle) == child.Id)
                    {
                        await Task.Run(() => AutomationElement.FromHandle(t.Handle).SetFocus()).WaitAsync(TimeSpan.FromSeconds(3));
                        await Task.Delay(180);
                    }
                    main.SelectTarget(t);
                    var before = Pointer();
                    var probe = mode == "--smoke" ? null : new CancelProbe(mode);
                    await main.Start("在练习内容中输入“早安 Windows 2026”，然后点击“确认输入”", probe);
                    probe?.Other?.Close();
                    if (probe != null && !probe.Triggered) throw new InvalidOperationException("测试未触发。" + main.LastNotice);
                    var result = await Task.Run(() =>
                    {
                        var root = AutomationElement.FromHandle(t.Handle);
                        var label = root.FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "Result"));
                        return label?.Current.Name;
                    }).WaitAsync(TimeSpan.FromSeconds(4));
                    var ok = probe == null ? result == "已确认 1 次 · 早安 Windows 2026" && main.Completed >= 2 :
                        result == "等待输入" && main.Completed == 0 && main.LastNotice.Contains("已停止");
                    var line = $"ok={ok} primaryUnchanged={before == Pointer()} panel={main.IsVisible} steps={main.Completed} {main.LastNotice}";
                    if (!ok || !main.IsVisible) throw new InvalidOperationException(line);
                    File.WriteAllText(mode[2..] + ".txt", line);
                }
            }
            catch (Exception ex) { code = 1; File.WriteAllText(mode[2..] + ".txt", ex.GetType().Name + " " + ex.Message); }
            finally
            {
                if (child != null && !child.HasExited) child.CloseMainWindow();
                app.Shutdown(code);
            }
        };
        return app.Run(main);
    }
    // The test is local. Never inspect an existing Notepad session or transmit its UI labels.
    static async Task Notepad()
    {
        if (Process.GetProcessesByName("notepad").Length != 0) throw new InvalidOperationException("记事本正在使用，已跳过。");
        var id = "sky-mvp-" + Guid.NewGuid().ToString("N");
        var file = Path.Combine(Path.GetTempPath(), id + ".txt");
        const string sample = "光标二号 · Windows 2026";
        await File.WriteAllTextAsync(file, "", new System.Text.UTF8Encoding(true));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
        start.ArgumentList.Add(file);
        start.Environment.Remove("DEEPSEEK_API_KEY");
        using var proc = Process.Start(start);
        using var timeout = new CancellationTokenSource(15000);
        var ct = timeout.Token;
        Target? t = null;
        while (t == null)
        {
            await Task.Delay(100, ct);
            t = Native.Windows().FirstOrDefault(x => x.Process.Equals("notepad", StringComparison.OrdinalIgnoreCase) && x.Title.Contains(id));
        }
        bool Own() => Pid(t.Handle) == t.Pid && Title(t.Handle).Contains(id);
        var pointer = new PointerWindow();
        try
        {
            await Task.Delay(450, ct);
            if (!Own()) throw new InvalidOperationException("标识已变更");
            await Task.Run(() => AutomationElement.FromHandle(t.Handle).SetFocus(), ct);
            await t.Activate(ct);
            var view = await Task.Run(() => Desktop.Inspect(t, ct), ct);
            var edit = view.Items.Where(x => x.Role == "Document").OrderByDescending(x => x.Rect.Height).FirstOrDefault()
                ?? throw new InvalidOperationException("找不到文档编辑区。");
            var pos = Pointer();
            await pointer.Move(edit.Rect.Center, view.Bounds, ct);
            if (!Own()) throw new InvalidOperationException("测试窗口已更改");
            await pointer.Click(t, edit, ct);
            await Task.Run(() => Desktop.CheckKeyboard(t, edit, ct), ct);
            if (!Own()) throw new InvalidOperationException("测试窗口已更改");
            t.Guard(ct);
            await Agent.SendText(t, edit, sample, ct);
            await Task.Delay(180, ct);
            await Task.Run(() => Desktop.CheckKeyboard(t, edit, ct), ct);
            if (!Own()) throw new InvalidOperationException("测试窗口已更改");
            t.Guard(ct); Key("ctrl+s");
            await Task.Delay(900, ct);
            if (await File.ReadAllTextAsync(file, ct) != sample) throw new InvalidOperationException("回读内容不符。");
            File.WriteAllText("notepad-test.txt", $"ok=True primaryUnchanged={pos == Pointer()} ctrl+s=True Chinese=True");
        }
        finally
        {
            pointer.Close();
            if (Own() && !Title(t.Handle).Contains('*'))
            {
                var content = File.ReadAllText(file);
                if (content is sample or "")
                {
                    using var child = Process.GetProcessById(t.Pid);
                    if (child.MainWindowHandle == t.Handle && child.CloseMainWindow() && child.WaitForExit(1800)) File.Delete(file);
                }
            }
        }
    }
    sealed class CancelProbe(string mode) : IPlanner
    {
        public Window? Other;
        public bool Triggered;
        public async Task<Plan> Next(string goal, Target target, Snapshot snapshot, List<string> history, CancellationToken ct)
        {
            await Task.Delay(140, ct);
            target.Guard(ct);
            Triggered = true;
            if (mode == "--esc-test") TestEscape();
            else
            {
                Other = new Window { Title = "Sky · 焦点测试", Width = 240, Height = 125, Content = "测试焦点切换", WindowStartupLocation = WindowStartupLocation.CenterScreen };
                Other.Show(); Other.Activate();
                // The OS can deny activation from a process started by a hidden test runner.
                // Minimize only the test window to cause an observable loss of foreground.
                if (target.Active) ShowWindowAsync(target.Handle, 6);
            }
            await Task.Delay(1400, ct);
            throw new InvalidOperationException("未停止等待中的任务");
        }
    }
}

