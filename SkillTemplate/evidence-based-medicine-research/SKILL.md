---
name: "evidence-based-medicine-research"
description: "从零到完成的循证研究报告全流程——选题→初稿→检索验证→补全"
metadata:
  openclaw:
    emoji: "📋"
    os: [__OS__]
read_when:
  - Starting a new evidence-based research report
  - User asks for a structured review of any health/medical topic
  - Need to produce a consumer-facing evidence summary
---

# 循证研究报告工作流

> **CLI 工具路径：** 本 Skill 目录下的 `bin/GalenQ`（或 `bin/GalenQ.exe`）是文献检索 CLI。
> 所有 `galenq` 命令均通过 `bin/GalenQ` 执行。
> **按库入口（busybox）：** `bin/GalenQ install-links <dir>` 生成 `pubmed.exe` 等按库入口（等价 `search <db>`，自带 `--help`）；pubmed 入口额外支持 `--pubtype "Randomized Controlled Trial; Meta-Analysis"`（多值概念内 OR）与 `--mesh "MeSH Heading"`——按证据等级直接过滤的推荐路径。
> **数据来源：** 各子命令直接调用对应数据库的官方 API——
> > - `pubmed` → NCBI E‑utilities（PubMed）
> > - `europepmc` → EMBL‑EBI Europe PMC RESTful API
> > - `clinicaltrials` → ClinicalTrials.gov v2 API
> > - `openalex` → OpenAlex API（OurResearch）
> > 结果即官方原始数据。少量增强以避免误导：未加字段限定的词自动限定到标题+摘要（`--fields tiab` 默认，`--fields all` 退回全字段；openalex 同样把年份转硬过滤、附引用计数、提供 `--sort cited_recent`）。撤稿/关注表达文献在标题后标记 `[RETRACTED]`/`[EXPRESSION OF CONCERN]`（pubmed/europepmc；openalex 无撤稿数据）。openalex 额外暴露学科维度：逐条 topic/field/domain、`Fields:` 分布行、`--field` 学科锚定与 `related_works`（跨学科联系发现）。`--explain` 查看改写，`--json` 结构化输出，`--exclude-journal` 排除上一轮发现的垃圾期刊（刊名需按输出原样复制）。
>
> **限流注意：** 不要同时对同一数据库发起超过 3 个并发检索，防止触发 API 限流。
> **查询语法：** 各数据库的详细查询语法见本目录下的 `ref/`（按数据库拆分）。

## 检索策略参考

### 关键词技巧

```bash
# 引号精确匹配（推荐）
bin/GalenQ search pubmed '"long covid" treatment' --max 10

# PubMed 字段标签过滤
[sb]  系统综述    bin/GalenQ search pubmed "asthma systematic review[sb]"
[ti]  标题中搜索  bin/GalenQ search pubmed "vaccine[ti]"
[au]  作者搜索    bin/GalenQ search pubmed "smith[au]"

# 布尔运算 AND / OR / NOT（需大写）
bin/GalenQ search pubmed "(asthma OR wheezing) AND children NOT infant"
```

### 排序与范围控制

```bash
# 默认按相关性排序（推荐给宽泛搜索）
bin/GalenQ search pubmed "topic" --max 20

# 按引用数排序（仅限精确查询，宽泛搜索会被跨领域高引论文淹没）
bin/GalenQ search pubmed '"specific topic" treatment --meta-analysis' --max 10 --sort cited
bin/GalenQ search europepmc '"specific topic"' --max 10 --sort cited

# 找近期高影响力论文（openalex：限近 3 年，避免历史经典霸榜）
bin/GalenQ search openalex '"specific topic"' --max 10 --sort cited_recent

# 按出版日期排序（找最新进展；注意 recent ≠ 高影响力，需自行判断期刊质量）
bin/GalenQ search pubmed "topic" --max 10 --sort pub_date

# 翻页（跳过前 N 条结果）
bin/GalenQ search pubmed "topic" --max 10 --offset 10
```

### 数据库选择指南

| 场景 | 首选 | 备选 |
|------|------|------|
| 临床医学 / 生物医学 | pubmed | europepmc |
| 需要全文链接 | europepmc | — |
| 跨学科 / 引用分析 | openalex | — |
| 语义搜索（自然语言描述） | openalex --semantic | — |
| 临床试验 | clinicaltrials | — |
| 没有结果时 | 换另一个数据库重试 | 简化关键词再试 |

### 结果量诊断

