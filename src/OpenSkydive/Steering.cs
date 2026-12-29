using System.Windows;

namespace OpenSkydive;

internal sealed record Revision(string Goal, string? App, string[] Dispatched, string Progress);

public partial class MainWindow
{
    readonly List<Revision> revisions = [];
    string? queued;
    bool editing, live, finished;
    Point? home;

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
        Hint.Text = Busy ? "随时补充要求…" : revisions.Count > 0 ? "补充要求，或输入“继续”…" : "想让我做什么？";
    }

    void DockInput()
    {
        home ??= new Point(Left, Top);
        SetConversation(false);
        UpdateLayout();
        var area = SystemParameters.WorkArea;
        Left = Math.Max(area.Left, area.Right - Width - 18);
        Top = area.Top + 18;
    }

    // Keep the foreground panel usable without covering the next action.
    void Avoid(Native.Pt point)
    {
        if (!live || !IsVisible || !Native.Bounds(hwnd).Contains(point)) return;
        var area = SystemParameters.WorkArea;
        Top = Top < area.Top + area.Height / 2
            ? Math.Max(area.Top, area.Bottom - ActualHeight - 24) : area.Top + 18;
        UpdateLayout();
    }

    void RestorePosition()
    {
        if (home is not { } p) return;
        home = null;
        Left = p.X;
        Top = Math.Max(SystemParameters.WorkArea.Top, Math.Min(p.Y, SystemParameters.WorkArea.Bottom - ActualHeight));
    }

    void SaveRevision(string goal, Agent agent, Target? target, Browser? browser)
    {
        previous = agent.ActiveTarget ?? target ?? previous;
        previousBrowser = previous?.Handle == target?.Handle ? browser : null;
        revisions.Add(new(goal, previous?.Process, agent.Dispatched.TakeLast(10).ToArray(), agent.Progress));
        if (revisions.Count > 6) revisions.RemoveAt(1);
        var note = $"已暂停 · 已执行 {agent.Count} 步";
        turns.Add(new Turn(goal, note));
        if (turns.Count > 6) turns.RemoveAt(0);
        Message(note, false);
        if (queued == null) Inform(note + "，输入补充后按 Enter，Esc 结束");
    }
}
