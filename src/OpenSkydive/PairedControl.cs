using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace OpenSkydive;

// A run owns only a transition it actually observed. Keep the live UIA
// element, not a snapshot ID or a point which could hit a different switch
// when the workflow returns from another window.
internal sealed class PairedControl
{
    readonly Target target;
    readonly string subject;
    readonly bool allowReplacement;
    ControlRef current;
    int startClaimed, stopClaimed;
    internal string Label { get; }
    internal bool Running { get; private set; }

    PairedControl(Target target, ControlRef start, string subject, bool allowReplacement)
    {
        this.target = target;
        this.subject = subject;
        this.allowReplacement = allowReplacement;
        current = start;
        Label = start.Name;
    }

    static string? Subject(string name, bool stop)
    {
        var label = Regex.Replace(name.Trim(), @"\s*[(（]&?[A-Za-z][)）]$", "").Replace("&", "").Trim();
        var verb = stop ? "Stop" : "Start";
        if (label.Equals(verb, StringComparison.OrdinalIgnoreCase)) return "";
        if (label.StartsWith(verb + " ", StringComparison.OrdinalIgnoreCase)) return label[verb.Length..].Trim();
        if (label.StartsWith(stop ? "停止" : "开始", StringComparison.Ordinal)) return label[2..].Trim();
        return null;
    }

    internal static bool CanStart(ControlRef c) => c is { Role: "Button", Editable: false, Menu: null } &&
        !Agent.IsSensitive(c.Name) && Subject(c.Name, false) != null;
    internal static bool IsStop(ControlRef c) => c is { Role: "Button", Editable: false, Menu: null } &&
        Subject(c.Name, true) != null;

    internal static PairedControl Bind(Target target, ControlRef start, IReadOnlyList<ControlRef>? controls = null)
    {
        if (IsStop(start)) throw new InvalidOperationException(UiLang.Pick(
            "所选操作已在运行，未接管或停止已有任务。", "Already active. Left the existing session untouched."));
        if (!CanStart(start)) throw new InvalidOperationException(UiLang.Pick(
            "无法核实所选按钮能否成对启动和停止，未操作。", "No verifiable start/stop button selected."));
        // A missing or previously shared ID cannot identify a replacement
        // merely because its peers disappeared during the operation.
        var unique = !string.IsNullOrWhiteSpace(start.ProviderId) && controls != null &&
            controls.Any(i => ReferenceEquals(i, start)) && controls.Count(i => i.ProviderId == start.ProviderId) == 1;
        return new(target, start, Subject(start.Name, false)!, unique);
    }

    internal Task Start(PointerWindow pointer, Action dispatched, CancellationToken ct) =>
        Change(false, pointer, dispatched, ct);
    internal Task Stop(PointerWindow pointer, Action dispatched, CancellationToken ct) =>
        Change(true, pointer, dispatched, ct);

    // Read the same provider in the common case. If the UI was rebuilt,
    // require an unambiguous replacement in this window with the same
    // automation ID, owner and subject. Never guess by nearby coordinates.
    ControlRef? Observe(ControlRef prior, bool stop, bool refresh, CancellationToken ct)
    {
        target.Guard(ct);
        bool Expected(string name) => string.Equals(Subject(name, stop), subject, StringComparison.OrdinalIgnoreCase);
        try
        {
            var element = prior.Element;
            var live = element.Current;
            if (live.ProcessId == target.Pid && live.ControlType == ControlType.Button &&
                live.IsEnabled && !live.IsPassword && !live.IsOffscreen && !live.BoundingRectangle.IsEmpty)
            {
                var name = live.Name;
                if (Expected(name)) return prior with
                {
                    Name = name.Trim(), Rect = Desktop.ToBox(live.BoundingRectangle),
                    HostedLabel = prior.HostedLabel == null ? null : name,
                    State = element.GetCurrentPropertyValue(TogglePattern.ToggleStateProperty, true) is ToggleState state
                        ? state.ToString() : null
                };
                // Detached elements may continue reporting their old label.
                // Avoid a tree walk on every animation frame.
                if (!refresh) return null;
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { }
        if (!allowReplacement) return null;
        var view = Desktop.Scan(target, ct, vision: false, browser: false);
        var matches = view.Items.Where(i => i.ProviderId == prior.ProviderId).Take(2).ToArray();
        return matches.Length == 1 && matches[0] is { Role: "Button", Menu: null } &&
            matches[0].Owner == prior.Owner && Expected(matches[0].Name) &&
            matches[0].Element.Current.ProcessId == target.Pid ? matches[0] : null;
    }

    async Task<ControlRef?> WaitFor(bool stop, int ms, CancellationToken ct)
    {
        var until = Environment.TickCount64 + ms;
        var prior = current;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = pending.Token;
        for (int delay = 40; ; delay = Math.Min(delay * 2, 260))
        {
            var left = until - Environment.TickCount64;
            if (left <= 0) return null;
            try
            {
                var refresh = delay >= 160;
                var observed = await Task.Run(() => Observe(prior, stop, refresh, token), token)
                    .WaitAsync(TimeSpan.FromMilliseconds(left), ct);
                if (observed != null) { target.Guard(ct); return observed; }
            }
            catch (TimeoutException) { pending.Cancel(); return null; }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { }
            await Task.Delay(delay, ct);
        }
    }

    async Task Change(bool stop, PointerWindow pointer, Action dispatched, CancellationToken ct)
    {
        target.Guard(ct);
        if (stop != Running || (stop ? Interlocked.Exchange(ref stopClaimed, 1) : Interlocked.Exchange(ref startClaimed, 1)) != 0)
            throw new InvalidOperationException(UiLang.Pick("该状态切换不属于当前步骤，未重复点击。",
                "No pending transition for this step. No repeat click."));
        if (stop) current = await WaitFor(true, 1800, ct) ?? throw new InvalidOperationException(UiLang.Pick(
            $"回到窗口后无法核实「{Label}」仍在运行，未点击。", $"Could not verify that “{Label}” was still active. No click."));

        var button = current;
        int committed = 0;
        void Validate()
        {
            target.Guard(ct);
            var live = button.Element.Current;
            if (live.ProcessId != target.Pid || live.ControlType != ControlType.Button || live.IsPassword ||
                !live.IsEnabled || live.IsOffscreen || !live.Name.Trim().Equals(button.Name, StringComparison.Ordinal) ||
                !(button.Element.TryGetCurrentPattern(InvokePattern.Pattern, out _) ||
                  button.Element.TryGetCurrentPattern(TogglePattern.Pattern, out _)))
                throw new InvalidOperationException(UiLang.Pick("按钮状态已改变，未点击。", "Button state changed. No click."));
        }

        Exception? failure = null;
        try
        {
            await pointer.Click(target, button, ct, attempted: () => Interlocked.Exchange(ref committed, 1), validate: Validate);
        }
        catch (Exception ex) when (Volatile.Read(ref committed) != 0 &&
            ex is InvalidOperationException or ElementNotAvailableException or COMException)
        {
            // A provider may throw after invoking. Observe without replay.
            failure = ex;
        }
        finally { if (Volatile.Read(ref committed) != 0) dispatched(); }
        current = await WaitFor(!stop, 4000, ct) ?? throw new InvalidOperationException(UiLang.Pick(
            $"已点按「{button.Name}」，未核实状态变化，未重复点击。请检查窗口。",
            $"Clicked “{button.Name}” once. State change unverified. Check the window."), failure);
        Running = !stop;
    }
}
