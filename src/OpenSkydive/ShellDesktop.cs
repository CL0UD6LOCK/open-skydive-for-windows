using System.Runtime.InteropServices;
using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

// Desktop is a surface, not an application. Keep it out of the ordinary
// window list (in particular out of close, type, launch and image capture).
internal sealed record ShellDesktop(nint View, nint Icons, MenuGoal? Goal)
{
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint FindWindowEx(nint parent, nint after, string name, string? title);

    [DllImport("user32.dll")]
    static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nuint w, nint l, uint flags, uint ms, out nuint value);

    // A posted right-click can resolve to the selection even if the initial
    // UIA hit was clear. Check the list after Explorer has built the menu.
    internal bool BackgroundMenu() => !IsWindowVisible(Icons) ||
        (SendMessageTimeoutW(Icons, 0x1032 /* LVM_GETSELECTEDCOUNT */, 0, 0, 0x22, 150, out var selected) != 0 &&
         selected == 0);

    internal static string? Identity(ForegroundAnchor anchor) =>
        anchor.Handle != 0 && anchor.Handle == GetShellWindow() && Pid(anchor.Handle) == anchor.Pid ? "desktop" : null;

    internal static Target? Bind(Decision route, ForegroundAnchor anchor, Target? previous)
    {
        if (route is not { Mode:"operate", CloseWindow:false, OpenLocal:false, EditImage:false,
            InsertDesktopImage:false, FindFile:null, NewDocument:false } || route.Stages is { Length: > 0 }) return null;
        if (route.App == "desktop") return Resolve(route.Menu);
        // A user may refer to the same menu in a later turn. Re-open the
        // background menu and locate the new request, never replay old items.
        if (route.Menu == null) return null;
        if (route.App == "current" && Identity(anchor) != null) return Resolve(route.Menu);
        if (route.App == "last" && previous?.Shell != null)
        {
            var current = Resolve(route.Menu);
            if (current.Handle == previous.Handle && current.Pid == previous.Pid) return current;
        }
        return null;
    }

    internal static Target Resolve(MenuGoal? goal)
    {
        var shell = GetShellWindow();
        int pid = Pid(shell);
        if (pid == 0) throw Missing();
        Target? result = null;
        // Explorer can reparent its DefView to a WorkerW.
        EnumWindows((h, _) =>
        {
            if (Pid(h) != pid || !IsWindowVisible(h)) return true;
            var view = FindWindowEx(h, 0, "SHELLDLL_DefView", null);
            if (view == 0 || !IsWindowVisible(view)) return true;
            var icons = FindWindowEx(view, 0, "SysListView32", null);
            if (icons == 0 || Pid(icons) != pid) return true;
            result = new Target(h, pid, "explorer", UiLang.Pick("桌面", "Desktop")) { Shell = new(view, icons, goal) };
            return false;
        }, 0);
        return result ?? throw Missing();
    }

    internal static bool IconsVisible(Target desktop) => IsWindowVisible(desktop.Shell!.Icons);

    internal static InvalidOperationException Missing() => new(UiLang.Pick("未定位到桌面空白处或对应菜单。", "Could not locate a free desktop area or its menu."));

    internal bool Blank(Target desktop, Pt point, out nint receiver)
    {
        receiver = WindowFromPoint(point);
        if (receiver == 0 || GetAncestor(receiver, 2) != desktop.Handle || Pid(receiver) != desktop.Pid) return false;
        if (receiver == View && !IsWindowVisible(Icons)) return true;
        if (receiver != Icons) return false;
        // The list's HWND is also returned over a file. The accessibility
        // hit must be the background itself, never an icon or its label.
        bool Clear(int x, int y)
        {
            var hit = UI.FromPoint(new System.Windows.Point(x, y)).Current;
            return hit.NativeWindowHandle == Icons && hit.ControlType == ControlType.List;
        }
        // Labels may grow when selected. Prefer a patch of free space to
        // a hairline gap between two rows of items.
        const int margin = 24;
        return Clear(point.X,point.Y) && Clear(point.X,point.Y - margin) && Clear(point.X,point.Y + margin)
            && Clear(point.X - margin,point.Y) && Clear(point.X + margin,point.Y);
    }

    internal Pt? FreePoint(Target desktop, CancellationToken ct, List<Pt>? rejected = null)
    {
        foreach (var point in DesktopAreas.Candidates(desktop, Bounds(View)))
        {
            desktop.Guard(ct);
            if (rejected?.Any(p => Math.Abs(p.X - point.X) < 64 && Math.Abs(p.Y - point.Y) < 64) == true) continue;
            if (Blank(desktop, point, out _)) return point;
        }
        return null;
    }
}

internal sealed record MenuGoal(string[] Path, string Action);

// A menu can live in a separate top-level window, with a different focus
// owner for the duration of the session. Bind to the originating UI thread,
// the new popups and their actual UIA items, never a process-wide match.
internal sealed class MenuSession(Target source)
{
    internal sealed record Item(string Name, Box Bounds, bool Expand, bool? Checked, string Kind, UI Element);
    internal sealed record Level(nint Handle, Target Owner, Item[] Items);
    readonly uint thread = GetWindowThreadProcessId(source.Handle, out _);
    readonly HashSet<nint> prior = [];
    internal Target? Owner { get; private set; }

