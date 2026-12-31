using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bco.Core;

/// <summary>
/// BCO 设置。落在 data/bco.json，第一次运行自动生成带注释字段说明的默认配置。
/// </summary>
public sealed class BcoSettings
{
    /// <summary>虚拟网段固定为 10.214.0.0/16，房主永远是 .0.1，和 PCL Link（10.114.51.41）、
    /// EasyTier 默认（10.126.126.0/24）都不重叠，避免同一台机器上两套工具打架。</summary>
    public string HostVirtualIp { get; set; } = "10.214.0.1";

    /// <summary>网络名前缀。BCO 房间一律是 BCOV1-XXXX，跟市面工具的命名空间彻底分开。</summary>
    public string NetworkPrefix { get; set; } = "BCOV1-";

    /// <summary>
    /// 房间号位数，**纯数字**，8~12，默认 10（100 亿种组合）。
    /// 觉得 10 位念着长可以改 8，但被陌生人撞号的面会大很多。
    /// </summary>
    public int RoomCodeLength { get; set; } = 10;

    /// <summary>默认 MC Java 端口。</summary>
    public int DefaultMcPort { get; set; } = 25565;

    /// <summary>启动器本地 API 端口。</summary>
    public int ApiPort { get; set; } = 47620;

    /// <summary>启动器调用 API 是否必须带 token。默认开，只监听 127.0.0.1。</summary>
    public bool ApiRequireToken { get; set; } = true;

    /// <summary>默认昵称，留空则用系统用户名。</summary>
    public string Nickname { get; set; } = "";

    /// <summary>
    /// 中继 / 接入点。默认空：BCO 不依赖任何第三方公共节点（官方的 public.easytier.cn 已下线）。
    /// 跨网联机时，先在一台有公网 IP 的机器上跑 `bco relay`，把得到的 tcp://IP:11010 填到这里。
    /// 同一局域网内即使不填也能靠广播发现直连。
    /// </summary>
    public List<string> Relays { get; set; } = [];

    /// <summary>首选传输协议：udp 一般更快，tcp 在烂网络/严格 NAT 下更稳。</summary>
    public string DefaultProtocol { get; set; } = "udp";

    /// <summary>强制走中继（关掉 P2P 打洞）。跨运营商互联质量差时可以打开。</summary>
    public bool ForceRelay { get; set; }

    /// <summary>关闭 IPv6 通道。</summary>
    public bool DisableIpv6 { get; set; }

    /// <summary>压缩算法，zstd / none。</summary>
    public string Compression { get; set; } = "zstd";

    /// <summary>加密算法。</summary>
    public string EncryptionAlgorithm { get; set; } = "chacha20";

    /// <summary>引擎日志级别：off/error/warn/info/debug/trace。</summary>
    public string EngineLogLevel { get; set; } = "warn";

    /// <summary>
    /// 本机 UTP 监听端口段的起点。引擎会占用 base ~ base+3 四个端口（tcp/udp/wg/quic）。
    /// 故意避开 EasyTier 默认的 11010 段：PCL Link 等工具用 11010，同一台机器同时开着
    /// 两套工具时不会抢端口。设成 0 表示自动找一个空闲段。
    /// </summary>
    public int ListenPortBase { get; set; } = 12010;

    /// <summary>启动后等待引擎就绪的超时秒数。</summary>
    public int ReadyTimeoutSeconds { get; set; } = 30;

    [JsonIgnore]
    public string NicknameOrSystem =>
        string.IsNullOrWhiteSpace(Nickname)
            ? Environment.UserName
            : Nickname.Trim();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static BcoSettings Load()
    {
        try
        {
            if (File.Exists(BcoPaths.ConfigFile))
            {
                var json = File.ReadAllText(BcoPaths.ConfigFile);
                var loaded = JsonSerializer.Deserialize<BcoSettings>(json, Options);
                if (loaded is not null)
                {
                    return loaded.Normalize();
                }
            }
        }
        catch (Exception ex)
        {
            BcoLog.Warn($"读取配置失败，改用默认配置：{ex.Message}");
        }

        var fresh = new BcoSettings().Normalize();
        fresh.Save();
        return fresh;
    }

    public void Save()
    {
        var json = JsonSerializer.Serialize(this, Options);
        File.WriteAllText(BcoPaths.ConfigFile, json);
    }

    public BcoSettings Normalize()
    {
        if (string.IsNullOrWhiteSpace(NetworkPrefix))
        {
            NetworkPrefix = "BCOV1-";
        }
        if (!NetworkPrefix.EndsWith('-'))
        {
            NetworkPrefix += "-";
        }
        if (DefaultMcPort is < 1 or > 65535) DefaultMcPort = 25565;
        if (RoomCodeLength is < BcoRoomCode.MinLength or > BcoRoomCode.MaxLength) RoomCodeLength = BcoRoomCode.DefaultLength;
        if (ApiPort is < 1024 or > 65535) ApiPort = 47620;
        if (ReadyTimeoutSeconds is < 5 or > 180) ReadyTimeoutSeconds = 30;
        if (string.IsNullOrWhiteSpace(HostVirtualIp)) HostVirtualIp = "10.214.0.1";
        Relays ??= [];
        return this;
    }
}
