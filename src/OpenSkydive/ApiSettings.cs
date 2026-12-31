using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenSkydive;

internal sealed class ApiSettings
{
    public ServiceKind Service { get; init; }
    public string BaseUrl { get; init; } = "";
    public string Model { get; init; } = "";
    public string Key { get; init; } = "";
    internal const string DeepUrl = "https://api.deepseek.com";
    internal const string OpenUrl = "https://api.openai.com/v1";
    internal static readonly string[] LocalServers = ["http://127.0.0.1:11434/v1", "http://127.0.0.1:1234/v1"];
    internal ModelProvider Provider => ModelProvider.Get(Service);
    internal string Display => Provider.Display;
    internal static ApiSettings Defaults(ServiceKind kind, Func<string,string?>? get=null)
    {
        get ??= Environment.GetEnvironmentVariable;
        var provider=ModelProvider.Get(kind);
        string Read(string key) => get(key)?.Trim() ?? "";
        bool custom=kind==ServiceKind.Compatible;
        var url=custom ? Read("OPENSKYDIVE_BASE_URL") : provider.Url;
        var model=Read(provider.ModelVariable);
        var key=Read(provider.KeyVariable);
        if (kind==ServiceKind.Gemini && key.Length==0) key=Read("GOOGLE_API_KEY");
        return new() {Service=kind, BaseUrl=url.Length>0 ? url : LocalServers[0],
            Model=model.Length>0 ? model : provider.Models.FirstOrDefault() ?? "",
            Key=custom && url.Length==0 ? "" : key};
    }
    internal static ApiSettings Detect(Func<string,string?>? get=null)
    {
        get ??= Environment.GetEnvironmentVariable;
        if(!string.IsNullOrWhiteSpace(get("OPENSKYDIVE_BASE_URL"))) return Defaults(ServiceKind.Compatible,get);
        foreach(var p in ModelProvider.All)
            if (p.Kind!=ServiceKind.Compatible && !string.IsNullOrWhiteSpace(get(p.KeyVariable)))
                return Defaults(p.Kind,get);
        return Defaults(ServiceKind.DeepSeek,get);
    }
    internal Uri Endpoint(string action)
    {
        if (!Enum.IsDefined(Service) || string.IsNullOrWhiteSpace(BaseUrl) ||
            Service != ServiceKind.Compatible && BaseUrl != Provider.Url ||
            !Uri.TryCreate(BaseUrl.TrimEnd('/') + "/" + action, UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback && !uri.IsUnc))
            throw new InvalidOperationException(UiLang.Pick("请填写 HTTPS 服务根地址，仅本机允许 HTTP。不要在地址中填写密钥。", "Use HTTPS or local HTTP. Keep keys out of the URL."));
        return uri;
    }
    internal void Validate()
    {
        var endpoint = Endpoint(Provider.Route);
        if (Service==ServiceKind.Ark && string.IsNullOrWhiteSpace(Model))
            throw new InvalidOperationException(UiLang.Pick("请填写方舟模型 ID 或推理接入点 ID。","Enter your Ark model or endpoint ID."));
        if (string.IsNullOrWhiteSpace(Model) || Model.Length > 200 || Model.Any(char.IsControl))
            throw new InvalidOperationException(UiLang.Pick("请填写模型 ID，或点击“查找本机模型”。", "Enter a model ID or select Find local models."));
        if (string.IsNullOrWhiteSpace(Key) && !endpoint.IsLoopback)
            throw new InvalidOperationException(UiLang.Pick("请填写 API Key 或配置对应的环境变量。", "Enter an API key or set its environment variable."));
        if (Key.Any(c => c < '!' || c > '~')) throw new InvalidOperationException(UiLang.Pick("API Key 含空格或无效字符。", "Invalid key. Check for spaces."));
    }
    internal static void StripKeys(ProcessStartInfo start)
    {
        foreach (var name in ModelProvider.All.Select(p=>p.KeyVariable).Append("GOOGLE_API_KEY"))
            start.Environment.Remove(name);
    }

    static readonly HttpClient Local = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    { Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 1024 * 1024 };
    internal static async Task<string[]> Discover(string url, HttpClient? http = null)
    {
        if (!LocalServers.Contains(url)) throw new InvalidOperationException(UiLang.Pick("只检查内置本机地址。", "Only known local addresses are checked."));
        try
        {
            using var res = await (http ?? Local).GetAsync(url + "/models");
            if (!res.IsSuccessStatusCode) return [];
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
            return data.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object && m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                .Select(m => m.GetProperty("id").GetString()!).Where(s => !string.IsNullOrWhiteSpace(s) && s.Length <= 200 && !s.Any(char.IsControl))
                .Distinct().Take(64).ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException) { return []; }
    }
    internal static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSkydive.Win", "api.dat");
    internal static ApiSettings Load(string path)
    {
        var data = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        var settings = JsonSerializer.Deserialize<ApiSettings>(data) ?? throw new JsonException();
        settings.Validate();
        return settings;
    }
    internal void Save(string path)
    {
        Validate();
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(temp, bytes); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }
}
