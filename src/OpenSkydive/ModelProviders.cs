namespace OpenSkydive;

// Values are persisted in DPAPI profiles. Never renumber existing services.
internal enum ServiceKind
{
    DeepSeek = 0,
    OpenAI = 1,
    Compatible = 2,
    Claude = 3,
    Gemini = 4,
    Qwen = 5,
    QwenIntl = 6,
    Kimi = 7,
    KimiIntl = 8,
    GLM = 9,
    Zai = 10,
    Ark = 11,
    Grok = 12,
    Mistral = 13,
    Groq = 14,
    SiliconFlow = 15,
    OpenRouter = 16,
}

internal sealed record ModelProvider(ServiceKind Kind, string Label, string Url, string Prefix, params string[] Models)
{
    internal string KeyVariable => Prefix + "_API_KEY";
    internal string ModelVariable => Prefix + "_MODEL";
    internal bool Claude => Kind==ServiceKind.Claude;
    internal string Route => Claude ? "messages" : "chat/completions";
    internal string Display => Kind==ServiceKind.Compatible ? UiLang.Pick("兼容服务", "Compatible") : Label;
    internal static readonly ModelProvider[] All =
    [
        new(ServiceKind.DeepSeek,"DeepSeek", "https://api.deepseek.com", "DEEPSEEK", "deepseek-flash"),
        new(ServiceKind.OpenAI,"OpenAI", "https://api.openai.com/v1", "OPENAI", "gpt-4.1-mini", "gpt-4.1"),
        new(ServiceKind.Compatible,"Compatible", "", "OPENSKYDIVE"),
        new(ServiceKind.Claude,"Claude · Anthropic", "https://api.anthropic.com/v1", "ANTHROPIC", "claude-sonnet-4-6", "claude-haiku-4-5"),
        new(ServiceKind.Gemini,"Gemini · Google", "https://generativelanguage.googleapis.com/v1beta/openai", "GEMINI", "gemini-3.8-flash", "gemini-3.6-flash", "gemini-4-neon"),
        new(ServiceKind.Qwen,"Qwen · CN", "https://dashscope.aliyuncs.com/compatible-mode/v1", "DASHSCOPE", "qwen3-vl-plus", "qwen3-vl-flash", "qwen-plus"),
        new(ServiceKind.QwenIntl,"Qwen · Singapore", "https://dashscope-intl.aliyuncs.com/compatible-mode/v1", "DASHSCOPE_INTL", "qwen3-vl-plus", "qwen3-vl-flash", "qwen-plus"),
        new(ServiceKind.Kimi,"Kimi · CN", "https://api.moonshot.cn/v1", "MOONSHOT", "kimi-k3.1-pro", "kimi-k2.5"),
        new(ServiceKind.KimiIntl,"Kimi · Global", "https://api.moonshot.ai/v1", "MOONSHOT_INTL", "kimi-k3.1-pro", "kimi-k2.5"),
        new(ServiceKind.GLM,"GLM · BigModel CN", "https://open.bigmodel.cn/api/paas/v4", "ZHIPUAI", "glm-5v-turbo", "glm-4.6v"),
        new(ServiceKind.Zai,"GLM · Z.AI", "https://api.z.ai/api/paas/v4", "ZAI", "glm-4.6v", "glm-5v-turbo"),
        new(ServiceKind.Ark,"Doubao · Volcengine", "https://ark.cn-beijing.volces.com/api/v3", "ARK"),
        new(ServiceKind.Grok,"Grok · xAI", "https://api.x.ai/v1", "XAI", "grok-4.3", "grok-4.7"),
        new(ServiceKind.Mistral,"Mistral", "https://api.mistral.ai/v1", "MISTRAL", "mistral-small-latest", "mistral-large-latest"),
        new(ServiceKind.Groq,"Groq", "https://api.groq.com/openai/v1", "GROQ", "qwen/qwen3.8-27b"),
        new(ServiceKind.SiliconFlow,"SiliconFlow · CN", "https://api.siliconflow.cn/v1", "SILICONFLOW", "Qwen/Qwen3-VL-32B-Instruct"),
        new(ServiceKind.OpenRouter,"OpenRouter", "https://openrouter.ai/api/v1", "OPENROUTER", "openai/gpt-4.1-mini", "anthropic/claude-sonnet-4.6"),
    ];
    internal static ModelProvider Get(ServiceKind kind) =>
        All.FirstOrDefault(p=>p.Kind==kind) ?? throw new InvalidOperationException(UiLang.Pick("未知的 API 服务。","Unknown API provider."));
}
