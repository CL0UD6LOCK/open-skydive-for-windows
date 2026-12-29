using System.Windows;

namespace OpenSkydive;

internal sealed record Revision(string Goal, string? App, string[] Dispatched, string Progress);

public partial class MainWindow
{
    readonly List<Revision> revisions = [];
    string? queued;
    bool editing, live, finished;
    bool yieldingPanel;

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
        Inform("正在暂停，输入补充要求后按 Enter");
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
        Inform("收到补充，正在调整…");
    }

    void UpdateSend()
    {
        if (Send == null || Goal == null) return;
        bool stop = Busy && string.IsNullOrWhiteSpace(Goal.Text);
        Up.Visibility = stop ? Visibility.Collapsed : Visibility.Visible;
        StopMark.Visibility = stop ? Visibility.Visible : Visibility.Collapsed;
        string label = stop ? "停止" : Busy || revisions.Count > 0 ? "提交补充" : "发送";
        Send.ToolTip = stop ? "停止  ·  Esc" : label + "  ·  Enter    换行  ·  Shift + Enter";
        System.Windows.Automation.AutomationProperties.SetName(Send, label);
        Hint.Visibility = Goal.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        FailureIcon.Visibility = failureHint == null ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = failureHint ?? (Busy ? "随时补充要求…" : revisions.Count > 0 ? "补充要求，或输入“继续”…" : "想让我做什么？");
    }

    // Expose the target for hit testing without changing the user's placement.
    void Avoid(Native.Pt point)
    {
        if (!live || !IsVisible || IsActive || WindowState != WindowState.Normal ||
            !Native.Bounds(hwnd).Contains(point)) return;
        yieldingPanel = true;
        Hide();
    }

    void RevealPanel()
    {
        if (!yieldingPanel) return;
        yieldingPanel = false;
        if (IsVisible || !IsLoaded) return;
        var activate = ShowActivated;
        try { ShowActivated = false; Show(); }
        finally { ShowActivated = activate; }
    }

    void SaveRevision(string goal, Agent agent, Target? target, Browser? browser)
    {
        previous = agent.ActiveTarget ?? target ?? previous;
        previousBrowser = previous?.Handle == target?.Handle ? browser : null;
        revisions.Add(new(goal, previous?.Process, agent.Dispatched.TakeLast(10).ToArray(), agent.Progress));
        if (revisions.Count > 6) revisions.RemoveAt(1);
        var note = $"已暂停 · 已执行 {agent.Count} 步";
        RememberTurn(goal, note);
        Message(note, false);
        if (queued == null) Inform(note + "，输入补充后按 Enter，Esc 结束");
    }
}
