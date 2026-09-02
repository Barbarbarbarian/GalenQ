---
name: "biomed-qa"
description: "快速回答用户关于健康、生命科学的疑问——搜索文献、提取证据、直接回答，不做完整报告"
metadata:
  openclaw:
    emoji: "🔍"
    os: [__OS__]
read_when:
  - User asks a specific health or biomedical question
  - User wants evidence for/against a medical claim
  - Need to quickly check what research says about a topic
  - User wants to know if their knowledge on a health topic is current
  - If user asks for a comprehensive evidence report, use evidence-based-medicine-research instead
---

# Biomedical Q&A

> **CLI 工具路径：** 本 Skill 目录下的 `bin/GalenQ` 或 `bin/GalenQ.exe`。
> 所有 `galenq` 命令均通过 `bin/GalenQ` 执行。
> **查询语法：** 各数据库的详细查询语法见本目录下的 `ref/`（按数据库拆分）。
>
> **数据来源：** 各子命令直接调用对应数据库的官方 API——
> - `pubmed` → NCBI E‑utilities（PubMed）
> - `europepmc` → EMBL‑EBI Europe PMC RESTful API
> - `clinicaltrials` → ClinicalTrials.gov v2 API
> - `openalex` → OpenAlex API（OurResearch）
> 结果即官方原始数据。少量增强以避免误导：未加字段限定的词自动限定到标题+摘要（`--fields tiab` 默认，`--fields all` 退回全字段；openalex 同样把年份转硬过滤、附引用计数、提供 `--sort cited_recent`）。撤稿/关注表达文献在标题后标记 `[RETRACTED]`/`[EXPRESSION OF CONCERN]`（pubmed/europepmc；openalex 无撤稿数据）。openalex 额外暴露学科维度：逐条 topic/field/domain、`Fields:` 分布行、`--field` 学科锚定与 `related_works`（跨学科联系发现）。`--explain` 查看改写，`--json` 结构化输出，`--exclude-journal` 排除上一轮发现的垃圾期刊（刊名需按输出原样复制）。

## 工作流

## 检索语法参考

### 关键词技巧

```bash
# 引号精确匹配（推荐）
bin/GalenQ search pubmed '"asthma" treatment' --max 10

# PubMed 字段标签过滤
[sb]  系统综述    bin/GalenQ search pubmed "asthma systematic review[sb]"
[ti]  标题中搜索  bin/GalenQ search pubmed "vaccine[ti]"
[au]  作者搜索    bin/GalenQ search pubmed "smith[au]"

# 布尔运算 AND / OR / NOT（需大写）
bin/GalenQ search pubmed "(asthma OR wheezing) AND children NOT infant"
```

### 结果量诊断

| 结果数 | 含义 | 调整 |
|---|---|---|
| > 1 万 | 查询太宽 | 加引号或限定字段 |
| 1K–1 万 | 适中 | 可用 `--sort cited` |
| < 100 | 可能过窄 | 简化关键词 |
| 0 | 无匹配 | 简化查询、换数据库或用 `--offset` 翻页 |

### 数据库选择指南

| 场景 | 首选 | 备选 |
|---|---|---|
| 临床医学 / 生物医学 | pubmed | europepmc |
| 需要全文链接 | europepmc | — |
| 跨学科 / 引用分析 | openalex | — |
| 语义搜索（自然语言描述） | openalex --semantic | — |
| 临床试验 | clinicaltrials | — |
| 没有结果时 | 换另一个数据库重试 | 简化关键词再试 |

### Step 1: 理解问题 → 拆解检索策略

将用户问题分解为可检索的关键概念：

- 核心概念 → 用引号精确搜索
- 证据类型 → 需要系统综述还是最新研究？
- 数据库选择 → 参考上方表格

### Step 2: 检索

