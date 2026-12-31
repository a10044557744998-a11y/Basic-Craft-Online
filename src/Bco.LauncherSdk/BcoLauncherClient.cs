using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bco.Core;

namespace Bco.LauncherSdk;

/// <summary>
/// 启动器接入 BCO 的官方客户端。BCL 里加一句 ProjectReference 就能用，
/// 也可以照 docs/启动器接入.md 自己发 HTTP 请求。
///
/// 用法（BCL 示例）：
/// <code>
/// var bco = BcoLauncherClient.FromEndpointFile();
/// await bco.HostAsync(mcPort: 25565, nickname: "青青");
/// // bco.Current.RoomDisplay 就是发给朋友的那串号
/// </code>
/// </summary>
public sealed class BcoLauncherClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly HttpClient _http;
    public string BaseUrl { get; }
    public string? Token { get; }

    /// <summary>最近一次拿到的状态，UI 可直接绑定。</summary>
    public BcoStatus? Current { get; private set; }

    public BcoLauncherClient(string baseUrl, string? token = null)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        Token = token;
        _http = new HttpClient { BaseAddress = new Uri(BaseUrl + "/"), Timeout = TimeSpan.FromSeconds(90) };
        if (!string.IsNullOrEmpty(token))
        {
            _http.DefaultRequestHeaders.Add("X-BCO-Token", token);
        }
    }

    /// <summary>
    /// 从 data/api.endpoint 发现正在运行的 BCO 服务。
    /// 找不到就抛 BcoException，调用方可以据此提示"请先启动 BCO 服务"。
    /// </summary>
    public static BcoLauncherClient FromEndpointFile(string? path = null)
    {
        path ??= BcoPaths.ApiEndpointFile;
        if (!File.Exists(path))
        {
            throw new BcoException("没有找到 BCO 接口服务。请先运行 bco serve，或在启动器里启动 BCO 后端。");
        }

        var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                   ?? throw new BcoException("BCO 接口描述文件损坏，请重新启动 bco serve。");

        var url = node["url"]?.GetValue<string>()
                  ?? throw new BcoException("BCO 接口描述文件里没有 url。");
        var token = node["token"]?.GetValue<string>();
        return new BcoLauncherClient(url, token);
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync("v1/health", ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public Task<BcoStatus> StatusAsync(CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, "v1/status", null, ct);

    public Task<BcoStatus> HostAsync(int? mcPort = null, string? nickname = null, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "v1/host", new { mcPort, nickname }, ct);

    public Task<BcoStatus> JoinAsync(string roomCode, int? mcPort = null, string? nickname = null,
        int? localPort = null, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "v1/join", new { code = roomCode, mcPort, nickname, localPort }, ct);

    public Task<BcoStatus> StopAsync(CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "v1/stop", new { }, ct);

    public async Task<IReadOnlyList<BcoPeer>> PeersAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync("v1/peers", ct).ConfigureAwait(false);
        await EnsureOkAsync(resp, ct).ConfigureAwait(false);
        var payload = await resp.Content.ReadFromJsonAsync<PeersEnvelope>(JsonOptions, ct).ConfigureAwait(false);
        return payload?.Peers ?? [];
    }

    /// <summary>预生成房间号（还没开会话时给 UI 展示用，等于"换个号"）。</summary>
    public async Task<string> NewRoomCodeAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync("v1/code", ct).ConfigureAwait(false);
        await EnsureOkAsync(resp, ct).ConfigureAwait(false);
        var payload = await resp.Content.ReadFromJsonAsync<CodeEnvelope>(JsonOptions, ct).ConfigureAwait(false);
        return payload?.Code ?? "";
    }

    private async Task<BcoStatus> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        using var resp = await _http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureOkAsync(resp, ct).ConfigureAwait(false);

        var envelope = await resp.Content.ReadFromJsonAsync<StatusEnvelope>(JsonOptions, ct).ConfigureAwait(false);
        if (envelope?.Status is null)
        {
            throw new BcoException("BCO 接口返回了空状态");
        }

        Current = envelope.Status;
        return envelope.Status;
    }

    private static async Task EnsureOkAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode)
        {
            return;
        }

        string? error = null;
        try
        {
            var payload = await resp.Content.ReadFromJsonAsync<ErrorEnvelope>(JsonOptions, ct).ConfigureAwait(false);
            error = payload?.Error;
        }
        catch
        {
            // 响应体不是 JSON 就算了
        }

        throw new BcoException(error ?? $"BCO 接口返回 {(int)resp.StatusCode}");
    }

    public void Dispose() => _http.Dispose();

    private sealed class StatusEnvelope
    {
        public BcoStatus? Status { get; set; }
    }

    private sealed class PeersEnvelope
    {
        public List<BcoPeer>? Peers { get; set; }
    }

    private sealed class CodeEnvelope
    {
        public string? Code { get; set; }
    }

    private sealed class ErrorEnvelope
    {
        public string? Error { get; set; }
    }
}

