# Sample bundles

Four sample Open Knowledge Format v0.3 bundles support manual testing and the sample
applications. The test corpus is documented separately in
[`tests/fixtures/`](../tests/fixtures/README.md), which describes input bundles and
CLI snapshots. The two upstream bundles are used together by
[`samples/catalog-explorer/`](../samples/catalog-explorer/README.md);
`acme_retail` alone is also consumed by
[`samples/acme-retail-agent/`](../samples/acme-retail-agent/README.md),
and `ga4` alone by
[`samples/agents-quickstart/`](../samples/agents-quickstart/README.md) and
[`samples/agents-handoff/`](../samples/agents-handoff/README.md) (which
writes only to a temporary copy of it).

## Acme Retail

A fictional retail company's bundle. It exercises parts of the spec a
minimal synthetic bundle can't: `Metric` and `Policy` concepts, a `Skill`,
an `Attested Computation` pair (`runtime: bigquery`) with its executor and
attester, trust tiers (`verified`), staleness (`stale_after`), and a
deprecated concept kept for historical reproducibility.

### Provenance

Copied verbatim from `bundles/acme_retail` in
`open-knowledge-format/open-knowledge-format` at commit `527e81a`. The
previous copy came from `okf/bundles/acme_retail` in
`GoogleCloudPlatform/knowledge-catalog` at `3fcbb9f`. The bundle is licensed
under the Apache License, Version 2.0. See `LICENSE.Apache-2.0` and `NOTICE`.
[Current source](https://github.com/open-knowledge-format/open-knowledge-format/tree/527e81aff55992be21507e97004286789126f88c/bundles/acme_retail) · [Previous source](https://github.com/GoogleCloudPlatform/knowledge-catalog/tree/3fcbb9f828c2f23d109c855ee403c3a4c81f3a96/okf/bundles/acme_retail)

### What's different from upstream

The copy excludes `viz.html`, a generated artifact of the upstream Python
`reference_agent` visualizer. The upstream `attesters/sql_equality.py` ships
with the bundle as the `attester.resource` target of its two computations.
The agent sample describes what it takes to execute and attest those BigQuery
computations. [Acme Retail agent sample](../samples/acme-retail-agent/README.md)

### Validating

```bash
dotnet run --project src/OKF4net.Cli -- validate bundles/acme_retail
```

Exits `0` (conformant) with 9 concepts, 0 errors, 4 warnings, and 0 info
diagnostics. The three `Metric` concepts and `skills/run-on-bq.md` each
trigger the §4.1 warning for a missing recommended `resource` field. OKF
v0.3 §5 accepts the bundle's date-only values as midnight UTC. The copy
declares v0.3, uses a leading `/` for bundle-root path fields (§6.2), and
links the deprecated gross-margin metric to its successor with
`superseded_by` (§5.4).

## Meridian Transit

A self-authored bundle (`meridian_transit/`) for a regional transit operator, built
the way `acme_retail` is — metrics narrating figures, policies as the source of
truth, a table concept, and one Attested Computation per figure — but with both
computations **actually runnable** on the executors in
`src/OKF4net.Attestation.Containers/`.

The root index declares OKF v0.3 (§8.1). Local path fields use a leading `/`
to resolve from the bundle root (§6.2).

It carries one of each kind, and the split is the point rather than a demonstration
of coverage:

- **`computations/daily-ridership.md`** (`runtime: postgres`) is SQL over a real
  table, bound by the driver, run in a `SqlClient` container.
- **`computations/capped-fare.md`** (`runtime: python`) applies the daily fare cap
  to one rider's trips **in order**. It is procedural and order-dependent — what a
  trip costs depends on every trip before it that day — and pure, reading no
  database, so it runs with the network off.

**Read the two attesters together; the contrast is the lesson.** `fare_cap.py`
*recomputes* the policy from the run's own inputs — the full sequential per-trip
split, not only the day's total — and fails unless the receipt matches it element
for element, so a pass is evidence about the numbers being displayed, including what
each trip was charged. `ridership_shape.py` can only check invariants of the
query's shape (one row, both counts genuine non-negative integers, riders within
trips), and its docstring says why: `executed_sql` is echoed back by the
host's own wrapper, and Postgres mints no equivalent of BigQuery's `job_id` for a
consumer to resolve independently. Same bundle, same host, two genuinely different
strengths of guarantee.

