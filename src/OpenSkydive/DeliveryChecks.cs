using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenSkydive;

internal static partial class Acceptance
{
    sealed class CheckTransport(Func<HttpRequestMessage, string, int, HttpResponseMessage> handler) : HttpMessageHandler
    {
        internal int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            handler(req, req.Content == null ? "" : await req.Content.ReadAsStringAsync(ct), ++Requests);
    }

    // Exercise the installed updater against the public feed without installing or executing the download.
    internal static async Task<int> VerifyPublicUpdate()
    {
        const string report = "update-live.txt";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            // Use the production transport (including its no-redirect policy).
            var info = await ReleaseUpdates.Latest(new Version(0, 0, 0), timeout.Token) ?? throw new InvalidDataException();
            var path = await ReleaseUpdates.Download(info, "cache", timeout.Token);
            using var file = File.OpenRead(path);
            if (!ReleaseUpdates.Verified(file, info)) throw new InvalidDataException();
            File.WriteAllText(report, $"ok=True version={info.Version} bytes={file.Length} sha256={info.Hash}");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(report, ex.GetType().Name + " " + ex.StackTrace); return 1; }
    }

    sealed class TestWorkspace : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("OpenSkydive-").FullName;
        public void Dispose() => Directory.Delete(Path);
    }

    internal static async Task<int> VerifyDelivery(bool live)
    {
        string report = live ? "api-live.txt" : "delivery-test.txt";
        try
        {
            using var timeout = new CancellationTokenSource(45000);
            if (live)
            {
                var real = File.Exists(ApiSettings.FilePath) ? ApiSettings.Load(ApiSettings.FilePath) : ApiSettings.Detect();
                var model = new DeepSeek(real.Key) { Api = real };
                await model.TestConnection(timeout.Token);
                UiLang.Set(true, false);
                var question = await model.Decide("What day comes after Monday?", timeout.Token);
                Guard(question.Mode == "reply" && question.Answer.Contains("Tuesday", StringComparison.OrdinalIgnoreCase));
                var operation = await model.Decide("Open Calculator and multiply 48 by 25.", timeout.Token);
                Guard(operation.Mode == "operate" && !operation.OpenOnly);
                UiLang.Set(false, false);
                var zh = await model.Decide("星期一的下一天是星期几？", timeout.Token);
                Guard(zh.Mode == "reply" && (zh.Answer.Contains("星期二") || zh.Answer.Contains("周二")));
                File.WriteAllText(report, $"ok=True service={real.Service} JSON=True EnglishChat=True ChineseChat=True EnglishOperation=True");
                return 0;
            }
            static void Guard(bool ok)
            {
                if (!ok) throw new Exception("Verification failed");
            }
            Guard(UiLang.Labels.Select(x => x.Id).Distinct().Count() == UiLang.Labels.Length);
            foreach (bool english in new[] { true, false })
            {
                UiLang.Set(english, false);
                Guard(UiLang.Pick("中文", "English") == (english ? "English" : "中文"));
                Guard(UiLang.ModelInstruction.Contains(english ? "interface is English" : "简体中文"));
                Guard(UiLang.Labels.All(x => x.English.Length > 0 && x.Chinese.Length > 0));
                Guard(ItemRank.Read("select the third match") == 3 && ItemRank.Read("the 2nd to last item") == -2);
                Guard(TabCloseRequest.ForItem("Close the second Gemini tab", "chrome", "Gemini").Rank == 2);
                Guard(TabCloseRequest.ForItem("关闭第二个Gemini标签页", "chrome", "Gemini").Rank == 2);
                Guard(TimedControl.Seconds("start for five seconds") == 5 && TimedControl.Seconds("开始五秒") == 5);
                Guard(PendingSelection.Quantity("all three tabs") == 3 && PendingSelection.Quantity("三个") == 3);
                Guard(DirectMessage.Parse("Do not send hi to Sam") == null);
                Guard(Speech.IsStop("Pause!") && Speech.IsStop("停止。") && !Speech.IsStop("do not stop"));
                Guard(Calculation.Parse("Open Calculator and multiply 48 by 25.", false)?.Formula == "48 × 25");
                Guard(Calculation.Parse("打开计算器计算48乘25", false)?.Formula == "48 × 25");
                Guard(Calculation.Parse("Use Calculator to divide 1 by 2 to three decimal places and write it in Notepad", false) is { WriteBack: true, Places: 3, Formula: "1 ÷ 2" });
                Guard(Calculation.Parse("Calculator: square root of 30 times 20 divided by 1.77", false)?.Formula == "√30 × 20 ÷ 1.77");
                Guard(Calculation.Parse("Calculator: subtract 2 from 7", false)?.Formula == "7 - 2");
                Guard(TaskStage.CreationBeforeClose("Create a new document then close it without saving"));
                Guard(TaskStage.CreationBeforeClose("新建一个文档然后关闭它"));
                var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dat");
                try
                {
                    var memory = new UserMemory(temp);
                    Guard(memory.Command("Remember that My Project is 项目A") != null && memory.Context.Single() == "My Project is 项目A");
                    Guard(memory.Command("Disable memory.") != null && !memory.Data.Enabled);
                    Guard(memory.Command("开启记忆") != null && memory.Data.Enabled);
                    Guard(memory.Command("Remember me?") == null);
                }
                finally { File.Delete(temp); }
            }
            var env = new Dictionary<string, string> { { "OPENAI_API_KEY", "fake-openai" }, { "DEEPSEEK_API_KEY", "fake-deepseek" } };
            string? Read(string key) => env.GetValueOrDefault(key);
            Guard(ApiSettings.Detect(Read).Service == ServiceKind.DeepSeek);
            env.Remove("DEEPSEEK_API_KEY");
            Guard(ApiSettings.Detect(Read).Key == "fake-openai");
            env["OPENSKYDIVE_BASE_URL"] = "http://127.0.0.1:1234/v1/";
            env["OPENSKYDIVE_MODEL"] = "test";
            var local = ApiSettings.Detect(Read);
            local.Validate();
            Guard(local.Key == "" && local.Endpoint("chat/completions").AbsolutePath == "/v1/chat/completions");
            foreach (string url in new[] { "http://example.org", "https://bad@example.com", "https://example.com/?key=test", "file:///tmp" })
            {
                try { new ApiSettings { Service = ServiceKind.Compatible, BaseUrl = url, Key = "fake", Model = "test" }.Validate(); throw new Exception("unsafe URL"); }
                catch (InvalidOperationException) { }
            }
            env["DEEPSEEK_API_KEY"] = "fake-deepseek";
            foreach (ServiceKind kind in Enum.GetValues<ServiceKind>())
            {
                var provider=ModelProvider.Get(kind);
                var api = ApiSettings.Defaults(kind,k=>k==provider.KeyVariable?"key-"+kind:
                    k==provider.ModelVariable?"model-"+kind:Read(k));
                api.Validate();
                Guard(api.Key=="key-"+kind && api.Model=="model-"+kind);
                var handler = new CheckTransport((req, body, n) =>
                {
                    using var json = JsonDocument.Parse(body);
                    var root = json.RootElement;
                    Guard(req.RequestUri == api.Endpoint(kind==ServiceKind.Claude?"messages":"chat/completions") && root.GetProperty("model").GetString() == api.Model);
                    if (kind==ServiceKind.Claude)
                    {
                        Guard(req.Headers.Authorization==null && req.Headers.GetValues("x-api-key").Single()==api.Key &&
                            req.Headers.Contains("anthropic-version") && root.GetProperty("messages").GetArrayLength()==1 &&
                            root.TryGetProperty("system",out _) && !root.TryGetProperty("response_format",out _));
                        return new(HttpStatusCode.OK) { Content=JsonContent.Create(new {stop_reason="end_turn",content=new[]{new {type="text",text="""{"ok":true}"""}}}) };
                    }
                    Guard((req.Headers.Authorization?.Parameter ?? "") == api.Key);
                    Guard(root.TryGetProperty("thinking", out _) == (kind == ServiceKind.DeepSeek));
                    Guard(root.TryGetProperty("max_completion_tokens", out _) == (kind == ServiceKind.OpenAI));
                    if (kind == ServiceKind.Compatible && n == 1) return new(HttpStatusCode.BadRequest);
                    Guard(root.TryGetProperty("response_format", out _) == (n == 1));
                    return new(HttpStatusCode.OK) { Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"{\\\"ok\\\":true}\"}}]}") };
                });
                using var http = new HttpClient(handler);
                await new DeepSeek(api.Key, transport: http) { Api = api }.TestConnection(timeout.Token);
                Guard(handler.Requests == (kind == ServiceKind.Compatible ? 2 : 1));
            }
            await CheckProviders(timeout.Token);
            using var list = new HttpClient(new CheckTransport((req, _, _) =>
            {
                Guard(req.Method == HttpMethod.Get && req.RequestUri!.IsLoopback && req.Headers.Authorization == null);
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[{\"id\":\"test\"},{\"id\":\"test\"}]}") };
            }));
            Guard((await ApiSettings.Discover(ApiSettings.LocalServers[0], list)).Single() == "test");
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".dat");
            var test = ApiSettings.Defaults(ServiceKind.OpenAI, Read);
            test.Save(path);
            Guard(ApiSettings.Load(path).Key == test.Key && !File.ReadAllText(path).Contains(test.Key));
            File.Delete(path);
            byte[] data = [9, 5, 3, 1];
            var digest = Convert.ToHexString(SHA256.HashData(data));
            var pkg = ReleaseUpdates.Package;
            var asset = new { name = pkg, digest = "sha256:" + digest, size = data.Length, browser_download_url = $"https://github.com/{ReleaseUpdates.Repo}/releases/download/v1.2.3/{pkg}" };
            var release = new { draft = false, prerelease = false, tag_name = "v1.2.3", assets = new[] { asset } };
            var old = new Version(1, 2, 2);
            var update = ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release), old)!;
            Guard(update.Version == new Version(1, 2, 3));
            Guard(ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release), update.Version) == null);
            Guard(ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release with { prerelease = true }), old) == null);
            Guard(ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release with { draft = true }), old) == null);
            try { ReleaseUpdates.Parse(JsonSerializer.SerializeToElement(release with { assets = new[] { asset with { browser_download_url = "https://example.org/file" } } }), old); throw new Exception("wrong host"); }
            catch (InvalidDataException) { }
            using var download = new HttpClient(new CheckTransport((req, _, _) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }));
            using var temporary = new TestWorkspace();
            var saved = await ReleaseUpdates.Download(update, temporary.Path, timeout.Token, download);
            Guard(File.ReadAllBytes(saved).SequenceEqual(data));
            File.WriteAllBytes(saved, [0, 0, 0, 0]);
            using var corrupt = new HttpClient(new CheckTransport((req, _, _) => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) }));
            try { await ReleaseUpdates.Download(update, temporary.Path, timeout.Token, corrupt); throw new Exception("bad hash"); }
            catch (InvalidDataException) { }
            File.Delete(saved);
            File.WriteAllText(report, $"ok=True languages=2 profiles={ModelProvider.All.Length} discovery=True DPAPI=True stableOnly=True digest=True");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(report, ex.GetType().Name + " " + ex.StackTrace); return 1; }
    }
}
