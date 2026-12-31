# 下载 BCO 依赖的联机引擎（EasyTier）到 engine/<平台>/ 下
#
# 默认只下 Windows x64；要跨平台就加 -Platforms linux-x64,osx-arm64
param(
    [string[]]$Platforms = @('win-x64'),
    [string]$Version = 'v2.7.2'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
$engineRoot = Join-Path $root 'engine'

# BCO 的平台目录名 -> EasyTier release 资产名
$assetMap = @{
    'win-x64'    = 'easytier-windows-x86_64'
    'win-arm64'  = 'easytier-windows-arm64'
    'linux-x64'  = 'easytier-linux-x86_64'
    'linux-arm64'= 'easytier-linux-aarch64'
    'osx-arm64'  = 'easytier-macos-aarch64'
    'osx-x64'    = 'easytier-macos-x86_64'
}

New-Item -ItemType Directory -Force -Path $engineRoot | Out-Null

foreach ($platform in $Platforms) {
    if (-not $assetMap.ContainsKey($platform)) {
        Write-Warning "不认识的平台：$platform（可选：$($assetMap.Keys -join ', ')）"
        continue
    }

    $asset = "$($assetMap[$platform])-$Version.zip"
    $url = "https://github.com/EasyTier/EasyTier/releases/download/$Version/$asset"
    $zip = Join-Path $engineRoot "$platform.zip"
    $dest = Join-Path $engineRoot $platform

    Write-Output "下载 $platform ..."
    Invoke-WebRequest -Uri $url -OutFile $zip -TimeoutSec 600

    if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
    Expand-Archive -LiteralPath $zip -DestinationPath $dest -Force

    # 官方包里还套了一层同名目录，拍平
    $inner = Get-ChildItem -LiteralPath $dest -Directory | Select-Object -First 1
    if ($inner) {
        Get-ChildItem -LiteralPath $inner.FullName -Force | Move-Item -Destination $dest -Force
        Remove-Item -LiteralPath $inner.FullName -Recurse -Force
    }

    Remove-Item $zip -Force
    Write-Output "  -> $dest"
}

Write-Output '完成。用 bco doctor 检查引擎是否就位。'


