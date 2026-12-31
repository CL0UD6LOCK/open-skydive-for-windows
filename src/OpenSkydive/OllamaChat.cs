using System.Net.Http;
using System.Text.Json;

namespace OpenSkydive;

// Ollama's /v1 adapter does not forward num_ctx. Confirm the native API
// locally before sending a task. Never probe arbitrary compatible gateways.
internal static class OllamaChat
{
    internal const int DefaultContext = 8192;

    internal static async Task<int> Detect(ApiSettings api, HttpClient http, CancellationToken ct)
    {
        if (api.Service != ServiceKind.Compatible || api.Key.Length != 0) return 0;
        var url=api.Endpoint("chat/completions");
        if (!url.IsLoopback || url.Scheme!="http" || url.Port!=11434 ||
            url.AbsolutePath!="/v1/chat/completions") return 0;
        using var probe=CancellationTokenSource.CreateLinkedTokenSource(ct);
        probe.CancelAfter(1500);
        try
        {
            using var response=await http.GetAsync(new Uri(url,"/api/ps"),probe.Token);
            if (!response.IsSuccessStatusCode) return 0;
            using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(probe.Token));
            if (doc.RootElement.ValueKind!=JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("models",out var models) || models.ValueKind!=JsonValueKind.Array) return 0;
            foreach (var model in models.EnumerateArray())
            {
                if (model.ValueKind==JsonValueKind.Object && model.TryGetProperty("name",out var name) &&
                    name.ValueKind==JsonValueKind.String && name.GetString()==api.Model &&
                    model.TryGetProperty("context_length",out var ctx) && ctx.ValueKind==JsonValueKind.Number &&
                    ctx.TryGetInt32(out int size) && size>DefaultContext)
                    return size;
            }
            return DefaultContext;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return 0; }
        catch (Exception e) when (e is HttpRequestException or JsonException) { return 0; }
    }

    internal static object Body(string model,string system,object user,int limit,int context)
    {
        List<string> text=[];
        List<string> images=[];
        if (user is string prompt) text.Add(prompt);
        else if (user is object[] blocks)
        {
            foreach (var block in blocks)
            {
                var part=JsonSerializer.SerializeToElement(block);
                if (part.GetProperty("type").GetString()=="text")
                    text.Add(part.GetProperty("text").GetString() ?? throw new JsonException());
                else images.Add(ProviderProtocol.Image(part).Data);
            }
        }
        else throw new JsonException();
        return new {
            model, stream=false, format="json", truncate=false,
            options=new {num_ctx=context,num_predict=limit,temperature=0},
            messages=new object[] {new {role="system",content=system},
                new {role="user",content=string.Join("\n",text),images=images.Count==0 ? null : images}}
        };
    }

    internal static string Read(JsonElement root)
    {
        if (root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("done",out var done) ||
            done.ValueKind!=JsonValueKind.True || !root.TryGetProperty("done_reason",out var reason) ||
            reason.ValueKind!=JsonValueKind.String || reason.GetString()!="stop" ||
            !root.TryGetProperty("message",out var msg) || msg.ValueKind!=JsonValueKind.Object ||
            !msg.TryGetProperty("content",out var text) || text.ValueKind!=JsonValueKind.String)
            throw new JsonException();
        return text.GetString()!;
    }
}
