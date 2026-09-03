#!/usr/bin/env pwsh
<#
.SYNOPSIS
    发布 GalenQ（MCP Server + CLI + Skill）当前平台 AOT 产物。

.PARAMETER Version
    版本号，格式 x.y.z（如 1.0.0）。可选，默认从 Directory.Build.props 读取。
#>
[CmdletBinding()]
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# 版本号来源：参数 > Directory.Build.props
if (-not $Version) {
    $buildProps = Join-Path $root "Directory.Build.props"
    if (Test-Path $buildProps) {
        $xml = [xml](Get-Content $buildProps)
        $Version = $xml.Project.PropertyGroup.Version
    }
}

# 验证版本号格式（支持 v 前缀）
if ($Version -match '^v?\d+\.\d+\.\d+$') {
    $Version = $Version -replace '^v', ''
} else {
    Write-Error "版本号格式错误: '$Version'，期望 x.y.z（如 1.0.0）或 vx.y.z"
    exit 1
}

# 自动检测当前平台 RID
$rid = if ($IsWindows -or $env:OS -eq 'Windows_NT') {
    'win-x64'
} elseif ($IsMacOS) {
    'osx-arm64'
} else {
    'linux-x64'
}

$projects = @(
    @{ Name = 'GalenQ.MCP'; Path = 'GalenQ.MCP/GalenQ.MCP.csproj'; Exe = 'GalenQ-MCP' }
    @{ Name = 'GalenQ.CLI'; Path = 'GalenQ.CLI/GalenQ.CLI.csproj'; Exe = 'GalenQ' }
)

$publishDir    = Join-Path $root 'Publish'
$versionDir    = Join-Path $publishDir $Version
$latestDir     = Join-Path $publishDir 'Latest'
$ridVersionDir = Join-Path $versionDir $rid
$ridLatestDir  = Join-Path $latestDir $rid

$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
$successCount = 0
$failCount = 0

# Windows 上工具句柄延迟释放会偶发 IOException（本仓库已多次踩中），复制带重试
function Copy-WithRetry {
    param($Src, $Dst, [int]$Max = 5)
    for ($i = 0; $i -lt $Max; $i++) {
        try { Copy-Item $Src $Dst -Recurse -Force -ErrorAction Stop; return }
        catch { Start-Sleep -Milliseconds 400 }
    }
    Copy-Item $Src $Dst -Recurse -Force  # 最后一次不再吞错，让真实失败浮出
}

Write-Host "=== $rid ===" -ForegroundColor Cyan

# 收集可执行文件路径
$exePaths = @{}

foreach ($proj in $projects) {
    $projPath = Join-Path $root $proj.Path
    $projDir = Split-Path $projPath -Parent
    $label = "$($proj.Name) ($rid)"

    Write-Host "  发布 $label ..." -NoNewline

    try {
        # 清理 AOT 中间文件，避免 linker PDB 冲突
        $nativeDir = Join-Path $projDir "obj/Release/net10.0/$rid/native"
        Remove-Item "$nativeDir/*" -Recurse -Force -ErrorAction SilentlyContinue

        dotnet publish $projPath -c Release -r $rid --nologo -v quiet 2>$null
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish 返回退出码 $LASTEXITCODE"
        }

        # 定位产物目录
        $publishOutput = Join-Path $projDir "bin/Release/net10.0/$rid/publish"

        # 确定可执行文件名
        $exeName = if ($rid.StartsWith('win')) { "$($proj.Exe).exe" } else { $proj.Exe }
        $exePath = Join-Path $publishOutput $exeName

        if (-not (Test-Path $exePath)) {
            throw "未找到产物: $exePath"
        }

        $exePaths[$proj.Name] = $exePath

        $size = (Get-Item $exePath).Length
        $sizeMB = [math]::Round($size / 1MB, 1)
        Write-Host " OK ($sizeMB MB)" -ForegroundColor Green
        $successCount++
    }
    catch {
        Write-Host " 失败" -ForegroundColor Red
        Write-Host "    $_" -ForegroundColor Red
        $failCount++
    }
}

