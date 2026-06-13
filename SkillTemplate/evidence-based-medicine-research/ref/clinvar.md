# ClinVar Query Syntax

Basic: `bin/GalenQ search clinvar "<query>"`

ClinVar is NCBI's database of clinical variant interpretations. It supports
the same E-utilities search syntax as PubMed.

## Boolean Operators (must be uppercase)

| Operator | Example |
|---|---|
| `AND` | `TP53 AND R175H` — both terms |
| `OR` | `BRCA1 OR BRCA2` — either term |
| `NOT` | `pathogenic NOT benign` — exclude |
| `( )` | `(TP53 OR BRCA1) AND pathogenic` — group |

## Field Tags (add in square brackets)

| Tag | Scope | Example |
|---|---|---|
| `[gene]` | Gene symbol | `BRCA1[gene] AND pathogenic` |
| `[var]` | Variation name | `R175H[var]` |
| `[chr]` | Chromosome | `17[chr]` |
| `[clinical significance]` | Clinical significance | `pathogenic[clinical significance]` |
| `[review status]` | Review status | `reviewed by expert panel[review status]` |
| `[pub]` | PubMed ID | `12345678[pub]` |
| `[acc]` | Accession | `RCV000123456[acc]` |
| `[prop]` | Property | `nonsense[prop]` |

### Clinical Significance Values

`Pathogenic`, `Likely pathogenic`, `Uncertain significance`, `Likely benign`, `Benign`, `Conflicting interpretations`, `drug response`, `risk factor`, `protective`

### Review Status Values

`practice guideline`, `reviewed by expert panel`, `criteria provided, multiple submitters no conflicts`, `criteria provided, single submitter`, `no assertion criteria provided`, `no assertion provided`

## Examples

```bash
# Search by gene and variant
bin/GalenQ search clinvar "TP53 AND R175H" --max 10

# Pathogenic variants in BRCA1
bin/GalenQ search clinvar "BRCA1 AND pathogenic[clinical significance]" --max 10

# Expert-reviewed variants on chromosome 17
bin/GalenQ search clinvar "17[chr] AND reviewed by expert panel[review status]" --max 10

# Fetch variant details
bin/GalenQ fetch clinvar "1277778"
```