- **> 10 万条** → 查询太宽，加引号或限定字段缩小
- **1K–1 万条** → 适中，可用 `--sort cited` 找出高引论文
- **< 100 条** → 可能过于狭窄，试试简化关键词
- **0 条** → 换数据库或检查术语

---

**不要靠模型训练数据组织框架。** 先检索确认"有哪些话题有文献可写"，再和用户确认话题清单。

步骤：
1. 搜索 PubMed / Europe PMC 获取**系统综述/荟萃分析**，识别有足够文献支撑的话题
2. 按证据强度与用户确认话题优先级
3. 写框架草案，确认是否纳入：
   - 负面结论（常见误区但无证据支持）
   - 疾病/药物的交叉影响
   - 种族/文化的差异分析

### 检索命令参考

```bash
# 搜索系统综述
bin/GalenQ search pubmed "(<topic>) AND systematic review[sb]" --max 10

# 搜索荟萃分析
bin/GalenQ search pubmed "(<topic>) AND meta-analysis[title]" --max 10

# 按日期排序看最新文献
bin/GalenQ search pubmed "<topic>" --max 5 --sort pub_date

# 搜索 Europe PMC（无需 API Key）
bin/GalenQ search europepmc "<topic>" --max 10

# 搜索临床试验
bin/GalenQ search clinicaltrials "<topic>" --max 10

# 搜索 OpenAlex（跨学科，含引用数）
bin/GalenQ search openalex "<topic>" --max 10

# 语义搜索（OpenAlex 专有，用自然语言描述而非关键词）
bin/GalenQ search openalex "<paragraph-length description>" --semantic --max 10
```

## 阶段一：初稿写作

### 格式规范

每条报告开篇必须包含以下区块：

```
# 标题：循证研究综述

> **报告定位：** 目标读者、报告目的、信源标准

> **不可替代医疗建议：** 本报告仅提供基于已发表文献的信息整合，不构成医疗建议。报告面向一般人群，不针对个人的具体健康状况或用药情况。任何治疗决策应由持牌医疗专业人员基于个体评估后做出。

> **信源标准：** 优先引用系统综述和荟萃分析，辅以大规模队列研究。所有引文的 PMID/DOI 均在文末标注。

> **证据等级说明（★）：**
> - ★★★ 一致性强的荟萃分析证据（多项高质量研究结论一致）
> - ★★☆ 有系统综述支持但存在异质性或方法学局限
> - ★☆☆ 证据有限（横断面研究为主、动物实验、或结果不一致）
> - ⚠️ 有争议：不同高质量研究结论相左

> **阅读本报告前需了解的基本概念：**
> | 概念 | 通俗解释 |
> |------|---------|
> | 相关 ≠ 因果 | 关联不意味着因果，可能存在混杂因素 |
> | 统计显著 ≠ 效果大 | p<0.05 不代表有实际临床意义 |
> | 相对风险 ≠ 绝对风险 | RR 需结合基线风险理解 |
> | 群体平均 ≠ 个人结果 | 均值掩盖了个体间的巨大差异 |
> | 研究资助会影响结论 | 药企资助的研究更可能得出有利结论，需标注 COI |

> **常用统计术语说明：**
> | 术语 | 大白话解释 |
> |------|-----------|
> | RR（相对风险） | 暴露组发生风险是非暴露组的多少倍 |
> | OR（比值比） | 与 RR 类似，横断面/病例对照研究中常用 |
> | HR（风险比） | 类似 RR 但考虑了时间维度 |
> | 95% CI（置信区间） | 真实值有 95% 可能落在这个范围 |
> | p 值 | 结果偶发的概率，p<0.05 为统计显著 |
> | RCT（随机对照试验） | 证据等级最高的研究设计 |
> | 荟萃分析 | 合并多项研究得到更精确的估计值 |
> | 剂量-反应关系 | 暴露越多效果越强，支持因果推断 |
| SMD（标准化均差） | 用于合并不同量表的效应大小 |
```

**术语表页面（交付附件）：** 报告中使用了统计/流行病学术语时，随报告一并交付本目录 `glossary/epidemiology.html`（自包含响应式网页，无需网络；以吸烟与健康为贯穿案例）。页面首卡「五问读数法」为读者提供阅读顺序入口（设计→度量→精确度→证据强度→因果）；内容含 RCT 与四类研究设计对照、OR/RR/HR/ARR/NNT、CI/P 值、诊断四元组、I²/SMD、证据金字塔与 GRADE、混杂偏倚与 Bradford Hill 因果准则的完整解释与常见误读。在报告的"阅读前须知"中提示读者：遇到术语可查阅该页面，建议从「五问读数法」开始读。

