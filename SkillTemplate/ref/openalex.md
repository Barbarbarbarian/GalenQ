# OpenAlex Query Syntax

Basic: `bin/GalenQ search openalex "<query>"`

OpenAlex indexes 250M+ scholarly works. Search covers titles, abstracts, and full text.

## Automatic field scoping (default)

By default the query routes through `filter=title_and_abstract.search:<query>` instead of the full-text `search=` param — structured filtering, less cross-domain noise. `--fields all` restores the legacy `search=` param; `--semantic` (AI search) has no field-scoped equivalent and always uses `search.semantic`. `--explain` shows the rewrite.

## Abstract coverage gaps → cross-database fallback

OpenAlex lacks abstracts (`abstract_inverted_index`) for some works — notably certain Elsevier journals (e.g. Cell Systems). Symptom: `fetch openalex` returns title/citations but no abstract. Fallback: take the `doi` from the result and resolve it via pubmed — `bin/GalenQ search pubmed "<doi>[doi]"` → `fetch pubmed <PMID>` gives the full abstract plus a retraction check in one hop.

## Duplicate collapse (automatic)

The same work often carries two OpenAlex records (arXiv preprint + published version with different DOIs/W-ids). GalenQ collapses them client-side — identical DOI, or matching normalized title with publication years ≤1 apart (short generic titles like "Editorial" are guarded) — keeping the higher-cited version and reporting `Collapsed N duplicate record(s)`. Runs before field exclusion, rerank and distribution, so freed slots hold distinct works.

## Journal exclusion

`--exclude-journal "A,B"` filters client-side (case-insensitive exact match on the journal name) and reports `Excluded N result(s) from: ...`. Semicolon-separated when names contain commas. With `--sort cited_recent` the exclusion runs on the over-fetched pool **before** the rerank trim — excluded slots are backfilled from the pool. In regular mode the page may simply show fewer than `--max` results.

## Discipline dimensions (cross-discipline discovery)

OpenAlex tags every work topic → field → domain. GalenQ exposes this for connection discovery:

- **Per-result** `topic`/`field`/`domain` in `--json`, plus `related_works` (cross-domain algorithmic neighbours)
- **Distribution**: text mode prints `Fields: ... · ...` after the result count; JSON carries a `fields` map. A bio query answering with 15% Computer Science = bridge candidates present
- **`--field "computer science"`** scopes to a discipline (friendly name, bare id `17`, or `fields/17`; comma-joined values OR). Any-topic semantics — catches cross-domain work whose primary topic sits in the home discipline. `--exclude-field` (semicolon-separated, exact match) is the negative-feedback loop
- **NOT combinable with `--semantic`** (OpenAlex rejects the filter with 400); a notice is emitted and results still carry per-result field data for client-side filtering

Collision workflow: search home-domain vocabulary and read the distribution → re-run the same vocabulary with `--field <other-discipline>` → `--semantic` for vocabulary crossing, filter client-side. OpenAlex has no boolean operators — one bridging term per query.

## Related works — snowballing

`bin/GalenQ related openalex <W-id|DOI>` walks a work's `related_works` graph: fetches the seed, then batch-resolves its neighbours in one request. Results are **similarity-ordered** (OpenAlex's own ranking), not citation-ordered. Related works are **algorithmic neighbours** — similar works, often cross-domain — NOT citing/cited lists; a warning says so on every run.

**When to use which**: `related` works best with a **specific method/tool seed** ("this exact algorithm, this dataset paper"). With **theory-term seeds** (generic concepts like "error-correcting code") the embedding neighbours drift on word surface — same-vocabulary works from unrelated domains. A high cross-field fraction triggers a drift warning; when it does (or preemptively for theory seeds), prefer `cited` — citers are bound to the seed by an actual citation, so precision is far higher.

**Cross-domain marks**: neighbours whose `field` differs from the seed's are the bridge candidates. Text mode prints a `Cross-domain: N of M neighbours sit outside <seed field>: ...` line and tags each ` [CROSS-FIELD: ...]`; JSON adds `cross_fields` (field → count) and a `cross_field` flag per result.

Workflow: search → pick a bridge candidate from the result list → `related openalex <its W-id>` → its neighbours sketch the neighbouring literature. The seed's id is the `id` field in `--json` output (`W...`); DOIs also resolve.

## Cited works — idea diffusion

`bin/GalenQ cited openalex <W-id|DOI>` lists the works citing the seed (`filter=cites:...`), **most-cited citers first** — the influential adopters, not the latest (`total` in `--json` is the full citing population). The point is the field line: `Fields: ...` over the citers, plus the same cross-domain marking as `related` — citers outside the seed's field show **where the idea travelled across disciplines**. Pair them: `related` = what neighbours on the idea (similarity), `cited` = where the idea went (adoption).

