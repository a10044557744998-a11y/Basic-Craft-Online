# 断点续传抓 Linux / Android 引擎包（GitHub 单连接活不长，靠 -C - 一轮轮累加）
#
#   pwsh -File scripts/fetch-linux-engine.ps1                       # linux-x64
#   pwsh -File scripts/fetch-linux-engine.ps1 -Rid linux-arm64      # Android / Termux 用
param(
  [string]$Rid = 'linux-x64',
  [int]$MaxRounds = 80
)
$ErrorActionPreference = 'Continue'

$assets = @{
  'linux-x64'   = 'easytier-linux-x86_64'
  'linux-arm64' = 'easytier-linux-aarch64'
}
if (-not $assets.ContainsKey($Rid)) { throw "不支持的 RID：$Rid" }
$asset = $assets[$Rid]

$root = Split-Path -Parent $PSScriptRoot
$engineDir = Join-Path $root "engine\$Rid"
$part = Join-Path $root "engine\$Rid.zip.part"
$zip = Join-Path $root "engine\$Rid.zip"

$gh = "https://github.com/EasyTier/EasyTier/releases/download/v2.7.2/$asset-v2.7.2.zip"
$urls = @(
  "https://ghproxy.net/$gh",
  $gh,
  "https://ghfast.top/$gh"
)

if (-not (Test-Path (Split-Path $part -Parent))) { New-Item -ItemType Directory -Path (Split-Path $part -Parent) | Out-Null }
if (-not (Test-Path $part)) { New-Item -ItemType File -Path $part | Out-Null }

$lastSize = -1
$stuck = 0
for ($i = 1; $i -le $MaxRounds; $i++) {
  $url = $urls[($i - 1) % $urls.Count]
  curl.exe -L -s -C - --max-time 180 -o $part $url 2>$null
  $size = (Get-Item $part).Length
  '{0:000} 轮  {1,7:N2} MB  ({2})' -f $i, ($size / 1MB), $(if ($size -eq $lastSize) { '无增量' } else { '有增量' })
  if ($size -eq $lastSize) { $stuck++ } else { $stuck = 0 }
  $lastSize = $size
  if ($stuck -ge 6) { '连续 6 轮无增量，放弃'; break }

  try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [System.IO.Compression.ZipFile]::OpenRead($part)
    $names = $z.Entries | Select-Object -ExpandProperty FullName
    $z.Dispose()
    if ($names -match 'easytier-core') {
      Move-Item $part $zip -Force
      break
    }
  }
  catch { }
}

if (-not (Test-Path $zip)) { '下载未完成'; return }

$tmp = Join-Path $root 'engine\_extract'
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive -LiteralPath $zip -DestinationPath $tmp -Force
$inner = Get-ChildItem $tmp -Directory | Select-Object -First 1
if (Test-Path $engineDir) { Remove-Item $engineDir -Recurse -Force }
New-Item -ItemType Directory -Path $engineDir | Out-Null
Copy-Item "$($inner.FullName)\*" $engineDir -Recurse -Force
Remove-Item "$engineDir\easytier-web*" -Force -ErrorAction SilentlyContinue
Remove-Item $tmp -Recurse -Force

'OK 引擎就绪：' + $engineDir
Get-ChildItem $engineDir | ForEach-Object { '  ' + $_.Name + '  ' + [math]::Round($_.Length / 1MB, 2) + ' MB' }
