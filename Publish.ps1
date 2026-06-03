#!/usr/bin/env pwsh
<#
.SYNOPSIS
    发布 GalenQ（MCP Server + CLI）当前平台 AOT 产物。

.PARAMETER Version
    版本号，格式 x.y.z（如 1.0.0）。必选。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# 验证版本号格式
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    Write-Error "版本号格式错误: '$Version'，期望 x.y.z（如 1.0.0）"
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

foreach ($proj in $projects) {
    $projPath = Join-Path $root $proj.Path
    $projDir = Split-Path $projPath -Parent
    $label = "$($proj.Name) ($rid)"

    Write-Host "  发布 $label ..." -NoNewline

    try {
        # 清理 AOT 中间文件，避免 linker PDB 冲突
        $nativeDir = Join-Path $root $projDir "obj/Release/net10.0/$rid/native"
        Remove-Item "$nativeDir/*" -Recurse -Force -ErrorAction SilentlyContinue

        dotnet publish $projPath -c Release -r $rid --nologo -v quiet 2>$null
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish 返回退出码 $LASTEXITCODE"
        }

        # 定位产物目录
        $publishOutput = Join-Path $root (Split-Path $proj.Path -Parent) |
                         Join-Path -ChildPath "bin/Release/net10.0/$rid/publish"

        # 确定可执行文件名
        $exeName = if ($rid.StartsWith('win')) { "$($proj.Exe).exe" } else { $proj.Exe }
        $exePath = Join-Path $publishOutput $exeName

        if (-not (Test-Path $exePath)) {
            throw "未找到产物: $exePath"
        }

        # AOT 编译产物为单文件，无需额外复制原生库
        # 复制到版本目录和 Latest 目录
        foreach ($dest in @($ridVersionDir, $ridLatestDir)) {
            New-Item -ItemType Directory -Path $dest -Force | Out-Null
            Copy-Item $exePath $dest -Force
        }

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
