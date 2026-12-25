# 统一构建脚本：按平台生成 Windows 安装包（Inno Setup 7）和 Linux AppImage
# （通过 WSL 调用 Linux 工具链，因为 NativeAOT 不能在 Windows 上交叉编译）。
#
# 示例：
#   Install\Build-Installer.ps1                              # 构建全部四个平台
#   Install\Build-Installer.ps1 -Platform win-x64            # 只构建 Windows x64 安装包
#   Install\Build-Installer.ps1 -Platform win-x64,linux-x64  # 构建指定平台
#   Install\Build-Installer.ps1 -Platform linux-x64 -Target Publish
#   Install\Build-Installer.ps1 -OutputDir D:\GKME-release -InstallDeps -Clean
#
# 默认将各平台产物收集到 Install\Output\<rid>\；某个平台失败不会中断其余
# 平台，最后会汇总结果并以非零退出码报告失败。

[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    # all（默认），或任意个：win-x64、win-arm64、linux-x64、linux-arm64。
    # 支持数组、逗号分隔字符串（如 win-x64,linux-x64）以及重复传参。
    [Alias('Platforms')]
    [string[]]$Platform = @('all'),

    # Linux 构建目标：AppImage 为发布产物；Publish 只输出发布目录。
    [ValidateSet('AppImage', 'Publish')]
    [string]$Target = 'AppImage',

    # 产物根目录；每个平台会在其下创建独立子目录。相对路径相对于仓库根目录。
    # 默认：Install\Output。
    [string]$OutputDir,

    # 保留 Install\Output\<rid>\ 中已有的文件，不先清空该平台目录。
    [switch]$KeepOutput,

    # 转发给 Linux 构建：用 apt-get 安装缺失的前置依赖（.NET 10 SDK、clang、
    # zlib1g-dev、squashfs-tools）。
    [switch]$InstallDeps,

    # 转发给 Linux 构建：删除 WSL 中的构建目录，执行完整 NativeAOT 重建。
    [switch]$Clean,

    # WSL 发行版；留空使用默认发行版。
    [string]$Distro,

    # WSL 中的 Linux 构建目录；留空使用 ~/gkme-build。
    [string]$BuildRoot,

    # Inno Setup 7 编译器（ISCC.exe）；留空自动查找。
    [string]$InnoSetupPath
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$allPlatforms = @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64')

# ---------- 解析平台参数 ----------
$selected = New-Object System.Collections.Generic.List[string]
foreach ($entry in $Platform) {
    foreach ($name in ($entry -split ',')) {
        $name = $name.Trim()
        if (-not $name) { continue }
        if ($name -eq 'all') {
            foreach ($defaultPlatform in $allPlatforms) {
                if (-not $selected.Contains($defaultPlatform)) { $selected.Add($defaultPlatform) }
            }
            continue
        }
        if ($allPlatforms -notcontains $name) {
            throw "未知平台：$name（可用：all、$($allPlatforms -join '、')）"
        }
        if (-not $selected.Contains($name)) { $selected.Add($name) }
    }
}
if ($selected.Count -eq 0) {
    throw '没有选择任何平台。'
}

if (-not $OutputDir) {
    $OutputDir = Join-Path $PSScriptRoot 'Output'
}
elseif (-not [IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path $repoRoot $OutputDir
}
$OutputDir = [IO.Path]::GetFullPath($OutputDir)

Write-Host "==> 构建平台：$($selected -join '、')"
Write-Host "==> 输出目录：$OutputDir"
Write-Host "==> 配置：$Configuration"

# ---------- Windows 安装包 ----------
function Invoke-WindowsBuild {
    param(
        [string]$Platform,
        [string]$PlatformDir
    )

    $Architecture = $Platform.Substring('win-'.Length)
    $Rid = $Platform
    $PublishDir = "$repoRoot\bin\$Configuration\net10.0-windows\$Rid\publish"

    # NativeAOT 不能交叉编译：Windows ARM64 需要安装 MSVC ARM64/ARM64EC
    # 构建工具，且每个 RID 都必须在 Windows 上构建。
    Write-Host "=== Publishing self-contained app ($Rid) ==="
    & dotnet publish "$repoRoot\GKME.csproj" `
        -c $Configuration `
        -r $Rid `
        -p:UsbipPayloadArch=$Architecture `
        --self-contained true `
        -o "$PublishDir"
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed (exit code $LASTEXITCODE)"
    }

    # AOA 属于 USB 模式的一部分，安装包必须携带 libusb 运行时（x64 还需要
    # libwdi，用于首次绑定 WinUSB）。若发布步骤漏掉任一 DLL 就直接失败，
    # 避免生成永远无法打开 AOA 设备的安装包。
    $LibUsb = Join-Path $PublishDir 'libusb-1.0.dll'
    if (-not (Test-Path -LiteralPath $LibUsb)) {
        throw "libusb-1.0.dll is missing from the publish output. AOA (USB without adb) would be unavailable."
    }
    if ($Architecture -eq 'x64') {
        $LibWdi = Join-Path $PublishDir 'libwdi.dll'
        if (-not (Test-Path -LiteralPath $LibWdi)) {
            throw "libwdi.dll is missing from the publish output. AOA WinUSB installation would be unavailable."
        }
    }
    Write-Host "AOA native dependencies: libusb-1.0.dll$(if ($Architecture -eq 'x64') { ', libwdi.dll' } else { '' })"

    # 清除 publish\web 中残留的版本控制元数据。旧版 GKME.csproj 会整仓库
    # 复制 GKME-Web（含 .git），而 PreserveNewest 不会删除旧文件；子模块的
    # .git 现在是文件，也在这里兜底清理。
    $WebPublishDir = Join-Path $PublishDir 'web'
    if (Test-Path -LiteralPath $WebPublishDir) {
        Write-Host "=== Stripping repository metadata from publish\web ==="
        foreach ($Junk in @('.git', '.github', '.vscode', '.idea', '.gitignore', '.gitattributes', 'assets\screenshots')) {
            $JunkPath = Join-Path $WebPublishDir $Junk
            if (Test-Path -LiteralPath $JunkPath) {
                Remove-Item -LiteralPath $JunkPath -Recurse -Force
                Write-Host "Removed $Junk"
            }
        }
    }

    # 查找 Inno Setup 7：两个版本都能用，优先 64 位。
    Write-Host "=== Locating Inno Setup 7 ==="
    $InnoCompiler = $InnoSetupPath
    if (-not $InnoCompiler) {
        $Candidates = @(
            "C:\Program Files\Inno Setup 7\ISCC.exe",
            "C:\Program Files (x86)\Inno Setup 7\ISCC.exe"
        )
        $InnoCompiler = $Candidates |
            Where-Object { Test-Path -LiteralPath $_ } |
            Select-Object -First 1
    }
    if (-not $InnoCompiler -or -not (Test-Path -LiteralPath $InnoCompiler)) {
        throw "Inno Setup 7 not found. Install it from https://jrsoftware.org/isdl.php or pass -InnoSetupPath."
    }
    Write-Host "Using: $InnoCompiler"

    # setup.iss 从发布目录中的 GKME.exe 读取版本号，因此只需传入发布路径，
    # 不需要版本占位符或生成额外的 .iss。
    Write-Host "=== Compiling Inno Setup installer ($Architecture) ==="
    New-Item -ItemType Directory -Path $PlatformDir -Force | Out-Null
    $OutputSuffix = "_$Architecture"
    & $InnoCompiler /Q "/O$PlatformDir" "/DBuildDir=$PublishDir" "/DSetupArch=$Architecture" "/DOutputSuffix=$OutputSuffix" "$PSScriptRoot\setup.iss"
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup compilation failed (exit code $LASTEXITCODE)"
    }
}

# ---------- Linux AppImage（WSL） ----------
function Invoke-LinuxBuild {
    param(
        [string]$Platform,
        [string]$PlatformDir
    )

    if (-not (Get-Command wsl.exe -ErrorAction SilentlyContinue)) {
        throw '找不到 wsl.exe，请先安装并初始化 WSL2：wsl --install'
    }

    $sourceParent = Split-Path -Parent $repoRoot
    if (-not (Test-Path (Join-Path $repoRoot 'GKMD\GKMD.csproj'))) {
        throw "未找到 GKMD 子模块：$repoRoot\GKMD。请先执行 git submodule update --init --recursive。"
    }

    $wslPrefix = @()
    if ($Distro) { $wslPrefix += @('-d', $Distro) }

    # 先验证 WSL 可用，避免错误淹没在长命令行中。
    & wsl.exe @wslPrefix -e true
    if ($LASTEXITCODE -ne 0) {
        throw "WSL 不可用（发行版：$(if ($Distro) { $Distro } else { '默认' })）。先运行 wsl --install 或用 -Distro 指定已安装的发行版。"
    }

    $inWslWin = Join-Path $PSScriptRoot 'Build-Linux-InWsl.sh'
    if (-not (Test-Path $inWslWin)) {
        throw "缺少 WSL 构建脚本：$inWslWin"
    }

    $inWslLinuxOut = & wsl.exe @wslPrefix -e wslpath -u $inWslWin
    if ($LASTEXITCODE -ne 0 -or -not $inWslLinuxOut) {
        throw "无法把 $inWslWin 转换为 WSL 路径。"
    }
    $inWslLinux = (@($inWslLinuxOut)[0]).Trim()

    $wslBuildArgs = @(
        "--src=$sourceParent"
        "--rid=$Platform"
        "--config=$Configuration"
        "--target=$Target"
        "--install-deps=$([int]$InstallDeps.IsPresent)"
        "--clean=$([int]$Clean.IsPresent)"
        "--copy-back=1"
        "--out=$PlatformDir"
    )
    if ($BuildRoot) { $wslBuildArgs += "--build-root=$BuildRoot" }

    Write-Host "==> Windows 侧：$sourceParent"
    Write-Host "==> WSL 内目标：$Target $Platform ($Configuration)"
    if ($InstallDeps) { Write-Host '==> 缺少的依赖会自动通过 apt-get 安装' }

    & wsl.exe @wslPrefix -e bash $inWslLinux @wslBuildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Linux 构建失败（退出码 $LASTEXITCODE）。"
    }
}

function Get-BuildArtifact {
    param(
        [string]$Platform,
        [string]$PlatformDir
    )

    if ($Target -eq 'Publish' -and $Platform -like 'linux-*') {
        $publishOut = Join-Path $PlatformDir "publish-$Platform"
        if (Test-Path -LiteralPath $publishOut -PathType Container) {
            return Get-Item -LiteralPath $publishOut
        }
        return $null
    }

    $extension = if ($Platform -like 'win-*') { '.exe' } else { '.AppImage' }
    return Get-ChildItem -LiteralPath $PlatformDir -File -Recurse |
        Where-Object { $_.Extension -eq $extension } |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
}

# ---------- 逐平台构建 ----------
$results = New-Object System.Collections.Generic.List[object]

foreach ($targetPlatform in $selected) {
    $platformDir = Join-Path $OutputDir $targetPlatform
    if (-not $KeepOutput -and (Test-Path -LiteralPath $platformDir)) {
        Remove-Item -LiteralPath $platformDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $platformDir -Force | Out-Null

    Write-Host ''
    Write-Host "===== [$targetPlatform] =====" -ForegroundColor Cyan
    $watch = [Diagnostics.Stopwatch]::StartNew()

    try {
        if ($targetPlatform -like 'win-*') {
            Invoke-WindowsBuild -Platform $targetPlatform -PlatformDir $platformDir
        }
        else {
            Invoke-LinuxBuild -Platform $targetPlatform -PlatformDir $platformDir
        }

        $artifact = Get-BuildArtifact -Platform $targetPlatform -PlatformDir $platformDir
        if (-not $artifact) {
            $expected = if ($targetPlatform -like 'win-*') { '*.exe' } elseif ($Target -eq 'Publish') { "publish-$targetPlatform" } else { '*.AppImage' }
            throw "构建脚本结束但 $platformDir 中没有产物（$expected）。"
        }

        if ($artifact.PSIsContainer) {
            $bytes = (Get-ChildItem -LiteralPath $artifact.FullName -File -Recurse |
                Measure-Object -Property Length -Sum).Sum
        }
        else {
            $bytes = $artifact.Length
        }

        $results.Add([pscustomobject]@{
            Platform = $targetPlatform
            Status   = '成功'
            Size     = '{0:N1} MB' -f ($bytes / 1MB)
            Artifact = $artifact.FullName
            Seconds  = [int]$watch.Elapsed.TotalSeconds
        })
    }
    catch {
        $results.Add([pscustomobject]@{
            Platform = $targetPlatform
            Status   = '失败'
            Size     = ''
            Artifact = $_.Exception.Message
            Seconds  = [int]$watch.Elapsed.TotalSeconds
        })
        Write-Warning "$targetPlatform 构建失败：$($_.Exception.Message)"
    }
}

Write-Host ''
Write-Host '===== 构建结果 =====' -ForegroundColor Cyan
$results | Format-Table Platform, Status, Size, Seconds -AutoSize | Out-String -Width 120 | Write-Host

$failed = @($results | Where-Object { $_.Status -eq '失败' })
if ($failed.Count -gt 0) {
    Write-Host '失败详情：' -ForegroundColor Yellow
    foreach ($item in $failed) {
        Write-Host "  $($item.Platform): $($item.Artifact)" -ForegroundColor Yellow
    }
    throw "$($failed.Count) 个平台构建失败。"
}

Write-Host "全部成功，产物位于 $OutputDir" -ForegroundColor Green
