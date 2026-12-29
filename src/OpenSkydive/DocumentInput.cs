using System.Text.RegularExpressions;
using System.Windows.Automation;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed partial class Agent
{
    internal bool NewDocument { get; set; }
    string? newBody;
    internal HashSet<nint>? PriorWindows { get; set; }
    bool separateDocument;

    async Task VerifyCreatedWindow(Target target, CancellationToken ct)
    {
        target.Guard(ct);
        if (!separateDocument || newBody == null || ActiveTarget != target ||
            !await Read(() =>
            {
                var view = Desktop.Inspect(target, ct);
                if (BodyOf(view) is not { } body || target.Handle + ":" + Identity(body) != newBody) return false;
                Desktop.CheckKeyboard(target, body, ct);
                return DidWrite || Desktop.ReadText(body) == "";
            }, ct))
            throw new InvalidOperationException("无法核实新文档的独立窗口，已保留文档。");
    }

    internal static bool CreateForWrite(string goal, bool requested, bool writeBack)
    {
        if (Regex.IsMatch(goal, @"(?:不要|不用|无需|别|禁止)\s*(?:再|另)?新建|(?i)\b(?:do not|don't)\s+create")) return false;
        return requested || writeBack && Regex.IsMatch(goal, @"新建|另建|新开|全新|新的|空白文档|(?i)\b(?:new|blank)\b");
    }

    // A lone text field may be search, a command palette or a file picker.
    // Prefer a document provider. A plain editor must expose a body-sized surface.
    static bool ContentField(ControlRef c) =>
        c.Editable && !c.SearchField && c.Role is "Document" or "Edit" &&
        !Regex.IsMatch($"{c.Name} {c.ProviderId}", @"(?i)search|filter|find|address|filename|command|搜索|查找|筛选|过滤|地址|文件名|命令");

    internal static bool Body(ControlRef c, Box window) => ContentField(c) &&
        (c.Role == "Document" || c.Rect.Height >= Math.Max(80, window.Height / 4) && c.Rect.Width >= window.Width / 3);

    void CheckWriteDestination(Plan plan, Target target, Snapshot view)
    {
        if (newBody != null && !DidWrite && plan.Actions is not [{ Op: "type" or "wait" }])
            throw new InvalidPlanException();
        foreach (var step in plan.Actions)
        {
            if (step.Op == "search") throw new InvalidPlanException();
            if (step.Op != "type") continue;
            var editor = view.Get(step.Id);
            if (!ContentField(editor) || newBody != null && target.Handle + ":" + Identity(editor) != newBody)
                throw new InvalidPlanException();
        }
    }

    internal static ControlRef? BodyOf(Snapshot view)
    {
        var bodies = view.Items.Where(c => Body(c, view.Bounds)).ToArray();
        var docs = bodies.Where(c => c.Role == "Document").ToArray();
        var choices = docs.Length > 0 ? docs : bodies;
        return choices.Length == 1 ? choices[0] : choices.FirstOrDefault(c => c.Focused);
    }

    async Task<(Target, Snapshot)> PrepareDocument(Target original, PointerWindow pointer, CancellationToken ct)
    {
        status(UiLang.Pick("正在新建空白文档", "Creating blank document"));
        // A freshly launched editor can show an empty splash surface before
        // its home page. Never fire Ctrl+N into that transient window.
        var deadlineReady = Environment.TickCount64 + 6000;
        Snapshot before;
        ControlRef? blank;
        string? lastSurface = null;
        do
        {
            before = await Read(() => Desktop.Inspect(original, ct), ct);
            blank = before.Items.FirstOrDefault(c => c.Role is "Button" or "ListItem" or "Hyperlink" &&
                Regex.IsMatch(c.Name.Trim(), @"(?i)^(?:(?:新建)?空白(?:文档|文件|文本|笔记)|blank (?:document|file|text|note))$"));
            var surface = blank ?? BodyOf(before);
            var signature = before.Loading || surface == null ? null :
                $"{Identity(surface)}:{surface.Rect}:{before.Bounds}:{before.Items.Count}";
            if (signature != null && lastSurface == signature) break;
            lastSurface = signature;
            if (Environment.TickCount64 >= deadlineReady)
            {
                if (!before.Loading && before.Items.Count > 0) break;
                throw new InvalidOperationException("编辑器尚未就绪，未发出新建快捷键。");
            }
            await Task.Delay(180, ct);
        } while (true);
        var oldEditors = before.Items.Where(c => Body(c, before.Bounds)).Select(Identity).ToHashSet();
        var oldWindows = Native.Windows().Select(w => w.Handle).ToHashSet();
        Switching = true;
        try
        {
            original.Guard(ct);
            // A startup gallery may support keyboard activation while the
            // pointer still hits an animation or an overlay. Verify the exact
            // focused item before Enter and never issue a second activation.
            var activated = false;
            if (blank is { Focused: true })
            {
                var focused = await Read(() =>
                {
                    var actual = Desktop.CheckKeyboard(original, null, ct);
                    return Automation.Compare(actual, blank.Element) && actual.Current.Name == blank.Name &&
                        actual.Current.IsEnabled && !actual.Current.IsOffscreen;
                }, ct);
                if (focused)
                {
                    original.Guard(ct);
                    Key("enter");
                    activated = true;
                }
            }
            if (blank != null && !activated)
            {
                Avoid?.Invoke(blank.Rect.Center);
                var dispatched = false;
                try
                {
                    await pointer.Click(original, blank, ct, attempted: () => dispatched = true);
                    activated = true;
                }
                catch (TargetUnavailableException) when (!dispatched) { }
                finally { pointer.Hide(); }
            }
            if (!activated)
            {
                await Read(() => Desktop.CheckKeyboard(original, null, ct), ct);
                original.Guard(ct);
                NewDocumentShortcut();
            }
            Count++;
            // Window creation can finish before the accessibility tree switches.
            // Only observe after dispatch, never repeat the creation operation.
            var deadline = Environment.TickCount64 + 10000;
            while (Environment.TickCount64 < deadline)
            {
                await Task.Delay(160, ct);
                var h = GetForegroundWindow();
                if (h == 0) continue;
                if (Pid(h) != original.Pid || h != original.Handle && oldWindows.Contains(h))
                    throw new InvalidOperationException("新建时切到了其他窗口，未输入。");
                var current = original with { Handle = h, Title = Title(h) };
                try
                {
                    var view = await Read(() => Desktop.Inspect(current, ct), ct);
                    if (view.Loading || BodyOf(view) is not { } body) continue;
                    var id = Identity(body);
                    if (h == original.Handle && oldEditors.Contains(id)) continue;
                    if (!await Read(() =>
                    {
                        Desktop.CheckKeyboard(current, body, ct);
                        return Desktop.ReadText(body) == "";
                    }, ct)) continue;
                    current.Guard(ct);
                    newBody = h + ":" + id;
                    separateDocument = PriorWindows?.Contains(h) != true &&
                        (h != original.Handle || oldEditors.Count == 0 && blank != null && PriorWindows != null);
                    ActiveTarget = current;
                    Dispatched.Add("已新建并核实空白正文");
                    return (current, view);
                }
                catch (Exception e) when (e is ElementNotAvailableException or FocusPendingException) { }
                catch (InvalidOperationException) when (!current.Active && !ct.IsCancellationRequested && !Held(27))
                {
                    // The editor replaced the start window during inspection.
                    // Rebind using the same identity checks on the next poll.
                }
            }
            throw new InvalidOperationException("未能核实新文档的空白正文，未向其他输入框写入。");
        }
        finally { Switching = false; }
    }
}
