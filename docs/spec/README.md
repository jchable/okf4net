# The OKF specification, vendored

Two texts live in this directory, both **verbatim, unmodified copies** of the
Open Knowledge Format specification:

- `SPEC.md` is OKF **v0.3**, the text OKF4net **targets**. A conformance
  question is answered from this file.
- `SPEC-v0.2.md` is OKF **v0.2**, kept for historical citations and for
  understanding bundles written against that version.

They are checked in so the normative text is available offline and at a fixed
version, rather than against whatever upstream's `main` says today.

`OkfSpec.Version` is `"0.3"`. Under §6.2 and §12.1, a bare path field
resolves from the file's directory. If that path is missing, OKF4net can
retry from the root for a bundle with no declared version or one declaring
v0.2 or earlier. A leading `/` selects the bundle root directly. The
[gap report of 2026-11-30](../spec-conformance/2026-11-30-okf-spec-gap-report.md)
records the baseline for the upgrade.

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

The specification exists in three repositories:
`GoogleCloudPlatform/knowledge-catalog`,
`GoogleCloudPlatform/open-knowledge-format` (marked deprecated), and
`open-knowledge-format/open-knowledge-format`, where it is maintained now. The
first two stayed at v0.2. Upstream has no tag and no release, which is why a
commit is pinned.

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
  checks the size and the `sha256` of each file against the values written in
  the test, and checks that this README carries each `sha256`. It reads nothing
  else of the table above: a stale commit, date or line count is not caught.
  `OkfTimestampTests.Every_timestamp_the_spec_itself_writes_is_conformant`
  reads `SPEC.md` and verifies that the v0.3 examples use timestamps accepted
  by the parser. The conformance tests exercise the implementation directly.
- Where OKF4net knowingly diverges from the text it targets, the divergence is
  recorded in [`../spec-conformance/`](../spec-conformance/) with a reason. The
  spec copies stay clean.

## Citations written before 2026-11-30

Until 2026-11-30, `docs/spec/SPEC.md` was the v0.2 text. Historical citations
from before that date, including published `CHANGELOG.md` entries and fixture
revision log entries, refer to `SPEC-v0.2.md` unless they name a different
version. Citations in code and test comments revised for the upgrade use
`SPEC.md`. Citations to other documents use those documents' numbering.

The section numbers agree between the two texts, with three exceptions:

| v0.2 | v0.3 |
|---|---|
| §13, changes from v0.1 (§13.1, §13.2) | Appendix B (B.1, B.2); §13 is now the changes from v0.2 |
| §11 | split into §11.1 (bundle conformance) and §11.2 (consumer rules) |
| "Considered and deferred", an unnumbered part of §12 | §12.2 |

v0.3 also has section numbers v0.2 did not have: §3.2 (it replaces, and
reverses, a sentence of v0.2 §3.1 on which `.md` files are concepts), §6.4,
§8.1 (it extends the `okf_version` exception of v0.2 §8 and §12), §12.1 and
§13.3. A rule cited under its v0.2 number can therefore sit under another
number in v0.3.

## The sample bundles and the date-only form

The upstream `acme_retail` and `ga4` copies both declare OKF v0.3 and come
from the same `527e81a` commit as `SPEC.md`. Under §5, date-only values such
as those in `acme_retail` are conformant and mean midnight UTC. A date-time
value still requires an explicit UTC offset. See §13.2 for the history of the
date-only form across versions.

See [the sample bundle README](../../bundles/README.md) for provenance and
validation details.
