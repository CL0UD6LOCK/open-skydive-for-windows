using System.Diagnostics;
using System.IO;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static int LauncherTest(bool live, string appName)
    {
        var output = live ? "launcher-live.txt" : "launcher-test.txt";
        var stage = "setup";
        void Check(bool pass, string step)
        {
            stage = step;
            if (!pass) throw new InvalidOperationException();
        }

        try
        {
            if (!live)
            {
                LocalSources();
                RecentImages();
                FileSearchChecks();
                Check(AppCatalog.HandlesFormat("Studio",".png",[".PNG"],false,null,[]) &&
                    AppCatalog.HandlesFormat("Studio",".png",[],true,null,["Studio.PNGFile.180"]) &&
                    AppCatalog.HandlesFormat("Studio",".jpg",[],true,null,["Studio.JPEGFile.180"]) &&
                    AppCatalog.HandlesFormat("Studio",".psd",[],true,"Studio.Image.25",[]),
                    "registered-format");
                Check(!AppCatalog.HandlesFormat("Studio",".png",[],true,null,[]) &&
                    !AppCatalog.HandlesFormat("Studio",".png",[],true,"StudioPlus.Image.2",
                        ["Studio.PNGSaveOptions.180","Studio.PNGXFile.180","StudioPlus.PNGFile.180"]) &&
                    !AppCatalog.HandlesFormat("Studio",".png",[],false,null,["Studio.PNGFile.180"]),
                    "unrelated-editor");
                const string name = "Example Studio", company = "Example Publisher";
                var root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                var home = Path.Combine(root, "Example Studio " + Guid.NewGuid().ToString("N"));
                var exe = Path.Combine(home, "Studio.exe");
                var helper = Path.Combine(home, "bin", "Render.exe");
                var outside = Path.Combine(home + " 2", "Render.exe");
                var client = new Target(101, 1, "Studio", name);
                var panel = new Target(102, 2, "Render", name);
                var other = panel with { Handle = 103 };
                Check(LauncherReady.StartupSurface("EditorSplashScreen", name) &&
                    LauncherReady.StartupSurface("Window", "正在加载…") &&
                    !LauncherReady.StartupSurface("Editor", "Splash.png - Example Studio"), "splash-class");
                var stability = new LauncherReady.Stability();
                var first = new LauncherReady.Sample(client, new Native.Box(10,10,510,350), true);
                var main = new LauncherReady.Sample(panel, new Native.Box(0,0,1400,900), false);
                Check(!stability.Ready(first, 0) && !stability.Ready(first, 500) &&
                    !stability.Ready(null, 600) && !stability.Ready(main, 12000) &&
                    !stability.Ready(main, 12100), "delayed-main");
                var changed = main with { Bounds = new Native.Box(0,0,1000,800) };
                Check(!stability.Ready(changed, 12500) && !stability.Ready(null, 13000) &&
                    !stability.Ready(changed, 13200) && stability.Ready(changed, 13400), "stable-and-responsive");
                Check(!stability.Ready(changed with { Target = other }, 14000) &&
                    !stability.Ready(changed with { Target = other with { Pid = 3 } }, 14500), "identity-replaced");
                Check(!stability.Ready(first, 16000) && stability.Ready(first, 17900), "frameless-workspace");
                var system = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                Check(WorkspaceApps.DesktopPath(name, null, null) == null &&
                    WorkspaceApps.DesktopPath(name, "Studio.exe", null) == null &&
                    WorkspaceApps.DesktopPath(name, exe, null) == null &&
                    WorkspaceApps.DesktopPath("Notepad", system, null) == null, "untrusted-path");

                // The SDK host is a local file fixture only. Never launch it.
                var host = Path.Combine(root, "dotnet", "dotnet.exe");
                if (File.Exists(host))
                {
                    Check(WorkspaceApps.DesktopPath("dotnet", host, null) == host, "argument-free-entry");
                    Check(WorkspaceApps.DesktopPath("Other Product", host, null) == null, "mismatched-entry");
                    Check(WorkspaceApps.DesktopPath("dotnet", host, "--help") == null, "shortcut-arguments");
                    const string known = @"{905E63B6-C1BF-494E-B29C-65B732D3D21A}\dotnet\dotnet.exe";
                    const string native = @"{6d809377-6af0-444b-8957-a3773f02200e}\dotnet\DOTNET.exe";
                    Check(WorkspaceApps.DesktopPath("本地应用", host, null, known) == host &&
                        (!Environment.Is64BitProcess || WorkspaceApps.DesktopPath("本地应用", host, "", native) == host),
                        "localized-registration");
                    Check(WorkspaceApps.DesktopPath("本地应用", host, null, known.Replace("dotnet.exe","other.exe")) == null &&
                        WorkspaceApps.DesktopPath("本地应用", host, null, known.Replace(@"\dotnet\", @"\..\dotnet\")) == null &&
                        WorkspaceApps.DesktopPath("本地应用", host, null, "{00000000-0000-0000-0000-000000000000}" + known[38..]) == null &&
                        WorkspaceApps.DesktopPath("本地应用", host, "--help", known) == null &&
                        WorkspaceApps.DesktopPath("卸载工具", host, null, known) == null, "localized-reject");
                }

                var localized = new PackagedApps.Entry("创作工具", "desktop", exe);
                var another = new PackagedApps.Entry("另一工具", "desktop2", Path.Combine(root, "Other", "Studio.exe"));
                var store = new PackagedApps.Entry("Studio", "store");
                static HashSet<string> Key(string key) => new(StringComparer.OrdinalIgnoreCase) { AppCatalog.Compact(key) };
                Check(PackagedApps.Matches([localized], Key("创作工具")) is [var byLabel] && byLabel == localized &&
                    PackagedApps.Matches([localized], Key("studio.exe")) is [var byFile] && byFile == localized &&
                    PackagedApps.Matches([localized, localized with { Name = "工具" }], Key("STUDIO")) is [var byStem] &&
                    byStem == localized, "localized-alias");
                Check(PackagedApps.Matches([localized, another], Key("Studio")).Length == 2 &&
                    PackagedApps.Matches([localized, another with { Name = localized.Name }], Key("创作工具")).Length == 2 &&
                    PackagedApps.Matches([localized, store], Key("Studio")) is [var exact] && exact == store &&
                    PackagedApps.Matches([localized, store], Key("Studio"), desktopOnly: true) is [var classic] &&
                    classic == localized && PackagedApps.Matches([localized], Key("Stud")).Length == 0, "localized-ambiguity");

                Target? Pick(params (Target Window, string Path, string? Company)[] windows) =>
                    WorkspaceApps.PickWindow(exe, name, windows, company).Match;
                Check(Pick((client, exe, null)) == client, "exact-executable");
                Check(Pick((panel, helper, company), (other, outside, company)) == panel, "nested-renderer");
                Check(Pick((panel, helper, "Other Publisher")) == null &&
                    Pick((panel, helper, null)) == null && Pick((panel, outside, company)) == null &&
                    Pick((panel with { Title = name + " Help" }, helper, company)) == null, "foreign-window");
                Check(WorkspaceApps.PickWindow(exe, name, [(panel, helper, company), (other, helper, company)], company)
                    is (null, true), "ambiguous-renderer");
                Check(WorkspaceApps.PickWindow(Path.Combine(root, "Studio.exe"), name,
                    [(panel, helper, company)], company).Match == null, "shared-root");

                static Task<Target> Never(CancellationToken _) => throw new Exception("Unexpected launch");
                var platform = new AppOption("Example Store", "开始菜单", Never);
                var item = new AppOption("Example Studio", platform.Name, Never, Library: true);
                AppOption[] options = [platform, item];
                var inApp = new Decision("operate", platform.Name, Candidate: 1, InApp: true);
                Check(AppCatalog.Select(options, inApp) == platform, "host-route");
                var mismatch = inApp with { Candidate = 2 };
                Check(AppCatalog.BindHost("Open Example Store and download Example Studio", options, mismatch) == inApp,
                    "unique-host");
                Check(AppCatalog.BindHost("Download Example Studio", options, mismatch) == mismatch,
                    "unmentioned-host");
                Check(AppCatalog.BindHost("Open Example Store", [platform, item, platform], mismatch) == mismatch,
                    "ambiguous-host");
                foreach (var candidate in new[] { 0, 2 })
                {
                    var route = inApp with { App = item.Name, Candidate = candidate };
                    Check(AppCatalog.Select(options, route with { InApp = false }) == item, "explicit-launch");
                    AppOption? selected;
                    try { selected = AppCatalog.Select(options, route); }
                    catch (InvalidOperationException) { selected = null; }
                    Check(selected?.Library != true, "in-app-no-launch");
                }
                File.WriteAllText(output, "ok=True paths=True localized=True aliases=True exact=True helper=True ambiguousBlocked=True inApp=True splash=True stableMain=True rebound=True localSource=True visualClick=True mapping=True actions=0");
                return 0;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct = timeout.Token;
            // No WPF message loop is running for this dev-only command.
            Task.Run(async () =>
            {
                if (!string.Equals(appName, "Steam", StringComparison.OrdinalIgnoreCase))
                {
                    // Exercise a tray-only or closed registered client by its
                    // exact display name or executable alias. No model calls.
                    stage = "resolve-client";
                    var request = "打开" + appName;
                    var lookup = Stopwatch.StartNew();
                    PackagedApps.Warm();
                    var entry = await AppCatalog.ResolveOption(request, [], new Decision("operate", appName), ct);
                    Check(entry is { Library: false, Source: "开始菜单" }, "registered-client");
                    Check(PackagedApps.Mentioned(request, ct).Count(o => o.Name == entry!.Name) == 1, "warm-index");
                    var lookupMs = lookup.ElapsedMilliseconds;
                    stage = "open-client";
                    var opened = await entry!.Open(ct);
                    stage = "activate";
                    await opened.Activate(ct);
                    opened.Guard(ct);
                    stage = "reuse";
                    var reused = await entry.Open(ct);
                    Check(reused.Handle == opened.Handle && reused.Pid == opened.Pid, "same-window");
                    File.WriteAllText(output, $"ok=True registered=True sameWindow=True lookupMs={lookupMs} " +
                        $"openAndReuseMs={lookup.ElapsedMilliseconds - lookupMs} clicks=0 screenshots=0");
                    return;
                }
                const string goal = "打开steam下载空洞骑士丝之歌";
                stage = "discover";
                var indexing = Stopwatch.StartNew();
                PackagedApps.Warm();
                var options = AppCatalog.Discover(goal, ct);
                var clients = options.Where(o => !o.Library && o.Source == "开始菜单" &&
                    o.Name.Equals(appName, StringComparison.OrdinalIgnoreCase)).ToArray();
                File.AppendAllText(output, $"discoverMs={indexing.ElapsedMilliseconds} matches={clients.Length}\n");
                Check(clients.Length <= 1, "unique-client");
                // Send only the requested registered client and original
                // instruction. No running windows or screen data go to Live.
                var model = Live();
                stage = "decide";
                var route = await model.Decide(goal, ct, clients);
                Check(route.Mode == "operate" && route.InApp &&
                    route.App.Equals(appName, StringComparison.OrdinalIgnoreCase), "in-app-route");
                var option = await AppCatalog.ResolveOption(goal, clients, route, ct);
                Check(option is { Library: false, Source: "开始菜单" } &&
                    option.Name.Equals(appName, StringComparison.OrdinalIgnoreCase), "registered-client");
                var warm = AppCatalog.Discover(goal, ct);
                Check(warm.Count(o => o.Source == "开始菜单" && o.Name == option!.Name) == 1, "warm-index");
                var ready = warm.Where(o => o.Source == "开始菜单" && o.Name == option!.Name).ToArray();
                var second = await model.Decide(goal, ct, ready);
                Check(second.Mode == "operate" && second.InApp &&
                    AppCatalog.Select(ready, second) == ready[0], "warm-route");
                stage = "library-override";
                Check(await model.ResolveLibraryLaunch(goal, route, ct) == null, "library-override");
                var watch = Stopwatch.StartNew();
                stage = "open-client";
                var target = await option!.Open(ct);
                stage = "activate";
                await target.Activate(ct);
                var openMs = watch.ElapsedMilliseconds;
                stage = "observe";
                var reader = new ControlReader();
                var view = await reader.Observe(target, true, _ => { }, ct);
                var observeMs = watch.ElapsedMilliseconds - openMs;
                Check(view.Image == null && view.Items.Count > 0, "visible-controls");
                target.Guard(ct);
                stage = "reuse";
                var same = await option.Open(ct);
                Check(same.Handle == target.Handle && same.Pid == target.Pid, "same-window");
                File.AppendAllText(output, $"ok=True inApp=True sameWindow=True controls={view.Items.Count} " +
                    $"openMs={openMs} observeMs={observeMs} clicks=0 screenshots=0");
            }, ct).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            File.AppendAllText(output, $"ok=False stage={stage} error={ex.GetType().Name}");
            return 1;
        }
    }
}
