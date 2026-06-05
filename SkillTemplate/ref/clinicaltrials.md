# ClinicalTrials.gov Query Syntax

Basic: `bin/GalenQ search clinicaltrials "<query>"`

Syntax is keyword matching. Combine terms with spaces. No complex field qualifiers or Boolean operators are available.

## Tips

- Use simple, specific terms for better results
- Add condition + intervention together: `asthma montelukast`
- The API returns all matching studies (limited by `--max`)

## Status Values (returned in output)

`RECRUITING`, `ACTIVE_NOT_RECRUITING`, `COMPLETED`, `TERMINATED`, `WITHDRAWN`, `NOT_YET_RECRUITING`, `UNKNOWN`

## Examples

```bash
# Search by condition
bin/GalenQ search clinicaltrials "asthma children" --max 5

# Search by condition + intervention
bin/GalenQ search clinicaltrials "pembrolizumab lung cancer" --max 5

# Search by condition + phase
bin/GalenQ search clinicaltrials "COVID-19 vaccine phase 3" --max 5
```
