using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

// A UI can replace its focused editor while it is processing a keystroke.
// This binding lives for one write only. Never replay text or submission.
internal sealed class EditorSession
{
    readonly Target target;
    readonly Action? checkPage;
    readonly string name, automationId, className, initial;
    readonly ControlType role;
    readonly int process;
    readonly Box original;
    readonly UI scope;
    readonly CancellationToken ct;
    int[] focused;
    bool moveToEnd;
    internal ControlRef Field { get; private set; }

    internal EditorSession(Target target, ControlRef field, string initial, Action? checkPage, CancellationToken ct)
    {
        this.target = target;
        this.checkPage = checkPage;
        this.ct = ct;
        this.initial = initial;
        Field = field;
        var e = Desktop.CheckKeyboard(target, field, ct);
        focused = e.GetRuntimeId();
        var c = field.Element.Current;
        name = c.Name;
        automationId = c.AutomationId;
        className = c.ClassName;
        role = c.ControlType;
        process = c.ProcessId;
        original = field.Rect;
        scope = Desktop.InputScope(target, field.Element);
    }

    static InvalidOperationException Changed() => new(UiLang.Pick(
        "未能核实原输入框和已输入的文字，未继续输入或提交。",
        "Could not verify the original field and text. No further typing or submission."));

    // Fast path for the normal case. On a remount check identity, geometry,
    // document and exact text independently before allowing any more input.
    bool Check(string text, int sent, Action? commitFocus)
    {
        target.Guard(ct);
        var e = UI.FocusedElement;
        if (e == null) return false;
        if (e.Current.IsPassword) throw Changed();
        var runtime = e.GetRuntimeId();
        if (runtime.SequenceEqual(focused)) return true;
        // A pre-input replacement is only unambiguous for an empty field.
        // Selection state in a nonempty field may not survive a remount.
        if (sent == 0 && initial.Length != 0) return false;
        // Some pages drop focus onto the document or its suggestion list
        // while mounting the replacement. Never type into the suggestion.
        var active = e;
        bool blurred = Automation.Compare(e, scope) ||
            Field.SearchField && e.Current.ControlType == ControlType.ListItem &&
            Automation.Compare(Desktop.InputScope(target, e), scope);
        if (blurred)
        {
            var point = Field.Rect.Center;
            if (commitFocus == null || scope.Current.ControlType != ControlType.Document ||
                !Hit(target.Handle, point)) return false;
            e = UI.FromPoint(new System.Windows.Point(point.X, point.Y));
            if (e == null) return false;
        }
        var c = e.Current;
        if (c.IsPassword) throw Changed();
        if (c.ControlType != role || !blurred && !c.HasKeyboardFocus || c.IsOffscreen ||
            !c.IsEnabled || c.BoundingRectangle.IsEmpty) return false;
        bool namedId = !string.IsNullOrEmpty(automationId) && automationId == c.AutomationId;
        if (c.ProcessId != process || c.AutomationId != automationId || c.Name != name ||
            !namedId && (c.ClassName != className || !Field.SearchField && string.IsNullOrWhiteSpace(name)) ||
            e.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty, true) is true) throw Changed();
        var rect = Desktop.ToBox(c.BoundingRectangle);
        if (!namedId && (!rect.Contains(original.Center) || !original.Contains(rect.Center))) throw Changed();
        if (!Automation.Compare(Desktop.InputScope(target, e), scope)) throw Changed();
        checkPage?.Invoke();
        var next = Field with { Element = e, Rect = rect, Focused = true };
        if (EditorContent.Text(next) != initial + text[..sent]) return false;
        if (blurred)
        {
            if (UI.FocusedElement is { } current && Automation.Compare(current, active))
            {
                commitFocus!();
                e.SetFocus();
            }
            return false;
        }
        Desktop.CheckKeyboard(target, next, ct, e);
        Field = next;
        focused = runtime;
        moveToEnd = sent > 0;
        return true;
    }

    internal async Task Ensure(string text, int sent)
    {
        for (int i = 0; i < 6; i++)
        {
            if (i > 0) await Task.Delay(35 * i, ct);
            try
            {
                if (i == 2)
                {
                    bool ready = false;
                    await PointerWindow.DispatchOnce(target, commit => ready = Check(text, sent, commit),
                        TimeSpan.FromSeconds(3), ct);
                    if (!ready) continue;
                }
                else if (!await Task.Run(() => Check(text, sent, null), ct).WaitAsync(TimeSpan.FromSeconds(3), ct)) continue;
                if (sent < text.Length && moveToEnd)
                {
                    // Remounts often reset the caret to zero. Restore it only in
                    // this verified editor, never in a suggestion.
                    target.Guard(ct);
                    Key("ctrl+end");
                    await Task.Delay(30, ct);
                    if (!await Task.Run(() =>
                    {
                        Desktop.CheckKeyboard(target, Field, ct);
                        return EditorContent.Text(Field) == initial + text[..sent];
                    }, ct).WaitAsync(TimeSpan.FromSeconds(2), ct)) throw Changed();
                    moveToEnd = false;
                }
                return;
            }
            catch (ElementNotAvailableException) { }
            catch (FocusPendingException) { }
        }
        throw Changed();
    }
}

internal static partial class Desktop
{
    // Bind web input to the nearest document (including an iframe), and
    // native input to the original top-level window.
    internal static UI InputScope(Target target, UI field)
    {
        var root = UI.FromHandle(target.Handle);
        var walker = TreeWalker.RawViewWalker;
        UI? document = null;
        UI? node = field;
        for (int i = 0; i < 40 && node != null; i++, node = walker.GetParent(node))
        {
            if (Automation.Compare(node, root)) return document ?? root;
            if (i > 0 && document == null && node.Current.ControlType == ControlType.Document) document = node;
        }
        throw new FocusPendingException();
    }
}
