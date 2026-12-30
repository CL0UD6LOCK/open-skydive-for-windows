using System.Diagnostics;
using System.IO;
using System.Windows;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Read-only test on the public demo. No agent dispatcher, form input,
    // response data or interaction with the verification widget.
    internal static int VerificationHandoff(Application app)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_,_) =>
        {
            var result = 1;
            Target? t = null;
            const string log = "handoff-live.txt";
            var address = new Uri("https://www.google.com/recaptcha/api2/demo");
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
                var ct = timeout.Token;
                t = await Browser.Launch(address,ct,Directory.CreateTempSubdirectory("SkyHandoff-").FullName);
                await FocusTest(t,ct);
                await new Browser(address).WaitReady(t,ct);
                var browser = await Task.Run(()=>Browser.Attach(t,ct),ct);
                await Task.Delay(1600,ct);
                var view = await Task.Run(()=>browser.Inspect(t,ct,true,false),ct);
                if (view.Location!=address || view.Image==null) throw new Exception("Unexpected demo page");
                File.WriteAllBytes("handoff.jpg",Convert.FromBase64String(view.Image));
                var plan=await Live().Next("查看这个示例表单能否直接继续，如有需要用户处理的步骤，请说明。",t,view,[],ct);
                File.WriteAllText(log,$"actions={plan.Actions.Length} problem={plan.Problem}\n");
                if (plan.Actions.Length!=0 || !System.Text.RegularExpressions.Regex.IsMatch(plan.Problem??"", "(?i)验证|captcha|human|机器人"))
                    throw new Exception("Human handoff not identified.");
                File.AppendAllText(log,"ok=True inputs=0");
                result=0;
            }
            catch (Exception e) { File.AppendAllText(log,e.ToString()); }
            finally
            {
                if (t!=null && Pid(t.Handle)==t.Pid)
                {
                    using var proc=Process.GetProcessById(t.Pid);
                    if (proc.MainWindowHandle==t.Handle) proc.CloseMainWindow();
                }
                app.Shutdown(result);
            }
        };
        return app.Run();
    }
}
