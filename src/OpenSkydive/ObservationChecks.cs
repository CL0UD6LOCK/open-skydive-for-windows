using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static int ObservationTest(Application app, string mode)
    {
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            var log = mode[2..] + ".txt";
            File.WriteAllText(log, "");
            int result = 1;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                var ct = timeout.Token;
                foreach (var kind in new[] { BrowserKind.Edge, BrowserKind.Chrome })
                {
                    var id = "SkyTabs-" + Guid.NewGuid().ToString("N");
                    var folder = Directory.CreateTempSubdirectory(id).FullName;
                    var file = Path.Combine(folder, "catalog.html");
                    var links = string.Concat(Enumerable.Range(1, 200).Select(i => $"<a href='item{i}.html?q=secret#frag'>Row {i}</a>"));
                    await File.WriteAllTextAsync(file, $$"""
                        <!doctype html><meta charset="utf-8"><title>{{id}} catalog</title>
                        <style>body{margin:4px}section{display:grid;grid-template-columns:repeat(16,1fr);font:10px/15px sans-serif}
                        div{height:58px;overflow:auto}</style>
                        <section>{{links}}</section>
                        <button>Last action</button><input type=range min=0 max=100 value=0 aria-label=Volume>
                        <div><section>{{links}}{{links}}{{links}}</section></div>
                        """, ct);
                    var url = new Uri(file);
                    var t = await Browser.Launch(url, ct, Path.Combine(folder, "profile"), kind, id);
                    try
                    {
                        await Task.Delay(1000,ct);
                        Task<Snapshot> Read() => Task.Run(() =>
                        {
                            if (Pid(t.Handle) != t.Pid || !Title(t.Handle).StartsWith(id)) throw new Exception("Fixture lost");
                            var doc = AutomationElement.FromHandle(t.Handle).FindFirst(TreeScope.Descendants,
                                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                            var box = Bounds(t.Handle);
                            var (items,scroll,_) = Desktop.ReadTree(doc, box, ct, false, true, true);
                            return new Snapshot(box, Desktop.Catalog(items)) { ScrollAreas = scroll };
                        },ct);
                        var view = await Read();
                        List<long> ms = [];
                        for (int i = 0; i < 7; i++)
                        {
                            var watch = Stopwatch.StartNew();
                            view = await Read();
                            ms.Add(watch.ElapsedMilliseconds);
                        }
                        File.AppendAllText(log, $"{kind} times={string.Join(',',ms)} median={ms.Order().ElementAt(3)}ms count={view.Items.Count} tail={view.Items.Any(i=>i.Name=="Last action")}\n");
                        await CheckPages(view, t, log, ct);
                        if(mode=="--observation-test")
                        {
                            await FocusTest(t,ct);
                            var item=(await Read()).Items.Single(c=>c.Name=="Volume" && c.Role=="Slider");
                            var point=await ControlReader.Locate(t,item,ct);
                            await PointerWindow.DispatchOnce(t,commit=>
                                Desktop.SetRange(t,item,point,37,commit,ct),TimeSpan.FromSeconds(4),ct);
                            var actual=(await Read()).Items.Single(c=>c.Name=="Volume" && c.Role=="Slider").Range?.Value;
                            if(actual!=37) throw new Exception("HTML range readback: "+actual);
                            File.AppendAllText(log,$"{kind} HTML range 0 -> {actual}\n");
                        }
                        if (mode == "--observation-live")
                        {
                            // Only local generated controls. No screenshot, window title or action dispatch.
                            var fixture = new Target(0, 0, "Fixture", "Catalog");
                            string goal = kind == BrowserKind.Edge ? "点击页面末尾的 Last action 按钮" : "选择编号 199 的那一行链接";
                            var expected = kind == BrowserKind.Edge ? "Last action" : "Row 199";
                            var api = File.Exists(ApiSettings.FilePath) ? ApiSettings.Load(ApiSettings.FilePath) : ApiSettings.Detect();
                            api.Validate();
                            File.AppendAllText(log, $"provider={api.Service}\n");
                            var model = new DeepSeek(api.Key) { Api = api };
                            int proposals = 0;
                            var plan = await view.ReviewPages(goal, p =>
                            {
                                proposals++;
                                return model.Next(goal, fixture, p, [], ct);
                            }, ct);
                            var hit = plan.Actions is [{ Op:"click" } click] && view.Get(click.Id).Name == expected;
                            File.AppendAllText(log,$"live expected={expected} hit={hit} proposals={proposals} dispatched=0 steps={plan.Actions.Length} id={plan.Actions.FirstOrDefault()?.Id} vision={plan.NeedVision}\n");
                            if (!hit) throw new Exception("Live planner did not select the expected control");
                        }
                    }
                    finally
                    {
                        if (Pid(t.Handle) == t.Pid && Title(t.Handle).StartsWith(id))
                        {
                            using var process = Process.GetProcessById(t.Pid);
                            if (process.MainWindowHandle == t.Handle) process.CloseMainWindow();
                        }
                    }
                }
                await CheckNativeControls(log, ct);
                result = 0;
            }
            catch (Exception ex) { File.AppendAllText(log, mode == "--observation-live" ? $"error={ex.GetType().Name}" : ex.ToString()); }
            finally { app.Shutdown(result); }
        };
        return app.Run();
    }

    static async Task CheckPages(Snapshot view, Target target, string log, CancellationToken ct)
    {
        var pages = view.Pages("Row 199");
        var first = pages[0];
        var mixed = view.Pages("选择编号 １９９ 的那一行链接");
        if (!mixed[0].Items.Any(c=>c.Name=="Row 199")) throw new Exception("Mixed script numeric rank");
        if (pages.Length < 2 || !first.Items.Any(c => c.Name == "Row 199") ||
            !first.Items.Any(c => c.Name == "Last action") || !first.Items.Any(c => c.Range == new SliderRange(0,100,0)) ||
            !pages.SelectMany(p => p.Items).OrderBy(c => c.Id).SequenceEqual(view.Items) ||
            view.Items.First(c => c.Name == "Row 1").Link != "item1.html")
            throw new Exception("Lost control, value or identity in catalog");
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        var verbose = JsonSerializer.SerializeToUtf8Bytes(first.Items.Select(c => c.Describe(view.Bounds)), options);
        var compact = JsonSerializer.SerializeToUtf8Bytes(first.ModelControls(), options);
        if (compact.Length >= verbose.Length) throw new Exception("No size improvement");
        var tail = view.Items.Single(c => c.Name == "Last action");
        var many = Desktop.Catalog([..Enumerable.Repeat(view.Items[0], 650), tail]);
        if (many.Count != 512 || !many.Any(c => c.Name == "Last action")) throw new Exception("Lost rare role");
        using var http = new HttpClient(new CheckTransport((_, body, n) =>
        {
            using var req = JsonDocument.Parse(body);
            var content = req.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            using var input = JsonDocument.Parse(content);
            var controls = input.RootElement.GetProperty("controls");
            if (content.Contains("secret") || controls.GetProperty("page").GetInt32() != n ||
                !controls.GetProperty("rows").EnumerateArray().Select(r=>r[0].GetInt32()).SequenceEqual(pages[n-1].Items.Select(c=>c.Id)))
                throw new Exception("Incorrect rows or leaked query string");
            var reply = n == 1 ? """{"inspectPage":2,"actions":[],"finish":false}""" :
                """{"actions":[{"op":"wait","waitFor":{"name":"Ready","role":"Button"}}],"finish":false}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[] { new { message = new { content = reply } } } }) };
        }));
        var model = new DeepSeek("fake", transport: http);
        var next = await view.ReviewPages("Row 199", p => model.Next("Row 199", target, p, [], ct), ct);
        if (next.Actions is not [{ WaitFor: { Name: "Ready", Role: "Button" } }])
            throw new Exception("Page or condition did not survive planner transport");
        foreach (var invalid in new[] {
            new Plan([], false) { InspectPage = 2 }, // second request would loop
            new Plan([new Step("click",tail.Id)], false) { InspectPage = 2 },
            new Plan([new Step("click",pages[1].Items[0].Id)], false)
        })
        {
            try
            {
                await view.ReviewPages("Row 199", _ => Task.FromResult(invalid), ct);
                throw new Exception("Accepted illegal page transition");
            }
            catch (ObserveAgain) { }
        }
        File.AppendAllText(log, $"pages={pages.Length} rows={first.Items.Count} verbose={verbose.Length} compact={compact.Length} sliderZero=True sanitized=True\n");
    }

    static async Task CheckNativeControls(string log, CancellationToken ct)
    {
        var button = new Button { Content = "Busy", Height = 36 };
        AutomationProperties.SetAcceleratorKey(button, "Ctrl+M");
        var list = new ListBox { Height = 112, ItemsSource = Enumerable.Range(1,100).Select(x => $"Item {x}") };
        var window = new Window { Title = "SkyObserve-Controls", Width = 440, Height = 260,
            Content = new StackPanel { Children = { button, list } }, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        try
        {
            window.Show();
            var handle = new WindowInteropHelper(window).Handle;
            async Task<Snapshot> Read()
            {
                await Task.Delay(120,ct);
                return await Task.Run(() =>
                {
                    var box = Bounds(handle);
                    var (items, areas, _) = Desktop.ReadTree(AutomationElement.FromHandle(handle),box,ct,false,false,false);
                    return new Snapshot(box,Desktop.Catalog(items)) { ScrollAreas = areas };
                },ct);
            }
            var before = await Read();
            var condition = new WaitCondition("ready", "Button");
            if (condition.Matches(before) || !before.Items.Any(c=>c.Shortcut=="Ctrl+M") ||
                !before.ScrollAreas.Any(a=>a.VerticalPercent==0))
                throw new Exception($"Initial WPF properties: {before.ScrollAreas.FirstOrDefault()} shortcut={before.Items.FirstOrDefault(c=>c.Role=="Button")?.Shortcut}");
            int polls = 0;
            bool matched = await condition.Poll(before, async () =>
            {
                if (++polls == 1) list.ScrollIntoView(list.Items[90]);
                if (polls == 3) button.Content = "Ready";
                return await Read();
            }, Environment.TickCount64 + 4000, ct);
            if (!matched || polls < 3) throw new Exception("Unrelated scroll ended conditional wait");
            var ready=await Read();
            int gonePolls=0;
            var gone=condition with {Gone=true};
            if(!await gone.Poll(ready,async ()=>
            {
                button.Content=++gonePolls==2?"Ready":"Finished";
                return await Read();
            },Environment.TickCount64+4000,ct) || gonePolls!=4)
                throw new Exception("Transient absence ended wait");
            button.Content="Ready";
            File.AppendAllText(log,$"WPF disappearance polls={gonePolls}\n");
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cancel.CancelAfter(25);
            try
            {
                await condition.Poll(before, Read, Environment.TickCount64 + 3000, cancel.Token);
                throw new Exception("Wait ignored cancellation");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            if (await new WaitCondition("Missing").Poll(before, Read, Environment.TickCount64 + 240, ct))
                throw new Exception("Wait matched a missing control");
            var after = await Read();
            if (!after.ScrollAreas.Any(a=>a.VerticalPercent>0) || !condition.Matches(after) ||
                condition.Matches(after with {Loading=true}) || (condition with {Role="Edit"}).Matches(after))
                throw new Exception("Scroll or readiness did not update");
            File.AppendAllText(log, $"WPF shortcut=True scrollZero=True scrolled=True polls={polls} timeout=True canceled=True\n");
        }
        finally { window.Close(); }
    }
}
