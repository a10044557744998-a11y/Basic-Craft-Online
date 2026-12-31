# BCO 端到端烟雾测试
#
# 做的事：起一个假服务端(25565) -> 起接入点 -> 房主建房 -> 第二个实例加入 ->
#         从加入端 127.0.0.1:<本地端口> 发数据，看能不能打到房主的 25565。
# 验证的是「房间号 -> 引擎 -> 隧道 -> 端口映射」整条链路。
#
# 两个实例各自用独立的 BCO_HOME（独立配置、独立 machine.id、独立 session.json），
# 模拟两台不同机器的真实情况。

param(
    [string]$Bco = 'F:\BCO\src\Bco.Cli\bin\Release\net10.0\bco.exe',
    [int]$RelayPort = 11011,
    [int]$McPort = 25565,
    [int]$JoinLocalPort = 25566,
    [string]$RelayHost = '',
    [switch]$KeepAlive
)

$ErrorActionPreference = 'Stop'
$tmpRoot = Join-Path $PSScriptRoot '.tmp'
$homeHost = Join-Path $tmpRoot 'host'
$homeJoin = Join-Path $tmpRoot 'join'

function Write-Step($text) { Write-Output "== $text ==" }

function Stop-Tree($proc) {
    if ($null -ne $proc -and -not $proc.HasExited) {
        try { $proc.Kill($true) } catch {}
    }
}

function Wait-Online([string]$homePath, [int]$timeoutSec = 45) {
    $sessionFile = Join-Path $homePath 'session.json'
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path $sessionFile) {
            try {
                $s = Get-Content $sessionFile -Raw | ConvertFrom-Json
                if ($s.state -eq 'Online' -and $s.enginePid -gt 0) { return $s }
            } catch {}
        }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function New-Home([string]$homePath, [string[]]$relays) {
    if (Test-Path $homePath) { Remove-Item $homePath -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $homePath | Out-Null
    $cfg = [ordered]@{
        relays = $relays
        defaultMcPort = $McPort
        apiPort = 47620
        nickname = ''
    }
    $cfg | ConvertTo-Json | Set-Content (Join-Path $homePath 'bco.json') -Encoding UTF8
}

$procs = @()
$result = 'FAIL'

try {
    Write-Step '0. 清理上次残留'
    Get-Process -Name 'easytier-core' -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill($true) } catch {} }
    Start-Sleep -Milliseconds 500

    Write-Step '1. 起假服务端 25565'
    $echoLog = Join-Path $env:TEMP 'bco-echo.log'
    $echo = Start-Process -FilePath 'pwsh' -ArgumentList '-NoProfile', '-File', (Join-Path $PSScriptRoot 'echo-server.ps1'), '-Port', $McPort -PassThru -WindowStyle Hidden -RedirectStandardOutput $echoLog
    $procs += $echo
    Start-Sleep -Seconds 2

    Write-Step "2. 起接入点 0.0.0.0:$RelayPort"
    $relay = Start-Process -FilePath $Bco -ArgumentList 'relay', '--port', $RelayPort -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $env:TEMP 'bco-relay.log') -RedirectStandardError (Join-Path $env:TEMP 'bco-relay.err.log') -Environment @{ BCO_HOME = (Join-Path $tmpRoot 'relay') }
    $procs += $relay
    Start-Sleep -Seconds 6

    Write-Step '3. 准备两个独立家目录'
    if (-not $RelayHost) {
        $RelayHost = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
            Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254*' -and $_.InterfaceAlias -notlike 'VM*' -and $_.InterfaceAlias -notlike '*WSL*' -and $_.InterfaceAlias -notlike 'Radmin*' } |
            Select-Object -First 1 -ExpandProperty IPAddress)
    }
    Write-Output "   接入点地址：$RelayHost`:$RelayPort"
    $relays = @("tcp://${RelayHost}:$RelayPort", "udp://${RelayHost}:$RelayPort")
    New-Home $homeHost $relays
    New-Home $homeJoin $relays

    Write-Step '4. 房主建房'
    $hostProc = Start-Process -FilePath $Bco -ArgumentList 'host', '--mc-port', $McPort, '--name', '测试房主' -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $env:TEMP 'bco-host.log') -RedirectStandardError (Join-Path $env:TEMP 'bco-host.err.log') -Environment @{ BCO_HOME = $homeHost }
    $procs += $hostProc
    $hostState = Wait-Online $homeHost 45
    if (-not $hostState) {
        Write-Output '房主没能上线：'
        Get-Content (Join-Path $env:TEMP 'bco-host.err.log') -Tail 20 -ErrorAction SilentlyContinue
        throw 'host not online'
    }
    $code = $hostState.roomCode
    Write-Output "   房间号：$code   网络名：$($hostState.networkName)"

    Write-Step '5. 第二实例加入'
    $joinProc = Start-Process -FilePath $Bco -ArgumentList 'join', $code, '--mc-port', $McPort, '--local-port', $JoinLocalPort, '--name', '测试玩家' -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $env:TEMP 'bco-join.log') -RedirectStandardError (Join-Path $env:TEMP 'bco-join.err.log') -Environment @{ BCO_HOME = $homeJoin }
    $procs += $joinProc
    $joinState = Wait-Online $homeJoin 45
    if (-not $joinState) {
        Write-Output '加入端没能上线：'
        Get-Content (Join-Path $env:TEMP 'bco-join.err.log') -Tail 20 -ErrorAction SilentlyContinue
        throw 'join not online'
    }
    Write-Output "   加入端本地入口：$($joinState.localEndpoint)"

    Write-Step '6. 双方是否互相看见'
    Start-Sleep -Seconds 8
    foreach ($pair in @(@('房主', $homeHost), @('加入端', $homeJoin))) {
        $env:BCO_HOME = $pair[1]
        $peersJson = & $Bco peers --json 2>&1 | Out-String
        Write-Output "   $($pair[0])：$($peersJson.Trim())"
    }
    Remove-Item Env:BCO_HOME -ErrorAction SilentlyContinue

    Write-Step '7. 穿过隧道发数据'
    $ok = $false
    for ($i = 0; $i -lt 15 -and -not $ok; $i++) {
        Start-Sleep -Seconds 2
        try {
            $client = [System.Net.Sockets.TcpClient]::new('127.0.0.1', $JoinLocalPort)
            $stream = $client.GetStream()
            $stream.ReadTimeout = 5000
            $bytes = [System.Text.Encoding]::UTF8.GetBytes('PING')
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush()
            $buf = New-Object byte[] 256
            $n = $stream.Read($buf, 0, $buf.Length)
            $reply = [System.Text.Encoding]::UTF8.GetString($buf, 0, $n)
            $client.Close()
            Write-Output "   第 $($i+1) 次：收到「$reply」"
            if ($reply -like 'BCO-ECHO-OK:*') { $ok = $true }
        } catch {
            Write-Output "   第 $($i+1) 次失败：$($_.Exception.Message)"
        }
    }

    if ($ok) {
        $result = 'PASS'
    }
    else {
        Write-Step '隧道没打通，最后 30 行引擎日志'
        foreach ($h in @($homeHost, $homeJoin)) {
            $log = Get-ChildItem (Join-Path $h 'logs') -Filter 'engine-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if ($log) { Write-Output "--- $($log.FullName) ---"; Get-Content $log.FullName -Tail 30 }
        }
    }
}
finally {
    if (-not $KeepAlive) {
        Write-Step '清理'
        foreach ($p in $procs) { Stop-Tree $p }
        Get-Process -Name 'easytier-core' -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill($true) } catch {} }
    }
    Write-Output ("RESULT: " + $result)
}


