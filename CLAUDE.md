# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

GalenQ 是一个 MCP + CLI 双接口的 .NET 项目，用于检索公开医学、生物、药学文献数据库（PubMed、Europe PMC、ClinVar）。支持搜索文献、获取摘要等。

## 环境要求

Windows 上 clone 后需确保符号链接可用：

```bash
git config --global core.symlinks true
```

否则 `SkillTemplate/*/ref/` 符号链接会失效。

## 构建与测试

```bash
dotnet build                    # 构建整个解决方案
dotnet test                     # 运行所有测试
dotnet test --filter "PubMed"   # 运行特定测试
./Publish.ps1 -Version 1.0.0   # AOT 发布当前平台产物
```

## 项目结构

```
GalenQ.sln
├── GalenQ.Core/                    # 类库 — 共享逻辑层
│   └── src/
│       ├── Literature/             # ILiteratureService 接口 + 统一模型
│       ├── PubMed/                 # PubMedService (NCBI E-utilities)
│       ├── EuropePmc/              # EuropePmcService (EMBL-EBI)
│       ├── OpenAlex/               # OpenAlexService (OurResearch)
│       ├── ClinicalTrials/         # ClinicalTrialsService (NLM)
│       └── ClinVar/                # ClinVarService (NCBI E-utilities)
├── GalenQ.CLI/                     # AOT 控制台应用 (System.CommandLine 3.0-preview)
├── GalenQ.MCP/                     # AOT MCP 服务器 (ModelContextProtocol SDK)
├── GalenQ.Tests/                   # xUnit 测试
├── SkillTemplate/                  # Agent Skill 模板（循证研究工作流）
│   └── SKILL.md
├── Publish.ps1                     # 发布脚本，输出到 Publish/<Version>/<rid>/{CLI,MCP,Skill}/

```

## 数据库架构

`ILiteratureService` 定义了统一接口（SearchAsync / FetchArticleAsync），每个数据库一个实现：

| 数据库 | 实现 | API 类型 | 是否需要 Key |
|--------|------|---------|-------------|
| PubMed | `PubMedService` | NCBI E-utilities (esearch + efetch XML) | 可选（3 req/s → 10 req/s） |
| Europe PMC | `EuropePmcService` | EMBL-EBI REST API (JSON) | 否 |
| OpenAlex | `OpenAlexService` | OpenAlex REST API (JSON) | 否 |
| ClinicalTrials | `ClinicalTrialsService` | ClinicalTrials.gov v2 API (JSON) | 否 |
| ClinVar | `ClinVarService` | NCBI E-utilities (esearch + esummary JSON) | 可选（3 req/s → 10 req/s） |

搜索走两步：先 ESearch 取 ID 列表，再 EFetch/ESummary 取详情。Europe PMC 一步返回完整结果。

## CLI 用法

```bash
galenq search pubmed "<query>" --max 20 --sort pub_date
galenq fetch pubmed <pmid>
galenq search europepmc "<query>" --max 20
galenq fetch europepmc <pmid>
galenq search clinvar "TP53 R175H"
galenq fetch clinvar <id>
galenq databases
```

## MCP 工具

- `search_literature(database, query, maxResults, sort)` → 搜索带摘要的文章列表
- `fetch_article(database, id)` → 获取单篇完整摘要

## 关键约定

- **AOT 编译**：CLI 和 MCP 使用 `<PublishAot>true</PublishAot>`，Core 作为库不直接 AOT
- **MCP 通信**：stdio 传输，所有日志输出到 stderr，stdout 专用于 MCP 协议
- **JSON 序列化**：PubMed 使用 `[JsonSerializable]` 源码生成器（AOT 兼容），Europe PMC 使用 `JsonDocument` 手动解析
- **System.CommandLine**：3.0-preview API，使用 `SetAction` + `ParseResult.GetValue` 模式，入口通过 `rootCommand.Parse(args).InvokeAsync()`

