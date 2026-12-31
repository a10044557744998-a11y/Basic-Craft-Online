using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Bco.Core;

/// <summary>
/// BCO 接入点（自建共享节点）。
///
/// 官方早就下线了 public.easytier.cn，所以 BCO 不把联机能力挂在别人的公共节点上：
/// 任意一台有公网 IP 的机器（VPS、家里有公网的路由器后面的小主机）跑一条
/// <c>bco relay</c>，它就成了自己这套网络的集合点 + 中继。房间依旧互相隔离，
/// 接入点只负责"帮你们互相找到"，不加入任何房间。
/// </summary>
public sealed class BcoRelayHost : IDisposable
{
    private readonly BcoEngineProcess _engine;

    public int Port { get; }
    public int RpcPort { get; }
    public string Nickname { get; }

    private BcoRelayHost(BcoEngineProcess engine, int port, int rpcPort, string nickname)
    {
        _engine = engine;
        Port = port;
        RpcPort = rpcPort;
        Nickname = nickname;
    }

    public static BcoRelayHost Start(int port, string nickname, BcoSettings? settings = null)
    {
        if (port is < 1 or > 65535)
        {
            throw new BcoException($"接入点端口 {port} 非法");
        }

        var rpcPort = PortFinder.FindFree();
        var args = new List<string>
        {
            "--no-tun",
            "-l", $"tcp://0.0.0.0:{port}",
            "-l", $"udp://0.0.0.0:{port}",
            "--relay-network-whitelist", "*",
            "--rpc-portal", $"127.0.0.1:{rpcPort}",
            "--hostname", "QR|" + nickname,
            // 接入点和本机客户端可能同时存在，machine-id 必须区分开
            "--machine-id", BcoMachineId.Value + "-relay",
            "--multi-thread"
        };

        BcoLog.Info($"启动 BCO 接入点，端口 {port}");
        var engine = BcoEngineProcess.Start(args, rpcPort);
        engine.WaitReadyAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        BcoLog.Info($"接入点已就绪：tcp://0.0.0.0:{port}（RPC 127.0.0.1:{rpcPort}）");
        GC.KeepAlive(settings);
        return new BcoRelayHost(engine, port, rpcPort, nickname);
    }

    /// <summary>列出本机可用的地址，方便直接抄给别人填。</summary>
    public IReadOnlyList<string> AddressHints()
    {
        var list = new List<string>();
        try
        {
            var nics = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Loopback);

            foreach (var nic in nics)
            {
                foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(addr.Address))
                    {
                        list.Add($"tcp://{addr.Address}:{Port}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            BcoLog.Debug($"枚举本机地址失败：{ex.Message}");
        }

        if (list.Count == 0)
        {
            list.Add($"tcp://127.0.0.1:{Port}");
        }

        return list;
    }

    public void Dispose()
    {
        _engine.Dispose();
        BcoLog.Info("接入点已关闭");
    }
}
