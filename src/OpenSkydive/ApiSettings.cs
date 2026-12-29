using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenSkydive;

internal enum ServiceKind { DeepSeek, OpenAI, Compatible }

internal sealed class ApiSettings
{
    public ServiceKind Service { get; init; }
    public string BaseUrl { get; init; } = "";
    public string Model { get; init; } = "";
    public string Key { get; init; } = "";
    internal const string DeepUrl = "https://api.deepseek.com";
    internal const string OpenUrl = "https://api.openai.com/v1";
    internal static readonly string[] LocalServers = ["http://127.0.0.1:11434/v1", "http://127.0.0.1:1234/v1"];
    internal string Display => Service switch
    {
        ServiceKind.DeepSeek => "DeepSeek",
        ServiceKind.OpenAI => "OpenAI",
        _ => UiLang.Pick("兼容服务", "Compatible")
    };
    internal static ApiSettings Defaults(ServiceKind kind, Func<string, string?>? get = null)
    {
        get ??= Environment.GetEnvironmentVariable;
        string Value(string name, string fallback = "") =>
            string.IsNullOrWhiteSpace(get(name)) ? fallback : get(name)!.Trim();
        return kind switch
        {
            ServiceKind.DeepSeek => new() { Service = kind, BaseUrl = DeepUrl, Model = Value("DEEPSEEK_MODEL", "deepseek-flash"), Key = Value("DEEPSEEK_API_KEY") },
            ServiceKind.OpenAI => new() { Service = kind, BaseUrl = OpenUrl, Model = Value("OPENAI_MODEL", "gpt-4.1-mini"), Key = Value("OPENAI_API_KEY") },
            _ => new()
            {
                Service = kind,
                BaseUrl = Value("OPENSKYDIVE_BASE_URL", LocalServers[0]),
                Model = Value("OPENSKYDIVE_MODEL"),
                Key = Value("OPENSKYDIVE_BASE_URL").Length > 0 ? Value("OPENSKYDIVE_API_KEY") : ""
            }
        };
    }
    internal static ApiSettings Detect(Func<string, string?>? get = null)
    {
        get ??= Environment.GetEnvironmentVariable;
        if (!string.IsNullOrWhiteSpace(get("OPENSKYDIVE_BASE_URL"))) return Defaults(ServiceKind.Compatible, get);
        if (!string.IsNullOrWhiteSpace(get("DEEPSEEK_API_KEY"))) return Defaults(ServiceKind.DeepSeek, get);
        if (!string.IsNullOrWhiteSpace(get("OPENAI_API_KEY"))) return Defaults(ServiceKind.OpenAI, get);
        return Defaults(ServiceKind.DeepSeek, get);
    }
    internal Uri Endpoint(string action)
    {
        if (!Enum.IsDefined(Service) || string.IsNullOrWhiteSpace(BaseUrl) ||
            Service == ServiceKind.DeepSeek && BaseUrl != DeepUrl || Service == ServiceKind.OpenAI && BaseUrl != OpenUrl ||
            !Uri.TryCreate(BaseUrl.TrimEnd('/') + "/" + action, UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback && !uri.IsUnc))
            throw new InvalidOperationException(UiLang.Pick("请填写 HTTPS 服务根地址，仅本机允许 HTTP。不要在地址中填写密钥。", "Use HTTPS or local HTTP. Keep keys out of the URL."));
        return uri;
    }
    internal void Validate()
    {
        var endpoint = Endpoint("chat/completions");
        if (string.IsNullOrWhiteSpace(Model) || Model.Length > 200 || Model.Any(char.IsControl))
            throw new InvalidOperationException(UiLang.Pick("请填写模型 ID，或点击“查找本机模型”。", "Enter a model ID or select Find local models."));
        if (string.IsNullOrWhiteSpace(Key) && !endpoint.IsLoopback)
            throw new InvalidOperationException(UiLang.Pick("请填写 API Key 或配置对应的环境变量。", "Enter an API key or set its environment variable."));
        if (Key.Any(c => c < '!' || c > '~')) throw new InvalidOperationException(UiLang.Pick("API Key 含空格或无效字符。", "Invalid key. Check for spaces."));
    }
    internal static void StripKeys(ProcessStartInfo start)
    {
        foreach (var name in new[] { "DEEPSEEK_API_KEY", "OPENAI_API_KEY", "OPENSKYDIVE_API_KEY" })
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
