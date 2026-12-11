using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HxsyLauncher.Services;

internal sealed record HealthCheckResult(bool IsOnline, int LatencyMs, string StatusText);

internal sealed class ServerAuthException(string message) : Exception(message);

internal sealed partial class ServerAuthClient : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(6),
        MaxResponseContentBufferSize = 16 * 1024,
    };

    [GeneratedRegex(@"\A[0-9a-fA-F]{64}\z")]
    private static partial Regex Hex64Regex();

    [GeneratedRegex(@"\A[A-Za-z0-9_]{1,20}\z")]
    private static partial Regex AccountRegex();

    public static void ValidateCredentials(string account, string password)
    {
        if (!AccountRegex().IsMatch(account))
            throw new ServerAuthException("账号需为 1–20 位英文字母、数字或下划线。");
        if (password.Length is < 8 or > 128 || password.Any(char.IsControl))
            throw new ServerAuthException("密码长度需为 8–128 位，且不能包含控制字符。");
    }

    public async Task<HealthCheckResult> CheckHealthAsync(string host, int authPort, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var url = $"http://{host}:{authPort}/health";
            using var resp = await http.GetAsync(url, ct);
            sw.Stop();
            if (!resp.IsSuccessStatusCode)
                return new(false, (int)sw.ElapsedMilliseconds, $"网关返回 {(int)resp.StatusCode}");
            var doc = await resp.Content.ReadFromJsonAsync<HealthDto>(ct);
            var ready = string.Equals(doc?.Status, "ready", StringComparison.OrdinalIgnoreCase);
            return new(ready, (int)sw.ElapsedMilliseconds, ready ? "服务器在线" : "服务初始化中");
        }
        catch
        {
            return new(false, -1, "服务器离线或无法连接");
        }
    }

    public async Task<bool> RegisterAsync(string host, int authPort, string account, string password, CancellationToken ct)
    {
        var result = await PostAsync(host, authPort, "api/accounts/register", account, password, ct);
        if (result.Status != "registered") throw MapError(result.Status);
        return result.ExistingAccount;
    }

    public async Task<string> LoginAsync(string host, int authPort, string account, string password, CancellationToken ct)
    {
        var result = await PostAsync(host, authPort, "api/accounts/login", account, password, ct);
        if (result.Status != "authenticated") throw MapError(result.Status);
        if (result.Token is null || !Hex64Regex().IsMatch(result.Token) || result.ExpiresUtc <= DateTimeOffset.UtcNow)
            throw new ServerAuthException("服务器返回的登录票据无效或已过期，请重试。");
        return result.Token;
    }

    private async Task<ApiDto> PostAsync(string host, int authPort, string path, string account, string password, CancellationToken ct)
    {
        var uri = $"http://{host}:{authPort}/{path}";
        try
        {
            using var resp = await http.PostAsJsonAsync(uri, new { account, password }, ct);
            var dto = await resp.Content.ReadFromJsonAsync<ApiDto>(ct)
                ?? throw new ServerAuthException("登录服务返回了空响应。");
            if (!resp.IsSuccessStatusCode) throw MapError(dto.Status);
            return dto;
        }
        catch (ServerAuthException) { throw; }
        catch (HttpRequestException)
        {
            throw new ServerAuthException("无法连接登录服务器，请检查网络或服务器状态。");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ServerAuthException("连接服务器超时，请稍后重试。");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new ServerAuthException("服务器响应格式异常，请确认目标端口是否为幻想神域网关。");
        }
    }

    private static ServerAuthException MapError(string? status) => new(status switch
    {
        "invalid_account" => "账号格式无效（需 1–20 位字母、数字或下划线）。",
        "invalid_password" => "密码格式无效（需 8–128 位非控制字符）。",
        "duplicate_account" => "该启源账号已被注册，请直接切换登录。",
        "invalid_credentials" => "账号或密码错误，请重新核对。",
        "password_not_set" => "该旧账号尚未设置密码，请使用同名账号注册以保留原角色。",
        "unavailable" => "网关暂时未就绪，请稍后重试。",
        "busy" => "当前登录请求较多，请稍后重试。",
        _ => $"服务器拒绝了请求（{status ?? "unknown"}）。",
    });

    public void Dispose() => http.Dispose();

    private sealed record HealthDto(string? Status, string? Role);
    private sealed record ApiDto(string? Status, bool ExistingAccount = false, string? Token = null, DateTimeOffset ExpiresUtc = default);
}
