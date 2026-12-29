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
    bool allowPrompt;
    bool changing;
    string? interrupted;
    bool summon;
    internal string LastNotice => Notice.Text;
    internal int Completed { get; private set; }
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
            UpdateKey(this, new RoutedEventArgs());
            if (KeyValue.Length == 0) Settings.Visibility = Visibility.Visible;
            Goal.Focus();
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
                if (match != null) SelectTarget(match);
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
    void DragPanel(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && !e.Handled) DragMove();
    }
    void Settings_Click(object s, RoutedEventArgs e)
    {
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
            if (Goal.Text == Example) Goal.Clear();
            Hint.Text = "想让我在这个窗口做什么？";
        }
        selected = t; TargetTitle.Text = t.Display; Notice.Visibility = Visibility.Collapsed;
    }
    async void Practice_Click(object s, RoutedEventArgs e)
    {
        if (changing || Busy) return;
        changing = true;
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
        changing = true;
        try
        {
            string name = (string)((Button)s).Tag;
            bool calc = name == "calc";
            string[] wanted = calc ? ["CalculatorApp", "Calculator", "win32calc"] : ["Notepad"];
            var before = Native.Windows().Select(t => t.Handle).ToHashSet();
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, calc ? "calc.exe" : "notepad.exe")) { UseShellExecute = false };
            info.Environment.Remove("DEEPSEEK_API_KEY");
            using var p = Process.Start(info);
            for (int i = 0; i < 50; i++)
            {
                await Task.Delay(110);
                var t = Native.Windows().FirstOrDefault(w => wanted.Contains(w.Process, StringComparer.OrdinalIgnoreCase)
                    && (!before.Contains(w.Handle) || w.Handle == Native.GetForegroundWindow()));
                if (t != null)
                {
                    SelectTarget(t);
                    Hint.Text = calc ? "例如，计算 38 加 27" : "例如，输入一段周末计划";
                    Summon(); return;
                }
            }
            Inform("请从目标窗口列表选择刚打开的应用。", true);
        }
        catch (Exception ex) { Inform(ex.Message, true); }
        finally { changing = false; }
    }
    bool Approve(string action)
    {
        allowPrompt = true;
        try
        {
            return MessageBox.Show($"即将对 {selected?.Title} 执行\n\n{action}\n\n是否继续？", "OpenSkydive · 确认操作",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        finally { allowPrompt = false; }
    }
    async void Run_Click(object s, RoutedEventArgs e) => await Start();
    internal async Task Start(string? command = null, IPlanner? testPlanner = null)
    {
        if (Busy || changing) return;
        if (command != null) Goal.Text = command;
        var goal = Goal.Text.Trim();
        if (testPlanner == null && KeyValue.Length == 0) { Settings.Visibility = Visibility.Visible; Password.Focus(); Inform("请先填写 DeepSeek API Key。", true); return; }
        if (selected is not { } target) { Inform("先选择一个窗口，或点击「打开练习场」。"); return; }
        if (goal.Length == 0) { Inform("请输入要执行的任务。"); return; }
        if (!Native.RegisterHotKey(hwnd, 102, 0x4000, 27))
        {
            Inform("Esc 被其他程序占用，无法启用紧急停止。请释放快捷键。", true); return;
        }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        run = cts; interrupted = null; Completed = 0;
        var watch = Stopwatch.StartNew();
        var hud = new Hud();
        var agent = new Agent(testPlanner ?? new DeepSeek(KeyValue), hud.Status, Approve);
        var monitor = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        monitor.Tick += (_, _) =>
        {
            if (!allowPrompt && !cts.IsCancellationRequested && !target.Active)
            {
                interrupted = "已停止，目标窗口失去焦点。"; cts.Cancel();
            }
        };
        try
        {
            await target.Activate(cts.Token);
            Hide();
            monitor.Start();
            await agent.Run(target, goal, cts.Token);
            monitor.Stop();
            var report = $"已执行 {agent.Count} 步   ·   {watch.Elapsed.TotalSeconds:0.0} 秒";
            Inform(report + "   ·   请检查窗口结果");
            hud.Status(report);
            await Task.Delay(850);
        }
        catch (Exception ex)
        {
            var reason = ex switch
            {
                OperationCanceledException => interrupted ?? (cts.IsCancellationRequested ? "任务超时，已停止。" : "已取消本次操作。"),
                TimeoutException => "控件响应超时，已停止，未重试。",
                JsonException => "模型返回格式不正确，请简化指令。",
                System.Net.Http.HttpRequestException => "无法连接 DeepSeek，请检查网络。",
                System.Windows.Automation.ElementNotAvailableException => "控件已改变，请重新下达指令。",
                _ => ex.Message
            };
            Inform(reason + $"（已执行 {agent.Count} 步）", true);
        }
        finally
        {
            Completed = agent.Count;
            monitor.Stop(); Native.UnregisterHotKey(hwnd, 102);
            hud.Close(); run = null;
            if (IsLoaded)
            {
                if (Native.GetForegroundWindow() == target.Handle) Summon();
                else { ShowActivated = false; Show(); ShowActivated = true; }
            }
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

