using System.Text.RegularExpressions;
using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

// Local evidence only. A model response or a button caption cannot authorize
// discarding changes. The instruction has to say so in the current turn.
internal static class SavePrompt
{
    internal static bool WindowIntent(string goal) =>
        Regex.IsMatch(goal, @"(?i)关闭|关掉|關閉|\bclose\b") &&
        !Regex.IsMatch(goal, @"(?i)标签|选项卡|全部|所有|批量|(?:别|不|不要|不用|不必|无需|不要再|取消|禁止)\s*(?:再|去)?关|怎么|如何|[?？“”""「」]|\b(?:all|tabs?|how|why)\b|(?:don['’]t|do not)\s+close");

    internal static bool DiscardRequested(string goal)
    {
        if (!WindowIntent(goal) || goal.Length > 140) return false;
        const string discard = @"(?:别|不要|不用|无需|不需要|不必|不)\s*(?:再)?保存(?:更改|修改|改动)?|放弃(?:更改|修改|改动)|不儲存|without\s+saving|(?:do\s+not|don['’]t)\s+save(?:\s+changes)?|discard\s+changes";
        var text = goal.Trim().TrimEnd('。', '.', '!', '！');
        text = Regex.Replace(text, @"(?i)[(（]\s*(" + discard + @")\s*[)）]$", " $1");
        var remaining = Regex.Replace(text, @"(?i)(?:^|[，,、。；;\s]|并且|并|直接|(?<=窗口|文档|文件|关掉|关闭))(" + discard + @")(?:$|[，,、。；;\s]|(?=关闭|关掉))", " ");
        return remaining != text && !Regex.IsMatch(remaining, @"(?i)保存|储存|儲存|放弃|另存|如果|除非|输入|点击|写入|提示词|\b(?:save|saving|discard|if|unless|type)\b");
    }

    static string Label(string value) => Regex.Replace(value.Trim().Replace("&", "").Replace("’", "'"),
        @"\s*[(（][a-zA-Z][)）]$", "").Trim();

    internal static bool DiscardButton(string text) => Regex.IsMatch(Label(text),
        @"(?i)^(?:不保存|不儲存|放弃更改|不保存更改|don't save|do not save|discard(?: changes)?)$");

    // Look only inside the owned modal or an embedded dialog. Never search
    // the whole editor for a Save / Discard label (toolbars can have both).
    internal static UI? Find(Target parent, Target active, CancellationToken ct)
    {
        active.Guard(ct);
        // A native popup may forward accessibility to its disabled owner.
        // Its logical dialog has no HWND of its own.
        var windows = new List<UI>();
        if (!IsWindowEnabled(parent.Handle))
            windows.AddRange(UI.FromHandle(parent.Handle).FindAll(TreeScope.Descendants,
                new PropertyCondition(UI.ControlTypeProperty, ControlType.Window)).Cast<UI>()
                .Where(w => !w.Current.IsOffscreen));
        if (active.Handle != parent.Handle && windows.Count == 0 && !IsWindowEnabled(parent.Handle))
            windows.Add(UI.FromHandle(active.Handle));
        UI? match = null;
        foreach (var dialog in windows)
        {
            ct.ThrowIfCancellationRequested();
            if (dialog.Current.ProcessId != parent.Pid || dialog.Current.BoundingRectangle.IsEmpty) continue;
            var buttons = dialog.FindAll(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.Button))
                .Cast<UI>().Where(b => b.Current.IsEnabled && !b.Current.IsOffscreen && !b.Current.IsPassword &&
                    b.Current.ProcessId == parent.Pid && !b.Current.BoundingRectangle.IsEmpty).ToArray();
            var discard = buttons.Where(b => DiscardButton(b.Current.Name)).ToArray();
            if (discard.Length != 1 || !buttons.Any(b => Regex.IsMatch(Label(b.Current.Name), @"(?i)^(保存|儲存|save)$")) ||
                !buttons.Any(b => Regex.IsMatch(Label(b.Current.Name), @"(?i)^(取消|cancel)$"))) continue;
            if (match != null && !Automation.Compare(match, discard[0])) return null;
            match = discard[0];
        }
        return match;
    }
}

