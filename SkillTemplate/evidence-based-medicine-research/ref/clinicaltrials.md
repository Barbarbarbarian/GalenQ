# ClinicalTrials.gov Query Syntax

Basic: `bin/GalenQ search clinicaltrials "<query>"`

The v2 API uses keyword matching across study conditions, titles, interventions, and locations.

## Sort Options

| Sort value | Behavior |
|---|---|
| (default) | Unsorted (performance reason — API returns studies as found) |
| `relevance` | Sort by relevance to the query |
| `pub_date` | Last update date (descending) |

## Tips

- Use simple, specific terms for better results
- Combine condition + intervention: `asthma montelukast`
- The API returns total count when `countTotal` is enabled (automatically done)
- For comprehensive searches, try multiple keyword variations

## Study Status Values

`RECRUITING`, `ACTIVE_NOT_RECRUITING`, `COMPLETED`, `TERMINATED`, `WITHDRAWN`, `NOT_YET_RECRUITING`, `UNKNOWN`, `SUSPENDED`

## Examples

```bash
# Search by condition
bin/GalenQ search clinicaltrials "asthma children" --max 5

# Condition + intervention
bin/GalenQ search clinicaltrials "pembrolizumab lung cancer" --max 5

# By relevance
bin/GalenQ search clinicaltrials "COVID-19 vaccine" --max 5 --sort relevance

# By last update
bin/GalenQ search clinicaltrials "diabetes China" --max 5 --sort pub_date
```
