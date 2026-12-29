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
            KeyHint.Text = "无法读取已保存的配置。请清除保存或重新配置。";
        }
    }

    ApiSettings CurrentApi() => new()
    {
        Service=profile.Service,
        BaseUrl=BaseUrl.Text.Trim().TrimEnd('/'),
        Model=ModelName.Text.Trim(),
        Key=Password.Password.Length>0 ? Password.Password.Trim() : profile.Key
    };

    bool Ready(out string error)
    {
        try { CurrentApi().Validate(); error=""; return true; }
        catch (InvalidOperationException ex) { error=ex.Message; return false; }
    }

    void SetProfile(ApiSettings next, string[]? models=null)
    {
        loadingApi=true;
        profile=next;
        Service.SelectedIndex=(int)next.Service;
        BaseUrl.Visibility=next.Service==ServiceKind.Compatible ? Visibility.Visible : Visibility.Collapsed;
        BaseUrl.Text=next.BaseUrl;
        Password.Clear();
        ModelName.ItemsSource=models;
        ModelName.Text=next.Model;
        loadingApi=false;
        UpdateKey(this,new RoutedEventArgs());
    }

    void ChangeService(object sender, SelectionChangedEventArgs args)
    {
        if (loadingApi || Service.SelectedIndex<0) return;
        stored=false;
        SetProfile(ApiSettings.Defaults((ServiceKind)Service.SelectedIndex));
    }
    // A credential is bound to the exact configured endpoint. Editing the
    // URL invalidates inherited and typed keys, even if the user pastes a URL.
    void ChangeUrl(object sender,TextChangedEventArgs e)
    {
        if (loadingApi || KeyHint==null) return;
        stored=false;
        profile=new ApiSettings { Service=ServiceKind.Compatible };
        Password.Clear();
        ModelName.ItemsSource=null;
        UpdateKey(sender,e);
    }
    void UpdateKey(object sender,RoutedEventArgs e)
    {
        if (loadingApi || KeyHint==null) return;
        apiRevision++;
        var api=CurrentApi();
        bool valid=Ready(out string error);
        Dot.Fill=valid ? Brushes.SeaGreen : Brushes.DarkOrange;
        ApiLabel.Text=api.Display+"  ·  "+api.Model;
        KeyHint.Text=!valid ? error : Password.Password.Length>0 ? "手填密钥仅本次有效，点击保存可跨重启使用。" :
            stored ? "使用本机加密配置。修改后需再次保存。" :
            api.Key.Length>0 ? "已从环境变量读取密钥。" : "本机服务 · 未设置密钥。";
    }
    void SaveApi(object sender,RoutedEventArgs e)
    {
        if (!Ready(out var message)) { KeyHint.Text=message;return; }
        try
        {
            var api=CurrentApi();
            api.Save(ApiSettings.FilePath);
            stored=true;
            SetProfile(api);
            KeyHint.Text="已用当前 Windows 账户加密保存此配置和密钥。";
        }
        catch { KeyHint.Text="无法保存，当前配置仅本次有效。"; }
    }
    void ForgetApi(object sender,RoutedEventArgs e)
    {
        try { File.Delete(ApiSettings.FilePath); }
        catch {KeyHint.Text="未能清除保存的配置。";return;}
        stored=false;
        SetProfile(ApiSettings.Detect());
        KeyHint.Text="已清除保存。"+KeyHint.Text;
    }
    async void CheckApi(object sender,RoutedEventArgs e)
    {
        if (!Ready(out var error)) { KeyHint.Text=error;return; }
        var api=CurrentApi();
        var revision=apiRevision;
        Ping.IsEnabled=false;
        KeyHint.Text="正在测试 JSON 响应…";
        string result;
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(32));
            await new DeepSeek(api.Key) { Api=api }.TestConnection(timeout.Token);
            result="连接成功 · 模型已返回 JSON，尚未测试图片。";
        }
        catch (InvalidOperationException ex) {result=ex.Message;}
        catch (System.Text.Json.JsonException) {result="响应不是有效的 JSON，请检查模型和接口类型。";}
        catch {result="连接失败，请检查地址、服务状态和网络。";}
        if (revision==apiRevision) KeyHint.Text=result;
        Ping.IsEnabled=true;
    }
    async void DetectLocal(object sender,RoutedEventArgs e)
    {
        DiscoverButton.IsEnabled=false;
        int revision=apiRevision;
        KeyHint.Text="检查本机 Ollama 和 LM Studio…";
        var urls=ApiSettings.LocalServers;
        var results=await Task.WhenAll(urls.Select(url=>ApiSettings.Discover(url)));
        DiscoverButton.IsEnabled=true;
        if (revision!=apiRevision || Busy || !Settings.IsVisible) return;
        int current=Array.IndexOf(urls,BaseUrl.Text.TrimEnd('/'));
        for(int offset=1;offset<=urls.Length;offset++)
        {
            int i=(current+offset)%urls.Length;
            if (results[i].Length==0) continue;
            stored=false;
            SetProfile(new ApiSettings { Service=ServiceKind.Compatible,BaseUrl=urls[i],Model=results[i][0] },results[i]);
            KeyHint.Text=$"检测到 {results[i].Length} 个模型，请选择支持 JSON 的模型。再次查找可切换服务。";
            return;
        }
        KeyHint.Text="未找到模型。请启动 Ollama 或 LM Studio 并加载模型。";
    }
}
