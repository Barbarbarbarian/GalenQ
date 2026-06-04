# GalenQ

生物医学学术文献检索工具。提供 CLI 命令行和 MCP Server 双接口，支持检索 PubMed 和 Europe PMC 数据库，获取文献摘要。

## 功能

- **搜索文献** — 通过关键词搜索 PubMed / Europe PMC，返回标题、作者、期刊、摘要
- **获取摘要** — 通过 PMID 获取单篇文献的完整摘要
- **CLI 接口** — System.CommandLine 命令行解析，支持管道和脚本化
- **MCP Server** — 通过 stdio 暴露 `search_literature` 和 `fetch_article` 工具，可供 AI 客户端调用
- **AOT 编译** — 原生二进制发布，无需 .NET Runtime

## 用法

```bash
# 搜索文献
galenq search pubmed "asthma treatment" --max 10
galenq search europepmc "long covid" --max 20 --sort cited

# 获取摘要
galenq fetch pubmed 39737528
galenq fetch europepmc 42103518

# 列出支持的数据库
galenq databases
```

## 项目结构

```
GalenQ.sln
├── GalenQ.Core/       — 核心逻辑层：ILiteratureService 接口 + PubMed/Europe PMC 实现
├── GalenQ.CLI/        — AOT 控制台应用（System.CommandLine 3.0-preview）
├── GalenQ.MCP/        — AOT MCP Server（ModelContextProtocol SDK）
└── GalenQ.Tests/      — xUnit 测试
```

## 构建

```bash
dotnet build
dotnet test
./Publish.ps1 -Version 1.0.0   # AOT 发布
```

## 许可证

MIT

## Acknowledgements

This project relies on the following freely available data sources:

- **PubMed** — National Center for Biotechnology Information (NCBI), U.S. National Library of Medicine. Funded by U.S. taxpayers through federal government appropriations.
- **Europe PMC** — European Bioinformatics Institute (EMBL-EBI). Funded by European taxpayers through the European Commission and national research funders.
- **ClinicalTrials.gov** — U.S. National Library of Medicine. Funded by U.S. taxpayers through federal government appropriations.
- **OpenAlex** — OurResearch. Funded by Arcadia, the Alfred P. Sloan Foundation, and others.
