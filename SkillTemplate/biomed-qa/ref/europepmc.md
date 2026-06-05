# Europe PMC Query Syntax

Basic: `bin/GalenQ search europepmc "<query>"`

## Field Qualifiers (colon syntax)

| Qualifier | Example |
|---|---|
| `TITLE:` | `TITLE:(gene therapy)` |
| `AUTH:` | `AUTH:smith` |
| `ABSTRACT:` | `ABSTRACT:(machine learning)` |
| `DOI:` | `DOI:10.1038/s41586-023` |
| `JOURNAL:` | `JOURNAL:nature` |
| `OPEN_ACCESS:Y` | `CRISPR OPEN_ACCESS:Y` |
| `FIRST_PDATE:` | `FIRST_PDATE:[2023-01-01 TO 2024-12-31]` |

## Examples

```bash
# Open access articles on a topic
bin/GalenQ search europepmc "TITLE:(long covid) AND OPEN_ACCESS:Y" --max 10

# By journal with citation sort
bin/GalenQ search europepmc "JOURNAL:nature AND CRISPR" --max 5 --sort cited

# Recent publications
bin/GalenQ search europepmc "asthma children" --max 10 --sort pub_date
```
