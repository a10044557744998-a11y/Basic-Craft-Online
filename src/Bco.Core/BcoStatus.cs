namespace Bco.Core;

public enum BcoState
{
    /// <summary>空闲：没有在联机。</summary>
    Idle,
    /// <summary>正在拉起引擎 / 等就绪。</summary>
    Starting,
    /// <summary>已连上房间，可以进游戏。</summary>
    Online,
    /// <summary>正在停止。</summary>
    Stopping,
    /// <summary>已停止。</summary>
    Stopped,
    /// <summary>启动失败，Error 里有原因。</summary>
    Failed
}

public enum BcoRole
{
    None,
    Host,
    Join
}

/// <summary>
/// 一份完整的状态快照。启动器 UI、CLI --json、HTTP API 都用这一份结构，
/// 避免各端各写一套字段导致对不上。
/// </summary>
public sealed class BcoStatus
{
    public BcoState State { get; set; } = BcoState.Idle;
    public BcoRole Role { get; set; } = BcoRole.None;

    /// <summary>标准化后的 10 位房间码；不在线时为 null。</summary>
    public string? RoomCode { get; set; }
    /// <summary>展示用房间号 BCO-XXXXX-XXXXX。</summary>
    public string? RoomDisplay => RoomCode is null ? null : BcoRoomCode.ToDisplay(RoomCode);
    public string? NetworkName { get; set; }

    public string Nickname { get; set; } = "";
    public int McPort { get; set; }

    /// <summary>房主给玩家用的地址（虚拟网 IP:端口）。</summary>
    public string? HostEndpoint { get; set; }
    /// <summary>加入者要填进 Minecraft 的地址（127.0.0.1:本地映射端口）。</summary>
    public string? LocalEndpoint { get; set; }

    /// <summary>引擎进程 PID 与 RPC 端口，排查问题用。</summary>
    public int EnginePid { get; set; }
    public int RpcPort { get; set; }

    public DateTimeOffset? StartedAt { get; set; }
    public string? Error { get; set; }
    public string? EngineVersion { get; set; }

    /// <summary>可读的一句话状态，给启动器直接显示。</summary>
    public string Summary => State switch
    {
        BcoState.Idle => "未联机",
        BcoState.Stopped => "已停止",
        BcoState.Starting => "正在建立联机…",
        BcoState.Stopping => "正在断开…",
        BcoState.Failed => $"联机失败：{Error}",
        BcoState.Online when Role == BcoRole.Host => $"房间 {RoomDisplay} 已开启，玩家连接 {HostEndpoint}",
        BcoState.Online => $"已加入 {RoomDisplay}，游戏内连接 {LocalEndpoint}",
        _ => State.ToString()
    };
}

public sealed class BcoPeer
{
    public string? Ip { get; set; }
    public string? Hostname { get; set; }
    public string? PeerId { get; set; }
    public string? Protocol { get; set; }
    public double? LatencyMs { get; set; }
    public double? LossRate { get; set; }
    public string? Route { get; set; }
}
