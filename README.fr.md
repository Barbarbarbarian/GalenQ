# GalenQ

> **Langues :** [English](README.md) | Français | [简体中文](README.zh-CN.md)

Outil de recherche de littérature biomédicale et scientifique avec interfaces CLI et MCP.
Prend en charge PubMed, Europe PMC, ClinicalTrials.gov et OpenAlex.

## Fonctionnalités

- **Recherche** — Interrogez 4 bases de données par mots-clés ou par recherche sémantique IA
- **Résumés** — Récupérez les résumés complets d'articles et les protocoles d'essais cliniques
- **Tri** — Par pertinence, date de publication, nombre de citations ou impact récent (`cited_recent`)
- **CLI** — Interface System.CommandLine avec complétion par tabulation
- **Serveur MCP** — Expose les outils `search_literature` et `fetch_article` via stdio
- **AOT** — Binaires natifs, aucun runtime .NET requis

## Utilisation

```bash
# Rechercher de la littérature
galenq search pubmed "asthma treatment" --max 10
galenq search europepmc "long covid" --max 20 --sort cited
galenq search openalex "machine learning" --max 5

# Recherche sémantique IA (openalex uniquement, requêtes d'une phrase)
galenq search openalex "how does the brain predict words during conversation" --semantic

# Recherche fusionnée multi-bases : 6 bases littéraires en parallèle, intercalées,
# dédupliquées par DOI/titre (sources par résultat, distribution des disciplines)
galenq search all "protein folding" --max 15
galenq search all "panleukopenia vaccination" --species feline --max 15

# Contrainte d'espèce structurée (--species) : traduite par base (texte + MeSH sur
# pubmed/europepmc, filtre titre/résumé sur openalex), jamais abandonnée par la dégradation
galenq search pubmed "stress leukogram neutrophilia" --species cats --max 10

# Boule de neige citationnelle : les voisins algorithmiques d'un travail (openalex)
galenq related openalex W3161425918
# Diffusion des idées : qui cite un travail, par discipline (openalex)
galenq cited openalex W3161425918 --max 20

# Rechercher des essais cliniques
galenq search clinicaltrials "COVID-19 vaccine" --max 5

# Récupérer les détails
galenq fetch pubmed 39737528
galenq fetch europepmc 42103518
galenq fetch clinicaltrials NCT04108377
galenq fetch openalex 10.1038/s41586-018-0094-2

# Lister les bases de données prises en charge
galenq databases

# Recherche sans les résumés (métadonnées uniquement)
galenq search pubmed "topic" --max 5 --no-abstract
```

## Structure du projet

```
GalenQ.sln
├── GalenQ.Core/       — Logique partagée : ILiteratureService, PubMed, Europe PMC, ClinicalTrials, OpenAlex
├── GalenQ.CLI/        — Application console AOT (System.CommandLine 3.0-preview)
├── GalenQ.MCP/        — Serveur MCP AOT (SDK ModelContextProtocol)
├── GalenQ.Tests/      — Tests xUnit
└── SkillTemplate/     — Modèles de skills pour agents IA
    ├── evidence-based-medicine-research/  — Flux complet de rapport basé sur les preuves
    └── biomed-qa/                         — Questions/réponses biomédicales rapides
```

## Compilation

```bash
dotnet build
dotnet test
./Publish.ps1 -Version 1.0.0   # Publication AOT
```

## Bases de données prises en charge

| Base de données | Couverture | Clé API | Tri |
|---|---|---|---|
| `pubmed` | 36M+ citations biomédicales | Facultative (3→10 req/s) | relevance, pub_date |
| `europepmc` | 40M+ notices + prépublications | Non | relevance, pub_date, cited |
| `clinicaltrials` | 500K+ essais cliniques | Non | relevance |
| `openalex` | 250M+ travaux scientifiques, toutes disciplines | Non (facturation à l'usage) | relevance, pub_date, cited, cited_recent |
| `arxiv` | Prépublications physique, maths, informatique, q-bio | Non (limitation par IP) | relevance, pub_date |
| `hal` | Archive ouverte française, toutes disciplines + littérature grise | Non | relevance, newest |
| `ia` | Internet Archive : recherche plein texte DANS les livres (domaine public, thèses, rapports) | Non | relevance |

## Guide de tri (et ses pièges)

Chaque tri répond à une question différente — un mauvais choix induit en erreur silencieusement :

| Objectif | Utilisez | Attention à |
|---|---|---|
| Les meilleurs résultats sur un sujet | `relevance` (par défaut) | « Pertinence » = correspondance de fréquence de termes, **pas** l'importance |
| Les articles les plus récents | `pub_date` | Récent ≠ à fort impact. `pub_date` sur PubMed est la date d'*indexation* — un article fraîchement indexé d'une revue de faible qualité peut devancer Nature Methods. Voir le piège ci-dessous. |
| Les articles les plus cités de tous les temps | `cited` | Favorise les **classiques historiques** — un article de 2015 bat un de 2025. Ajoutez une année (ex. `2024-2026`) pour restreindre. |
| Travaux récents à fort impact | `cited_recent` (openalex) | 3 dernières années uniquement ; ensemble trié par pertinence puis reclassé par citations |

### Piège : `--sort pub_date` fait remonter ce qui vient d'être indexé, pas ce qui a de l'impact

```bash
# ❌ Usage naïf — récent par date d'indexation, dominé par les revues à faible facteur d'impact
galenq search pubmed "bioinformatics" --max 15 --sort pub_date

# ✅ Restreignez à une revue de premier plan pour voir les vrais travaux de pointe
galenq search pubmed "Nature Methods[Journal] AND bioinformatics[Title/Abstract]" --max 15 --sort pub_date

# ✅ Ou utilisez openalex cited_recent pour les travaux récents à fort impact dans le domaine
galenq search openalex "bioinformatics" --max 15 --sort cited_recent
```

GalenQ ne filtre **pas** silencieusement par réputation de revue (cela imposerait une liste figée qui se périmerait vite et passerait outre votre intention). À la place, il affiche une note lorsque vous triez par `pub_date` — lisez les noms de revues et jugez par vous-même.

## Licence

MIT

## Remerciements

Ce projet s'appuie sur les sources de données librement accessibles suivantes :

- **PubMed** — National Center for Biotechnology Information (NCBI), U.S. National Library of Medicine. Financé par les contribuables américains via les crédits du gouvernement fédéral.
- **Europe PMC** — European Bioinformatics Institute (EMBL-EBI). Financé par les contribuables européens via la Commission européenne et les bailleurs nationaux de recherche.
- **ClinicalTrials.gov** — U.S. National Library of Medicine. Financé par les contribuables américains via les crédits du gouvernement fédéral.
- **OpenAlex** — OurResearch. Financé par Arcadia, la Alfred P. Sloan Foundation, et d'autres.
