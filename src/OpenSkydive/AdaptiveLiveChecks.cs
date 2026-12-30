using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Live provider smoke test. Only generated inputs reach the planner.
    // Never dispatch a plan or persist the request, response or exception text.
    internal static int AdaptiveLive()
    {
        const string report = "adaptive-live.txt";
        List<string> log = [];
        bool ok = false;
        try
        {
            var key = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
            if (string.IsNullOrWhiteSpace(key)) log.Add("error=missing_key");
            else
            {
                var image = MockChatImage(toolbar: true); // Render on the STA thread.
                ok = Task.Run(() => ProbeAdaptiveLive(key, image, log)).GetAwaiter().GetResult();
            }
        }
        catch (Exception error) { log.Add($"error={error.GetType().Name}"); }
        File.WriteAllLines(report, log.Prepend($"ok={ok}"));
        return ok ? 0 : 1;
    }

    static async Task<bool> ProbeAdaptiveLive(string key, string image, List<string> log)
    {
        var probe = new AdaptiveProbe();
        using var http = new HttpClient(probe) { Timeout = TimeSpan.FromSeconds(30) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var model = new DeepSeek(key, transport: http)
        {
            ObservePlan = d => log.Add($"plan={d.Mode switch {
                "desktopSteps" => "desktopSteps", "workflow" => "workflow", "open" => "open", "operate" => "operate",
                "reply" => "reply", _ => "other" }} stages={d.Stages?.Length ?? 0} phases={d.Workflow?.Length ?? 0}")
        };
        var target = new Target(0, 0, "Demo", "Demo");
        var view = new Snapshot(new(0, 0, 800, 500), [], image);
        const string goal = "将鼠标悬停在工具栏的笑脸图标上";
        bool ok = true;
        async Task Check(string scenario, string expected, Func<Task> plan)
        {
            int start = probe.Samples.Count;
            try { await plan(); }
            finally
            {
                var calls = probe.Samples.Skip(start).ToArray();
                // A route can have its own independent validation requests.
                // Check the initial tier and reject a fallback on any call.
                bool valid = calls.Length > 0 && calls[0].Tier == expected && calls.All(c => c.Valid) &&
                    (expected == "fast" || calls.All(c => c.Tier != "fast"));
                log.Add($"scenario={scenario} expected={expected} calls={calls.Length} ok={valid}");
                foreach (var c in calls)
                    log.Add($"  model={c.Model} tier={c.Tier} status={c.Status} ms={c.Ms} " +
                        $"reasoningTokens={c.ReasoningTokens} reasoningPresent={c.ReasoningPresent}");
                ok &= valid;
            }
        }

        await Check("route", "fast", () => model.Decide("打开计算器", ct));
        await Check("workflow", "high", () => model.Decide("打开编辑器，然后新建文档，最后保存到桌面", ct));
        await Check("visual", "low", () => model.Next(goal, target, view, [], ct));
        await Check("recovery", "max", () => model.Next(goal, target, view with { ReasoningRetries = 2 }, [], ct));
        return ok;
    }

    sealed record AdaptiveSample(string Model, string Tier, int Status, long Ms, int ReasoningTokens, bool ReasoningPresent)
    {
        internal bool Valid => Status is >= 200 and < 300 && Tier != "invalid" &&
            (Tier != "fast") == (ReasoningTokens > 0 || ReasoningPresent);
    }

    sealed class AdaptiveProbe() : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
    {
        internal readonly List<AdaptiveSample> Samples = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            var mode = body.RootElement.GetProperty("thinking").GetProperty("type").GetString();
            var effort = body.RootElement.TryGetProperty("reasoning_effort", out var e) ? e.GetString() : null;
            var tier = (mode, effort) switch
            {
                ("disabled", null) => "fast",
                ("enabled", "low" or "high" or "max") => effort!,
                _ => "invalid"
            };
            long start = Stopwatch.GetTimestamp();
            string model = "unknown";
            int status = 0, tokens = 0;
            bool hasReasoning = false;
            HttpResponseMessage? result = null;
            try
            {
                result = await base.SendAsync(request, ct);
                status = (int)result.StatusCode;
                if (!result.IsSuccessStatusCode) return result;
                // Buffer once so the unmodified response can still be parsed by DeepSeek.
                using var doc = JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(ct));
                var root = doc.RootElement;
                if (root.TryGetProperty("model", out var id) && id.GetString() is { Length: <= 64 } value &&
                    value.StartsWith("deepseek-", StringComparison.OrdinalIgnoreCase) &&
                    value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))
                    model = value;
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object &&
                    (usage.TryGetProperty("completion_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object &&
                     details.TryGetProperty("reasoning_tokens", out var count) || usage.TryGetProperty("reasoning_tokens", out count)) &&
                    count.ValueKind == JsonValueKind.Number)
                    count.TryGetInt32(out tokens);
                var message = root.GetProperty("choices")[0].GetProperty("message");
                hasReasoning = message.TryGetProperty("reasoning_content", out var reasoning) &&
                    reasoning.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(reasoning.GetString());
                return result;
            }
            catch { result?.Dispose(); throw; }
            finally
            {
                Samples.Add(new(model, tier, status, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds, tokens, hasReasoning));
            }
        }
    }
}
