using System.Windows.Media.Imaging;
using static OpenSkydive.Native;

namespace OpenSkydive;

// Observe the actual editor, not a re-rendering of the model's intended paths.
// A resize before the first mark is fine. Once ink is down, all observations
// must refer to the same surface and coordinate system.
internal sealed class DrawingOutput(Target editor) : IResultCheck
{
    BitmapSource? before;
    Box bounds;
    System.Windows.Int32Rect clear, proposed;
    readonly List<Step> marks = [];
    int[]? observed;
    int checkedFill;
    internal bool HasMarks => marks.Count != 0;
    internal BitmapSource? Result { get; private set; }

    static InvalidOperationException Changed() => new(UiLang.Pick(
        "绘图窗口或画布已变化，未将其他画面用作附件。",
        "The drawing surface changed. No other content was used as an attachment."));

    BitmapSource ReadFrame(Target target, Snapshot view, CancellationToken ct)
    {
        if (target.Handle != editor.Handle || target.Pid != editor.Pid || view.Bounds != bounds ||
            view.InPopup || view.InMenu || view.LocalFrame == null) throw Changed();
        var pixels = WindowImage.Frame(editor,bounds,int.MaxValue,ct);
        if (view.LocalFrame.Differs(FrameWatch.Sample.From(pixels),null,true)) throw Changed();
        pixels.Freeze();
        return pixels;
    }

    internal async Task Before(Target target, Snapshot view, Step step,CancellationToken ct)
    {
        if (!HasMarks)
        {
            bounds = view.Bounds;
            before = await Task.Run(() => ReadFrame(target,view,ct),ct).WaitAsync(TimeSpan.FromSeconds(4),ct);
        }
        else if (target.Handle != editor.Handle || target.Pid != editor.Pid || view.Bounds != bounds ||
            view.InPopup || view.InMenu) throw Changed();
        proposed = DrawingCapture.ClearArea(before!,clear,step);
        bool captureFill=marks.Count>checkedFill && marks[^1].CanvasFill;
        if (step.CanvasFill || captureFill)
        {
            await Task.Run(() =>
            {
                var frame=ReadFrame(target,view,ct);
                if ((long)frame.PixelWidth*frame.PixelHeight>20_000_000) throw Changed();
                if (captureFill)
                {
                    observed ??= new int[frame.PixelWidth*frame.PixelHeight];
                    DrawingCapture.CheckFill(frame,clear,marks[^1],observed);
                    checkedFill=marks.Count;
                }
                if (step.CanvasFill) DrawingCapture.CheckFill(frame,proposed,step);
            },ct);
        }
        editor.Guard(ct);
    }

    internal void Committed(Step action)
    {
        clear=proposed;
        marks.Add(action with { NextStroke=null });
    }

    public async Task<string?> Unmet(Target target, Snapshot view, CancellationToken ct)
    {
        if (!HasMarks) return "未观察到可交付的内容。请用允许的工作区工具完成目标。";
        if (view.Image==null) return "需要查看最新画面核实成品。";
        if (before==null) throw Changed();
        var mouse = Pointer();
        try
        {
            Result = await Task.Run(() => DrawingCapture.Extract(before,ReadFrame(target,view,ct),marks,
                mouse == Pointer() ? new Pt(mouse.X-bounds.Left,mouse.Y-bounds.Top) : null,observed),ct)
                .WaitAsync(TimeSpan.FromSeconds(5),ct);
        }
        catch (DrawingCapture.Incomplete ex)
        {
            editor.Guard(ct);
            return ex.Message;
        }
        editor.Guard(ct);
        before = null;
        return null;
    }
}
