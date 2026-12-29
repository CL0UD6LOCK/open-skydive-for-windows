using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenSkydive;

public partial class MainWindow
{
    readonly List<Turn> turns = [];
    Target? previous, foreground, currentTask;
    internal Target? TestBrowser { get; private set; }
    void Automatic_Click(object s, RoutedEventArgs e) => Automatic();
    void Automatic()
    {
        selected = null; Choices.IsOpen = false; Vision.IsChecked = false;
        TargetTitle.Text = "自动";
        Hint.Text = "想让我做什么？";
    }
    void ResetChat(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        EndVoice(); StopSpeech();
        Automatic();
        turns.Clear();
        previous = foreground = null;
        Messages.Children.Clear();
        ThreadView.Visibility = Visibility.Collapsed;
        Empty.Visibility = Visibility.Visible;
        SetConversation(false);
        Notice.Visibility = Visibility.Collapsed;
        Goal.Clear(); Goal.Focus();
    }
    void Chat_Click(object sender, RoutedEventArgs e)
    {
        SetConversation(Conversation.Visibility != Visibility.Visible);
        Goal.Focus();
    }
    void SetConversation(bool show)
    {
        if (show) Settings.Visibility = Visibility.Collapsed;
        Conversation.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ChatText.Text = show ? "收起" : "对话";
        if (show) ThreadView.ScrollToEnd();
    }
    void Message(string value, bool user)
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
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 4, 8, 4),
            MaxWidth = 376,
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = new SolidColorBrush(user ? Color.FromRgb(40, 100, 235) : Color.FromArgb(215, 255, 255, 255))
        });
        if (Messages.Children.Count > 40) Messages.Children.RemoveAt(0);
        ThreadView.ScrollToEnd();
    }
    void Reply(string goal, string answer)
    {
        Notice.Visibility = Visibility.Collapsed;
        Notice.Text = answer;
        Message(answer, false);
        SetConversation(true);
        ReadReply(answer);
        turns.Add(new Turn(goal, answer));
        if (turns.Count > 6) turns.RemoveAt(0);
        Goal.Clear();
        Automatic();
    }
    internal static async Task<Target> LaunchNotepad(CancellationToken ct, string? fixture = null)
    {
        var before = Native.Windows().Select(t => t.Handle).ToHashSet();
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
        if (fixture != null) info.ArgumentList.Add(fixture);
        info.Environment.Remove("DEEPSEEK_API_KEY");
        using var proc = Process.Start(info);
        for (int i = 0; i < 55; i++)
        {
            await Task.Delay(100, ct);
            var w = Native.Windows().FirstOrDefault(x => x.Process.Equals("notepad", StringComparison.OrdinalIgnoreCase)
                         && (!before.Contains(x.Handle) || x.Active) && (fixture == null || x.Title.Contains(Path.GetFileNameWithoutExtension(fixture))));
            if (w != null) { await Task.Delay(300, ct); return w; }
        }
        throw new InvalidOperationException("未找到新打开的记事本。");
    }
    static bool Valid(Target? t) => t != null && Native.Pid(t.Handle) == t.Pid;
    async Task<Target> Resolve(string name, string goal, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("请告诉我要在哪个应用里操作。");
        var key = WorkspaceApps.Canonical(name.Trim()).ToLowerInvariant();
        var windows = Native.Windows();
        if (key is "current" or "last")
        {
            var context = key == "current" ? foreground : previous;
            if (Valid(context)) return context!;
            throw new InvalidOperationException("没有可用的上下文窗口，请在消息里告诉我应用名。");
        }
        if (key is "calculator" or "计算器")
        {
            var calc = await Calculator.Launch(ct);
            await Task.Delay(300, ct);
            return calc;
        }
        if (key is "practice" or "练习场")
        {
            if (Valid(previous) && previous!.Process == "OpenSkydive.Win" && previous.Title.Contains("练习场"))
                return previous;
            using var child = App.OpenPractice();
            return await App.FindPractice(child, ct);
        }
        bool notepad = key is "notepad" or "记事本" or "notepad.exe";
        if (key is "edge" or "msedge.exe" or "microsoft edge") key = "msedge";
        if (key is "google chrome" or "chrome.exe" or "谷歌浏览器") key = "chrome";
        if (notepad) key = "notepad";
        var matches = windows.Where(t => t.Process.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (key == "msedge" && matches.Count == 0 && goal.Contains("edge", StringComparison.OrdinalIgnoreCase))
            return await Browser.Launch(null, ct, preferred: BrowserKind.Edge);
        if (key == "chrome" && matches.Count == 0 && (goal.Contains("chrome", StringComparison.OrdinalIgnoreCase) || goal.Contains("谷歌浏览器")))
            return await Browser.Launch(null, ct, preferred: BrowserKind.Chrome);
        if (matches.Count == 0 && !notepad && key.Length >= 2)
            matches = windows.Where(t => t.Title.Contains(key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (notepad && (matches.Count == 0 || goal.Contains("新建记事本"))) return await LaunchNotepad(ct);
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1)
        {
            var named = matches.Where(t => t.Title.Length > 2 && goal.Contains(t.Title, StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count == 1) return named[0];
            WindowList.ItemsSource = matches;
            Choices.IsOpen = true;
            throw new InvalidOperationException("找到多个匹配窗口，请选一个再发送。");
        }
        var executable = WorkspaceApps.Installed(key, goal);
        if (executable != null)
        {
            if (!new Confirmation("启动已安装的应用", executable, null).Ask(ct))
                throw new InvalidOperationException("未批准启动，已停止。");
            return await WorkspaceApps.Launch(executable, ct);
        }
        throw new InvalidOperationException("没有找到对应窗口或已注册的桌面应用。请提供更具体的应用名或窗口标题。");
    }
}