`references/schema.sql` is the table shape and seed data, and
`references/running.md` has the full recipe. The seed is chosen so a wrong query
fails rather than coincides: on the reported day, ignoring `status` gives 7 trips
instead of 5, and ignoring `service_date` gives 7 instead of 5.

`ContainerIntegrationTests.Meridian_transit_bundle_runs_both_runtimes_end_to_end`
runs this bundle as it ships — not a fixture shaped to suit an assertion — through
both runtimes against real Docker. It only ever hands `fare_cap.py` the correct
split, so it cannot show the attester rejects a wrong one;
`ContainerIntegrationTests.Meridian_fare_cap_attester_rejects_a_per_trip_split_in_the_wrong_order`
does, feeding it `[0, 250, 250, 200]` through the real `ContainerAttester`.

## Attestation Containers demo

A small, self-authored OKF v0.3 bundle (`attestation_containers_demo/`) whose two
Attested Computations exist to be *run*, not just read — one `python` runtime
and one `postgres`, each with its own attester script. It is the fixture
`samples/attestation-containers-demo/` drives through
`OKF4net.Attestation.Containers` against a real container engine.

Its paths use the explicit `/attesters/…` bundle-root form. The computations
are simple so the sample can focus on the attestation pipeline.

One honest caveat, worth knowing before reading its attester: the SQL
computation's attester compares `receipt.executed_sql` against the sanctioned
text, and under this host that comparison can never fail — `executed_sql` is
echoed back by our own wrapper from the very string we sent it. It demonstrates
the *convention* an attester follows; it is not evidence that the database
executed the sanctioned text. Real provenance needs a receipt field the engine
itself produces, such as a BigQuery `job_id` resolved against the job's own
recorded SQL.

## GA4

Google's public GA4 ecommerce reference docs bundle, used in this repo as
a second knowledge source alongside `acme_retail` — see
[`samples/catalog-explorer/`](../samples/catalog-explorer/README.md) — and
as the bundle [`samples/agents-quickstart/`](../samples/agents-quickstart/README.md)
reads and [`samples/agents-handoff/`](../samples/agents-handoff/README.md)
copies to a temporary directory before its curator agent writes to it. It exercises concept types `acme_retail` doesn't: a `BigQuery Dataset`, and a
set of `Reference` concepts documenting ecommerce audience metrics
(`purchasers`, `n_day_active_users`, and others).

### Provenance

Copied verbatim from `bundles/ga4` in `open-knowledge-format/open-knowledge-format`
at commit `527e81a`. The previous copy came from `okf/bundles/ga4` in
`GoogleCloudPlatform/knowledge-catalog` at `3fcbb9f`. The bundle is licensed
under the Apache License, Version 2.0. See `LICENSE.Apache-2.0` and `NOTICE`.
[Current source](https://github.com/open-knowledge-format/open-knowledge-format/tree/527e81aff55992be21507e97004286789126f88c/bundles/ga4) · [Previous source](https://github.com/GoogleCloudPlatform/knowledge-catalog/tree/3fcbb9f828c2f23d109c855ee403c3a4c81f3a96/okf/bundles/ga4)

### What's different from upstream

The copy excludes `viz.html`, a generated artifact of the upstream Python
`reference_agent` visualizer.

### Validating

```bash
dotnet run --project src/OKF4net.Cli -- validate bundles/ga4
```

Exits `0` (conformant): 9 concepts, 0 errors, 0 warnings, 0 info.
