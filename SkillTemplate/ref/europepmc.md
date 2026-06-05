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
| `PMCID:` | `PMCID:PMC1234567` |
| `OPEN_ACCESS:Y` | `CRISPR OPEN_ACCESS:Y` |
| `FIRST_PDATE:` | `FIRST_PDATE:[2023-01-01 TO 2024-12-31]` |
| `AFFILIATION:` | `AFFILIATION:(Stanford University)` |
| `SRC:` | `SRC:MED` (PubMed), `SRC:PMC` (full text in PMC) |

## Boolean Operators

Same as PubMed: `AND`, `OR`, `NOT`, `( )`. Must be uppercase.

## Examples

```bash
# Open access articles on long COVID
bin/GalenQ search europepmc "TITLE:(long COVID) AND OPEN_ACCESS:Y" --max 10

# By journal with citation sort
bin/GalenQ search europepmc "JOURNAL:nature AND CRISPR" --max 5 --sort cited

# Recent publications
bin/GalenQ search europepmc "asthma children" --max 10 --sort pub_date

# Systematic reviews
bin/GalenQ search europepmc "TITLE:(systematic review) AND asthma" --max 10

# Specific author and year
bin/GalenQ search europepmc "AUTH:smith AND FIRST_PDATE:[2023-01-01 TO 2024-12-31]" --max 5
```
