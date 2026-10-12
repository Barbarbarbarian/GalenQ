# GalenQ

> **Languages:** English | [Français](README.fr.md) | [简体中文](README.zh-CN.md)

Scholarly literature search tool with CLI and MCP interfaces — discover literature **and the connections across disciplines**.
Supports PubMed, Europe PMC, ClinicalTrials.gov, OpenAlex, arXiv, HAL, and the Internet Archive (full-text search inside books).

**Born in biomedicine, built for every collision of fields** — agent-first (structured JSON, semantic exit codes, per-database dialect docs), with cross-discipline tooling built in: field distributions per query, `related`/`cited` cross-domain tagging, and vocabulary-drift diagnostics that surface when a concept has not yet crossed into neighbouring disciplines.

## Features

- **Search** — Search across 7 databases with keyword or AI semantic search, or fan out to all of them at once (cross-database merged search with dedup)
- **Abstracts** — Fetch full article abstracts and trial protocols
- **Sort** — By relevance, publication date, citation count, or recent high-impact (cited_recent)
- **Discipline dimensions** — Per-result topic/field/domain, field distribution, `--field` scoping and `related_works` (openalex): cross-discipline connection discovery
- **Trust signals** — Retraction/expression-of-concern markers, citation counts, journal exclusion
- **CLI** — System.CommandLine interface with tab completion
- **MCP Server** — Exposes `search_literature` and `fetch_article` tools via stdio
- **AOT** — Native binaries, no .NET runtime required

## Usage

```bash
# Search literature (unqualified terms are auto-scoped to title/abstract — see Field scoping)
galenq search pubmed "asthma treatment" --max 10
galenq search europepmc "long covid" --max 20 --sort cited
galenq search openalex "machine learning" --max 5

# Cross-database merged search: parallel fan-out to the 5 literature databases,
# round-robin interleave, DOI/title dedup, per-result sources + merged fields distribution
galenq search all "protein folding" --max 15
galenq search all "protein folding" --databases pubmed,openalex,arxiv --json

# AI semantic search (openalex only, paragraph-length queries)
galenq search openalex "how does the brain predict words during conversation" --semantic

# Structured output for agents / scripting (snake_case contract, exit codes below)
galenq search pubmed "aggression" --max 5 --json

# Show what the query-rewrite pipeline actually sent
galenq search pubmed "aggression" --explain

# Legacy full-field search (no title/abstract scoping)
galenq search pubmed "aggression" --fields all

# Structured species constraint — translated per database (text + MeSH on pubmed/europepmc,
# hard title/abstract filter on openalex), never dropped by auto-degradation.
# Any form works: cat/cats/feline/kittens all resolve to the same organism.
galenq search pubmed "stress leukogram neutrophilia" --species cats --max 10
galenq search all "panleukopenia vaccination" --species feline --max 15

# Exclude journals you saw were junk last round (user-driven negative feedback)
galenq search pubmed "bioinformatics" --exclude-journal "Gut microbes,Autoimmunity"

# Search clinical trials
galenq search clinicaltrials "COVID-19 vaccine" --max 5

# Fetch details
galenq fetch pubmed 39737528
galenq fetch europepmc 42103518
galenq fetch clinicaltrials NCT04108377
galenq fetch openalex 10.1038/s41586-018-0094-2

# Citation snowballing: walk a work's related-works graph (openalex only;
# algorithmic neighbours in similarity order — NOT citing/cited lists)
galenq related openalex W3161425918
galenq related openalex 10.1038/s41586-021-03534-y --json

# Idea diffusion: who cites a work, grouped by field — cross-field citers flagged
# ("where did this idea travel to" — the cross-discipline adoption signal)
galenq cited openalex W3161425918 --max 20

# List supported databases
galenq databases

# Search without abstracts (metadata only)
galenq search pubmed "topic" --max 5 --no-abstract
```

### Field scoping (L1) and exit codes

Unqualified terms in a query are **automatically scoped to title+abstract** (`--fields tiab`, the default) before it reaches the database. This kills most cross-domain pollution — e.g. bare `aggression` on PubMed returns ~80% oncology papers (full-field + stemming matches "aggressive tumor"); `aggression[tiab]` returns pure psychology. Already-qualified terms (`[tiab]`, `TITLE:`, quoted phrases keep quotes), boolean operators, and bare years are never touched.

| Database | Injection | Escape hatch |
|---|---|---|
| pubmed | `term` → `term[tiab]` | `--fields all` |
| europepmc | `term` → `TITLE_ABS:term` | `--fields all` |
| openalex | `search=` → `filter=title_and_abstract.search:` | `--fields all` / `--semantic` |

Exit codes: **0** success · **1** usage/syntax error · **2** network or rate-limit failure · **3** no results. Notices and warnings go to stderr (and into `warnings[]` with `--json`) — they never change the exit code. Zero results carry a structured `error_type`: `NO_RESULTS` (query valid, nothing here), `NO_RESULTS_AFTER_REWRITE` (auto-relaxation ran and still found nothing — the rewrite chain is explained), `COVERAGE_LIMITED` (a relevance-verified probe proved the topic exists elsewhere), `SUSPECT_SYNTAX` (only for detectable delimiter defects — long natural queries are NOT syntax errors), `NETWORK_DEGRADED` (classification unreliable, retry first).

