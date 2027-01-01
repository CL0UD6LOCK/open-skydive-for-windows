using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

internal enum BrowserKind { Edge, Chrome }
// Shortcuts resolve names to origins only. No page selectors or task sequences.
internal sealed record Destination(Uri? Address, bool OpenOnly, BrowserKind? Preferred = null)
{
    static readonly Dictionary<string, string> Sites = new(StringComparer.OrdinalIgnoreCase)
    {
        ["B站"] = "www.bilibili.com",
        ["哔哩哔哩"] = "www.bilibili.com",
        ["bilibili"] = "www.bilibili.com",
        ["知乎"] = "www.zhihu.com",
        ["百度"] = "www.baidu.com",
        ["必应"] = "www.bing.com",
        ["维基百科"] = "zh.wikipedia.org",
        ["GitHub"] = "github.com",
        ["YouTube"] = "www.youtube.com",
        ["豆瓣"] = "www.douban.com",
        ["谷歌"] = "www.google.com",
        ["小红书"] = "www.xiaohongshu.com"
    };
    const string Open = @"(?:打开|启动|进入|前往|访问|去|上)";
    const string BrowserName = @"(?:(?<edge>(?:微软|microsoft\s*)?edge(?:浏览器)?)|(?<chrome>(?:google\s*)?chrome(?:浏览器)?|谷歌浏览器)|浏览器)";
    static readonly Regex Start = new(@"^\s*(?:请|麻烦|帮我|给我|请帮我)*\s*(?:(?:用|使用|在|通过)\s*" + BrowserName + @"(?:里|中)?\s*|" + Open + @"\s*(?:" + BrowserName + @"\s*)?)", RegexOptions.IgnoreCase);
    internal static BrowserKind? Requested(string goal)
    {
        var prefix = Start.Match(goal);
        return prefix.Groups["chrome"].Success ? BrowserKind.Chrome : prefix.Groups["edge"].Success ? BrowserKind.Edge : null;
    }
    internal static Destination? FromGoal(string goal)
    {
        var prefix = Start.Match(goal);
        if (!prefix.Success || goal.Contains('？') || goal.EndsWith('?')) return null;
        var rest = goal[prefix.Length..].Trim(' ', '，', ',', '。', '！', '!');
        if (rest.Length == 0 && Regex.IsMatch(prefix.Value, BrowserName, RegexOptions.IgnoreCase)) return new(null, true, Requested(goal));
        rest = Regex.Replace(rest, @"^(?:然后|并|再|接着|后)?\s*" + Open + @"?\s*", "");
        rest = Regex.Replace(rest, @"^([a-zA-Z])\s+站", "$1站");
        var host = Regex.Match(rest, @"^(?:https://)?(?:[a-z0-9-]+\.)+[a-z]{2,}(?:/[a-z0-9._~%/-]*)?", RegexOptions.IgnoreCase);
        Uri? uri = null;
        int length = 0;
        if (host.Success)
        {
            var text = host.Value;
            if (!Uri.TryCreate(text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? text : "https://" + text, UriKind.Absolute, out uri) ||
               !Browser.PublicHttps(uri)) return null;
            length = host.Length;
        }
        else
        {
            foreach (var (name, domain) in Sites)
            {
                if (!rest.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                uri = new Uri("https://" + domain);
                length = name.Length;
                break;
            }
        }
        if (uri == null) return null;
        var tail = rest[length..].Trim();
        if (Regex.IsMatch(tail, @"^[a-zA-Z0-9@:/#?._-]|^(?:是什么|怎么|为什么|失败|的时候|时会|的问题|的原因)")) return null;
        return new(uri, Regex.IsMatch(tail, @"^(?:首页)?[，,。!！\s]*$"), Requested(goal));
    }
}

internal sealed record PageInfo(string Host, string Path, string Title, int? Clock, bool Playing = false);
internal sealed class Browser(Uri origin)
{
    internal static async Task WaitForRefresh(Target target, int attempt, CancellationToken ct)
    {
        target.Guard(ct);
        if (attempt > 4)
            throw new InvalidOperationException(UiLang.Pick("网页持续切换，未能取得稳定画面。",
                "The page kept changing. Could not capture a stable view."));
        await Task.Delay(80 * attempt, ct);
        target.Guard(ct);
    }
    internal static bool PublicHttps(Uri u) => u.IsAbsoluteUri && u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0 &&
        u.HostNameType == UriHostNameType.Dns && u.Host.Contains('.') && !u.IsLoopback &&
        !Regex.IsMatch(u.Host, @"\.(?:local|localhost|internal|lan)$", RegexOptions.IgnoreCase);
    internal bool Allows(Uri u)
    {
        if (origin.IsFile) return u.IsFile && !u.IsUnc && string.Equals(Path.GetDirectoryName(u.LocalPath), Path.GetDirectoryName(origin.LocalPath), StringComparison.OrdinalIgnoreCase);
        var site = origin.Host.StartsWith("www.") ? origin.Host[4..] : origin.Host;
        return PublicHttps(u) && (u.Host == site || u.Host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase));
    }
    static string? Executable(BrowserKind kind)
    {
        var path = kind == BrowserKind.Chrome ? @"Google\Chrome\Application\chrome.exe" : @"Microsoft\Edge\Application\msedge.exe";
        return new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData }
            .Select(Environment.GetFolderPath).Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, path)).FirstOrDefault(File.Exists);
    }
    internal static BrowserKind DefaultKind()
    {
        try
        {
            using var choice = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            if (choice?.GetValue("ProgId") is string id && id.StartsWith("ChromeHTML", StringComparison.OrdinalIgnoreCase)
                && Executable(BrowserKind.Chrome) != null) return BrowserKind.Chrome;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        return Executable(BrowserKind.Edge) != null ? BrowserKind.Edge : BrowserKind.Chrome;
    }
    internal static async Task<Target> Launch(Uri? destination, CancellationToken ct, string? testProfile = null, BrowserKind? preferred = null,
        string? fixtureTitle = null, IReadOnlyList<Uri>? fixtureTabs = null, bool narrowFixture = false)
    {
        var kind = preferred ?? (testProfile != null ? BrowserKind.Edge : DefaultKind());
        var exe = Executable(kind) ?? throw new InvalidOperationException($"未找到 {kind}，请检查安装或指定其他浏览器。");
        var name = Path.GetFileNameWithoutExtension(exe);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        ApiSettings.StripKeys(start);
        if (testProfile != null)
        {
            if (fixtureTitle != null) start.ArgumentList.Add("--force-renderer-accessibility");
            if (destination == null || !destination.IsFile && !PublicHttps(destination)) throw new InvalidOperationException("无效测试地址。");
            if (kind == BrowserKind.Chrome) start.ArgumentList.Add("--incognito");
            else if (!destination.IsFile) start.ArgumentList.Add("--inprivate");
            foreach (var arg in new[]{"--user-data-dir="+testProfile,"--disable-sync","--disable-extensions","--no-first-run",
                "--disable-background-networking","--no-default-browser-check",narrowFixture ? "--window-size=660,640" : "--window-size=1000,740"})
                start.ArgumentList.Add(arg);
        }
        else if (destination != null && !PublicHttps(destination)) throw new InvalidOperationException("不支持的导航地址。");
        start.ArgumentList.Add("--new-window");
        start.ArgumentList.Add(destination?.AbsoluteUri ?? (kind == BrowserKind.Chrome ? "chrome://newtab/" : "edge://newtab/"));
        if (fixtureTabs != null)
        {
            if (testProfile == null || fixtureTitle == null || destination?.IsFile != true ||
                fixtureTabs.Any(u => !u.IsFile || u.IsUnc || Path.GetDirectoryName(u.LocalPath) != Path.GetDirectoryName(destination.LocalPath)))
                throw new InvalidOperationException("附加测试标签页仅支持同一目录的本地页面。");
            foreach (var page in fixtureTabs) start.ArgumentList.Add(page.AbsoluteUri);
        }
        var before = Native.Windows().Select(w => w.Handle).ToHashSet();
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{kind} 启动失败。");
        for (int i = 0; i < 90; i++)
        {
            await Task.Delay(120, ct);
            var windows = Native.Windows().Where(w => !before.Contains(w.Handle) &&
                w.Process.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                (testProfile == null || w.Pid == process.Id) &&
                (fixtureTitle == null || w.Title.Contains(fixtureTitle))).ToList();
            if (windows.Count == 1 && (windows[0].Active || testProfile != null || i > 10))
                return windows[0];
        }
        throw new InvalidOperationException($"未能识别新打开的 {kind} 窗口，已保留原有标签页。");
    }
    static string? Url(UI e) => e.TryGetCurrentPattern(ValuePattern.Pattern, out var p) ? ((ValuePattern)p).Current.Value : null;

    internal static string? Locator(UI e) => Locator(Url(e));

    internal static string? Locator(string? raw)
    {
        // An ARIA link can be an in-page control without a navigation URL.
        // Keep it distinct from a malformed or unsupported destination.
        if (string.IsNullOrEmpty(raw)) return "";
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return null;
        // Never include local paths, query strings, credentials or fragments in the prompt.
        return uri.IsFile ? Path.GetFileName(uri.LocalPath) : uri.Host + uri.AbsolutePath[..Math.Min(90, uri.AbsolutePath.Length)];
    }
    string? boundDocument;
    internal static Browser Attach(Target target, CancellationToken ct, Browser? fixture = null)
    {
        target.Guard(ct);
        var root = UI.FromHandle(target.Handle);
        var docs = root.FindAll(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.Document));
        foreach (UI doc in docs)
        {
            if (doc.Current.IsOffscreen || !Uri.TryCreate(Url(doc), UriKind.Absolute, out var address) || address.Scheme == "about") continue;
            if (!PublicHttps(address) && !(address.IsFile && fixture?.Allows(address) == true))
                throw new InvalidOperationException("无法核实当前网页地址，未输入。");
            target.Guard(ct);
            return new Browser(address) { boundDocument = string.Join(".", doc.GetRuntimeId()) };
        }
        throw new ElementNotAvailableException("还未找到当前页面。");
    }
    UI? Page(Target target)
    {
        var root = UI.FromHandle(target.Handle);
        var docs = root.FindAll(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, ControlType.Document));
        foreach (UI doc in docs)
        {
            if (doc.Current.IsOffscreen || !Uri.TryCreate(Url(doc), UriKind.Absolute, out var u) || u.Scheme == "about") continue;
            if (!Allows(u)) throw new InvalidOperationException("页面离开了指定站点，已暂停。请检查当前标签页。");
            if (boundDocument != null && boundDocument != string.Join(".", doc.GetRuntimeId()))
                throw new InvalidOperationException("选定的网页已切换，未继续操作。");
            return doc;
        }
        return null;
    }
    public async Task WaitReady(Target t, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            t.Guard(ct);
            try
            {
                if (await Task.Run(() => Page(t) != null, ct).WaitAsync(TimeSpan.FromSeconds(4), ct)) return;
            }
            catch (ElementNotAvailableException) { }
            await Task.Delay(250, ct);
        } while (timer.Elapsed.TotalSeconds < 14);
        throw new InvalidOperationException("浏览器已打开，未能确认目标站点加载完成。");
    }
    internal Snapshot Inspect(Target t, CancellationToken ct, bool vision, bool media)
    {
        t.Guard(ct);
        var doc = Page(t) ?? throw new ElementNotAvailableException();
        if (!Uri.TryCreate(Url(doc), UriKind.Absolute, out var address))
            throw new ElementNotAvailableException();
        if (!Allows(address)) throw new InvalidOperationException("标签页已改变。");
        var document = string.Join(".", doc.GetRuntimeId());
        var title = doc.Current.Name;
        var page = new PageInfo(address.IsFile ? "local" : address.Host, address.IsFile ? Path.GetFileName(address.LocalPath) :
            address.AbsolutePath[..Math.Min(100, address.AbsolutePath.Length)], title[..Math.Min(title.Length, 100)], media ? ReadClock(doc) : null);
        var view = Desktop.Scan(t, ct, vision, true, doc);
        view = view with { Page = page, Location = address, VisualDocument = document };
        if (!vision) return view;
        var captured = WindowImage.Capture(t, view, ct);
        // The page may navigate while the accessibility tree or pixels are being read.
        // Never hand that mixed observation to the planner, even on receipt checks.
        t.Guard(ct);
        Check(t, view, null);
        return captured;
    }
    // Uri.Equals ignores fragment routes. Keep the full address and document
    // identity local, and invalidate old coordinates even on a same-URL reload.
    internal static bool SamePage(Snapshot before, Snapshot after) =>
        before.Location?.AbsoluteUri == after.Location?.AbsoluteUri && before.VisualDocument == after.VisualDocument;

    static bool Matches(UI doc, Snapshot view) =>
        Uri.TryCreate(Url(doc), UriKind.Absolute, out var current) && current.AbsoluteUri == view.Location?.AbsoluteUri &&
        (view.VisualDocument == null || view.VisualDocument == string.Join(".", doc.GetRuntimeId()));
    internal void CheckPagePoint(Target target, Native.Pt point)
    {
        var doc = Page(target);
        if (doc == null || !Desktop.ToBox(doc.Current.BoundingRectangle).Contains(point))
            throw new TargetUnavailableException("落点不在网页内容区域。");
    }
    internal void Check(Target target, Snapshot view, ControlRef? item)
    {
        var doc = Page(target);
        if (doc == null || !Matches(doc, view))
            throw new ElementNotAvailableException("标签页已经改变，请重新观察。");
        if (item?.Role == "Hyperlink")
        {
            var raw = Url(item.Element);
            if (item.Link == "" && string.IsNullOrEmpty(raw) &&
                !string.IsNullOrWhiteSpace(item.Name) && item.Element.Current.Name.Trim() == item.Name) return;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var destination) || !Allows(destination) || item.Link != Locator(raw))
                throw new InvalidOperationException("链接已变更或离开指定站点，未点击。");
        }
    }
    // Local comparison only. Keep editor values out of the result check and
    // never ship the surrounding text to the planner.
    internal SubmissionReceipt VisibleLabels(Target target, Snapshot view, CancellationToken ct)
    {
        target.Guard(ct);
        var doc = Page(target) ?? throw new ElementNotAvailableException();
        if (!Matches(doc, view))
            throw new ElementNotAvailableException();
        var labels = view.Items.Where(i => !i.Editable)
            .Select(i => new SubmissionReceipt.Fragment(i.Name, i.Rect)).ToList();
        var cache = new CacheRequest();
        cache.Add(UI.NameProperty);
        cache.Add(UI.IsPasswordProperty);
        cache.Add(UI.BoundingRectangleProperty);
        using var active = cache.Activate();
        var visible = new AndCondition(new PropertyCondition(UI.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(UI.IsOffscreenProperty, false));
        foreach (UI node in doc.FindAll(TreeScope.Descendants, visible))
        {
            ct.ThrowIfCancellationRequested();
            var c = node.Cached;
            if (!c.IsPassword && !c.BoundingRectangle.IsEmpty && view.Bounds.Contains(Desktop.ToBox(c.BoundingRectangle).Center))
                labels.Add(new(c.Name, Desktop.ToBox(c.BoundingRectangle)));
        }
        target.Guard(ct);
        return new(labels);
    }

    static int? ReadClock(UI page)
    {
        int? clock = null;

        var cache = new CacheRequest();
        cache.Add(UI.IsOffscreenProperty);
        cache.Add(UI.NameProperty);
        cache.Add(UI.ControlTypeProperty);
        using var active = cache.Activate();
        var controls = page.FindAll(TreeScope.Descendants, new OrCondition(
            new PropertyCondition(UI.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(UI.ControlTypeProperty, ControlType.Slider)));
        foreach (UI e in controls)
        {
            var c = e.Cached;
            if (c.IsOffscreen) continue;
            var name = c.Name.Trim();
            if (c.ControlType == ControlType.Slider && Regex.IsMatch(name, "视频进度|播放进度|Seek", RegexOptions.IgnoreCase)
                && e.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range))
                return (int)((RangeValuePattern)range).Current.Value;
            if (c.ControlType != ControlType.Text || clock != null) continue;
            var m = Regex.Match(name, @"^(?:(\d{1,2}):)?(\d{1,2}):([0-5]\d)(?:\s*/\s*[\d:]+)?$");
            if (m.Success) clock = (int.TryParse(m.Groups[1].Value, out var hours) ? hours * 3600 : 0)
                    + int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value);
        }
        return clock;
    }

}
