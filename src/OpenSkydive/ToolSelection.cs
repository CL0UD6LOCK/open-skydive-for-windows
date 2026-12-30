namespace OpenSkydive;

// Many drawing, editing and inspection tools expose TogglePattern even though
// they behave like a radio group. Only treat mutually grouped options as
// choices. A stand-alone switch can still have a deliberate "off" action.
internal static class ToolSelection
{
    static bool Candidate(ControlRef c) => c.Menu==null && c.Selected.HasValue &&
        c.ToolGroup is {Length:>0} && c.Role is "Button" or "RadioButton" or "SplitButton" or "ListItem";

    internal static bool IsChoice(Snapshot view, ControlRef item) =>
        view.Page==null && !view.InMenu && !view.InPopup && Candidate(item) &&
        view.Items.Any(c=>c.Id!=item.Id && c.ToolGroup==item.ToolGroup && Candidate(c));

    internal static bool AlreadyActive(Snapshot view, Step step, ControlRef item) =>
        step.Op is "click" or "point" && step.Purpose is null or "select" or "on" && item.Selected==true &&
        IsChoice(view,item) && view.Items.Count(c=>c.ToolGroup==item.ToolGroup && Candidate(c) && c.Selected==true)==1;

    // The same selection may be requested through pixels after a controls
    // replan. Only map to a unique small control containing the exact point.
    internal static ControlRef? At(Snapshot view, Step step)
    {
        if (step is { Op:"click",Id:>0 }) return view.Items.Find(c=>c.Id==step.Id);
        if (step is not { Op:"point",Id:0,X:>=0 and <=1000,Y:>=0 and <=1000,Mouse:"left" } ||
            view.Image==null || view.Bounds.Width<=0 || view.Bounds.Height<=0 || view.Page!=null) return null;
        var point=WindowImage.PointFor(view.Bounds,step);
        var matches=view.Items.Where(c=>Candidate(c) && c.Rect.Contains(point)).Take(2).ToArray();
        return matches is [var one] ? one : null;
    }

    internal static string Hint(Snapshot view)
    {
        if (view.Image==null || view.Page!=null || view.InMenu || view.InPopup) return "";
        var active=view.Items.Where(i=>i.Selected==true && IsChoice(view,i))
            .Take(8).Select(i=>new {group=i.ToolGroup, name=i.Name, id=i.Id}).ToArray();
        if (active.Length==0) return "";
        return "\n当前工具栏已选中 "+System.Text.Json.JsonSerializer.Serialize(active)+
            "。这些是当前模式或选项，选中只完成准备。目标工具和颜色已选好时直接在工作区使用，不重复选中。单击应用工具用 point 的 x,y 对准内容内部、purpose=apply，不加 label、id，不给工具按钮坐标。拖动应用用 drag 或 stroke。工具未选中时只发一个 click，下一轮再看画面。";
    }
}
