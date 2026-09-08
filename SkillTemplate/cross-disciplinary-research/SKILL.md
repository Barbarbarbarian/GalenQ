---
name: "cross-disciplinary-research"
description: "跨学科检索与连接发现——人文/社科/理工交叉主题的分层检索、学科分布分析、引文桥验证与概念扩散追踪"
metadata:
  openclaw:
    emoji: "🌐"
    os: [__OS__]
read_when:
  - 主题横跨多个学科（如人文×理工、心理学×神经科学、社会学×技术）
  - 想知道"谁在别的学科讨论我的话题"（想法的跨领域传播）
  - 需要对一个现象做分层检索（社会层→心理层→生理层等）
  - 非生物医学主题的学术检索（生物医学优先用 biomed-qa / evidence-based-medicine-research）
---

# Cross-Disciplinary Research

> **CLI 工具路径：** 本 Skill 目录下的 `bin/GalenQ` 或 `bin/GalenQ.exe`。
> 所有 `galenq` 命令均通过 `bin/GalenQ` 执行。
> **按库入口（busybox）：** `bin/GalenQ install-links <dir>` 生成 `openalex.exe`/`hal.exe`/`arxiv.exe` 等按库入口（等价 `search <db>`，自带 `--help`）；hal 入口额外支持 `--doc-type "THESE; HDR"`（灰色文献：学位论文/特许研究 memoir 过滤）。
> **查询语法：** 各数据库的详细查询语法见本目录下的 `ref/`（按数据库拆分）。
>
> **数据来源：** 各子命令直接调用对应数据库的官方 API——
> - `pubmed` → NCBI E‑utilities（PubMed）
> - `europepmc` → EMBL‑EBI Europe PMC RESTful API
> - `openalex` → OpenAlex API（OurResearch）
> - `arxiv` → arXiv Atom API（Cornell）
> - `hal` → HAL Solr API（CCSD，法国国家开放档案）
> - `search all` → 六库扇出合并（round-robin 交错 + DOI/标题去重）
> 结果即官方原始数据。跨学科增强：逐条 topic/field/domain（openalex/arxiv/hal）、`Fields:` 学科分布行、`--field` 学科锚定、`related`（相似工作滚雪球）、`cited`（引文扩散追踪，含跨域标注）、词汇偏航诊断（多库应答但部分库零结果时提示）。

## 选库策略（按检索意图，不按学科）

跨学科检索的第一原则：**先想清楚这一步要锚定什么，再选库**。同一现象在不同学科有不同方言（vocabulary problem：任意两人对同一事物独立选词的重合率仅 10-20%），每个库的方言适合的锚定方式不同：

| 检索意图 | 首选 | 备选与说明 |
|---|---|---|
| 抽象概念/机制/理论 | openalex | 全学科覆盖最强；跨词表深挖时加 `--semantic`（自然语言描述绕过词汇鸿沟） |
| 特定人物/机构的全部产出 | hal | `authFullName_s:"..."`（去重音、首字母大写）+ `docType_s`；覆盖期刊体系外的书/讲稿/学位论文 |
| 人文社科视角/近期热点 | hal | `--field "social sciences" --sort newest` 当雷达扫 |
| 书内全文/公版书/灰色文献 | ia | search-inside：短语加引号（`"cognitive debt"`），返回命中页码；与 openalex 同一作品的元数据互补 |
| 生理/临床/健康端 | pubmed、europepmc | 证据最深的层；europepmc 含 preprint |
| 物理/math/CS 预印本前沿 | arxiv | IP 限流严格：短链 + 查询间隔 ≥20s；429 时优雅降级换库 |
| 方法种子 → 找相似工作 | `related` | 注意：太新的论文 related 未计算（数据滞后），此时用 `cited` |
| 新概念 → 追踪扩散路径 | `cited` | 引用图实时；跨域标注（CROSS-FIELD）即"想法旅行"信号 |
| 同一词表的全貌速览 | `search all` | 一次扇出六库；**分层换词表的深挖不要用它**（见下） |