### 引用格式

正文内首次引用：全称 `Author, A. A., & Author, B. B. (Year)`
APA 参考文献格式：`Author, A. A., Author, B. B., & Author, C. C. (Year). Title. *Journal, Volume*(Issue), Pages–Pages. ⬅ *备注*`

### 写作原则

- **目标读者定位**：以普通大众为主（避免术语堆砌、解释方法论概念、给出具体可操作的结论），兼顾对此话题感兴趣需要严肃研究的专业读者（保留完整引用、标注证据等级、附方法学说明）
- **每份报告开篇必须标注"不可替代医疗建议"的免责声明，且用引用块区分**
- 不靠训练数据记忆——先搜文献再写
- 证据等级如实标注，不夸大
- 有争议的结论附"证据缺口"说明
- 负面结论（"无证据"）同样值得写
- 避开医学术语堆砌，先给大白话摘要
- 报告中可能涉及治疗决策的内容（医美项目、口服补充剂、处方药类比）需额外标注"请咨询医生"
- 引用企业资助的研究时，在文内引用后标注 `[企业资助]`，提醒读者潜在利益冲突；同类结论优先引用独立研究

## 阶段二：文献验证

**核心规则：每条引用的 PMID/DOI 必须通过 CLI 检索确认。**

### 验证流程

1. 按文献清单**逐个搜索**（不要并行搜，防止触发限流）
2. 用 `bin/GalenQ fetch <db> <id>` 获取单篇摘要
3. 检查：
   - PMID 是否匹配标题和作者
   - 作者姓名拼写
   - 发表年份（注意 online first vs 正式出版的年份差异）
   - 卷号/页码
   - 研究设计类型（RCT? 观察性? 动物实验?）
   - 样本量
   - 利益冲突声明
   - 方法学警告（开放式标签、未设盲、企业赞助等）
4. 如果发现事实性偏差，**在报告中修正并告知用户**

### 检索命令参考

```bash
# 获取单篇摘要详情
bin/GalenQ fetch pubmed <PMID>
bin/GalenQ fetch europepmc <PMID>
bin/GalenQ fetch openalex <DOI>

# 查看临床试验详情
bin/GalenQ fetch clinicaltrials <NCT_ID>

# 验证特定关键词
bin/GalenQ search pubmed "<author> <year> <keywords>" --max 3
```

### 常见验证发现

- 作者名拼写错误（尤其是亚洲和东欧姓名）
- 年份偏差（online 早于正式出版 1-2 年）
- 研究设计误标（动物实验→人体试验，对照研究的对照组描述不准确）
- 缺失的 COI 标注（尤其是企业赞助）
- 数据夸大（效果率、样本量等）

## 阶段三：补充与导出

1. 验证完成后，进行独立的 PubMed / Europe PMC 关键词搜索，确保无遗漏关键文献
2. 添加新发现文献，调整相关结论
3. APA 格式统一核查
4. 导出：Markdown 源文件 + HTML + DOCX
5. 交付附件（三个格式）

### 补检索命令参考

```bash
# 在 Europe PMC 中做反向验证（查引用数）
bin/GalenQ search europepmc "<keywords>" --max 20 --sort cited

# 按出版日期排序找出遗漏的最新文献
bin/GalenQ search pubmed "<topic>" --max 10 --sort pub_date

# 查找正在进行的相关临床试验
bin/GalenQ search clinicaltrials "<topic>" --max 20

# 在 OpenAlex 中做跨学科补充检索（补近期高影响用 cited_recent，补经典用 cited）
bin/GalenQ search openalex "<topic>" --max 10 --sort cited_recent
```

## 常见陷阱

| 陷阱 | 后果 | 预防 |
|------|------|------|
| 依赖模型内部记忆 | 编造不存在的文献或数据 | 先搜后写，搜不到的不写 |
| 参考编号累积混乱 | 重复/跳跃，无法追踪 | 每次插入新引用时立刻推进序号，不要在多个段落分散插入 |
| 正文引用简写 | APA 格式不完整，PMID 未嵌入 | 每条引用在正文中出现时标注 PMID |
| 忽略反方证据 | 报告偏倚 | 主动搜反面关键词（如 "no effect", "systematic review negative"）|
| 间接引用未溯源 | 信息失真 | 找到原始文献验证，不要转引 |
