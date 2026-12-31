# 构建 BCO：编译 + 打包多平台发行版
#
#   pwsh -File scripts/build.ps1              # 只出 Windows 版
#   pwsh -File scripts/build.ps1 -AllPlatforms  # 出 win/linux/macos 三份
param(
    [switch]$AllPlatforms,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'

$targets = @('win-x64')
if ($AllPlatforms) { $targets = @('win-x64', 'linux-x64', 'linux-arm64', 'osx-arm64') }

Write-Output '== 1. 编译 =='
dotnet build (Join-Path $root 'BCO.slnx') -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw '编译失败' }

Write-Output '== 2. 打包 =='
foreach ($rid in $targets) {
    $outDir = Join-Path $dist "bco-$rid"
    if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }

    dotnet publish (Join-Path $root 'src\Bco.Cli\Bco.Cli.csproj') `
        -c $Configuration -r $rid --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=none -o $outDir --nologo
    if ($LASTEXITCODE -ne 0) { throw "打包 $rid 失败" }

    # 带上对应平台的引擎
    $engineSrc = Join-Path $root "engine\$rid"
    if (Test-Path $engineSrc) {
        $engineDst = Join-Path $outDir "engine\$rid"
        New-Item -ItemType Directory -Force -Path $engineDst | Out-Null
        Copy-Item "$engineSrc\*" $engineDst -Recurse -Force
    }
    else {
        Write-Warning "缺少 $rid 的引擎：engine\$rid（先跑 scripts/fetch-engine.ps1 -Platforms $rid）"
    }

    # 带上文档
    Copy-Item (Join-Path $root 'docs') (Join-Path $outDir 'docs') -Recurse -Force
    Copy-Item (Join-Path $root 'README.md') $outDir -Force

    # 带上图标素材（启动器/快捷方式可直接用）
    $assetDst = Join-Path $outDir 'assets'
    New-Item -ItemType Directory -Force -Path $assetDst | Out-Null
    Copy-Item (Join-Path $root 'assets\bco.ico') $assetDst -Force
    Copy-Item (Join-Path $root 'assets\bco-icon.png') $assetDst -Force

    Write-Output "  -> $outDir"
}

# Linux/安卓 ARM 版额外带上一键启动脚本（Termux 用）
$armDir = Join-Path $dist 'bco-linux-arm64'
if (Test-Path $armDir) {
    $sh = @'
#!/data/data/com.termux/files/usr/bin/bash
# BCO 安卓/Termux 启动：先 chmod +x ./run-android.sh
cd "$(dirname "$0")" || exit 1
chmod +x bco engine/linux-arm64/easytier-core engine/linux-arm64/easytier-cli 2>/dev/null
command -v termux-wake-lock >/dev/null 2>&1 && termux-wake-lock
./bco doctor
echo "---- ./bco host --mc-port 25565   或   ./bco join 房间号 ----"
exec bash
'@
    Set-Content (Join-Path $armDir 'run-android.sh') -Value $sh -Encoding UTF8 -NoNewline
}

Write-Output '== 3. 完成 =='
Get-ChildItem $dist -Directory | ForEach-Object {
    $size = (Get-ChildItem $_.FullName -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
    Write-Output ("  {0}  {1:N1} MB" -f $_.Name, $size)
}