Field names (26, also shown by `galenq databases`): Agricultural and Biological Sciences · Arts and Humanities · Biochemistry, Genetics and Molecular Biology · Business, Management and Accounting · Chemical Engineering · Chemistry · Computer Science · Decision Sciences · Dentistry · Earth and Planetary Sciences · Economics, Econometrics and Finance · Energy · Engineering · Environmental Science · Health Professions · Immunology and Microbiology · Materials Science · Mathematics · Medicine · Neuroscience · Nursing · Pharmacology, Toxicology and Pharmaceutics · Physics and Astronomy · Psychology · Social Sciences · Veterinary

## Boolean & Fields

The basic `search` parameter does NOT support `AND`/`OR`/`NOT` or field qualifiers.
Use precise keywords and quotes (`"machine learning"`) for better results.

## Sort Options

| Sort value | Behavior |
|---|---|
| (default) | Relevance score (term-frequency match — NOT importance) |
| `pub_date` | Publication date (descending) |
| `cited` | Lifetime citation count (descending). Surfaces **historical classics**, not recent trends. |
| `cited_recent` | Recent high-impact work via **two-phase rerank**: OpenAlex returns a relevance-ranked pool (last **3 years**, ~3× over-requested), then GalenQ reranks by citation count. This avoids a narrow query being drowned out by cross-domain high-cited reviews that merely touch a search term. The window is fixed at 3 years; well-suited to fast-moving fields (AI/ML, genomics). For slow fields (evolution, paleontology) where 3 years may yield too few citations, use `cited` with an explicit year range in the query instead. |

> When sorting by `cited`, GalenQ prints a notice if no year filter applies, suggesting `cited_recent`. When sorting by `pub_date`, GalenQ warns that "recent ≠ high-impact" so you don't mistake freshly-indexed low-quality papers for frontier work.

## Year Filtering (automatic)

A 4-digit year anywhere in the query (e.g. `2025`) is **extracted and turned into a hard `publication_year` filter**, then removed from the search keywords. So `"molecular biology methods 2025"` matches only 2025 papers — the year is a constraint, not a relevance hint.

- **Single year**: `"methods 2025"` → only 2025.
- **Range**: `"evolution 2020-2025"` (also `2020 to 2025`, `2020–2025` with en-dash, `2020 until 2025`) expands to the **full span** — every year from 2020 through 2025. No middle year is dropped.
- **Multiple discrete years**: `"genomics 2024 2025"` → 2024 OR 2025.
- Standalone non-year numbers (gene names like `p53`, DOIs) are left untouched.
- `--sort cited_recent` overrides any query year with its own 3-year window.

## Semantic Search

`bin/GalenQ search openalex "<paragraph>" --semantic`

Uses AI embeddings (GTE Large EN model, 1,024-dim vectors) for meaning-based matching.
- Best for: longer, natural language descriptions; interdisciplinary topics
- Max input: 2,000 characters (truncated beyond)
- Max results: 50 per query
- Rate limit: 1 req/s
- Does NOT support `cited_by_count` or `country_code` filters

## Strategy Tips

| Scenario | Approach |
|---|---|
| Discovery / broad topic | Default relevance sort |
| Find historical influential papers | Narrow query + `--sort cited` (only when results < 1K) |
| Find **recent** high-impact work | `--sort cited_recent` (last 3 years — avoids classics dominating) |
| Known vague concept | Semantic search with paragraph description |
| Latest research | `--sort pub_date` (note: recent ≠ high-impact) |
| Judge reliability at a glance | Add `--show-score` to print a per-result citation line |

## Examples

```bash
# Keyword search (relevance sort)
bin/GalenQ search openalex "machine learning drug discovery" --max 10

# By lifetime citation count — historical classics (query must be narrow)
bin/GalenQ search openalex '"protein language model"' --max 10 --sort cited

# By recent citations — last 3 years only (recent high-impact work)
bin/GalenQ search openalex "foundation model genomics" --max 10 --sort cited_recent

# With a quality signal line per result (citations + recent citations)
bin/GalenQ search openalex "CRISPR base editing" --max 10 --show-score

# Semantic search (natural language)
bin/GalenQ search openalex "how does the brain predict upcoming words during conversation" --semantic --max 5

# Recent publications
bin/GalenQ search openalex "CRISPR" --max 10 --sort pub_date

# Pagination
bin/GalenQ search openalex "machine learning" --max 10 --offset 10
```
