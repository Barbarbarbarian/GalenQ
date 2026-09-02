# arXiv Query Syntax

Basic: `bin/GalenQ search arxiv "<query>"`

arXiv is a preprint server (physics, mathematics, CS, statistics, quantitative biology, quantitative finance, EES). Free public Atom API, **no API key system exists** (unlike PubMed — nothing to configure, no throughput tier); rate limits are IP-level: 1 request / 3 s across all your machines. 429/503 mean "back off" — GalenQ retries automatically; persistent blocks can last many minutes (space calls, or switch database). arXiv spins out of Cornell in July 2026 — API behavior may change; the official ToU is authoritative.

## Automatic field scoping (default)

Unqualified terms are auto-prefixed `abs:` (abstract) — arXiv's bare default searches all metadata including comments and journal refs, a pollution vector. `--fields all` disables; `--fields title` maps to `ti:`. `--explain` shows the rewrite.

## Year filtering (automatic)

Year tokens become hard `submittedDate` ranges (`2025` → `submittedDate:[202501010000 TO 202512312359]`). Ranges like `2020-2025` expand to the full span.

## Sort options

| Sort | Behavior |
|---|---|
| (default) | Relevance |
| `pub_date` | Submission date (descending) |

No citation data on arXiv — `cited`/`cited_recent` and `--show-score` are unsupported (notice emitted). No retraction pipeline either (`retracted` is null ≠ clean; cross-check published versions via pubmed fetch).

## Discipline dimensions

- Per-result `topic` = primary category (`q-bio.GN`, `cs.LG`), `field` = group display name (Quantitative Biology, Computer Science, ...), `domain` = null (arXiv has no domain level)
- `Fields:` distribution line / JSON `fields` map work as on openalex
- `--field "quantitative biology"` scopes to a group (comma-separated values OR; bare prefixes like `q-bio` also accepted). Groups: Computer Science · Electrical Engineering and Systems Science · Mathematics · Physics · Quantitative Biology · Quantitative Finance · Statistics
- `--exclude-field` (semicolon-separated) filters client-side
- Tip: `q-bio` + `cs` cross-tagging is where "computational X" preprints live — e.g. `--field "quantitative biology"` then watch the distribution for Computer Science-tagged neighbours, or query bio vocabulary with `--field "computer science"` for the collision lens

## Boolean & fields

`AND`/`OR`/`NOT` (uppercase) and field prefixes `ti:`/`abs:`/`au:`/`cat:`/`all:`. GalenQ injects `abs:` on bare terms; already-prefixed terms pass through.

## Examples

```bash
# Quantitative-biology morphogenesis preprints
bin/GalenQ search arxiv "morphogenesis" --max 5

# Collision lens: CS groups talking about morphogenesis
bin/GalenQ search arxiv "morphogenesis" --field "computer science" --max 5

# Recent year only
bin/GalenQ search arxiv "protein language model 2025" --max 5

# Fetch by arXiv id (arXiv: prefix optional, version stripped)
bin/GalenQ fetch arxiv 2301.12345
```
