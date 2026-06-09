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

        # 遍历 SkillTemplate 下所有 skill，逐个部署
        $skillTemplateRoot = Join-Path $root "SkillTemplate"
        if (Test-Path $skillTemplateRoot) {
            Get-ChildItem -Directory $skillTemplateRoot | ForEach-Object {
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
                    $osName = if ($rid.StartsWith('win')) { "windows" }
                              elseif ($rid.StartsWith('osx')) { "macos" }
                              else { "linux" }
                    $binName = if ($rid.StartsWith('win')) { "GalenQ.exe" } else { "GalenQ" }
                    $content = (Get-Content $skillMd -Raw) -replace '__OS__', $osName -replace '__BIN__', $binName
                    Set-Content -Path (Join-Path $skillDir "SKILL.md") -Value $content -NoNewline
                }

                $skillRefDir = Join-Path $_.FullName "ref"
                if (Test-Path $skillRefDir) {
                    $destRefDir = Join-Path $skillDir "ref"
                    New-Item -ItemType Directory -Path $destRefDir -Force | Out-Null
                    Copy-Item "$skillRefDir/*" $destRefDir -Recurse -Force
                }
            }
        }

        # Unix 上加可执行权限
        if (-not $rid.StartsWith('win') -and -not $IsWindows) {
            $cliExe = Get-ChildItem -File $cliDir | Select-Object -First 1
            if ($cliExe) { chmod +x $cliExe.FullName }
            Get-ChildItem -Directory $skillTemplateRoot | ForEach-Object {
                $skillCliExe = Get-ChildItem -File (Join-Path $dest $_.Name "bin") | Select-Object -First 1
                if ($skillCliExe) { chmod +x $skillCliExe.FullName }
            }
        }
    }

    # 显示产物结构
    Write-Host "`n  --- 产物结构 ---" -ForegroundColor DarkGray
    Write-Host "  $ridVersionDir/" -ForegroundColor DarkGray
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
            Write-Host "      │   └── openalex.md" -ForegroundColor DarkGray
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
