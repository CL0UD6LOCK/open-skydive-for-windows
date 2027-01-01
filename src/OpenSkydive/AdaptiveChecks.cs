using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenSkydive;

internal static partial class Acceptance
{
    // Exercise the actual router, action planner and request serializer. The
    // transport never opens a socket and no returned action is dispatched.
    internal static int AdaptiveTest()
    {
        const string report = "adaptive-test.txt";
        try
        {
            Task.Run(CheckAdaptiveRequests).GetAwaiter().GetResult();
            File.WriteAllText(report, "ok=True fast=True high=True low=True max=True timeCritical=True " +
                "reset=True rethink=True fallbackOnce=True phaseCache=True truncated=True auth=True cancellation=True isolatedProviders=True");
            return 0;
        }
        catch (Exception e) { File.WriteAllText(report, e.ToString()); return 1; }
    }

    static async Task CheckAdaptiveRequests()
    {
        const string simple = "打开计算器";
        const string complex = "打开编辑器，然后新建文档，最后保存到桌面";
        const string reply = """{"mode":"reply","answer":"OK"}""";
        const string action = """{"actions":[{"op":"wait"}],"finish":false}""";
        static void Require(bool ok, string why)
        {
            if (!ok) throw new InvalidDataException(why);
        }
        static HttpResponseMessage Success(string content) => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } })
        };
        static void Verify(string payload, string expected)
        {
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;
            bool hasEffort = root.TryGetProperty("reasoning_effort", out var value);
            var effort = hasEffort ? value.GetString() : null;
            var thinking = root.GetProperty("thinking").GetProperty("type").GetString();
            bool hasTemperature = root.TryGetProperty("temperature", out var temperature);
            var limit = root.GetProperty("max_tokens").GetInt32();
            Require(root.GetProperty("response_format").GetProperty("type").GetString() == "json_object", "Lost JSON mode");
            if (expected == "fast")
                Require(thinking == "disabled" && !hasEffort && hasTemperature && temperature.GetDouble() == 0 && limit == 2200,
                    $"Expected fast request, got {thinking}/{effort}");
            else
                Require(thinking == "enabled" && effort == expected && !hasTemperature && limit > 2200,
                    $"Expected {expected}, got {thinking}/{effort}");
        }

        string[] expected = ["fast", "high", "low", "high", "max", "fast", "fast"];
        var trace = new CheckTransport((_, body, n) =>
        {
            Verify(body, expected[n - 1]);
            return Success(n <= 2 ? reply : action);
        });
        using (var http = new HttpClient(trace))
        {
            var model = new DeepSeek("fake", transport: http);
            await model.Decide(simple, default);
            await model.Decide(complex, default);
            var target = new Target(0, 0, "Demo", "Demo");
            var view = new Snapshot(new(0, 0, 800, 500), [], "dGVzdA==");
            Require(AdaptiveReasoning.Turn(view) == Thinking.Fast &&
                AdaptiveReasoning.Turn(view with { ReasoningRetries = 1 }) == Thinking.High &&
                AdaptiveReasoning.Turn(view with { ReasoningRetries = 2, TimeCritical = true }) == Thinking.Fast,
                "Live control budgets changed");
            foreach (var frame in new[] { view, view with { ReasoningRetries = 1 },
                view with { ReasoningRetries = 2 }, view with { ReasoningRetries = 2, TimeCritical = true },
                view with { Image = null } })
                await model.Next("选择下一项", target, frame, [], default);
            Require(trace.Requests == expected.Length, "Unexpected number of model calls");
        }

        var upgrade = new CheckTransport((_, body, n) =>
        {
            Verify(body, n % 2 == 1 ? "fast" : "high");
            return Success(n switch
            {
                1 => """{"rethink":true,"mode":"open","app":"ignored"}""",
                2 => reply,
                3 => """{"rethink":true,"actions":[{"op":"click","id":1}]}""",
                _ => action
            });
        });
        using (var http = new HttpClient(upgrade))
        {
            var observed = new List<Decision>();
            var model = new DeepSeek("fake", transport: http) { ObservePlan = observed.Add };
            var route = await model.Decide("输入“先开始，然后等，最后再做”", default);
            var step = await model.Next("选择下一项", new(0, 0, "Demo", "Demo"), new(new(0, 0, 800, 500), []), [], default);
            Require(upgrade.Requests == 4 && route.Answer == "OK" && observed is [{ Mode: "reply" }] &&
                step.Actions is [{ Op: "wait" }], "An intermediate plan escaped the reasoning upgrade");
        }

        string? originalMessages = null;
        var fallback = new CheckTransport((_, body, n) =>
        {
            Verify(body, n == 1 ? "high" : "fast");
            using var json = JsonDocument.Parse(body);
            var messages = json.RootElement.GetProperty("messages").GetRawText();
            if (n == 3) return Success(reply);
            if (n != 1)
            {
                Require(messages == originalMessages, "Fallback changed the request context");
                return Success(reply);
            }
            originalMessages = messages;
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new { error = new { param = "thinking", message = "thinking is not supported" } })
            };
        });
        using (var http = new HttpClient(fallback))
        {
            var model = new DeepSeek("fake", transport: http);
            var route = await model.Decide(complex, default);
            Require(fallback.Requests == 2 && route.Answer == "OK", "Expected exactly one fast fallback");
            await model.ForPhase().Decide(complex, default);
            Require(fallback.Requests == 3, "Phase retried an unsupported feature");
        }

        var truncated = new CheckTransport((_, body, n) =>
        {
            Verify(body, n == 2 ? "fast" : "high");
            if (n != 1) return Success(reply);
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { finish_reason = "length",
                    message = new { content = """{"mode":"open","app":"ignored"}""" } } } })
            };
        });
        using (var http = new HttpClient(truncated))
        {
            var model = new DeepSeek("fake", transport: http);
            var route = await model.Decide(complex, default);
            Require(route.Answer == "OK", "Accepted a truncated plan");
            await model.Decide(complex, default);
            Require(truncated.Requests == 3, "Truncation disabled later thinking");
        }

        var visualTimeout = new CheckTransport((_,body,n) =>
        {
            Verify(body,n is 1 or 4 ? "high" : "fast");
            return n==1 ? throw new TaskCanceledException() : Success(action);
        });
        using (var http = new HttpClient(visualTimeout))
        {
            var model = new DeepSeek("fake",transport:http);
            var view = new Snapshot(new(0,0,800,500),[],"dGVzdA==") { ReasoningRetries=1 };
            var plan = await model.Next("选择下一项",new(0,0,"Demo","Demo"),view,[],default);
            Require(visualTimeout.Requests==2 && plan.Actions is [{Op:"wait"}],"Visual timeout must yield only one plan");
            await model.Next("选择下一项",new(0,0,"Demo","Demo"),view,[],default);
            await model.Next("选择下一项",new(0,0,"Demo","Demo"),view with {Image=null},[],default);
            Require(visualTimeout.Requests==4,"Slow-frame cooldown crossed into non-visual planning");
            var state=new ExecutionState([],"MissingControl",1,false,"controls",null);
            Require(AdaptiveReasoning.Step(view with {Execution=state})==Thinking.Fast &&
                AdaptiveReasoning.Step(view with {Execution=state with {Replans=2,Reassessment="new evidence"}})==Thinking.Fast &&
                AdaptiveReasoning.Step(view with {Execution=state with {Replans=3},ReasoningRetries=3})==Thinking.Max,
                "First correction and independent review should not require deep reasoning twice");
        }

        using var stop = new CancellationTokenSource();
        var interrupted = new CheckTransport((_, _, _) =>
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        });
        using (var http = new HttpClient(interrupted))
        {
            try { await new DeepSeek("fake", transport: http).Decide(complex, stop.Token); throw new InvalidDataException("Ignored stop"); }
            catch (OperationCanceledException) { }
            Require(interrupted.Requests == 1, "Retried a canceled request");
        }

        var delayed = new CheckTransport((_, body, n) =>
        {
            Verify(body, n == 1 ? "high" : "fast");
            return n == 1 ? throw new TaskCanceledException() : Success(reply);
        });
        using (var http = new HttpClient(delayed))
        {
            var route = await new DeepSeek("fake", transport: http).Decide(complex, default);
            Require(delayed.Requests == 2 && route.Answer == "OK", "Timeout recovery failed");
        }

        var denied = new CheckTransport((_, _, _) => new(HttpStatusCode.Unauthorized));
        using (var http = new HttpClient(denied))
        {
            var model = new DeepSeek("fake", transport: http);
            try { await model.Decide(complex, new CancellationToken(true)); throw new InvalidDataException("Ignored cancellation"); }
            catch (OperationCanceledException) { }
            Require(denied.Requests == 0, "Canceled request reached the transport");
            try { await model.Decide(complex, default); throw new InvalidDataException("Ignored unauthorized response"); }
            catch (InvalidOperationException) { }
            Require(denied.Requests == 1, "Authorization failure triggered a fallback");
        }

        foreach (var kind in new[] { ServiceKind.OpenAI, ServiceKind.Compatible })
        {
            int probes=0;
            var handler = new CheckTransport((request, body, count) =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    Require(kind == ServiceKind.Compatible && request.RequestUri?.AbsolutePath == "/api/ps" &&
                        request.Headers.Authorization == null && body.Length == 0, "Unexpected service probe");
                    probes++;
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }
                Require(request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/chat/completions"),
                    "Expected compatible chat endpoint");
                using var json = JsonDocument.Parse(body);
                var root = json.RootElement;
                Require(!root.TryGetProperty("thinking", out _) && !root.TryGetProperty("reasoning_effort", out _),
                    $"DeepSeek settings leaked into {kind}");
                return Success(reply);
            });
            using var http = new HttpClient(handler);
            var api = ApiSettings.Defaults(kind, _ => "fake");
            if (kind == ServiceKind.Compatible)
                api = new ApiSettings { Service = kind, BaseUrl = ApiSettings.LocalServers[0], Model = "fake" };
            await new DeepSeek(api.Key, transport: http) { Api = api }.Decide(complex, default);
            Require(probes == (kind == ServiceKind.Compatible ? 1 : 0) && handler.Requests-probes == 1,
                $"Unexpected discovery or inference retries for {kind}");
        }
    }
}