# 构建平台目录结构
if ($successCount -gt 0) {
    foreach ($dest in @($ridVersionDir, $ridLatestDir)) {
        # 确保版本根目录存在（后续子目录在各自创建，但 LICENSE 要先落在根上）
        New-Item -ItemType Directory -Path $dest -Force | Out-Null

        # LICENSE —— MIT 要求再分发时附带版权与许可证文本。放在版本根，随整个目录打包，
        # 确保每个平台压缩包（zip/tar.gz）都含一份。
        $licenseSrc = Join-Path $root "LICENSE"
        if (Test-Path $licenseSrc) {
            Copy-Item $licenseSrc (Join-Path $dest "LICENSE") -Force
        }

        # CLI
        $cliDir = Join-Path $dest "CLI"
        New-Item -ItemType Directory -Path $cliDir -Force | Out-Null
        if ($exePaths.ContainsKey('GalenQ.CLI')) {
            $cliExeName = Split-Path $exePaths['GalenQ.CLI'] -Leaf
            Copy-Item $exePaths['GalenQ.CLI'] (Join-Path $cliDir $cliExeName) -Force
        }

        # MCP
        $mcpDir = Join-Path $dest "MCP"
        New-Item -ItemType Directory -Path $mcpDir -Force | Out-Null
        if ($exePaths.ContainsKey('GalenQ.MCP')) {
            $mcpExeName = Split-Path $exePaths['GalenQ.MCP'] -Leaf
            Copy-Item $exePaths['GalenQ.MCP'] (Join-Path $mcpDir $mcpExeName) -Force
        }

        # 遍历 SkillTemplate 下所有 skill，逐个部署。只有含 SKILL.md 的子目录才算 skill ——
        # SkillTemplate 下可能有共享的 ref/ 等非 skill 目录，必须跳过，否则会被误当作 skill 打包。
        $skillTemplateRoot = Join-Path $root "SkillTemplate"
        if (Test-Path $skillTemplateRoot) {
            Get-ChildItem -Directory $skillTemplateRoot | ForEach-Object {
                # 跳过非 skill 目录（如共享的 ref/）
                if (-not (Test-Path (Join-Path $_.FullName "SKILL.md"))) { return }

                $skillName = $_.Name
                $skillDir = Join-Path $dest $skillName
                $skillBinDir = Join-Path $skillDir "bin"
                New-Item -ItemType Directory -Path $skillBinDir -Force | Out-Null

                if ($exePaths.ContainsKey('GalenQ.CLI')) {
                    $cliExeName = Split-Path $exePaths['GalenQ.CLI'] -Leaf
                    Copy-Item $exePaths['GalenQ.CLI'] (Join-Path $skillBinDir $cliExeName) -Force
                }

                $skillMd = Join-Path $_.FullName "SKILL.md"
                if (Test-Path $skillMd) {
                    $osName = if ($rid.StartsWith('win')) { '"win32", "windows"' }
                              elseif ($rid.StartsWith('osx')) { '"darwin", "macos"' }
                              else { '"linux"' }
                    # 必须显式 UTF-8：PS 5.1 的 Get-Content/Set-Content 对无 BOM 文件按 ANSI
                    # 读写，中文经 GBK round-trip 会静默丢字节（内容相关，时好时坏）。
                    # .NET ReadAllText 默认 UTF-8；WriteAllText 用无 BOM 编码（YAML 前忌 BOM）。
                    $content = [IO.File]::ReadAllText($skillMd) -replace '__OS__', $osName
                    [IO.File]::WriteAllText((Join-Path $skillDir "SKILL.md"), $content, (New-Object System.Text.UTF8Encoding($false)))
                }

                $skillRefDir = Join-Path $_.FullName "ref"
                if (Test-Path $skillRefDir) {
                    $destRefDir = Join-Path $skillDir "ref"
                    New-Item -ItemType Directory -Path $destRefDir -Force | Out-Null
                    Copy-WithRetry "$skillRefDir/*" $destRefDir
                }

                # 术语表等静态资源（glossary/ → ../glossary 目录符号链接，与 ref 同模式）
                $skillGlossaryDir = Join-Path $_.FullName "glossary"
                if (Test-Path $skillGlossaryDir) {
                    $destGlossaryDir = Join-Path $skillDir "glossary"
                    New-Item -ItemType Directory -Path $destGlossaryDir -Force | Out-Null
                    Copy-WithRetry "$skillGlossaryDir/*" $destGlossaryDir
                }
            }
        }

        # Unix 上加可执行权限。tar.gz 打包时需要权限位已设置才能被记录下来，
        # 所以这里必须对每个可执行二进制显式 chmod（CLI、MCP、以及各 skill 包内的 bin）。
        if (-not $rid.StartsWith('win') -and -not $IsWindows) {
            foreach ($exe in @(
                (Join-Path $cliDir $cliExeName),
                (Join-Path $mcpDir $mcpExeName)
            )) {
                if ($exe -and (Test-Path $exe)) { chmod +x $exe }
            }
            Get-ChildItem -Directory $skillTemplateRoot | ForEach-Object {
                $skillCliExe = Join-Path $dest $_.Name "bin" $cliExeName
                if (Test-Path $skillCliExe) { chmod +x $skillCliExe }
            }
        }
    }

    # 显示产物结构
    Write-Host "`n  --- 产物结构 ---" -ForegroundColor DarkGray
    Write-Host "  $ridVersionDir/" -ForegroundColor DarkGray
    Write-Host "  ├── LICENSE" -ForegroundColor DarkGray
    Write-Host "  ├── CLI/" -ForegroundColor DarkGray
    Write-Host "  │   └── GalenQ.exe" -ForegroundColor DarkGray
    Write-Host "  ├── MCP/" -ForegroundColor DarkGray
    Write-Host "  │   └── GalenQ-MCP.exe" -ForegroundColor DarkGray
    $skillTemplateRoot = Join-Path $root "SkillTemplate"
    if (Test-Path $skillTemplateRoot) {
        Get-ChildItem -Directory $skillTemplateRoot | ForEach-Object {
            Write-Host "  └── $($_.Name)/" -ForegroundColor DarkGray
            Write-Host "      ├── bin/" -ForegroundColor DarkGray
            Write-Host "      │   └── GalenQ.exe" -ForegroundColor DarkGray
            Write-Host "      ├── ref/" -ForegroundColor DarkGray
            Write-Host "      │   ├── pubmed.md" -ForegroundColor DarkGray
            Write-Host "      │   ├── europepmc.md" -ForegroundColor DarkGray
            Write-Host "      │   ├── clinicaltrials.md" -ForegroundColor DarkGray
            Write-Host "      │   ├── openalex.md" -ForegroundColor DarkGray
            Write-Host "      │   ├── arxiv.md" -ForegroundColor DarkGray
            Write-Host "      │   └── hal.md" -ForegroundColor DarkGray
            Write-Host "      └── SKILL.md" -ForegroundColor DarkGray
        }
    }
}

$stopwatch.Stop()

Write-Host "`n--- 构建摘要 ---" -ForegroundColor Yellow
Write-Host "  版本:   $Version"
Write-Host "  RID:    $rid"
Write-Host "  成功:   $successCount"
if ($failCount -gt 0) {
    Write-Host "  失败:   $failCount" -ForegroundColor Red
}
Write-Host "  耗时:   $([math]::Round($stopwatch.Elapsed.TotalSeconds, 1))s"
Write-Host "  产物:   $ridVersionDir"
Write-Host "  Latest: $ridLatestDir"

if ($failCount -gt 0) { exit 1 }
