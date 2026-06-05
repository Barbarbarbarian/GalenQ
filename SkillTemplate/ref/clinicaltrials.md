# ClinicalTrials.gov Query Syntax

Basic: `bin/GalenQ search clinicaltrials "<query>"`

ClinicalTrials.gov v2 API uses simple keyword matching. No complex field qualifiers or Boolean operators in basic search.

## Tips

- Use simple, specific terms for better results
- Combine condition + intervention: `asthma montelukast`
- The API returns all matching studies (controlled by `--max`)
- For comprehensive searches, try multiple keyword variations

## Study Status Values

`RECRUITING` — actively recruiting participants
`ACTIVE_NOT_RECRUITING` — ongoing but not recruiting
`COMPLETED` — study completed
`TERMINATED` — stopped early
`WITHDRAWN` — withdrawn before enrollment
`NOT_YET_RECRUITING` — approved, not started
`UNKNOWN` — status unknown

## Examples

```bash
# Search by condition
bin/GalenQ search clinicaltrials "asthma children" --max 5

# Condition + intervention
bin/GalenQ search clinicaltrials "pembrolizumab lung cancer" --max 5

# Condition + phase
bin/GalenQ search clinicaltrials "COVID-19 vaccine phase 3" --max 5

# Condition + location
bin/GalenQ search clinicaltrials "diabetes China" --max 5
```
