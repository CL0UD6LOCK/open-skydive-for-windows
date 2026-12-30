namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static void CheckInferred()
    {
        foreach (var (field, expected) in new[] { ("null",0), ("\"\"",0), ("\"2\"",2), ("3",3) })
        {
            var parsed = System.Text.Json.JsonSerializer.Deserialize<Decision>("{\"Mode\":\"operate\",\"Candidate\":" + field + "}");
            if (parsed?.Candidate != expected) throw new Exception("Candidate ID conversion failed");
        }
        try
        {
            System.Text.Json.JsonSerializer.Deserialize<Decision>("{\"Candidate\":\"broken\"}");
            throw new Exception("Accepted a nonnumeric candidate ID");
        }
        catch (System.Text.Json.JsonException) { }
        const string task = "画一个有太阳的小山坡";
        var inferred = new Decision("operate", "Paint", Drawing:true) { Inferred=true };
        var names = InferredTool.Names(inferred, task);
        if (!names.Contains("画图") || !names.Contains("mspaint") ||
            AppCatalog.ProductNames(task, inferred).Length != 0)
            throw new Exception("Inferred app selection lost localization or weakened direct product matching.");

        var actual = new Target(31, -1, "mspaint", "Untitled");
        var fake = new Target(32, -2, "browser", "Paint");
        if (!AppCatalog.RunningProducts([fake, actual], names, default).SequenceEqual([actual]) ||
            AppCatalog.RunningProducts([fake], names, default).Count != 0)
            throw new Exception("Inferred tool trusted an unrelated window title.");

        foreach (var bad in new[] { "last", "current", "desktop", "cmd", "PowerShell", "Registry Editor.exe",
            "tool --x=1", @"C:\tools\fake", "https://invalid.test" })
        {
            if (InferredTool.Names(inferred with { App=bad }, task).Length != 0 ||
                InferredTool.Names(inferred with { Aliases=[bad] }, task).Length != 0)
                throw new Exception("Invalid tool reference accepted.");
        }
        if (InferredTool.Names(inferred with { Inferred=false }, task).Length != 0 ||
            InferredTool.Names(inferred with { CloseWindow=true }, task).Length != 0 ||
            InferredTool.Names(inferred, "给小张发一个表情").Length != 0 ||
            InferredTool.Names(inferred, "删除旧文件").Length != 0)
            throw new Exception("An implicit tool was allowed to replace an explicit or sensitive target.");

        var parts = WorkPhase.Bind(task + "，然后新建便笺写入日期", [
            new("operate", App:"Paint", Through:1, Drawing:true) { Inferred=true },
            new("operate", App:"Notepad", Through:2, NewDocument:true) { Inferred=true }
        ]);
        if (parts.Length != 2 || parts.Any(phase => !phase.TargetDecision.Inferred) ||
            !parts[1].TargetDecision.NewDocument || !parts[0].Drawing)
            throw new Exception("Lost inferred tool identity during workflow binding.");
    }
}