    bool Related(nint h) => h != 0 && thread != 0 &&
        GetWindowThreadProcessId(h, out int pid) == thread && pid == source.Pid;

    internal void Remember()
    {
        EnumWindows((h, _) => { if (Related(h) && IsWindowVisible(h)) prior.Add(h); return true; }, 0);
    }

    List<nint> Popups(nint foreground)
    {
        if (!Related(foreground)) return [];
        if (foreground == source.Handle && MenuOf(source) is var classic && classic != 0 && !prior.Contains(classic)) return [classic];
        List<nint> popup = [];
        EnumWindows((h, _) =>
        {
            if (prior.Contains(h) || !IsWindowVisible(h) || !Related(h) || GetWindow(h, 4) != foreground) return true;
            popup.Add(h);
            return popup.Count < 6;
        }, 0);
        return popup;
    }

    static Item? ReadItem(UI element)
    {
        var info = element.Current;
        var rect = info.BoundingRectangle;
        if (rect.IsEmpty || rect.Width < 2 || rect.Height < 2 || !info.IsEnabled || info.IsOffscreen ||
            string.IsNullOrWhiteSpace(info.Name)) return null;
        var bounds = new Box((int)rect.Left, (int)rect.Top, (int)rect.Right, (int)rect.Bottom);
        bool? state = null;
        if (element.TryGetCurrentPattern(TogglePattern.Pattern, out object toggle))
            state = ((TogglePattern)toggle).Current.ToggleState switch { ToggleState.On => true, ToggleState.Off => false, _ => null };
        bool expand = element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object pattern) &&
            ((ExpandCollapsePattern)pattern).Current.ExpandCollapseState != ExpandCollapseState.LeafNode;
        return new(info.Name, bounds, expand, state, info.ClassName, element);
    }

    // WinUI uses a plain item for unmarked peers of a checked option.
    // Do not infer 'off' from arbitrary commands, focus or selection.
    internal static bool? OptionState(Level level, Item item) => item.Checked ??
        (!item.Expand && item.Kind == "MenuFlyoutItem" &&
         level.Items.Any(sibling => sibling.Kind == "ToggleMenuFlyoutItem" && sibling.Checked == true)
            ? false : null);

    internal async Task<Level> Wait(Box anchor, string? expected, CancellationToken ct)
    {
        long start = Environment.TickCount64;
        long until = start + 2600;
        do
        {
            await Task.Delay(65, ct);
            var foreground = GetForegroundWindow();
            if (foreground == 0) continue;
            if (!Related(foreground) || Owner != null && foreground != Owner.Handle) throw new ForegroundChangedException();
            foreach (var popup in Popups(foreground))
            try
            {
                var box = Bounds(popup);
                if (anchor.Right < box.Left - 100 || anchor.Left > box.Right + 100 ||
                    anchor.Bottom < box.Top - 100 || anchor.Top > box.Bottom + 100) continue;
                var items = await Task.Run(() => UI.FromHandle(popup).FindAll(TreeScope.Descendants,
                    new PropertyCondition(UI.ControlTypeProperty, ControlType.MenuItem)).Cast<UI>()
                    .Select(ReadItem).OfType<Item>().ToArray(), ct).WaitAsync(TimeSpan.FromSeconds(3), ct);
                if (items.Length == 0 || !IsWindowVisible(popup)) continue;
                Owner ??= source with { Handle = foreground, Shell = null };
                Owner.Guard(ct);
                var level = new Level(popup, Owner, items);
                // The XAML host may briefly expose a partial list or a second
                // bridge for the previous menu during the opening animation.
                var found = Match(level, expected);
                if (found != null && Hit(popup,found.Bounds.Center)) return level;
                if (Environment.TickCount64 - start < (expected == null ? 160 : 850)) continue;
                if (items.Any(item => Hit(popup,item.Bounds.Center))) return level;
            }
            catch (ElementNotAvailableException) { }
        } while (Environment.TickCount64 < until);
        throw ShellDesktop.Missing();
    }

    internal static string Label(string label) => System.Text.RegularExpressions.Regex.Replace(label,
        @"\s*\(&?[a-zA-Z]\)|[&\s…]|\.{3}", "").Trim().ToUpperInvariant();

    internal static Item? Match(Level level, string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var matches = level.Items.Where(i => Label(i.Name) == Label(label)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal void Act(Level level, Item item, bool expand, CancellationToken ct)
    {
        level.Owner.Guard(ct);
        if (!Related(level.Handle) || !IsWindowVisible(level.Handle) ||
            !Hit(level.Handle, item.Bounds.Center) || ReadItem(item.Element) != item) throw ShellDesktop.Missing();
        if (expand) Remember();
        level.Owner.Guard(ct);
        if (expand) ((ExpandCollapsePattern)item.Element.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        else if (item.Element.TryGetCurrentPattern(TogglePattern.Pattern, out object toggle)) ((TogglePattern)toggle).Toggle();
        else ((InvokePattern)item.Element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    internal async Task Dismiss()
    {
        if (Owner?.Active != true) return;
        if (Owner.Handle == source.Handle)
        {
            var classic = MenuOf(source);
            if (classic != 0) DismissMenu(source, classic);
        }
        else if (Related(source.Handle) && Related(Owner.Handle)) SetForegroundWindow(source.Handle);
        for (int i = 0; i < 12 && !source.Active; i++) await Task.Delay(25);
    }
}
