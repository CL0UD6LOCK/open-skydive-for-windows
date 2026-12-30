using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using static OpenSkydive.Native;
using UI = System.Windows.Automation.AutomationElement;

namespace OpenSkydive;

// Paths are never supplied by the planner. Bind an explicit local source
// from the current request and use the application's own Open dialog.
internal sealed record LocalDocument(string FilePath, bool Only)
{
    internal string Name => Path.GetFileName(FilePath);
    internal static bool Supports(string path) => Types.Contains(Path.GetExtension(path));
    internal FileHit? BoundFile { get; init; }
    internal FileHit? Remember()
    {
        if (BoundFile!=null) return BoundFile;
        try
        {
            var info = new FileInfo(FilePath);
            return info.Exists ? new(FilePath,"local",info.LastWriteTimeUtc,info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
    static readonly Regex PathLiteral = new(
        """(?:["“‘'](?<file>[a-zA-Z]:\\[^<>"“”‘’|?*:\x00-\x1f]+)["”’']|(?<![a-zA-Z0-9_:/\\"“‘'])(?<file>[a-zA-Z]:\\[^<>"“”‘’|?*:\x00-\x1f，。；,;]+\.[a-zA-Z0-9]{1,8})(?=$|[\s，。；,;）)]|[\u4e00-\u9fff]))""",
        RegexOptions.CultureInvariant);
    static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg",".jpeg",".png",".bmp",".webp",".tif",".tiff",".gif",".heic",".avif",".psd",".psb",
        ".txt",".md",".pdf",".docx",".pptx",".xlsx",".csv",".wav",".flac",".mp4",".mov",".mkv"
    };

    internal static LocalDocument? From(string goal, Decision d)
    {
        if (!d.OpenLocal || d.Mode is not ("operate" or "open")) return null;
        var matches = PathLiteral.Matches(goal);
        if (matches.Count != 1 || Regex.Matches(goal, @"[a-zA-Z]:\\").Count != 1 ||
            d.NewDocument || d.InsertDesktopImage || d.CloseWindow || d.Stages is { Length: > 0 })
            throw new InvalidOperationException(UiLang.Pick("需要一个明确的本地源文件，未改动文件。", "Specify one local source document."));
        var file = new LocalDocument(matches[0].Groups["file"].Value, d.OpenOnly || d.Mode=="open");
        file.Check();
        return file;
    }

    internal void Check()
    {
        if (!Supports(FilePath) || FilePath.Length > 1024 ||
            !Path.IsPathFullyQualified(FilePath) || FilePath[1]!=':' || FilePath.IndexOf(':',2)>=0 ||
            FilePath.Contains('/') || !string.Equals(Path.GetFullPath(FilePath), FilePath, StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(FilePath[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidOperationException(UiLang.Pick("仅支持直接打开本地文档、图片和媒体文件。", "Only local documents, images and media are supported."));
        if (!File.Exists(FilePath))
            throw new InvalidOperationException(UiLang.Pick("本机未找到文件 ", "File not found: ") + Name);
        if (BoundFile is { } hit)
        {
            var info = new FileInfo(FilePath);
            if (hit.FilePath != FilePath || info.LastWriteTimeUtc != hit.ModifiedUtc || info.Length != hit.Size ||
                (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new InvalidOperationException(UiLang.Pick("刚找到的文件已变更，未打开其他文件。","The selected file changed. No other file was opened."));
        }
    }

    internal bool InTitle(string title) => Regex.IsMatch(title,
        @"(?:^|[\s*•\[\(])" + Regex.Escape(Name) + @"(?=$|[\s*•\]\)])", RegexOptions.IgnoreCase);

    internal static bool IsNewCanvas(string title) => Regex.IsMatch(title.Trim(),
        @"^(?:新建文档|新建文件|新增文件|新增文件檔|New Document|New Image)$",RegexOptions.IgnoreCase);

    internal static bool IsPicker(string title) => Regex.IsMatch(title.Trim(),
        @"^(打开|開啟|打开文件|開啟檔案|Open|Open File|Open Document)$", RegexOptions.IgnoreCase);

    // The active field must be the filename control of the modal itself,
    // never a search, location, history or Save As field.
    internal static string? ReadName(Target picker, UI? original = null)
    {
        var field = original ?? UI.FocusedElement;
        if (field == null) return null;
        var c = field.Current;
        if (c.ControlType != ControlType.Edit || original == null && !c.HasKeyboardFocus || c.IsOffscreen ||
            !c.IsEnabled || c.IsPassword || c.ProcessId != picker.Pid ||
            !field.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
            pattern is not ValuePattern value || value.Current.IsReadOnly) return null;
        bool named = false;
        for (UI? node = field; node != null; node = TreeWalker.RawViewWalker.GetParent(node))
        {
            var info = node.Current;
            if (info.NativeWindowHandle == picker.Handle) return named ? value.Current.Value : null;
            if (info.ControlType == ControlType.Window || info.ProcessId != picker.Pid) break;
            if (info.AutomationId is "FileNameControlHost" or "1148" ||
                Regex.IsMatch(info.Name, @"^(?:文件名|檔案名稱|File name)(?:\s*\([A-Z]\))?[:：]?$", RegexOptions.IgnoreCase))
                named = true;
        }
        return null;
    }
}

internal sealed partial class Agent
{
    internal LocalDocument? Document { get; set; }
    internal FileHit? LoadedFile { get; private set; }

    async Task<Target> ReturnFromSetup(Target panel,CancellationToken ct)
    {
        static Exception Blocked() => new InvalidOperationException(UiLang.Pick(
            "请先处理编辑器里的对话框，尚未载入图片。","Resolve the editor dialog before opening the source file."));
        var owner = popups.Root;
        if (owner==null || !PopupTracker.OwnedBy(panel.Handle,owner) || !LocalDocument.IsNewCanvas(panel.Title))
            throw Blocked();
        status(UiLang.Pick("正在退出空白文档设置，改用已有图片…","Leaving blank document setup to open the existing image…"));
        Switching = true;
        try
        {
            await Task.Delay(120,ct);
            panel.Guard(ct);
            popups.CheckParents(panel);
            if (PopupTracker.FindModal(owner)?.Handle!=panel.Handle) throw Blocked();
            popups.BeforeClick(panel);
            if (!CancelSetup(panel,ct)) throw Blocked();
            Count++;
            if (await popups.AfterClick(panel,ct) is not { } back || back.Handle!=owner.Handle || popups.InPopup)
                throw Blocked();
            back.Guard(ct);
            return ActiveTarget=back;
        }
        finally { Switching=false; }
    }

    async Task<Target> OpenSource(Target root, LocalDocument file, CancellationToken ct)
    {
        file.Check();
        root.Guard(ct);
        if (TabCloseRequest.BrowserWindow(root) || LocalDocument.IsPicker(Title(root.Handle)) ||
            LocalDocument.IsNewCanvas(Title(root.Handle)) || PopupTracker.FindModal(root) != null)
            throw new InvalidOperationException(UiLang.Pick("请指定打开文件的桌面编辑器。","Choose a desktop editor for the file."));
        status(UiLang.Pick("正在打开 ", "Opening ") + file.Name);
        var windows = new PopupTracker();
        windows.BeforeClick(root);
        Switching = true;
        try
        {
            root.Guard(ct);
            OpenDocumentShortcut();
            var until = Environment.TickCount64 + 14000;
            var repeatAt = Environment.TickCount64 + 3000;
            var stamp = InputStamp();
            var title = Title(root.Handle);
            bool canRepeat = true;
            Target? picker = null;
            while (Environment.TickCount64 < until)
            {
                await Task.Delay(70,ct);
                var h = GetForegroundWindow();
                if (h != root.Handle || !IsWindowEnabled(root.Handle) || InputStamp() != stamp || Title(root.Handle) != title)
                    canRepeat = false;
                if (h == 0 || h == root.Handle)
                {
                    if (canRepeat && stamp != null && Environment.TickCount64 >= repeatAt && MenuOf(root)==0)
                    {
                        canRepeat=false;
                        root.Guard(ct);
                        OpenDocumentShortcut();
                    }
                    continue;
                }
                if (Pid(h)!=root.Pid) throw new ForegroundChangedException();
                if (!windows.NewOwnedDialog(h,root) || !LocalDocument.IsPicker(Title(h))) continue;
                var dialog = new Target(h,root.Pid,root.Process,Title(h));
                dialog.Guard(ct);
                try
                {
                    if (await Read(()=>LocalDocument.ReadName(dialog),ct)!=null) { picker=dialog; break; }
                }
                catch (ElementNotAvailableException) { }
            }
            if (picker==null) throw new InvalidOperationException(UiLang.Pick(
                "未能核实文件选择框，未输入路径。","Could not verify the file picker. No path was entered."));
            void Guard()
            {
                picker.Guard(ct);
                if (!windows.NewOwnedDialog(picker.Handle,root) || !LocalDocument.IsPicker(Title(picker.Handle)))
                    throw new ForegroundChangedException();
            }
            Guard();
            Key("ctrl+a");
            await Task.Delay(60,ct);
            var filename = await Read(()=>UI.FocusedElement,ct);
            if (filename == null || await Read(()=>LocalDocument.ReadName(picker,filename),ct)==null ||
                !await Read(()=>filename.Current.HasKeyboardFocus,ct)) throw new ForegroundChangedException();
            Guard();
            Text(file.FilePath);
            var typedAt = InputStamp();
            var deadline = Environment.TickCount64 + Math.Clamp(1000L + 65L * file.FilePath.Length, 3000L, 18000L);
            for (int i=0;;i++)
            {
                await Task.Delay(80,ct);
                Guard();
                if (await Read(()=>LocalDocument.ReadName(picker),ct) == file.FilePath) break;
                // Explorer can transfer focus to its search box while loading a directory.
                // Re-focus only the original field after matching the entire path.
                if (i is 3 or 12 or 24 && typedAt!=null && InputStamp()==typedAt)
                    await Read(() =>
                    {
                        if (LocalDocument.ReadName(picker,filename) == file.FilePath && !filename.Current.HasKeyboardFocus)
                        {
                            Guard();
                            filename.SetFocus();
                        }
                        return true;
                    },ct);
                if (Environment.TickCount64>=deadline) throw new InvalidOperationException(UiLang.Pick("文件名回读不符，未按回车。","Filename did not match. Enter was withheld."));
            }
            file.Check();
            if (await Read(()=>LocalDocument.ReadName(picker),ct) != file.FilePath) throw new ForegroundChangedException();
            Guard();
            Key("enter");
            Count++;
            Dispatched.Add(UiLang.Pick("打开文件 ", "Open file ") + file.Name);
            status(UiLang.Pick("正在等待编辑器载入 ", "Waiting for the editor to load ") + file.Name);
            until = Environment.TickCount64 + 30000;
            nint stable = 0;
            long since = 0;
            while (Environment.TickCount64 < until)
            {
                await Task.Delay(100,ct);
                var h = GetForegroundWindow();
                if (h!=0 && Pid(h)!=root.Pid) throw new ForegroundChangedException();
                if (h == 0 || h == picker.Handle || IsWindowVisible(picker.Handle) || !IsWindowEnabled(h) ||
                    !file.InTitle(Title(h))) { stable=0;continue; }
                if (stable!=h) { stable=h;since=Environment.TickCount64;continue; }
                if (Environment.TickCount64-since<300) continue;
                var ready = new Target(h,root.Pid,root.Process,Title(h));
                ready.Guard(ct);
                return ActiveTarget = ready;
            }
            throw new InvalidOperationException(UiLang.Pick("已请求打开文件，未能核实当前文档，未继续编辑。",
                "The editor did not confirm the requested document. No edits made."));
        }
        finally { Switching=false; }
    }
}
