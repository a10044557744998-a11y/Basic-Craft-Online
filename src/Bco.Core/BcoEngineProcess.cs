using System.Diagnostics;
using System.Text;

namespace Bco.Core;

/// <summary>
/// 引擎进程托管。只做三件事：拉起、把 stdout/stderr 落盘、退出时能干净收尾。
/// 不做自动重连（会话层负责），也不改引擎内部状态。
/// </summary>
public sealed class BcoEngineProcess : IDisposable
{
    private readonly Process _process;
    private readonly StreamWriter? _log;
    private readonly object _logGate = new();

    public int Pid => _process.Id;
    public int RpcPort { get; }
    public bool HasExited
    {
        get
        {
            try { return _process.HasExited; }
            catch { return true; }
        }
    }
    public int? ExitCode
    {
        get
        {
            try { return _process.HasExited ? _process.ExitCode : null; }
            catch { return null; }
        }
    }

    private BcoEngineProcess(Process process, int rpcPort, StreamWriter? log)
    {
        _process = process;
        RpcPort = rpcPort;
        _log = log;
        _process.EnableRaisingEvents = true;
        _process.Exited += (_, _) =>
        {
            BcoLog.Warn($"引擎进程已退出，退出码 {ExitCode?.ToString() ?? "?"}");
            log?.Flush();
        };
    }

    public static string? ReadEngineVersion()
    {
        if (!File.Exists(BcoPaths.CoreExe))
        {
            return null;
        }

        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = BcoPaths.CoreExe,
                Arguments = "--version",
                WorkingDirectory = BcoPaths.EngineDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p is null) return null;
            var text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
            return string.IsNullOrWhiteSpace(line) ? null : line;
        }
        catch (Exception ex)
        {
            BcoLog.Warn($"读取引擎版本失败：{ex.Message}");
            return null;
        }
    }

    public static BcoEngineProcess Start(IReadOnlyList<string> args, int rpcPort)
    {
        if (!File.Exists(BcoPaths.CoreExe))
        {
            throw new BcoException(
                $"找不到联机引擎：{BcoPaths.CoreExe}。请先运行 scripts/fetch-engine.ps1 下载，或把引擎放到 engine/{BcoPaths.Rid}/ 下。");
        }

        var logPath = Path.Combine(BcoPaths.LogsDir, $"engine-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        var log = new StreamWriter(logPath, append: true, Encoding.UTF8) { AutoFlush = true };

        var psi = new ProcessStartInfo
        {
            FileName = BcoPaths.CoreExe,
            WorkingDirectory = BcoPaths.EngineDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        BcoLog.Info($"启动引擎：{BcoPaths.CoreExe}");
        BcoLog.Debug($"引擎参数：{BcoEngineArgs.Describe(args)}");

        var process = new Process { StartInfo = psi };
        var handle = new BcoEngineProcess(process, rpcPort, log);
        process.OutputDataReceived += (_, e) => handle.Append(e.Data, "OUT");
        process.ErrorDataReceived += (_, e) => handle.Append(e.Data, "ERR");

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        BcoLog.Info($"引擎已启动 PID={process.Id}，RPC=127.0.0.1:{rpcPort}，日志={logPath}");
        return handle;
    }

    private void Append(string? data, string channel)
    {
        if (string.IsNullOrEmpty(data))
        {
            return;
        }

        lock (_logGate)
        {
            try
            {
                _log?.WriteLine($"[{channel}] {data}");
            }
            catch
            {
                // ignore
            }
        }

        // 引擎的 warn/err 级日志同步映射到 BCO 日志，方便统一看
        if (data.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase))
        {
            BcoLog.Error("engine: " + data);
        }
        else if (data.Contains("[WARN]", StringComparison.OrdinalIgnoreCase))
        {
            BcoLog.Warn("engine: " + data);
        }
        else
        {
            BcoLog.Debug("engine: " + data);
        }
    }

    /// <summary>轮询到 RPC 端口可连，视为引擎就绪。</summary>
    public async Task WaitReadyAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            if (HasExited)
            {
                throw new BcoException(
                    $"联机引擎启动后立即退出（退出码 {ExitCode?.ToString() ?? "?"}）。常见原因：端口被占用、网络名非法。详见日志：{BcoLog.LogFilePath}");
            }

            if (await CanConnectAsync(RpcPort, ct).ConfigureAwait(false))
            {
                // RPC 端口通了之后再多等一会儿，让 P2P 监听器真正起来
                await Task.Delay(600, ct).ConfigureAwait(false);
                return;
            }

            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        throw new BcoException($"等待联机引擎就绪超时（{timeout.TotalSeconds:0}s）。");
    }

    private static async Task<bool> CanConnectAsync(int port, CancellationToken ct)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(400);
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            if (!HasExited)
            {
                BcoLog.Info($"停止引擎 PID={Pid}");
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(3000);
            }
        }
        catch (Exception ex)
        {
            BcoLog.Warn($"停止引擎时出错：{ex.Message}");
        }
        finally
        {
            try { _log?.Flush(); _log?.Dispose(); } catch { }
            try { _process.Dispose(); } catch { }
        }
    }
}
