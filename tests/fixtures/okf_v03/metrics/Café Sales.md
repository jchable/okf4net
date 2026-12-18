---
type: Attested Computation
title: Café Sales
description: Counts sample café sales.
tags: [sales]
runtime: postgres
executor:
  resource: old.md
generated: { by: process:import, at: "2026-09-23" }
verified: { by: "human:ada", at: "2026-09-24" }
stale_after: "2026-09-26"
---

# Sales

See the [pending review](/pending.md), [editorial notes](/notes.md), and
[sample data](/sample.txt).

## Computation

```sql
SELECT 2 AS sales;
```
