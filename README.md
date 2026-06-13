# GalenQ

Biomedical and scholarly literature search tool with CLI and MCP interfaces.
Supports PubMed, Europe PMC, ClinicalTrials.gov, OpenAlex, and ClinVar.

## Features

- **Search** — Search across 5 databases with keyword or AI semantic search
- **Abstracts** — Fetch full article abstracts and trial protocols
- **Sort** — By relevance, publication date, or citation count
- **CLI** — System.CommandLine interface with tab completion
- **MCP Server** — Exposes `search_literature` and `fetch_article` tools via stdio
- **AOT** — Native binaries, no .NET runtime required

## Usage

```bash
# Search literature
galenq search pubmed "asthma treatment" --max 10
galenq search europepmc "long covid" --max 20 --sort cited
galenq search openalex "machine learning" --max 5

# AI semantic search (openalex only, paragraph-length queries)
galenq search openalex "how does the brain predict words during conversation" --semantic

# Search clinical trials
galenq search clinicaltrials "COVID-19 vaccine" --max 5

# Search ClinVar for variant interpretations
galenq search clinvar "TP53 R175H" --max 5
galenq search clinvar "BRCA1 AND pathogenic[clinical significance]" --max 10

# Fetch details
galenq fetch pubmed 39737528
galenq fetch clinvar "1277778"
galenq fetch europepmc 42103518
galenq fetch clinicaltrials NCT04108377
galenq fetch openalex 10.1038/s41586-018-0094-2

# List supported databases
galenq databases

# Search without abstracts (metadata only)
galenq search pubmed "topic" --max 5 --no-abstract
```

## Project Structure

```
GalenQ.sln
├── GalenQ.Core/       — Shared logic: ILiteratureService, PubMed, Europe PMC, ClinicalTrials, OpenAlex, ClinVar
├── GalenQ.CLI/        — AOT console app (System.CommandLine 3.0-preview)
├── GalenQ.MCP/        — AOT MCP Server (ModelContextProtocol SDK)
├── GalenQ.Tests/      — xUnit tests
└── SkillTemplate/     — AI Agent skill templates
    ├── evidence-based-medicine-research/  — Full evidence report workflow
    └── biomed-qa/                         — Quick biomedical Q&A
```

## Build

```bash
dotnet build
dotnet test
./Publish.ps1 -Version 1.0.0   # AOT publish
```

## Supported Databases

| Database | Coverage | API Key | Sort |
|---|---|---|---|
| `pubmed` | 36M+ biomedical citations | Optional (3→10 req/s) | relevance, pub_date |
| `europepmc` | 40M+ records + preprints | No | relevance, pub_date, cited |
| `clinicaltrials` | 500K+ clinical trials | No | relevance |
| `openalex` | 250M+ scholarly works | No (usage-based billing) | relevance, pub_date, cited |
| `clinvar` | 2M+ variant interpretations | Optional (3→10 req/s) | relevance, pub_date |

## License

MIT

## Acknowledgements

This project relies on the following freely available data sources:

- **PubMed** — National Center for Biotechnology Information (NCBI), U.S. National Library of Medicine. Funded by U.S. taxpayers through federal government appropriations.
- **Europe PMC** — European Bioinformatics Institute (EMBL-EBI). Funded by European taxpayers through the European Commission and national research funders.
- **ClinicalTrials.gov** — U.S. National Library of Medicine. Funded by U.S. taxpayers through federal government appropriations.
- **ClinVar** — National Center for Biotechnology Information (NCBI), U.S. National Library of Medicine. Funded by U.S. taxpayers through federal government appropriations.
- **OpenAlex** — OurResearch. Funded by Arcadia, the Alfred P. Sloan Foundation, and others.
