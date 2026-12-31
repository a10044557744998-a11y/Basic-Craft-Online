# 联机验证用的假"服务端"：在 25565 上跑一个回显 TCP 服务，
# 用来证明 BCO 的隧道 + 端口映射真的把流量送到了房主机器上。
param(
    [int]$Port = 25565
)

$ErrorActionPreference = 'Stop'
$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, $Port)
$listener.Start()
Write-Output "echo-server listening on 0.0.0.0:$Port"

while ($true) {
    try {
        $client = $listener.AcceptTcpClient()
        $stream = $client.GetStream()
        $buffer = New-Object byte[] 256
        $read = $stream.Read($buffer, 0, $buffer.Length)
        $text = [System.Text.Encoding]::UTF8.GetString($buffer, 0, $read)
        $reply = "BCO-ECHO-OK:" + $text
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($reply)
        $stream.Write($bytes, 0, $bytes.Length)
        $stream.Flush()
        $client.Close()
    }
    catch {
        Write-Output "echo-server error: $_"
    }
}
