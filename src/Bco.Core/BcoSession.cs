using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bco.Core;

/// <summary>
/// BCO 会话：一个进程同一时刻只维持一个房间（进入另一个房间会先断旧的）。
/// 上层（CLI / 启动器 API）只管调用 Host/Join/Stop，不直接碰引擎。
/// </summary>
public sealed class BcoSession : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly BcoSettings _settings;
    private BcoEngineProcess? _engine;
    private BcoStatus _status = new();

    public BcoSession(BcoSettings? settings = null)
    {
        _settings = settings ?? BcoSettings.Load();
    }

    public BcoSettings Settings => _settings;

    public BcoStatus Snapshot() => _status;

    public async Task<BcoStatus> HostAsync(int? mcPort = null, string? nickname = null, CancellationToken ct = default)
    {
        var code = BcoRoomCode.Generate(_settings.RoomCodeLength);
        return await StartAsync(BcoRole.Host, code, mcPort ?? _settings.DefaultMcPort, nickname, null, ct)
            .ConfigureAwait(false);
    }

    public async Task<BcoStatus> JoinAsync(
        string roomCode,
        int? mcPort = null,
        string? nickname = null,
        int? localPort = null,
        CancellationToken ct = default)
    {
        var code = BcoRoomCode.Normalize(roomCode);
        return await StartAsync(BcoRole.Join, code, mcPort ?? _settings.DefaultMcPort, nickname, localPort, ct)
            .ConfigureAwait(false);
    }

    private async Task<BcoStatus> StartAsync(
        BcoRole role,
        string code,
        int mcPort,
        string? nickname,
        int? localPort,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (mcPort is < 1 or > 65535)
            {
                throw new BcoException($"游戏端口 {mcPort} 非法");
            }

            // 已有会话先收掉，保证一个 BCO 进程只有一个房间
            await StopInternalAsync().ConfigureAwait(false);

            var name = string.IsNullOrWhiteSpace(nickname) ? _settings.NicknameOrSystem : nickname.Trim();
            var rpcPort = PortFinder.FindFree();
            var local = 0;
            if (role == BcoRole.Join)
            {
                // 优先占 25565：这样玩家在游戏里直接连 127.0.0.1 就行；
                // 本机自己开着服务器占用了，就退到随机空闲端口。
                local = localPort ?? (PortFinder.IsFree(mcPort) ? mcPort : PortFinder.FindFree());
            }

            var args = BcoEngineArgs.Build(
                _settings, role, code, name, mcPort, local, rpcPort,
                PortFinder.FindFreeBasePort(_settings.ListenPortBase), BcoMachineId.Value);

            _status = new BcoStatus
            {
                State = BcoState.Starting,
                Role = role,
                RoomCode = code,
                NetworkName = BcoRoomCode.ToNetworkName(code, _settings),
                Nickname = name,
                McPort = mcPort,
                RpcPort = rpcPort,
                HostEndpoint = role == BcoRole.Host ? $"{_settings.HostVirtualIp}:{mcPort}" : null,
                LocalEndpoint = role == BcoRole.Join ? $"127.0.0.1:{local}" : null,
                EngineVersion = BcoEngineProcess.ReadEngineVersion(),
                StartedAt = DateTimeOffset.Now
            };

            BcoLog.Info(role == BcoRole.Host
                ? $"创建房间 {BcoRoomCode.ToDisplay(code)}，游戏端口 {mcPort}"
                : $"加入房间 {BcoRoomCode.ToDisplay(code)}，本地映射 {local} -> {_settings.HostVirtualIp}:{mcPort}");

            try
            {
                _engine = BcoEngineProcess.Start(args, rpcPort);
                _status.EnginePid = _engine.Pid;
                Persist();

                await _engine.WaitReadyAsync(TimeSpan.FromSeconds(_settings.ReadyTimeoutSeconds), ct)
                    .ConfigureAwait(false);

                _status.State = BcoState.Online;
                Persist();
                BcoLog.Info(_status.Summary);
            }
            catch (Exception ex)
            {
                _status.State = BcoState.Failed;
                _status.Error = ex is BcoException ? ex.Message : $"启动联机失败：{ex.Message}";
                BcoLog.Error(_status.Error);
                try { _engine?.Dispose(); } catch { }
                _engine = null;
                Persist();
                if (ex is BcoException) throw;
                throw new BcoException(_status.Error, ex);
            }

            return _status;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BcoStatus> StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopInternalAsync().ConfigureAwait(false);
            return _status;
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task StopInternalAsync()
    {
        if (_engine is null)
        {
            if (_status.State is BcoState.Online or BcoState.Starting or BcoState.Failed)
            {
                _status.State = BcoState.Stopped;
                Persist();
            }
            return Task.CompletedTask;
        }

        _status.State = BcoState.Stopping;
        try
        {
            _engine.Dispose();
        }
        finally
        {
            _engine = null;
            _status.State = BcoState.Stopped;
            _status.EnginePid = 0;
            Persist();
            BcoLog.Info("已断开设联机");
        }

        return Task.CompletedTask;
    }

    /// <summary>查房间里都有谁（走引擎 CLI 的 JSON 输出）。</summary>
    public Task<IReadOnlyList<BcoPeer>> PeersAsync(CancellationToken ct = default)
    {
        if (_status.State != BcoState.Online || _status.RpcPort == 0)
        {
            return Task.FromResult<IReadOnlyList<BcoPeer>>([]);
        }

        return BcoPeerQuery.QueryAsync(_status.RpcPort, ct);
    }

    public void Persist()
    {
        try
        {
            var payload = new JsonObject
            {
                ["state"] = _status.State.ToString(),
                ["role"] = _status.Role.ToString(),
                ["roomCode"] = _status.RoomCode,
                ["networkName"] = _status.NetworkName,
                ["nickname"] = _status.Nickname,
                ["mcPort"] = _status.McPort,
                ["hostEndpoint"] = _status.HostEndpoint,
                ["localEndpoint"] = _status.LocalEndpoint,
                ["enginePid"] = _status.EnginePid,
                ["rpcPort"] = _status.RpcPort,
                ["startedAt"] = _status.StartedAt?.ToString("O"),
                ["error"] = _status.Error,
                ["engineVersion"] = _status.EngineVersion
            };
            File.WriteAllText(BcoPaths.SessionFile, payload.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            BcoLog.Debug($"写会话状态失败：{ex.Message}");
        }
    }

    /// <summary>跨进程读上一个会话（bco status 用）。</summary>
    public static JsonObject? ReadPersisted()
    {
        try
        {
            if (!File.Exists(BcoPaths.SessionFile)) return null;
            return JsonNode.Parse(File.ReadAllText(BcoPaths.SessionFile)) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>跨进程停掉上一个会话（bco stop 用）。</summary>
    public static bool KillPersisted()
    {
        var persisted = ReadPersisted();
        if (persisted is null) return false;

        var pid = persisted["enginePid"]?.GetValue<int>() ?? 0;
        var killed = false;
        if (pid > 0)
        {
            try
            {
                var p = Process.GetProcessById(pid);
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
                killed = true;
            }
            catch
            {
                // 进程早没了
            }
        }

        try { File.Delete(BcoPaths.SessionFile); } catch { }
        return killed;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}

internal static class PortFinder
{
    public static bool IsFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static int FindFree()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public static bool IsFreeUdp(int port)
    {
        try
        {
            using var client = new UdpClient(new IPEndPoint(IPAddress.Any, port));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 找一个 base 端口，使 base ~ base+3 这段在 TCP 和 UDP 上都空闲。
    /// 引擎会在这 4 个端口上依次开 tcp / udp / wg / quic 监听。
    /// </summary>
    public static int FindFreeBasePort(int preferredBase)
    {
        const int span = 4;

        bool SegmentFree(int basePort)
        {
            if (basePort < 1024 || basePort + span >= 65535)
            {
                return false;
            }

            for (var p = basePort; p < basePort + span; p++)
            {
                if (!IsFree(p) || !IsFreeUdp(p))
                {
                    return false;
                }
            }
            return true;
        }

        if (preferredBase > 0 && SegmentFree(preferredBase))
        {
            return preferredBase;
        }

        var start = preferredBase > 0 ? preferredBase : 12010;
        for (var candidate = start; candidate < 64000; candidate += 10)
        {
            if (SegmentFree(candidate))
            {
                return candidate;
            }
        }

        throw new BcoException("本机找不到可用的引擎监听端口段，请检查是不是被防火墙或安全软件占满了");
    }
}

internal static class BcoMachineId
{
    private static string? _cached;

    public static string Value => _cached ??= Load();

    private static string Load()
    {
        try
        {
            if (File.Exists(BcoPaths.MachineIdFile))
            {
                var existing = File.ReadAllText(BcoPaths.MachineIdFile).Trim();
                if (existing.Length >= 8)
                {
                    return existing;
                }
            }
        }
        catch
        {
            // 生成新的
        }

        var id = Guid.NewGuid().ToString("N");
        try { File.WriteAllText(BcoPaths.MachineIdFile, id); } catch { }
        return id;
    }
}