### Cross-database merged search (`search all`)

`galenq search all "<query>"` fans out to PubMed, Europe PMC, OpenAlex, arXiv, HAL and the Internet Archive **in parallel** (ClinicalTrials.gov is excluded — a registry whose records rarely carry DOIs), interleaves each database's relevance rank round-robin, then collapses duplicates across databases (same DOI, or normalized-title match with years within 1). Duplicates don't just disappear: the surviving record is **enriched** with the other's metadata (a PubMed record gains OpenAlex citation counts and discipline; an OpenAlex record gains the PMID) and the retraction signal is **OR-ed across sources** — a PubMed retraction marks the same DOI's OpenAlex record too. Each result carries its `sources` (`[pubmed+openalex]`), and the merged fields distribution is the cross-discipline signal. Per-database failures degrade into `warnings[]`; all-failed exits **2**, zero merged results exits **3**. `--databases pubmed,openalex` narrows the fan-out; `--field` resolves independently in each database's own taxonomy (unknown in one → filter skipped there, warning emitted).

### Journal exclusion (`--exclude-journal`)

GalenQ ships **no** built-in journal blacklist — quality judgments are yours to make. Instead, `--exclude-journal "A,B"` excludes journals you saw were junk in a previous round. This closes the agent loop: `--json` → read `journal` per result → decide what's junk → re-search with `--exclude-journal`.

- **pubmed / europepmc** exclude server-side (`NOT "X"[Journal]` / `NOT JOURNAL:"X"`). PubMed matches the **full NLM journal title** — pass the name exactly as shown in GalenQ output (a colloquial short name silently matches nothing; GalenQ detects this and prints an "Exclusion no-op" note).
- **openalex** filters client-side (normalized exact match) and reports `Excluded N result(s) from: ...`. With `--sort cited_recent` the exclusion runs on the over-fetched pool before trimming, so slots are backfilled rather than lost.
- **clinicaltrials** has no journals — the flag is ignored with a warning.

### Retraction awareness

Evidence tools need a trust floor. Retracted papers and expression-of-concern records are flagged from data **already in the API responses** (zero extra calls):

- **pubmed** — `PublicationTypeList` ("Retracted Publication" / "Retraction Notice") and CommentsCorrections references ("Retraction in: ...", "Expression of concern in: ..."). Covers both `search` and `fetch`.
- **europepmc** — `commentCorrectionList` semantic types ("Retraction of/in"), with the NLM-synced `Retracted:` title prefix as fallback.
- **openalex** — no retraction data without Crossref; `retracted` stays `null` (unknown ≠ clean).

Plain text appends ` [RETRACTED]` / ` [EXPRESSION OF CONCERN]` to the title; JSON carries `retracted` (true/false/null) + `retraction_type`.

### Other agent conveniences

- `--max-abstract-chars N` (search & fetch) — truncate abstracts, append `... [truncated]`
- `fetch ... --json` — same article contract as search (`{db, results: [...]}`)
- `--json` error mode — failures emit `{"error": "...", "exit_code": N}` on stdout instead of text
- No-results JSON carries a copy-pasteable `suggestion` (`galenq search europepmc "..."`); text mode prints it before the tips
- **Transient-error retry (all databases)** — 429/503 with Retry-After honoring and escalating backoff; single hiccups no longer surface as failures
- **Duplicate collapse (openalex)** — the same work's preprint/published records collapse into the higher-cited version (notice reports the count), so result slots go to distinct works

### Discipline dimensions (openalex): cross-discipline connection discovery

OpenAlex tags every work with a topic → field → domain taxonomy. GalenQ surfaces it three ways:

1. **Per-result metadata** — `--json` adds `topic`/`field`/`domain` to each result, plus `related_works` (algorithmic neighbours that often cross domains)
2. **Field distribution** — text mode prints `Fields: Life Sciences 22 · Computer Science 3 · ...` after the result count; JSON carries a `fields` map. A bio query answering with 15% Computer Science means bridge candidates are in the list
3. **`--field` scoping** — restrict results to a discipline (`--field "computer science"`, bare id, or comma-joined values for OR). Any-topic semantics: catches cross-domain work whose primary topic belongs to the home discipline. `--exclude-field` (semicolon-separated — field names contain commas) is the discipline-level negative-feedback loop

**Cross-discipline "collision" workflow** (e.g. computational theory × embryonic development):

```bash
# 1. Detect: search your home-domain vocabulary, read the field distribution
galenq search openalex "embryonic morphogenesis pattern formation" --max 30 --json

# 2. Collide: run the SAME vocabulary through another discipline's lens
galenq search openalex "morphogenesis" --field "computer science" --json
galenq search openalex "gene regulatory network" --field "mathematics" --json

# 3. Cross vocabulary: semantic search, then filter client-side from the JSON
galenq search openalex "computational principles of embryonic patterning" --semantic --json
```

