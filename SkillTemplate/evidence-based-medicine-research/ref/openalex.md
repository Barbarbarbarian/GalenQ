# OpenAlex Query Syntax

Basic: `bin/GalenQ search openalex "<query>"`

OpenAlex indexes 250M+ scholarly works. Search covers titles, abstracts, and full text.

## Boolean & Fields

The basic `search` parameter does NOT support `AND`/`OR`/`NOT` or field qualifiers.
Use precise keywords and quotes (`"machine learning"`) for better results.

## Sort Options

| Sort value | Behavior |
|---|---|
| (default) | Relevance score |
| `pub_date` | Publication date (descending) |
| `cited` | Citation count (descending) |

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
| Find influential papers | Narrow query + `--sort cited` (only when results < 1K) |
| Known vague concept | Semantic search with paragraph description |
| Latest research | `--sort pub_date` |

## Examples

```bash
# Keyword search (relevance sort)
bin/GalenQ search openalex "machine learning drug discovery" --max 10

# By citation count (query must be narrow)
bin/GalenQ search openalex '"protein language model"' --max 10 --sort cited

# Semantic search (natural language)
bin/GalenQ search openalex "how does the brain predict upcoming words during conversation" --semantic --max 5

# Recent publications
bin/GalenQ search openalex "CRISPR" --max 10 --sort pub_date

# Pagination
bin/GalenQ search openalex "machine learning" --max 10 --offset 10
```
