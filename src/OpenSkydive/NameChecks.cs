using System.IO;
using System.Windows;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Only synthetic commands go to the router. No real window content is read by the model.
    internal static int Names(Application app, string mode)
    {
        var main = new MainWindow();
        var output = mode[2..] + ".txt";
        File.WriteAllText(output, "");
        main.ContentRendered += async (_, _) =>
        {
            if (main.Tag != null) return;
            main.Tag = true;
            var exit = 1;
            try
            {
                using var timeout = new CancellationTokenSource(50000);
                var ct = timeout.Token;
                var model = Live();
                const string via = "通过启动器打开文明6";
                var inferred = await model.InferProduct(via, ct);
                if (inferred == null || !AppCatalog.ProductNames(via, inferred).Any(n =>
                    n.Contains("Civilization", StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("Lost translated product behind a launcher");
                if (await model.InferProduct("在启动器里只查看文明6的商店页，不要启动游戏", ct) != null)
                    throw new Exception("Mistook store navigation for a launch");
                if (AppCatalog.ProductNames("打开示例", new Decision("open", "Other", Mention: "无关")).Length != 0)
                    throw new Exception("Unrelated name accepted");
                var store = await PackagedApps.Find(new(StringComparer.OrdinalIgnoreCase) { "AppleMusic" }, ct);
                File.AppendAllText(output, $"store={store?.Name ?? "absent"}\n");
                foreach (var (goal, expected) in new[] {
                    ("打开苹果音乐", "AppleMusic"), ("打开苹过音乐，找到搜索按钮", "AppleMusic"),
                    ("启动 Aple Musci", "AppleMusic"), ("打开 spotfy 听歌", "Spotify"),
                    ("请打开 Adboe Photoshop 修一张照片", "AdobePhotoshop") })
                {
                    var route = await model.Decide(goal, ct, []);
                    var names = AppCatalog.ProductNames(goal, route);
                    File.AppendAllText(output, $"{goal} -> {route.Mode} {route.App} [{route.Mention}] {string.Join(",",names)}\n");
                    if (!names.Any(s => AppCatalog.Compact(s).Equals(expected, StringComparison.OrdinalIgnoreCase)))
                        throw new Exception("Name inference failed");
                    if (expected == "AppleMusic" && store != null)
                    {
                        var option = await AppCatalog.Alternate(goal, route, ct);
                        if (option == null || AppCatalog.Compact(option.Name) != expected) throw new Exception("Local resolution failed");
                        if (mode == "--name-launch-test")
                        {
                            var t = await store.Open(ct);
                            if (!AppCatalog.Compact(t.Process).Equals(expected, StringComparison.OrdinalIgnoreCase))
                                throw new Exception("Unexpected application");
                            await t.Activate(ct);
                            var resolved = await main.Resolve(route.App, goal, ct, route);
                            if (resolved.Handle != t.Handle || !resolved.Active) throw new Exception("Window selection failed");
                            File.AppendAllText(output, $"ok=True active={resolved.Active} process={resolved.Process}");
                            exit = 0;
                            return;
                        }
                    }
                }
                if (mode == "--name-launch-test") throw new Exception("Store application missing");
                if ((await model.Decide("别打开苹果音乐，我只是问它怎么用", ct, [])).Mode != "reply")
                    throw new Exception("Negative instruction routed as an action");
                File.AppendAllText(output, "ok=True noLaunch=True");
                exit = 0;
            }
            catch (Exception ex) { File.AppendAllText(output, ex.GetType().Name + " " + ex.Message); }
            finally { app.Shutdown(exit); }
        };
        return app.Run(main);
    }
}