## 分层检索工作流

跨学科主题的正确姿势是**分层换词表**，而不是一次 query 打天下：

### Step 1: 拆层

把现象拆成层次，每层预测它的学科方言。例（"大型体育赛事与集体记忆"）：

- 社会层（社会学/历史）：mémoire collective / stadium / national memory
- 心理层（认知心理学）：flashbulb memory / social identity / media events
- 生理层（神经/内分泌）：testosterone / cardiac synchrony / vicarious arousal

**每层的词表几乎完全不重叠**——这是 vocabulary problem 的必然，不是检索失败。

### Step 2: 短链纪律

- 每次查询 **2 个核心词**。多词 AND 链在 OpenAlex/PubMed 会全灭（所有词必须命中）。
- AND 链零结果 ≠ 没有文献，只是**词没对上**。拆开、换词、再试。
- 先查**最独特的一个词**（pearl-growing）：从返回结果的标题/摘要里学习该层的方言术语，再组合第二轮。

### Step 3: 读信号，不读列表

- `Fields:` 分布行是跨学科信号——"你的生物问题被 Computer Science 回答了"即桥候选。
- 词汇偏航提示（"X 库应答而 Y 库沉默"）是**概念年龄/方言边界**的度量：新概念尚未扩散到邻近学科。
- `search all` 的去重计数、分库命中数是领域结构的速写。

### Step 4: 桥验证协议

1. `related` / `cited` 的 CROSS-FIELD 标注 → **人工打开验证**（读合著者、机构、摘要）——跨域标注是候选不是结论，防止"词面漂移给噪声镀金"。
2. 核对每条证据的证据等级：arXiv 预印本 < 同行评审 < meta 分析；标题激动 ≠ 结论成立。
3. 追散播路径时注意时间线：概念提出 → 引用高峰 → 相邻学科出现同概念（这是扩散，不是巧合）。

## 实战示例

```bash
# 层1（人文热点雷达）：SHS 域扫最新
bin/GalenQ search hal "intelligence artificielle" --field "social sciences" --sort newest --max 8

# 层2（转译后的心理/计算概念，近3年高影响）
bin/GalenQ search openalex "cognitive offloading generative AI" --sort cited_recent --max 8

# 桥验证：一篇种子的引用扩散（跨域标注=想法旅行）
bin/GalenQ cited openalex 10.48550/arxiv.2506.08872 --max 5

# 方法种子滚雪球（注意：太新的论文 related 可能为空，改用 cited）
bin/GalenQ related openalex 10.1080/09658211.2020.1784232 --max 6

# 作者全档案（灰色文献：书/讲稿/学位论文——期刊库看不见的部分）
bin/GalenQ search hal 'authFullName_s:"Etienne Klein"' --fields all --max 10

# 同词表五库速览（限流库自动降级 + 偏航诊断）
bin/GalenQ search all "cognitive debt AI essay writing" --max 10
```

## 原则

- **行为同形 ≠ 机制同形** — 两个领域呈现相同行为清单（如追星 vs 特殊兴趣），机制可能完全不同；跨层归因需逐层证据。
- **分层换词表是纪律，不是失败** — 长链全灭是词汇鸿沟（vocabulary problem，重合率 10-20%）的常态；预期它、利用它（从结果学词）。
- **跨域标注是候选，不是结论** — 打开验证合著者/机构/摘要再引用。
- **证据分级照常适用** — 预印本、SSRN 工作纸的结论标注"未经同行评审"。
- **机制层文献共享，现象层各自检索** — 同步/激素/记忆机制是各领域共享的底层；先查机制层一次，多现象复用。
- **尊重原文献的语言** — 法语/德语文献的关键词用原语言查 hal（`mémoire collective`），英译可能无对应概念。
