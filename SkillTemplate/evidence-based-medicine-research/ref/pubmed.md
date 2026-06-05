# PubMed Query Syntax

Basic: `bin/GalenQ search pubmed "<query>"`

## Field Tags (add in square brackets)

| Tag | Filters | Example |
|---|---|---|
| `[sb]` | Systematic Reviews | `asthma systematic review[sb]` |
| `[ti]` | Title only | `vaccine[ti] AND safety` |
| `[tiab]` | Title / Abstract | `gene therapy[tiab]` |
| `[au]` | Author | `smith[au]` |
| `[dp]` | Date range | `2023:2025[dp]` |
| `[pt]` | Publication type | `randomized controlled trial[pt]` |
| `[mh]` | MeSH term | `Diabetes Mellitus[mh]` |

## Boolean Operators (uppercase)

- `AND` — both terms: `asthma AND children`
- `OR` — either term: `(asthma OR wheezing)`
- `NOT` — exclude: `asthma NOT exercise`

## Examples

```bash
# Systematic reviews
bin/GalenQ search pubmed "(asthma OR wheezing) AND treatment[sb]" --max 10

# Recent RCTs
bin/GalenQ search pubmed "vaccine[ti] AND randomized controlled trial[pt]" --max 10 --sort pub_date

# Author + year
bin/GalenQ search pubmed "smith[au] AND 2024[dp]" --max 5
```
