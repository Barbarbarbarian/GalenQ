# PubMed Query Syntax

Basic: `bin/GalenQ search pubmed "<query>"`

## Automatic field scoping (default)

Unqualified **standalone** terms are scoped as `(term[tiab] OR term[au])` — PubMed's own automatic term mapping minus the noisy fields (journal, affiliation, MeSH), with an author-field fallback so bare surnames in citation-lookup queries still hit. Quoted phrases get `[tiab]` only. **Trailing tag units are never split**: `Scoville WB[au]`, `loss of recent memory[ti]`, `Nature Methods[Journal]` are single units in PubMed's grammar — GalenQ passes them through untouched. Already-qualified terms, boolean operators, and bare years also pass through. `--fields all` disables scoping entirely; `--explain` shows the rewrite.

Known PubMed quirk: a **quoted phrase + field tag returns zero when the phrase is absent from PubMed's phrase index** — even exact paper titles can miss (`"Loss of recent memory"[ti]` → 0). Drop the quotes (words AND automatically): `loss of recent memory[ti]` → hits.

## Journal exclusion

`--exclude-journal "A,B"` appends `NOT ("A"[Journal] OR "B"[Journal])` server-side. PubMed matches the **full NLM journal title** — copy the name exactly as shown in output (`The aging male` alone matches 0 records; the full `The aging male : the official journal of...` matches all of them). If a name still appears in results, GalenQ prints an "Exclusion no-op" note.

## Retraction awareness

Retracted papers are flagged from data already in the EFetch response (no extra API calls): ` [RETRACTED]` after the title in text output; `retracted: true` + `retraction_type` (e.g. "Retracted Publication", "Retraction Notice", "Retraction in") in `--json`. Expression-of-concern records get ` [EXPRESSION OF CONCERN]`. Works on both `search` and `fetch`.

## Cross-database lookup: DOI is the join key

When another database hands you a DOI (e.g., an openalex hit whose abstract is missing), resolve it to a PMID in one exact query:

```bash
bin/GalenQ search pubmed "10.1016/j.cels.2016.01.004[doi]" --max 1 --fields all
bin/GalenQ fetch pubmed <PMID>    # full abstract + retraction check
```

Title-phrase search is NOT a reliable locator (PubMed's phrase indexing splits long phrases); `[doi]` is the precise join key across databases. Never guess PMIDs.

## Boolean Operators (must be uppercase)

| Operator | Example |
|---|---|
| `AND` | `diabetes AND treatment` — both terms |
| `OR` | `"heart attack" OR "myocardial infarction"` — either term |
| `NOT` | `cancer NOT review` — exclude |
| `( )` | `(asthma OR wheezing) AND children` — group |

## Field Tags (add in square brackets)

| Tag | Scope | Example |
|---|---|---|
| `[ti]` | Title | `vaccine[ti] AND safety` |
| `[ab]` | Abstract | `treatment[ab]` |
| `[tiab]` | Title or Abstract | `machine learning[tiab]` |
| `[au]` | Author (last name + initials) | `smith ja[au]` |
| `[ta]` | Journal abbreviation | `"Nat Commun"[ta]` |
| `[dp]` | Date (use colon for range) | `2023:2025[dp]` |
| `[pt]` | Publication type | `"systematic review"[pt]` |
| `[mh]` | MeSH (includes narrower terms) | `"Diabetes Mellitus"[mh]` |
| `[majr]` | MeSH major topic (main focus) | `"Diabetes Mellitus"[majr]` |
| `[nm]` | Substance name | `metformin[nm]` |
| `[la]` | Language | `english[la]` |
| `[sb]` | Subset / filter | `free full text[sb]`, `systematic review[sb]` |
| `[doi]` | DOI | `10.1038/nature12345[doi]` |
| `[pmid]` | PubMed ID | `12345678[pmid]` |
| `[ad]` | Affiliation | `colorado[ad]` |

## MeSH Subheadings

Place after MeSH term: `diabetes mellitus, type 2/drug therapy[mh]`

| Subheading | Meaning |
|---|---|
| `/diagnosis` | Diagnostic methods |
| `/drug therapy` | Pharmaceutical treatment |
| `/epidemiology` | Disease patterns |
| `/etiology` | Causes |
| `/prevention & control` | Preventive measures |
| `/therapy` | Treatment approaches |
| `/genetics` | Genetic aspects |
| `/metabolism` | Metabolic aspects |

## Advanced Features

- **Phrase searching** — use `"double quotes"` to disable automatic term mapping: `"pain management"`
- **Truncation** — `arthroplast*` finds arthroplasty, arthroplasties, etc.
- **Proximity** — `"treatment time"[tiab:~3]` finds terms within N words
- **MeSH explosion** — `[mh:noexp]` disables narrower term inclusion

## Common Publication Types

`"Meta-Analysis"[pt]`, `"Randomized Controlled Trial"[pt]`, `"Review"[pt]`, `"Systematic Review"[pt]`, `"Clinical Trial"[pt]`, `"Observational Study"[pt]`

## Examples

```bash
# Systematic reviews on asthma
bin/GalenQ search pubmed "(asthma OR wheezing) AND systematic review[sb]" --max 10

# Recent RCTs
bin/GalenQ search pubmed "vaccine[ti] AND randomized controlled trial[pt]" --max 10 --sort pub_date

# Author search
bin/GalenQ search pubmed "smith[au] AND 2024[dp]" --max 5

# MeSH + keyword combined
bin/GalenQ search pubmed "diabetes mellitus[mh] AND treatment[tiab] AND 2023:2025[dp]" --max 10

# Drug-specific
bin/GalenQ search pubmed "(metformin[nm] OR insulin[nm]) AND diabetes type 2[mh]" --max 10
```
