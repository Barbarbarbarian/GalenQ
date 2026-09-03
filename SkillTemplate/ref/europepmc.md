# Europe PMC Query Syntax

Basic: `bin/GalenQ search europepmc "<query>"`

## Automatic field scoping (default)

Unqualified terms become `(TITLE_ABS:term OR AUTH:term)` — title/abstract scoping with an author-field fallback, so natural citation-lookup queries ('Scoville Milner loss of recent memory...') hit via the author field. **Stopwords pass through bare**: EPMC drops them unqualified, but a field-scoped stopword (`TITLE_ABS:of`) matches NOTHING and kills the whole AND-chain. Already-qualified terms (`TITLE:`, `AUTH:`, groups like `TITLE:(gene therapy)`), boolean operators, and bare years pass through untouched. `--fields all` disables scoping; `--explain` shows the rewrite.

Known EPMC tokenizer quirk: question words and punctuation tokens (`what`, `H.M`) never match tokenized titles ("What's new..." is not indexed as "what") — a query containing them can miss its target at ANY scoping level, including EPMC's own website. Drop them and keep the content words: 'Corkin amnesic patient' hits what 'Corkin what is new...' cannot.

## Journal exclusion

`--exclude-journal "A,B"` appends `NOT (JOURNAL:"A" OR JOURNAL:"B")` server-side. Pass journal titles as shown in output; if a name still appears, GalenQ prints an "Exclusion no-op" note.

## Retraction awareness

Retracted papers are flagged from `commentCorrectionList` types ("Retraction of/in") already in the core-JSON response (no extra API calls), with the `Retracted:` title prefix as fallback: ` [RETRACTED]` after the title in text output; `retracted`/`retraction_type` in `--json`. Works on both `search` and `fetch`.

## Boolean Operators

Same as PubMed: `AND`, `OR`, `NOT`, `( )`. Must be uppercase. Space between terms works as implicit `AND`.

## Field Qualifiers (colon syntax)

### Bibliographic fields

| Qualifier | Example |
|---|---|
| `TITLE:` | `TITLE:(gene therapy)` |
| `ABSTRACT:` | `ABSTRACT:(machine learning)` |
| `BODY:` | Full-text body: `BODY:CRISPR` |
| `AUTH:` | Author name: `AUTH:smith` |
| `AFFILIATION:` | Author affiliation: `AFFILIATION:(Stanford University)` |
| `JOURNAL:` | Journal title: `JOURNAL:nature` |
| `DOI:` | DOI: `DOI:10.1038/s41586-023` |
| `PMCID:` | PubMed Central ID: `PMCID:PMC1234567` |
| `EXT_ID:` | PubMed ID: `EXT_ID:10826746` |
| `PUB_YEAR:` | Year (supports range): `PUB_YEAR:[2000 TO 2001]` |
| `FIRST_PDATE:` | First publication date: `FIRST_PDATE:[2023-01-01 TO 2024-12-31]` |
| `E_PDATE:` | Electronic publication date: `E_PDATE:[2000-01-01 TO 2010-12-30]` |
| `P_PDATE:` | Print publication date: `P_PDATE:1982-10-01` |

### Filter fields

| Qualifier | Example |
|---|---|
| `OPEN_ACCESS:Y` | Open access only: `CRISPR OPEN_ACCESS:Y` |
| `HAS_PDF:Y` | Has PDF: `asthma HAS_PDF:Y` |
| `HAS_ABSTRACT:Y` | Has abstract: `malaria HAS_ABSTRACT:Y` |
| `IN_PMC:Y` | In PubMed Central: `gene therapy IN_PMC:Y` |
| `SRC:` | Source: `SRC:MED` (PubMed), `SRC:PMC` (full text in PMC), `SRC:PPR` (preprint) |
| `LANG:` | Language (ISO 639-2 code): `LANG:eng`, `LANG:fre`, `LANG:spa`, `LANG:deu`, `LANG:zho`, `LANG:jpn` |
| `PUB_TYPE:` | Publication type: `PUB_TYPE:review`, `PUB_TYPE:"journal article"` |
| `LICENSE:` | License: `LICENSE:"CC BY"` |
| `HAS_SUPPL:Y` | Has supplementary data |
| `GRANT_AGENCY:` | Funder: `GRANT_AGENCY:wellcome` |
| `KW:` | Keyword / MeSH term: `KW:galactosylceramides` |
| `CHEM:` | MeSH substance: `CHEM:propantheline` |
| `DISEASE:` | Text-mined disease: `DISEASE:dysthymias` |
| `GENE_PROTEIN:` | Text-mined gene/protein: `GENE_PROTEIN:gng11` |

### Language codes (ISO 639-2)

`eng` English, `fre` French, `deu` German, `spa` Spanish, `ita` Italian, `zho` Chinese, `jpn` Japanese, `rus` Russian, `ara` Arabic, `por` Portuguese

## Examples

```bash
# Open access articles on long COVID
bin/GalenQ search europepmc "TITLE:(long COVID) AND OPEN_ACCESS:Y" --max 10

# English review articles with full text
bin/GalenQ search europepmc "asthma AND PUB_TYPE:review AND LANG:eng AND HAS_PDF:Y" --max 10

# By journal with citation sort
bin/GalenQ search europepmc "JOURNAL:nature AND CRISPR" --max 5 --sort cited

# Recent publications
bin/GalenQ search europepmc "asthma children" --max 10 --sort pub_date

# Systematic reviews
bin/GalenQ search europepmc "TITLE:(systematic review) AND asthma" --max 10

# Specific author and year range
bin/GalenQ search europepmc "AUTH:smith AND FIRST_PDATE:[2023-01-01 TO 2024-12-31]" --max 5

# Chinese language articles
bin/GalenQ search europepmc "asthma AND LANG:zho AND HAS_ABSTRACT:Y" --max 10
```
