# The OKF specification, vendored

Two texts live in this directory, both **verbatim, unmodified copies** of the
Open Knowledge Format specification:

- `SPEC.md` is OKF **v0.3**, the text OKF4net **targets**. A conformance
  question is answered from this file.
- `SPEC-v0.2.md` is OKF **v0.2**, the text the current code was written
  against.

They are checked in so the normative text is available offline and at a fixed
version, rather than against whatever upstream's `main` says today.

**The code does not conform to v0.3 yet.** It is being brought there lot by lot
([design](../superpowers/specs/2026-11-30-okf-v0.3-upgrade-design.md)). Until
the last lot, `OkfSpec.Version` is `"0.2"`, and the known gaps are exactly the
open rows of the
[gap report of 2026-11-30](../spec-conformance/2026-11-30-okf-spec-gap-report.md).

## Provenance

| | `SPEC.md` | `SPEC-v0.2.md` |
|---|---|---|
| Upstream | [`open-knowledge-format/open-knowledge-format`](https://github.com/open-knowledge-format/open-knowledge-format), path `SPEC.md` | [`GoogleCloudPlatform/knowledge-catalog`](https://github.com/GoogleCloudPlatform/knowledge-catalog), path `okf/SPEC.md` |
| Version | OKF **v0.3** | OKF **v0.2** |
| Pinned at | [`527e81aff55992be21507e97004286789126f88c`](https://github.com/open-knowledge-format/open-knowledge-format/commit/527e81aff55992be21507e97004286789126f88c) (2026-11-18), the commit that last touched the file | [`62432a095456147ee71e70ac6e4dc0d2dea3ac30`](https://github.com/GoogleCloudPlatform/knowledge-catalog/commit/62432a095456147ee71e70ac6e4dc0d2dea3ac30), the commit that last touched the file |
| Retrieved | 2026-11-30 | 2026-08-31 |
| `sha256` | `a1fcc51be23fce5c1e4e198f0a71af6046a5286503959caa4009311f74fac3f1` | `26aa5da029278939f914e578107242d9607d4f2dc5fe153272b82f9ed1030101` |
| Size | 53 835 bytes, 943 lines, LF endings | 37 748 bytes, 1006 lines, LF endings |
| Copyright | Google LLC | Google LLC |
| Licence | Apache License 2.0 | Apache License 2.0 |

The licence text is `LICENSE.Apache-2.0` at the repo root; see also the `NOTICE`
entry.

Upstream moved twice. The specification was first published in
`GoogleCloudPlatform/knowledge-catalog`, then in
`GoogleCloudPlatform/open-knowledge-format`, and is now maintained in
`open-knowledge-format/open-knowledge-format`. The first two are frozen at
v0.2. Upstream has no tag and no release, which is why a commit is pinned.

`.gitattributes` marks both files `-text`, so they are stored and checked out
byte for byte on every platform, exactly like `bundles/acme_retail/**` and
`tests/fixtures/**`. That is what makes the `sha256` values above verifiable:

```sh
sha256sum docs/spec/SPEC.md docs/spec/SPEC-v0.2.md
```

## Rules

- **Never edit either file.** They are not ours. To take a newer spec version:
  move the current text to `SPEC-v<its version>.md`, mark the new path `-text`
  in `.gitattributes`, download the new text at a pinned commit, update both
  columns of the provenance table and the values in `VendoredSpecTests`, and
  say in the commit message what changed normatively.
- Two tests read these files, and nothing ships them. `VendoredSpecTests`
  hashes both against the table above.
  `OkfTimestampTests.Every_timestamp_the_spec_itself_writes_is_conformant`
  reads the v0.2 text as the oracle of the date grammar in place; it moves to
  the v0.3 text with lot 4 of the upgrade. Conformance itself is asserted by
  `tests/`, not by diffing these texts.
- Where OKF4net knowingly diverges from the text it targets, the divergence is
  recorded in [`../spec-conformance/`](../spec-conformance/) with a reason. The
  spec copies stay clean.

## Citations written before 2026-11-30

Until 2026-11-30, `docs/spec/SPEC.md` was the v0.2 text. A document dated
before that day, a published `CHANGELOG.md` entry, or a code comment its lot
has not rewritten yet, that cites `docs/spec/SPEC.md` or a section (`§`) of the
OKF specification, means the **v0.2** text: read `SPEC-v0.2.md`. Those
documents are not rewritten. A citation that names its version, or that cites
another document than the OKF specification, means what it says.

The section numbers agree between the two texts, with three exceptions:

| v0.2 | v0.3 |
|---|---|
| §13, changes from v0.1 (§13.1, §13.2) | Appendix B (B.1, B.2); §13 is now the changes from v0.2 |
| §11 | split into §11.1 (bundle conformance) and §11.2 (consumer rules) |
| "Considered and deferred", an unnumbered part of §12 | §12.2 |

v0.3 also adds sections that have no v0.2 counterpart: §3.2, §6.4, §8.1 and
§12.1.

## The sample bundles and the date-only form

`bundles/acme_retail/` and `bundles/ga4/` are upstream copies too, taken when
upstream was at v0.2 (see `NOTICE` and `bundles/README.md`).
`okf validate bundles/acme_retail` reports their date-only `stale_after`,
`sources[].last_modified` and `usage_window` values as
`LegacyDateOnlyTimestamp`.

Against v0.2 §5, which required a datetime with an explicit UTC offset, that
was drift in the reference content. v0.3 §5 accepts a date-only value. So
until lot 4 of the upgrade closes row 5-2 of the gap report, that warning is
OKF4net's gap, not the bundle's. Neither the bundles nor a spec copy is edited
to hide it. `bundles/README.md` carries the current warning breakdown: counts
live there, not here, so they drift in one place only.
