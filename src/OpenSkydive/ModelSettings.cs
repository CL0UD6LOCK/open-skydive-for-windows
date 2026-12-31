using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenSkydive;

public partial class MainWindow
{
    ApiSettings profile = ApiSettings.Detect();
    bool loadingApi, stored;
    int apiRevision;

    void InitApi()
    {
        foreach(var provider in ModelProvider.All)
        {
            var item=new ComboBoxItem { Tag=provider.Kind, Content=provider.Display,
                ToolTip=provider.KeyVariable+" · "+provider.Url };
            if (provider.Kind==ServiceKind.Compatible) item.SetResourceReference(ContentControl.ContentProperty,"UiCompatible");
            Service.Items.Add(item);
        }
        bool failed = false;
        if (File.Exists(ApiSettings.FilePath))
        {
            try { profile = ApiSettings.Load(ApiSettings.FilePath); stored = true; }
            catch { failed = true; }
        }
        ModelName.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(UpdateKey));
        SetProfile(profile);
        if (failed)
        {
            ModelName.Text = "";
            KeyHint.Text = UiLang.Pick("无法读取已保存的配置。请清除保存或重新配置。", "Cannot read saved profile. Clear or reconfigure it.");
        }
    }

    // A session override never writes api.dat or reuses the saved provider key.
    internal void UseLocalModel(string name)
    {
        stored=false;
        SetProfile(new ApiSettings { Service=ServiceKind.Compatible,
            BaseUrl=ApiSettings.LocalServers[0], Model=name });
    }

    ApiSettings CurrentApi() => new()
    {
        Service = profile.Service,
        BaseUrl = BaseUrl.Text.Trim().TrimEnd('/'),
        Model = ModelName.Text.Trim(),
        Key = Password.Password.Length > 0 ? Password.Password.Trim() : profile.Key
    };

    bool Ready(out string error)
    {
        try { CurrentApi().Validate(); error = ""; return true; }
        catch (InvalidOperationException ex) { error = ex.Message; return false; }
    }

    void SetProfile(ApiSettings next, string[]? models = null)
    {
        loadingApi = true;
        profile = next;
        Service.SelectedItem = Service.Items.Cast<ComboBoxItem>().First(i=>Equals(i.Tag,next.Service));
        BaseUrl.Visibility = next.Service == ServiceKind.Compatible ? Visibility.Visible : Visibility.Collapsed;
        BaseUrl.Text = next.BaseUrl;
        Password.Clear();
        ModelName.ItemsSource = models ?? next.Provider.Models;
        ModelName.Text = next.Model;
        loadingApi = false;
        UpdateKey(this, new RoutedEventArgs());
    }

    void ChangeService(object sender, SelectionChangedEventArgs args)
    {
        if (loadingApi || Service.SelectedItem is not ComboBoxItem {Tag: ServiceKind kind}) return;
        stored = false;
        SetProfile(ApiSettings.Defaults(kind));
    }
    // A credential is bound to the exact configured endpoint. Editing the
    // URL invalidates inherited and typed keys, even if the user pastes a URL.
    void ChangeUrl(object sender, TextChangedEventArgs e)
    {
        if (loadingApi || KeyHint == null) return;
        stored = false;
        profile = new ApiSettings { Service = ServiceKind.Compatible };
        Password.Clear();
        ModelName.ItemsSource = null;
        UpdateKey(sender, e);
    }
    void UpdateKey(object sender, RoutedEventArgs e)
    {
        if (loadingApi || KeyHint == null) return;
        apiRevision++;
        var api = CurrentApi();
        bool valid = Ready(out string error);
        Dot.Fill = valid ? Brushes.SeaGreen : Brushes.DarkOrange;
        var adaptive = api.Service == ServiceKind.DeepSeek;
        ApiLabel.Text = adaptive ? api.Model + UiLang.Pick("  ·  自适应", "  ·  Adaptive") : api.Display + "  ·  " + api.Model;
        ApiLabel.ToolTip = adaptive ? UiLang.Pick(
            "简单操作快速响应。复杂规划或操作受阻时增加思考，可能花费更多时间和令牌。",
            "Fast for simple actions. Complex plans and retries can use more reasoning time and tokens.") : null;
        KeyHint.Text = !valid ? error : Password.Password.Length > 0 ? UiLang.Pick("手填密钥仅本次有效，点击保存可跨重启使用。", "Session key. Save locally to use after restart.") :
            stored ? UiLang.Pick("使用本机加密配置。修改后需再次保存。", "Encrypted profile. Save again after editing.") :
            api.Key.Length > 0 ? UiLang.Pick("已从环境变量读取密钥。", "Key loaded from environment.") : UiLang.Pick("本机服务 · 未设置密钥。", "Local service · No key set.");
    }
    void SaveApi(object sender, RoutedEventArgs e)
    {
        if (!Ready(out var message)) { KeyHint.Text = message; return; }
        try
        {
            var api = CurrentApi();
            api.Save(ApiSettings.FilePath);
            stored = true;
            SetProfile(api);
            KeyHint.Text = UiLang.Pick("已用当前 Windows 账户加密保存此配置和密钥。", "Profile and key encrypted for this Windows account.");
        }
        catch { KeyHint.Text = UiLang.Pick("无法保存，当前配置仅本次有效。", "Save failed. Session only."); }
    }
    void ForgetApi(object sender, RoutedEventArgs e)
    {
        try { File.Delete(ApiSettings.FilePath); }
        catch { KeyHint.Text = UiLang.Pick("未能清除保存的配置。", "Could not clear the saved profile."); return; }
        stored = false;
        SetProfile(ApiSettings.Detect());
        KeyHint.Text = UiLang.Pick("已清除保存。", "Saved profile cleared. ") + KeyHint.Text;
    }
    async void CheckApi(object sender, RoutedEventArgs e)
    {
        if (!Ready(out var error)) { KeyHint.Text = error; return; }
        var api = CurrentApi();
        var revision = apiRevision;
        bool vision=sender==VisionPing;
        Ping.IsEnabled = VisionPing.IsEnabled = false;
        KeyHint.Text = vision ? UiLang.Pick("正在识别随机色块，不截取桌面…","Testing random colors without a screenshot…")
            : UiLang.Pick("正在测试 JSON 响应…", "Testing JSON response…");
        string result;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(32));
            var client=new DeepSeek(api.Key) { Api=api };
            if (vision) await client.TestVision(timeout.Token);
            else await client.TestConnection(timeout.Token);
            result = vision ? UiLang.Pick("视觉测试通过 · 正确识别图片并返回 JSON。","Vision verified · Correct image result and JSON.")
                : UiLang.Pick("连接成功 · 模型已返回 JSON，尚未测试图片。", "Connected · JSON verified. Vision untested.");
        }
        catch (InvalidOperationException ex) { result = ex.Message; }
        catch (System.Text.Json.JsonException) { result = UiLang.Pick("响应不是有效的 JSON，请检查模型和接口类型。", "Invalid JSON. Check your model and API."); }
        catch { result = UiLang.Pick("连接失败，请检查地址、服务状态和网络。", "Connection failed. Check URL, service and network."); }
        if (revision == apiRevision) KeyHint.Text = result;
        Ping.IsEnabled = VisionPing.IsEnabled = true;
    }
    async void DetectLocal(object sender, RoutedEventArgs e)
    {
        DiscoverButton.IsEnabled = false;
        int revision = apiRevision;
        KeyHint.Text = UiLang.Pick("检查本机 Ollama 和 LM Studio…", "Checking local Ollama and LM Studio…");
        var urls = ApiSettings.LocalServers;
        var results = await Task.WhenAll(urls.Select(url => ApiSettings.Discover(url)));
        DiscoverButton.IsEnabled = true;
        if (revision != apiRevision || Busy || !Settings.IsVisible) return;
        int current = Array.IndexOf(urls, BaseUrl.Text.TrimEnd('/'));
        for (int offset = 1; offset <= urls.Length; offset++)
        {
            int i = (current + offset) % urls.Length;
            if (results[i].Length == 0) continue;
            stored = false;
            SetProfile(new ApiSettings { Service = ServiceKind.Compatible, BaseUrl = urls[i], Model = results[i][0] }, results[i]);
            KeyHint.Text = UiLang.Pick($"检测到 {results[i].Length} 个模型，请选择支持 JSON 的模型。再次查找可切换服务。", $"Found {results[i].Length}. Choose a JSON model. Scan again to switch services.");
            return;
        }
        KeyHint.Text = UiLang.Pick("未找到模型。请启动 Ollama 或 LM Studio 并加载模型。", "Start Ollama or LM Studio and load a model.");
    }
}
