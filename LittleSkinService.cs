using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace CIE;

internal sealed record LittleSkinProfile(string Id, string Name);

internal sealed class SessionExpiredException() : InvalidOperationException("LittleSkin 登录已过期，请重新登录。");

internal sealed class LittleSkinLogin
{
    public string AccessToken { get; init; } = "";
    public string ClientToken { get; init; } = "";
    public LittleSkinProfile? SelectedProfile { get; init; }
    public List<LittleSkinProfile> AvailableProfiles { get; init; } = [];
}

internal static class LittleSkinService
{
    internal const string Server = "https://littleskin.cn/api/yggdrasil";
    private const string AgentFile = "authlib-injector-1.2.8.jar";
    private const string AgentHash = "9c7f4343e6c82034958ffb48c14a2cb0c85928be7283103ce17da00c6d5a7b10";
    private static readonly HttpClient Auth = new(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = new Uri(Server + "/authserver/"), Timeout = TimeSpan.FromSeconds(20) };
    private static readonly HttpClient Downloads = new() { Timeout = TimeSpan.FromSeconds(45) };

    static LittleSkinService()
    {
        Auth.DefaultRequestHeaders.UserAgent.ParseAdd("CIE-Launcher/" + LauncherUpdateService.CurrentVersion.ToString(3));
        Downloads.DefaultRequestHeaders.UserAgent.ParseAdd("CIE-Launcher/" + LauncherUpdateService.CurrentVersion.ToString(3));
    }

    public static async Task<LittleSkinLogin> AuthenticateAsync(string username, string password, CancellationToken ct)
    {
        var clientToken = Guid.NewGuid().ToString("N");
        using var response = await Auth.PostAsJsonAsync("authenticate", new
        {
            agent = new { name = "Minecraft", version = 1 }, username, password, clientToken
        }, ct);
        return await ReadLoginAsync(response, clientToken, ct);
    }

    public static async Task<LittleSkinLogin> SelectProfileAsync(LittleSkinLogin login, LittleSkinProfile profile, CancellationToken ct)
    {
        using var response = await Auth.PostAsJsonAsync("refresh", new
        {
            login.AccessToken, login.ClientToken, selectedProfile = new { profile.Id, profile.Name }
        }, ct);
        var result = await ReadLoginAsync(response, login.ClientToken, ct);
        if (!string.Equals(result.SelectedProfile?.Id, profile.Id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("LittleSkin 未绑定所选角色，请重新登录。");
        return result;
    }

    private static async Task<LittleSkinLogin> ReadLoginAsync(HttpResponseMessage response, string clientToken, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(response.StatusCode switch
            {
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "身份验证失败。请检查 LittleSkin 邮箱或角色名、密码，以及账户的登录限制。",
                HttpStatusCode.TooManyRequests => "LittleSkin 请求过于频繁，请稍后再试。",
                _ => $"LittleSkin 暂时无法完成登录（HTTP {(int)response.StatusCode}）。"
            });
        var login = await response.Content.ReadFromJsonAsync<LittleSkinLogin>(cancellationToken: ct);
        if (login == null || string.IsNullOrWhiteSpace(login.AccessToken) || login.ClientToken != clientToken)
            throw new InvalidDataException("LittleSkin 的登录响应缺少有效会话。");
        var profiles = login.SelectedProfile is {} selected ? new[] { selected } : login.AvailableProfiles?.ToArray() ?? [];
        if (profiles.Length == 0)
            throw new InvalidOperationException("账户中没有角色。请先在 LittleSkin 创建一个游戏角色。");
        if (profiles.Any(p => p == null || !Guid.TryParseExact(p.Id, "N", out _) || string.IsNullOrWhiteSpace(p.Name)))
            throw new InvalidDataException("LittleSkin 返回了无效的角色信息。");
        return login;
    }

    public static async Task ValidateAsync(LittleSkinLogin login, CancellationToken ct)
    {
        using var response = await Auth.PostAsJsonAsync("validate", new { login.AccessToken, login.ClientToken }, ct);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new SessionExpiredException();
        response.EnsureSuccessStatusCode();
    }

    public static async Task<LittleSkinLogin> ResumeAsync(LittleSkinLogin login, CancellationToken ct)
    {
        try
        {
            await ValidateAsync(login, ct);
            return login;
        }
        catch (SessionExpiredException)
        {
            using var response = await Auth.PostAsJsonAsync("refresh", new { login.AccessToken, login.ClientToken }, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw;
            var refreshed = await ReadLoginAsync(response, login.ClientToken, ct);
            if (refreshed.SelectedProfile == null || refreshed.SelectedProfile.Id != login.SelectedProfile?.Id)
                throw new SessionExpiredException();
            return refreshed;
        }
    }

    internal static async Task<string> GetMetadataAsync(CancellationToken ct)
    {
        // Let the launcher handle timeouts instead of blocking the JVM during agent initialization.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var bytes = await Auth.GetByteArrayAsync(Server, timeout.Token);
        using var json = JsonDocument.Parse(bytes);
        if (bytes.Length > 65536 || json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("meta", out _))
            throw new InvalidDataException("LittleSkin 认证服务返回的配置无效。");
        return "-Dauthlibinjector.yggdrasil.prefetched=" + Convert.ToBase64String(bytes);
    }

    public static async Task InvalidateAsync(LittleSkinLogin login)
    {
        using var response = await Auth.PostAsJsonAsync("invalidate", new { login.AccessToken, login.ClientToken });
        response.EnsureSuccessStatusCode();
    }

    public static async Task<string> GetAgentAsync(CancellationToken ct, IProgress<string>? progress = null)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "auth");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, AgentFile);
        if (File.Exists(path) && await HasExpectedHashAsync(path, ct)) return path;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            const string primary = "https://authlib-injector.yushi.moe/artifact/56/" + AgentFile;
            const string mirror = "https://bmclapi2.bangbang93.com/mirrors/authlib-injector/artifact/56/" + AgentFile;
            var sources = DownloadSource.Mode == "bmclapi" ? new[] { mirror, primary } : new[] { primary, mirror };
            Exception? last = null;
            foreach (var url in sources)
            {
                progress?.Report("正在下载 LittleSkin 登录组件 · " + new Uri(url).Host);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                try
                {
                    var bytes = await Downloads.GetByteArrayAsync(url, timeout.Token);
                    if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(AgentHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("登录组件校验失败。");
                    await File.WriteAllBytesAsync(temp, bytes, ct);
                    File.Move(temp, path, true);
                    return path;
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException)
                {
                    ct.ThrowIfCancellationRequested();
                    last = ex;
                }
            }
            throw new IOException("无法下载或校验 LittleSkin 登录组件，请检查网络后重试。", last);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static async Task<bool> HasExpectedHashAsync(string path, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, ct)).Equals(AgentHash, StringComparison.OrdinalIgnoreCase);
    }
}
