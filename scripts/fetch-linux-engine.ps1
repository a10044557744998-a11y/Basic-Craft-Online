# 断点续传抓 Linux 引擎包：GitHub 每条连接都活不长，就靠 -C - 一轮轮往上累
param(
  [int]$MaxRounds = 80
)
$ErrorActionPreference = 'Continue'
$part = 'F:\BCO\engine\linux-x64.zip.part'
$zip  = 'F:\BCO\engine\linux-x64.zip'
$urls = @(
  'https://ghproxy.net/https://github.com/EasyTier/EasyTier/releases/download/v2.7.2/easytier-linux-x86_64-v2.7.2.zip',
  'https://github.com/EasyTier/EasyTier/releases/download/v2.7.2/easytier-linux-x86_64-v2.7.2.zip',
  'https://ghfast.top/https://github.com/EasyTier/EasyTier/releases/download/v2.7.2/easytier-linux-x86_64-v2.7.2.zip'
)
if (-not (Test-Path $part)) { New-Item -ItemType File -Path $part | Out-Null }

$lastSize = -1
$stuck = 0
for ($i = 1; $i -le $MaxRounds; $i++) {
  $url = $urls[($i - 1) % $urls.Count]
  curl.exe -L -s -C - --max-time 180 -o $part $url 2>$null
  $size = (Get-Item $part).Length
  "{0:000} 轮  {1,7:N2} MB  ({2})" -f $i, ($size / 1MB), $(if ($size -eq $lastSize) { '无增量' } else { '有增量' })
  if ($size -eq $lastSize) { $stuck++ } else { $stuck = 0 }
  $lastSize = $size
  if ($stuck -ge 6) { '连续 6 轮无增量，放弃'; break }

  # 校验是不是完整的 zip（能被 Expand-Archive 读到目录即可）
  try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [System.IO.Compression.ZipFile]::OpenRead($part)
    $names = $z.Entries | Select-Object -ExpandProperty FullName
    $z.Dispose()
    if ($names -match 'easytier-core') {
      Move-Item $part $zip -Force
      'OK 完整包已就绪：' + $zip
      break
    }
  } catch { }
}
if (Test-Path $zip) { '最终大小 ' + [math]::Round((Get-Item $zip).Length / 1MB, 1) + ' MB' }
