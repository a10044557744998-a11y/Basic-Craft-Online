using System.Text.Json.Nodes;
using Bco.Core;

namespace Bco.Cli;

/// <summary>
/// 启动器接入接口（本地 HTTP + JSON）。
///
/// 任何启动器（BCL、PCL 魔改版、Electron 壳、Android 端）只要会说 HTTP 就能接：
///   GET  /v1/health                 探活，拿到版本和引擎状态
///   GET  /v1/status                 当前会话完整状态
///   POST /v1/host                   { mcPort?, nickname? } 创建房间
///   POST /v1/join                   { code, mcPort?, nickname?, localPort? } 加入房间
///   POST /v1/stop                   断开
///   GET  /v1/peers                  房间里有哪些人
///   GET  /v1/code                   预生成一个房间号（还没开会话时预览用）
///
/// 鉴权：除 /v1/health 外都要带 X-BCO-Token（内容在 data/api.token），
/// 且服务只监听 127.0.0.1，外网无法访问。
/// </summary>
public sealed class ApiRouter
{
    private readonly BcoSession _session;
    private readonly BcoSettings _settings;
    private readonly string _token;

    public ApiRouter(BcoSession session, BcoSettings settings, string token)
    {
        _session = session;
        _settings = settings;
        _token = token;
    }

    public async Task HandleAsync(HttpRequestContext ctx)
    {
        var path = ctx.Path.ToLowerInvariant();

        if (path is "/v1/health" or "/health")
        {
            await ctx.WriteJsonAsync(200, new
            {
                ok = true,
                product = "Basic Craft Online",
                apiVersion = "1",
                engineInstalled = BcoPaths.EngineInstalled,
                engineVersion = BcoEngineProcess.ReadEngineVersion(),
                state = _session.Snapshot().State.ToString()
            }).ConfigureAwait(false);
            return;
        }

        if (!CheckToken(ctx))
        {
            await ctx.WriteJsonAsync(401, new { ok = false, error = "缺少或错误的 X-BCO-Token" }).ConfigureAwait(false);
            return;
        }

        try
        {
            switch (path)
            {
                case "/v1/status":
                    await ctx.WriteJsonAsync(200, new { ok = true, status = _session.Snapshot() }).ConfigureAwait(false);
                    return;

                case "/v1/peers":
                {
                    var peers = await _session.PeersAsync().ConfigureAwait(false);
                    await ctx.WriteJsonAsync(200, new { ok = true, peers }).ConfigureAwait(false);
                    return;
                }

                case "/v1/code":
                    await ctx.WriteJsonAsync(200, new
                    {
                        ok = true,
                        code = BcoRoomCode.Generate(_settings.RoomCodeLength),
                        digits = _settings.RoomCodeLength,
                        displayHint = "纯数字房间号，念给朋友听或直接贴过去"
                    }).ConfigureAwait(false);
                    return;

                case "/v1/host" when ctx.Method == "POST":
                {
                    var body = ParseBody(await ctx.BodyAsync().ConfigureAwait(false));
                    var mcPort = body["mcPort"]?.GetValue<int>() ?? _settings.DefaultMcPort;
                    var nickname = body["nickname"]?.GetValue<string>();
                    var status = await _session.HostAsync(mcPort, nickname).ConfigureAwait(false);
                    await ctx.WriteJsonAsync(200, new { ok = true, status }).ConfigureAwait(false);
                    return;
                }

                case "/v1/join" when ctx.Method == "POST":
                {
                    var body = ParseBody(await ctx.BodyAsync().ConfigureAwait(false));
                    var code = body["code"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(code))
                    {
                        await ctx.WriteJsonAsync(400, new { ok = false, error = "缺少 code" }).ConfigureAwait(false);
                        return;
                    }

                    var mcPort = body["mcPort"]?.GetValue<int>() ?? _settings.DefaultMcPort;
                    var nickname = body["nickname"]?.GetValue<string>();
                    var localPort = body["localPort"]?.GetValue<int>();
                    var status = await _session.JoinAsync(code!, mcPort, nickname, localPort).ConfigureAwait(false);
                    await ctx.WriteJsonAsync(200, new { ok = true, status }).ConfigureAwait(false);
                    return;
                }

                case "/v1/stop" when ctx.Method == "POST":
                {
                    var status = await _session.StopAsync().ConfigureAwait(false);
                    await ctx.WriteJsonAsync(200, new { ok = true, status }).ConfigureAwait(false);
                    return;
                }

                default:
                    await ctx.WriteJsonAsync(404, new { ok = false, error = "没有这个接口" }).ConfigureAwait(false);
                    return;
            }
        }
        catch (BcoException ex)
        {
            await ctx.WriteJsonAsync(400, new { ok = false, error = ex.Message }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            BcoLog.Error($"API 处理失败：{ex}");
            await ctx.WriteJsonAsync(500, new { ok = false, error = ex.Message }).ConfigureAwait(false);
        }
    }

    private bool CheckToken(HttpRequestContext ctx)
    {
        if (!_settings.ApiRequireToken)
        {
            return true;
        }
        var provided = ctx.Header("X-BCO-Token") ?? ctx.Query("token");
        return !string.IsNullOrEmpty(provided) &&
               string.Equals(provided, _token, StringComparison.Ordinal);
    }

    private static JsonObject ParseBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return new JsonObject();
        }
        return JsonNode.Parse(body) as JsonObject ?? new JsonObject();
    }
}
