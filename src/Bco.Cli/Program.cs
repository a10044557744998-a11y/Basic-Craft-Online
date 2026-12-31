using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Bco.Core;

namespace Bco.Cli;

public static class Program
{
    private const string Brand = "Basic Craft Online";
    private const string BrandCn = "青青联机";
    private const string Version = "1.0.0";

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var json = args.Contains("--json");

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }

        if (args[0] is "version" or "--version" or "-v")
        {
            Console.WriteLine($"{Brand} ({BrandCn}) {Version}");
            Console.WriteLine($"引擎：{BcoEngineProcess.ReadEngineVersion() ?? "未安装"}");
            Console.WriteLine($"平台：{BcoPaths.Rid}");
            return 0;
        }

        try
        {
            var settings = BcoSettings.Load();

            switch (args[0])
            {
                case "engine":
                    return Engine(args);

                case "code":
                    Console.WriteLine(BcoRoomCode.ToDisplay(BcoRoomCode.Generate(settings.RoomCodeLength)));
                    return 0;

                case "host":
                    return await RunSessionAsync(settings, BcoRole.Host, args, json).ConfigureAwait(false);

                case "join":
                    return await RunSessionAsync(settings, BcoRole.Join, args, json).ConfigureAwait(false);

                case "stop":
                    return Stop();

                case "status":
                    return Status(json);

                case "peers":
                    return await PeersAsync(settings, json).ConfigureAwait(false);

                case "serve":
                    return await ServeAsync(settings, args).ConfigureAwait(false);

                case "relay":
                    return await RelayAsync(settings, args).ConfigureAwait(false);

                case "doctor":
                    return await DoctorAsync(settings).ConfigureAwait(false);

                default:
                    Console.Error.WriteLine($"不认识的命令：{args[0]}");
                    PrintHelp();
                    return 2;
            }
        }
        catch (BcoException ex)
        {
            Console.Error.WriteLine($"× {ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"× 出错了：{ex.Message}");
            BcoLog.Error(ex.ToString());
            return 1;
        }
    }

    private static void PrintBanner()
    {
        Console.WriteLine($"{Brand} · {BrandCn}  v{Version}");
        Console.WriteLine();
    }

    private static void PrintHelp()
    {
        PrintBanner();
        Console.WriteLine("""
用法：
  bco host    [--mc-port 25565] [--name 昵称] [--json]   创建房间（本机当房主）
  bco join    <房间号> [--mc-port 25565] [--name 昵称]    加入别人的房间（房间号是纯数字）
  bco stop                                              断开当前联机
  bco status  [--json]                                  看当前状态
  bco peers   [--json]                                  看房间里都有谁
  bco serve   [--api-port 47620]                        启动启动器接口服务
  bco relay   [--port 11010] [--name 接入点名字]         本机当 BCO 接入点（自建集合点）
  bco doctor                                            自检（引擎/端口/中继）
  bco code                                              随机生成一个房间号
  bco engine  [--info|--install]                        引擎信息 / 下载引擎
  bco version                                           版本信息

典型流程：
  房主：bco host
        → 把输出的 10 位数字房间号（如 12345 67890）发给朋友
  朋友：bco join 1234567890
        → 游戏里连 127.0.0.1:25565

全程不需要管理员权限，不装虚拟网卡驱动。
""");
    }

    private static int Engine(string[] args)
    {
        if (args.Contains("--install"))
        {
            Console.WriteLine("引擎下载请运行：scripts/fetch-engine.ps1");
            Console.WriteLine($"（也可以手动把 EasyTier 解压到 {BcoPaths.EngineDir}）");
            return 0;
        }

        Console.WriteLine($"引擎目录：{BcoPaths.EngineDir}");
        Console.WriteLine($"已安装  ：{(BcoPaths.EngineInstalled ? "是" : "否")}");
        Console.WriteLine($"版本    ：{BcoEngineProcess.ReadEngineVersion() ?? "未安装"}");
        return BcoPaths.EngineInstalled ? 0 : 1;
    }

    private static async Task<int> RunSessionAsync(BcoSettings settings, BcoRole role, string[] args, bool json)
    {
        var mcPort = ParseInt(args, "--mc-port") ?? settings.DefaultMcPort;
        var nickname = ParseString(args, "--name");
        var code = "";
        int? localPort = null;

        if (role == BcoRole.Join)
        {
            // 房间号是纯数字，不能靠"看起来不像数字"来区分它和选项值，
            // 必须按"跳过所有选项及其取值"的方式取第一个空位参数。
            var positional = FirstPositional(args);
            if (string.IsNullOrWhiteSpace(positional))
            {
                Console.Error.WriteLine("× 缺少房间号。用法：bco join 1234567890");
                return 2;
            }
            code = BcoRoomCode.Normalize(positional);
            localPort = ParseInt(args, "--local-port");
        }

        if (!json)
        {
            PrintBanner();
        }

        await using var session = new BcoSession(settings);

        var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var status = role == BcoRole.Host
            ? await session.HostAsync(mcPort, nickname, cts.Token).ConfigureAwait(false)
            : await session.JoinAsync(code, mcPort, nickname, localPort, cts.Token).ConfigureAwait(false);

        if (json)
        {
            Console.WriteLine(Json.Serialize(status));
        }
        else
        {
            PrintStatus(status, detailed: true);
            Console.WriteLine();
            Console.WriteLine("按 Ctrl+C 断开联机…");
        }

        // 保活：引擎意外退出就收尾，让上层能感知
        while (!cts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (session.Snapshot().State is BcoState.Failed or BcoState.Stopped)
            {
                break;
            }
        }

        await session.StopAsync().ConfigureAwait(false);
        if (!json)
        {
            Console.WriteLine("已断开。");
        }
        return 0;
    }

    private static void PrintStatus(BcoStatus status, bool detailed)
    {
        var icon = status.State switch
        {
            BcoState.Online => "√",
            BcoState.Failed => "×",
            BcoState.Starting => "…",
            _ => "·"
        };
        Console.WriteLine($"{icon} {status.Summary}");

        if (!detailed || status.RoomCode is null)
        {
            return;
        }

        Console.WriteLine($"   房间号   {status.RoomDisplay}   ← 纯数字，直接念或贴给朋友");
        Console.WriteLine($"   游戏端口 {status.McPort}");
        if (status.Role == BcoRole.Host)
        {
            Console.WriteLine($"   房主地址 虚拟网内 {status.HostEndpoint}");
        }
        else
        {
            Console.WriteLine($"   玩家入口 游戏里连接 {status.LocalEndpoint}");
        }
        Console.WriteLine($"   网络名   {status.NetworkName}");
        Console.WriteLine($"   引擎     PID {status.EnginePid} · RPC 127.0.0.1:{status.RpcPort} · {status.EngineVersion}");
        if (!string.IsNullOrEmpty(status.Error))
        {
            Console.WriteLine($"   错误     {status.Error}");
        }
    }

    private static int Stop()
    {
        var killed = BcoSession.KillPersisted();
        Console.WriteLine(killed ? "√ 已断开设联机" : "· 当前没有在联机的会话");
        return 0;
    }

    private static int Status(bool json)
    {
        var persisted = BcoSession.ReadPersisted();
        if (persisted is null)
        {
            if (json)
            {
                Console.WriteLine(Json.Serialize(new BcoStatus()));
            }
            else
            {
                Console.WriteLine("· 未联机");
            }
            return 0;
        }

        var pid = persisted["enginePid"]?.GetValue<int>() ?? 0;
        var alive = false;
        if (pid > 0)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                alive = !p.HasExited;
            }
            catch
            {
                alive = false;
            }
        }

        var status = new BcoStatus
        {
            State = alive
                ? (Enum.TryParse<BcoState>(persisted["state"]?.GetValue<string>(), out var s) ? s : BcoState.Online)
                : BcoState.Stopped,
            Role = Enum.TryParse<BcoRole>(persisted["role"]?.GetValue<string>(), out var r) ? r : BcoRole.None,
            RoomCode = persisted["roomCode"]?.GetValue<string>(),
            NetworkName = persisted["networkName"]?.GetValue<string>(),
            Nickname = persisted["nickname"]?.GetValue<string>() ?? "",
            McPort = persisted["mcPort"]?.GetValue<int>() ?? 0,
            HostEndpoint = persisted["hostEndpoint"]?.GetValue<string>(),
            LocalEndpoint = persisted["localEndpoint"]?.GetValue<string>(),
            EnginePid = alive ? pid : 0,
            RpcPort = persisted["rpcPort"]?.GetValue<int>() ?? 0,
            Error = persisted["error"]?.GetValue<string>(),
            EngineVersion = persisted["engineVersion"]?.GetValue<string>(),
            StartedAt = DateTimeOffset.TryParse(persisted["startedAt"]?.GetValue<string>(), out var started)
                ? started
                : null
        };

        if (json)
        {
            Console.WriteLine(Json.Serialize(status));
        }
        else
        {
            PrintStatus(status, detailed: status.State == BcoState.Online);
        }
        return 0;
    }

    private static async Task<int> PeersAsync(BcoSettings settings, bool json)
    {
        var persisted = BcoSession.ReadPersisted();
        var rpcPort = persisted?["rpcPort"]?.GetValue<int>() ?? 0;
        if (rpcPort == 0)
        {
            Console.WriteLine("· 当前没有在联机的会话");
            return 0;
        }

        var peers = await BcoPeerQuery.QueryAsync(rpcPort).ConfigureAwait(false);

        if (json)
        {
            Console.WriteLine(Json.Serialize(new { ok = true, peers }));
            return 0;
        }

        if (peers.Count == 0)
        {
            Console.WriteLine("· 房间里暂时只有你自己");
            return 0;
        }

        Console.WriteLine($"房间里共 {peers.Count} 个远端节点：");
        foreach (var p in peers)
        {
            var latency = p.LatencyMs is { } l ? $"{l:0.0}ms" : "";
            Console.WriteLine($"  · {p.Hostname ?? "?"}  {p.Ip ?? "-"}  {p.Protocol ?? ""}  {latency}");
        }
        GC.KeepAlive(settings);
        return 0;
    }

    private static async Task<int> ServeAsync(BcoSettings settings, string[] args)
    {
        var port = ParseInt(args, "--api-port") ?? settings.ApiPort;
        var token = LoadOrCreateToken();

        PrintBanner();
        var session = new BcoSession(settings);
        var router = new ApiRouter(session, settings, token);

        MiniHttpServer server;
        try
        {
            server = new MiniHttpServer(port, router.HandleAsync);
            server.Start();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"× 接口端口 {port} 起不来：{ex.Message}");
            Console.Error.WriteLine("  可能已经有一个 BCO 接口服务在跑了，或端口被别的程序占用。");
            return 1;
        }

        var endpoint = new System.Text.Json.Nodes.JsonObject
        {
            ["url"] = $"http://127.0.0.1:{port}",
            ["token"] = settings.ApiRequireToken ? token : "",
            ["apiVersion"] = "1",
            ["product"] = Brand,
            ["pid"] = Environment.ProcessId
        };
        File.WriteAllText(BcoPaths.ApiEndpointFile,
            endpoint.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        Console.WriteLine($"√ 启动器接口已就绪：http://127.0.0.1:{port}");
        Console.WriteLine($"  鉴权头：X-BCO-Token: {(settings.ApiRequireToken ? token : "（已关闭鉴权）")}");
        Console.WriteLine("  接口说明：docs/启动器接入.md");
        Console.WriteLine();
        Console.WriteLine("按 Ctrl+C 关闭接口服务…");

        var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常退出
        }

        await session.StopAsync().ConfigureAwait(false);
        server.Dispose();
        try { File.Delete(BcoPaths.ApiEndpointFile); } catch { }
        Console.WriteLine("接口服务已关闭。");
        return 0;
    }

    private static string LoadOrCreateToken()
    {
        try
        {
            if (File.Exists(BcoPaths.ApiTokenFile))
            {
                var existing = File.ReadAllText(BcoPaths.ApiTokenFile).Trim();
                if (existing.Length >= 16)
                {
                    return existing;
                }
            }
        }
        catch
        {
            // 生成新的
        }

        var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        File.WriteAllText(BcoPaths.ApiTokenFile, token);
        return token;
    }

    private static async Task<int> RelayAsync(BcoSettings settings, string[] args)
    {
        var port = ParseInt(args, "--port") ?? 11010;
        var nickname = ParseString(args, "--name") ?? "接入点";

        PrintBanner();
        using var relay = BcoRelayHost.Start(port, nickname, settings);

        Console.WriteLine($"√ 接入点已启动：0.0.0.0:{port}（TCP + UDP 同时监听）");
        Console.WriteLine("  把这些地址里的任意一个发给玩家，填到 BCO 的中继(Relay)设置里：");
        foreach (var address in relay.AddressHints())
        {
            Console.WriteLine($"     {address}");
        }
        Console.WriteLine("  公网机器要放行该端口的 TCP 和 UDP；家庭宽带通常还需要端口映射。");
        Console.WriteLine();
        Console.WriteLine("按 Ctrl+C 关闭接入点…");

        var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常退出
        }

        return 0;
    }

    private static async Task<int> DoctorAsync(BcoSettings settings)
    {
        PrintBanner();
        Console.WriteLine("自检：");

        Console.WriteLine($"  数据目录   {BcoPaths.Home}");
        Console.WriteLine($"  引擎目录   {BcoPaths.EngineDir}");
        Console.WriteLine($"  引擎文件   {(BcoPaths.EngineInstalled ? "√ 齐全" : "× 缺失")}");
        Console.WriteLine($"  引擎版本   {BcoEngineProcess.ReadEngineVersion() ?? "未安装"}");
        Console.WriteLine($"  配置文件   {BcoPaths.ConfigFile}");
        Console.WriteLine($"  接口端口   {settings.ApiPort} {(PortCheck.IsFree(settings.ApiPort) ? "√ 空闲" : "× 被占用")}");
        Console.WriteLine($"  默认游戏口 {settings.DefaultMcPort} {(PortCheck.IsFree(settings.DefaultMcPort) ? "√ 空闲" : "· 本地已被占用（当房主时请换端口）")}");

        var others = Process.GetProcessesByName("easytier-core");
        if (others.Length > 0)
        {
            Console.WriteLine($"  其他实例   发现 {others.Length} 个 easytier-core 在跑（如 PCL Link），BCO 用独立 RPC 端口不冲突");
        }

        foreach (var relay in settings.Relays)
        {
            var ok = await TryTcpAsync(relay, 2500).ConfigureAwait(false);
            Console.WriteLine($"  中继 {relay}  {(ok ? "√ 可达" : "· 连不上（同网段仍可直连联机）")}");
        }

        return BcoPaths.EngineInstalled ? 0 : 1;
    }

    private static async Task<bool> TryTcpAsync(string relayUrl, int timeoutMs)
    {
        try
        {
            var uri = new Uri(relayUrl);
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(uri.Host, uri.Port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>取第一个不被当作选项值的参数（跳过 --key value 形式的取值）。</summary>
    private static string? FirstPositional(string[] args)
    {
        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith('-'))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                {
                    i++;   // 跳过这个选项的取值
                }
                continue;
            }
            return arg;
        }
        return null;
    }

    private static int? ParseInt(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name && int.TryParse(args[i + 1], out var value))
            {
                return value;
            }
        }
        return null;
    }

    private static string? ParseString(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name)
            {
                return args[i + 1];
            }
        }
        return null;
    }
}

internal static class PortCheck
{
    public static bool IsFree(int port)
    {
        try
        {
            using var listener = new TcpListener(System.Net.IPAddress.Loopback, port);
            listener.Start();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
