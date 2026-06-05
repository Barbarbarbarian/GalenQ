# OpenAlex Query Syntax

Basic: `bin/GalenQ search openalex "<query>"`

## Sort Options

| Sort value | Behavior |
|---|---|
| (default) | Relevance |
| `pub_date` | Publication date (desc) |
| `cited` | Citation count (desc) |

## Semantic Search

`bin/GalenQ search openalex "<paragraph>" --semantic`

Uses AI embeddings for meaning-based matching. Best for longer, natural language queries. Max 2,000 characters, max 50 results.

## Examples

```bash
# Keyword search
bin/GalenQ search openalex "machine learning drug discovery" --max 10

# By citation count (narrow queries only)
bin/GalenQ search openalex '"protein language model"' --max 10 --sort cited

# Semantic search
bin/GalenQ search openalex "how does the brain predict words during conversation" --semantic --max 5

# Recent publications
bin/GalenQ search openalex "CRISPR" --max 10 --sort pub_date
```
