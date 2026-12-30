namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static void CheckAppIdentity()
    {
        var label=new PackagedApps.Entry("创作台","app.workspace",@"C:\Program Files\Vendor\EditorHost.exe","Studio Pro");
        if (PackagedApps.Matches([label],new(StringComparer.OrdinalIgnoreCase){"StudioPro"},true) is not [var target] ||
            target!=label || PackagedApps.Matches([label],new(StringComparer.OrdinalIgnoreCase){"Studio"},true).Length!=0)
            throw new Exception("Incorrect installed application metadata resolution");
        // A planner may use the full product name even if the user said
        // only the localized Start menu label. No installed apps required.
        foreach (var (goal, app, mention, process) in new[]
        {
            ("把当前页面截图然后放到一个新建的word里面", "Microsoft Word", "word", "WINWORD"),
            ("打开画图并画一个圆", "Microsoft Paint", "画图", "mspaint")
        })
        {
            var route = new Decision("operate", app, Mention: mention);
            var names = AppCatalog.ProductNames(goal, route);
            if (!names.Contains(process, StringComparer.OrdinalIgnoreCase))
                throw new Exception($"Missing executable alias for {app} from {mention}");

            var editor = new Target(0, -1, process, "Untitled");
            var titleOnly = new Target(0, -2, "browser", app);
            var prefixOnly = new Target(0, -3, process + "Preview", mention);
            if (AppCatalog.RunningProducts([titleOnly, prefixOnly], names, default).Count != 0 ||
                !AppCatalog.RunningProducts([titleOnly, editor, prefixOnly], names, default).SequenceEqual([editor]))
                throw new Exception($"Matched a title or process prefix instead of {process}");

            if (AppCatalog.ProductNames("打开另一个应用", route).Length != 0)
                throw new Exception("A missing user mention still expanded into app aliases");
        }

        if (!WorkspaceApps.IdentityMatches("MICROSOFTword", "Microsoft Word", "Microsoft Office", "Microsoft") ||
            !WorkspaceApps.IdentityMatches("studio   pro", null, "StudioPro", null) ||
            WorkspaceApps.IdentityMatches("Microsoft", "Microsoft Word", "Microsoft Office", "Microsoft") ||
            WorkspaceApps.IdentityMatches("Northstar", null, null, "Northstar") ||
            WorkspaceApps.IdentityMatches("Northstar", "Northstar", "Studio", "Northstar") ||
            WorkspaceApps.IdentityMatches("Studio", "Studio Pro", "Studio Tools", null) ||
            WorkspaceApps.IdentityMatches("Pro", "Studio Pro", "Graphics Pro", null) ||
            WorkspaceApps.IdentityMatches("Studio Pro", "Studio", null, null))
            throw new Exception("App identity must match a full description or product name");
    }
}
