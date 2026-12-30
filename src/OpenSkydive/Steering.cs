using System.Windows;
using System.Windows.Threading;

namespace OpenSkydive;

internal sealed record Revision(string Goal, string? App, string[] Dispatched, string Progress);

public partial class MainWindow
{
    readonly List<Revision> revisions = [];
    WorkflowPause? pausedWorkflow;
    string? queued;
    bool editing, live, finished;
    bool yieldingPanel, hiddenDuringControl, controllingPanel;
    DispatcherTimer? revealDelay;
    nint continuousTarget;
    readonly HashSet<Native.Pt> protectedPoints = [];

    void ClearRevisions()
    {
        revisions.Clear();
        pausedWorkflow = null;
        editing = false;
        queued = null;
    }

    void PauseForEdit()
    {
        if (!Busy || !live || finished || run!.IsCancellationRequested) return;
        editing = true;
        run.Cancel();
        Inform(UiLang.Pick("正在暂停，输入补充要求后按 Enter", "Pausing. Add instructions and press Enter."));
    }

    internal void SubmitUpdate(string text)
    {
        text = text.Trim();
        if (!Busy || !live || text.Length == 0) return;
        if (Speech.IsStop(text)) { Stop(); return; }
        if (run!.IsCancellationRequested && !editing) return;
        queued = queued == null ? text : Limit(queued + "，" + text);
        if (!finished) PauseForEdit();
        else run.Cancel();
        Inform(UiLang.Pick("收到补充，正在调整…", "Adjusting to your instructions…"));
    }

    void UpdateSend()
    {
        if (Send == null || Goal == null) return;
        bool stop = Busy && string.IsNullOrWhiteSpace(Goal.Text);
        Up.Visibility = stop ? Visibility.Collapsed : Visibility.Visible;
        StopMark.Visibility = stop ? Visibility.Visible : Visibility.Collapsed;
        string label = stop ? UiLang.Pick("停止", "Stop") : Busy || revisions.Count > 0 ? UiLang.Pick("提交补充", "Update") : UiLang.Pick("发送", "Send");
        Send.ToolTip = stop ? UiLang.Pick("停止  ·  Esc", "Stop  ·  Esc") : label + UiLang.Pick("  ·  Enter    换行  ·  Shift + Enter", "  ·  Enter    New line  ·  Shift + Enter");
        System.Windows.Automation.AutomationProperties.SetName(Send, label);
        Hint.Visibility = Goal.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        FailureIcon.Visibility = failureHint == null ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = failureHint ?? (Busy ? UiLang.Pick("随时补充要求…", "Add instructions anytime…") : revisions.Count > 0 ? UiLang.Pick("补充要求，或输入“继续”…", "Add instructions or type “continue”…") : UiLang.Pick("想让我做什么？", "What would you like me to do?"));
    }

    // Keep protecting the whole gesture while WPF lays out new progress text.
    void Avoid(Native.Pt point)
    {
        // A second move can start while the previous mouse-up is still
        // draining. Never let the panel reappear halfway through a gesture.
        revealDelay?.Stop();
        if (!CanYield) return;
        if (controllingPanel && protectedPoints.Count == 0)
        {
            // WPF validates the real mouse source even for posted clicks.
            // After clicking Send the user's cursor often rests on the
            // panel above that source, far from the agent's next point.
            var target = Native.GetForegroundWindow();
            var cursor = Native.Pointer();
            if (Native.GetWindowRect(target, out var b) && b.Contains(cursor) && WindowImage.IsWpf(target))
            {
                protectedPoints.Add(cursor);
                if (PanelArea().Contains(cursor)) { YieldPanel(); return; }
            }
        }
        protectedPoints.Add(point);
        var root = Native.GetAncestor(Native.WindowFromPoint(point), 2);
        if (!PanelArea().Contains(point) && root != hwnd && root != layer?.Handle) return;
        YieldPanel();
    }

    bool CanYield => live && !yieldingPanel && IsVisible && WindowState != WindowState.Minimized
        && Native.GetForegroundWindow() != hwnd;

    Native.Box PanelArea()
    {
        var b = Native.Bounds(hwnd);
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        int margin = (int)Math.Ceiling(16 * dpi.DpiScaleX);
        // SizeToContent can update the visual before the native frame catches up.
        int right = Math.Max(b.Right, b.Left + (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
        int bottom = Math.Max(b.Bottom, b.Top + (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        return new(b.Left - margin, b.Top - margin, right + margin, bottom + margin);
    }

    void CheckPanelOverlap()
    {
        if ((continuousTarget == 0 && protectedPoints.Count == 0) || !CanYield) return;
        var area = PanelArea();
        // During consecutive observations the next point is not known yet.
        // Stay out of the way across frames instead of resurfacing after each move.
        if (continuousTarget != 0 && !Listening && !startingVoice &&
            Native.GetForegroundWindow() == continuousTarget && Native.GetWindowRect(continuousTarget, out var target) &&
            target.Left < area.Right && target.Right > area.Left && target.Top < area.Bottom && target.Bottom > area.Top)
            hiddenDuringControl = true;
        if (hiddenDuringControl || protectedPoints.Any(area.Contains)) YieldPanel();
    }

    void BeginPanelControl(nint continuous = 0)
    {
        controllingPanel = true;
        continuousTarget = continuous;
        if (HideDuringControl.IsChecked == true && !Listening && !startingVoice && CanYield)
        {
            hiddenDuringControl = true;
            YieldPanel();
        }
        else CheckPanelOverlap();
    }

    void EndPanelControl()
    {
        controllingPanel = false;
        continuousTarget = 0;
        hiddenDuringControl = false;
        RevealPanel();
    }

    void YieldPanel()
    {
        yieldingPanel = true;
        Hide();
        ClipGlass();
    }

    void RevealPanel()
    {
        protectedPoints.Clear();
        if (!yieldingPanel || hiddenDuringControl) return;
        // Posted clicks and hover-triggered menus can finish after dispatch.
        // Allow the target to process them without a new topmost window
        // generating another mouse-move. Never delay the agent or task end.
        if (controllingPanel)
        {
            if (revealDelay == null)
            {
                revealDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                revealDelay.Tick += (_, _) => RestorePanel();
            }
            revealDelay.Start();
            return;
        }
        RestorePanel();
    }

    void RestorePanel()
    {
        revealDelay?.Stop();
        yieldingPanel = false;
        if (IsVisible || !IsLoaded) return;
        var activate = ShowActivated;
        try { ShowActivated = false; Show(); ClipGlass(); }
        finally { ShowActivated = activate; }
    }

    void SaveRevision(string goal, Agent agent, Target? target, Browser? browser)
    {
        pausedWorkflow = agent.PausedWorkflow;
        if ((agent.ContextTarget ?? target) is { } context)
        {
            previous = context;
            previousBrowser = context.Handle == target?.Handle && context.Pid == target.Pid ? browser : null;
        }
        revisions.Add(new(goal, previous?.Process, agent.Dispatched.TakeLast(10).ToArray(), agent.Progress));
        if (revisions.Count > 6) revisions.RemoveAt(1);
        var note = UiLang.Pick($"已暂停 · 已执行 {agent.Count} 步", $"Paused · Actions taken: {agent.Count}") + agent.PendingActivity;
        RememberTurn(goal, note);
        Message(note, false);
        if (queued == null) Inform(note + UiLang.Pick("，输入补充后按 Enter，Esc 结束", ". Enter to resume, Esc to stop."));
    }
}
