using System.Net;
using System.Text;

namespace Bco.Cli;

/// <summary>
/// 极简 HTTP/1.1 服务端（只跑在 127.0.0.1 上给启动器用）。
/// 不引 ASP.NET Core：一是零依赖、二是单文件发布后启动只要几十毫秒。
/// </summary>
public sealed class MiniHttpServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Func<HttpRequestContext, Task> _handler;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public string Prefix { get; }
    public int Port { get; }

    public MiniHttpServer(int port, Func<HttpRequestContext, Task> handler)
    {
        Port = port;
        Prefix = $"http://127.0.0.1:{port}/";
        _handler = handler;
        _listener.Prefixes.Add(Prefix);
    }

    public void Start()
    {
        _listener.Start();
        _loop = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext? context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception) when (_cts.IsCancellationRequested)
            {
                return;
            }
            catch (HttpListenerException)
            {
                continue;
            }

            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var ctx = new HttpRequestContext(context);
        try
        {
            await _handler(ctx).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await ctx.WriteJsonAsync(500, new { ok = false, error = ex.Message }).ConfigureAwait(false);
            }
            catch
            {
                // 连错误都写不出去就放弃
            }
        }
        finally
        {
            try { context.Response.Close(); } catch { }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        _cts.Dispose();
    }
}

public sealed class HttpRequestContext
{
    private readonly HttpListenerContext _context;
    private byte[]? _body;

    public HttpRequestContext(HttpListenerContext context) => _context = context;

    public string Method => _context.Request.HttpMethod;
    public string Path => _context.Request.Url?.AbsolutePath?.TrimEnd('/') is { Length: > 0 } p ? p : "/";

    public string? Query(string name) => _context.Request.QueryString[name];

    public string? Header(string name) => _context.Request.Headers[name];

    public async Task<string> BodyAsync()
    {
        if (_body is not null)
        {
            return Encoding.UTF8.GetString(_body);
        }

        using var ms = new MemoryStream();
        await _context.Request.InputStream.CopyToAsync(ms).ConfigureAwait(false);
        _body = ms.ToArray();
        return Encoding.UTF8.GetString(_body);
    }

    public Task WriteJsonAsync(int status, object payload) =>
        WriteAsync(status, System.Text.Json.JsonSerializer.Serialize(payload, Json.Options), "application/json; charset=utf-8");

    public async Task WriteAsync(int status, string body, string contentType = "text/plain; charset=utf-8")
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        _context.Response.StatusCode = status;
        _context.Response.ContentType = contentType;
        _context.Response.ContentLength64 = bytes.Length;
        _context.Response.Headers["Cache-Control"] = "no-store";
        await _context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        await _context.Response.OutputStream.FlushAsync().ConfigureAwait(false);
    }
}

internal static class Json
{
    public static readonly System.Text.Json.JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Serialize(object payload) => System.Text.Json.JsonSerializer.Serialize(payload, Options);
}