internal sealed partial class Agent
{
    internal bool CloseWindow { get; set; }
    async Task CloseDesktopWindow(Target target, string goal, PointerWindow pointer, CancellationToken ct)
    {
        if (!SavePrompt.WindowIntent(goal) || TabCloseRequest.BrowserWindow(target) ||
            Regex.IsMatch(goal, @"(?i)保存|儲存|\bsav(?:e|ing)\b") && !SavePrompt.DiscardRequested(goal))
            throw new InvalidOperationException("未核实单个窗口的关闭要求，未关闭。");
        target.Guard(ct);
        if (!IsWindowEnabled(target.Handle) || GetAncestor(target.Handle, 2) != target.Handle)
            throw new InvalidOperationException("窗口仍有待处理的弹窗，未关闭。");
        popups.BeforeClick(target);
        Switching = true;
        try
        {
            target.Guard(ct);
            Closures.Claim();
            if (!RequestWindowClose(target.Handle)) throw new InvalidOperationException("窗口没有接受关闭请求。");
            Count++;
            Dispatched.Add("已请求关闭指定窗口一次");
            await FinishClose(target, goal, pointer, ct);
        }
        finally { Switching = false; }
    }

    async Task FinishClose(Target parent, string goal, PointerWindow pointer, CancellationToken ct)
    {
        pointer.Hide();
        var discard = SavePrompt.DiscardRequested(goal);
        var answered = false;
        var deadline = Environment.TickCount64 + 5500;
        bool Gone() => Pid(parent.Handle) != parent.Pid || !IsWindowVisible(parent.Handle);
        bool Related(nint h) => h == parent.Handle || popups.NewOwnedDialog(h, parent);
        status(UiLang.Pick("正在核实关闭结果", "Verifying closure"));
        while (Environment.TickCount64 < deadline)
        {
            await Task.Delay(100, ct);
            if (Gone())
            {
                await Task.Delay(140, ct);
                if (!Gone()) continue;
                Outcome = answered ? UiLang.Pick("已选择「不保存」，并确认原窗口已关闭。", "Selected “Don’t save” and verified the window closed.") : UiLang.Pick("已确认原窗口已关闭。", "Verified the window closed.");
                return;
            }
            var h = GetForegroundWindow();
            if (answered || h == 0) continue;
            if (!Related(h))
            {
                if (Pid(h) == parent.Pid && PopupTracker.OwnedBy(h, parent)) continue;
                break;
            }
            if (h == parent.Handle && IsWindowEnabled(h)) continue;
            var dialog = parent with { Handle = h };
            UI? button;
            try { button = await Read(() => SavePrompt.Find(parent, dialog, ct), ct); }
            catch (ElementNotAvailableException) { continue; }
            catch (InvalidOperationException) when (!dialog.Active) { continue; }
            if (button == null || !dialog.Active) continue;
            if (!discard) throw new InvalidOperationException("窗口正在询问是否保存，未丢弃更改。");
            var point = await Read(() => Desktop.ToBox(button.Current.BoundingRectangle).Center, ct);
            Avoid?.Invoke(point);
            await pointer.Move(point, Bounds(dialog.Handle), ct);
            // A logical dialog can appear in the accessibility tree before
            // its native window takes focus. Reacquire only before dispatch.
            if (!dialog.Active) continue;
            await PointerWindow.DispatchOnce(dialog, commit =>
            {
                if (Gone() || !Related(h) || IsWindowEnabled(parent.Handle) ||
                    SavePrompt.Find(parent, dialog, ct) is not { } current || !Automation.Compare(current, button) ||
                    !Desktop.ToBox(current.Current.BoundingRectangle).Contains(point) ||
                    !current.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
                    throw new InvalidOperationException("保存提示已变化，未丢弃更改。");
                commit();
                ((InvokePattern)invoke).Invoke();
            }, TimeSpan.FromSeconds(3), ct);
            Count++;
            answered = true;
            Dispatched.Add("已在本次关闭的保存提示中选择不保存");
            pointer.Hide();
            deadline = Environment.TickCount64 + 4500;
        }
        throw new InvalidOperationException(answered ? "已选「不保存」，未能确认原窗口关闭，未重复操作。" :
            "尚未确认原窗口关闭，请检查待处理的弹窗。未重复关闭。");
    }
}