```bash
# 找系统综述或荟萃分析（首选）
bin/GalenQ search pubmed "(<topic>) AND systematic review[sb]" --max 5

# 找最新研究（按日期排序）
bin/GalenQ search pubmed "(<topic>)" --max 5 --sort pub_date

# 按引用数找高影响力论文（精确查询时使用）
bin/GalenQ search openalex '"<specific topic>"' --max 5 --sort cited

# 找近期高影响力论文（避免历史经典霸榜，限近 3 年）
bin/GalenQ search openalex '"<specific topic>"' --max 5 --sort cited_recent

# 语义搜索（适合自然语言描述）
bin/GalenQ search openalex "<paragraph description>" --max 5 --semantic

# 临床试验
bin/GalenQ search clinicaltrials "<condition>" --max 5

# 翻页（跳过前 N 条）
bin/GalenQ search pubmed "<topic>" --max 10 --offset 10

# 排除上一轮发现的垃圾期刊（试错-修正闭环；刊名从上一轮输出原样复制）
bin/GalenQ search pubmed "<topic>" --max 10 --exclude-journal "<journal A>,<journal B>"

# 按 PMID 拉取详情
bin/GalenQ fetch pubmed 12345678

# 批量拉取（逗号分隔 + 首个 PMID 作为占位）
bin/GalenQ fetch pubmed --pmids 12345678,87654321 12345678
```

### Step 3: 评估证据

**每条搜索结果要问：**

| 检查项 | 判断标准 | 怎么办 |
|---|---|---|
| **研究设计** | 系统综述 > RCT > 队列研究 > 病例对照 > 动物实验 | 证据等级低时在回答中注明局限性，不当作结论使用 |
| **样本量** | 越大越可信 | 样本过小（如 < 30）的结论注明"需更大规模研究验证" |
| **一致性** | 多项研究结论是否一致？ | 不一致时如实说明争议，给出正反两方证据强度 |
| **时效性** | 5 年内？10 年以上可能过时 | 过时的研究不做主要结论，优先引用近 5 年文献 |
| **利益冲突** | 企业资助的研究更可能得出有利结论 | 文内引用后标注 `[企业资助]`；同类结论优先引用独立研究

### Step 4: 回答

**对非专业用户，回答要通俗易懂：**
- 开头用大白话直接回答，先说结论
- 专业术语首次出现时紧跟简短解释，避免堆砌
- 复杂概念用类比帮助理解
- 回答后如有必要再给出更详细的信息供用户选择深入了解

回答时遵循此结构：

```
## 问题: <用户原始问题>

### 简单来说
<1-2 句大白话总结>

### 研究是怎么说的
<2-4 句话概括当前研究结论，尽量少用术语>

### 关键研究
- <Author (Year)> — <期刊> — <1 句核心发现> — PMID: <XX>

### 证据强度判断
★★★ 证据充分 / ★★☆ 有一定证据 / ★☆☆ 证据有限 / ⚠️ 有争议

### 需要注意
<如果有什么未知或不确定的，明确说明>
```

**回答后主动询问：**
- 如果只检索了一个数据库 → 询问是否需要换其他数据库补充（如 clinicaltrials 找试验、openalex 做跨学科验证）
- 如果仅使用默认排序 → 询问是否需要按日期排序看最新研究，或按引用数排序看高影响力论文（注意区分 `--sort cited` 历史经典 vs `--sort cited_recent` 近期高影响）

**统计术语表（用户辅助材料）：** 回答中出现 RCT/OR/RR/HR/CI/NNT/灵敏度等统计与流行病学术语、且用户表现出困惑时，可告知用户打开本目录 `glossary/epidemiology.html`（自包含响应式网页，以吸烟与健康为贯穿案例）。页面首卡「五问读数法」是给外行的推荐入口（设计→度量→精确度→证据强度→因果的阅读顺序）；内容含 RCT 与四类研究设计对照、RR/OR/HR 与绝对风险度量（ARR/NNT）、置信区间/P 值、诊断四元组、证据金字塔与 GRADE、混杂偏倚与 Bradford Hill 因果准则，各卡均附常见误读。该文件可直接复制给用户或用浏览器打开。

## 原则

- **先搜后写** — 不靠模型训练数据回答
- **负面结论同样重要** — "没有证据"也是答案
- **不确定就说不知道** — 证据不足时明确说明，不强行给出结论
- **不做诊断** — 涉及具体疾病或治疗的问题需标注"请咨询医生"
- **语言要平实** — 假设用户没有专业背景，用通俗语言解释，避免术语堆砌
- **术语解释** — 专业术语在当前会话首次出现时给出简短解释；如果同一会话中先前已解释过，不再重复
- **统计表述要防误读** — 引用统计结果时注明绝对风险数值（不仅说"降低 50%"，也要说"从 2/10000 降到 1/10000"）；区分相关与因果；说明 p 值不等于效应大小
