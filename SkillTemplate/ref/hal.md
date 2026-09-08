# HAL Query Syntax

Basic: `bin/GalenQ search hal "<query>"`

HAL (hyper articles en ligne) is the French national open archive — 4.6M+ records, **all disciplines**, run by CCSD (CNRS). Free public Solr API, **no API key needed**. Its distinctive value: gray literature the journal-indexed databases never see — theses (188K), book chapters (410K), habilitation memoirs (HDR), reports. France's STEM output is mostly English; searching HAL does not require French. Content is mixed OA — some records are metadata-only (publisher embargo); the full text is often on hal.science even when the journal version is paywalled.

**Coverage boundary — 20th-century-and-earlier print classics are NOT here.** HAL is a deposit archive (founded 2001); pre-digital monographs (Ariès, Hertz, van Gennep, ...) exist only when someone retro-deposited them, which is rare. A zero-hit search for a classic title is a data-source property, not a query problem — for that corpus switch to Gallica (BNF's digitized national heritage) or your library's catalog. Also mind the evidence-grade of what HAL *does* return: `THESE`/`MEM` are supervisor-reviewed rather than peer-reviewed, and `BLOG` is the weakest tier (see Document types below).

## Automatic field scoping (default)

Unqualified terms are auto-prefixed `title_t:` / `abstract_t:` as an OR-pair (`(title_t:urban OR abstract_t:urban)`) — HAL's bare default (edismax) searches every indexed field including keywords and full text, a pollution vector. `--fields title` maps to `title_t:` alone, `abstract` to `abstract_t:`. `--fields all` disables; `--explain` shows the rewrite.

Passthrough (never touched): boolean `AND`/`OR`/`NOT`, any `field_s:`/`field_t:` token you write yourself (`authFullName_s:`, `docType_s:`, ...), bare years and year ranges, Solr range syntax (`producedDate_s:[2020 TO 2022]`), quoted phrases.

Stopwords (`of`, `the`, ...) pass through bare — Solr's analyzers drop them at index time, so a field-scoped `of` would match nothing and kill the AND-chain (same failure mode as Europe PMC).

## Year filtering (automatic)

Year tokens become hard `producedDate_s:[Y TO Y]` ranges; `2020-2022` expands to the full span. `producedDate_s` ≈ publication date. Do not confuse it with `submittedDate_s` (repository deposit date) — journal articles are often deposited 1-2 years after print.

## Sort options

| Sort | Behavior |
|---|---|
| (default) | Relevance |
| `newest` | Publication date (descending) |

No citation data in HAL's index — `cited`/`cited_recent` and `--show-score` are unsupported (notice emitted). No retraction pipeline either (`retracted` is null ≠ clean; cross-check published versions via pubmed fetch).

## Discipline dimensions

- Per-result `topic` = most specific subdomain code (`1.sdv.mhep`), `field` = top-level display name, `domain` = null
- `Fields:` distribution line / JSON `fields` map work as on openalex
- `--field` scopes to a top-level domain via `domain_s:` (comma-separated values OR):

| Friendly name | Code | ~Records |
|---|---|---|
| Social Sciences and Humanities (`social sciences`, `humanities`) | `0.shs` | 1.8M |
| Life Sciences (`biology`) | `0.sdv` | 975K |
| Computer Science | `0.info` | 475K |
| Physics | `0.phys` | 455K |
| Engineering Sciences (`engineering`) | `0.spi` | 425K |
| Environmental Sciences (`environment`) | `0.sde` | 250K |
| Chemistry | `0.chim` | 245K |
| Earth, Universe and Space Sciences (`earth sciences`) | `0.sdu` | 180K |
| Mathematics | `0.math` | 170K |
| Cognitive Sciences (`cognitive science`) | `0.scco` | 80K |

- `--exclude-field` (semicolon-separated) filters client-side
- SHS is HAL's largest domain — where "who else cares about my topic" answers often live for social-science angles that openalex's metadata-only view covers thinly

## Document types

Per-result `document_type` (JSON) / `Type:` line (text) carries HAL's `docType_s`:

| Code | Meaning | Notes |
|---|---|---|
| `ART` | Journal article | carries `journalTitle_s` (→ `journal` field, `--exclude-journal` works) |
| `COMM` | Conference paper | |
| `THESE` | PhD thesis | defended = reviewed gray literature |
| `MEM` | Master's thesis | |
| `COUV` | Book chapter (chapitre d'ouvrage) | |
| `OUV` | Book (ouvrage) | the book-form scholarship of the SHS tradition |
| `HDR` | Habilitation à diriger des recherches | mid-career accreditation memoir — a senior expert's whole-field synthesis; an underused review genre |
| `REPORT` | Technical report | |
| `BLOG` | Blog post | lowest evidence tier — opinion/communication, not scholarship |
| `UNDEFINED` | Unclassified deposit | quality varies |

Evidence-grade discipline: `ART` (peer-reviewed) > `COMM`/`COUV`/`OUV` (varying review) > `THESE`/`HDR` (supervisor-reviewed, not peer-reviewed — still valuable as exhaustive syntheses) > `REPORT` > `BLOG`. Weight citations accordingly.

Limit a search: `docType_s:THESE`, `docType_s:COUV OR docType_s:OUV`, etc.

## Boolean & fields

`AND`/`OR`/`NOT` (uppercase). Solr field prefixes: `title_t:`/`abstract_t:` (scoped text), `authFullName_s:"Jean Dupont"` (author — **bare surnames are not auto-fallback** on HAL; write the explicit form), `domain_s:`, `docType_s:`, `arxivId_s:`, `producedDate_s:[2020 TO 2022]`.

**Accents and case — the rule depends on field type** (verified live; the official HAL API docs never mention this):

- Content words — `title_t:`, `abstract_t:`, and the default full-index search — fold accents and case both ways: `title_t:Géopolitique` and `title_t:Geopolitique` return identical results (1367 = 1367).
- `_s` string fields (`authFullName_s:`, `docType_s:`, ...) are **exact matches against the stored data** — accents AND capitalization both matter: `authFullName_s:"Étienne Klein"` → 0, `"etienne klein"` → 0, `"ETIENNE KLEIN"` → 0; only `"Etienne Klein"` (unaccented, proper case) → 39. Write author names unaccented with normal proper-case capitalization.
  - Why: the stored author metadata is already unaccented ASCII (French deposit tradition of dropping accents on capitals) — of the 40 Étienne-Klein records, every stored form is `Etienne Klein`; zero carry the accent. HAL's web UI may render accented display names from its author authority file, but that layer is not what you search.

**Homonyms are common**: distinct people share one full name (e.g. the CEA physicist Étienne Klein vs the INRAE population geneticist Etienne Klein — both in one result set). Disambiguate with domain scoping (`--field "physics"` won't help here since both register under French institutions' domains — prefer `domain_s:0.phys` inline) and check co-authors/institutions per result before citing.

## Examples

```bash
# All-domain search (French SHS records surface naturally)
bin/GalenQ search hal "urban sprawl social cohesion" --max 5

# Collision lens: social sciences talking about a technical topic
bin/GalenQ search hal "algorithmic decision-making" --field "social sciences" --max 5

# Theses on a topic (defended, reviewed, often 200+ pages of synthesis)
bin/GalenQ search hal "docType_s:THESE AND morphogenesis" --fields all --max 5

# Recent year only
bin/GalenQ search hal "protein language model 2025" --max 5

# Fetch: DOI, hal id, or numeric docid all work
bin/GalenQ fetch hal 10.1016/j.jtbi.2011.01.018
bin/GalenQ fetch hal hal-00676095
bin/GalenQ fetch hal 676095
```
