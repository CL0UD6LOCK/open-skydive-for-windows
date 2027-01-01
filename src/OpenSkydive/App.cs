using System.Diagnostics;
using System.Windows;
namespace OpenSkydive;

internal static class App
{
    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application();
        string? localModel=args is ["--ollama",var id] ? id : null;
        UiLang.Initialize(args.Length != 0 && localModel==null);
#if DEVTOOLS
        if (args is ["--binding-test" or "--binding-live"]) return Acceptance.WorkflowCheck(app,args[0]);
        if (args is ["--state-test" or "--state-live"]) return Acceptance.WorkflowCheck(app,args[0]);
        if (args is ["--skill-window-test" or "--skill-window-live" or "--skill-workflow-live" or "--draft-live"]) return Acceptance.WorkflowCheck(app,args[0]);
        if (args is ["--skills-test" or "--skills-live"]) return Acceptance.SkillTest(args[0]);
        if (args is ["--probe-test" or "--probe-live"]) return Acceptance.ProbeTest(args[0]);
        if (args is ["--observation-test" or "--observation-live"]) return Acceptance.ObservationTest(app,args[0]);
        if (args is ["--execution-test" or "--execution-live"]) return Acceptance.WorkflowCheck(app,args[0]);
        if (args is ["--attachment-focus-live",var pid,var recipient,var sample] && int.TryParse(pid,out var chatPid))
            return Acceptance.AttachmentFocusLive(app,chatPid,recipient,sample);
        if (args is ["--play-window-live" or "--draw-window-live"]) return Acceptance.InteractiveWindowCheck(app,args[0]);
        if (args is ["--portrait-live" or "--open-source-live" or "--find-open-live" or "--recent-live" or "--recent-saved-live" or "--recent-route"]) return Acceptance.DocumentOpenCheck(app,args[0]);
        if (args is ["--handoff-live"]) return Acceptance.VerificationHandoff(app);
        if (args is ["--webgl-live" or "--webgl-system-live"]) return Acceptance.WebGL(app, args[0]);
        if (args is ["--reaction-test" or "--reaction-chrome-test" or "--reaction-program-test" or "--reaction-rounds-test"
            or "--reaction-adaptive-test" or "--reaction-adaptive-chrome-test"]) return Acceptance.ReactionTest(app, args[0]);
        if (args is ["--repeat-pointer-test" or "--repeat-pointer-shape-test" or "--repeat-pointer-live" or "--reaction-rounds-live" or "--reaction-rounds-chrome-live"]) return Acceptance.RepeatPointerCheck(app, args[0]);
        if (args is ["--hover-chrome-test" or "--hover-edge-test" or "--hover-live" or "--hover-system-live" or "--hover-system-test"]) return Acceptance.HoverTest(app, args[0]);
        if (args is ["--creative-live" or "--creative-fixture" or "--dialog-live" or "--photo-fixture" or "--photo-live"]) return Acceptance.Creative(app, args[0]);
        if (args is ["--embedded-live" or "--embedded-probe"]) return Acceptance.EmbeddedSearch(app, args[0]);
        if (args is ["--modal-test" or "--clipboard-image-test" or "--clipboard-fixture-test"]) return Acceptance.ImageInputCheck(app,args[0]);
        if (args is ["--find-file-live"]) return Task.Run(Acceptance.FindFileLive).GetAwaiter().GetResult();
        if (args is ["--overlay-test"]) return Acceptance.OverlayTest(app);
        if (args is ["--launcher-test"]) return Acceptance.LauncherTest(false, "");
        if (args is ["--launcher-live", var clientName]) return Acceptance.LauncherTest(true, clientName);
        if (args is ["--workflow-test" or "--workflow-live" or "--workflow-sandbox" or "--workflow-pointer-test" or "--workflow-handoff-test" or "--workflow-document-test" or "--workflow-document-cold" or "--workflow-drawing-live"]) return Acceptance.WorkflowCheck(app, args[0]);
        if (args is ["--measure-window", var process]) return Acceptance.MeasureWindow(process);
        if (args is ["--measure-provider", var provider]) return Acceptance.MeasureWindow(provider, visibleOnly: true);
        if (args is ["--measure-pair", var source, var start]) return Acceptance.MeasureWindow(source, pairName: start);
        if (args is ["--check-running-product", var product, var expected])
        {
            var found = AppCatalog.RunningProducts(Native.Windows(), [product], default);
            return found is [var activeProduct] && activeProduct.Process.Equals(expected, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        }
        if (args is ["--measure-control", var appProcess, var match]) return Acceptance.MeasureWindow(appProcess, controlName: match);
        if (args is ["--measure-button", var appName, var label]) return Acceptance.MeasureWindow(appName, label);
        if (args is ["--dropdown-test"]) return Acceptance.DropdownTest(app);
        if (args is ["--providers-test"]) return Acceptance.CheckSettingsWindow();
        if (args is ["--ollama-live",var model]) return Task.Run(()=>Acceptance.CheckVision(model)).GetAwaiter().GetResult();
        if (args is ["--vision-live"]) return Task.Run(()=>Acceptance.CheckVision()).GetAwaiter().GetResult();
        if (args is ["--update-live"]) return Task.Run(Acceptance.VerifyPublicUpdate).GetAwaiter().GetResult();
        if (args is ["--delivery-test" or "--api-live"]) return Task.Run(()=>Acceptance.VerifyDelivery(args[0]=="--api-live")).GetAwaiter().GetResult();
        if (args is ["--turn-test"]) return Acceptance.Run(app, args[0]);
        if (args is ["--shell-test" or "--shell-live"]) return Acceptance.ShellTest(app, args[0] == "--shell-live");
        if (args is ["--paint-lines-live"]) return Acceptance.Run(app, "--implicit-paint-live");
        if (args is ["--implicit-live" or "--implicit-note-live" or "--implicit-paint-live"]) return Acceptance.Run(app, args[0]);
        if (args is ["--snake"]) return app.Run(new SnakeWindow());
        if (args is ["--alignment-sample"]) return app.Run(new AlignmentSurface());
        if (args is ["--camera-sample" or "--inverse-sample"]) return app.Run(new CameraSurface(args[0]=="--inverse-sample"));
        if (args is ["--inverse-live"]) return Acceptance.Run(app, args[0]);
        if (args is ["--motion-live" or "--motion-test" or "--alignment-live" or "--camera-live" or "--reaction-live" or "--memory-test" or "--memory-live"]) return Acceptance.Run(app, args[0]);
        if (args is ["--image-live" or "--image-cold" or "--close-live" or "--create-close-live"]) return Acceptance.Run(app, args[0]);
        if (args is ["--editor-test"]) return Acceptance.EditorTest(app);
        if (args is ["--tab-test" or "--edge-tab-test"]) return Acceptance.TabTest(app, args[0] == "--edge-tab-test");
        if (args is ["--tab-live" or "--tab-name-test"]) return Acceptance.TabNames(app, args[0] == "--tab-live");
        if (args is ["--choice-live"]) return Acceptance.ChoiceTest(app);
        if (args is ["--plan-test"]) return Acceptance.PlanTest();
        if (args is ["--stage-matrix-live"]) return Acceptance.StageMatrix().GetAwaiter().GetResult();
        if (args is ["--sequence-live" or "--maximize-live" or "--semantic-live" or "--casual-live" or "--compound-live" or "--draft-live" or "--moving-live"])
            return Acceptance.SequenceTest(app, args[0][2..]);
        if (args is ["--desktop-stages-live"]) return Acceptance.DesktopStages(app);
        if (args is ["--resizable-sample"]) return app.Run(new Practice { ResizeMode = ResizeMode.CanResize });
        if (args is ["--rank-live" or "--rank-test"]) return Acceptance.TabNames(app, args[0] == "--rank-live", ranked: true);
        if (args is ["--narrow-live" or "--narrow-test"]) return Acceptance.TabNames(app, args[0] == "--narrow-live", ranked: true, narrow: true);
        if (args is ["--covered-tab-test"]) return Acceptance.TabNames(app, false, ranked: true, narrow: true, covered: true);
        if (args is ["--intent-test"]) return Acceptance.IntentTest(app);
        if (args is ["--query-test"]) return Acceptance.QueryTest(app);
        if (args is ["--work-chrome-test" or "--work-edge-test"])
            return Acceptance.WebWorkTest(app, args[0].Contains("chrome") ? BrowserKind.Chrome : BrowserKind.Edge);
        if (args is ["--query-chrome-test" or "--query-edge-test"])
            return Acceptance.DynamicQuery(app, args[0].Contains("chrome") ? BrowserKind.Chrome : BrowserKind.Edge);
        if (args is ["--activation-test" or "--activation-live"]) return Acceptance.ActivationTest(app, args[0] == "--activation-live");
        if (args is ["--menu-test" or "--menu-live"]) return Acceptance.MenuTest(app, args[0] == "--menu-live");
        if (args is ["--mouse-test" or "--mouse-live" or "--recovery-live"])
            return Acceptance.MenuTest(app, args[0] != "--mouse-test", true, args[0] == "--recovery-live");
        if (args is ["--names-test" or "--name-launch-test"]) return Acceptance.Names(app, args[0]);
        if (args is ["--capability-test"]) return Acceptance.Capabilities(app);
        if (args is ["--routing-test"]) return Acceptance.RoutingTest();
        if (args is ["--message-test"]) return Acceptance.MessageTest(app);
        if (args is ["--contact-search-test"]) return Acceptance.ContactSearchTest(app);
        if (args is ["--message-plan-live"]) return Acceptance.LiveMessagePlan();
        if (args is ["--message-plan-test"]) return Acceptance.MessagePlanTest();
        if (args is ["--submit-image-test"]) return Acceptance.SubmitImageTest();
        if (args is ["--adaptive-test"]) return Acceptance.AdaptiveTest();
        if (args is ["--adaptive-live"]) return Acceptance.AdaptiveLive();
        if (args is ["--transient-test"]) return Acceptance.TransientTest(app);
        if (args is ["--focus-handoff-test"]) return Acceptance.FocusHandoffTest(app);
        if (args is ["--recall-pattern-test"]) return Acceptance.RecallPatternTest();
        if (args is ["--sequence-test" or "--recall-test" or "--recall-live" or "--recall-chrome-live"]) return Acceptance.RecallCheck(app, args[0]);
        if (args is ["--submit-window-test"]) return Acceptance.SubmitWindowTest(app);
        if (args is ["--message-review-live"]) return Acceptance.ReviewSyntheticMessage();
        if (args is ["--aim-test"]) return Acceptance.AimTest(app);
        if (args is ["--system-drag-test"]) return Acceptance.AimTest(app, true);
        if (args is ["--patience-test"]) return Acceptance.PatienceTest(app);
        if (args.Contains("--practice")) return app.Run(new Practice());
        if (args is ["--web-test" or "--chrome-test" or "--reflow-test" or "--site-check" or "--edge-site-check"]) return Acceptance.Run(app, args[0]);
        if (args is ["--transfer-test" or "--transport-test" or "--stream-test" or "--auto-test" or "--excel-test"]) return Acceptance.Run(app, args[0]);
        if (args is ["--canvas" or "--hybrid"]) return app.Run(new Surface(args[0] == "--hybrid"));
        if (args is ["--fallback-test"]) return Acceptance.Run(app, args[0]);
        if (args is ["--edge-test" or "--vision-test" or "--calc-test" or "--calc-live" or "--math-test" or "--multiline-test" or "--document-test" or "--document-live"]) return Acceptance.Run(app, args[0]);
        if (args.Length == 1 && args[0] is "--smoke" or "--esc-test" or "--focus-test" or "--preview" or "--notepad-test" or "--compose-test" or "--retry-test")
            return Acceptance.Run(app, args[0]);
#endif
        using var single = new Mutex(true, @"Local\OpenSkydive.Win.QuickPanel.01", out bool created);
        if (!created)
        {
            foreach (var w in Native.Windows().Where(w => w.Title == "OpenSkydive · Windows" && w.Process == "OpenSkydive.Win"))
            {
                Native.ShowWindowAsync(w.Handle, 9);
                Native.SetForegroundWindow(w.Handle);
                break;
            }
            return 0;
        }
        var panel=new MainWindow();
        if (localModel!=null) panel.UseLocalModel(localModel);
        return app.Run(panel);
    }
#if DEVTOOLS
    internal static Process OpenPractice(string mode = "--practice")
    {
        var p = new ProcessStartInfo(Environment.ProcessPath!, mode) { UseShellExecute = false };
        ApiSettings.StripKeys(p);
        return Process.Start(p)!;
    }
    internal static async Task<Target> FindPractice(Process p, CancellationToken ct)
    {
        for (int i = 0; i < 80; i++)
        {
            var t = Native.Windows().FirstOrDefault(w => w.Pid == p.Id);
            if (t != null) return t;
            await Task.Delay(65, ct);
        }
        throw new InvalidOperationException("未能打开练习场。");
    }
#endif
}
