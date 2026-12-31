// BCL 接入 BCO 的示例页面服务类（可直接粘进 BCL 的 Page/Link 模块改）。
//
// 用法：
//   1. 在 BCL 工程里加 ProjectReference:
//        <ProjectReference Include="F:\BCO\src\Bco.LauncherSdk\Bco.LauncherSdk.csproj" />
//   2. 新建 BcoLinkService.cs（或替换你 Link 页里原有的联机逻辑），把下面的代码贴进去。
//   3. 页面里绑定 BcoLinkService 的属性即可。
//
// 设计要点（都是踩过坑才这么写的）：
//   - 所有网络调用都 async，绝不在 UI 线程同步等（建房最长等 30 秒）。
//   - 后端不可用时只报错，不偷偷拉起进程（拉起策略由 BCL 自己决定）。
//   - RoomCodeText / ConnectHint 是给 UI 直接绑的字符串，省掉前端拼文案。

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Bco.Core;
using Bco.LauncherSdk;

namespace BCL.Link;

public sealed class BcoLinkService : INotifyPropertyChanged, IDisposable
{
    private readonly BcoLauncherClient? _client;
    private readonly Timer _pollTimer;
    private BcoStatus _status = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public BcoLinkService()
    {
        try
        {
            _client = BcoLauncherClient.FromEndpointFile();
        }
        catch (BcoException)
        {
            _client = null;   // 后端没起，UI 会显示 OfflineHint
        }

        // 状态轮询：1 秒一次足够，不要更密（会打满 RPC）
        _pollTimer = new Timer(_ => _ = RefreshAsync(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public bool BackendReady => _client is not null;
    public bool IsOnline => _status.State == BcoState.Online;
    public bool IsHost => _status.Role == BcoRole.Host;

    public string OfflineHint => BackendReady ? "" : "BCO 后端未启动，请先运行 bco serve";

    /// <summary>建房后给玩家看的房间号，例如 12345 67890（纯数字，默认 10 位）。</summary>
    public string RoomCodeText => _status.RoomCode is null ? "" : _status.RoomDisplay ?? "";

    /// <summary>给玩家看的连接提示：房主显示虚拟地址，加入者显示本地入口。</summary>
    public string ConnectHint =>
        _status.State != BcoState.Online ? "" :
        _status.Role == BcoRole.Host
            ? $"朋友加入后在游戏里连接 {_status.HostEndpoint}"
            : $"游戏里连接 {_status.LocalEndpoint}";

    public string StatusText => _status.Summary;

    public IReadOnlyList<BcoPeer> Members { get; private set; } = Array.Empty<BcoPeer>();

    public async Task<bool> HostAsync(int mcPort, string nickname)
    {
        if (_client is null) return false;
        try
        {
            _status = await _client.HostAsync(mcPort, nickname).ConfigureAwait(false);
            RaiseAll();
            return _status.State == BcoState.Online;
        }
        catch (BcoException)
        {
            return false;
        }
    }

    public async Task<bool> JoinAsync(string roomCode, int mcPort, string? localPort = null)
    {
        if (_client is null) return false;
        try
        {
            int? local = int.TryParse(localPort, out var p) ? p : null;
            _status = await _client.JoinAsync(roomCode, mcPort, null, local).ConfigureAwait(false);
            RaiseAll();
            return _status.State == BcoState.Online;
        }
        catch (BcoException)
        {
            return false;
        }
    }

    public async Task<bool> LeaveAsync()
    {
        if (_client is null) return false;
        try
        {
            _status = await _client.StopAsync().ConfigureAwait(false);
            Members = Array.Empty<BcoPeer>();
            RaiseAll();
            return true;
        }
        catch (BcoException)
        {
            return false;
        }
    }

    private async Task RefreshAsync()
    {
        if (_client is null) return;
        try
        {
            _status = await _client.StatusAsync().ConfigureAwait(false);
            if (_status.State == BcoState.Online)
            {
                Members = await _client.PeersAsync().ConfigureAwait(false);
            }
            RaiseAll();
        }
        catch
        {
            // 轮询失败不打扰玩家，下一轮再试
        }
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(IsOnline));
        OnPropertyChanged(nameof(IsHost));
        OnPropertyChanged(nameof(RoomCodeText));
        OnPropertyChanged(nameof(ConnectHint));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(Members));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        _pollTimer.Dispose();
        _client?.Dispose();
    }
}

