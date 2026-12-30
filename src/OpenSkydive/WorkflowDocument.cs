using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal sealed partial class Agent
{
    static BitmapSource CaptureOriginal(Target source,string text,CancellationToken ct)
    {
        source.Guard(ct);
        var bounds=Bounds(source.Handle);
        bool page=TabCloseRequest.BrowserWindow(source) &&
            !Regex.IsMatch(text,@"当前窗口|这个窗口|\bwindow\b",RegexOptions.IgnoreCase);
        void Check()
        {
            source.Guard(ct);
            if (Bounds(source.Handle)!=bounds || Title(source.Handle)!=source.Title)
                throw new InvalidOperationException(UiLang.Pick("原窗口内容已切换，未使用其他页面。","The original view changed. No other page was used."));
        }
        Check();
        var crop=Int32Rect.Empty;
        if (page)
        {
            // Only the visible document area belongs in the attachment,
            // not the address bar, neighbouring tabs, or topmost overlays.
            var root=AutomationElement.FromHandle(source.Handle);
            var query=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document);
            var documents=root.FindAll(TreeScope.Descendants,query);
            // Newly activated renderers may expose their document a few
            // frames after their top-level window becomes available.
            for (var i=0;documents.Count==0 && i<8;i++)
            {
                ct.WaitHandle.WaitOne(100);
                Check();
                documents=root.FindAll(TreeScope.Descendants,query);
            }
            long area=0;
            foreach (AutomationElement doc in documents)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (doc.Current.IsOffscreen) continue;
                    var rect=doc.Current.BoundingRectangle;
                    if (rect.IsEmpty) continue;
                    var box=Desktop.ToBox(rect);
                    int x=Math.Max(bounds.Left,box.Left), y=Math.Max(bounds.Top,box.Top);
                    int w=Math.Min(bounds.Right,box.Right)-x, h=Math.Min(bounds.Bottom,box.Bottom)-y;
                    if (w<32 || h<32 || (long)w*h<=area) continue;
                    crop=new(x-bounds.Left,y-bounds.Top,w,h);
                    area=(long)w*h;
                }
                catch (ElementNotAvailableException) { }
            }
            if (area==0) throw new InvalidOperationException(UiLang.Pick("未定位到原网页的可见区域，未截取其他内容。",
                "Could not locate the original page viewport. No other content was captured."));
        }
        var pixels=WindowImage.Frame(source,bounds,Math.Max(bounds.Width,bounds.Height),ct);
        Check();
        if (page) pixels=new CroppedBitmap(pixels,crop);
        pixels.Freeze();
        return pixels;
    }

    static DesktopImage ClipboardImage(PointerWindow pointer,BitmapSource pixels)
    {
        var encoder=new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        using var stream=new MemoryStream();
        encoder.Save(stream);
        return new(new WindowInteropHelper(pointer).EnsureHandle(),stream.ToArray()[14..]);
    }

    // A multi-window editor can open the new document on another virtual
    // desktop. Its frame is evidence only, never an input destination.
    internal static nint HiddenDocumentFrame(int editorPid, string name)
    {
        nint frame = 0;
        EnumWindows((h, _) =>
        {
            if (Pid(h) != editorPid || !IsWindowVisible(h) || !IsWindowEnabled(h) ||
                (GetWindowLongW(h, -20) & 0x80) != 0 || !ShellCloaked(h)) return true;
            if (!Regex.IsMatch(Title(h), @"(?<![\w-])" + Regex.Escape(name) + @"(?![\w-])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true;
            if (frame != 0) { frame = 0; return false; }
            frame = h;
            return true;
        }, 0);
        return frame;
    }

    async Task<Target> ShowDocument(Target editor, WorkflowOutput file, bool fileOnly, CancellationToken ct)
    {
        file.Verify();
        editor.Guard(ct);
        var name=Path.GetFileNameWithoutExtension(file.Path);
        Switching=true;
        try
        {
            // Resolve the already activated editor locally. File associations
            // can point to another application. Neither path comes from the model.
            using var process=Process.GetProcessById(editor.Pid);
            var executable=process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) ||
                !Path.GetFileNameWithoutExtension(executable).Equals(editor.Process,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(UiLang.Pick("无法核实文档编辑器。","Could not verify the document editor."));
            var start=new ProcessStartInfo(executable) { UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(executable)! };
            start.ArgumentList.Add(file.Path);
            ApiSettings.StripKeys(start);
            editor.Guard(ct);
            using var opened=Process.Start(start);
            long until=Environment.TickCount64+12000;
            long stableSince=0;
            Target? candidate=null;
            nint hidden=0;
            long hiddenSince=0;
            do
            {
                await Task.Delay(120,ct);
                var window=Native.Windows().FirstOrDefault(w=>w.Process.Equals(editor.Process,StringComparison.OrdinalIgnoreCase)
                    && w.Title.Contains(name,StringComparison.OrdinalIgnoreCase));
                if (window==null)
                {
                    candidate=null;
                    if (!fileOnly) continue;
                    var frame=HiddenDocumentFrame(editor.Pid,name);
                    // DWM can mark a newly foregrounded document as cloaked
                    // even while it owns focus. Only accept that same frame
                    // or its original editor as the anchor for the next switch.
                    if (!editor.Active && GetForegroundWindow()!=frame) { hidden=0; continue; }
                    if (frame==0 || frame!=hidden)
                    {
                        hidden=frame;
                        hiddenSince=Environment.TickCount64;
                        continue;
                    }
                    if (Environment.TickCount64-hiddenSince<600) continue;
                    file.Verify();
                    var anchor=editor.Active ? editor : editor with { Handle=frame, Title=Title(frame) };
                    anchor.Guard(ct);
                    ActiveTarget=anchor;
                    return anchor;
                }
                hidden=0;
                if (!editor.Active && !window.Active) break;
                // Wait for a stable document title and the end of the
                // editor's loading transition before changing foreground.
                if (window!=candidate || !IsWindowEnabled(window.Handle))
                {
                    candidate=window;
                    stableSince=Environment.TickCount64;
                    continue;
                }
                if (Environment.TickCount64-stableSince<240) continue;
                await SwitchTo(editor,window,ct);
                file.Verify();
                return window;
            } while (Environment.TickCount64<until);
            throw new InvalidOperationException(UiLang.Pick("文档已保存，未能在指定编辑器中核实，未发送。","Saved the document but could not verify the editor. Nothing sent.")+" "+file.Path);
        }
        finally { Switching=false; }
    }
}
