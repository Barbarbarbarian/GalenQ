# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

GalenQ 是一个 MCP + CLI 双接口的 .NET 项目模板/框架，用于访问公开医学、生物、药学相关的在线数据库文献信息（检索条目、获取摘要、全文、citation 等）。

## 构建与测试

```bash
# 构建整个解决方案
dotnet build

# 运行测试
dotnet test

# 发布当前平台 AOT 产物
./Publish.ps1 -Version 1.0.0

# 从模板生成新项目
dotnet new mcp-cli -n MyProject -o ../MyProject
```

## 项目结构

```
GalenQ.sln
├── GalenQ.Core/           # 类库 — 共享逻辑层（数据库访问、业务逻辑等）
├── GalenQ.CLI/            # AOT 控制台应用 — 命令行入口（System.CommandLine）
├── GalenQ.MCP/            # AOT MCP 服务器 — 通过 stdio 传输暴露工具（ModelContextProtocol SDK）
└── GalenQ.Tests/          # xUnit 测试项目 — 引用 GalenQ.Core
```

## 模板系统

本项目也是 `dotnet new` 模板（shortName: `mcp-cli`）。`sourceName` 为 `GalenQ`，`dotnet new mcp-cli -n MyApp` 时会自动替换所有文件名和内容中的 `GalenQ`。

## 关键约定

- **AOT 编译**：CLI 和 MCP 均使用 `<PublishAot>true</PublishAot>`，附带 `<InvariantGlobalization>true</InvariantGlobalization>`
- **MCP 通信**：MCP 服务器通过 stdio 传输，所有日志输出到 stderr，stdout 专用于 MCP 协议
- **CLI 参数解析**：使用 `System.CommandLine` (3.0.0-preview)
- **发布**：通过 `Publish.ps1` 脚本自动化，产物输出到 `Publish/{Version}/{rid}/` 和 `Publish/Latest/{rid}/`

## 源文件说明

- 默认顶级语句入口（`Program.cs`），不使用 `Main` 方法
- 使用文件范围的命名空间声明（`namespace GalenQ.Core;`）
- 启用 `<ImplicitUsings>` 和 `<Nullable>`
- 项目目标是 `net10.0`
