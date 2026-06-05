# ClinicalTrials.gov Query Syntax

Basic: `bin/GalenQ search clinicaltrials "<query>"`

Syntax is simple keyword matching. Combine multiple terms with spaces.

## Examples

```bash
# Search by condition
bin/GalenQ search clinicaltrials "asthma children" --max 5

# Search by drug / intervention
bin/GalenQ search clinicaltrials "pembrolizumab lung cancer" --max 5
```
