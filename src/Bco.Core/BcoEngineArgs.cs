namespace Bco.Core;

/// <summary>
/// 引擎启动参数构造。这里的每一条都是有意的：
///
///  --no-tun               不装虚拟网卡驱动、不要管理员权限，纯用户态端口映射
///  --private-mode         只服务本网络，拒绝给陌生网络做中继
///  --relay-network-whitelist 只允许中转本房间，别的网络借道一律拒绝
///  --tcp/udp-whitelist    房主只开放游戏端口，公网不是整机暴露
/// </summary>
public static class BcoEngineArgs
{
    public static List<string> Build(
        BcoSettings settings,
        BcoRole role,
        string roomCode,
        string nickname,
        int mcPort,
        int localPort,
        int rpcPort,
        int listenBasePort,
        string machineId)
    {
        var networkName = BcoRoomCode.ToNetworkName(roomCode, settings);
        var secret = BcoRoomCode.DeriveSecret(roomCode);

        var args = new List<string>
        {
            "--no-tun",
            "--network-name", networkName,
            "--network-secret", secret,
            "--relay-network-whitelist", networkName,
            "--private-mode", "true",
            "--rpc-portal", $"127.0.0.1:{rpcPort}",
            // BCO 专属监听端口段，避开 EasyTier 默认的 11010 段（PCL Link 等在用）
            "-l", listenBasePort.ToString(),
            "--machine-id", machineId,
            "--hostname", (role == BcoRole.Host ? "QH|" : "QJ|") + nickname,
            "--default-protocol", settings.DefaultProtocol,
            "--compression", settings.Compression,
            "--encryption-algorithm", settings.EncryptionAlgorithm,
            "--enable-quic-proxy",
            "--enable-kcp-proxy",
            "--use-smoltcp",
            "--multi-thread"
        };

        foreach (var relay in settings.Relays.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            args.Add("-p");
            args.Add(relay.Trim());
        }

        if (settings.ForceRelay)
        {
            args.Add("--disable-p2p");
        }

        if (settings.DisableIpv6)
        {
            args.Add("--disable-ipv6");
        }

        if (!string.IsNullOrWhiteSpace(settings.EngineLogLevel))
        {
            args.Add("--console-log-level");
            args.Add(settings.EngineLogLevel);
        }

        if (role == BcoRole.Host)
        {
            args.Add("--ipv4");
            args.Add(settings.HostVirtualIp);
            args.Add("--tcp-whitelist");
            args.Add(mcPort.ToString());
            args.Add("--udp-whitelist");
            args.Add(mcPort.ToString());
        }
        else
        {
            // 加入者不占虚拟 IP，交给引擎自动分配；本地开一个映射端口顶到房主。
            args.Add("--dhcp");
            args.Add("--tcp-whitelist");
            args.Add("0");
            args.Add("--udp-whitelist");
            args.Add("0");
            args.Add("--port-forward");
            args.Add($"tcp://127.0.0.1:{localPort}/{settings.HostVirtualIp}:{mcPort}");
            args.Add("--port-forward");
            args.Add($"udp://127.0.0.1:{localPort}/{settings.HostVirtualIp}:{mcPort}");
        }

        return args;
    }

    public static string Describe(IReadOnlyList<string> args)
    {
        // 密钥不进日志
        var copied = new List<string>(args.Count);
        for (var i = 0; i < args.Count; i++)
        {
            if (i > 0 && args[i - 1] == "--network-secret")
            {
                copied.Add("***");
                continue;
            }
            copied.Add(args[i]);
        }
        return string.Join(' ', copied.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
    }
}
