# Basic Craft Online（BCO）· 青青联机

一个独立于市面上所有 MC 联机工具的联机底座：**房间号即身份**，走端口映射不打虚拟网卡，**不要管理员权限**，并给启动器留了一套本地接口。

- 品牌：Basic Craft Online，缩写 **BCO**
- 位置：`F:\BCO`
- 版本：1.0.0
- 平台：Windows / Linux / macOS（同一套 CLI 与房间协议）

---

---

## 0. 品牌与图标

- 图标：青底菱形 + 草方块 + 块状字母 `BCO`，透明底版本 `assets\bco-icon-alpha.png`
- `assets\bco.ico`（16/24/32/48/64/128/256 共 7 帧）已通过 `<ApplicationIcon>` 编译进 `bco.exe`，资源管理器/任务栏直接显示
- 重新生成图标：`pwsh -File scripts\make-icon.ps1 -Png assets\bco-icon-alpha.png`
- 发行包里也带一份 `assets\`，启动器做快捷方式时可直接取 `bco.ico`

## 1. 为什么不是"又套一层 EasyTier"

BCO 的传输内核是自己维护的 EasyTier 分支，但在它之上重做了一整套产品层，跟市面工具是**两套互不相通的网络**：

| 层面 | 市面工具（PCL CE Link / Terracotta 等） | BCO |
|---|---|---|
| 网络命名空间 | `PCLCELobby*` / `terracotta-mc-*` | `BCOV1-*`（协议世代前缀） |
| 密钥来源 | 大厅服务端下发 | 由房间号 HKDF-SHA256 派生，无中心存储 |
| 虚拟网段 | 10.114.51.x / 10.126.126.x | **10.214.0.0/16**，房主固定 `10.214.0.1` |
| 本机监听端口 | EasyTier 默认 11010–11013 段 | **BCO 专属 12010 段起**，可与 PCL 同机共存 |
| 网络指纹 | `hash(name + secret)` | 同一公式 **混入 BCO 私有盐**（见 `docs/爆改与构建.md`），原版引擎即使拿到同名同密钥也对不上 |
| 网络模式 | 视工具而定 | `--private-mode` + 中继白名单只放行本房间 |

结果：BCO 的房间只能被 BCO 加入；把 BCO 房间号丢给 PCL、Terracotta 或原版 EasyTier 都没用。

## 2. 三分钟跑起来

```powershell
cd F:\BCO

# 1) 引擎（已随仓库放好；要换平台就重下）
pwsh -File scripts\fetch-engine.ps1

# 2) 自检
dist\bco-win-x64\bco.exe doctor

# 3) 房主建房
dist\bco-win-x64\bco.exe host --mc-port 25565

# 4) 朋友加入（把上一步打印的房间号发给他）
dist\bco-win-x64\bco.exe join 1234567890
```

- 房主：游戏里照常开"对局域网开放"，端口填 `--mc-port` 那个值。
- 朋友：游戏里"直接连接" → `127.0.0.1:25565`（加入端会优先占 25565，占了就打印实际端口）。
- 跨网（不在同一个路由器下）需要一台**接入点**，见 `docs/自建接入点.md`：任意一台有公网 IP 的机器跑 `bco relay`，其余人把得到的 `tcp://IP:11010` 填进设置。

## 3. 目录结构

```
F:\BCO
├─ src\Bco.Core\           房间码 / 密钥派生 / 引擎托管 / 会话状态机 / 接入点
├─ src\Bco.Cli\            bco 命令行 + 启动器 HTTP 接口
├─ src\Bco.LauncherSdk\    给启动器（BCL 等）用的 C# 客户端
├─ engine\<平台>\          EasyTier 引擎二进制（win-x64 / linux-x64 / osx-arm64）
├─ assets\                 产品图标（bco.ico / bco-icon.png / bco-icon-alpha.png）
├─ vendor\easytier\        EasyTier 源码分支 + patches\（BCO 隔离补丁）
├─ tests\                  端到端烟雾测试（房间号→隧道→端口映射）
├─ scripts\                fetch-engine.ps1 / build.ps1
├─ docs\                   架构、启动器接入、自建接入点、爆改说明
└─ dist\                   打包产物
```

## 4. 启动器接入（一句话）

```csharp
var bco = BcoLauncherClient.FromEndpointFile();       // 自动读 data\api.endpoint
var status = await bco.HostAsync(25565, "青青");
Console.WriteLine(status.RoomDisplay);                // 12345 67890，念给朋友听
```

后端由 `bco serve` 常驻；接口是本地 HTTP + JSON，任何语言/框架都能接。完整接口表、JSON 样例、BCL 落地代码见 `docs/启动器接入.md`。

## 5. 目前确定 / 待验证（先看这里，别被"能跑"骗了）

**已经在本机实测通过**

- `bco doctor` 自检、引擎拉取与版本识别
- 房间号→密钥派生→引擎启动→就绪判定
- 端到端链路：房主建房 + 第二实例加入 + 从加入端 `127.0.0.1:25566` 发数据，房主侧 25565 收到并回显（`tests\smoke-test.ps1` → `RESULT: PASS`）
- 加入端自动分配 `10.214.0.x` 虚拟地址，双方 `bco peers` 互见，经接入点中转（延迟 ~0.4ms）
- 与 PCL Link 的端口冲突已通过独立监听端口段规避

**尚未验证，需要你知道**

- **补丁版引擎还没编译**：机器上没有 Rust + MSVC 工具链，`vendor\easytier` 里的隔离补丁只做到"补丁可干净 apply + 已提交"。当前 `dist` 用的是未打补丁的官方 2.7.2 引擎，靠命名空间/密钥/网段/端口/private-mode 做隔离（房间层面确定不互通；协议帧层面要等补丁编译）。
- **跨公网**没实测过：本机只验证了"接入点在同一局域网内"的情况。公网 VPS + NAT 打洞的组合需要你在真机跑一次。
- **真实 Minecraft 客户端**没进游戏验证过：目前验证的是同一条 TCP 端口映射链路（回显服务），MC 的握手/大包/长连接行为预期一致但没有实机证据。
- 因为不开虚拟网卡，游戏里的"局域网世界自动发现"不会出现，必须用"直接连接"。

## 6. 常见坑（踩过的）

- 接入点地址**不能填 `127.0.0.1`**：EasyTier 默认把 socket 绑到物理网卡，回环地址会报 `os error 10049`。必须用真实网卡 IP 或公网 IP。
- 一台机器只跑一个 BCO 客户端（`data\machine.id` 唯一）。要同机多实例（比如自测），给每个实例设不同的 `BCO_HOME`。
- `public.easytier.cn` 已经**下线**（官方不再提供公共节点），所以 BCO 默认中继列表为空，不把命运挂在别人的免费节点上。
- Windows 首次运行可能弹防火墙提示，需要放行 `easytier-core.exe`（BCO 客户端是主动外连 + 监听 12010 段）。



