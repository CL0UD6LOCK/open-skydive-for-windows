using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using Button = System.Windows.Controls.Button;
namespace OpenSkydive;

public partial class Hud : Window
{
    public Hud()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Native.Overlay(new WindowInteropHelper(this).Handle);
    }
    public void Status(string message)
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Bottom - Height - 12;
        Current.Text = message;
        if (!IsVisible) Show();
    }
}

public partial class MainWindow : Window
{
    readonly string configured = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")?.Trim() ?? "";
    string KeyValue => Password.Password.Length > 0 ? Password.Password.Trim() : configured;
    Target? selected;
    nint hwnd;
    CancellationTokenSource? run;
    bool changing;
    string? interrupted;
    bool summon;
    internal string LastNotice => Notice.Text;
    internal int Completed { get; private set; }
    internal Target? TestCalculator { get; private set; }
    internal bool Busy => run != null;
    const string Example = "在练习内容中输入“早安 Windows 2026”，然后点击“确认输入”";
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd).AddHook(Hotkey);
            summon = Native.RegisterHotKey(hwnd, 101, 0x4003, 32);
            if (!summon) Shortcut.Text = "快捷键已被占用，可从任务栏打开";
        };
        Loaded += (_, _) =>
        {
            ThreadView.Height = Math.Clamp(SystemParameters.WorkArea.Height - 455, 108, 220);
            UpdateKey(this, new RoutedEventArgs());
            if (KeyValue.Length == 0) Settings.Visibility = Visibility.Visible;
            Goal.Focus();
        };
        SizeChanged += (_, _) =>
        {
            if (!IsLoaded) return;
            var area = SystemParameters.WorkArea;
            if (Top >= area.Top && Top < area.Bottom && Top + ActualHeight > area.Bottom)
                Top = Math.Max(area.Top, area.Bottom - ActualHeight);
        };
        Closed += (_, _) =>
        {
            run?.Cancel();
            Native.UnregisterHotKey(hwnd, 101);
            Native.UnregisterHotKey(hwnd, 102);
        };
    }
    nint Hotkey(nint h, int msg, nint id, nint lp, ref bool handled)
    {
        if (msg != 0x312) return 0;
        if (id == 102 || id == 101 && Busy) { Stop(); handled = true; }
        else if (id == 101)
        {
            if (IsActive && IsVisible) WindowState = WindowState.Minimized;
            else
            {
                var current = Native.GetForegroundWindow();
                var match = Native.Windows().FirstOrDefault(t => t.Handle == current);
                foreground = match;
                Summon();
            }
            handled = true;
        }
        return 0;
    }
    void Summon() { Show(); WindowState = WindowState.Normal; Activate(); Goal.Focus(); }
    void Stop() { interrupted = "已停止。已执行的操作不会自动撤回。"; run?.Cancel(); }
    void Inform(string text, bool fail = false)
    {
        Notice.Text = text;
        Notice.Foreground = fail ? Brushes.Firebrick : Brushes.RoyalBlue;
        Notice.Visibility = Visibility.Visible;
    }
    void UpdateKey(object s, RoutedEventArgs e)
    {
        if (Dot == null || KeyHint == null) return;
        Dot.Fill = KeyValue.Length > 0 ? Brushes.SeaGreen : Brushes.DarkOrange;
        KeyHint.Text = Password.Password.Length > 0 ? "使用本次填写的密钥，退出后清除。" :
            configured.Length > 0 ? "正在使用环境变量 DEEPSEEK_API_KEY。填写新密钥仅对本次会话生效。" : "填入 DeepSeek 密钥，仅本次会话使用。也可以设置 DEEPSEEK_API_KEY 后重启。";
    }
    internal bool IsDragPoint(Point p)
    {
        if (p.Y > Header.TranslatePoint(new Point(0, Header.ActualHeight), this).Y + 10) return false;
        for (DependencyObject? node = InputHitTest(p) as DependencyObject; node is Visual; node = VisualTreeHelper.GetParent(node))
            if (node is System.Windows.Controls.Primitives.ButtonBase or TextBox or PasswordBox) return false;
        return true;
    }
    void DragPanel(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !IsDragPoint(e.GetPosition(this))) return;
        e.Handled = true;
        DragMove();
    }
    void VisionChanged(object s, RoutedEventArgs e)
    {
        if (Privacy == null) return;
        bool on = Vision.IsChecked == true;
        Privacy.Foreground = on ? Brushes.SaddleBrown : Brushes.SlateGray;
        Privacy.Text = on ? "本次执行会把所选窗口截图和控件信息发给 DeepSeek，可能包含隐私信息。" : "DeepSeek 会收到近期对话，操作时还会收到控件信息。默认不发截图。";
    }
    void Settings_Click(object s, RoutedEventArgs e)
    {
        if (Busy) return;
        Settings.Visibility = Settings.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        if (Settings.IsVisible) Password.Focus();
    }
    void Minimize_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object s, RoutedEventArgs e) { if (Busy) Stop(); else Close(); }
    void OnKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (Busy) Stop();
            else if (Choices.IsOpen) Choices.IsOpen = false;
            else WindowState = WindowState.Minimized;
        }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && Goal.IsKeyboardFocused)
        {
            e.Handled = true;
            Run_Click(sender, e);
        }
    }
    void GoalChanged(object sender, TextChangedEventArgs e) { if (Hint != null) Hint.Visibility = Goal.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; }
    void Highlight(object s, KeyboardFocusChangedEventArgs e) => InputBox.BorderBrush = Brushes.RoyalBlue;
    void Unhighlight(object s, KeyboardFocusChangedEventArgs e) => InputBox.BorderBrush = Brushes.LightSteelBlue;
    void Pick_Click(object sender, RoutedEventArgs e)
    {
        WindowList.ItemsSource = Native.Windows(); WindowList.SelectedIndex = -1; Choices.IsOpen = true;
    }
    void Choose(object s, SelectionChangedEventArgs e)
    {
        if (WindowList.SelectedItem is not Target t) return;
        SelectTarget(t); Choices.IsOpen = false; Goal.Focus();
    }
    internal void SelectTarget(Target t)
    {
        if (t.Handle != selected?.Handle)
        {
            Vision.IsChecked = false;
            if (Goal.Text == Example) Goal.Clear();
            Hint.Text = "想让我在这个窗口做什么？";
        }
        selected = t; TargetTitle.Text = t.Display; Notice.Visibility = Visibility.Collapsed;
    }
    async void Practice_Click(object s, RoutedEventArgs e)
    {
        if (changing || Busy) return;
        Choices.IsOpen = false; changing = true;
        try
        {
            using var p = App.OpenPractice();
            SelectTarget(await App.FindPractice(p, CancellationToken.None));
            Goal.Text = Example;
            Goal.CaretIndex = Goal.Text.Length;
            Summon();
        }
        catch (Exception ex) { Inform(ex.Message, true); }
        finally { changing = false; }
    }
    async void Launch_Click(object s, RoutedEventArgs e)
    {
        if (changing || Busy) return;
        Choices.IsOpen = false; changing = true;
        try
        {
            var calc = (string)((Button)s).Tag == "calc";
            SelectTarget(calc ? await Calculator.Launch(CancellationToken.None) : await LaunchNotepad(CancellationToken.None));
            Hint.Text = calc ? "例如，计算根号 30，保留 3 位小数" : "例如，用计算器算根号 30，保留 3 位小数写入记事本";
            Summon();
        }
        catch (Exception ex) { Inform(ex.Message, true); }
        finally { changing = false; }
    }
    bool Approve(string action, Native.Pt? point, CancellationToken ct)
    {
        var dialog = new Confirmation(currentTask!.Title, action, point);
        if (point is { } p && WindowImage.IsWpf(Native.WindowFromPoint(p)))
            dialog.PlaceOver(Native.Bounds(currentTask.Handle));
        return dialog.Ask(ct);
    }
    async void Run_Click(object s, RoutedEventArgs e) { if (Busy) Stop(); else await Start(); }
    internal async Task Start(string? command = null, IPlanner? testPlanner = null, Uri? webFixture = null)
    {
        if (Busy || changing) return;
        if (command != null) Goal.Text = command;
        var goal = Goal.Text.Trim();
        var web = selected == null ? Destination.FromGoal(goal) : null;
        Browser? browser = null;
        if (web?.OpenOnly != true && testPlanner == null && KeyValue.Length == 0) { Settings.Visibility = Visibility.Visible; Password.Focus(); Inform("请先填写 DeepSeek API Key。", true); return; }
        if (goal.Length == 0) { Inform("请输入要执行的任务。"); return; }
        if (!Native.RegisterHotKey(hwnd, 102, 0x4000, 27))
        {
            Inform("Esc 被其他程序占用，无法启用紧急停止。请释放快捷键。", true); return;
        }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        run = cts; interrupted = null; Completed = 0;
        var watch = Stopwatch.StartNew();
        var hud = new Hud();
        var model = new DeepSeek(KeyValue, turns, s => { if (IsVisible) Inform(s); else hud.Status(s); });
        var target = selected;
        bool vision = Vision.IsChecked == true;
        async Task<Target> Switch(string name, CancellationToken ct)
        {
            var app = WorkspaceApps.Requested(name, goal);
            var next = await Resolve(app, goal, ct);
            currentTask = next;
            return next;
        }
        var agent = new Agent(testPlanner ?? model, hud.Status, Approve, vision, Switch);
        Vision.IsChecked = false;
        var monitor = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        monitor.Tick += (_, _) =>
        {
            if (!agent.Confirming && !agent.Switching && !cts.IsCancellationRequested && (agent.ActiveTarget ?? target)?.Active == false)
            {
                interrupted = "已停止，目标窗口失去焦点。"; cts.Cancel();
            }
        };
        Settings.Visibility = Visibility.Collapsed;
        Goal.IsReadOnly = true; Options.IsEnabled = false; SendLabel.Text = "停止";
        Message(goal, true);
        try
        {
            bool automatic = target == null;
            bool openOnly = false;
            if (webFixture != null && web == null) throw new InvalidOperationException("测试的站点解析失败。");
            if (web != null)
            {
                var address = webFixture ?? web.Address;
                Inform("正在启动浏览器…");
                target = await Browser.Launch(address, cts.Token, webFixture == null ? null : Path.Combine(Path.GetDirectoryName(webFixture.LocalPath)!, "profile"), web.Preferred);
                if (webFixture != null)
                {
                    TestBrowser = target;
                    if (!target.Active)
                        await Task.Run(() => System.Windows.Automation.AutomationElement.FromHandle(target.Handle).SetFocus(), cts.Token);
                }
                openOnly = web.OpenOnly;
                if (address != null) browser = new Browser(address);
            }
            else if (automatic)
            {
                Inform("正在思考…");
                var decision = await model.Decide(goal, cts.Token);
                if (decision.Mode == "reply" && !string.IsNullOrWhiteSpace(decision.Answer))
                {
                    Reply(goal, decision.Answer);
                    return;
                }
                Inform("正在定位应用…");
                if (decision.Mode == "website")
                {
                    if (!Uri.TryCreate("https://" + decision.App + "/", UriKind.Absolute, out var address) ||
                        !Browser.PublicHttps(address) || address.Host != decision.App)
                        throw new InvalidOperationException("没有确认网站地址，请提供网址。");
                    var kind = Destination.Requested(goal) ?? Browser.DefaultKind();
                    if (!new Confirmation("确认网站地址", $"是否在 {kind} 中打开 {address.Host}？", null).Ask(cts.Token))
                        throw new InvalidOperationException("未批准访问，已停止。");
                    web = new Destination(address, decision.OpenOnly, kind);
                    target = await Browser.Launch(address, cts.Token, preferred: kind);
                    browser = new Browser(address);
                    openOnly = decision.OpenOnly;
                }
                else
                {
                    if (decision.Mode is not ("operate" or "open")) throw new JsonException();
                    openOnly = decision.Mode == "open";
                    target = await Resolve(decision.App, goal, cts.Token);
                }
            }
            if (target == null) throw new InvalidOperationException("找不到目标。");
            currentTask = target;
            if (automatic && vision && !openOnly && !Approve("将此窗口截图发给 DeepSeek", null, cts.Token))
                throw new InvalidOperationException("未允许发送截图，已停止。");
            if (openOnly && web == null)
            {
                await target.Activate(cts.Token);
                previous = target;
                Reply(goal, "已打开 " + target.Process + "。");
                return;
            }
            Inform("正在操作 " + target.Process + "…");
            await target.Activate(cts.Token);
            Hide();
            monitor.Start();
            if (browser != null) await browser.WaitReady(target, cts.Token);
            if (!openOnly) await agent.Run(target, goal, cts.Token, browser);
            monitor.Stop();
            target = agent.ActiveTarget ?? target;
            var report = $"已执行 {agent.Count} 步   ·   {watch.Elapsed.TotalSeconds:0.0} 秒";
            previous = target;
            var summary = openOnly ? "已打开 " + (web?.Address?.Host ?? target.Process) : agent.Outcome ?? agent.CalculationReport ?? "已操作 " + target.Process;
            if (agent.CalculationReport != null && target.Process.Equals("Notepad", StringComparison.OrdinalIgnoreCase) && agent.DidWrite)
                summary += "\n已写入记事本";
            Reply(goal, openOnly ? summary : summary + "\n" + report);
            hud.Status(openOnly ? summary : report);
            await Task.Delay(850);
            if (web != null && target.Active && !(agent.Outcome?.Contains("未能") ?? false))
            {
                ShowActivated = false; WindowState = WindowState.Minimized; Show(); ShowActivated = true;
            }
        }
        catch (Exception ex)
        {
            var reason = ex switch
            {
                OperationCanceledException => interrupted ?? (cts.IsCancellationRequested ? "任务达到 120 秒上限，已停止。" : "已停止当前操作。"),
                TimeoutException => "控件响应超时，已停止，未重试。",
                JsonException => "模型返回格式不正确，请简化指令。",
                System.Net.Http.HttpRequestException => "无法连接 DeepSeek，请检查网络。",
                System.Windows.Automation.ElementNotAvailableException => "控件已改变，请重新下达指令。",
                _ => ex.Message
            };
            var progress = browser != null && target != null
                ? $"（已打开浏览器，已执行 {agent.Count} 步页面操作）"
                : $"（已执行 {agent.Count} 步）";
            Inform(reason + progress + agent.Progress, true);
        }
        finally
        {
            Completed = agent.Count;
            if (command != null && agent.NewCalculator != null) TestCalculator = agent.NewCalculator;
            monitor.Stop(); Native.UnregisterHotKey(hwnd, 102);
            hud.Close(); run = null; currentTask = null;
            Goal.IsReadOnly = false; Options.IsEnabled = true; SendLabel.Text = "发送";
            if (IsLoaded && !IsVisible)
            {
                if (Native.GetForegroundWindow() == target?.Handle) Summon();
                else { ShowActivated = false; Show(); ShowActivated = true; }
            }
            if (IsActive) Goal.Focus();
        }
    }
    internal void RenderTo(string path)
    {
        UpdateLayout();
        var img = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
        img.Render(this);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(img));
        using var output = File.Create(path); enc.Save(output);
    }
}
