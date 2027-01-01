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
    string? lastEndpoint;
    Target? fixtureTarget;
    nint hwnd;
    ForegroundTracker? tracker;
    CancellationTokenSource? run;
    string? interrupted;
    bool summon;
    internal string LastNotice => Notice.Text;
    string? failureHint;
    internal int Completed { get; private set; }
    internal Target? TestCalculator { get; private set; }
    internal Target? TestImageTarget { get; private set; }
    internal Exception? TestError { get; private set; }
    internal bool Busy => run != null;
    public MainWindow()
    {
        InitializeComponent();
        ToolTipOpening += (_, e) => { if (Busy) e.Handled = true; };
        InitApi();
        InitUpdates();
        LanguageChoice.SelectedIndex = UiLang.English ? 1 : 0;
        LanguageChoice.SelectionChanged += (_, _) =>
        {
            if (LanguageChoice.SelectedIndex < 0) return;
            var saved = UiLang.Set(LanguageChoice.SelectedIndex == 1, true);
            EndVoice();
            StopSpeech();
            ClearFailure();
            Notice.Visibility = Visibility.Collapsed;
            UpdateVisionMode();
            UpdateSend();
            UpdateKey(this, new RoutedEventArgs());
            ChatText.Text = Conversation.IsVisible ? UiLang.Pick("收起","Hide") : UiLang.Pick("对话","Chat");
            if (!summon) Shortcut.Text = UiLang.Pick("快捷键已被占用，可从任务栏打开","Hotkey unavailable. Open from the taskbar.");
            if (pendingUpdate == null && checking == null) VersionText.Text = "v" + ReleaseUpdates.Current;
            if (pendingUpdate != null) VersionText.Text = "v"+pendingUpdate.Value.Info.Version+UiLang.Pick(" · 退出后安装"," · Installs on exit");
            UpdateButton.Content = pendingUpdate == null ? UiLang.Pick("检查更新","Check for updates") : UiLang.Pick("退出并更新","Quit and update");
            if (!saved) Inform(UiLang.Pick("无法保存语言设置。","Language changed for this session only."), true);
        };
        Goal.PreviewMouseLeftButtonDown += (_, _) => PauseForEdit();
        AutoVision.IsChecked = TogglePreference.Vision.Enabled;
        UseSystemDrag.IsChecked = TogglePreference.Drag.Enabled;
        UseSystemDrag.Click += (_, _) =>
        {
            if (!TogglePreference.Drag.Save(UseSystemDrag.IsChecked == true))
                Inform(UiLang.Pick("无法保存设置，本次选择仅在当前会话生效。", "Settings could not be saved. Session only."), true);
        };
        UpdateVisionMode();
        AutoVision.Click += (_, _) =>
        {
            UpdateVisionMode();
            if (!TogglePreference.Vision.Save(AutoVision.IsChecked == true))
                Inform(UiLang.Pick("无法保存设置，本次选择仅在当前会话生效。", "Settings could not be saved. Session only."), true);
        };
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            EnableGlass();
            tracker = new ForegroundTracker(RememberForeground);
            RememberForeground(Native.GetForegroundWindow());
            HwndSource.FromHwnd(hwnd).AddHook(Hotkey);
            RecentImage.AddClipboardFormatListener(hwnd);
            summon = Native.RegisterHotKey(hwnd, 101, 0x4003, 32);
            if (!summon) Shortcut.Text = UiLang.Pick("快捷键已被占用，可从任务栏打开", "Hotkey unavailable. Open from the taskbar.");
        };
        Loaded += (_, _) =>
        {
            PackagedApps.Warm();
            ThreadView.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 360, 120, ThreadView.MaxHeight);
            if (!Ready(out _)) Settings.Visibility = Visibility.Visible;
            // A non-activating Show can finish loading after the target
            // already owns the keyboard. Do not pull focus back to our bar.
            if (IsActive) Goal.Focus();
        };
        LocationChanged += (_, _) => CheckPanelOverlap();
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(CheckPanelOverlap);
        SizeChanged += (_, _) =>
        {
            CheckPanelOverlap();
            if (!IsLoaded || Busy || Settings.Visibility != Visibility.Visible &&
                Tools.Visibility != Visibility.Visible) return;
            var area = SystemParameters.WorkArea;
            if (Top >= area.Top && Top < area.Bottom && Top + ActualHeight > area.Bottom)
                Top = Math.Max(area.Top, area.Bottom - ActualHeight);
        };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized && !Busy) { EndVoice(); StopSpeech(); } };
        Deactivated += (_, _) => { if (!Busy && (Listening || startingVoice)) EndVoice(); };
        Closed += (_, _) =>
        {
            revealDelay?.Stop();
            run?.Cancel();
            tracker?.Dispose();
            EndVoice(); StopSpeech();
            RecentImage.RemoveClipboardFormatListener(hwnd);
            Native.UnregisterHotKey(hwnd, 101);
            Native.UnregisterHotKey(hwnd, 102);
        };
    }
    DateTime clipboardAt, captureAt;
    FileHit? priorFile;
    nint Hotkey(nint h, int msg, nint id, nint lp, ref bool handled)
    {
        if (msg == 0x031D) clipboardAt = DateTime.UtcNow; // WM_CLIPBOARDUPDATE, no access to data
        if (msg == 0x0006 && (id.ToInt64() & 0xffff) != 0 && lp != 0) RememberForeground(lp);
        if (msg != 0x312) return 0;
        if (id == 102) { Stop(); handled = true; }
        else if (id == 101 && Busy) { PauseForEdit(); Summon(); handled = true; }
        else if (id == 101)
        {
            if (IsActive && IsVisible) WindowState = WindowState.Minimized;
            else
            {
                RememberForeground(Native.GetForegroundWindow());
                Summon();
            }
            handled = true;
        }
        return 0;
    }
    void Summon() { Show(); WindowState = WindowState.Normal; Activate(); Goal.Focus(); }
    void Stop()
    {
        pendingChoice = null;
        ClearRevisions();
        interrupted = UiLang.Pick("已停止。已执行的操作不会自动撤回。", "Stopped. Actions already taken remain in effect.");
        run?.Cancel();
        if (!Busy) { Inform(interrupted); UpdateSend(); EndVoice(); }
    }
    void ClearFailure()
    {
        if (failureHint == null) return;
        failureHint = null;
        Goal.ToolTip = null;
        System.Windows.Automation.AutomationProperties.SetHelpText(Goal, "");
        UpdateSend();
    }
    internal void Inform(string text, bool fail = false, string? summary = null)
    {
        Notice.Text = text;
        if (fail)
        {
            Notice.Visibility = Visibility.Collapsed;
            failureHint = summary ?? text;
            Goal.ToolTip = text;
            System.Windows.Automation.AutomationProperties.SetHelpText(Goal, text);
            UpdateSend();
            return;
        }
        ClearFailure();
        Notice.Foreground = Brushes.RoyalBlue;
        Notice.Visibility = Visibility.Visible;
    }
    internal bool IsDragPoint(Point p)
    {
        if (p.Y > Header.TranslatePoint(new Point(0, Header.ActualHeight), this).Y + 2) return false;
        for (DependencyObject? node = InputHitTest(p) as DependencyObject; node is Visual; node = VisualTreeHelper.GetParent(node))
            if (node is System.Windows.Controls.Primitives.ButtonBase or TextBox or PasswordBox or ComboBox or ScrollViewer) return false;
        return true;
    }
    void DragPanel(object sender, MouseButtonEventArgs e)
    {
        // Popup input can tunnel through its owner. Hit-testing the panel at
        // that screen point sees the background beneath the item instead.
        if (e.LeftButton != MouseButtonState.Pressed || e.OriginalSource is not DependencyObject origin ||
            PresentationSource.FromDependencyObject(origin) != PresentationSource.FromVisual(this) ||
            !IsDragPoint(e.GetPosition(this))) return;
        e.Handled = true;
        PauseForEdit();
        DragMove();
    }
    void UpdateVisionMode()
    {
        bool auto = AutoVision.IsChecked == true;
        ModeLabel.Text = auto ? UiLang.Pick("自动视觉", "Auto vision") : UiLang.Pick("仅控件", "Controls only");
        ModeLabel.ToolTip = auto ? UiLang.Pick("自动选窗口，控件不足时向当前服务 发送目标窗口截图。可在设置关闭。", "Choose windows automatically. Screenshots may go to the provider when controls are insufficient.") : UiLang.Pick("自动选窗口，仅使用控件，不发送截图。", "Automatic window selection. No screenshots sent.");
    }
    void Settings_Click(object s, RoutedEventArgs e)
    {
        if (Busy) return;
        Tools.Visibility = Visibility.Collapsed;
        EndVoice(); StopSpeech();
        SetConversation(false);
        Settings.Visibility = Settings.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        if (Settings.IsVisible) Password.Focus(); else Goal.Focus();
    }
    void Minimize_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object s, RoutedEventArgs e) { if (Busy) Stop(); else Close(); }
    void OnKeys(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.M or Key.H)
        {
            e.Handled = true;
            if (e.Key == Key.M) Voice_Click(sender, e); else Chat_Click(sender, e);
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (Service.IsDropDownOpen || ModelName.IsDropDownOpen || LanguageChoice.IsDropDownOpen) return;
            e.Handled = true;
            if (Busy || revisions.Count != 0 || pausedWorkflow != null) Stop();
            else if (speaker != null) StopSpeech();
            else if (Listening || startingVoice) EndVoice();
            else if (Tools.IsVisible) Tools.Visibility = Visibility.Collapsed;
            else if (Settings.IsVisible) Settings_Click(sender, e);
            else if (Conversation.IsVisible) SetConversation(false);
            else WindowState = WindowState.Minimized;
        }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && Goal.IsKeyboardFocused)
        {
            e.Handled = true;
            Run_Click(sender, e);
        }
    }
    void GoalChanged(object sender, TextChangedEventArgs e)
    {
        if (Goal.Text.Length != 0) ClearFailure();
        if (Goal.Text.Length == 0) spokenDraft = false;
        else if (Busy) PauseForEdit();
        UpdateSend();
    }
    void Running(bool busy)
    {
        Goal.IsReadOnly = busy && !live;
        Mic.IsEnabled = !busy || live;
        AutoVision.IsEnabled = !busy;
        UseSystemDrag.IsEnabled = UseSystemMouse.IsEnabled = !busy;
        HideDuringControl.IsEnabled = !busy;
        UpdateSend();
    }
    // Acceptance tests supply their own synthetic target. Interactive runs always resolve it.
    internal void SelectTarget(Target t) => fixtureTarget = t;
    async void Run_Click(object s, RoutedEventArgs e)
    {
        if (!Busy) { await Start(); return; }
        if (string.IsNullOrWhiteSpace(Goal.Text)) { Stop(); return; }
        SubmitUpdate(Goal.Text);
        Goal.Clear();
    }
    internal async Task Start(string? command = null, IPlanner? testPlanner = null, Uri? webFixture = null, bool interactive = false)
    {
        if (Busy || startingVoice) return;
        live = command == null || interactive;
        var closures = new CloseBudget();
        do
        {
            var next = queued;
            queued = null;
            editing = finished = false;
            await Segment(command, testPlanner, webFixture, next, closures);
        } while (queued != null && IsLoaded);
    }
    async Task Segment(string? command, IPlanner? testPlanner, Uri? webFixture, string? next, CloseBudget closures)
    {
        StopSpeech();
        if (command != null && next == null) Goal.Text = command;
        var goal = next ?? Goal.Text.Trim();
        if (command == null && next == null && LocalMemory(goal)) return;
        var selected = command == null ? null : fixtureTarget;
        var tabClose = TabCloseRequest.Parse(goal);
        TaskStage[]? stages = null;
        WorkPhase[]? workflow = null;
        var web = selected == null && tabClose == null && !TabCloseRequest.MentionsTabClosure(goal) ? Destination.FromGoal(goal) : null;
        Browser? browser = null;
        var api = CurrentApi();
        if (tabClose == null && web?.OpenOnly != true && testPlanner == null && !Ready(out var apiError))
        {
            Settings.Visibility = Visibility.Visible;
            Inform(apiError, true);
            return;
        }
        if (lastEndpoint != null && lastEndpoint != api.BaseUrl)
        {
            if (captureCard != null) Messages.Children.Remove(captureCard);
            captureCard = null;
            priorFile = null;
            turns.Clear();
            revisions.Clear();
            pausedWorkflow = null;
            pendingChoice = null;
            previous = null;
            previousBrowser = null;
        }
        lastEndpoint = api.BaseUrl;
        var requestedAt = DateTime.UtcNow;
        var reference = RecentImage.Pin(goal, LastCapture, captureAt, clipboardAt);
        ImageCopy? imageCopy = null;
        var resume = WorkflowPause.Continue(goal) ? pausedWorkflow : null;
        WorkflowPause? retryLookup = null;
        if (goal.Length == 0) { Inform(UiLang.Pick("请输入要执行的任务。", "Enter a task first."), true); return; }
        if (!Native.RegisterHotKey(hwnd, 102, 0x4000, 27))
        {
            Inform(UiLang.Pick("Esc 被其他程序占用，无法启用紧急停止。请释放快捷键。", "Esc is in use by another app. Free it to enable emergency stop."), true); return;
        }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        run = cts; interrupted = null; Completed = 0;
        ClearFailure();
        var watch = Stopwatch.StartNew();
        voiceTurn = Listening || spokenDraft;
        if (live && next == null) Goal.Clear();
        var hud = activeHud = new Hud();
        void Status(string message)
        {
            if (live) { if (!editing) Inform(message); }
            else hud.Status(Listening ? UiLang.Pick("听取中  ·  ", "Listening  ·  ") + message : message);
        }
        var model = new DeepSeek(api.Key, turns, Status, revisions: revisions.ToArray())
        {
            Api = api,
            Skills = memory.Data.Enabled ? SkillLibrary.Local : null,
            Preferences = command == null ? memory.Context : [],
            PriorFile = priorFile,
            ForegroundTarget = foregroundAnchor.Match(Native.Windows())?.Process ?? ShellDesktop.Identity(foregroundAnchor),
            RecentTarget = previous != null && Native.Pid(previous.Handle)==previous.Pid
                ? previous.Shell != null ? "desktop" : previous.Process : null
        };
        var target = selected;
        AppOption? opened = null;
        bool tableTask = false;
        bool vision = AutoVision.IsChecked == true && command == null;
        async Task<Target> Switch(Step change, CancellationToken ct)
        {
            var decision = new Decision("operate", change.Text, Mention: change.Mention, Aliases: change.Aliases)
                { Inferred = change.Inferred };
            if (decision.Inferred) return await ResolveInferred(decision, goal, ct);
            if (AppCatalog.ProductNames(goal, decision).Length > 0)
                return await Resolve(change.Text, goal, ct, decision);
            return await Resolve(WorkspaceApps.Requested(change.Text, goal), goal, ct);
        }
        var previousTurn = turns.LastOrDefault();
        List<AppOption> phaseOptions = [];
        var flowState = resume?.State ?? new WorkflowState();
        TextBox? checklist=null;
        int phaseIndex=resume?.Results.Length ?? 0;
        void ProgressPlan(int current, bool interrupted=false)
        {
            if (!live || workflow==null) return;
            phaseIndex=current;
            var lines = workflow.Select((part,i) =>
            {
                var label=part.Text.ReplaceLineEndings(" ");
                if (label.Length>64)
                {
                    int end=char.IsHighSurrogate(label[63]) ? 63 : 64;
                    label=label[..end]+"…";
                }
                var mark = i<current ? "✓" : i>current ? "·" : interrupted ? "–" : "›";
                return $"{mark}  {label}";
            });
            string text = UiLang.Pick("执行计划","Plan") + $"  {current}/{workflow.Length}\n" + string.Join("\n",lines);
            if (checklist==null) checklist=Message(text,false);
            else checklist.Text=text;
        }
        Task<Target> LocatePhase(WorkPhase phase, CancellationToken ct) =>
            ResolvePhase(phase,flowState,phaseOptions,model,ct);
        var agent = new Agent(testPlanner ?? model, Status, vision, Switch)
            { Avoid = Avoid, Reveal = RevealPanel, SystemMouse = UseSystemMouse.IsChecked == true,
              SystemDragOnly = UseSystemDrag.IsChecked == true, Closures = resume?.Closures ?? closures,
              WorkflowState = flowState, PhaseChanged = i => ProgressPlan(i), PreviewCapture = AddCaptureCard,
              PreviewDrawing = pixels => ShowImageCard(pixels,UiLang.Pick("画作","Drawing")),
              ContinuousPhase = handle => {
                  continuousTarget=handle;
                  if (handle==0 && HideDuringControl.IsChecked!=true)
                  {
                      hiddenDuringControl=false;
                      RevealPanel();
                  }
                  else CheckPanelOverlap();
              },
              RenewTimeout = () => cts.CancelAfter(TimeSpan.FromSeconds(120)) };
        var foregroundWatch = new ForegroundWatch();
        var monitor = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        monitor.Tick += (_, _) =>
        {
            if (!hiddenDuringControl) CheckPanelOverlap();
            var owner = agent.FocusOwner;
            if (owner.ExpectedFocusChange || cts.IsCancellationRequested || (owner.ActiveTarget ?? target) is not { } active) return;
            var foreground = Native.GetForegroundWindow();
            if (foregroundWatch.Lost(active, foreground, Environment.TickCount64))
            {
                if (live && foreground == hwnd) PauseForEdit();
                else { interrupted = UiLang.Pick("已停止，目标窗口失去焦点。", "Stopped. The target window lost focus."); cts.Cancel(); }
            }
        };
        Settings.Visibility = Visibility.Collapsed;
        Tools.Visibility = Visibility.Collapsed;
        Running(true);
        Message(goal, true);
        try
        {
            bool automatic = target == null;
            bool openOnly = false;
            var pending = pendingChoice;
            pendingChoice = null;
            if (pending != null && tabClose == null && web == null)
            {
                Status(UiLang.Pick("正在核对刚才的候选…", "Checking previous matches…"));
                var choice = await model.Choose(pending, goal, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                switch (choice.Mode)
                {
                    case "cancel":
                        Reply(goal, UiLang.Pick("已取消，没有关闭任何标签页。", "Cancelled. No tabs closed."));
                        return;
                    case "new":
                        break;
                    case "clarify":
                        if (pending.Expired) throw new InvalidOperationException(UiLang.Pick("上次的候选已过期，未操作。", "Previous matches expired. No action taken."));
                        pendingChoice = pending;
                        Reply(goal, pending.Question);
                        return;
                    default:
                        var selection = pending.Bind(goal, choice);
                        target = pending.Window;
                        tabClose = new(target.Process, null, Selection: selection);
                        break;
                }
            }
            if (webFixture != null && web == null) throw new InvalidOperationException("测试的站点解析失败。");
            if (tabClose != null)
            {
                target ??= tabClose.Resolve(foregroundId);
            }
            else if (web != null)
            {
                var address = webFixture ?? web.Address;
                Inform(UiLang.Pick("正在启动浏览器…", "Starting browser…"));
                var fixtureDir = webFixture == null ? null : Path.GetDirectoryName(webFixture.LocalPath);
                target = await Browser.Launch(address, cts.Token, fixtureDir == null ? null : Path.Combine(fixtureDir, "profile"),
                    web.Preferred, Path.GetFileName(fixtureDir));
#if DEVTOOLS
                if (webFixture != null)
                {
                    TestBrowser = target;
                    await Acceptance.FocusTest(target, cts.Token);
                }
#endif
                openOnly = web.OpenOnly;
                if (address != null) browser = new Browser(address);
            }
            else if (automatic && resume != null)
            {
                if (resume.Uncertain) throw new InvalidOperationException(UiLang.Pick(
                    "暂停前的动作可能已生效，请指定下一步，未重放。", "An action may have taken effect. Specify the next step to avoid replay.") +
                    (resume.Sessions.Count > 0 ? UiLang.Pick(" 先前启动的操作可能仍在运行。", " An earlier activity may still be running.") : ""));
                workflow = resume.Phases;
                ProgressPlan(phaseIndex);
                if (resume.RetryLookup)
                {
                    var checkpoint = resume;
                    resume = await checkpoint.ResolveRetry(async (part, token) =>
                    {
                        // File verification runs before we reach this callback.
                        // Retain the checkpoint if the client is still unavailable.
                        retryLookup = checkpoint;
                        phaseOptions = await Task.Run(() => AppCatalog.Discover(part.Text, token), token);
                        return await LocatePhase(part, token);
                    }, cts.Token);
                }
                target = resume.Foreground;
            }
            else if (automatic)
            {
                Inform(UiLang.Pick("正在思考…", "Thinking…"));
                PackagedApps.Warm();
                var draft = model.PendingSend(goal);
                if (draft == null && DirectMessage.IsSubmitFollowup(goal) && previousTurn != null &&
                    DirectMessage.Parse(previousTurn.User) != null)
                    throw new InvalidOperationException(UiLang.Pick("上一轮没有可核实的未发草稿，未重复发送。", "No verified unsent draft from the previous request. Nothing sent."));
                var options = draft == null ? await Task.Run(() => AppCatalog.Discover(goal, cts.Token), cts.Token) : [];
                var decision = draft == null ? await model.Decide(goal, cts.Token, options) : new Decision("operate", "last");
                cts.Token.ThrowIfCancellationRequested();
                agent.VisualFirst = decision.Mode == "operate" && decision.Visual;
                agent.Drawing = decision.Mode == "operate" && decision.Drawing;
                agent.TrackMotion = decision.Mode == "operate" && decision.TrackMotion;
                agent.TurnBased = decision.Mode == "operate" && decision.TurnBased;
                if (agent.TurnBased && previous == null && decision.App == "last")
                    decision = decision with { App = "current" };
                agent.NewDocument = decision.Mode == "operate" && decision.NewDocument;
                agent.CloseWindow = decision.Mode == "operate" && decision.CloseWindow;
                if (decision.FindFile is { } query)
                {
                    Status(UiLang.Pick("正在本机查找文件…","Looking for the file locally…"));
                    var hit = await model.LocateFile(goal,query,requestedAt,cts.Token);
                    var source = new LocalDocument(hit.FilePath,decision.OpenOnly) {BoundFile=hit};
                    source.Check();
                    if (decision.LocateOnly)
                    {
                        priorFile=hit;
                        Reply(goal,hit.FilePath,UiLang.Pick("已找到文件 ","Found file ")+source.Name);
                        return;
                    }
                    agent.Document=source;
                    Status(UiLang.Pick("已找到 ","Found ")+source.Name);
                }
                else if (decision.EditImage)
                {
                    if (reference == null || !RecentImage.CanEdit(goal)) throw new JsonException();
                    imageCopy = await reference.Open(decision.OpenOnly, cts.Token);
                    agent.Document = imageCopy.File;
                    Status(imageCopy.Description);
                }
                else if (DesktopImage.Requested(goal, decision))
                {
                    if (decision.Stages is { Length: > 0 })
                        throw new InvalidOperationException(UiLang.Pick("请将截图插入文档作为一次独立操作。", "Request screenshot insertion as a separate task."));
                    Status(UiLang.Pick("正在截取桌面 · 图片仅在本机处理", "Capturing desktop locally…"));
                    agent.UseDesktopImage(await CaptureDesktop(cts.Token));
                    AddCaptureCard((BitmapSource)CaptureThumb.Source);
                }
                else if (decision.Mode == "operate" && decision.InsertDesktopImage)
                    throw new InvalidOperationException(UiLang.Pick("未确认需要截取整个桌面，未截图。", "Full desktop capture was not requested. No screenshot taken."));
                if (decision.Mode == "unsupported")
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(decision.Answer)
                        ? UiLang.Pick("暂不支持这个操作，请换个说法。", "Unsupported action. Try rephrasing.") : decision.Answer);
                if (decision.Mode == "reply" && !string.IsNullOrWhiteSpace(decision.Answer))
                {
                    Reply(goal, decision.Answer);
                    return;
                }
                Inform(UiLang.Pick("正在定位应用…", "Finding the app…"));
                if (decision.Mode == "table" && string.Equals(decision.App, "excel", StringComparison.OrdinalIgnoreCase))
                {
                    tableTask = true;
                    Inform(UiLang.Pick("正在整理表格数据…", "Preparing data…"));
                    var grid = (await model.Table(goal, cts.Token)).Prepare();
                    Inform(UiLang.Pick("正在新建 Excel 工作簿…", "Creating Excel workbook…"));
                    using var book = new ExcelBook();
                    target = await book.Open(cts.Token);
                    if (!live) Hide();
                    monitor.Start();
                    await book.Write(grid, Status, cts.Token);
                    monitor.Stop();
                    previous = target;
                    previousBrowser = null;
                    Reply(goal, grid.Report);
                    hud.Status(UiLang.Pick("Excel 已核对 · 未保存", "Excel verified · Unsaved"));
                    await Task.Delay(700);
                    if (!live && target.Active)
                    {
                        ShowActivated = false; WindowState = WindowState.Minimized; Show(); ShowActivated = true;
                    }
                    return;
                }
                if (decision.Mode == "desktopSteps")
                {
                    stages = TaskStage.Validate(goal, decision);
                    if (stages.Any(s => s.Op == "createdocument"))
                        agent.PriorWindows = Native.Windows().Select(w => w.Handle).ToHashSet();
                    decision = decision with { Mode = "operate", Stages = null };
                }
                if (draft != null)
                {
                    target = draft.Window;
                }
                else if (ShellDesktop.Bind(decision, foregroundAnchor, previous) is { } desktop)
                {
                    target = desktop;
                }
                else if (decision.Mode == "workflow")
                {
                    phaseOptions = options;
                    workflow = WorkPhase.Bind(goal, decision.Workflow);
                    // Capture all deictic targets before opening the first app.
                    // The foreground tracker changes again on pause and resume.
                    ProgressPlan(0);
                    flowState.Pin(workflow,Native.Windows(),foregroundAnchor,previous);
                    target = await LocatePhase(workflow[0], cts.Token);
                }
                else if (stages == null && (decision.Mode == "browserSteps" || decision.Stages is { Length: > 0 } || TaskStage.NeedsSequence(goal)))
                {
                    stages = TaskStage.Validate(goal, decision);
                    target = new TabCloseRequest(TabCloseRequest.BrowserProcess(decision.App), null).Resolve(foregroundId);
                }
                else if (decision.Mode == "tabClose" || decision.Mode == "operate" && TabCloseRequest.MentionsTabClosure(goal) &&
                    TabCloseRequest.IsBrowserName(decision.App))
                {
                    tabClose = TabCloseRequest.FromDecision(goal, decision);
                    target = tabClose.Resolve(foregroundId);
                }
                else if (decision.Mode == "website")
                {
                    if (!Uri.TryCreate("https://" + decision.App + "/", UriKind.Absolute, out var address) ||
                        !Browser.PublicHttps(address) || address.Host != decision.App)
                        throw new InvalidOperationException(UiLang.Pick("没有确认网站地址，请提供网址。", "Please provide the website URL."));
                    var kind = Destination.Requested(goal) ?? Browser.DefaultKind();
                    Inform(UiLang.Pick($"正在用 {kind} 打开 {address.Host}…", $"Opening {address.Host} in {kind}…"));
                    web = new Destination(address, decision.OpenOnly, kind);
                    target = await Browser.Launch(address, cts.Token, preferred: kind);
                    browser = new Browser(address);
                    openOnly = decision.OpenOnly;
                }
                else
                {
                    if (decision.Mode is not ("operate" or "open")) throw new JsonException();
                    agent.Document ??= LocalDocument.From(goal, decision);
                    openOnly = decision.Mode == "open" && agent.Document == null;
                    if (stages is [{ Op: "minimize" or "restore" }] || agent.CloseWindow)
                    {
                        // Window management must never launch a fresh instance.
                        target = await Resolve(decision.App, goal, cts.Token, decision, existingOnly: true);
                    }
                    else if (decision.Inferred && decision.App is not ("current" or "last" or "desktop") && agent.Document == null)
                        target = await ResolveInferred(decision, goal, cts.Token);
                    else
                    {
                        opened = decision.EditImage || decision.FindFile!=null
                            ? await AppCatalog.FileEditor(goal, options, decision, model.RecentTarget, agent.Document!.FilePath, cts.Token)
                            : await AppCatalog.ResolveOption(goal, options, decision, cts.Token);
                        if (agent.Document == null && opened?.Library != true && await model.ResolveLibraryLaunch(goal, decision, cts.Token) is { } launch)
                        {
                            opened = launch.Option;
                            openOnly = launch.Only;
                        }
                        if (opened != null)
                        {
                            Inform(UiLang.Pick($"正在打开 {opened.Name} · {opened.Source}", $"Opening {opened.Name}…"));
                            target = await opened.Open(cts.Token);
                        }
                        else target = await Resolve(revisions.Count > 0 && previous != null && decision.App == "current"
                            ? "last" : decision.App, goal, cts.Token, decision, resolver: model);
                    }
                }
            }
            cts.Token.ThrowIfCancellationRequested();
            if (target == null) throw new InvalidOperationException(UiLang.Pick("找不到目标。", "Target not found."));
            if (stages is [{ Op: "minimize" }] && Native.Pid(target.Handle) == target.Pid && Native.IsIconic(target.Handle))
            {
                Reply(goal, UiLang.Pick("窗口已经最小化。", "The window is already minimized."));
                return;
            }
            if (openOnly && web == null)
            {
                await target.Activate(cts.Token);
                previous = target;
                previousBrowser = null;
                Reply(goal, UiLang.Pick("已打开 ", "Opened ") + (opened is { Source: not "运行中" } ? opened.Name : target.AppLabel) + UiLang.Pick("。", "."));
                return;
            }
            if (!agent.CloseWindow && browser == null && tabClose == null && stages == null && workflow == null &&
                (!Native.IsWindowEnabled(target.Handle) || agent.Document != null))
                target = PopupTracker.FindModal(target) ?? target;
            Inform(UiLang.Pick("正在操作 ", "Working in ") + target.AppLabel + "…");
            if (command != null) TestImageTarget = target;
            var activationInput = Native.InputStamp();
            await target.Activate(cts.Token);
            if (!live) Hide();
            else BeginPanelControl(agent.TurnBased || agent.TrackMotion ? target.Handle : 0);
            agent.SharedPointer = new PointerWindow { Avoid = Avoid };
            agent.SharedPointer.Begin(target);
            await target.CompleteHandoff(hwnd, activationInput, cts.Token);
            monitor.Start();
            if (workflow == null && agent.Document == null && !agent.TrackMotion && stages == null && tabClose == null && browser == null && target.Handle == previous?.Handle && target.Pid == previous.Pid)
                browser = previousBrowser;
            if (browser != null) await browser.WaitReady(target, cts.Token);
            var currentBrowserHandle = target.Handle;
            retryLookup = null;
            if (workflow != null) await agent.RunWorkflow(target, resume?.Goal ?? goal, workflow, LocatePhase, cts.Token, resume);
            else if (!openOnly) await agent.Run(target, goal, cts.Token, browser, opened, tabClose, stages);
            monitor.Stop();
            target = agent.ActiveTarget ?? target;
            var report = UiLang.Pick($"已执行 {agent.Count} 步   ·   {watch.Elapsed.TotalSeconds:0.0} 秒", $"Actions taken: {agent.Count}   ·   {watch.Elapsed.TotalSeconds:0.0} s");
            if (agent.VisualRounds > 0) report += UiLang.Pick($"   ·   看图 {agent.VisualRounds} 次", $"   ·   Visual checks: {agent.VisualRounds}");
            previous = agent.ContextTarget ?? target;
            if (agent.LoadedFile != null) priorFile=imageCopy==null ? agent.LoadedFile : imageCopy.Original;
            previousBrowser = previous.Handle == currentBrowserHandle ? browser : null;
            var summary = openOnly ? UiLang.Pick("已打开 ", "Opened ") + (web?.Address?.Host ?? target.AppLabel) : agent.Outcome ?? agent.CalculationReport ?? UiLang.Pick("已操作 ", "Used ") + target.AppLabel;
            if (agent.Outcome == null && agent.CalculationReport != null && target.Process.Equals("Notepad", StringComparison.OrdinalIgnoreCase) && agent.DidWrite)
                summary += UiLang.Pick("\n已写入记事本", "\nWritten to Notepad");
            if (checklist?.Parent is Border planCard) Messages.Children.Remove(planCard);
            Reply(goal, openOnly ? summary : summary + "\n" + report);
            if (!live) { hud.Status(openOnly ? summary : report); await Task.Delay(850); }
            if (!live && web != null && target.Active && !(agent.Outcome?.Contains(UiLang.Pick("未能", "unverified")) ?? false))
            {
                ShowActivated = false; WindowState = WindowState.Minimized; Show(); ShowActivated = true;
            }
        }
        catch (AmbiguousItems) when (agent.Pending != null && !cts.IsCancellationRequested)
        {
            pendingChoice = agent.Pending;
            Reply(goal, pendingChoice.Question);
        }
        catch (Exception ex)
        {
            if (checklist!=null) ProgressPlan(phaseIndex,interrupted:true);
            if (command != null) TestError = ex;
            else if (!editing && (!cts.IsCancellationRequested || interrupted==null))
                FailureSummary.Record(ex,agent,phaseIndex,workflow?.Length ?? 0,watch.ElapsedMilliseconds);
            var reason = ex switch
            {
                OperationCanceledException => interrupted ?? (cts.IsCancellationRequested ? UiLang.Pick("连续 120 秒未核实新进展，已停止。", "Stopped after 120 seconds without verified progress.") : UiLang.Pick("已停止当前操作。", "Task stopped.")),
                System.Runtime.InteropServices.COMException when tableTask => UiLang.Pick("Excel 无法完成操作，请检查是否有弹窗或正在编辑的单元格。", "Check Excel for a dialog or a cell in edit mode."),
                TimeoutException => UiLang.Pick("等待窗口响应超时，请检查界面，未重复派发操作。", "Window timed out. Check the result before retrying."),
                JsonException => UiLang.Pick("模型返回格式不正确，请简化指令。", "Invalid model response. Check JSON support or simplify your request."),
                System.Net.Http.HttpRequestException => UiLang.Pick("无法连接模型，请检查地址和网络。", "Cannot connect to model. Check URL and network."),
                System.Windows.Automation.ElementNotAvailableException => UiLang.Pick("控件已改变，请重新下达指令。", "The control changed. Try again."),
                System.Runtime.InteropServices.COMException e when string.IsNullOrWhiteSpace(e.Message) =>
                    UiLang.Pick($"读取窗口控件失败（0x{e.HResult:X8}），任务未完成。", $"Control read failed (0x{e.HResult:X8}). Task incomplete."),
                _ => UiLang.Diagnostic(ex.Message)
            };
            reason += agent.PendingActivity;
            var progress = tableTask ? (target == null ? "" : UiLang.Pick("（已新建工作簿，未自动保存，请检查表内内容。）", " Check the new unsaved workbook."))
                : browser != null && target != null
                ? UiLang.Pick($"（已打开浏览器，已执行 {agent.Count} 步页面操作）", $" Browser opened. Page actions: {agent.Count}.")
                : UiLang.Pick($"（已执行 {agent.Count} 步）", $" Actions taken: {agent.Count}.");
            var summary = agent.Progress.Length > 0 ? reason + UiLang.Pick(" 部分操作可能已执行，请先核实。", " Check the result before retrying.") :
                agent.Count > 0 ? reason + UiLang.Pick($"（已执行 {agent.Count} 步）", $" Actions taken: {agent.Count}.") : reason;
            if (!editing && !cts.IsCancellationRequested)
                RememberTurn(goal, $"任务未完成，已派发 {agent.Count} 步。不要重放上次操作。");
            var details = UiLang.English && ex.Message != reason ? "\n" + ex.Message : "";
            if (agent.PausedWorkflow is { RetryLookup:true } pendingLookup) retryLookup = pendingLookup;
            if (cts.IsCancellationRequested && !editing) retryLookup = null;
            Inform(reason + progress + agent.Progress + details, true, retryLookup?.RetryHint ?? agent.DeliveryHint ?? summary);
        }
        finally
        {
            imageCopy?.Dispose();
            Completed = agent.Count;
            if (command != null && agent.NewCalculator != null) TestCalculator = agent.NewCalculator;
            monitor.Stop(); Native.UnregisterHotKey(hwnd, 102);
            agent.SharedPointer?.Close();
            hud.Close(); activeHud = null; run = null;
            // ForegroundTracker ignores events during an operation. Carry the
            // actual final foreground into the next "current window" request.
            var context = agent.ContextTarget ?? target;
            if (!finished && !editing && agent.Count > 0 && context != null)
            {
                // Keep the last window that was actually acted on, even if
                // a later observation failed before a reply was produced.
                previous = context;
                previousBrowser = context.Handle == target?.Handle && context.Pid == target.Pid ? browser : null;
            }
            if (live)
            {
                if (agent.ActiveTarget is { Active: true } active) RememberForeground(active.Handle);
                else if (context != null && (context.Active ||
                    agent.Count > 0 && Native.GetForegroundWindow() == hwnd && Native.Pid(context.Handle) == context.Pid))
                    RememberForeground(context.Handle);
            }
            if (editing && !finished)
            {
                SaveRevision(goal, agent, target, browser);
                pausedWorkflow ??= retryLookup;
            }
            else
            {
                revisions.Clear();
                pausedWorkflow = retryLookup;
                if (Listening) EndVoice();
            }
            if (!ReferenceEquals(previousTurn, turns.LastOrDefault()))
                model.RememberDraft(agent.LastWorker ?? agent, turns.LastOrDefault());
            Running(false);
            if (CaptureThumb.Source != null)
            {
                CaptureThumb.Source = null;
                SetConversation(true);
            }
            EndPanelControl();
            voiceTurn = false;
            if (IsLoaded && !IsVisible)
            {
                if (Native.GetForegroundWindow() == target?.Handle) Summon();
                else { ShowActivated = false; Show(); ShowActivated = true; }
            }
            if (IsActive) Goal.Focus();
        }
    }
    internal void RenderTo(string path) => RenderWindow(this, path, 1);
    internal static void RenderWindow(Window w, string path, double scale)
    {
        w.UpdateLayout();
        var img = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth * scale), (int)Math.Ceiling(w.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        img.Render(w);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(img));
        using var output = File.Create(path); enc.Save(output);
    }
}
