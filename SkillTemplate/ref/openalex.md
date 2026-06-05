# OpenAlex Query Syntax

Basic: `bin/GalenQ search openalex "<query>"`

OpenAlex uses simple keyword search across titles, abstracts, and full text. No complex field qualifiers in the basic search.

## Sort Options

| Sort value | Behavior |
|---|---|
| (default) | Relevance |
| `pub_date` | Publication date (descending) |
| `cited` | Citation count (descending) |

## Semantic Search

`bin/GalenQ search openalex "<paragraph>" --semantic`

Uses AI embeddings (GTE Large EN) for meaning-based matching instead of keyword matching.
- Best for: longer, natural language descriptions of what you want to find
- Max input: 2,000 characters
- Max results: 50
- Rate limit: 1 request/second
- Cannot combine with certain filters (country_code, cited_by_count)

## Tips

- **Narrow + `--sort cited`** — when search returns < 1K results, using citation sort finds the most influential papers
- **Default sort (relevance)** — better for broad/discovery searches
- **Semantic search** — excellent for interdisciplinary topics where you lack precise terminology

## Examples

```bash
# Keyword search
bin/GalenQ search openalex "machine learning drug discovery" --max 10

# By citation count (only when query is narrow)
bin/GalenQ search openalex '"protein language model"' --max 10 --sort cited

# Semantic search
bin/GalenQ search openalex "how does the brain predict words during conversation" --semantic --max 5

# Recent publications
bin/GalenQ search openalex "CRISPR" --max 10 --sort pub_date
```
