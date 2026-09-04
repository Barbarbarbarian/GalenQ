# Internet Archive Full-Text Search

Basic: `bin/GalenQ search ia "<query>"`

The Internet Archive holds tens of millions of scanned texts — public-domain books, theses, technical reports, conference proceedings, self-published manuals. The `ia` adapter searches **inside the full text of the books** (search-inside, backed by archive.org's FTS cluster), not just metadata: a phrase hit deep in page 135 of an obscure 1996 monograph is exactly what this finds. Free, no key, generous rate limits (retries automatic).

This is the gray-literature twin of `hal` (francophone archives) and the complement of `openalex` (journal metadata): IA sees whole works — including self-published manuals and out-of-print monographs no journal index will ever list.

## Query semantics (verbatim — no automatic scoping)

The query is sent **as-is**: whole-book full text is the point, so scoping to title/abstract would defeat it (`--fields` has no effect here and warns once). Works well:

- Phrases: `"cognitive debt"` (quotes required for exact phrases)
- Field scoping into metadata: `meta_title:(morphogenesis)`, `meta_creator:("Sagan")`
- Boolean: `AND` / `OR` / `NOT`

Results are **page-level**: one book matching on 30 pages returns 30 hits — GalenQ collapses them to one entry per work, keeping the top match's page reference (`Match: p.135: ...context...` in text output, `snippet` in JSON). `total` counts full-text hits, not works.

## Result fields

- `Match: p.N: ...` / JSON `snippet` — where inside the work the query hit
- `availability` varies: many items are **fully readable online**; some are **lending-only** (1-loan system). Cite accordingly.
- No citation counts, no retraction pipeline, no discipline taxonomy (`fields` distribution is not emitted) — pair with `openalex` for metadata-level analysis of the same works.

## Fetch

`fetch ia <identifier>` pulls the metadata record (title, creators, date, description) from `archive.org/metadata`. Identifiers look like `changesinextrace00maca` (the `_id`'s part before `|` in search output).

## Copyright caution

IA mixes public-domain works with lending-library titles still under copyright. A hit proves the text exists in a scanned copy — check rights status before quoting at length.

## Examples

```bash
# Whole-book phrase search
bin/GalenQ search ia '"cognitive debt"' --max 5

# Gray-literature hunting: self-published technical manuals
bin/GalenQ search ia '"wallenius noncentral hypergeometric"' --max 5

# Page-level hit in a specific work (fetch the record)
bin/GalenQ fetch ia changesinextrace00maca
```
