using System.Windows;

namespace OpenSkydive;

internal sealed record Revision(string Goal, string? App, string[] Dispatched, string Progress);

public partial class MainWindow
{
    readonly List<Revision> revisions = [];
    string? queued;
    bool editing, live, finished;
    bool yieldingPanel, hiddenDuringControl;

    void ClearRevisions()
    {
        revisions.Clear();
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

    // Expose the target for hit testing without changing the user's placement.
    void Avoid(Native.Pt point)
    {
        if (!live || !IsVisible || Native.GetForegroundWindow() == hwnd || WindowState == WindowState.Minimized) return;
        var root = Native.GetAncestor(Native.WindowFromPoint(point), 2);
        var box = Native.Bounds(hwnd);
        // Include the pointer's visible tip and the small height change caused
        // by a progress line. Never reposition a user-placed window.
        int margin = (int)Math.Ceiling(12 * System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX);
        var near = new Native.Box(box.Left - margin, box.Top - margin, box.Right + margin, box.Bottom + margin);
        if (!near.Contains(point) && root != hwnd && root != layer?.Handle) return;
        YieldPanel();
    }

    void BeginPanelControl()
    {
        if (HideDuringControl.IsChecked != true || !live || !IsVisible ||
            Listening || startingVoice || Native.GetForegroundWindow() == hwnd) return;
        hiddenDuringControl = true;
        YieldPanel();
    }

    void EndPanelControl()
    {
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
        if (!yieldingPanel || hiddenDuringControl) return;
        yieldingPanel = false;
        if (IsVisible || !IsLoaded) return;
        var activate = ShowActivated;
        try { ShowActivated = false; Show(); ClipGlass(); }
        finally { ShowActivated = activate; }
    }

    void SaveRevision(string goal, Agent agent, Target? target, Browser? browser)
    {
        previous = agent.ActiveTarget ?? target ?? previous;
        previousBrowser = previous?.Handle == target?.Handle ? browser : null;
        revisions.Add(new(goal, previous?.Process, agent.Dispatched.TakeLast(10).ToArray(), agent.Progress));
        if (revisions.Count > 6) revisions.RemoveAt(1);
        var note = UiLang.Pick($"已暂停 · 已执行 {agent.Count} 步", $"Paused · Actions taken: {agent.Count}");
        RememberTurn(goal, note);
        Message(note, false);
        if (queued == null) Inform(note + UiLang.Pick("，输入补充后按 Enter，Esc 结束", ". Enter to resume, Esc to stop."));
    }
}
