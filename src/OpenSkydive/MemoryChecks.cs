using System.IO;
using System.Text;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static async Task MemoryCheck(string mode)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dat");
        try
        {
            var store = new UserMemory(path).Load();
            if (store.Command("记住了吗？") != null || store.Command("记住，小蓝指 Microsoft Edge") == null) throw new Exception("记忆指令解析失败");
            var loaded = new UserMemory(path).Load();
            if (loaded.Context.Single() != "小蓝指 Microsoft Edge" || Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("Edge")) throw new Exception("持久化失败");
            string report = "ok=True";
            if (mode == "--memory-live")
            {
                using var deadline = new CancellationTokenSource(30000);
                var model = new DeepSeek(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")!) { Preferences = loaded.Context };
                var choice = await model.Decide("打开小蓝", deadline.Token);
                report += $" app={choice.App} mention={choice.Mention}";
                if (!string.Join(' ', choice.App, choice.Mention).Contains("edge", StringComparison.OrdinalIgnoreCase)) throw new Exception(report);
                var follow = new DeepSeek(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")!,
                    [new("打开小蓝", "已打开 Microsoft Edge。"), new("蓝莓怎么拼？", "blueberry")])
                { Preferences = loaded.Context, RecentTarget = "msedge" };
                var again = await follow.Decide("在刚才那个窗口里向下滚动一屏", deadline.Token);
                var replace = await follow.Decide("这次改用记事本，打开就好", deadline.Token);
                report += $" follow={again.App} override={replace.App}";
                if (again.App != "last" || replace.App != "notepad") throw new Exception(report);
            }
            loaded.Save(true, ["更改", "更改"]);
            loaded.Command("停用记忆");
            var disabled = new UserMemory(path).Load();
            if (disabled.Context.Length != 0 || disabled.Data.Notes.Single() != "更改") throw new Exception("停用或修改失败");
            disabled.Save(true, []);
            if (new UserMemory(path).Load().Data.Notes.Length != 0) throw new Exception("清空失败");
            File.WriteAllText(path, "invalid");
            var invalid = new UserMemory(path).Load();
            if (!invalid.ReadFailed) throw new Exception("损坏文件未识别");
            try { invalid.Save(true, []); throw new Exception("损坏文件被覆盖"); } catch (InvalidOperationException) { }
            File.WriteAllText(mode[2..] + ".txt", report + " encrypted=True disable=True edit=True clear=True corrupt=True");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
