# GalenQ

> **语言：** [English](README.md) | [Français](README.fr.md) | 简体中文

生物医学与学术文献检索工具，提供 CLI 与 MCP 双接口。
支持 PubMed、Europe PMC、ClinicalTrials.gov 与 OpenAlex。

## 功能特性

- **检索** — 通过关键词或 AI 语义搜索跨 4 个数据库检索
- **摘要** — 获取文章完整摘要与临床试验方案
- **排序** — 按相关性、出版日期、被引次数或近期影响力（`cited_recent`）排序
- **CLI** — 基于 System.CommandLine 的命令行界面，支持 Tab 补全
- **MCP 服务器** — 通过 stdio 暴露 `search_literature` 与 `fetch_article` 工具
- **AOT** — 原生二进制，无需 .NET 运行时

## 使用方法

```bash
# 检索文献
galenq search pubmed "asthma treatment" --max 10
galenq search europepmc "long covid" --max 20 --sort cited
galenq search openalex "machine learning" --max 5

# 跨库合并检索：并行扇出 6 个文献库，按各库相关性名次轮转交错，DOI/标题去重
galenq search all "protein folding" --max 15
galenq search all "protein folding" --databases pubmed,openalex,arxiv --json

# AI 语义搜索（仅 openalex，适合整句自然语言查询）
galenq search openalex "how does the brain predict words during conversation" --semantic

# 结构化物种约束——逐库翻译（pubmed/europepmc 走题摘词+MeSH 受控词，openalex 走题摘硬过滤），
# 且永不被自动降级丢弃；cat/cats/feline/kittens 任意形态都归一到同一物种
galenq search pubmed "stress leukogram neutrophilia" --species cats --max 10
galenq search all "panleukopenia vaccination" --species feline --max 15

# 检索临床试验
galenq search clinicaltrials "COVID-19 vaccine" --max 5

# 获取详情
galenq fetch pubmed 39737528
galenq fetch europepmc 42103518
galenq fetch clinicaltrials NCT04108377
galenq fetch openalex 10.1038/s41586-018-0094-2

# 引文滚雪球：顺着 related_works 图走下去（仅 openalex；算法近邻、相似度序——不是引用/被引列表）
galenq related openalex W3161425918
galenq related openalex 10.1038/s41586-021-03534-y --json

# 想法扩散：谁引用了这篇工作、按学科分布，跨域引用者打标（"这个想法流向了哪些学科"）
galenq cited openalex W3161425918 --max 20

# 列出支持的数据库
galenq databases

# 只检索元数据（不含摘要）
galenq search pubmed "topic" --max 5 --no-abstract
```

### 跨库合并检索（`search all`）

`galenq search all "<query>"` 并行扇出到 PubMed、Europe PMC、OpenAlex、arXiv、HAL、Internet Archive 六个文献库（ClinicalTrials.gov 是注册库、记录几乎没有 DOI，不参与合并），按各库相关性名次轮转交错合并，再跨库去重（同 DOI，或归一化标题匹配且年份相差 ≤1）。重复记录不会直接消失——保留记录会**吸收**另一方的元数据（PubMed 记录获得 OpenAlex 的引用数和学科标签，OpenAlex 记录获得 PMID），撤稿信号跨库**取或**（PubMed 的撤稿标记会传导到同一 DOI 的 OpenAlex 记录）。每条结果带 `sources` 来源（如 `[pubmed+openalex]`），合并后的学科分布即跨学科信号。单库失败降级进 `warnings[]`；全部失败退出码 **2**，合并后零结果退出码 **3**。零结果带结构化 `error_type`（`NO_RESULTS`/`NO_RESULTS_AFTER_REWRITE`/`COVERAGE_LIMITED`/`SUSPECT_SYNTAX`/`NETWORK_DEGRADED`——SUSPECT_SYNTAX 仅限可检测的分隔符缺陷，长自然语言查询不是语法错误）。`--databases pubmed,openalex` 收窄扇出范围；`--field` 按各库自己的分类体系独立解析（某库不认识则该库跳过过滤并发警告）。

## 项目结构

```
GalenQ.sln
├── GalenQ.Core/       — 共享逻辑：ILiteratureService、PubMed、Europe PMC、ClinicalTrials、OpenAlex
├── GalenQ.CLI/        — AOT 控制台应用（System.CommandLine 3.0-preview）
├── GalenQ.MCP/        — AOT MCP 服务器（ModelContextProtocol SDK）
├── GalenQ.Tests/      — xUnit 测试
└── SkillTemplate/     — AI Agent Skill 模板
    ├── evidence-based-medicine-research/  — 完整的循证研究报告工作流
    └── biomed-qa/                         — 快速生物医学问答
```

## 构建

```bash
dotnet build
dotnet test
./Publish.ps1 -Version 1.0.0   # AOT 发布
```

## 支持的数据库

| 数据库 | 覆盖范围 | API Key | 排序 |
|---|---|---|---|
| `pubmed` | 3600 万+ 生物医学引文 | 可选（3→10 req/s） | relevance, pub_date |
| `europepmc` | 4000 万+ 记录 + 预印本 | 否 | relevance, pub_date, cited |
| `clinicaltrials` | 50 万+ 临床试验 | 否 | relevance |
| `openalex` | 2.5 亿+ 学术成果 | 否（按用量计费） | relevance, pub_date, cited, cited_recent |

## 排序指南（及其陷阱）

每种排序回答的问题不同——选错会得到误导性的结果：

| 目标 | 使用 | 注意 |
|---|---|---|
| 某主题最相关的结果 | `relevance`（默认） | "相关性" = 词频匹配，**不是**重要性 |
| 最新文章 | `pub_date` | 新 ≠ 高影响力。PubMed 的 `pub_date` 是*索引*日期——一篇刚被索引的低质量期刊文章可能排在 Nature Methods 之前。见下方陷阱。 |
| 历史最高被引文章 | `cited` | 偏向**历史经典**——2015 年的文章会胜过 2025 年的。加年份（如 `2024-2026`）可限定范围。 |
| 近期高影响力工作 | `cited_recent`（openalex） | 仅限最近 3 年；先按相关性筛选再按被引重排 |

### 陷阱：`--sort pub_date` 浮上来的是刚被索引的，而非高影响力的

```bash
# ❌ 想当然的用法 —— 按索引日期排序，被低影响因子期刊主导
galenq search pubmed "bioinformatics" --max 15 --sort pub_date

# ✅ 限定顶级期刊，才能看到该领域真正的最新工作
galenq search pubmed "Nature Methods[Journal] AND bioinformatics[Title/Abstract]" --max 15 --sort pub_date

# ✅ 或用 openalex 的 cited_recent 获取该领域近期高影响力工作
galenq search openalex "bioinformatics" --max 15 --sort cited_recent
```

GalenQ **不会**默默按期刊声誉过滤（这会引入一份很快过时、且违背你本意的固定白名单）。相反，当你用 `pub_date` 排序时它会显示一条提示——请自己读期刊名称并自行判断。

## 许可证

MIT

## 致谢

本项目依赖以下免费开放的数据源：

- **PubMed** — National Center for Biotechnology Information (NCBI)，U.S. National Library of Medicine。由美国纳税人通过联邦政府拨款资助。
- **Europe PMC** — European Bioinformatics Institute (EMBL-EBI)。由欧洲纳税人通过欧盟委员会与各国研究资助机构资助。
- **ClinicalTrials.gov** — U.S. National Library of Medicine。由美国纳税人通过联邦政府拨款资助。
- **OpenAlex** — OurResearch。由 Arcadia、Alfred P. Sloan Foundation 等资助。