Caveats: OpenAlex search has **no boolean operators** — one bridging term per query. `--field` is **not combinable with `--semantic`** (OpenAlex limitation; a notice is emitted and results still carry per-result field data for client-side filtering). Retraction status is null on openalex — cross-check via `fetch pubmed <pmid>`.

## Project Structure

```
GalenQ.sln
├── GalenQ.Core/       — Shared logic: ILiteratureService, PubMed, Europe PMC, ClinicalTrials, OpenAlex
├── GalenQ.CLI/        — AOT console app (System.CommandLine 3.0-preview)
├── GalenQ.MCP/        — AOT MCP Server (ModelContextProtocol SDK)
├── GalenQ.Tests/      — xUnit tests
└── SkillTemplate/     — AI Agent skill templates
    ├── evidence-based-medicine-research/  — Full evidence report workflow
    └── biomed-qa/                         — Quick biomedical Q&A
```

## Build

```bash
dotnet build
dotnet test
./Publish.ps1 -Version 1.0.0   # AOT publish
```

## Supported Databases

| Database | Coverage | API Key | Sorts | Retraction | Discipline |
|---|---|---|---|---|---|
| `pubmed` | 36M+ biomedical citations | Optional (3→10 req/s) | pub_date, relevance | ✅ | — |
| `europepmc` | 40M+ records + preprints | No | pub_date, cited | ✅ | — |
| `clinicaltrials` | 500K+ clinical trials | No | pub_date, relevance | n/a | — |
| `openalex` | 250M+ scholarly works, all fields | No (usage-based billing) | pub_date, cited, cited_recent | ❌ (use `fetch pubmed`) | ✅ topic/field/domain, `--field`, distribution, related_works |
| `arxiv` | 2.4M+ preprints: physics/math/CS/stats/q-bio | No (rate-limited; auto-retry) | relevance, pub_date | ❌ | ✅ category/group, `--field`, distribution |
| `hal` | 4.6M+ all disciplines + theses/book chapters/reports (French national archive) | No | relevance, newest | ❌ | ✅ domain, `--field`, distribution, `document_type` |
| `ia` | 40M+ texts, whole-book **full-text** search: public domain, theses, reports, gray literature | No | relevance | ❌ | ✅ match snippet with page ref (`snippet`) |

## Sorting guide (and pitfalls)

Each sort answers a different question — picking the wrong one silently misleads:

| You want | Use | Watch out for |
|---|---|---|
| Best matches for a topic | `relevance` (default) | "Relevance" = term-frequency match, **not** importance |
| The newest papers | `pub_date` | Recent ≠ high-impact. `pub_date` on PubMed is *indexing* date — a freshly-indexed paper from a low-quality journal can top Nature Methods. See the pitfall below. |
| The most-cited papers ever | `cited` | Favors **historical classics** — a 2015 paper beats a 2025 one. Add a year (e.g. `2024-2026`) to scope it. |
| Recent high-impact work | `cited_recent` (openalex) | Last 3 years only; relevance pool reranked by citations |

### Pitfall: `--sort pub_date` surfaces freshly-indexed, not high-impact

```bash
# ❌ Naive use — recent by indexing date, dominated by low-IF journals
galenq search pubmed "bioinformatics" --max 15 --sort pub_date

# ✅ Scope to a top journal to see real frontier work
galenq search pubmed "Nature Methods[Journal] AND bioinformatics[Title/Abstract]" --max 15 --sort pub_date

# ✅ Or use openalex cited_recent for recent high-impact across the field
galenq search openalex "bioinformatics" --max 15 --sort cited_recent
```

GalenQ deliberately does **not** silently filter by journal reputation (that would impose a static, fast-staling allowlist and override your intent). Instead it prints a notice when you sort by `pub_date` — read the journal names and decide for yourself.

## License

MIT

## Acknowledgements

This project relies on the following freely available data sources:

- **PubMed** — National Center for Biotechnology Information (NCBI), U.S. National Library of Medicine. Funded by U.S. taxpayers through federal government appropriations.
- **Europe PMC** — European Bioinformatics Institute (EMBL-EBI). Funded by European taxpayers through the European Commission and national research funders.
- **ClinicalTrials.gov** — U.S. National Library of Medicine. Funded by U.S. taxpayers through federal government appropriations.
- **OpenAlex** — OurResearch. Funded by Arcadia, the Alfred P. Sloan Foundation, and others.
- **arXiv** — Operated by Cornell University, with support from the Simons Foundation and member institutions.
- **HAL** — hyper articles en ligne, the French national open archive operated by the CCSD (Centre pour la Communication Scientifique Directe, CNRS), funded by the French Ministry of Higher Education and Research.
- **Internet Archive** — A 501(c)(3) non-profit building a free digital library; search-inside data provided via the Open Library search API. Supported by donations and library partnerships.
