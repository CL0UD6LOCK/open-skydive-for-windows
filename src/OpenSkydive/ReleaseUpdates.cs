using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace OpenSkydive;

internal sealed record UpdateInfo(Version Version, Uri Url, long Size, string Hash);
internal static class ReleaseUpdates
{
    internal const string Repo = "CL0UD6LOCK/openskydive-for-windows";
    internal const string Package = "OpenSkydive-Setup-x64.msi";
    internal static readonly Version Current = Version.Parse(typeof(App).Assembly.GetName().Version!.ToString(3));
    internal static readonly string Cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSkydive.Win", "Updates");
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = TimeSpan.FromMinutes(3), MaxResponseContentBufferSize = 2_000_000 };

    internal static bool Installed => Registry.GetValue(@"HKEY_CURRENT_USER\Software\OpenSkydive.Win", "InstalledExe", null) is string path &&
        string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    internal static UpdateInfo? Parse(JsonElement release, Version current)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) || version.Build < 0 || version.Revision >= 0 ||
            tag != "v" + version || version <= current) return null;
        var expected = $"https://github.com/{Repo}/releases/download/{tag}/{Package}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != Package) continue;
            var digest = asset.GetProperty("digest").GetString();
            long size = asset.GetProperty("size").GetInt64();
            if (asset.GetProperty("browser_download_url").GetString() != expected || size is <= 0 or > 250_000_000 ||
                digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !digest[7..].All(Uri.IsHexDigit)) throw new InvalidDataException();
            return new(version, new Uri(expected), size, digest[7..]);
        }
        throw new InvalidDataException();
    }

    internal static Task<UpdateInfo?> Latest(CancellationToken ct) => Latest(Current, ct);
    internal static async Task<UpdateInfo?> Latest(Version current, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        request.Headers.UserAgent.ParseAdd("OpenSkydive/" + Current);
        using var res = await Client.SendAsync(request, ct);
        res.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync(ct));
        return Parse(json.RootElement, current);
    }
    internal static bool Verified(Stream file, UpdateInfo info) => file.Length == info.Size &&
        Convert.ToHexString(SHA256.HashData(file)).Equals(info.Hash, StringComparison.OrdinalIgnoreCase);

    internal static async Task<string> Download(UpdateInfo update, string folder, CancellationToken ct, HttpClient? http = null)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"OpenSkydive-{update.Version}.msi");
        if (File.Exists(path))
        {
            using var cached = File.OpenRead(path);
            if (Verified(cached, update)) return path;
        }
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            var uri = update.Url;
            for (int hop = 0; hop < 4; hop++)
            {
                using var res = await (http ?? Client).GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
                if ((int)res.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (res.Headers.Location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } next ||
                        next.UserInfo.Length != 0 || next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                        throw new InvalidDataException();
                    uri = next;
                    continue;
                }
                res.EnsureSuccessStatusCode();
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true))
                {
                    await using var input = await res.Content.ReadAsStreamAsync(ct);
                    var data = new byte[81920];
                    while (true)
                    {
                        int n = await input.ReadAsync(data, ct);
                        if (n == 0) break;
                        if (output.Length + n > update.Size) throw new InvalidDataException();
                        await output.WriteAsync(data.AsMemory(0, n), ct);
                    }
                    output.Position = 0;
                    if (!Verified(output, update)) throw new InvalidDataException();
                }
                File.Move(temp, path, true);
                return path;
            }
            throw new InvalidDataException();
        }
        finally { File.Delete(temp); }
    }
    internal static void Install(string path, UpdateInfo info)
    {
        using var file = File.OpenRead(path);
        if (!Installed || !Verified(file, info)) return;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false };
        foreach (var value in new[] { "/i", path, "/qb", "/norestart", "REBOOT=ReallySuppress" }) start.ArgumentList.Add(value);
        ApiSettings.StripKeys(start);
        Process.Start(start)?.Dispose();
    }
}

public partial class MainWindow
{
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? checking;
    (string Path, UpdateInfo Info)? pendingUpdate;
    const string Pref = @"HKEY_CURRENT_USER\Software\OpenSkydive.Win";
    void InitUpdates()
    {
        VersionText.Text = "v" + ReleaseUpdates.Current;
        if (!ReleaseUpdates.Installed)
        {
            Updates.Visibility = Visibility.Collapsed;
            return;
        }
        AutoUpdate.IsChecked = Registry.GetValue(Pref, "AutoUpdate", 1) is not 0;
        AutoUpdate.Click += (_, _) =>
        {
            try { Registry.SetValue(Pref, "AutoUpdate", AutoUpdate.IsChecked == true ? 1 : 0); }
            catch { VersionText.Text = UiLang.Pick("更新偏好未保存", "Could not save preference"); }
            if (AutoUpdate.IsChecked != true)
            {
                checking?.Cancel();
                pendingUpdate = null;
                UpdateButton.Content = UiLang.Pick("检查更新", "Check for updates");
                VersionText.Text = "v" + ReleaseUpdates.Current;
            }
            else _ = FetchUpdate();
        };
        UpdateButton.Click += (_, _) =>
        {
            if (pendingUpdate != null && !Busy) Close();
            else _ = FetchUpdate();
        };
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            if (pendingUpdate is { } ready)
                try { ReleaseUpdates.Install(ready.Path, ready.Info); } catch { /* Retry on the next launch. */ }
        };
        _ = ScheduleUpdates();
    }
    async Task ScheduleUpdates()
    {
        try
        {
            await Task.Delay(6000, lifetime.Token);
            while (!lifetime.IsCancellationRequested)
            {
                if (AutoUpdate.IsChecked == true && pendingUpdate == null) await FetchUpdate();
                await Task.Delay(TimeSpan.FromHours(6), lifetime.Token);
            }
        }
        catch (OperationCanceledException) { }
    }
    async Task FetchUpdate()
    {
        if (checking != null || pendingUpdate != null) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        checking = request;
        request.CancelAfter(TimeSpan.FromMinutes(5));
        UpdateButton.IsEnabled = false;
        VersionText.Text = UiLang.Pick("正在检查…", "Checking…");
        try
        {
            var info = await ReleaseUpdates.Latest(request.Token);
            if (info == null) { VersionText.Text = "v" + ReleaseUpdates.Current + UiLang.Pick(" · 已是最新", " · Up to date"); return; }
            VersionText.Text = UiLang.Pick("正在下载 v", "Downloading v") + info.Version;
            string path = await Task.Run(() => ReleaseUpdates.Download(info, ReleaseUpdates.Cache, request.Token));
            request.Token.ThrowIfCancellationRequested();
            pendingUpdate = (path, info);
            VersionText.Text = "v" + info.Version + UiLang.Pick(" · 退出后安装", " · Installs on exit");
            UpdateButton.Content = UiLang.Pick("退出并更新", "Quit and update");
        }
        catch { if (AutoUpdate.IsChecked == true || !request.IsCancellationRequested) VersionText.Text = UiLang.Pick("更新检查失败", "Update check failed"); }
        finally { checking = null; UpdateButton.IsEnabled = true; }
    }
}
