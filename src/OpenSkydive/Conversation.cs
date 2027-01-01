using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenSkydive;

public partial class MainWindow
{
    readonly List<Turn> turns = [];
    PendingSelection? pendingChoice;
    internal PendingSelection? PendingChoice => pendingChoice;
    Target? previous;
    ForegroundAnchor foregroundAnchor = new(0, 0, []);
    (nint Handle, int Pid) foregroundId => (foregroundAnchor.Handle, foregroundAnchor.Pid);
    internal Target? TestBrowser { get; private set; }
    Browser? previousBrowser;
    void RememberForeground(nint handle)
    {
        if (Busy || handle == 0 || handle == hwnd) return;
        // Invisible input helpers can briefly own activation and even hold
        // capture. They are not a new workspace. Retain the last visible
        // identity, then recheck its HWND and PID before any input.
        if (!Native.IsWindowVisible(handle) || Native.IsIconic(handle) || Native.IsCloaked(handle) ||
            !Native.HasArea(handle)) return;
        var pid = Native.Pid(handle);
        if (pid == Environment.ProcessId || pid == 0) return;
        if (foregroundId == (handle, pid) && foregroundAnchor.Owners.Length == 0 && Native.GetWindow(handle, 4) == 0)
            return;
        foregroundAnchor = ForegroundAnchor.Capture(handle, pid);
    }
    void ResetChat(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        EndVoice(); StopSpeech();
        turns.Clear();
        pendingChoice = null;
        ClearFailure();
        ClearRevisions();
        UpdateSend();
        previous = null; previousBrowser = null;
        Messages.Children.Clear();
        captureCard = null;
        priorFile = null;
        ThreadView.Visibility = Visibility.Collapsed;
        Empty.Visibility = Visibility.Visible;
        SetConversation(false);
        Notice.Visibility = Visibility.Collapsed;
        Goal.Clear(); Goal.Focus();
    }
    void Chat_Click(object sender, RoutedEventArgs e)
    {
        Tools.Visibility = Visibility.Collapsed;
        SetConversation(Conversation.Visibility != Visibility.Visible);
        Goal.Focus();
    }
    void SetConversation(bool show)
    {
        if (show) Settings.Visibility = Visibility.Collapsed;
        Conversation.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ChatText.Text = show ? UiLang.Pick("收起", "Hide") : UiLang.Pick("对话", "Chat");
        if (show) ThreadView.ScrollToEnd();
    }
    TextBox Message(string value, bool user)
    {
        Empty.Visibility = Visibility.Collapsed;
        ThreadView.Visibility = Visibility.Visible;
        var text = new TextBox
        {
            Text = value,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            Foreground = user ? Brushes.White : Foreground,
            Padding = new Thickness(0),
            IsTabStop = false
        };
        Messages.Children.Add(new Border
        {
            Child = text,
            Padding = new Thickness(9, 5, 9, 5),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 2, 6, 2),
            MaxWidth = 342,
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = new SolidColorBrush(user ? Color.FromRgb(40, 100, 235) : Color.FromArgb(215, 255, 255, 255))
        });
        if (Messages.Children.Count > 40) Messages.Children.RemoveAt(0);
        ThreadView.ScrollToEnd();
        return text;
    }
    void Reply(string goal, string answer, string? historyAnswer = null)
    {
        run?.Token.ThrowIfCancellationRequested();
        finished = true;
        ClearFailure();
        Notice.Visibility = Visibility.Collapsed;
        Notice.Text = answer;
        Message(answer, false);
        SetConversation(true);
        ReadReply(answer);
        RememberTurn(goal, historyAnswer ?? answer);
        if (!live) Goal.Clear();
    }
    void RememberTurn(string goal, string answer)
    {
        turns.Add(new Turn(goal, answer));
        if (turns.Count > 6) turns.RemoveAt(0);
    }
    internal static async Task<Target> LaunchNotepad(CancellationToken ct, string? fixture = null)
    {
        var before = Native.Windows().Select(t => t.Handle).ToHashSet();
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
        if (fixture != null) info.ArgumentList.Add(fixture);
        ApiSettings.StripKeys(info);
        using var proc = Process.Start(info);
        for (int i = 0; i < 55; i++)
        {
            await Task.Delay(100, ct);
            var w = Native.Windows().FirstOrDefault(x => x.Process.Equals("notepad", StringComparison.OrdinalIgnoreCase)
                         && (fixture != null ? x.Title.Contains(Path.GetFileNameWithoutExtension(fixture))
                                             : !before.Contains(x.Handle) || x.Active));
            if (w != null) { await Task.Delay(300, ct); return w; }
        }
        throw new InvalidOperationException("未找到新打开的记事本。");
    }

    internal async Task<Target> ResolvePhase(WorkPhase phase, WorkflowState flowState, IReadOnlyList<AppOption> phaseOptions,
        DeepSeek model, CancellationToken ct)
    {
        var request = phase.TargetDecision;
        if (request.App == "desktop" && phase.Op == "operate") return ShellDesktop.Resolve(null);
        if (request.Inferred) return await ResolveInferred(request, phase.Text, ct, phase is {Op:"deliver", ServiceInbox:true, From:>0});
        if (request.App is "current" or "last")
        {
            var pinned=flowState.Origins[(request.App, phase.Browser)];
            return WindowChoice.Match(Native.Windows(),pinned) ??
                throw new InvalidOperationException(UiLang.Pick("任务开始时的窗口已关闭，未操作其他窗口。",
                    "The original window closed. No other window was used."));
        }
        else
        {
            var windows = Native.Windows();
            var names = AppCatalog.ProductNames(phase.Text, request);
            var existing = await Task.Run(() => AppCatalog.RunningProducts(windows, names, ct), ct);
            if (existing.Count != 0)
                return await LauncherReady.Existing(WindowChoice.Choose(existing, phase.Text, foregroundAnchor.Match(windows), previous, phase.Op is "open" or "document")
                    ?? throw new InvalidOperationException(UiLang.Pick("有多个同名窗口，无法确定操作目标。", "Multiple matching windows. Could not identify the target.")), ct);
            // A window listed during planning may now be in the tray.
            // Only the fresh window scan above can supply a running app.
            var installed = phaseOptions.Where(o => o.Source != "运行中").ToArray();
            if (await AppCatalog.ResolveOption(phase.Text, installed, request, ct, includePackages:true) is { } match)
                return await match.Open(ct);
        }
        return await Resolve(request.App, phase.Text, ct, request, resolver: model);
    }

    internal async Task<Target> Resolve(string name, string goal, CancellationToken ct, Decision? decision = null, bool existingOnly = false, DeepSeek? resolver = null)
    {
        if (string.IsNullOrWhiteSpace(name)) name = "current";
        var key = WorkspaceApps.Canonical(name.Trim()).ToLowerInvariant();
        if (key.EndsWith(".exe")) key = key[..^4];
        var windows = Native.Windows();
        if (key is "current" or "last")
        {
            // Let a closing popup return focus and visibility to its owner.
            // Only a miss incurs a second enumeration. No activation or input
            // occurs until the original identity has been resolved.
            var anchor = foregroundAnchor;
            var recent = previous;
            var closeWindow = decision?.CloseWindow == true;
            var context = WindowChoice.Context(windows, key == "last", anchor, recent, closeWindow);
            if (context != null) return context;
            await Task.Delay(90, ct);
            return WindowChoice.Context(Native.Windows(), key == "last", anchor, recent, closeWindow) ??
                throw new InvalidOperationException(UiLang.Pick("暂时无法定位原窗口，未切换到其他窗口。",
                    "Could not locate the original window. No other window was selected."));
        }
        var foreground = foregroundAnchor.Match(windows);
        if (existingOnly)
        {
            var names = AppCatalog.ProductNames(goal, decision ?? new("operate", name)).Append(key)
                .Append(TabCloseRequest.BrowserProcess(key) ?? "").Select(AppCatalog.Compact)
                .Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var running = windows.Where(w => names.Contains(AppCatalog.Compact(w.Process)) ||
                names.Contains(AppCatalog.Compact(w.Title)) || key == "practice" && w.Title.Contains("练习场")).ToList();
            return WindowChoice.Choose(running, goal, foreground, previous) ??
                throw new InvalidOperationException("未定位到指定的现有窗口，未启动新应用。");
        }
        if (key is "calculator" or "计算器")
        {
            var calc = await Calculator.Launch(ct);
            await Task.Delay(300, ct);
            return calc;
        }
#if DEVTOOLS
        if (key is "practice" or "练习场")
        {
            var practices = windows.Where(w => w.Process == "OpenSkydive.Win" && w.Title.Contains("练习场")).ToList();
            if (WindowChoice.Choose(practices, goal, foreground, previous, decision?.Mode == "open") is { } practice) return practice;
            using var child = App.OpenPractice();
            return await App.FindPractice(child, ct);
        }
#endif
        bool notepad = key is "notepad" or "记事本" or "notepad.exe";
        if (key is "edge" or "msedge.exe" or "microsoft edge") key = "msedge";
        if (key is "google chrome" or "chrome.exe" or "谷歌浏览器") key = "chrome";
        if (notepad) key = "notepad";
        var genericBrowser = key is "msedge" or "browser" && goal.Contains("浏览器") && Destination.Requested(goal) == null
            && !goal.Contains("edge", StringComparison.OrdinalIgnoreCase);
        var matches = windows.Where(t => genericBrowser
            ? t.Process.ToLowerInvariant() is "msedge" or "chrome" or "firefox" or "brave"
            : AppCatalog.Compact(t.Process).Equals(AppCatalog.Compact(key), StringComparison.OrdinalIgnoreCase)).ToList();
        if (genericBrowser && matches.Count == 0) return await Browser.Launch(null, ct);
        if (key == "msedge" && matches.Count == 0 && goal.Contains("edge", StringComparison.OrdinalIgnoreCase))
            return await Browser.Launch(null, ct, preferred: BrowserKind.Edge);
        if (key == "chrome" && matches.Count == 0 && (goal.Contains("chrome", StringComparison.OrdinalIgnoreCase) || goal.Contains("谷歌浏览器")))
            return await Browser.Launch(null, ct, preferred: BrowserKind.Chrome);
        if (matches.Count == 0 && !notepad && key.Length >= 2 && AppCatalog.Mentions(goal, key))
        {
            // During a switch, a tab title may contain the name of the
            // requested client. Prefer the registered desktop entry.
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AppCatalog.Compact(key) };
            if (await PackagedApps.Find(names, ct, desktopOnly: true) is { } client) return await client.Open(ct);
            if (decision?.OpenLocal != true)
                matches = windows.Where(t => t.Title.Contains(key, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (notepad && (matches.Count == 0 || goal.Contains("新建记事本"))) return await LaunchNotepad(ct);
        if (WindowChoice.Choose(LauncherReady.PreferWorking(matches), goal, foreground, previous, decision?.Mode == "open") is { } match)
            return await LauncherReady.Existing(match, ct);
        if (matches.Count > 1)
            throw new InvalidOperationException("有多个同名窗口，无法确定目标。请在指令中加上文件名或页面标题。");
        var executable = WorkspaceApps.Installed(key, goal);
        if (executable != null) return await WorkspaceApps.Launch(executable, ct);
        var option = await AppCatalog.Alternate(goal, decision ?? new Decision("operate", name), ct);
        if (option == null && resolver != null && decision?.InApp != true && !AppCatalog.MentionsLauncher(goal) &&
            await resolver.InferProduct(goal, ct) is { } inferred)
            option = await AppCatalog.Alternate(goal, inferred, ct);
        if (option != null)
        {
            Inform(UiLang.Pick($"正在打开 {option.Name} · {option.Source}", $"Opening {option.Name}…"));
            return await option.Open(ct);
        }
        throw new InvalidOperationException("没找到应用，试试其他名称。");
    }
}
