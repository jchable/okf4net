# OKF spec gap report — 2026-11-30

> **Note.** This report was written before the v0.3 text was vendored. Where it cites `docs/spec/SPEC.md` as the v0.2 text (the "Previously implemented text" row of the summary, and the "superseded" citations in the detail), read [`docs/spec/SPEC-v0.2.md`](../spec/SPEC-v0.2.md). The upstream v0.3 text it audits is, byte for byte, today's `docs/spec/SPEC.md`.
>
> **Rows closed since.** A row the upgrade closes keeps its audit text and gains a dated **Closed** line (the change, the evidence re-run, the tests that prove it); a row it only touches gains an **Update** line. The counts and tables below are those of the audit. A row closed but for one part names that part in its line ("Closed except …") and stays open for it. Closed: [4-2](#row-4-2), [4-3](#row-4-3), [4-4-X1](#row-4-4-x1), [4-5](#row-4-5), [4-7](#row-4-7) (lot 2); [3.1-2](#row-3-1-2), [3.2-2](#row-3-2-2), [3.2-3](#row-3-2-3), [3.2-4](#row-3-2-4), [3.2-7](#row-3-2-7), [4-4](#row-4-4), [11.2-6](#row-11-2-6) (lot 3). Updated: [4-6](#row-4-6), [4-8](#row-4-8), [11.1-1](#row-11-1-1) (identifier characters closed in lot 6, fenced invalid UTF-8 remains open).

> **Lot 3 probe notation (2026-12-11).** `okf` below is the built `src/OKF4net.Cli/bin/Debug/net10.0/okf.dll`, invoked with `dotnet`, after `dotnet build OKF4net.sln -p:NuGetAudit=false` (exit 0, no warnings). `<P>` holds disposable bundles, not fixtures. The binary still reports OKF v0.2 by design. The focused `NonConceptFileTests`, `NonConceptToolTests`, `DotNameTests`, `IndexTests` and `DocumentTests` run passed (227 passed, 0 failed, 2 file-symlink tests skipped).

> **Lot 4 (2026-12-11).** Closed: [5-2](#row-5-2), [5.5-4](#row-5-5-4), [7-1](#row-7-1), [7-2](#row-7-2), [7-3](#row-7-3), [11.2-2](#row-11-2-2), [11.2-3](#row-11-2-3), [11.2-4](#row-11-2-4). Updated: [5.1-1](#row-5-1-1) (scope descriptors closed in lot 6). The [10.2-2](#row-10-2-2) container check and the [10.2-4](#row-10-2-4) malformed receipt check were left to lot 7 and are now closed there. The original audit text and counts below remain historical.
>
> **Lot 4 probe notation.** `okf` is again `dotnet src/OKF4net.Cli/bin/Debug/net10.0/okf.dll`, built with `dotnet build OKF4net.sln -p:NuGetAudit=false` (exit 0, 0 warnings/errors). `<P>` is the disposable `.review-task6-20261211/bundles` directory, outside fixtures. The scratch API command is `dotnet run --project .review-task6-20261211/api/Probe.csproj -p:NuGetAudit=false -- <P>` against the built core and attestation DLLs (87 checks passed, 0 failed/skipped, exit 0); its `O` cases use a fake runtime, not containers. Every CLI command cited below exited 0. Unless stated otherwise, validation used `--as-of 2026-11-30 --json`; the synthetic concepts also produce unrelated `ComputationMissingBody` or recommended-field warnings. The focused `OkfTimestampTests`, `LifecycleTests`, `AbsentValueTests`, `SingleItemListTests`, `IncompleteEntryTests`, `ActorTests`, `ValidateTests` and matching verify tests passed: 626 passed, 0 failed/skipped. These probes establish only the stated lot 4 changes; trust currency and unreadable-deadline freshness remain lot 5.

> **Lot 4 interim limitation, final review (2026-12-11).** Previously tolerated `stale_after`, `generated.at` and `verified[].at` values that are unreadable under the new §5 grammar have no instant. The "concept is stale" signal and the viewer's stale chip can disappear; the "review outdated" audit filter and flag can stop identifying a concept, and `lastVerifiedAt` can become earlier or null. `StalePolicy.Strict` can admit an otherwise attested value whose deadline is unreadable: the orchestrator reports freshness `Unknown`. The validator does warn with the field's invalid-date code. Lot 5 closes these gaps (rows 5.5-5 and 5.2-x). **Do not release `dev` between lot 4 and lot 5.** This note documents the interim behavior; it does not close those rows.
>
> **Update (2026-12-17).** Of the rows named in this banner, only the [5.2-2](#row-5-2-2) `okfgen` preview remained open at lot 5. Its `generated.at` follows the HEAD commit. The producer's staging writer passes `ContentChange.Trivial` (`producers/src/OkfProducer.Core/Generation/BundleWriter.cs`), so `okfgen generate --check` stays deterministic under the lot 5 default; `dotnet test producers/OkfProducer.sln`: 851 passed, 0 failed, 17 skipped.

> **Lot 5 (2026-12-17).** Closed: [5.2-1](#row-5-2-1), [5.2-4](#row-5-2-4), [5.2-5](#row-5-2-5), [5.3-1](#row-5-3-1), [5.3-2](#row-5-3-2), [5.3-3](#row-5-3-3), [5.3-X1](#row-5-3-x1), [5.3-X2](#row-5-3-x2), [5.4-2](#row-5-4-2), [5.5-5](#row-5-5-5). Updated, still open: [4.1-7](#row-4-1-7) (`okf verify` covered), [5.1-5](#row-5-1-5) (optional recursive source traversal remains open), [5.2-2](#row-5-2-2) (`okfgen` preview). The original audit text and counts below remain historical.
>
> **Lot 5 probe notation.** `okf` is `dotnet src/OKF4net.Cli/bin/Debug/net10.0/okf.dll` and `okf-render` is `dotnet src/OKF4net.Render/bin/Debug/net10.0/okf-render.dll`, built with `dotnet build OKF4net.sln -p:NuGetAudit=false` (exit 0, 0 warnings/errors). `<P>` is a disposable directory outside the repository. The `okf` and `okf-render` probes below exited 0. The scratch host probe, `dotnet run --project <P>/api/Probe.csproj -p:NuGetAudit=false -- <P>/host`, calls the built writer and sets its internal clock and auto-stamp switch for the probe. The focused core, writer, audit, viewer, agent, catalog and attestation test run passed (890 passed, 0 failed/skipped). The viewer JavaScript guard also passed (460 passed, 0 failed). The binary still reports OKF v0.2.

> **Lot 6 (2026-12-18).** Closed: [2-2](#row-2-2), [3.2-1](#row-3-2-1), [4.2-1](#row-4-2-1), [5.1-1](#row-5-1-1), [5.4-3](#row-5-4-3), [5.4-4](#row-5-4-4), [6-1](#row-6-1), [6-3](#row-6-3), [6-4](#row-6-4), [6-X1](#row-6-x1), [6-6](#row-6-6), [6-8](#row-6-8), [6.1-2](#row-6-1-2), [6.1-4](#row-6-1-4), [6.2-1](#row-6-2-1), [6.2-2](#row-6-2-2), [6.2-3](#row-6-2-3), [6.4-2](#row-6-4-2), [10.2-3](#row-10-2-3), [10.2-5](#row-10-2-5). Partly closed: [3.2-6](#row-3-2-6) (static viewer direct asset links and generic image suffix), [11.1-1](#row-11-1-1) (identifier characters closed, fenced invalid UTF-8 still aborts). The audit text and counts below remain historical.

>
> **Lot 6 probe notation.** `okf` is `dotnet src/OKF4net.Cli/bin/Debug/net10.0/okf.dll` and `okf-render` is `dotnet src/OKF4net.Render/bin/Debug/net10.0/okf-render.dll`, built with `dotnet build OKF4net.sln -p:NuGetAudit=false` (exit 0, 0 warnings/errors). `<P>` is a disposable directory outside the repository. The scratch API command is `dotnet run --project <P>/api/Probe.csproj -p:NuGetAudit=false -- <P>` against the built core and attestation DLLs. Its attestation probe uses a fake runtime that records inputs. Generated viewer pages were also loaded in jsdom, and the viewer JavaScript guard passed (468 passed, 0 failed). The focused lot 6 and golden parity run passed (448 passed, 0 failed or skipped). The binary still reports OKF v0.2.

> **Lot 7 (2026-12-18).** Closed: [4.1-6](#row-4-1-6), [8-2](#row-8-2), [8-3](#row-8-3), [8.1-1](#row-8-1-1), [8.1-2](#row-8-1-2), [8.1-3](#row-8-1-3), [8.1-5](#row-8-1-5), [9-2](#row-9-2), [9-3](#row-9-3), [9-4](#row-9-4), [9-5](#row-9-5), [10.2-2](#row-10-2-2), [10.2-4](#row-10-2-4), [10.3-1](#row-10-3-1), [10.3-2](#row-10-3-2), [10.3-3](#row-10-3-3), [10.3-5](#row-10-3-5), [11.1-2](#row-11-1-2), [11.2-9](#row-11-2-9). Closed as a reading: [2-1](#row-2-1). Closed as a documented divergence: [10.3-6](#row-10-3-6). Partly closed: [4.1-7](#row-4-1-7) (index regeneration follows the lot 5 verification change). Its `okfgen --update` part, [4.1-8](#row-4-1-8) and [8.1-4](#row-8-1-4) remain open for lot 8. The audit text and counts below remain historical.
>
> **Lot 7 probe notation.** `okf` is `dotnet src/OKF4net.Cli/bin/Debug/net10.0/okf.dll` after `dotnet build OKF4net.sln -p:NuGetAudit=false` (0 warnings and errors). The sandbox blocked writes to the worktree's build directories, so verification used a disposable copy of the inputs in the temporary directory and a build with redirected output. `<P>` is the disposable bundles directory outside the repository. Validation uses `--as-of 2026-12-18 --json` unless stated otherwise. The scratch API command is `dotnet run --project <scratch>/api/Probe.csproj -p:NuGetAudit=false -- <P>` and exercises the built libraries, the real container binder and agent tools, and a fake execution runtime. The focused run passed 774 tests with 2 symlink cases skipped. The reserved-file, index-generation and computation goldens passed. The binary still reports OKF v0.2.

> **Lot 8 (2026-12-18).** This lot closes [4.1-8](#row-4-1-8), [8.1-4](#row-8-1-4), [4.1-7](#row-4-1-7) and [4-9](#row-4-9) (the `okfgen --update` portions), [5.2-2](#row-5-2-2) (the `okfgen` portion), and [11.1-1](#row-11-1-1) (fenced invalid UTF-8). The two open rows are [3.2-6](#row-3-2-6) (direct asset links in the static viewer and image formats served under the generic `.img` suffix) and [5.1-5](#row-5-1-5) (optional recursive traversal of in-bundle sources). [10.3-6](#row-10-3-6) remains a documented divergence, closed in lot 7. The audit text and counts below remain historical.
>
> **Lot 8 probe notation.** `okf` and `okfgen` are the built Debug/net10.0 CLI assemblies (`okf.dll` and `OkfProducer.Cli.dll`), invoked with `dotnet`. `<P>` is a disposable directory outside the repository. The built tools and their probes report or emit OKF v0.3 where applicable.

Generated by `/spec-gap-report`. It compares the upstream **OKF v0.3** spec with **OKF4net 0.8.0**, which targets **v0.2**. It is a report for a human to act on: not a CI check and not a test suite. It fixes nothing, and no finding here is a reason to edit `tests/fixtures/`.

## Summary

| | |
|---|---|
| Upstream | [`open-knowledge-format/open-knowledge-format`](https://github.com/open-knowledge-format/open-knowledge-format), `SPEC.md` |
| Commit | `527e81aff55992be21507e97004286789126f88c` (2026-11-18) |
| `sha256` | `a1fcc51be23fce5c1e4e198f0a71af6046a5286503959caa4009311f74fac3f1` (53 835 bytes) |
| Declared version | **0.3** |
| OKF4net | 0.8.0, `origin/dev` at `f6e982f` |
| Previously implemented text | `docs/spec/SPEC.md`, v0.2, `sha256` `26aa5da029278939f914e578107242d9607d4f2dc5fe153272b82f9ed1030101` (unchanged by this report) |

**139 atomic statements.** 56 are implemented, 4 have no code counterpart, and **79 are open**: 23 Critical, 43 Major, 13 Minor.

| Status | Critical | Major | Minor | No severity | Total |
|---|---|---|---|---|---|
| Implemented | 10 | 27 | 19 | 0 | 56 |
| Partial | 0 | 16 | 6 | 0 | 22 |
| Missing | 0 | 4 | 4 | 0 | 8 |
| Diverges-Superseded | 16 | 16 | 3 | 0 | 35 |
| Diverges-Undocumented | 7 | 7 | 0 | 0 | 14 |
| Diverges-Intentional | 0 | 0 | 0 | 0 | 0 |
| N/A | 0 | 0 | 0 | 4 | 4 |
| **Total** | 33 | 70 | 32 | 4 | 139 |

**Reading the statuses.** `Diverges-Superseded` means the code follows the v0.2 text, or a choice recorded against it, and v0.3 says otherwise. It does not mean the code was wrong under v0.2. No row is `Diverges-Intentional`: no recorded divergence survives as a choice that v0.3 leaves open. **Critical** follows the skill's rule: the statement gates §11, which includes a validator rejecting what v0.3 declares conformant.

**Rows are statements, not work items.** One cause often fails several rows (the root `index.md` keys fail 4.1-6, 8.1-1, 8.1-2, 11.1-2 and 11.2-9). Size the upgrade from the work areas below, not from the row count.

**No statement from:** §1 (motivation and goals), §10.4 (guidance), §10.5 (informative; §11.2's "show a failed attestation" is kept as 11.2-1), §5.4's retire-or-move paragraph (informative), §12.2 (deferred items), §13 (summary of changes, traced below) and Appendix A (worked example). Appendix B is filed under §12.1.

### Method and confidence

- The statement list was extracted from a full reading of the v0.3 text, then verified by seven agents, one per group of sections. Each had a built `okf` from the audited commit and throwaway bundles outside the repository. `<probe>` and `<P>` in the detail below name those folders; they are not committed.
- **All 401 quoted code lines were checked by script** against the cited files, within 8 lines of the cited range.
- **Reproduced a second time by the synthesising pass**, with the built CLI: the rejection of a `README.md` without `type`, of a `.github/` file and of the v0.3 root-index keys; `okf index` deleting those keys; `okf index` writing into `.git/`; the trust tiers for an outdated, undated or empty verification; an unreadable `stale_after` and an unknown `status` passing as fresh and stable; a bare `computation` path resolving from the root; `okf fmt` corrupting escapes and a `|2` block and unquoting `"007"`; `log.md` frontmatter passing and a fenced `## ` line failing.
- **Everything else rests on one agent's run or reading.** Each row says which: "read, not probed" is not proof of behaviour. No container was started. The viewer's C#, `producers/` and the Linux and macOS behaviours were mostly read.

## Version drift (finding 1)

Upstream is at **v0.3**. The latest row of README's version table (0.8.0) says **v0.2**, and `OkfSpec.Version` is `"0.2"`. Today a bundle declaring `okf_version: "0.3"` gets a warning that the version is not supported, and every verdict line says "OKF v0.2".

**The upstream moved twice.** `docs/spec/README.md` still names `GoogleCloudPlatform/knowledge-catalog`, whose copy is frozen at v0.2; an intermediate repository, `GoogleCloudPlatform/open-knowledge-format`, is marked deprecated. Many files in this repository link to the first one (README, CONTRIBUTING, NOTICE, ROADMAP, the website, package READMEs, the issue template).

v0.3 §13.1 declares two breaking changes. **Both affect OKF4net:**

1. **A bare path field resolves from the file's own directory** (6-3, 6-4). OKF4net resolves it from the bundle root (decision S6.2-1). With same-named files in both places, the root file is silently selected; with a fake runtime, it was the one executed and reported displayable (10.2-3). §12.1 allows the root as a **fallback** when the bundle declares `okf_version` 0.2 or earlier, or none.
2. **Only verification events at least as recent as `generated.at` count** (5.3-2). OKF4net counts every event.

The larger part of the work is not in §13.1: it comes from rules v0.3 states for the first time or states precisely (which files are concepts, YAML 1.2 core schema, absent and single-item values, root-index metadata).

## Defects in today's code, whatever the upgrade

These are wrong in the audited commit (the 0.8.0 line of `dev`; the published 0.8.0 packages were not tested). They can be fixed before and apart from v0.3. This list is a selection, not an extra category of rows.

| Defect | Row | Checked |
|---|---|---|
| **`okf index` on a git working tree writes `index.md` files inside `.git/`.** With a branch named like `x.md`, `git fsck` then fails with broken refs. The agent tool that regenerates indexes shares the code (read). | 3.2-7 | reproduced twice |
| **`okf fmt` damages legal input:** `\x`, `\U` escapes become literal text, a `\|2` block loses characters. `fmt -w` and re-serializing writers persist the result (read). | 4-4-X1 | reproduced twice (output) |
| **`AppendLog` deletes** prose entries, wrapped bullet lines and the log's introduction. | 9-4 | one agent, library probe |
| **The computation locator can run text a reader does not see as code,** including a block inside an HTML comment placed before the real section. | 10.3-3 | one agent, fake runtime |
| **Two contract checks fail open:** a scalar `executor.receipt` drops the required evidence field, and a single-mapping `parameters` drops a required parameter; both runs stay displayable. | 10.2-4, 10.2-2 | one agent, fake runtime |
| **With the default tools, an agent can rewrite a computation, re-read it and run it** as displayable; the old human stamp stays and the concept still reads as human-reviewed. Read-only mode, write approval and the host's code allowlist mitigate it, all opt-in. | 10.3-5, 5.3-2 | one agent, fake attester |
| `okf verify` deletes extension keys of the `verified` entry it replaces. | 4.1-7 | one agent, CLI probe |
| A `## ` line inside a code block in `log.md` makes a valid bundle non-conformant. | 9-3 | reproduced twice |
| Index regeneration drops the whole root frontmatter of a file starting with a BOM, after `validate` reported nothing. | 8.1-3 | one agent, CLI probe |

## Work areas

Every open row belongs to exactly one area. The order within an area is not a plan.

| Area | Critical | Major | Minor |
|---|---|---|---|
| **1. Which files are concepts** | [3.1-2](#row-3-1-2), [3.2-1](#row-3-2-1), [3.2-3](#row-3-2-3), [3.2-7](#row-3-2-7), [11.1-1](#row-11-1-1), [11.2-6](#row-11-2-6) | [3.2-2](#row-3-2-2), [3.2-4](#row-3-2-4), [2-2](#row-2-2) | [3.2-6](#row-3-2-6), [2-1](#row-2-1) |
| **2. Reserved files: root `index.md` and `log.md`** | [4.1-6](#row-4-1-6), [8.1-1](#row-8-1-1), [8.1-2](#row-8-1-2), [9-3](#row-9-3), [9-5](#row-9-5), [11.1-2](#row-11-1-2), [11.2-9](#row-11-2-9) | [8-3](#row-8-3), [8.1-3](#row-8-1-3), [8.1-4](#row-8-1-4), [9-2](#row-9-2), [9-4](#row-9-4) | [8-2](#row-8-2), [8.1-5](#row-8-1-5) |
| **3. Links, path fields and the graph** | [6-3](#row-6-3), [6-4](#row-6-4) | [6-1](#row-6-1), [6-X1](#row-6-x1), [6-6](#row-6-6), [6.1-2](#row-6-1-2), [6.1-4](#row-6-1-4), [6.2-1](#row-6-2-1), [6.4-2](#row-6-4-2), [10.2-3](#row-10-2-3), [10.2-5](#row-10-2-5) | [6-8](#row-6-8), [6.2-2](#row-6-2-2), [6.2-3](#row-6-2-3) |
| **4. Trust, lifecycle and freshness** | [5.2-4](#row-5-2-4), [5.3-2](#row-5-3-2), [5.5-4](#row-5-5-4), [5.5-5](#row-5-5-5) | [5.2-1](#row-5-2-1), [5.2-2](#row-5-2-2), [5.2-5](#row-5-2-5), [5.3-1](#row-5-3-1), [5.3-3](#row-5-3-3), [5.3-X1](#row-5-3-x1), [5.4-2](#row-5-4-2), [5.4-4](#row-5-4-4) | [5.1-5](#row-5-1-5), [5.3-X2](#row-5-3-x2), [5.4-3](#row-5-4-3) |
| **5. Value shapes, timestamps and actors** | [11.2-2](#row-11-2-2), [11.2-3](#row-11-2-3), [11.2-4](#row-11-2-4) | [5-2](#row-5-2), [5.1-1](#row-5-1-1), [7-1](#row-7-1), [7-2](#row-7-2), [7-3](#row-7-3) | — |
| **6. Document syntax and round-trip** | [4-4](#row-4-4) | [4-4-X1](#row-4-4-x1), [4-5](#row-4-5), [4-7](#row-4-7), [4-9](#row-4-9), [4.1-7](#row-4-1-7), [4.1-8](#row-4-1-8), [4.2-1](#row-4-2-1) | [4-2](#row-4-2), [4-3](#row-4-3) |
| **7. Attested computations** | — | [10.2-2](#row-10-2-2), [10.2-4](#row-10-2-4), [10.3-1](#row-10-3-1), [10.3-3](#row-10-3-3), [10.3-5](#row-10-3-5), [10.3-6](#row-10-3-6) | [10.3-2](#row-10-3-2) |

**Ordering constraints found by the audit:**

- Treat empty values as absent (11.2-2) **before or with** 5.4-2 and 5.5-5; otherwise `status: ""` and `stale_after: ""` become "unknown" and "never fresh".
- Fix the path base (6-3) before adding path-field graph edges (6.4-2). The fallback must try the file's directory first, then the root, and only for a bundle declaring 0.2 or earlier, or no version.
- Change the YAML scalar resolution and the emitter's quoting together (4-4, 4-7): the emitter asks the parser whether a string is safe unquoted.
- Fixing the trust tier (5.3-2) is not enough while a rewrite keeps the old `generated.at` (5.2-2).
- Do not tighten link resolution (6.1-2) without changing `okfgen`: all its call and containment links have no `.md` suffix, and `producers/` is outside CI.
- Excluding non-concept files (3.2-2) must keep them visible to the validator, which should warn (3.2-4), and to writers that could overwrite them. An empty frontmatter block then needs its own report (11.1-1).

## Decisions for the maintainers

The spec or the existing design leaves these open. The audit does not settle them.

1. **YAML (4-4, 11.1-1).** v0.3 requires the YAML 1.2 core schema. Our own parser, kept for the zero-dependency rule, rejects valid constructs (anchors, tags, multi-line flow and quoted scalars) and resolves some scalars differently. Extend the subset to conformance, or record a scoped divergence? This is probably the largest single cost.
2. **Concept ids (3.2-1, 2-2).** Only ASCII names are accepted; a typed concept with a space or accent is dropped and the bundle rejected. Widening touches public `ConceptId`, memory scope segments, the viewer's paths and `okfgen`.
3. **`generated` without a readable `at` (5.3-1).** v0.3 defines currency against `generated.at` and says nothing of this case. `okfgen` writes exactly that on its code concepts. A `generated` without `by` is the related case (5.2-1).
4. **How far "a list accepts one item" goes (11.2-3, 10.2-4).** §11.2 names four fields; `executor.receipt` is not one of them, yet dropping it fails open.
5. **How strict `index.md` and `log.md` conformance is (11.1-2, 9-2).** Entry order, missing date groups and an index without headings pass today. Whether "agrees with §8 and §9" makes them errors is a reading. Frontmatter in `log.md` is not: §9 forbids it.
6. **Writers and bare concepts (11.2-7).** The governed writers refuse to modify a conformant concept that has only `type`. Keep it as producer policy, or relax appends?
7. **Public API.** Several fixes change what public members return (`Bundle.Concepts`, `Frontmatter.TrustTier`, `Tags`, `ConceptStatus`, backlinks). Decide how breaking the release may be.

## Impact outside the code

**Snapshots.** The rows below name `validate-reserved.out` and `index-input/index.md` as certainly affected, and `verify`, `audit`, `fmt`, `graph` and `info` outputs or verdict wording as possibly affected. Under `tests/fixtures/README.md`, changed verdicts, counts and written documents need user arbitration and a dated entry first.

**Sample bundles.** All four pass today ([details](#sample-bundles-today)). Under v0.3, `acme_retail` and `meridian_transit` carry `log.md` frontmatter that §9 forbids, and the 18 date-only warnings of `acme_retail` become wrong. Neither bundle declares `okf_version`, so their bare paths keep working only with the §12.1 fallback. The trust-tier change lowers none of their tiers.

**Upstream's own `acme_retail` is already migrated** at the audited commit (checked on `index.md`, `log.md` and `computations/revenue-ytd.md` only): leading `/` on path fields, `okf_version: "0.3"`, no log frontmatter. Its log also reports a `superseded_by` and an `x-acme-not` extension key. It uses `team:` authors; our actor parser does not know `team:` (7-2), although the validator does not check `sources[].author` today. Refreshing the vendored copy is likely better than editing it. Upstream also ships `ga4`, `stackoverflow` and `crypto_bitcoin` bundles, usable as conformance inputs.

**`producers/` (outside CI).** `okfgen` is affected by 6.1-2 (links without `.md`), 4.1-8 (unprefixed keys), 4.1-7 (`--update` rebuilds frontmatter), 8.1-4 (no `okf_version`) and 5.2-2 (`generated.at` follows the HEAD commit).

**Adoption chores, not statements:** re-vendor `docs/spec/SPEC.md` and its provenance table; `OkfSpec.Version`; README's spec table and version row; links to the old upstream; the website; CLAUDE.md. Our upstream questions #166 (concept id characters) and #167 (base of a relative path) predate v0.3: it answers #167, and §6's percent-encoding example bears on #166. Close or restate them on the new repository.

## §13 checklist: changes from v0.2

| v0.3 §13 entry | Rows |
|---|---|
| 13.1 bare path resolves from the file's directory | 6-3, 6-4, 6.2-3, 10.2-3, 10.2-5 |
| 13.1 only current verifications give the tier | 5.3-1, 5.3-2, 5.3-3 |
| 13.2 new terminology; link is not parent/child | 2-1, 2-2, 6.1-3 |
| 13.2 which files are concepts; assets; dot-paths | 3.2-1 to 3.2-7 |
| 13.2 frontmatter syntax; body dialect | 4-2 to 4-9, 4.2-1, 4.2-2 |
| 13.2 timestamps | 5-2 to 5-5 |
| 13.2 `generated.at`; `verified` needs `by` and `at` | 5.2-2, 5.2-4 |
| 13.2 unknown `status`; stale and unparseable `stale_after` | 5.4-2, 5.5-2, 5.5-5 |
| 13.2 one resolution rule; when a link refers to a concept; path-field edges | 6-1 to 6-7, 6.1-2, 6.4-2 |
| 13.2 actor form and `team:` | 7-1 to 7-3 |
| 13.2 `log.md` has no frontmatter | 9-5 |
| 13.2 parameters; computation locator | 10.2-2, 10.3-1 |
| 13.2 discovery and verdict shape (§10.5, informative) | no statement; the container attester already reads `ok` and `reason` (see 10.2-5) |
| 13.2 conformance and consumer rules | 11.1-1 to 11.2-11 |
| 13.2 versioning policy | 12-1, 12-2 |
| 13.2 editorial | none |
| 13.3 `superseded_by` | 5.4-3, 5.4-4, 6.2-1 |
| 13.3 root-index bundle metadata | 8.1-1 to 8.1-5 |
| 13.3 extension keys | 4.1-5 to 4.1-8, 8.1-2 |

The earlier report (`2026-07-31-okf-spec-gap-report.md`) is about v0.2. Code and tests still cite its decision ids; several of its rows no longer match the code, and this report supersedes S6.2-1, S7-1, S8-2 and S11-2 where noted.

## Detail by section

Each row: the statement, a quoted citation, the evidence, and what closing it touches. "Group A" to "group G" in the notes name the audit passes: A §2–§3, B §4, C §5, D §6, E §7–§9 and §12, F §10, G §11.

### §2 Terminology

<a id="row-2-1"></a>

#### 2-1 — Partial — Minor

A bundle-root `index.md` with frontmatter identifies the bundle root when the bundle is a subdirectory of a larger repository.
- Cite: `src/OKF4net.Mcp/OkfBundleDiscovery.cs:149-151`
```csharp
    private static bool DeclaresOkfVersion(string indexText) =>
        OkfDocument.TryParse(indexText, out var doc, out _)
        && doc.Frontmatter.Get("okf_version")?.AsDisplayString() is not null;
```
- Evidence: discovery read, not probed (no `okf-mcp` binary). Every other consumer takes the root explicitly (`Bundle.Load(root)`).
- Note: discovery recognises only `okf_version`, so a root index carrying only `title`, `description`, `license` or an extension key is not found. The stated reason (same file, lines 12-15, "the only zero-false-positive marker available", because a writable server must not adopt any docs directory) was written when v0.2 allowed no other root key. Widening it touches `OkfBundleDiscovery`, the two messages in `OkfMcpConfig.cs` and the Mcp tests, and needs a decision on that false-positive risk.

- **Closed as a documented reading** (2026-12-18, lot 7, v0.3 §2, §8.1, design Q2). Re-run: `okf validate <P>/extensions --json` accepts the extension-only root (exit 0). The API probe's `OkfBundleDiscovery.TryDiscover` returns `False` there and `True` on `<P>/meta` with `okf_version`. Running the built `okf-mcp.dll` with EOF on stdin from each directory confirms those results (exit 2 for the unmarked directory, exit 0 for the marked one). Passing `<P>/extensions` as the root starts the server there (exit 0). The marker avoids adopting unrelated documentation directories for writes. An explicit root or `OKF_BUNDLE_ROOT` selects an unmarked bundle. Tests: `OkfBundleDiscoveryTests.Index_without_okf_version_is_not_a_bundle`, `OkfBundleDiscoveryTests.Start_directory_that_is_a_marked_bundle_wins`. [Lot 7 readings](2026-12-18-lot7-readings.md)

<a id="row-2-2"></a>

#### 2-2 — Partial — Major

Concept ID = path of the concept file within the bundle, `.md` removed.
- Cite: `src/OKF4net/ConceptId.cs:184-186` and `272-275`
```csharp
        var segments = key.Segments.ToList();
        segments[^1] = segments[^1].Substring(0, segments[^1].Length - 3);
        return New(segments);
    private static bool IsValidFirstChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
    private static bool IsValidLaterChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c == '_' || c == '.' || c == '-';
```
- Evidence: `okf validate names` (typed concepts `my concept.md`, `café.md`, `-draft.md`, `a(1).md`, `a+b.md`, `ventes%20q1.md`, `~old.md`, `@x.md`, `données/x.md`): `0 concept(s); 9 error(s)`, each `Invalid concept id segment`. For ASCII-safe names the id is the path minus `.md`.
- Note: the id is correct when it exists, but a path outside `[A-Za-z0-9_][A-Za-z0-9_.-]*` gets none; the conformance effect is counted in 3.2-1. Closing touches public API (`ConceptId.ValidateSegment`, `Parse`, `Slugify`), the writer's refusal message, `okfgen` id derivation, catalog/memory scope segments that reuse the validator, and the viewer's page paths.

- **Closed** (2026-12-18, lot 6, v0.3 §2, §3.2). Re-run: `okf validate <P>/names --json` reports nine concepts and zero errors. IDs keep the path spelling minus `.md`, including `my concept`, `café`, `ventes%20q1` and `données/x`. `okf-render <P>/names --out <P>/names-site` writes all nine pages, and the rendered index links to `my%20concept.html`, `ventes%2520q1.html` and the hashed alias for `~old`. Tests: `Lot6NameTests.A_concept_named_with_a_space_or_an_accent_is_a_concept`, `Names_keep_their_unicode_forms_and_the_bundle_key_length_limit`, `Catalog_identifiers_keep_the_ascii_rule`, `A_page_for_a_name_with_a_space_has_an_encoded_href_and_a_safe_file_name`.

### §3 Bundle structure

<a id="row-3-1"></a>

#### 3-1 — N/A

A bundle MAY be distributed as a git repository (RECOMMENDED), tarball/zip, or subdirectory of a larger repository.
- Cite: `src/OKF4net/Bundle.cs:223-230`
```csharp
    public static Bundle Load(string root)
    {
        if (!Directory.Exists(root))
        {
            throw new BundleLoadException($"bundle root is not a directory: {root}");
        }

        return Load(new FileSystemBundleProvider(root), null);
```
- Evidence: read; the loader takes any directory. A git working tree was probed under 3.2-7 and fails there.
- Note: distribution has no library surface, but the RECOMMENDED form (git) depends on 3.2-7, which is not met.

<a id="row-3-1-1"></a>

#### 3.1-1 — Implemented — Major

Producers MUST NOT use `index.md` / `log.md` for concepts at any level.
- Cite: `src/OKF4net/BundleConceptWriter.cs:1978-1983` (also `producers/src/OkfProducer.Core/Generation/ConceptGenerator.cs:250-252`)
```csharp
        if (string.Equals(id.Name, "index", StringComparison.OrdinalIgnoreCase)
            || string.Equals(id.Name, "log", StringComparison.OrdinalIgnoreCase))
        {
            return $"Error: '{id}' is a reserved concept id — the last segment must not be "
```
- Evidence: `okf verify reserved index --by human:probe` -> `error: 'index' is a reserved concept id ...`, exit 1. Concept-write refusals are covered by `BundleConceptWriterTests.cs:171` and `Agents/OkfWriteToolsTests.cs:118-151` (read, not run); `okfgen` read, not probed.

<a id="row-3-1-2"></a>

#### 3.1-2 — Diverges-Undocumented — Critical

[GATE] Consumers MUST NOT treat `index.md` / `log.md` as concepts, whatever frontmatter they contain.
- Cite: `src/OKF4net/IndexGenerator.cs:332-334` (only `index.md` is excluded; the loop at 376-379 likewise skips only `IndexFile`). The loader itself is correct (`Bundle.cs:338`).
```csharp
                if (key.IsMarkdown && key.Name != IndexFile && await ReadEntryAsync(provider, key, limits, chunk, ct).ConfigureAwait(false) is { } entry)
                {
                    documents[key.ToString()] = entry;
                }
```
- Evidence: `okf info reserved` with `type: Metric` in root and nested `index.md`/`log.md` -> `concepts: 1`, `index.md: 2`, `log.md: 2` (load, graph and counts are right). `okf index logidx` lists a `log.md` with `type: Metric` under `# Metric` as `* [Typed log](log.md) - posing`, a plain one under `# Other` as `* [log](log.md)`; its title also fed the parent's synthesized `Contains 2: B, Typed log.`, and a directory holding only `log.md` got an index (`Contains 1: log.`).
- Note: index generation reads `log.md` as a concept document (type, title, description). `IndexTests.cs:691-708` pins the `# Other` listing as "our behaviour, not a §8 requirement", which gives no reason against §3.1. Closing touches that test, the snapshot `tests/fixtures/golden/index-input/index.md` (it contains `* [log](log.md)`, so a semantic snapshot change needing arbitration) and the checked-in `samples/second-brain/bundle/index.md`.

- **Closed** (2026-12-11, lot 3, v0.3 §3.1–§3.2). Re-run: `okf info <P>/reserved`, with typed root/nested `index.md` and `log.md`, reports 1 concept, 2 indexes and 2 logs (exit 0). `okf index <P>/logidx` (exit 0) writes only the root and concept-bearing child's indexes: neither typed nor plain logs appear, the child's description comes only from its concept, and the log-only directory gets no index or parent entry. Tests: `NonConceptFileTests.Reserved_files_are_never_listed`, `IndexTests.An_index_lists_neither_non_concepts_nor_log`, `IndexTests.A_directory_without_a_concept_is_not_listed`. The approved golden change removes the whole `# Other` section, not just its log entry.

<a id="row-3-2-1"></a>

#### 3.2-1 — Diverges-Undocumented — Critical

A non-reserved `.md` file with frontmatter and a non-empty `type` is a concept.
- Cite: `src/OKF4net/Bundle.cs:470-473`
```csharp
                        catch (ConceptIdException e)
                        {
                            parseProblems.Add(new BundleParseError(key.ToString(), key, $"Missing required frontmatter keys: {e.Message}"));
                        }
```
- Evidence: `okf validate names` -> 9 typed concepts rejected as `[error] ... unparseable concept document: Missing required frontmatter keys: Invalid concept id segment: "café"`, `✗ not conformant`, exit 1. `names2` shows an untyped `Meeting notes.md` also errors.
- Note: any space, non-ASCII letter, leading `-` or punctuation in a file or directory name makes the file vanish from the bundle and the bundle non-conformant, with a message that wrongly blames frontmatter keys. It contradicts `Providers/BundleLoadOptions.cs:15-18` ("OKF §11 makes a bundle conformant whatever its names"); `docs/outreach/upstream-issues/2026-07-31-concept-id-character-set-clarification.md` already calls the rule stricter than the spec, and `docs/superpowers/specs/2026-07-31-okf4net-producer-ergonomics-api-design.md:168` defers widening it. See 2-2 for what closing touches.

- **Closed** (2026-12-18, lot 6, v0.3 §3.2, §11.1). Re-run: `okf validate <P>/names --json` accepts all nine typed concepts (exit 0, zero errors). `okf validate <P>/names2 --json` reports zero concepts and one `MissingType` for `Meeting notes.md` (exit 0). The identifier error and its misleading frontmatter prefix are gone for these names. Test: `Lot6NameTests.A_concept_named_with_a_space_or_an_accent_is_a_concept`.

<a id="row-3-2-2"></a>

#### 3.2-2 — Diverges-Superseded — Major

A `.md` file with no frontmatter, or no `type`, is NOT a concept; consumers skip it.
- Cite: `src/OKF4net/Bundle.cs:456-459` (no `type` test anywhere between the parse at line 448 and this add). Superseded: `docs/spec/SPEC.md:144` (v0.2 §3.1) "All other `.md` files are concept documents."
```csharp
                        try
                        {
                            var id = ConceptId.FromKey(key);
                            concepts.Add(new Concept(id, BundleDisplayPath.Compose(provider.Location, key), document) { Key = key });
```
- Evidence: `nonconcept` (1 real concept; frontmatter-less `README.md`/`AGENTS.md`, `SKILL.md` without `type`, `type: ""`). Count: `info` and `validate` say `concepts: 5`; types histogram `"":1, "(none)":3`. Graph: `README -> m`, `m -> README`, `m -> SKILL`, `linkCount 3, brokenLinkCount 0`. Audit: `concepts: 5`, `5 unverified`, `5 stable`. Index: `okf index nc2` lists AGENTS/README/SKILL under `# Other`, and a directory with only non-concepts is indexed and described (`Contains 1: Empty type.`). `okf verify nc2 README` refuses (the one consumer that filters). Read, not probed: search (`OKF4net.Agents/OkfBundleTools.cs:862`), the context provider that ranks through it, catalog (`OkfBundleKnowledgeSource.cs:160`), memory store (`FileMemoryStore.cs:211,403`), agent counts/browse (`OkfBundleTools.cs:2233-2337`), viewer pages, index and graph (`SiteIndex.cs:18`, `SiteModel.cs:61-84`), audit (`Audit.cs:328,392`).
- Note: every consumer reads `Bundle.Concepts`, so a README or `SKILL.md` body can be searched, counted, rendered and injected into model context as knowledge. The natural fix is in `Bundle.LoadCoreAsync` (links to such files then refer to no concept, §6.1); it changes what public `Bundle.Concepts`/`Count`/`Get` return, and needs a way to keep skipped files visible to the validator (3.2-4) and to writers that overwrite them.

- **Closed** (2026-12-11, lot 3, v0.3 §3.2). Re-run on `<P>/nonconcept` (one metric, untyped README/AGENTS/SKILL, and `empty/e.md` with `type: ""`): `okf info`, `okf validate`, `okf graph`, `okf audit` and `okf index <P>/nonconcept` all exit 0. Counts/audit contain only the metric; its links to README and SKILL are the two broken edges, and README's outgoing link is absent. The generated index lists only the metric and omits the non-concept-only directory. `okf verify <P>/nonconcept README --by human:probe` still refuses (exit 1). Tests: `NonConceptFileTests.Files_without_frontmatter_or_type_are_not_concepts`, `NonConceptToolTests.A_non_concept_reaches_no_search_context_catalog_memory_audit_graph_or_viewer_output`, and the index tests cited above.

- **Update** (2026-12-11, lot 3 review §8). The earlier broken-edge observation is superseded: existing non-concept links remain in totals but are neither broken nor graph edges. Info/audit reports now show the skipped-file count only when nonzero; filtered CLI lists stay unchanged (`NonConceptLinkTests`, `NonConceptCountTests`).

<a id="row-3-2-3"></a>

#### 3.2-3 — Diverges-Superseded — Critical

A `.md` file without frontmatter or without `type` does not affect conformance.
- Cite: `src/OKF4net/Validate.cs:444-448` (superseded: `docs/spec/SPEC.md:740-742`, v0.2 §11 conditions 1-2, restated in `Validate.cs:12-14`)
```csharp
            if (!HasConformantType(concept.Document))
            {
                diagnostics.Add(new Diagnostic(
                    Severity.Error,
                    concept.Path,
```
- Evidence: `okf validate nonconcept` -> 4 x `[error] ... missing required frontmatter field `type``, `✗ not conformant with OKF v0.2`, exit 1. `okf validate utf` (frontmatter-less Latin-1 `README.md`) -> `error: I/O error: stream did not contain valid UTF-8`, exit 1: the whole load aborts (`Bundle.cs:432-435`, pinned for a concept by `BundleTests.cs:193-201`).
- Note: a bundle with an ordinary `README.md`/`AGENTS.md`/`CONTRIBUTING.md`/`SKILL.md` is rejected, exactly the case §3.2 names. Closing touches `BundleValidator`, `DiagnosticCode.MissingType` (public), `ValidateTests.cs`/`CliTests.cs` (no `.out` snapshot contains the message, per grep) and the UTF-8 abort for non-concept files.

- **Closed** (2026-12-11, lot 3, v0.3 §3.2, §11.1). Re-run: `okf validate <P>/nonconcept` gives 1 concept, 0 errors, 4 non-concept warnings (exit 0). `okf validate <P>/utf --json`, with Latin-1 README bytes `63 61 66 E9` and UTF-16 SKILL bytes `FF FE 61 00`, gives 0 concepts, 0 errors, 2 `MissingType` warnings, conformant (exit 0). At lot 3 the fenced control still aborted (exit 1). Lot 8 closed that case in [11.1-1](#row-11-1-1). The unfenced and non-concept cases are covered by `NonConceptFileTests.A_non_utf8_file_without_an_opening_fence_is_skipped` and `A_bundle_of_non_concepts_only_is_conformant`.

- **Update** (2026-12-11, lot 3 review §8). Non-UTF-8 non-concepts now receive the appended `NotUtf8` diagnostic with no field, superseding the `MissingType` observation above (`NonConceptDiagnosticTests`); other non-concepts keep `MissingType`.

<a id="row-3-2-4"></a>

#### 3.2-4 — Diverges-Superseded — Major

Validators SHOULD warn about a `.md` file that is not a concept.
- Cite: `src/OKF4net/Validate.cs:446-451` (same superseded v0.2 §11 rule)
```csharp
                diagnostics.Add(new Diagnostic(
                    Severity.Error,
                    concept.Path,
                    concept.Id,
                    "missing required frontmatter field `type`",
                    DiagnosticCode.MissingType,
```
- Evidence: `okf validate onlynon` -> `[error] README.md: missing required frontmatter field `type``, plus 4 "missing recommended field" warnings, a footnote warning and a broken-link info for the same file.
- Note: the file is reported, but as an Error, and is then linted as a concept. The target is one Warning (a new appended `DiagnosticCode`, or `MissingType` at Warning) and no concept-level checks.

- **Closed** (2026-12-11, lot 3, v0.3 §3.2). Re-run: `okf validate <P>/onlynon --json`, with a frontmatter-less README containing a missing link and footnote, gives exactly one diagnostic (`Warning`/`MissingType`), 0 concepts, 0 errors, 0 info, conformant (exit 0). `okf validate <P>/fences --json` on BOM-prefixed, indented and trailing-blank opening fences gives 0 concepts, 0 errors and 6 warnings: `MissingType` plus the opening-fence warning for each file (exit 0). Tests: `NonConceptFileTests.A_non_concept_is_one_warning_and_the_bundle_conforms`, `A_displaced_opening_fence_is_named`.

<a id="row-3-2-5"></a>

#### 3.2-5 — Implemented — Major

A non-`.md` file is an asset, not a concept.
- Cite: `src/OKF4net/Internal/MarkdownPaths.cs:19-23` (used by `Bundle.cs:334` through `BundleKey.IsMarkdown`)
```csharp
    internal static bool HasMarkdownExtension(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".md", StringComparison.Ordinal) && name != ".md";
    }
```
- Evidence: `okf info assets` with `.png`, `.py`, `.csv`, `LICENSE`, `NOTES.MD` -> `concepts: 2` (only the two `.md`). `okf validate utfa` with a binary asset -> conformant, 0 diagnostics.

<a id="row-3-2-6"></a>

#### 3.2-6 — Partial — Minor

An asset MAY be the target of a link or path field; a body MAY embed an image asset.
- Cite: `src/OKF4net/Links.cs:148-149` (path fields resolve to any object: `Providers/ResourceKeyResolver.cs:106-112`)
```csharp
        StripMdSuffix(segs);
        return TryNewConceptId(segs);
```
- Evidence: path fields to `scripts/a.py`, `/img/chart.png`, `./data.csv` -> no diagnostic. Links: `okf validate assets` says `link target does not resolve to a concept` (info) for the image, `.py`, `.csv`, `LICENSE`, and `graph` shows them as broken `-x`; after adding `data.csv.md`, the asset link `./data.csv` becomes `-> data.csv` (a concept it does not name). Viewer, read not probed: `HtmlWriter.WriteAssets` (`HtmlWriter.cs:242-249`) writes only the viewer's own assets, and a grep of `src/OKF4net.Viewer/*.cs` for `.Provider`, `ReadResource`, `ReadAsync`, `File.Copy` finds no copy of bundle files.
- Note: nothing rejects an asset target, but asset links are modelled as broken or ghost concept links, can bind to `<asset>.md` (see 6.1-2), and an embedded bundle image is absent from an `okf-render` site. Closing touches `ConceptLink.Resolve`, `graph` and viewer ghost nodes, and `HtmlWriter` if bundle images are to be copied.

- **Closed except direct asset links in the static viewer and image formats served under the generic `.img` suffix** (2026-12-18, lot 6, v0.3 §3.2, §6.1). Re-run: `okf validate <P>/assets --json` has no path or broken-link diagnostics. `okf graph <P>/assets` reports only the explicit linked-image edge to `data.csv.md`. `okf-render <P>/assets --out <P>/assets-site` copies the PNG byte for byte and the rendered DOM points both image occurrences to that copy. The oversized and missing images keep alt text with no `src`, and the HTTPS image keeps its remote URL. The SVG bytes are copied as `.img`, which does not establish portable rendering. Ordinary asset anchors retain their original hrefs, with no corresponding asset copies at those destinations. Tests: `BundleGraphTests.A_link_to_an_existing_asset_is_valid_not_broken_not_an_edge`, `ViewerImageTests.An_image_inside_the_bundle_is_copied_and_rewired`, `An_image_outside_the_root_has_no_src`, `The_asset_budget_is_bounded`, and `tools/viewer-security-check/cases/lot6-images.js`.

<a id="row-3-2-7"></a>

#### 3.2-7 — Diverges-Undocumented — Critical

Files and directories whose names start with `.` are not part of the bundle.
- Cite: `src/OKF4net/Providers/FileSystemBundleProvider.cs:1966-1969` (the walk's only skip is for links; `Bundle.cs:334` then takes every accepted `.md` key, and a grep of `src/` for dot-name filtering finds none beyond the exact name `.md`)
```csharp
            if (fact.Type == EntryType.Link)
            {
                continue; // lenient: a walk skips, the read gate refuses
            }
```
- Evidence: (1) `okf validate dots` (`.github/PULL_REQUEST_TEMPLATE.md`, `.claude/skills/x/SKILL.md`, `sub/.hidden.md`) -> 3 errors, exit 1; a typed concept in `.drafts/` and a broken file in `.cache/` also error. (2) `git init` bundle with a branch `notes.md` -> `validate` errors on `.git/refs/heads/notes.md` and `.git/logs/...`, exit 1. (3) `okf index gitidx` on a copy wrote 6 `index.md` files inside `.git/`; `git fsck` then reports `refs/heads/index.md: invalid sha1 pointer` (clean before). (4) `okf index idxdots` created `.github/index.md` and listed `[.github](.github/index.md)` in the root index. (5) `okf validate dotfield` with `resource: .secret/q.sql` -> conformant, no diagnostic: path fields resolve into dot paths.
- Note: besides rejecting conformant bundles, `okf index` (and so `okf_regenerate_indexes`, read not probed) writes into dot directories and can corrupt a git repository. Read, not probed: a `computation:` naming `.env` or `.git/config` would be surveyed and readable through `okf_get_computation`. Closing belongs at the listing level (`Bundle.ListNamesAsync`, shared by load and regeneration, plus `GetVersion`, key resolution and `IsKeyAllowed` for all three providers).

- **Closed** (2026-12-11, lot 3, v0.3 §3.2 rule 4). Re-run: `okf validate <P>/dots` ignores `.github/PULL_REQUEST_TEMPLATE.md`, `.claude/skills/x/SKILL.md`, `sub/.hidden.md`, a typed `.drafts/m.md` and malformed `.cache/broken.md`: only the visible metric remains, no diagnostics (exit 0). `okf index <P>/dots` writes only the root index (exit 0), with no dot-directory entry or index. `git init --quiet <P>/gitidx`, `git -C <P>/gitidx fsck`, `okf validate <P>/gitidx`, `okf index <P>/gitidx`, then `git -C <P>/gitidx fsck` all exit 0; `.git/info/notes.md` is ignored and no index appears inside `.git`. This uses an unborn repository to avoid creating commits or branches, rather than the original `notes.md` branch. `okf validate <P>/dotfield` reports the existing `.secret/q.sql` resource as not found (exit 0); `okf info <P>/.knowledge` still finds its visible concept (exit 0). Tests: `DotNameTests.Dot_files_and_directories_are_not_loaded`, `A_path_into_a_dot_name_is_missing`, `A_bundle_root_named_with_a_dot_loads_its_concepts`, `The_version_does_not_move_for_a_write_under_a_dot_directory`, `Erasing_a_scope_still_removes_its_dot_objects`. Provider and bounds cases are in the same class; S3 integration remains a separate orchestrator check.

<a id="row-3-2-8"></a>

#### 3.2-8 — Implemented — Major

A consumer reads only files under the bundle root; it does not follow symlinks that go out of it.
- Cite: `src/OKF4net/Providers/FileSystemBundleProvider.cs:1425-1429` (walk skip at 1966-1969)
```csharp
        if (!ReparsePoints.IsWithin(_fullRoot, path, PathComparison)
            || (!string.Equals(path, _fullRoot, PathComparison) && ReparsePoints.IsReparsePointOrUninspectableWithType(path, out isDirectory)))
        {
            throw new BundleAccessRefusedException(key, "it resolves outside the bundle root, or through a reparse point or an entry that could not be inspected");
        }
```
- Evidence: Windows junctions `bundle/escape -> ../outside` and `bundle/inlink -> bundle/inner`: `info` counts only the 2 real concepts; `validate` marks `/escape/secret.sql`, `../outside/secret.sql`, `/inlink/real.md` and `../../outside/secret.md` as `escapes the bundle`; `index` wrote nothing through them. A junctioned root loads. A file symlink could not be created (no privilege), so file links are read, not probed (`BundleTests.cs:289-314` skips without privilege).
- Note: one exception, read not probed: MCP discovery opens `<candidate>/index.md` with a plain `FileStream` (`OkfBundleDiscovery.cs:105`) and follows a link, only to test for `okf_version` (comment at lines 19-22). In-bundle links are skipped too, which is stricter than the spec. The cross-process check-then-open window is documented (#178).

### §4 Concept documents

<a id="row-4-1"></a>

#### 4-1 — Implemented — Major

A concept is a UTF-8 markdown file: YAML frontmatter block plus markdown body.
- Cite: `src/OKF4net/Internal/OkfEncodings.cs:33`
```csharp
internal static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
```
- Evidence: `okf parse latin1.md` -> `error: stream did not contain valid UTF-8`, exit 1; `okf validate b2` (one Latin-1 file) -> `error: I/O error: stream did not contain valid UTF-8`, exit 1. `okf parse b1/bom.md` -> 0 frontmatter keys; CRLF files parse.
- Note: One non-UTF-8 `.md` file aborts the whole load instead of giving a per-file finding, which under §3.2 would also hit a README-like non-concept (for groups A/G to weigh). A UTF-8 BOM makes the file read as having no frontmatter (flagged by a dedicated warning).

<a id="row-4-2"></a>

#### 4-2 — Diverges-Superseded — Minor

The file MUST start with a line that is exactly `---`.
- Cite: `src/OKF4net/OkfDocument.cs:51-56`
```csharp
for (var i = FrontmatterDelim.Length; i < line.Length; i++)
{
    if (line[i] is not (' ' or '\t'))
    {
        return false;
    }
```
- Evidence: `okf parse b1/trailing-space.md` (first line `--- `, closing `---<TAB>`) -> 1 key `type: T`. Indented or BOM-prefixed first line -> no frontmatter plus `FrontmatterFenceNotAtColumn0` warning (`b1/bom.md`).
- Note: superseded: README "A documented YAML subset" and the `IsFenceLine` doc comment (a reading of v0.2 "`---` on its own line", trailing spaces/tabs tolerated); v0.3 says "exactly". Our writers emit exact `---`; tightening changes the shared predicate used by `Parse` and `FrontmatterBlockEdit`.
- **Closed** (2026-12-03, lot 2, #324). `OkfDocument.IsFenceLine` is `line == "---"`, and a line ends at LF, CRLF or a lone CR (`Internal/TextLines`). The predicate and the line rule are shared by `Parse`, `ChangeLog` and, since part 2, the targeted edit `Internal/FrontmatterEdit` (all through `Internal/FrontmatterEnvelope.Find`). Re-run: `okf parse b1/trailing-space.md` -> `frontmatter (0 key(s))`, exit 1; `okf validate` on it -> missing `type` plus ``line 1 is `---` followed by spaces or tabs, so the file has no frontmatter (v0.3 §4)`` (`FrontmatterFenceTrailingBlanks`); `b1/bom.md` unchanged (no frontmatter, `FrontmatterFenceNotAtColumn0`). Tests: `FrontmatterEnvelopeTests.A_fence_followed_by_blanks_opens_nothing`, `DocumentTests.A_fence_with_trailing_spaces_or_tabs_opens_nothing`, `FrontmatterSyntaxDiagnosticsTests.A_first_line_fence_with_trailing_blanks_warns`.

<a id="row-4-3"></a>

#### 4-3 — Diverges-Superseded — Minor

The block ends at the next line that is exactly `---`.
- Cite: `src/OKF4net/OkfDocument.cs:148-152`
```csharp
    if (IsFenceLine(lines[i]))
    {
        endIdx = i;
        break;
    }
```
- Evidence: `trailing-space.md` closes on `---<TAB>`. `b3/dotsclose.md` (closed with `...`) -> `[error] ... Unterminated YAML frontmatter block`.
- Note: superseded: same decision as 4-2. An indented `---` outside block-scalar content is also a hard parse error (`YamlParser.cs:166-171`, read, not probed), although it does not end the block and can be a legal plain-scalar continuation.
- **Closed** (2026-12-03, lot 2, #324). Only a line that is exactly `---` closes the block; an indented `---` is YAML content, judged by the grammar. Re-run: a file closed by `---<TAB>` -> ``Unterminated YAML frontmatter block (file line 3 is `---` followed by spaces or tabs, which does not close the frontmatter)``; `b3/dotsclose.md` (closed with `...`) -> `Unterminated YAML frontmatter block`, as v0.3 requires (`...` is a YAML end marker, not a fence). Tests: `FrontmatterEnvelopeTests.A_closing_line_with_blanks_does_not_close`, `Every_line_break_delimits_a_fence`, `An_indented_dash_line_is_content`; `DocumentTests.An_indented_dash_line_inside_the_frontmatter_is_yaml_content`.

<a id="row-4-4"></a>

#### 4-4 — Diverges-Superseded — Critical

Frontmatter MUST parse as a YAML 1.2 mapping with the core schema (gates §11.1 condition 1).
- Cite: `src/OKF4net/Yaml/YamlParser.cs:1029-1032` (also `:1001-1010` comment, `:1021` the `.inf` list, `:1061` a float needs a `.`)
```csharp
if (IsCanonicalInt(s) && long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i))
{
    return new YamlInt(i);
}
```
- Evidence (`okf parse scalars.md`). Resolution table:
  - Conforming: `null/Null/NULL/~`/empty -> null, `nULL` -> string; `true/True/TRUE/false/False/FALSE` -> bool; `yes/no/on/off/y/tRue` -> string; `10`, `-5`, `+7`, `0`, `-0` -> int; `1.5`, `.5`, `12.`, `1.5e3` -> float; `.inf/.Inf/.INF`, `+.inf`, `-.inf/-.Inf/-.INF`, `.nan/.NaN/.NAN` -> float; `1_000`, `0b101`, `1,5`, `1:30`, `.iNf`, dates -> string.
  - Wrong (core type -> ours): `007` and `-01` int -> string; `0o17`, `0x1F` int -> string; `1e3`, `-2E+05` float -> string; `+.Inf`, `+.INF` float -> string; `99999999999999999999` int -> string.
  - Valid YAML 1.2 rejected (exit 1; `okf validate b4` -> 4 errors, "not conformant"): multi-line flow sequence and flow mapping; multi-line double- and single-quoted scalars; multi-line plain scalar that starts on the line after `key:`; a plain continuation line starting `- `; compact nested sequence `- - x`; `[a: 1]`; `{a, b}`; `{a:1}`; `? a` / `: b`; anchors, aliases; `!!str` and custom tags.
  - Invalid YAML accepted: `k: a: b`, `k: @handle`, ``k: `cmd` ``, `[a,,b]` (null item), unknown escape `"a\qb"` -> `aqb`. Also read, not probed as invalid: an empty or comment-only block gives an empty mapping (`OkfDocument.cs:179`).
  - Conforming: sequence and scalar frontmatter -> `Frontmatter must be a YAML mapping` (`b3`).
- Note: superseded: README.md "A documented YAML subset" and the `InterpretPlain` comment ("intentionally conservative"), both written when no YAML version or schema was fixed. Closing touches `YamlParser`, therefore `YamlEmitter.IsSafePlain` (see 4-7), the typed accessors (an actor, version or tag such as `007` would become an int), the `parse`/`fmt` snapshots (`tests/fixtures/golden/fmt/` may move) and `tests/YamlHostileProbe`; multi-line quoted scalars matter in practice because common YAML dumpers wrap long quoted strings.
- **Closed except the empty or comment-only block** (2026-12-03, lot 2, #324). That one part of the evidence still holds: `---\n---\n`, or a block of comments only, gives an empty mapping with no error, where v0.3 requires a mapping (YAML null is not one). It is left to lot 3 by the lot 2 design (§6.1, "Portée") and tracked with [11.1-1](#row-11-1-1); the row closes when lot 3 does. Everything else is closed: `YamlParser` is replaced by a YAML 1.2 reader with the core schema (`Yaml/YamlScanner` → `YamlEventReader` → `YamlComposer` → `YamlReader`, `YamlCoreSchema`), judged by the vendored yaml-test-suite (`tests/yaml-test-suite/`, 402 cases). Re-run of the probes, with the built `okf`:
  - Resolution: `007` -> 7, `-01` -> -1, `0o17` -> 15, `0x1F` -> 31, `1e3` -> 1000.0, `-2E+05` -> -200000.0, `+.Inf` and `+.INF` -> `.inf`; `yes`, `1_000`, `.iNf`, `nULL` and a date stay text. `99999999999999999999` is refused (`integer out of the signed 64-bit range; quote the value if it is an identifier`), a refusal YAML 1.2.2 §10.2.1.3 permits, listed as a resource bound in the README.
  - Valid YAML 1.2 now read (`okf validate b4`: exit 0, conformant): flow sequence and flow mapping over two lines, double- and single-quoted scalars over two lines, a plain scalar starting on the line after `key:`, a continuation line starting `- `, `- - x`, `[a: 1]`, `{a, b}`, `{a:1}` (a key `a:1`, as YAML reads it), `? a` / `: b`, an anchor and its alias, `!!str 7` (the text `7`), a custom tag (kept, with a `CustomYamlTag` warning).
  - Invalid YAML now refused, each with its line: `k: a: b` (`a mapping value is not allowed here; if the value holds ': ', put the value in quotes`), `k: @handle` and ``k: `cmd` `` (``'@' and '`' are reserved and cannot start a plain scalar``), `[a,,b]` (`expected a node before ','`), `"a\qb"` (`unknown escape sequence in a double-quoted scalar`). A null root is refused (`Frontmatter must be a YAML mapping`); an empty or comment-only block stays an empty mapping until lot 3.
  - Tests: `YamlCoreSchemaTests.A_plain_scalar_resolves_as_the_table_says`, `An_integer_outside_the_signed_64_bit_range_is_refused`; `YamlSuiteEventTests` (every case, empty `EventExclusions`) and `YamlSuiteValueTests` (every valid case builds except `ConstructionRefusals` = `2JQS`, `X38W`, duplicate keys; each of the 279 valid cases with `in.json` builds exactly its values; the 3 `error` cases that also hold one are refused); `YamlParserTests.A_feature_the_subset_refused_is_read_as_yaml`; `FrontmatterEnvelopeTests.Invalid_yaml_that_used_to_pass_is_refused`, `A_null_root_is_refused_and_an_empty_block_is_not`.

- **Closed** (2026-12-11, lot 3; remaining empty-block part, v0.3 §4, §11.1). Re-run: `okf parse <P>/empty/m.md` (`---\n---\n`) and `okf parse <P>/comments/m.md` (`---\n# comment\n---\n`) both report `Frontmatter must be a YAML mapping`, exit 1. `okf validate <P>/empty` and `okf validate <P>/comments` each report one `UnparseableDocument`, exit 1. Tests: `DocumentTests.An_empty_block_is_refused` (LF, CRLF and lone CR), `A_concept_file_with_an_empty_block_is_a_validation_error`, `What_serialize_writes_for_an_empty_frontmatter_reads_back`. The earlier lot 2 evidence above closes the rest of the row.

<a id="row-4-4-x1"></a>

#### 4-4-X1 — Diverges-Undocumented — Major

(Added.) The block must be read with the same values by all tools: some valid YAML parses without error into different text, with silent character loss.
- Cite: `src/OKF4net/Yaml/YamlParser.cs:663-671` (indentation indicator skipped), `:699-701` (`line[bi..]`), `:1137-1139`
```csharp
default:
    outSb.Append(e);
    break;
```
- Evidence (`okf parse`): (`esc.md`, bytes checked with `od -c`) the valid YAML escapes `"a\x41b"` -> `ax41b`, `"a\eb"` -> `aeb`, `"a\Nb \_ \L"` -> `aNb _ L`, `"a\ab\vc"` -> `aabvc`; `"a\U0001F600b"` -> `aU0001F600b`; `"x😀y"` -> `xy` (both halves dropped, `AppendUnicodeScalar`, `:1157-1162`); `"a\uZZZZb"` -> `ab`; `k: |2` + `    two-extra` / `  none` -> `"two-extra\nne\n"` (two characters deleted); folded block with a more-indented line `a`, `  code`, `b` -> `"a   code b\n"` (YAML: `"a\n  code\nb\n"`).
- Note: Not covered by the documented subset, which promises rejection rather than silent misreading. `okf fmt -w` and every re-serializing write path persist the damaged value (shown by `okf fmt f.md`: `x-k: aU0001F600b`, `x-l: xy`, `x-m: "two-extra\nne\n"`).
- **Closed** (2026-12-03, lot 2, #324). The new reader decodes every YAML 1.2 escape and block-scalar indicator, and `okf fmt` now re-reads its output and refuses to write anything that changed a value (design §6.6). Re-run, `okf fmt esc.md` (bytes checked with `od -c`): `"a\x41b"` -> `aAb`; `"a\eb"` -> `"a\u001bb"`; `"a\Nb \_ \L"` -> `a`, U+0085, `b`, U+00A0, U+2028; `"a\ab\vc"` -> `"a\u0007b\u000bc"`; `"a\U0001F600b"` -> `a😀b`; a raw `x😀y` stays `x😀y`; `"a\uZZZZb"` is refused (`this escape sequence needs 4 hexadecimal digits`); `k: |2` with `    two-extra` / `  none` -> `"  two-extra\nnone\n"`; the folded block with a more-indented line -> `"a\n  code\nb\n"`. A second `okf fmt` of that output is byte-identical. Tests: `FrontmatterEnvelopeTests.Escapes_and_blocks_read_as_yaml_says`, `A_block_scalar_at_the_end_of_the_frontmatter_keeps_its_line_break`; `YamlSuiteValueTests.Every_valid_case_builds_or_is_refused_for_a_listed_rule`; `CliParseFmtInfoTests.Fmt_normalises_spelling_and_keeps_values`, `Fmt_refuses_to_write_a_changed_value`.

<a id="row-4-5"></a>

#### 4-5 — Partial — Major

Producers MUST NOT write duplicate keys.
- Cite: `src/OKF4net/BundleConceptWriter.cs:2274-2281`
```csharp
var doc = new OkfDocument(fm, body);
...
doc.Validate();
return (doc.Serialize(), null);
```
(the elided lines are a comment); `src/OKF4net/Yaml/YamlMapping.cs:128-130` documents that the parser path preserves duplicates.
- Evidence: `w.fsx`: `WriteConcept("dup", "type: T\ntitle: a\ntitle: b\n...")` -> `Written dup (new, 79 bytes)`; the file holds both `title: a` and `title: b`. `okf parse b1/dupkey.md` keeps both.
- Note: Keys the library builds itself (`Insert`, `OkfDocumentBuilder`) are deduplicated, but no write path refuses or reports a duplicate supplied in YAML text; `okf_write_concept` goes through this method. Closing is a new refusal in `BuildValidatedContent` (and a decision for `fmt -w`).
- **Closed** (2026-12-03, lot 2, #324). No write path can produce a duplicate key any more. The reader refuses two keys YAML holds equal (same tag, same value; mappings whatever their order), at any depth, so `WriteConcept`'s frontmatter YAML and a file `fmt -w` reads are refused before anything is written; and `YamlEmitter` refuses a mapping built in code with two equal keys (`YamlEmitException`, `mapping has duplicate keys: …`). Re-run of the cited evidence (`WriteConcept("dup", "type: T\ntitle: a\ntitle: b\ndescription: d\n", "body")`, a scratch program over the built library) -> `Error: YAML error at line 3: duplicate mapping key "title" (first at line 2)`, and `dup.md` does not exist; `okf parse b1/dupkey.md` -> the same error, exit 1. Tests: `OkfWriteToolsTests.WriteConcept_frontmatter_with_a_duplicate_key_is_refused_and_writes_nothing`, `YamlReaderTests.A_duplicate_key_is_refused_with_both_lines`, `FrontmatterEnvelopeTests.Invalid_yaml_that_used_to_pass_is_refused`, `YamlEmitterKeysAndTagsTests.A_mapping_with_duplicate_keys_is_refused`.

<a id="row-4-6"></a>

#### 4-6 — Implemented — Minor

Consumers MAY reject frontmatter with duplicate keys.
- Cite: `src/OKF4net/Yaml/YamlMapping.cs:41-45`
```csharp
/// Looks up a value by string key: the first entry whose key is a
/// <see cref="YamlString"/> equal to <paramref name="key"/>.
/// </summary>
public YamlValue? Get(string key)
    => IndexOf(key) is var i and >= 0 ? _entries[i].Value : null;
```
- Evidence: `okf validate b1`: `dupkey.md` accepted with no diagnostic (first wins; no "missing title"); `duptype.md` (`type: ""` then `type: T`) -> `missing required frontmatter field type`.
- Note: The option to reject is not used. First-wins differs from many YAML libraries (last-wins), and no warning tells the author.
- **Update** (2026-12-03, lot 2, #324): the option is now used. A frontmatter with two equal keys is unparseable, with an error naming the key and both lines: `okf validate b1` -> `[error] b1\dupkey.md: unparseable concept document: Invalid YAML in frontmatter: YAML error at line 3: duplicate mapping key "title" (first at line 2)`, and the same for `duptype.md` (line 2, first at line 1). A repeated `<<` is a duplicate too. Test: `YamlReaderTests.A_duplicate_key_is_refused_with_both_lines`.

<a id="row-4-7"></a>

#### 4-7 — Diverges-Superseded — Major

Producers SHOULD quote values that look like numbers or booleans.
- Cite: `src/OKF4net/Yaml/YamlEmitter.cs:723`
```csharp
return YamlValue.Parse(s).Equals(new YamlString(s));
```
(the quoting test asks our own parser, so it inherits the 4-4 table)
- Evidence: `okf fmt f.md` with quoted inputs `"007"`, `"0x1F"`, `"0o17"`, `"1e3"`, `"+.Inf"` -> all written unquoted (a core-schema reader then gets numbers); `"yes"` -> `yes` (still a string in 1.2). `w.fsx` `WriteConcept` wrote `x-code: 007`, `x-hex: 0x10`; `OkfDocumentBuilder` wrote `title: 0x1F`, `description: 1e3`, `- 007`, `- +.INF`, `- 0o7`. Unquoted `okf_version: 0.3` stays a float through `okf index`.
- Note: superseded: the `InterpretPlain` "conservative" resolution (`YamlParser.cs:1001-1010`) that `IsSafePlain` relies on. Every emitter is `YamlEmitter` (concept writes, `fmt`, `verify`'s block, memory frontmatter, `okfgen`, root-index rewrite), so one fix covers all; no code of ours originates `okf_version` (searched `okf_version` in `src/` and `producers/src`; read, not exhaustively probed).
- **Closed** (2026-12-03, lot 2, #324). `IsSafePlain` asks the new core-schema reader, and also quotes what a YAML 1.1 reader would take for a boolean or a number (`IsYaml11LookAlike`: `y`, `n`, `yes`, `no`, `on`, `off` in their case variants, `0b101`, `1_000`, `1:30`), keys included; dates stay plain. Re-run: `okf fmt` of quoted `"007"`, `"0x1F"`, `"0o17"`, `"1e3"`, `"+.Inf"` and `"yes"` writes each back quoted; the emitter writes `"y"`, `"N"`, `"1:30"`, `"0b101"`, `"1_000"`, a key `"on"`, and a date unquoted. The one snapshot this moved is `okfgen`'s `code/csharp/n.md` (`title: "N"`). The audit's `okf_version: 0.3` item: an unquoted `0.3` is a float, not a text that looks like one, so `okf index` writes it back as that float (no write changes a value), and `okf validate` now warns (`ScalarNotText`: the value is read as the number 0.3; put it in quotes); a quoted `"0.3"` stays quoted through `okf index` (re-run on a scratch bundle). Tests: `YamlEmitterQuotingTests.A_core_schema_look_alike_is_quoted`, `A_yaml_1_1_look_alike_is_quoted`, `A_look_alike_key_is_quoted`, `The_look_alike_predicate_follows_the_pyyaml_resolvers`.

<a id="row-4-8"></a>

#### 4-8 — Implemented — Major

Producers SHOULD NOT use custom YAML tags.
- Cite: `src/OKF4net/Yaml/YamlEmitter.cs:421-433`
```csharp
private static string EmitScalar(YamlValue value, int maxOutputChars, bool escapeInvisible) => value switch
{
    YamlNull => "null",
    YamlBool { Value: true } => "true",
```
- Evidence: no emitter output in any probe carries a tag; a string starting with `!` is quoted (`Indicators`, `YamlEmitter.cs:666-669`, read).
- Note: The consumer side rejects every tag, including standard `!!str`; that is counted under 4-4.
- **Update** (2026-12-03, lot 2, #324): still implemented. The reader now keeps a tag outside the core schema on the value (`YamlValue.Tag`), and the emitter writes back a tag it read, so that no write changes a value; it creates none (a string starting with `!` is still quoted). `okf validate` warns on a custom tag (`CustomYamlTag`). Tests: `YamlEmitterKeysAndTagsTests.A_tag_is_written_in_a_self_contained_form`, `A_tag_reads_back_in_every_position`; `FrontmatterSyntaxDiagnosticsTests.A_custom_tag_warns`.

<a id="row-4-9"></a>

#### 4-9 — Diverges-Superseded — Major

A producer that modifies an existing file SHOULD NOT re-serialize values it did not change.
- Cite: `src/OKF4net/BundleConceptWriter.cs:923-925`
```csharp
var existingDoc = OkfDocument.Parse(existing.Text);
frontmatterYaml = existingDoc.Frontmatter.AsMapping().ToYamlString();
currentBody = existingDoc.Body;
```
- Evidence, per write path:
  - `AppendToConceptAtomic` (`w.fsx` on a CRLF file; used by memory capture and `FileMemoryStore`): comments gone, CRLF -> LF, `'t'` -> `t`, folded `>` -> `"folded text\n"`, flow map -> block, `"007"` -> `007`, `0.30` -> `0.3`.
  - `okf verify`: other keys and body byte-identical (conforming); the whole `verified` block is re-emitted, so other actors' flow entries become block and their quotes are dropped (`diff c.orig.md v2/c.md`).
  - `okf fmt`: re-emits everything (comments, CRLF, spellings, `0.30` -> `0.3`, `1.50` -> `1.5`, `TRUE` -> `true`).
  - `okf index`: root `okf_version: 0.30` -> `0.3`, `'0.2'` -> `"0.2"`, trailing comment dropped.
  - `AppendLog`: keeps a leading frontmatter block verbatim, re-renders the log body (read, not probed).
  - `WriteConcept` (`okf_write_concept`): caller supplies the whole document; it is re-emitted (probed for quoting only).
- Note: superseded: `FrontmatterBlockEdit.cs` doc comment ("whole-frontmatter re-emission is ... ordinary, documented behaviour for every OTHER write path") and `fmt`'s "parse + re-serialize" contract in README. Closing means extending `FrontmatterBlockEdit` to `AppendToConceptAtomic` and the root index, and affects the `verify`, `fmt` and `index-input` snapshots.
- **Closed for the library; open for `okfgen --update`** (2026-12-08, lot 2 part 2, #324). Every write of the library over an existing file now goes through one targeted-edit engine, `Internal/FrontmatterEdit` (lot 2 design §6.5), which replaced `FrontmatterBlockEdit` and `YamlParser.TryReadTopLevelKeyLine`: it rewrites only the nodes that differ, at the smallest grain (a one-line scalar in place, an entry's value, an added entry, removed lines), reads the result back and compares it with the whole expected document, and keeps every other byte; it emits the whole frontmatter again only when an anchor that an alias uses ties the change to unchanged nodes, for a root `?` key, a flow root or a change of the root mapping's tag. Path by path, each cited probe re-run on the built library and `okf`:
  - `AppendToConceptAtomic` (memory capture, `FileMemoryStore`): the cited CRLF file (comment line, `'t'  # quoted`, folded `>`, flow map, `"007"`, `0.30`, `[a, b]`) keeps every byte; the appended line is added with CRLF. Tests: `BundleConceptWriterTests.An_append_keeps_the_frontmatter_and_the_existing_body_byte_for_byte`, `The_appended_text_takes_the_files_line_ending`, `An_append_to_a_body_ending_with_a_blank_line_extends_it`; `FileMemoryStoreTests.A_second_write_appends_to_a_hand_edited_memory_concept_without_rewriting_it`; `BundleConceptWriterRetryTests` (a retried append edits the text it read last).
  - `okf verify`: on a CRLF file whose stamps are flow entries, one quoted, `diff` shows one line, the replaced date; the other actor's entry keeps its flow form and quotes. Tests: `RecordVerificationTests.A_stamp_touches_only_its_own_scalar`, `A_new_actor_is_appended_after_the_last_stamp`, `A_crlf_file_keeps_every_byte_but_the_new_stamp`, `A_comment_line_inside_the_verified_block_is_kept`, `A_stamp_leaves_the_whole_document_as_intended` (13 shapes, the wanted document computed apart); the snapshot `verify-dau.md` (`GoldenParityTests.Verify_output_matches_golden`), which now differs from its source fixture by the one date only.
  - `WriteConcept` (`okf_write_concept`): over the same CRLF file, with the keys in reverse order, `title` changed, `x-f` left out and `x-new` added: `title: u  # quoted` in place with its comment, the file's key order, the `x-f` line removed, `x-new` appended, CRLF kept, everything else byte-identical. Tests: `BundleConceptWriterTests.A_rewrite_with_one_changed_value_touches_one_scalar`, `A_rewrite_of_a_crlf_concept_keeps_its_line_endings`, `A_missing_generated_stamp_is_inserted_as_one_key`, `A_rewrite_removes_the_keys_left_out_and_appends_the_new_ones`; `ObservationTests.A_rewrite_through_the_tool_changes_only_what_differs`; `BundleConceptWriterRetryTests` (the condition table of design §6.5). Two deliberate exceptions still write the whole emitted document over an existing file (design §13, choice 7): a file that gives no base (no frontmatter block, a frontmatter that does not read, not UTF-8, over `MaxObjectBytes`, a read the provider refuses or fails), so `WriteConcept` stays the way to repair it, and, under `None`, a file that kept changing for three attempts, so an unconditional write never fails on a conflict.
  - `okf index`: a root `okf_version: 0.30 # pinned` and `okf_version: '0.2'  # quoted` are kept as written (the 0.8.0 run gave `0.3` and `"0.2"`, comment dropped); a root tag and the comment lines around removed keys stay. Tests: `IndexTests.Regeneration_keeps_the_okf_version_entry_byte_for_byte`, `Regeneration_removes_the_other_root_keys_and_keeps_the_comment_lines_around_them`; `IndexGeneratorProviderTests.A_root_index_keeps_its_line_breaks_and_a_second_regeneration_changes_nothing`, `A_tag_on_the_root_index_mapping_is_kept`, `A_huge_okf_version_value_keeps_its_bytes_and_is_not_emitted_again`.
  - `AppendLog`: keeps a leading frontmatter block byte for byte (re-run on a CRLF block with a quoted value and a comment), as the row found; the log after it is still re-rendered by the §9 model, which is row 9-4's, not this one's.
  - The engine itself: `FrontmatterEditTests.An_edit_touches_only_what_it_changes` (24 cases, exact text and grain), `Any_generated_edit_reads_back_as_the_wanted_document` (2 000 generated pairs: read-back, grain, 0 unannounced escalations, every byte outside the changed root entry kept).
  - `okf fmt` still re-emits everything (re-run: CRLF becomes LF, `# c` is lost, `0.30` becomes `0.3`). Recorded reading (design §6.6): the rule addresses a producer that modifies a file for another reason; a command whose purpose is to reformat, run by the user on a file they name, is outside it. `fmt` reads its output back and writes nothing if a value or tag would change, and its help and the README list what it loses.
  - **Still open: `okfgen --update`.** It writes each concept into an empty staging directory, then moves the files over their destinations (lot 2 design §11), so every write is a creation for `BundleConceptWriter` and a hand-edited concept is written again whole; fixing it also changes `--check`, which compares byte for byte with a regeneration. Assigned to lot 8, with `okfgen`'s keeping of unknown keys.

- **Closed** (2026-12-18, lot 8, v0.3 §4). `okfgen generate --repo <P>/producer-source --out <P>/producer-bundle-final --no-msbuild --update` retained the edited overview's unowned flow values, the inline editorial comment and the nested `generated.x-editor` spelling while replacing the producer-owned values. The same command with `--check` in place of `--update` reported `No drift`. Both exited 0. Covered by `CliTests.Update_keeps_unowned_frontmatter_and_check_is_clean_on_repeated_runs` in `OkfProducer.Tests`.

<a id="row-4-1-1"></a>

#### 4.1-1 — Implemented — Major

`type` is REQUIRED and the only always-required key; a concept with only `type` is fully conformant.
- Cite: `src/OKF4net/OkfDocument.cs:259-264`
```csharp
var value = Frontmatter.Get("type");
var hasType = value is not null && !value.IsEmptyValue;
if (!hasType)
{
    throw new DocumentValidationException("Missing required frontmatter keys: type", ["type"]);
}
```
- Evidence: `okf validate b1`: `only-type.md` has 4 warnings, 0 errors. `type: 0` and `type: false` -> error (`IsEmptyValue` is a falsiness test); `type: [a, b]` and `type: "  "` accepted. `w.fsx`: `WriteConcept`, `AppendToConceptAtomic` on an existing only-type concept both return `Missing required frontmatter keys: title, description`; `RecordVerifications` on it succeeds.
- Note: Conformance is met, but the governed writers (and so `okf_write_concept` and memory appends) refuse to create or modify a conformant only-type concept, a documented producer-side policy (README "Two levels of validation"; group G should weigh it under 11.2-7 "reject ... refusing to load or write"). The `0`/`false`/list shapes belong to 11.2-2/11.2-5.

<a id="row-4-1-2"></a>

#### 4.1-2 — Implemented — Major

Consumers MUST accept unknown types.
- Cite: `src/OKF4net/Validate.cs:840-843`
```csharp
private static bool HasConformantType(OkfDocument document)
{
    var value = document.Frontmatter.Get("type");
    return value is not null && !value.IsEmptyValue;
}
```
- Evidence: `only-type.md` with `type: Whatever Unknown Type` -> no error.
- Note: The only type-specific branch found is `IsAttestedComputation` (`Frontmatter.cs:154-155`) and the attested-computation rules behind it; viewer type handling was read in CLAUDE.md only, not probed.

<a id="row-4-1-3"></a>

#### 4.1-3 — Implemented — Minor

If `title` is absent consumers MAY derive one from the filename.
- Cite: `src/OKF4net/IndexGenerator.cs:572-573`
```csharp
var stem = Path.GetFileNameWithoutExtension(key.Name);
return new IndexEntry(doc.Frontmatter.Type ?? string.Empty, doc.Frontmatter.Title ?? stem, key.Name, doc.Frontmatter.Description ?? string.Empty);
```
- Evidence: read, not probed. The viewer (`SiteModel.cs:128-132`) and agent tools fall back to the concept id.

<a id="row-4-1-4"></a>

#### 4.1-4 — Implemented — Minor

Optional keys `title`, `description`, `resource` (URI), `tags` (list of short strings).
- Cite: `src/OKF4net/Frontmatter.cs:102`, `:108` and `:171`
```csharp
public string? Title => _map.Get("title")?.AsDisplayString();
...
public string? Resource => _map.Get("resource")?.AsDisplayString();
public IReadOnlyList<string> Tags => YamlValue.AsStringList(_map.Get("tags"));
```
- Evidence: `okf validate b1`: absence gives only `missing recommended frontmatter field ...` warnings.
- Note: v0.3 renames these "Optional" (v0.2 "Recommended"); the warning text, `Frontmatter.RecommendedFields` (public API) and its doc comments keep the old framing, and rewording moves the `validate*.out` snapshots. A scalar `tags` yields an empty list (owned by 11.2-3).

<a id="row-4-1-5"></a>

#### 4.1-5 — Implemented — Minor

Producers MAY add keys at any level, including inside spec-defined mappings.
- Cite: `src/OKF4net/OkfDocumentBuilder.cs:121-127`
```csharp
public OkfDocumentBuilder Extension(string key, YamlValue value)
{
    ArgumentNullException.ThrowIfNull(key);
    ArgumentNullException.ThrowIfNull(value);
    _extensions.Insert(key, value);
```
- Evidence: `b1/unknown-keys.md` (extra keys at top level and in `sources[]`, `generated`, `verified[]`, `executor`, `attester`) parses and validates without error.
- Note: The typed records (`Source`, `Stamp`, `Executor`, `Attester`) have no extension bag, so `Provenance.ToYaml` and `AddSource` cannot carry nested keys; use raw `YamlMapping` values.

<a id="row-4-1-6"></a>

#### 4.1-6 — Diverges-Superseded — Critical

[GATE] Consumers MUST NOT reject documents with unknown keys (any level).
- Cite: `src/OKF4net/Validate.cs:1041-1049`
```csharp
var onlyVersion = doc.Frontmatter.AsMapping().Keys.All(k => k == "okf_version");
if (!onlyVersion)
{
    diagnostics.Add(new Diagnostic(
        Severity.Error,
        path,
```
- Evidence: `okf validate idx` (root `index.md` with `okf_version`, `title`, `description`, `license`, `x-acme-owner`) -> `[error] idx\index.md: root index.md frontmatter must declare only okf_version (§12)`, "not conformant", exit 1. Concept documents with unknown keys at every level: no error (`unknown-keys.md`).
- Note: superseded: S8-2 in `docs/spec-conformance/2026-07-31-okf-spec-gap-report.md` ("`okf_version`, the only permitted frontmatter") and the §8/§12 comments in `Validate.cs`/`IndexGenerator.cs`; v0.3 §4.1 and §8.1 permit extension keys there. Closing touches `DiagnosticCode.RootIndexExtraFrontmatter` (public API) and the `validate-reserved.out` snapshot may move (with 8.1-x/11.1-2).

- **Closed** (2026-12-18, lot 7, v0.3 §4.1, §8.1). Re-run: `okf validate <P>/meta --json` accepts the root with four standard keys and nested `x-owner`, plus a concept with nested `x-note` (0 errors, `UnsupportedOkfVersion` only, exit 0). `okf parse <P>/meta/a.md` shows `x-note`. `DiagnosticCode.RootIndexExtraFrontmatter` is obsolete. Tests: `RootIndexMetadataTests.A_root_index_with_title_description_license_and_extension_keys_is_valid`, `ObsoleteMembersTests.Exactly_the_path_based_members_are_obsolete_each_naming_its_replacement`.

<a id="row-4-1-7"></a>

#### 4.1-7 — Diverges-Undocumented — Major

A producer modifying an existing file MUST keep keys it does not know (any level).
- Cite: `src/OKF4net/BundleConceptWriter.cs:1820-1831`
```csharp
var stamp = new YamlMapping();
stamp.Insert("by", new YamlString(by));
...
replacedAt = mapping.Get("at")?.AsDisplayString();
items[i] = stamp;
```
Also `src/OKF4net/IndexGenerator.cs:478-482`
```csharp
if (current?.Document?.Frontmatter.Get("okf_version") is { } okfVersion)
{
    var rootFrontmatter = new Frontmatter();
    rootFrontmatter.Set("okf_version", okfVersion);
    content = new OkfDocument(rootFrontmatter, body).Serialize();
```
- Evidence: `okf verify ver c --by human:ada` on an entry carrying `x-acme-ticket: T-1, note: reviewed policy` -> both keys deleted, exit 0 (diff of `c.orig.md`); entries of other actors keep theirs. `okf index idx` -> root frontmatter reduced to `okf_version`; `title`, `description`, `license`, `x-acme-owner` deleted silently. `AppendToConceptAtomic` and `fmt` keep nested and top-level keys (probed). `WriteConcept` replaces the document with the caller's frontmatter (read, not probed). `okfgen --update` rebuilds each concept it generates and carries over only `description`/`description_source` (`ConceptGenerator.cs:431-442`, `BundleWriter.cs:101-103`; read, not probed).
- Note: The `verify` loss is undocumented and contradicts the "every other frontmatter key ... preserved" contract in spirit; the index loss is superseded (S8-2 and the `IndexGenerator` comment), and the `okfgen` loss is documented for taken-over files (`producers/README.md:344-352`, `BundleWriter.cs:1236-1258`) under no v0.2 MUST, so also superseded. Closing: merge into the replaced stamp mapping in `UpsertStamp` (behind `okf verify` and `okf_verify`), preserve the whole root mapping in `IndexGenerator` (also reached by `okf_regenerate_indexes` and `okfgen`), and add field carry-over in `producers/`.

- **Closed for `okf verify`** (2026-12-17, lot 5, v0.3 §4.1, §5.2–§5.3). Re-run: `okf verify <P>/history block --by human:alice --at 2026-06-25T00:00:00Z` twice, then the same command with `flow` in place of `block`. The block list keeps every existing byte, including the same actor's earlier event, `x-acme-ticket`, `note` and the incomplete entry. The flow list's whole `verified` value is re-emitted in block form with all existing values, including those keys and the incomplete entry. Quotes and the inline comment on that value are lost. Tests: `BundleConceptWriterTrustTests.Verify_keeps_extension_keys_and_ignored_entries_byte_for_byte`, `RecordVerificationTests.A_cr_only_concept_has_its_flow_stamps_rewritten_with_its_own_line_breaks`. At lot 5 the index and `okfgen` parts were still open.

- **Closed for index regeneration** (2026-12-18, lot 7, v0.3 §4.1, §8.1). Re-run: `okf index <P>/meta` and `okf index <P>/extensions` each write a new listing (exit 0). The complete preceding mapping block matches the input byte for byte, including nested `x-owner`, comments, CRLF and version quotes where present. Tests: `RootIndexMetadataTests.Regenerate_keeps_the_whole_root_frontmatter_byte_for_byte`, `RootIndexMetadataTests.Regenerate_keeps_a_root_without_okf_version`. The `okfgen --update` part was assigned to lot 8.

- **Closed** (2026-12-18, lot 8, v0.3 §4.1). `okfgen generate --update` on the scratch bundle from [4-9](#row-4-9) kept the overview's `x-operator`, `sources[].x-extra`, and `generated.x-editor`, including nested list and mapping values. It kept the root block byte for byte, including `x-root` and the pinned `"0.2"`. Covered in `OkfProducer.Tests` by `CliTests.Update_keeps_unowned_frontmatter_and_check_is_clean_on_repeated_runs` and `CliTests.Update_reads_legacy_description_labels_and_writes_only_namespaced_keys`.

<a id="row-4-1-8"></a>

#### 4.1-8 — Missing — Major

Producers SHOULD name their own keys `x-<producer>-<name>`.
- Cite: `producers/src/OkfProducer.Core/Generation/ConceptGenerator.cs:325-339` and `DescriptionResolver.cs:55`
```csharp
generated.Insert("engines", new YamlSequence([.. engineVersions.Select(v => new YamlString(v))]));
...
builder = builder.Extension("revision", new YamlString(revision));
...
public const string DescriptionSourceKey = "description_source";
```
- Evidence: read, not probed (searched `Extension(`, `.Set("`, `Insert("` in `src/` and `producers/src`). The core library, agents and catalog invent no frontmatter key.
- Note: `okfgen` writes three unprefixed keys: `description_source`, `revision`, `generated.engines`. Renaming needs a read fallback for `description_source` (otherwise `--update` stops preserving hand-written descriptions) and touches `BundleDrift` (`revision` projection), producer tests and any bundle already generated.

- **Closed** (2026-12-18, lot 8, v0.3 §4.1). fresh `okfgen generate --repo <P>/producer-source --out <P>/producer-bundle-final --no-msbuild` (exit 0) emitted `x-okfgen-description-source` on code concepts and `x-okfgen-revision` and `generated.x-okfgen-engines` on the overview. Adding legacy `revision` and `generated.engines` to the overview and running with `--update` replaced those names with the prefixed keys. Covered in `OkfProducer.Tests` by `CliTests.Update_reads_legacy_description_labels_and_writes_only_namespaced_keys` and `CliTests.Update_keeps_unowned_frontmatter_and_check_is_clean_on_repeated_runs`.

<a id="row-4-2-1"></a>

#### 4.2-1 — Diverges-Undocumented — Major

Body is CommonMark plus GFM tables and `[^label]` footnotes.
- Cite: `src/OKF4net.Viewer/Assets/viewer.js:444` (no footnote handling anywhere in the file; vendored marked 15.0.12 has none)
```js
var parsed = new DOMParser().parseFromString(marked.parse(payload.body || ""), "text/html");
```
Core side, `src/OKF4net/Links.cs:580-581`
```csharp
private static readonly System.Text.RegularExpressions.Regex FootnoteReference =
    new(@"\[\^([^\]\s\[]+)\]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
```
- Evidence: `node m.js <repo marked.min.js>` (raw `marked.parse`, without the sanitizer): `[^s1]: Orders policy, section 2` -> literal `<p>Claim.[^s1]</p><p>[^s1]: Orders...</p>`; `[^s1]: [Policy](policy.md) section 2` -> literal with a link; `[^s1]: https://...` or `[^s1]: /policies/rev.md` -> read as a link reference definition: the reference becomes a link with text `^s1` and the definition disappears. GFM table with `\|` renders correctly (`t.js`). Core: `okf parse fn/a.md` does not treat `[^s1]: s1.md` as a link, finds the table-cell link; `okf validate fn` warns on `[^zz]`.
- Note: The scanner follows the dialect, but the viewer renders no footnotes and sometimes turns one into a bogus link that the scanner's rewiring table does not know (the shape used by `bundles/acme_retail` and `bundles/ga4` shows as raw syntax). Closing means footnote support in `viewer.js` (no third-party NuGet issue, but sanitizer allowlist and `tools/viewer-security-check` must cover it).

- **Closed** (2026-12-18, lot 6, v0.3 §4.2, §5.1). Re-run: `okf parse <P>/fn/a3.md` finds the table-cell link and skips the bare `/policy.md` footnote definition as a link. `okf validate <P>/fn --json` reports `CitationMissingSourceId` for `zz` on each page. `okf-render <P>/fn --out <P>/fn-site`, then loading the generated pages in jsdom, gives numbered footnotes and working return anchors for prose, linked prose, bare HTTPS and bare local-path definitions. The escaped table pipe is rendered as `a|b`. Tests: `LinksTests.Footnotes_and_code_never_form_reference_links` `ValidateTests.Footnote_citing_a_source_with_no_matching_id_is_a_warning`, and the JS checks `Footnote_references_and_definitions_render_with_backlinks_and_counter_ids`, `A_footnote_definition_that_looks_like_a_link_reference_definition_is_a_footnote`.

<a id="row-4-2-2"></a>

#### 4.2-2 — Implemented — Major

Producers SHOULD NOT depend on other extensions.
- Cite: `producers/src/OkfProducer.Core/Generation/ConceptGenerator.cs:385`
```csharp
.Body($"# {LiftedBodyText(doc.Title)}\n\nSee {CodeSpan(doc.RelativePath)} in the repository.\n");
```
- Evidence: searched `bundles/` for task lists, strikethrough, `<details>`, `<br>`, `:::`, `$$`, mermaid: no hit. `okfgen` body builders read in part (headings, lists, links, code spans). Read, not probed.
- Note: The viewer also renders task lists, strikethrough and autolinks (consumer tolerance, not a producer dependency).

<a id="row-4-2-3"></a>

#### 4.2-3 — Implemented — Major

No body section is required; `# Schema`, `# Examples`, `# Computation` are conventional.
- Cite: `src/OKF4net/Validate.cs:862-868`
```csharp
private static void CheckConventionalHeadings(Concept concept, List<Diagnostic> diagnostics)
{
    var headings = LinkScanner.ExtractAtxHeadings(concept.Document.Body);
    foreach (var (conventional, words) in ConventionalHeadings)
    {
        if (headings.Any(h => h.Level == 1 && string.Equals(h.Visible, conventional, StringComparison.Ordinal)))
```
- Evidence: `okf validate b1` (empty and sectionless bodies): no section diagnostic.
- Note: The `NonConventionalHeading` warning was justified by v0.2's "SHOULD be used when applicable" (2026-07-31 report, S4.2-2), which v0.3 removed; it is only a warning, so nothing is violated, but its basis is gone. The `# Computation` locator is group F's (10.3).

<a id="row-4-2-4"></a>

#### 4.2-4 — Implemented — Major

Attribute a claim with a footnote labelled with a `sources[].id`; no citations list in the body.
- Cite: `src/OKF4net/Validate.cs:604-612`
```csharp
foreach (var key in LinkScanner.ExtractFootnoteReferences(concept.Document.Body))
{
    if (!sourceIds.Contains(key))
```
- Evidence: `okf validate fn` -> `body cites footnote [^zz] but no sources entry has id "zz"`; a matching `[^s1]` is silent. Searched `# Citations` (any level) in `bundles/`, `samples/`, `src/`, `producers/src`: no body list written or instructed (only the legacy reader, its docs, and the deliberate fixture `tests/fixtures/okf_v02/metrics/legacy.md`); agent tool descriptions mention neither citations nor footnotes.
- Note: `okfgen` writes no citation list (its `LiftedMarkdown` guard refuses lifted text that would create one). The model-facing write tool gives no footnote guidance, which the spec does not require.

### §5 Provenance, trust and lifecycle

<a id="row-5-1"></a>

#### 5-1 — Implemented — Major

All §5 families are optional; a consumer never rejects an unverified concept.
- Cite: `src/OKF4net/Trust.cs:30-35`
```csharp
public static IReadOnlyList<Stamp> ParseVerified(YamlValue? value) => value switch
{
    YamlMapping m => [StampFrom(m)],
    YamlSequence seq => seq.Items.OfType<YamlMapping>().Select(StampFrom).ToList(),
    _ => [],
};
```
- Evidence: `okf validate tier|st --as-of 2026-11-30` gave 0 errors, exit 0, including concepts with no §5 key at all.
- Note: The same rule gates §11 through 5.3-4.

<a id="row-5-2"></a>

#### 5-2 — Diverges-Superseded — Major

Timestamps take exactly two RFC 3339 forms (date-time with offset, or full-date); no other form is valid.
- Cite: `src/OKF4net/Internal/OkfTimestamp.cs:104-106`
```csharp
private static readonly Regex ConformantPattern = new(
    @"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2}([.,][0-9]+)?)?(Z|[+-][0-9]{2}(:[0-9]{2})?)$",
    RegexOptions.Compiled);
```
- Evidence: `okf validate ts --as-of 2026-11-30`. No form warning for no-seconds (`T14:00Z`), comma fraction or `+02` offset, all invalid in RFC 3339. Valid date-only (quoted or native) warns "legacy date-only value"; valid lowercase `t`/`z` and `-00:00` warn "not an ISO-8601 spelling"; a valid leap second is "could not be read". Zoneless, space-separated, `+0200`, unpadded, `06/30/2020 14:00:00Z` and `2020-06-30+02:00` warn but are still turned into an instant and evaluated.
- Note: Superseded: `docs/superpowers/specs/2026-08-31-okf-timestamp-spelling-design.md` section 3 chose ISO 8601 and explicitly not RFC 3339. Closing touches `OkfTimestamp.Classify`, `DiagnosticCode.LegacyDateOnlyTimestamp`, `Lifecycle.StaleAfterIsLegacyDate`, the public `BundleValidator.IsConformantInstant`, `OkfTimestampTests`/`LifecycleTests`/`ValidateTests`, and any golden snapshot whose input has a date-only value (not checked).

- **Closed** (2026-12-11, lot 4, v0.3 §5). Re-run: `okf validate <P>/dates-valid --as-of 2026-11-30 --json` accepts quoted/native full dates, full date-times, lowercase `t`/`z`, `-00:00`, leap seconds, `+23:59` and 20 fractional digits without date-form warnings. `okf validate <P>/dates-invalid --as-of 2026-11-30 --json` warns with each field's invalid-date code for missing seconds, comma fractions, `+02`, no offset, a space, `+0200`, unpadded dates, culture-shaped dates and date-plus-offset without time; it also safely rejects year `0000` and `9999-12-31T23:59:60Z`. Each form was exercised in all six keys, including both usage-window positions. The API probe confirms no instant for the rejected forms and a UTC instant for accepted forms. `okf audit <P>/dates-invalid --as-of 2026-11-30 --json` does not throw. The API probe of `timestamp: 2026-05-28T00:00:00` still reports `LastChangedAt=2026-05-28T00:00:00Z` (Appendix B fallback). Tests: `OkfTimestampTests.Accepts_full_date_as_start_of_day_utc`, `Accepts_date_time_forms`, `Refuses_every_other_spelling`, `Every_timestamp_the_spec_itself_writes_is_conformant`; `ValidateTests.A_date_only_value_draws_no_warning`, `An_unreadable_value_warns_with_the_field_code`; `LifecycleTests.The_legacy_timestamp_key_is_read_as_before`, `An_offsetless_stale_after_warns_and_renders_without_an_instant`.

<a id="row-5-3"></a>

#### 5-3 — Implemented — Major

A date-only value means the start of that day in UTC.
- Cite: `src/OKF4net/Internal/OkfTimestamp.cs:159-162`
```csharp
if (DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
{
    instant = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
    return TimestampForm.LegacyDateOnly;
```
- Evidence: `stale_after: 2026-06-30` is `fresh` with `okf audit bnd --as-of 2026-06-29` and `stale` with `--as-of 2026-06-30` (`--as-of` is midnight UTC).
- Note: Only the "legacy" label is wrong (see 5-2).

<a id="row-5-4"></a>

#### 5-4 — Implemented — Major

Consumers accept quoted and YAML-native timestamps; a native date is the start of that day in UTC.
- Cite: `src/OKF4net/Frontmatter.cs:151`
```csharp
public Lifecycle Lifecycle => OKF4net.Lifecycle.From(_map.Get("status")?.AsDisplayString(), _map.Get("stale_after")?.AsDisplayString());
```
- Evidence: probes `ts/a02..a04` (quoted date, native date, native date-time) and `st/s16` (native date-times inside flow mappings) were all read as instants.

<a id="row-5-5"></a>

#### 5-5 — Implemented — Major

Producers use the date-time form for `generated.at` and `verified[].at`.
- Cite: `src/OKF4net/Internal/OkfTimestamp.cs:116-117`
```csharp
internal static string FormatUtc(DateTime utc) =>
    utc.ToString(EmittedUtcFormat, CultureInfo.InvariantCulture);
```
- Evidence: `okf verify ver a --by human:alice --at 2026-06-25` is refused ("not a UTC timestamp of the form yyyy-MM-ddTHH:mm:ssZ"). Read, not probed: `BundleConceptWriter.cs:2224-2232` (auto-stamp), `OkfContextProvider.cs:839` (memory capture) and `producers/.../GitRevision.cs:234-235` all emit the date-time form.
- Note: `WriteConcept`/`okf_write_concept` and `OkfDocumentBuilder.Extension("generated", ...)` pass a caller's `at` through unchecked.

<a id="row-5-1-1"></a>

#### 5.1-1 — Partial — Major

`sources[].resource` is required: a URL, a bundle path, or a scope descriptor that cannot be followed.
- Cite: `src/OKF4net/OkfDocument.cs:364-367` (the loop header and brace between these lines are elided)
```csharp
var sources = Frontmatter.Sources;
...
    AddIfPresent($"sources[{i}].resource", sources[i].Resource);
```
- Evidence: `okf validate st`: an entry with no `resource` warns "missing required `resource`" (good). The scope descriptor `all queries in BigQuery project X` warns "frontmatter path 'sources[0].resource' ... not found". A single-mapping `sources` warns "sources must be a list of entries" and is dropped (`Provenance.cs:32-35`).
- Note: The scope-descriptor form is treated as a path (6.2-2, group D), and an entry without `resource` stays in `Sources` with `Resource == ""` instead of being ignored (11.2-3/11.2-4, group G).

- **Update** (2026-12-11, lot 4, v0.3 §5.1, §11.2). Re-run: `okf validate <P>/singleton --as-of 2026-11-30 --json` accepts `sources: {id: s1, resource: missing.md}`, checks its path (`FrontmatterPathMissing`) and resolves the `[^s1]` attribution without `SourcesMalformed` or `CitationMissingSourceId`. `okf validate <P>/incomplete --as-of 2026-11-30 --json` warns `SourceMissingResource` and `CitationMissingSourceId` for a source with only `id: s1`; the API probe returns no source. Reader-produced `Source.Resource` is never empty. **Still open after lot 4:** `okf validate <P>/scope --as-of 2026-11-30 --json` still warns `FrontmatterPathMissing` for `all queries in BigQuery project X`; scope-descriptor resolution belongs to lot 6. Tests: `SingleItemListTests.A_single_sources_mapping_is_one_source_with_its_path_checked`, `IncompleteEntryTests.A_source_without_resource_is_ignored_and_warned`.

- **Closed** (2026-12-18, lot 6, v0.3 §5.1, §6.2). Re-run: `okf validate <P>/p3-fields --json` reports `SourceScopeDescriptor` at info severity for `all queries in BigQuery project X`, with no path warning or edge. `okf validate <P>/st --json` still reports `SourceMissingResource` and `CitationMissingSourceId` for the incomplete source, and `FrontmatterPathMissing` for the single mapping's missing artifact. Tests: `PathFieldGraphTests.A_scope_descriptor_in_sources_is_not_resolved_and_informs`, `SingleItemListTests.A_single_sources_mapping_is_one_source_with_its_path_checked`, `IncompleteEntryTests.A_source_without_resource_is_ignored_and_warned`.

<a id="row-5-1-2"></a>

#### 5.1-2 — Implemented — Minor

`id` is optional and should be present when the body cites the source; `title` is optional.
- Cite: `src/OKF4net/Validate.cs:604-606`
```csharp
foreach (var key in LinkScanner.ExtractFootnoteReferences(concept.Document.Body))
{
    if (!sourceIds.Contains(key))
```
- Evidence: read, not probed (existing `ValidateTests` footnote cases cover it).

<a id="row-5-1-3"></a>

#### 5.1-3 — Implemented — Minor

Signals `author`, `usage_count`, `last_modified`; sibling `usage_window`; an entry may carry its own window.
- Cite: `src/OKF4net/Frontmatter.cs:136`
```csharp
public UsageWindow? EffectiveUsageWindow(Source source) => source.UsageWindow ?? this.UsageWindow;
```
- Evidence: probe `st/s16` (the spec's example plus both window positions) loads, and all four window bounds are validated. Parsing into `Source` is read at `Provenance.cs:45-53`.
- Note: The date-only warnings that probe produced belong to 5-2; `OkfDocumentBuilder` has `AddSource` and `SharedUsageWindow`.

<a id="row-5-1-4"></a>

#### 5.1-4 — N/A

Consumers read `usage_count` as liveness/trend, not a score; OKF stores no credibility score.
- Cite: `src/OKF4net/Provenance.cs:51`
```csharp
UsageCount: m.Get("usage_count")?.AsInt(),
```
- Evidence: searched `UsageCount|usage_count` over `src/**/*.cs` outside `Provenance`, `Validate` and the builder: no consumer, so no ranking or score exists. Read, not probed.

<a id="row-5-1-5"></a>

#### 5.1-5 — Missing — Minor

A consumer may read `sources` recursively through in-bundle sources.
- Cite: searched for consumers of `Frontmatter.Sources` / `OkfDocument.Sources()`: only `OkfDocument.cs` (citation fallback, `FrontmatterResources`) and `Validate.cs`. No code resolves a `resource` to a concept and reads its `sources`.
- Evidence: read, not probed.
- Note: MAY only; it would build on the §6.4 path-field edges (group D).

- **Update** (2026-12-17, lot 5, v0.3 §5.1). Recursive reading of in-bundle `sources` is optional and remains open. The §6 path-field edges were added in lot 6, without recursive source traversal (lot 5 design §9).

<a id="row-5-1-6"></a>

#### 5.1-6 — Implemented — Major

The footnote label is the join key to `sources[].id`; attribution never comes from parsing footnote text or positions.
- Cite: `src/OKF4net/Validate.cs:600-603`
```csharp
var sourceIds = fm.Sources
    .Select(s => s.Id)
    .Where(id => !string.IsNullOrEmpty(id))
    .ToHashSet(StringComparer.Ordinal);
```
- Evidence: read, not probed. `LinkScanner.ExtractFootnoteReferences` (`Links.cs:275`) returns labels only and skips definitions.
- Note: No consumer resolves per-claim attribution beyond this validator check (footnote rendering is group B).

<a id="row-5-2-1"></a>

#### 5.2-1 — Partial — Major

`generated.by` is required inside `generated`.
- Cite: `src/OKF4net/Validate.cs:505-507`
```csharp
if (g.By is null)
{
    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "generated is missing required `by`", DiagnosticCode.GeneratedMissingBy, "generated.by"));
```
- Evidence: `tier/t18` warns "generated is missing required `by`"; its `at` is still reported as `lastChangedAt`.
- Note: It warns but does not ignore the entry (`Frontmatter.GeneratedAt` ignores `by`). Whether a by-less `generated` must also stop gating verification currency under 11.2-4 is ambiguous in the spec and needs a ruling together with 5.3-1.

- **Closed** (2026-12-17, lot 5, v0.3 §5.2, §11.2). Re-run: `okf validate <P>/byless --as-of 2026-11-30 --json` emits `GeneratedMissingBy`; `okf audit <P>/byless --type concept --json` keeps `lastChangedAt` at 2026-06-20 and reports the older human event as outdated and the tier as unverified. Under the approved reading, retaining `at` avoids promoting old history. The scratch host probe auto-stamps a new block with `by: okf4net/0.8.1`; `okf validate <P>/host --as-of 2026-11-30 --json` warns only on the existing by-less block for `generated.by`. Tests: `IncompleteEntryTests.A_generated_without_by_keeps_its_date`, `BundleConceptWriterTests.WriteConcept_auto_stamp_records_the_library_version_as_the_actor`.

<a id="row-5-2-2"></a>

#### 5.2-2 — Partial — Major

`generated.at` is the last meaningful content change; trivial edits do not move it.
- Cite: `src/OKF4net/BundleConceptWriter.cs:2224-2232` (lines elided)
```csharp
private void MaybeStampGenerated(YamlMapping map)
{
    if (AutoStampGenerated && !map.ContainsKey("generated"))
    {
        ...
        generated.Insert("at", new YamlString(OkfTimestamp.FormatUtc(UtcNow())));
```
- Evidence: Probed: `okf fmt -w ver/f.md` and `okf verify` leave the `generated.at` value unchanged. Read, not probed: a rewrite that carries the old `generated` keeps the old `at` (test `OkfWriteToolsTests.WriteConcept_keeps_caller_supplied_generated`; `okf_write_concept` tells the model to resend the frontmatter "as is", `OkfBundleTools.cs:135`); `AppendToConceptAtomic` re-uses the stored frontmatter (`BundleConceptWriter.cs:923-925`), so appended content, including memory capture, does not move `at`; okfgen sets `overview`'s `at` to the HEAD commit instant (`ConceptGenerator.cs:157,324`, `GitRevision.cs:162-175`), so any new commit moves it even if the content is unchanged.
- Note: Trivial-edit paths are fine, but meaningful rewrites can keep a stale `at`, which under 5.3 would leave an old human review "current" after an agent rewrite, the exact case §5.3 names. Closing touches `BundleConceptWriter` (write and append), the `okf_write_concept` contract and description, and okfgen's overview stamping.

- **Closed for library writes** (2026-12-17, lot 5, v0.3 §5.2). Re-run: `okf fmt -w <P>/trivial/a.md`, `okf verify <P>/trivial a --by human:alice --at 2026-06-25T00:00:00Z`, `okf index <P>/trivial`, then `okf audit <P>/trivial --type concept --json` leave the concept's `generated.at` at 2026-06-20. The scratch host probe moves a resent `generated.at` to 08:00Z on `WriteConcept` and to 09:00Z on `AppendToConceptAtomic` on 2026-12-17, keeps `generated.by`, and leaves the time at 09:00Z on a `ContentChange.Trivial` append. Tests: `BundleConceptWriterTrustTests.A_meaningful_write_sets_generated_at_to_now_even_when_the_old_generated_is_resent`, `A_trivial_write_never_moves_generated_at`, `Fmt_and_index_regeneration_never_move_generated_at`, `RecordVerificationTests.Generated_is_never_written_or_refreshed`, `FileMemoryStoreProviderTests.Memory_capture_moves_generated_at`. The preview generator still derives the overview's `at` from HEAD (lot 5 design §9). The producer's staging writer passes `ContentChange.Trivial`. A disposable `okfgen generate --repo <P>/producer-source --out <P>/producer-bundle --no-msbuild` followed by the same command with `--check` reports `No drift` (both exit 0). A meaningful write advances `generated.at` by one extra second when a complete review falls within the write's UTC second. Identical writes preserve `generated.at`.

- **Closed** (2026-12-18, lot 8, v0.3 §5.2). `okfgen generate` on the scratch source in [4.1-8](#row-4-1-8) recorded `2026-06-21T00:03:04Z` in the overview, the UTC form of the source commit's committer timestamp `2026-06-21T02:03:04+02:00`. `--update` also used that instant. An uncommitted method appeared as a new concept while the overview's timestamp stayed fixed. The timestamp identifies the committed source and cannot date working-tree edits. Covered by `DeterminismTests.Generated_at_is_the_HEAD_commit_instant_not_the_wall_clock`, `DeterminismTests.HeadCommitInstant_uses_the_committer_date_not_the_author_date_and_normalises_to_UTC` and `CliTests.Update_keeps_unowned_frontmatter_and_check_is_clean_on_repeated_runs` in `OkfProducer.Tests`. See [lot 8 reading R-i](2026-12-18-lot8-readings.md).

<a id="row-5-2-3"></a>

#### 5.2-3 — Implemented — Critical

Only `stale_after` decides freshness; `generated.at` never does.
- Cite: `src/OKF4net/Lifecycle.cs:60`
```csharp
public bool IsStale(DateTimeOffset now) => StaleAfter is { } d && now >= d;
```
- Evidence: `okf audit tier` shows `no-stale-after` for concepts with old `generated.at` or `timestamp`. Read: `okf-site.js:77-79` uses `staleAfterMs` only, and `StalePolicy.cs:32-41` reads `Lifecycle` only.
- Note: `--review-outdated` compares review and change dates but is a separate signal, not freshness.

<a id="row-5-2-4"></a>

#### 5.2-4 — Diverges-Superseded — Critical

`verified[].by` and `at` are both required; consumers ignore an event lacking either.
- Cite: `src/OKF4net/Trust.cs:40-45` (brace lines elided)
```csharp
if (verified.Count == 0)
    return TrustTier.Unverified;
...
return verified.Any(s => s.By is { IsHuman: true }) ? TrustTier.HumanReviewed : TrustTier.MachineConfirmed;
```
- Evidence: `okf audit tier`: `{by: human:alice}` with no `at` gives human-reviewed; `{at}` alone, `verified: {}`, `[{}]` and `{by: null, at: null}` give machine-confirmed. `--json` reports `lastVerifiedAt` from a by-less event (`t03`). `okf validate` warns on a missing `by` but says nothing about a missing `at` (`t02`).
- Note: Superseded: `docs/superpowers/specs/2026-07-27-okf-v0.2-upgrade-design.md:142` records `at` as optional. Critical because it feeds the 5.3-2 gate and 11.2-4; closing touches the public `Trust.DeriveTier`/`ParseVerified`/`Stamp`, `AuditFinding.LastVerifiedAt` (`Audit.cs:378`), the viewer's `retained` filter (`SiteModel.cs:240`) and the validator (no missing-`at` code exists).

- **Closed** (2026-12-17, lot 5, v0.3 §5.2, §11.2). Re-run: `okf validate <P>/incomplete --as-of 2026-11-30 --json` emits `VerifiedMissingBy` and/or `VerifiedMissingAt` for the one-key entries, empty mappings and null-key pair. `okf audit <P>/incomplete --type concept --json` gives all five concepts `unverified`, `lastVerifiedAt: null` and `reviewOutdated: false`. Test: `IncompleteEntryTests.An_event_without_by_or_at_does_not_count`.

<a id="row-5-2-5"></a>

#### 5.2-5 — Diverges-Superseded — Major

The most recent check is the event with the latest `at`.
- Cite: `src/OKF4net.Viewer/SiteModel.cs:249-251`
```csharp
if (set.Count > 0)
{
    var last = set[^1];
```
- Evidence: The core is right: `okf audit --json` gives `lastVerifiedAt` 2026-09-01 for `tier/t15`, whose newest event is listed first. The viewer was read, not probed: for that input its chip would name `human:oldest`, 2026-01-01, "+1".
- Note: Superseded: `docs/superpowers/specs/2026-10-06-okf-viewer-interactive-design.md:1198` chose "the last of the set in document order". Closing touches `SiteModel.BuildHead`, `ViewerPageHead`'s doc contract and the viewer page-model tests.

- **Closed** (2026-12-17, lot 5, v0.3 §5.2). Re-run: `okf audit <P>/latest --type concept --json` reports `lastVerifiedAt: "2026-09-01T00:00:00Z"` with the latest event listed first, and `okf-render <P>/latest --out <P>/latest-site` gives that concept the chip `human-reviewed · newest · 2026-09-01 · +1`. Tests: `MachineOutputTests.lastVerifiedAt_is_the_latest_event`, `PageModelTests.The_page_chip_names_the_event_with_the_latest_at`.

<a id="row-5-2-6"></a>

#### 5.2-6 — Implemented — Major

A bare `{by, at}` mapping is a one-item list.
- Cite: `src/OKF4net/Trust.cs:32`
```csharp
YamlMapping m => [StampFrom(m)],
```
- Evidence: `st/s16` (bare mapping) audits as human-reviewed. `UpsertStamp` normalizes the same shape on write (`BundleConceptWriter.cs:1811-1817`, read).

<a id="row-5-3-1"></a>

#### 5.3-1 — Partial — Major

An event is current when `at >= generated.at` (as instants), or when `generated` is absent.
- Cite: `src/OKF4net/Audit.cs:117`
```csharp
public bool IsReviewOutdated => LastVerifiedAt is { } verified && LastChangedAt is { } changed && changed > verified;
```
- Evidence: `okf audit tier --json`: `t01` and `t12` report `reviewOutdated: true`; the equal-instant, cross-offset case `t08` reports false.
- Note: There is no per-event notion of "current"; the only comparison is this concept-level flag, which also uses the legacy `timestamp` fallback and by-less events, and says false when `at` is unreadable (`t06`). A fix needs rulings for `generated` present without a readable `at` (okfgen writes exactly that on every `code/` concept, `ConceptGenerator.cs:1233-1235`) and for an event with an unreadable `at`.

- **Closed** (2026-12-17, lot 5, v0.3 §5.3). Re-run: `okf audit <P>/tier --type concept --json` counts a cross-offset equal-instant event as current and an earlier event as outdated. With no generation, a readable event is current unless a readable legacy `timestamp` makes it older. An unreadable legacy timestamp is ignored. A non-mapping `generated` allows the legacy fallback, while a mapping with a missing or unreadable `at` makes every event non-current. `okf verify` and `--dry-run` warn about that mapping, a backdated `--at` before `generated.at`, and a future `--at`. Tests: `TrustCurrencyTests.An_event_at_or_after_generated_at_is_current`, `An_event_before_generated_at_is_not_current`, `Generated_without_a_readable_at_makes_no_event_current`, `A_legacy_timestamp_stands_in_for_generated_at`, `An_unreadable_legacy_timestamp_is_ignored`.

<a id="row-5-3-2"></a>

#### 5.3-2 — Diverges-Superseded — Critical

Consumers compute the trust tier only from current events.
- Cite: `src/OKF4net/Frontmatter.cs:145`
```csharp
public TrustTier TrustTier => Trust.DeriveTier(Verified);
```
- Evidence: `okf audit tier`: `t01` (human review dated 06-01, `generated.at` 06-20) is human-reviewed; `t10` (old human, new `process:`) is human-reviewed instead of machine-confirmed; `t06` (`at: "yesterday"`) is human-reviewed. `okf verify --at 2026-01-01`, older than `generated.at`, is recorded with no warning.
- Note: Superseded: design `2026-07-27:143-150`, and README.md:589-593 ("a signal for a reviewer and leaves the trust tier alone"). Every surface inherits the one property: `ConceptAudit`, so CLI audit text/JSON, `okf_audit`, `--trust`, `SiteIndex` and from it the explorer, graph, palette and page chips; `okf_read_concept`'s header (`OkfBundleTools.cs:589`); catalog passages (`OkfBundleKnowledgeSource.cs:174`). Closing changes public `Frontmatter.TrustTier` semantics (probably also `Trust.DeriveTier`'s signature), the viewer verifier/"+N" set, README, the `--review-outdated` wording, tests, and possibly audit snapshots and sample bundles' tiers (not checked).

- **Closed** (2026-12-17, lot 5, v0.3 §5.3). Re-run: `okf audit <P>/tier --type concept --json` gives an old human-only review `unverified` and an old human review plus a current process review `machine-confirmed`. A present but unreadable event `at` is never current, even with both `generated` and `timestamp` absent (ruling B). `okf verify <P>/backdated a --by human:alice --at 2026-06-01T00:00:00Z` records the event and warns on stderr that it predates `generated.at`; `okf audit <P>/backdated --review-outdated --json` then returns it as unverified with `reviewOutdated: true`. Tests: `AuditTests.The_audit_tier_counts_current_events_only`, `TrustCurrencyTests.An_event_with_an_unreadable_at_is_never_current`, `BundleConceptWriterTrustTests.Verify_with_an_at_before_generated_at_warns_and_still_writes`.

<a id="row-5-3-3"></a>

#### 5.3-3 — Diverges-Superseded — Major

No current event is unverified; only non-human current events is machine-confirmed; a current `human:<id>` is human-reviewed.
- Cite: `src/OKF4net/Trust.cs:12-16`
```csharp
/// <summary>No <c>verified</c> entries.</summary>
Unverified,

/// <summary>Verified only by non-<c>human:</c> actors.</summary>
MachineConfirmed,
```
- Evidence: Probed as under 5.3-2 and 5.2-4. The human/non-human split is right (`team:` gives machine-confirmed, `t11`), but a bare `human:` with no id promotes too (`Actor.cs:31-34`, read, although `<id>` is required).
- Note: Same superseded decision as 5.3-2. Separately, `FileMemoryStore.cs:214-221` never passes `TrustTier`, so memory passages always report Unverified (read, not probed).

- **Closed** (2026-12-17, lot 5, v0.3 §5.3, §7). Re-run: `okf audit <P>/tier --type concept --json` gives `unverified` with no current event, `machine-confirmed` for `team:fin`, the current process event and the malformed `human:` actor, and `human-reviewed` for a current `human:alice`. Tests: `TrustCurrencyTests.Tier_is_unverified_machine_or_human_from_current_events_only`, `FileMemoryStoreProviderTests.Memory_passages_report_a_tier_computed_like_the_others`.

<a id="row-5-3-4"></a>

#### 5.3-4 — Implemented — Critical

Consumers do not reject a concept with no trust frontmatter; tiers are advisory.
- Cite: `src/OKF4net/Trust.cs:26-27`
```csharp
public static Stamp? ParseGenerated(YamlValue? value)
    => value is YamlMapping m ? StampFrom(m) : null;
```
- Evidence: Every probe bundle with unverified concepts is "conformant", exit 0. `--trust` is an explicit caller filter; no load, read or write gates on tier (searched `TrustTier` consumers).

<a id="row-5-3-x1"></a>

#### 5.3-X1 — Diverges-Superseded — Major

(Added: missed by the list.) Earlier events stay in the file as history.
- Cite: `src/OKF4net/BundleConceptWriter.cs:1826-1831` (lines elided)
```csharp
if (items[i] is YamlMapping mapping
    && string.Equals(mapping.Get("by")?.AsDisplayString(), by, StringComparison.Ordinal))
{
    ...
    items[i] = stamp;
```
- Evidence: `okf verify ver a --by human:alice --at 2026-06-25T00:00:00Z` printed "(replaces 2026-06-01T00:00:00Z)", and the 06-01 event is gone from the file.
- Note: Superseded: `docs/superpowers/specs/2026-08-28-okf-verify-design.md` section 4.2 ("last stamp per actor, not a log"; also README.md:623). Closing touches `RecordVerifications`, `VerificationRecord.ReplacedAt`, the `replaces` text and `verify` snapshots, the `okf_verify` description, `RecordVerificationTests`, and the growth concern the old design raised.

- **Closed** (2026-12-17, lot 5, v0.3 §5.3). Re-run: `okf verify <P>/history block --by human:alice --at 2026-06-25T00:00:00Z` twice appends two identical events without a `(replaces …)` suffix. The block list keeps the earlier event, extension keys, ignored entries and comments byte for byte. `okf verify <P>/history flow --by human:alice --at 2026-06-25T00:00:00Z` appends one event and re-emits the whole flow `verified` value in block form, retaining every value and losing the quote spellings and inline comment (ruling A). Tests: `BundleConceptWriterTrustTests.Verify_keeps_extension_keys_and_ignored_entries_byte_for_byte`, `RecordVerificationTests.Restamping_with_the_same_value_appends_an_identical_event`, `A_cr_only_concept_has_its_flow_stamps_rewritten_with_its_own_line_breaks`.

<a id="row-5-3-x2"></a>

#### 5.3-X2 — Partial — Minor

(Added.) Consumers MAY show earlier events, for example as "verified before the last change".
- Cite: `src/OKF4net.Agents/OkfBundleTools.cs:901`
```csharp
[Description("Only concepts whose content changed (generated.at) after their latest review (the latest verified[].at). A signal for a reviewer, not a change of trust tier.")] bool? reviewOutdated = null,
```
- Evidence: `--review-outdated` and `reviewOutdated` in `--json` probed (`t01`). Viewer read: no such label.
- Note: Its "not a change of trust tier" wording becomes wrong once 5.3-2 is fixed.

- **Closed** (2026-12-17, lot 5, v0.3 §5.3). Re-run: `okf audit <P>/tier --review-outdated --json` selects the seven concepts with complete verification history and no current event. The old review's readable instant is retained in `lastVerifiedAt`; it is null for unreadable events. The selection omits the concept without a review and the concepts with any current review. Tests: `AuditTests.Review_outdated_means_events_exist_and_none_is_current`, `MachineOutputTests.Audit_json_projects_a_review_outdated_query_completely`.

<a id="row-5-4-1"></a>

#### 5.4-1 — Implemented — Major

`status` is draft, stable or deprecated; absent means stable.
- Cite: `src/OKF4net/Lifecycle.cs:69-72`
```csharp
null => (ConceptStatus.Stable, true),
"draft" => (ConceptStatus.Draft, true),
"stable" => (ConceptStatus.Stable, true),
"deprecated" => (ConceptStatus.Deprecated, true),
```
- Evidence: probes `st/s01-s04`; blank/null `status` audits as stable with no warning (`s08`).

<a id="row-5-4-2"></a>

#### 5.4-2 — Diverges-Superseded — Major

An unknown status is not stable; current-knowledge filters exclude it; consumers should show the raw value.
- Cite: `src/OKF4net/Lifecycle.cs:73`
```csharp
_ => (ConceptStatus.Stable, false),
```
- Evidence: `okf audit st --status stable` lists `archived`, `Deprecated` and `[deprecated]`; `--json` reports each as `"status":"stable"` with no raw value, and counts them as stable. `okf validate` shows the raw value but says "treated as stable". Empty string is also reported as unknown (`s07`, against 11.2-2); `[]` warns "not a scalar".
- Note: Superseded: design `2026-07-27:166` and `:221` (unknown becomes Stable). Read: `okf_read_concept`'s header would say "status: stable" (`OkfBundleTools.cs:591-593`), search marks only deprecated, and the viewer chip correctly shows a raw scalar (`SiteModel.cs:234-238`); `ConceptStatus` is a public three-value enum and `StatusIsKnown` is read only by the validator, so closing touches that API, `AuditQuery.Status`, `StatusCounts`, audit text/JSON snapshots and `okf_audit`.

- **Closed** (2026-12-17, lot 5, v0.3 §5.4, §11.2). Re-run: `okf audit <P>/status --status stable --json` selects only the two empty values. `okf audit <P>/status --status unknown --json` selects `archived`, `Deprecated` and the list, with three unknown in the summary and `statusRaw` retaining the two scalar spellings and giving null for the list. `okf validate <P>/status --as-of 2026-11-30 --json` reports `StatusUnknown` with the exclusion wording for the scalars and `StatusNotScalar` for the list. Tests: `MachineOutputTests.A_status_filter_stable_excludes_unknown`, `Status_unknown_filter_lists_unknown_with_the_raw_value`, `PageHeadTests.An_unknown_status_shows_its_raw_value_in_the_head`.

<a id="row-5-4-3"></a>

#### 5.4-3 — Missing — Minor

`superseded_by` is an optional single path to the replacement, meaningful only with `status: deprecated`.
- Cite: searched `superseded_by|SupersededBy|superseded-by` (case-insensitive) across the whole worktree excluding `bin`, `obj`, `node_modules`, `graphify-out` and `.git`: no match. `Frontmatter.cs:60-68` `KnownKeys` and `OkfDocument.cs:350-376` `FrontmatterResources` do not include it.
- Evidence: `okf validate st` says nothing about a missing (`s11`) or out-of-bundle (`s13`) target; `okf graph st` printed no edge for `s04`.
- Note: It survives as an extension key. Closing means a typed accessor, a `KnownKeys` entry (changes `ExtensionKeys`), a builder setter and a path-field entry (6.2-1/6.4-2, group D).

- **Closed** (2026-12-18, lot 6, v0.3 §5.4, §6.2). Re-run: `okf validate <P>/st --json` reports `SupersededByTargetInvalid` for missing, outside and asset targets and `SupersededByWithoutDeprecated` for the stable source. `okf graph <P>/st` shows `s04 -> s05 (superseded_by)` and the field edge from stable `s14` to `current`. Tests: `PathFieldGraphTests.Superseded_by_is_a_path_field_and_an_edge`, `Superseded_by_without_deprecated_is_ignored_and_warned`, `An_invalid_superseded_by_warns`, `The_builder_sets_a_readable_superseded_by_path`.

<a id="row-5-4-4"></a>

#### 5.4-4 — Missing — Major

Filters to current knowledge should follow `superseded_by` and return the replacement.
- Cite: same search as 5.4-3. The status/current filters found are `AuditQuery.Status` (`Audit.cs:352`) and `StalePolicy` (staleness only).
- Evidence: `okf audit st --status stable` simply omits deprecated concepts. Search, context injection and catalog resolvers were read: no status filter, nothing followed.
- Note: Depends on 5.4-3 and needs cycle and missing-target rules.

- **Closed** (2026-12-18, lot 6, v0.3 §5.4, approved lot 6 design Q4). Re-run: `okf audit <P>/st --status stable --json` returns four stable findings and excludes the seven deprecated concepts. The audit worklist filters by status as designed. The scratch API gives `Bundle.ReplacementOf(s04) = current` through `s05`. Missing, outside, asset and cyclic targets produce no replacement, and the cycle warns in `okf validate <P>/st --json`. The agent read and search text exposes the replacement as pinned by `PathFieldGraphTests.Search_and_read_concept_name_the_replacement_with_a_model_safe_text`. Other tests: `Replacement_chain_is_followed_to_the_first_non_deprecated_concept`, `A_superseded_by_cycle_terminates_with_no_replacement`, `A_chain_stops_at_a_deprecated_concept_without_a_readable_replacement`.

<a id="row-5-5-1"></a>

#### 5.5-1 — Implemented — Critical

`stale_after` is an absolute instant; stale when `now >= stale_after`.
- Cite: `src/OKF4net.Viewer/Assets/okf-site.js:77-79`
```javascript
function isStale(staleAfterMs, nowMs) {
  return typeof staleAfterMs === "number" && nowMs >= staleAfterMs;
}
```
- Evidence: Date boundary probe under 5-3; core `Lifecycle.cs:60` is the same inclusive comparison. JavaScript read, not probed.
- Note: Which spellings count as an instant is 5-2.

<a id="row-5-5-2"></a>

#### 5.5-2 — Implemented — Minor

Stale means "check again", not "false".
- Cite: `src/OKF4net/Validate.cs:652`
```csharp
diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, $"concept is stale (stale_after {lc.StaleAfterRaw})", DiagnosticCode.ConceptStale, "stale_after"));
```
- Evidence: Probed validate and audit wording ("is stale", "needs attention"). Read: `[stale]`, "stale: yes", viewer "stale since D". None calls the content false.

<a id="row-5-5-3"></a>

#### 5.5-3 — N/A

Omit `stale_after` when no review date is known; do not invent one.
- Cite: searched `stale_after` writers in `src/` and `producers/src/`: none sets it.
- Evidence: read, not probed.
- Note: Authoring guidance; no code of ours invents a value.

<a id="row-5-5-4"></a>

#### 5.5-4 — Diverges-Undocumented — Critical

An empty or null `stale_after` is the same as an absent key.
- Cite: `src/OKF4net/Lifecycle.cs:42`
```csharp
public bool StaleAfterMalformed => StaleAfterRaw is not null && StaleAfter is null;
```
- Evidence: `stale_after: ""` warns "stale_after could not be read as a timestamp" (`ts/a21`), and `audit --json` echoes `""`; `null`, blank and `[]` behave as absent. The bundle stays conformant.
- Note: `LifecycleTests.Genuinely_malformed_stale_after_is_still_rejected` pins `""` as malformed, with no recorded reason. Critical because it restates §11.2 rule 1; fix it together with 5.5-5, or `""` would start counting as not-fresh.

- **Closed** (2026-12-11, lot 4, v0.3 §5.5, §11.2 rule 1). Re-run: `okf validate <P>/empty --as-of 2026-11-30 --json` gives no deadline or status diagnostic for `null`, `""` or `[]`; `okf audit <P>/empty --as-of 2026-11-30 --json` reports 3 stable concepts, 0 stale. The API probe confirms `Lifecycle.From(null, null)` for all three and retains the raw keys. Tests: `AbsentValueTests.Empty_stale_after_and_status_are_absent`, `Empty_values_read_as_absent_keys`; `LifecycleTests.Malformed_stale_after_is_rejected_but_empty_is_absent`. A non-empty unreadable deadline remains the separate open row 5.5-5.

<a id="row-5-5-5"></a>

#### 5.5-5 — Diverges-Superseded — Critical

A consumer must not treat an unparseable `stale_after` as fresh, and should show it as malformed.
- Cite: `src/OKF4net/StalePolicy.cs:35-39` (comment lines elided)
```csharp
StaleMode.Strict => !lc.IsStale(now),
...
StaleMode.Tolerate => lc.StaleAfter is not { } d || now < d.AddDays(GraceDays),
```
- Evidence: Probed: `"next quarter"`, a leap second and `2020-13-01` give `no-stale-after`, `stale: false`, are absent from the default stale worklist and from `staleCount`; only `validate` flags them. A list or mapping value (`a24`, `a25`) gets no diagnostic at all and `staleAfter: null`. Read: Strict and Tolerate admit them; attestation reports `Unknown` yet admits, so the outcome can be displayable (`AttestationOrchestrator.cs:501-507,778-796`); `okf_read_concept` and search show no marker; `SiteIndex.cs:49` exports nulls (test `An_absent_or_malformed_stale_after_exports_nulls`), so explorer, graph and chips treat it like absent, and the raw value shows only in the folded frontmatter box.
- Note: Superseded: `StalePolicyTests.cs:71-74` ("the validator owns that diagnostic"), the `ConceptAudit` doc comment (`Audit.cs:295-299`) and `AttestationOrchestrator.cs:780-790`. Closing needs a third freshness state through public `Lifecycle` (including non-scalars), `StalePolicy.Admits`, `AuditFinding`/`Freshness` (new token, audit snapshots), the validator, agents, catalog, attestation gating, and `okf-index.js` plus the viewer JS and its jsdom harness.

- **Closed** (2026-12-17, lot 5, v0.3 §5.5, §11.2). Re-run: `okf validate <P>/freshness --as-of 2026-11-30 --json` emits five `StaleAfterInvalid` warnings, including for the list and mapping. `okf audit <P>/freshness --as-of 2026-11-30` lists all five as `malformed-stale-after`. `okf audit <P>/freshness --as-of 2026-11-30 --stale --json` selects those five with `stale: null` and `unreadableStaleAfter: 5`, plus two true stale findings, including the deadline equal to the evaluation instant and the readable leap second. Tests: `MachineOutputTests.An_unreadable_stale_after_is_listed_by_stale_and_shown_malformed`, `StalePolicyTests.Strict_and_Tolerate_refuse_an_unreadable_deadline_Use_admits_it`, `AttestationOrchestratorTests.Attestation_strict_refuses_an_unreadable_deadline`, `SiteIndexTests.The_index_exports_staleAfterMalformed_for_an_unreadable_deadline`.

### §6 Links and paths

<a id="row-6-1"></a>

#### 6-1 — Diverges-Undocumented — Major

A value with a URI scheme is an absolute URL.
- Cite: `src/OKF4net/FrontmatterResource.cs:73-74`
```
    // scheme := ALPHA *( ALPHA / DIGIT / "+" / "-" / "." ) followed by "://" (RFC 3986 §3.1).
    private static readonly Regex UrlScheme = new(@"^[A-Za-z][A-Za-z0-9+.\-]*://", RegexOptions.Compiled);
```
`src/OKF4net/Links.cs:81-85`
```
        return lower.StartsWith("//", StringComparison.Ordinal) // protocol-relative URL
            || lower.Contains("://", StringComparison.Ordinal)
            || lower.StartsWith("mailto:", StringComparison.Ordinal)
            || lower.StartsWith("tel:", StringComparison.Ordinal)
            || lower.StartsWith("data:", StringComparison.Ordinal);
```
- Evidence: `okf validate <P>\p3-fields`: `mailto:finance@example.com`, `urn:isbn:...`, `doi:10.1000/182` and `bigquery:project.dataset.table` in `sources[].resource` each give "frontmatter path ... escapes the bundle"; `https://` and `file:///etc/passwd` are silent. `okf parse <P>\p2-links\a.md` classifies `urn:`, `ftp:files/x.md` and `doi:` as `[Relative]`. `okf graph <P>\p6-misc`: `[schemeful](urn:a/../x.md)` in `sub/s.md` creates the false edge `sub/s -> sub/x`.
- Note: Path fields recognise only `scheme://`; links add three hard-coded schemes. Other schemes are resolved as paths: on Linux/macOS, where `:` is a legal name character, such a value is looked up as a file (read, not probed). Closing touches `FrontmatterResourceClassifier` and `ConceptLink.Classify` (observable through `LinkKind` in `okf parse` output).

- **Closed** (2026-12-18, lot 6, v0.3 §6 rule 1). Re-run: `okf parse <P>/p2-links/a.md` labels `urn:`, `ftp:` and `doi:` external. `okf validate <P>/p3-fields --json` has no path diagnostic for `mailto:`, `urn:`, `doi:`, `bigquery:`, `https:`, `file:`, `C:/x` or `//example.org/file`. `okf graph <P>/p6-misc` has no scheme-derived edge. Tests: `OkfPathResolverTests.Every_uri_scheme_is_external`, `LinksTests.Protocol_relative_url_is_external`, `External_links_do_not_resolve`.

<a id="row-6-2"></a>

#### 6-2 — Implemented — Major

A value starting with `/` resolves from the bundle root.
- Cite: `src/OKF4net/Providers/ResourceKeyResolver.cs:72-77`
```
        var relative = rawPath.TrimStart('/');
        var segments = new List<string>();
        if (kind == FrontmatterResourceKind.ConceptRelative && conceptKey.Parent is { } parent)
        {
            segments.AddRange(parent.Segments);
        }
```
`src/OKF4net/Links.cs:124-127`
```
        foreach (var comp in t.TrimStart('/').Split('/'))
        {
            AppendSegment(segs, comp);
        }
```
- Evidence: `okf validate <P>\p1-pathbase` resolves `/references/root.md` and `/references/bare-root.sql` from `computations/revenue.md`; `okf graph <P>\p2-links` gives `a -> sub/b` for `/sub/b.md`.
- Note: Edge case: a link starting `//` is classified External, while a path field `//host/share/x.sql` is looked up under the root as `host/share/x.sql` (probed in p3: "not found").

<a id="row-6-3"></a>

#### 6-3 — Diverges-Superseded — Critical

Any other value resolves from the directory of the containing file (links and path fields alike). Supersedes S6.2-1 (`docs/spec-conformance/2026-07-31-okf-spec-gap-report.md:494-543`).
- Cite: `src/OKF4net/FrontmatterResource.cs:92-94`
```
        return IsDotPrefixed(rawPath)
            ? FrontmatterResourceKind.ConceptRelative
            : FrontmatterResourceKind.BundleRelative;
```
- Evidence: `<P>\lib` on `<P>\p4-wrongfile` (declares `okf_version: "0.3"`): `computations/rev.md` with `computation: rev.py` and `attester.resource: check.py`, with same-named files beside it and at the root, resolves both to the ROOT files (`content=print("ROOT")`) and the load survey reports `computation=Pinned rev.py; attester=Pinned check.py`. `computation: only-sibling.py`, which exists only beside the concept, is `Missing`. `okf validate <P>\p1-pathbase` gives "not found" for the bare sibling paths `sibling.sql` and `lib/deeper.sql`.
- Note: The wrong sanctioned code and attester can be pinned, shown by `okf_get_computation` and run, with no diagnostic when both candidates exist (the agent/orchestrator step is read, not probed: `Capture` reads the surveyed keys). Links already follow rule 3 (`Links.cs:141-146`), so only path fields are wrong. Closing touches `FrontmatterResourceClassifier`, `ResourceKeyResolver`, the obsolete `TryResolveResource`, public `FrontmatterResourceKind` docs, the shipped `ConceptRelativeHint` message (`Validate.cs:836`), the tests that pin S6.2-1 and the bundles in the inventory.

- **Closed** (2026-12-18, lot 6, v0.3 §6 rule 3, §6.2). Re-run: `okf validate <P>/p1-0.3 --json` accepts `sibling.sql` and `lib/deeper.sql`. `okf validate <P>/p4-wrongfile --json` issues no computation or attester path warnings. The scratch API captures the sibling computation and attester bytes when root decoys also exist, and captures the sibling-only computation. Tests: `OkfPathResolverTests.A_bare_path_resolves_from_the_folder_of_its_file`, `AttestationOrchestratorTests.A_computation_next_to_its_concept_wins_over_the_same_name_at_the_root`.

<a id="row-6-4"></a>

#### 6-4 — Diverges-Superseded — Critical

[GATE] Consumers MUST resolve both in-bundle forms. Supersedes S6.2-1.
- Cite: `src/OKF4net/Providers/ResourceKeyResolver.cs:33-37`
```
/// Resolves a §6.2 path-valued field lexically on keys (spec §2): no OS path semantics,
/// no percent-decoding, no filesystem access. <c>/x</c> and a bare <c>x</c> resolve from
/// the root (this implementation's reading of §6.2, docs/spec-conformance S6.2-1);
/// <c>./x</c> and <c>../x</c> from the concept's own prefix. A value that resolves to the
/// root itself is <see cref="ResourceKeyOutcome.Root"/> and one ending with <c>/</c> is
```
- Evidence: same probes as 6-2 and 6-3. `/x`, `./x` and `../x` resolve correctly in path fields (`sources[2]`, `[3]`, `[4]` of p1 are silent); the bare relative form does not. Both forms work in links (p2).
- Note: The gate fails only for the bare relative form of path fields, which is the form v0.3 §13.1 lists as a breaking change. The fix is the one under 6-3.

- **Closed** (2026-12-18, lot 6, v0.3 §6 rules 2–3). Re-run: `okf validate <P>/p1-0.3 --json` resolves `/references/root.md`, `./sibling.sql`, `../references/root.md` and bare sibling fields. `okf graph <P>/p2-links` projects concept edges for `/sub/b.md`, `./sub/b.md`, `sub/b.md` and `../a.md`. Tests: `OkfPathResolverTests.A_leading_slash_resolves_from_the_root`, `A_bare_path_resolves_from_the_folder_of_its_file`, `LinksTests.Resolve_absolute_link`, `Resolve_relative_link`.

<a id="row-6-5"></a>

#### 6-5 — Implemented — Critical

[GATE] A value resolving outside the root MUST NOT be read from the local file system.
- Cite: `src/OKF4net/Providers/ResourceKeyResolver.cs:86-90`
```
                case "..":
                    if (segments.Count == 0)
                    {
                        return ResourceKeyOutcome.Unsafe;
                    }
```
`src/OKF4net/Bundle.cs:1359-1360`
```
            case ResourceKeyOutcome.Unsafe:
                return (null, ResourceResolutionStatus.Unsafe);
```
- Evidence: probed p1 (`../../outside.sql`) and p3 (`/files/../../outside.sql`, `C:/Windows/win.ini`, `\files\plain.sql`): "escapes the bundle", so no key is handed to a reader; `file:///etc/passwd` is classed URL; `/files/%2e%2e/...` stays a literal in-root name. Reparse-point refusal is read, not probed. Links are never opened as files (`BuildGraph` only looks ids up in the index).
- Note: The generated static site is the one indirect path: `viewer.js` accepts any scheme-less `src`/`href` (`viewer.js:187-191`) and `SiteModel` rewires only resolved concept links, so `![x](../../../../x.png)`, `/abs/x.png` or `//host/share/x.png` stays as authored and a browser opening the site from `file://` would fetch it from local disk or a UNC host (read, not probed). The viewer process itself reads nothing. Any percent-decoding added for 6-6 must happen per segment, before the `..`, separator and containment checks.

<a id="row-6-6"></a>

#### 6-6 — Diverges-Superseded — Major

Targets are URI references: spaces and reserved characters MUST be percent-encoded (producers), so consumers must decode. Supersedes the "never percent-decoded" rule of `docs/superpowers/specs/2026-10-07-bundle-provider-seam-design.md:334-335`.
- Cite: `src/OKF4net/Providers/BundleKey.cs:15-16`
```
/// A validated, provider-independent object key inside a bundle: <c>/</c>-separated
/// segments, compared ordinally and case-sensitively, never percent-decoded.
```
`src/OKF4net/IndexGenerator.cs:66-67` (link is the raw `key.Name`, line 573)
```
                var suffix = description.Length == 0 ? string.Empty : $" - {description}";
                lines.Add($"* [{title}]({link}){suffix}");
```
- Evidence: p3 (`<P>\p3-fields`, file `files/my file.sql`): `resource: /files/my%20file.sql` and `/files/pl%61in.sql` are "not found", while the unencoded `/files/my file.sql` resolves. `#L10` on a path field is "not found" and `?raw=1` "escapes the bundle". p2: links `sub%2Fb.md`, `sub/%62.md`, `my%20concept.md`, `<my concept.md>` and `sub/b.md?x=1` vanish from `okf graph` (not even listed as broken). `okf index <P>\p5-index` writes `* [Spaced](my notes.md) - d.`, `[my docs](my docs/index.md)`, `(c#.md)` and `(a(1)/index.md)` unencoded; the following `okf validate` says two of these entries "contain no link".
- Note: Consumer side: nothing decodes (links and all path fields, including `computation` and `attester.resource`). Producer side: `IndexGenerator` and okfgen's no-repo-URL `FileResource` fallback (`ConceptGenerator.cs:1927-1928`, read, not probed) emit raw names; okfgen's forge URLs are escaped (`ConceptGenerator.cs:1970-1971`). Decoding belongs at the §6 value layer, not in `BundleKey`; a literal `%20` in an existing file name would change meaning.

- **Closed** (2026-12-18, lot 6, v0.3 §6 Identifiers). Re-run: `okf graph <P>/p2-links` resolves `sub/%62.md`, `my%20concept.md` and `sub/b.md?x=1#h`, and rejects the encoded separator in `sub%2Fb.md`. `okf validate <P>/p3-fields --json` accepts encoded space and letter segments and strips query/fragment suffixes. The malformed UTF-8 and encoded-slash fields are rejected, with `FrontmatterPathUnsafe` and the generic “escapes the bundle” text. `okf index <P>/p5-index` emits `my%20notes.md`, `my%20docs/index.md`, `c%23.md`, `a%281%29/index.md` and `ventes%2520q1.md`. `okf validate <P>/p5-index --json` has no index diagnostics. `okfgen generate --repo <P>/producer-input --out <P>/producer-output-package --no-code` generates `resource: With%20Space/My%20Package.csproj` and the overview link `/packages/probe.package.md`. A raw-space destination in Markdown angle brackets also resolves as accepted input. Tests: `OkfPathResolverTests.Percent_decoding_is_per_segment_before_the_escape_check`, `A_malformed_or_forbidden_segment_never_reaches_the_provider`, `Fragment_and_query_are_not_part_of_the_path`, `Lot6NameTests.The_index_writes_percent_encoded_links_and_they_resolve`.

<a id="row-6-7"></a>

#### 6-7 — Implemented — Major

Paths are case-sensitive.
- Cite: `src/OKF4net/ConceptId.cs:300`
```
            if (!string.Equals(Segments[i], other.Segments[i], StringComparison.Ordinal))
```
`src/OKF4net/Providers/FileSystemBundleProvider.cs:1461-1462`
```
    /// Maps a key to its on-disk path: each segment must match an existing entry's name
    /// <b>exactly</b> (ordinal) — spec §2's correspondence rule — else <see langword="null"/>.
```
- Evidence: probed on NTFS: p3 `/Files/Plain.SQL` and `/files/PLAIN.sql` are "not found" although `files/plain.sql` exists; p2 `[case](Sub/B.md)` is `-x Sub/B`.

<a id="row-6-8"></a>

#### 6-8 — Partial — Minor

Producers SHOULD NOT make two paths differing only by case.
- Cite: `src/OKF4net/Providers/BundleKeyConstraints.cs:30-34`
```
    /// Two siblings must not be equal once folded the way a filesystem upcase table folds.
    /// A portability rule, in no native set: a provider that matches stored names exactly
    /// (<see cref="FileSystemBundleProvider"/> does, on every OS) never opens one name's object
    /// for the other, and on a case-insensitive volume two such names cannot coexist anyway.
    /// It is part of <see cref="BundleKeyConstraintSets.Strict"/>, and a provider whose storage
```
`src/OKF4net/Providers/BundleTreeCheck.cs:58-59`
```
        var folds = validator.Effective.HasFlag(BundleKeyConstraints.CaseInsensitiveCollisions)
            || validator.Effective.HasFlag(BundleKeyConstraints.UnicodeFormCollisions);
```
- Evidence: read, not probed (NTFS cannot hold the twins by default).
- Note: Existing twins give a `KeyNotPortable` warning (`Validate.cs:408-431`), but under the default `Native` policy on a case-sensitive store a write (`okf_write_concept`, `BundleConceptWriter`) can create one; only `Strict` or a provider-declared flag refuses it. okfgen ids are lower-cased slugs, so it should not create twins (read, not probed).

- **Closed** (2026-12-18, lot 6, v0.3 §6 Identifiers). Re-run: `okf validate <P>/case --json` reports the existing `Orders` concept, and `okf verify <P>/case orders --by human:probe --at 2026-12-18T00:00:00Z` rejects the other spelling as an unknown concept (exit 1). The scratch writer calls `BundleConceptWriter.WriteConcept("orders", …)` against existing `Orders.md` and refuses the creation under both `Native` and `Strict`. Only `Orders.md` remains. Test: `Lot6NameTests.A_creation_next_to_a_case_twin_is_refused_whatever_the_policy` also exercises a colliding directory component on a case-sensitive in-memory provider.

<a id="row-6-x1"></a>

#### 6-X1 — Diverges-Undocumented — Major

A value resolving outside the root is external (links: the graph treats it as internal).
- Cite: `src/OKF4net/Links.cs:159-165`
```
            case "..":
                if (segs.Count > 0)
                {
                    segs.RemoveAt(segs.Count - 1);
                }

                return;
```
- Evidence: `okf graph <P>\p6-misc`: `[out](../../../x.md)` in `sub/s.md` gives `sub/s -> x`. p2: `/../sub/b.md` and `../../sub/b.md` from a root concept give `a -> sub/b`.
- Note: Excess `..` is silently clamped at the root, so an external target becomes an in-bundle edge and backlink (graph, `info` counts, viewer, `okf_graph`, index-description check). I found no test or document that states this choice (searched `LinksTests.cs`, README, CHANGELOG, docs/design, docs/spec-conformance). Path fields get this right (6-5).

- **Closed** (2026-12-18, lot 6, v0.3 §6). Re-run: `okf graph <P>/p6-misc` is empty with an existing root `x.md`. `okf graph <P>/p2-links` adds no edge for `/../sub/b.md`, `../../sub/b.md` or `%2e%2e/sub/b.md`. `okf validate <P>/p3-fields --json` reports `FrontmatterPathUnsafe` for the encoded field climb. Tests: `LinksTests.Excess_dotdot_is_outside_not_clamped`, `BundleGraphTests.Rejected_body_paths_never_become_edges_or_trigger_provider_reads`, `OkfPathResolverTests.A_value_escaping_the_root_is_outside_and_never_read`. The static viewer leaves ordinary out-of-bundle anchors at their supplied hrefs, with no generated concept destination.

<a id="row-6-1-1"></a>

#### 6.1-1 — Implemented — Minor

A concept MAY link to concepts with standard Markdown links.
- Cite: `src/OKF4net/Links.cs:54-59`
```
        if (t.StartsWith('/'))
        {
            return LinkKind.Absolute;
        }

        return LinkKind.Relative;
```
- Evidence: p2: `/sub/b.md`, `./sub/b.md`, `sub/b.md#frag`, `../b-top.md` and reference-style links all produce edges.
- Note: Cosmetic: the `LinkKind.Absolute` doc comment (`Links.cs:12`) still says "(§6.1, recommended)"; v0.3 recommends neither form.

<a id="row-6-1-2"></a>

#### 6.1-2 — Diverges-Undocumented — Major

A link refers to a concept only when its target minus `#fragment` resolves to a concept FILE; links to assets, directories and non-concept files are valid but refer to no concept.
- Cite: `src/OKF4net/Links.cs:179-183` (the `.md` suffix is optional)
```
        var last = segs[^1];
        if (last.EndsWith(".md", StringComparison.Ordinal))
        {
            segs[^1] = last[..^3];
        }
```
`src/OKF4net/Bundle.cs:1561` and `1573`
```
                var exists = index.ContainsKey(target);
                resolved.Add(new ResolvedLink(target, exists, link.Text, link.Target));
```
- Evidence: `okf graph <P>\p2-links` and `p6-misc`: extensionless `[noext](sub/b)` and `[ext-less](x)` give concept edges although no such file exists; `README.md` (no frontmatter) gives `a -> README`; `img/logo.png`, `sub` (directory), `sub/index.md` and `log.md` are listed as broken (`-x`, plus `[info] ... does not resolve to a concept`). `sub/` (trailing slash) is correctly ignored.
- Note: Resolution works on concept ids, not files: `x` and `x.md` are the same target, and any dotted non-`.md` name becomes a "missing concept", which the viewer draws as a ghost and `viewer.js:510-515` renders as a broken link with its `href` removed (viewer part read, not probed). Changes would touch `ConceptLink.Resolve`, `BuildGraph`, `ResolvedLink` consumers, `info` counts, `graph` output (goldens `graph.dot`/`info.out` use only `/….md` links) and okfgen, whose body links are all extensionless (see Inventory); the README.md case also depends on 3.2-2 (group A).

- **Update** (2026-12-11, lot 3 review §8, v0.3 §6.1). Existing non-concepts and root/nested `index.md`/`log.md` links are valid but neither broken nor edges/ghosts. Agent details mark them "not a concept"; viewer body anchors are inactive with that title, without broken styling (`NonConceptLinkTests`, executable viewer harness). Missing/unparseable targets stay broken. Lot 6 covers the remaining asset, directory and extensionless cases below.

- **Closed** (2026-12-18, lot 6, v0.3 §6.1). Re-run: `okf graph <P>/p2-links` and `okf graph <P>/p6-misc` show no concept edges for extensionless `sub/b` and `x`, the asset, the directory with either spelling, or the existing README, index and log. `okf validate <P>/p2-links --json` reports exactly one `BrokenLink` info for `missing.md` (exit 0). After `okf-render <P>/p2-links --out <P>/links-site`, the DOM marks only that missing Markdown target broken. Tests: `LinksTests.A_link_without_md_is_not_a_concept_link`, `BundleGraphTests.A_link_to_a_directory_is_valid_not_an_edge`, `A_missing_md_target_is_broken_and_a_ghost`, `NonConceptLinkTests.Existing_non_concepts_are_neither_broken_nor_graph_edges`.

<a id="row-6-1-3"></a>

#### 6.1-3 — Implemented — Minor

A link is an untyped directed relationship; only the directory tree gives parent/child.
- Cite: `src/OKF4net/Bundle.cs:92`
```
public sealed record ResolvedLink(ConceptId Target, bool Exists, string Text, string Raw);
```
- Evidence: p2/p4 `graph` output is directed and untyped; the viewer's tree is built from id segments (`SiteIndex.cs:212-227`, read).

<a id="row-6-1-4"></a>

#### 6.1-4 — Diverges-Undocumented — Major

Only `[text](target)` and reference-style links are links.
- Cite: `src/OKF4net/Links.cs:211-214`
```
    /// <c>[text](dest)</c> — a destination in angle brackets included — and reference
    /// links <c>[text][label]</c>, <c>[label][]</c> and <c>[label]</c> resolved against the
    /// body's link reference definitions, images of either form among them. A reference
    /// link's <see cref="ConceptLink.Target"/> is its definition's destination. A bracket
```
`src/OKF4net/Links.cs:1978`
```
                    found.Add((opener.Image ? opener.Index - 1 : opener.Index, match.End, new ConceptLink(linkText, match.Target, ConceptLink.Classify(match.Target))));
```
- Evidence: `okf graph`/`parse` on p2: `![image](sub/b.md)` is an edge and `![pic](img/logo.png)` is counted as a broken link. `[[sub/b]]`, `<https://...>`, `<sub/b.md>`, raw `<a href>` and a link inside a code span are correctly not counted.
- Note: Only images diverge; every embedded image asset adds a broken link to `info`, `validate` (Info) and the viewer ghosts. The doc comment states the behaviour but gives no reason. `ExtractLinks` and `ConceptLink` are public.

- **Closed** (2026-12-18, lot 6, v0.3 §6.1). Re-run: `okf parse <P>/p2-links/a.md` lists the reference-style link and omits the image destinations, wikilink, autolink, raw `<a>` and code-span link. `okf graph <P>/assets` counts the enclosing link in `[![linked](img/chart.png)](data.csv.md)`. Tests: `LinksTests.An_image_is_not_a_link_but_a_linked_image_is`, `An_image_description_does_not_add_links`, `Reference_style_links_use_the_same_resolution`.

<a id="row-6-1-5"></a>

#### 6.1-5 — Implemented — Major

Consumers MUST accept broken links.
- Cite: `src/OKF4net/Validate.cs:744-748`
```
        // Broken cross-links are permitted (§5.3); report them as info only.
        foreach (var (source, raw) in bundle.BrokenLinks())
        {
            diagnostics.Add(new Diagnostic(
                Severity.Info,
```
- Evidence: `okf validate <P>\p6-misc` with `[broken](gone.md)`: one `[info]`, 0 errors, exit 0.

<a id="row-6-2-1"></a>

#### 6.2-1 — Partial — Major

Path fields `resource`, `sources[].resource`, `computation`, `executor.resource`, `attester.resource`, `superseded_by` resolve per §6.
- Cite: `src/OKF4net/OkfDocument.cs:370-373` (the list ends here; no `superseded_by`)
```
        var contract = Frontmatter.ComputationContract;
        AddIfPresent("computation", contract.ComputationPath);
        AddIfPresent("executor.resource", contract.Executor?.Resource);
        AddIfPresent("attester.resource", contract.Attester?.Resource);
```
- Evidence: `okf validate <P>\p3-fields`: `superseded_by: /does-not-exist.md` yields no diagnostic. `grep superseded_by|SupersededBy` over `src/**/*.cs`: no match.
- Note: Five of the six fields are enumerated and resolved; `superseded_by` is unknown to the code (5.4-3/5.4-4, group C). The base for bare values is wrong (6-3). Adding it touches public `FrontmatterResources()` and `validate` diagnostics.

- **Closed** (2026-12-18, lot 6, v0.3 §6.2, §5.4). Re-run: `okf validate <P>/p3-fields --json` reports `SupersededByTargetInvalid` for `/does-not-exist.md`. The scratch API enumerates `resource`, `sources[0].resource`, `computation`, `executor.resource`, `attester.resource`, then `superseded_by` from one document. Tests: `PathFieldGraphTests.Field_edges_resolve_all_six_fields_in_their_declared_order`, `Superseded_by_is_a_path_field_and_an_edge`.

<a id="row-6-2-2"></a>

#### 6.2-2 — Missing — Minor

A `sources[].resource` scope descriptor is not a path. (Non-implementation is recorded as S6.2-2, same report, lines 545-561.)
- Cite: `src/OKF4net/Validate.cs:713-720`
```
            foreach (var resource in concept.Document.FrontmatterResources())
            {
                if (resource.Kind == FrontmatterResourceKind.Url)
                {
                    continue;
                }

```
- Evidence: p3: `resource: all queries in BigQuery project X` gives "frontmatter path ... not found". Searched `FrontmatterResource.cs`, `OkfDocument.cs`, `Validate.cs` for any descriptor detection: none.
- Note: Warning only, so conformance is unaffected. v0.3 still gives no explicit syntactic test, so S6.2-2's reason stands; its new URI-reference rule (a path never contains a raw space) could support one. A descriptor shaped like `scope:x` currently reports "escapes the bundle" (6-1).

- **Closed** (2026-12-18, lot 6, v0.3 §5.1, §6.2 and lot 6 design Q3). Re-run: `okf validate <P>/p3-fields --json` gives `SourceScopeDescriptor` info and zero path warnings for `all queries in BigQuery project X`; `okf graph <P>/p3-fields` is empty. A raw-space source path is treated the same way, and encoding its space as `%20` resolves the file. Test: `PathFieldGraphTests.A_scope_descriptor_in_sources_is_not_resolved_and_informs`.

<a id="row-6-2-3"></a>

#### 6.2-3 — Diverges-Superseded — Minor

Compat: only if a bare path field does not resolve from its file AND the bundle declares `okf_version` 0.2 or earlier or none, a consumer MAY try the bundle root. Supersedes S6.2-1.
- Cite: `src/OKF4net/FrontmatterResource.cs:80-83`
```
    /// <see cref="FrontmatterResourceKind.ConceptRelative"/> for an explicit
    /// <c>./</c> or <c>../</c> prefix (the only form §6.2 illustrates as
    /// relative), otherwise <see cref="FrontmatterResourceKind.BundleRelative"/>
    /// -- covering both a leading <c>/</c> and the bare form the spec's own
```
- Evidence: p1 gives identical path resolution under `okf_version: "0.3"` and `"0.2"`; p4 (0.3) resolves bare values from the root. `OkfVersion` is not consulted by the resolver (grep of `OkfVersion` in `src/`).
- Note: The root base is applied unconditionally and as the only base, not as a fallback. The fallback covers path fields only, not links, and links have no root fallback here, which matches. `Bundle.OkfVersion` already gives the gate; adopting "file directory first, then root if <=0.2 or none" keeps every bare path in the repository bundles and fixtures resolving (see Inventory: none exists at both places).

- **Closed** (2026-12-18, lot 6, v0.3 §6.2, §12.1). Re-run: `okf validate <P>/p1-{none,0.1,0.2,0.3,bad,0.4} --json` and `okf graph` on the same bundles. The two absent sibling objects fall back to root fields only with no version, `0.1` or `0.2`. A directory at the local object key does not hide the root target. With `0.3`, `0.4` or `bad`, both fields warn `FrontmatterPathMissing`; the same body link is broken under every declaration. Tests: `OkfPathResolverTests.The_root_fallback_applies_to_path_fields_in_a_bundle_declaring_0_2_or_none`, `The_root_fallback_is_off_for_0_3_and_for_an_unreadable_version`, `The_root_fallback_never_applies_to_a_value_with_a_leading_slash_or_when_the_folder_candidate_escapes`, `PathFieldGraphTests.A_directory_named_like_the_target_does_not_hide_the_root_fallback`, `BundleGraphTests.Body_links_do_not_use_the_legacy_field_fallback`. The July decision S6.2-1 was marked superseded in task 1.

<a id="row-6-3-1"></a>

#### 6.3-1 — Implemented — Minor

`references/` is a convention only.
- Cite: `src/OKF4net/Providers/ResourceKeyResolver.cs:94-96` (every ordinary segment is treated alike)
```
                default:
                    segments.Add(segment);
                    continue;
```
- Evidence: read, not probed; searched `Bundle.cs`, `Validate.cs`, `Audit.cs`, `ConceptSearch.cs` for special handling of `references/`: none. Probes p1 and p3 resolve targets inside and outside `references/` alike.

<a id="row-6-4-1"></a>

#### 6.4-1 — Implemented — Major

Bundle graph edge: concept-to-concept link.
- Cite: `src/OKF4net/Bundle.cs:1553-1556`
```
            foreach (var link in scannedLinks?[i] ?? c.Document.Links())
            {
                var target = link.Resolve(c.Id);
                if (target is null)
```
- Evidence: `okf graph` on p2, p4, p6 and repository bundles (acme_retail 15 edges, ga4 9, meridian_transit 10, 0 broken).
- Note: The required edges are present; the extra or lost ones are counted under 6.1-2, 6.1-4, 6-X1 and 6-6.

<a id="row-6-4-2"></a>

#### 6.4-2 — Missing — Major

Bundle graph edge: a path field resolving to a concept, from the containing concept to the target.
- Cite: `src/OKF4net/Bundle.cs:1552-1553` (body links are the only edge source)
```
            // The load scanned each concept's links already (one per concept, in the same order); anything else scans here.
            foreach (var link in scannedLinks?[i] ?? c.Document.Links())
```
`src/OKF4net.Viewer/SiteIndex.cs:83`
```
            foreach (var link in bundle.LinksFrom(ordered[from].Id))
```
- Evidence: `<P>\p4-wrongfile`: `computations/rev2` has `resource: /computations/rev.md` and `computations/rev` has `sources[0].resource: /references/note.md` and `superseded_by: ./rev2.md`. `LinksFrom`/`Backlinks` and `okf graph` show only the body link `rev -> rev2`; `references/note` has no backlinks.
- Note: Every consumer inherits this: `okf graph` text and `--dot`, `info` counts and `--json`, `okf_graph`/`okf_read_concept` backlinks (`OkfBundleTools.cs:2353-2363`), viewer backlinks, explorer, local and global graphs (via `SiteIndex`/`SiteModel.cs:102-111`; consumers read, not probed). Closing needs 6-3 first, changes public `LinksFrom`/`Backlinks`/`ResolvedLink` semantics (or adds an edge kind), `SnapshotMemory` estimates (read, not checked) and viewer outputs; `graph.dot`/`info.out` inputs (`appendix_a`) have only URL path fields.

#### Inventory: what writes or relies on a bare root-relative path

Scan: `<P>\inv` loaded each bundle and listed `FrontmatterResources()` values with no scheme and no leading `/`, testing both bases; text searches over docs, samples, producers and tests. No repository file declares `superseded_by` in any scanned bundle. No scanned bare value exists at BOTH bases.

**Repository bundles (would need `/…` under strict v0.3)**
- `bundles/acme_retail` (no `okf_version`, so the §12.1 fallback applies): 12 values, all resolving from the root only. `computations/gross-margin-period.md` and `computations/revenue-ytd.md` (`sources[0..1].resource`, `executor.resource`, `attester.resource` each); `metrics/gross-margin.md` (sources 0, 1); `metrics/revenue.md` (sources 0); `tables/orders.md` (sources 1). It is a verbatim upstream copy, so the fix is an upstream refresh or the fallback.
- `bundles/meridian_transit` (no `okf_version`; self-authored): 7 values. `computations/capped-fare.md` (sources 0, `attester.resource`); `computations/daily-ridership.md` (sources 0, 1, `attester.resource`); `metrics/capped-fare.md` and `metrics/daily-ridership.md` (sources 0). Driven by `ContainerIntegrationTests`, which is outside CI.
- `bundles/ga4`, `bundles/attestation_containers_demo` (uses leading `/`): none.
- Without the fallback, all four attester values and both acme computations' executor values would stop resolving, so `Capture` would refuse those attestations.

**Samples**: no bare path field authored. `samples/second-brain/bundle` declares `okf_version: "0.2"` and has no path fields. `samples/acme-retail-agent` consumes `acme_retail` and so depends on root resolution or the fallback. `samples/attestation-containers-demo` uses the leading-`/` bundle.

**tests/fixtures inputs (read only)**: `okf_v02_computation` (declares 0.2) has 3 root-only values (`computations/revenue-file.md` `computation`; `computations/revenue.md` `executor.resource` and `attester.resource`) plus `malformed/broken-exec.md` `does-not-exist.md`, missing at both bases. With the fallback they still resolve; the golden line for `does-not-exist.md` in `validate-computation.out` carries no base hint. `appendix_a`, `okf_v02`, `okf_v02_reserved`: none. No fixture change is implied.

**producers/**
- `ConceptGenerator.FileResource` (`ConceptGenerator.cs:1927-1928`): without `--repo-url`/`--rev`, `packages/` and `docs/` concepts get a bare repository-relative `resource`. It names a repository file, not a bundle object, so it normally misses under either base, and it is not percent-encoded.
- Contradicting rationale: `GenerateOptions.cs:35-40` and the comment at `ConceptGenerator.cs:1947-1949` say bare resolves from the bundle root; `producers/README.md:515-521` and the test comment `CodeConceptGeneratorTests.cs:74-75` (also near `CheckTests.cs:567`) say from the concept's directory, which becomes right under v0.3.
- Separate and larger (links, not path fields): `ConceptGenerator.cs:1292` and `:1407` emit `[title](/<concept id>)` with no `.md` for every `## Calls` and `## Contains` link (35 such targets in the producer golden bundle; `okf graph` counts them as edges). Under v0.3 §6.1 these resolve to no concept file (many name a directory), so a conforming consumer sees no code-graph edges. This relies on our 6.1-2 leniency, so tightening the core without fixing okfgen breaks its bundles. `LiftedMarkdown.cs:624` and `:660` also use extensionless sentinel links.
- okfgen's index entries use `.md` file names (golden `index.md` files).

**Docs, code comments and messages that state the root reading**: `src/OKF4net/FrontmatterResource.cs:15-27, 76-84`; `Providers/ResourceKeyResolver.cs:33-37`; `Bundle.cs:1143-1153, 1205-1207`; `Validate.cs:783-836` (line 836 is shipped diagnostic text that tells authors "a bare path resolves from the bundle root ... write ./x", the opposite of v0.3); `bundles/README.md:70-86`; `README.md:1165` (release-table row, history); CHANGELOG (about 2590-2600 and 2904-2945, history); report S6.2-1. Agent tool `[Description]` strings state no path base. I saw no tutorial or website page telling authors to write bare path fields (`docs/tutorials/library-users.md:125` says §6.1 recommends the `/` link form, now outdated).

**Tests that pin the root reading** (code, to change with a fix): `FrontmatterResourceTests.cs` (comments at 29-31, 258-266, 345, 468), `Providers/ResourceKeyResolverTests.cs:22`, `ValidateTests.cs:790-840`, `Attestation/AttestationOrchestratorTests.cs:803, 983-1021`, `Attestation.Containers/ContainerAttestationRuntimeTests.cs:59`. Many other tests author bare `computation:`/`resource:` values inline (regex hits in about 25 test files, including Agents, Viewer, Providers and S3); I did not classify which would change result.

- **Closed** (2026-12-18, lot 6, v0.3 §6.4 and corrected lot 6 design Q2). Re-run: `okf graph <P>/p4-wrongfile --dot` and `okf info <P>/p4-wrongfile --json` give seven links and zero broken links across body and field edges. The scratch API reports two separate body occurrences from `computations/rev` to `rev2`, plus `resource` and `superseded_by` edges to that target. `Backlinks(rev2)` lists `computations/rev` once. The graph also includes `sources[0].resource`, `executor.resource` and the reverse `resource` edge. Tests: `PathFieldGraphTests.Backlinks_include_field_edges_without_duplicates`, `A_path_field_to_a_missing_concept_is_not_a_broken_link`, `MachineOutputTests.Graph_projects_field_edges_and_marks_them_in_text`, `Parse_lists_body_links_only_when_frontmatter_has_a_path_field`.

### §7 Actor convention

<a id="row-7-1"></a>

#### 7-1 — Diverges-Superseded — Major

- **Update** (2026-12-11, lot 4 final review, v0.3 §7). `ActorSchemeCaseVariant`, appended to `DiagnosticCode`, warns for a scheme equal to `human`, `team` or `process` ignoring case but spelled differently, in `generated.by`, `verified[].by` and `sources[].author`. It explains that this is a different, non-human scheme; actors remain well formed and trust is unchanged. Exact `human:ada` draws no actor warning. Test: `ActorTests.Case_variant_schemes_warn_in_all_actor_fields_without_changing_trust` (six case variants and five controls).

Actors are `<producer>/<version>` or `<scheme>:<id>` (id opaque), used by `generated.by`, `verified[].by` and `sources[].author`.
- Cite: `src/OKF4net/Actor.cs:43-49`
```csharp
var slash = raw.IndexOf('/');
if (slash > 0 && slash < raw.Length - 1)
{
    return new Actor(raw, ActorKind.Producer, null, raw[..slash], raw[(slash + 1)..], true);
}
return new Actor(raw, ActorKind.Producer, null, null, null, false);
```
- Evidence: `okf validate actors` warns `verified.by is not a valid §7 actor` for `team:finance-fpa` (also on `generated.by`) and for `svc:abc 123`. `svc:a/b` passes silently, because it is read as producer `svc:a`, version `b`. `sources[].author: "not an actor"` draws no warning.
- Note: Superseded: the three-form v0.2 §7 (`docs/spec/SPEC.md` §7; `2026-07-31-okf-spec-gap-report.md` S7-1; the `ActorKind` doc "the three §7 actor forms"); v0.3 §7 adds the generic scheme form. Closing it touches public `ActorKind`/`Actor` (append members; an id containing `/` must stay opaque), the validator warnings, the `okf verify` gate, and the "exactly three forms" text in `OkfBundleTools.cs:42-46,1073`.

- **Closed** (2026-12-11, lot 4, v0.3 §7). Re-run: `okf validate <P>/actors --as-of 2026-11-30 --json` accepts eight actors in `generated.by`, `verified[].by` and `sources[].author`: `human:ada`, `process:x`, `team:finance-fpa`, `svc:abc 123`, `svc:a/b`, `Human:ada`, `a:b/c`, `x/y:z`, with no actor warnings. The API probe classifies `svc:a/b` as `Other` with opaque id `a/b`, `x/y:z` as producer `x`, and `Human:ada` as non-human; `:x`, `x:` and `a b:c` are malformed, and a 100 000-character id does not throw. `okf validate <P>/bad-author --as-of 2026-11-30 --json` now warns `SourceInvalidAuthor` for `not an actor`. Tests: `ActorTests.Parses_every_scheme_form`, `Malformed_schemes_cannot_fall_back_to_producers`, `A_hundred_thousand_character_actor_is_classified`; `ValidateTests.A_malformed_source_author_is_warned`.

<a id="row-7-2"></a>

#### 7-2 — Partial — Major

The defined schemes are `human:`, `team:` and `process:`.
- Cite: `src/OKF4net/Actor.cs:37-41` (the `human:` branch has the same shape at 31-35; there is no `team:` branch)
```csharp
if (raw.StartsWith("process:", StringComparison.Ordinal))
{
    var id = raw["process:".Length..];
    return new Actor(raw, ActorKind.Process, id.Length == 0 ? null : id, null, null, id.Length > 0);
}
```
- Evidence: `okf verify actors_v bare --by team:finance-fpa` gives `error: --by is not a well-formed §7 actor`, exit 1. `human:ada` and `process:x` are accepted.
- Note: `team:` is unknown to the parser, so a spec-defined actor is diagnosed as invalid and cannot be recorded.

- **Closed** (2026-12-11, lot 4, v0.3 §7). Re-run: `okf verify <P>/verify team --by team:finance-fpa --at 2026-12-11T00:00:00Z` records the review. `okf audit <P>/actors --as-of 2026-11-30 --json` reports 1 human-reviewed and 7 machine-confirmed; only exact `human:` is human, including when compared with `team:`. The API probe confirms `ActorKind.Team`. Tests: `ActorTests.Parses_every_scheme_form`, `TrustTests.Team_and_other_schemes_are_machine_confirmed`; `CliTests.Verify_accepts_any_well_formed_actor`, `RecordVerificationTests.Verify_accepts_any_well_formed_actor`, `OkfVerifyToolTests.Verify_accepts_any_well_formed_actor`.

<a id="row-7-3"></a>

#### 7-3 — Diverges-Superseded — Major

Producers MAY use other schemes; consumers MUST accept them and treat them as non-human.
- Cite: `src/OKF4net/BundleConceptWriter.cs:1079-1082` (same gate at `src/OKF4net.Cli/OkfCli.cs:641-644` and `src/OKF4net.Agents/OkfBundleTools.cs:1100`)
```csharp
if (by is null || !Actor.Parse(by).IsWellFormed)
{
    return Failed($"Error: '{by}' is not a well-formed §7 actor.");
}
```
- Evidence: `okf verify ... --by svc:abc` is refused (exit 1), while `--by team:a/b` is accepted only because of the slash. On reading, nothing is rejected (`validate` exit 0, warnings only), and `audit` counts `svc:`/`team:` verifiers as machine-confirmed. `okf_verify` and `RecordVerifications` were read, not probed.
- Note: The non-human half is met; the writers refuse to record a legal actor. Superseded reading: the three-form v0.2 §7 behind "Strict on input, permissive on read"; touches `okf verify`, `okf_verify`, `RecordVerifications` and their tests and help text.

- **Closed** (2026-12-11, lot 4, v0.3 §7). Re-run: `okf verify <P>/verify svc --by svc:abc --at 2026-12-11T00:00:00Z` and `okf verify <P>/verify slash --by team:a/b --at 2026-12-11T00:00:00Z` both record a review. The actor API and audit probes above confirm that other schemes are accepted and non-human, with a slash inside the opaque id. Tests: `CliTests.Verify_accepts_any_well_formed_actor`, `RecordVerificationTests.Verify_accepts_any_well_formed_actor`, `OkfVerifyToolTests.Verify_accepts_any_well_formed_actor`, `TrustTests.Team_and_other_schemes_are_machine_confirmed`.

<a id="row-7-4"></a>

#### 7-4 — Implemented — Major

Only `human:` gives human-reviewed; producers MUST use `human:` for human content; `team:` in `verified` gives machine-confirmed.
- Cite: `src/OKF4net/Trust.cs:45`
```csharp
return verified.Any(s => s.By is { IsHuman: true }) ? TrustTier.HumanReviewed : TrustTier.MachineConfirmed;
```
- Evidence: `okf audit actors` shows 2 human-reviewed (`human:a/b` and the empty `human:`), 6 machine-confirmed (including `team:` and `Human:ada`) and 1 unverified. `okf verify` without `--by` is refused, so no default actor is invented. The tool auto-stamp is `okf4net/<version>` and okfgen writes `okfgen/<version>` (`ConceptGenerator.cs:53-54`, read).
- Note: Edge case: `human:` with no id still gives human-reviewed on read (`IsHuman` ignores well-formedness), which raises the tier on a malformed value. Current-event filtering is 5.3-2 (group C).

### §8 Index files

<a id="row-8-1"></a>

#### 8-1 — Implemented — Minor

`index.md` MAY be in any directory.
- Cite: `src/OKF4net/Bundle.cs:382-383`
```csharp
case IndexFilename:
    indexKeys.Add(key);
```
- Evidence: probes `meta` and `s/sub`: root and nested indexes are both loaded, generated and validated.

<a id="row-8-2"></a>

#### 8-2 — Partial — Minor

A subdirectory index has no frontmatter; a root index MAY have it.
- Cite: `src/OKF4net/Validate.cs:1022-1025` (the error follows at 1029-1037)
```csharp
if (doc.Frontmatter.IsEmpty)
{
    return;
}
```
- Evidence: `sub/index.md` with `okf_version` is an Error (exit 1). With an empty `---\n---` block or a comment-only block it is conformant with no diagnostic. Root frontmatter limits are 8.1-1.
- Note: Only the empty-block edge is unmet. Regeneration strips non-root frontmatter, which agrees with the rule.

- **Closed** (2026-12-18, lot 7, v0.3 §8). Re-run: `okf validate <P>/nested --json` gives one `IndexHasFrontmatter` error for `sub/index.md` with a `{}` block (exit 1). The root block in `<P>/meta` is accepted. Tests: `RootIndexMetadataTests.A_subdirectory_index_with_an_empty_mapping_block_is_flagged`, `IndexTests.Regenerate_still_strips_stray_frontmatter_from_non_root_index`.

<a id="row-8-3"></a>

#### 8-3 — Partial — Major

The index body is sections with headings grouping `* [Title](url) - description` entries; subdirectory entries are shown as `subdir/`.
- Cite: `src/OKF4net/IndexGenerator.cs:63-68`
```csharp
var lines = new List<string> { $"# {typ}", string.Empty };
foreach (var (title, link, description) in sorted)
{
    var suffix = description.Length == 0 ? string.Empty : $" - {description}";
    lines.Add($"* [{title}]({link}){suffix}");
}
```
- Evidence: `okf index sp` writes `* [Rev [net] (x)](my concept.md) - line one` followed by a raw `# line two` line (a multi-line description becomes a heading), and `(my dir/index.md)` and `(c (1).md)` unencoded. `okf validate` then warns "contains no link" on the generator's own entries. A hand-written index of prose plus a table, with no heading, is conformant with no diagnostic; a link-less list item is only a Warning.
- Note: Normal names give the right shape (subdirectories link `name/index.md`, a valid form of the `subdir/` example). Encoding and line folding are missing, and the body shape is not validated (see 11.1-2, group G); changing output for ordinary names would touch the `index-input` snapshots, encoding only special names need not.

- **Closed under the Q1 severity reading** (2026-12-18, lot 7, v0.3 §8). Index generation folds titles and descriptions to one line. Titles escape backslashes, brackets, backticks, `<`, and `&` before a character reference. Destinations use percent encoding. Validation warns when an entry is outside a section, including a non-link entry before the first heading. Tests include `RootIndexMetadataTests.Generated_index_entries_treat_titles_and_descriptions_as_literal_text`, `ValidateTests.A_non_link_index_entry_before_the_first_section_warns_for_both_problems` and `GoldenParityTests.Index_generation_matches_golden`.
- **Update** (2026-12-18, lot 8, v0.3 §8). `okf index <P>/noroot` escaped the link label but kept `[extra](https://example.test)` as Markdown on the same line in the folded description. See [lot 8 reading R-k](2026-12-18-lot8-readings.md).

<a id="row-8-4"></a>

#### 8-4 — Implemented — Major

Entries SHOULD include the linked concept's description.
- Cite: `src/OKF4net/IndexGenerator.cs:573`
```csharp
return new IndexEntry(doc.Frontmatter.Type ?? string.Empty, doc.Frontmatter.Title ?? stem, key.Name, doc.Frontmatter.Description ?? string.Empty);
```
- Evidence: `okf index meta2` writes `* [A](a.md) - Alpha.`. `validate body` warns `index entry for "a.md" omits the linked concept's description (§8)` (a presence check only).
- Note: The multi-line description defect is under 8-3.

<a id="row-8-5"></a>

#### 8-5 — Implemented — Minor

Producers MAY generate `index.md`; consumers MAY synthesise a missing one.
- Cite: `src/OKF4net.Agents/OkfBundleTools.cs:728-731`
```csharp
catch (FileNotFoundException)
{
    return BuildLevelListing(bundle, segments, relPath);
}
```
- Evidence: generation probed with `okf index`; the synthesis in `okf_browse` was read, not probed.
- Note: The 2026-07-31 report's S8-5 "Missing" is out of date.

<a id="row-8-1-1"></a>

#### 8.1-1 — Diverges-Superseded — Critical

Root frontmatter has the optional keys `okf_version` (quoted string), `title`, `description`, `license`.
- Cite: `src/OKF4net/Validate.cs:1041-1049`
```csharp
var onlyVersion = doc.Frontmatter.AsMapping().Keys.All(k => k == "okf_version");
if (!onlyVersion)
{
    diagnostics.Add(new Diagnostic(
        Severity.Error,
        path,
```
- Evidence: a root index with only `title:`, `description:` or `license:`, or the spec's four-key example (`meta`), gives `[error] root index.md frontmatter must declare only `okf_version` (§12)`, exit 1. Unquoted `okf_version: 0.10` is reported by `info` as `0.1`; `0.20` is read as `0.2` and taken as supported, with no warning; `[0.3]` reads as no version, silently.
- Note: Superseded: the 2026-07-31 §11 fix (`tests/fixtures/README.md`, "§11 conformance fix for malformed reserved files") and report row S8-2. Closing it is a semantic change needing arbitration: `golden/validate-reserved.out` pins this error, as do `MachineOutputTests.cs:110`, `ValidateTests.cs:368` and public `DiagnosticCode.RootIndexExtraFrontmatter`; there is also no API for `title`/`description`/`license` (only `Bundle.OkfVersion`; the viewer names a bundle from its folder, `SiteModel.cs:404-408`).

- **Closed** (2026-12-18, lot 7, v0.3 §8.1). Re-run: `okf info <P>/meta` and `okf info <P>/meta --json` show version `0.3`, title `Retail`, description `Scope` and license `COPYING.txt`. The API returns the same fields on `Bundle.Metadata`. `okf validate <P>/shape --json` gives `BundleMetadataNotText` for a version list and a description map, and `ScalarNotText` for numeric title and boolean license. Both `<P>/shape` and `<P>/meta` exit 0. `<P>/meta` still warns `UnsupportedOkfVersion`. Tests: `RootIndexMetadataTests.Info_shows_metadata_when_present`, `RootIndexMetadataTests.Bundle_Metadata_exposes_title_description_license_extensions`, `RootIndexMetadataTests.A_root_metadata_value_of_the_wrong_shape_warns`.

<a id="row-8-1-2"></a>

#### 8.1-2 — Diverges-Superseded — Critical

Extension keys are permitted in root frontmatter; they apply to the bundle, not to its concepts.
- Cite: `src/OKF4net/Validate.cs:1027-1028` and `:1041`
```csharp
// Frontmatter is only permitted in the bundle-root index.md, and only
// to declare `okf_version` (§12).
// [line 1041]
var onlyVersion = doc.Frontmatter.AsMapping().Keys.All(k => k == "okf_version");
```
- Evidence: a root index with only `x-a-b: 1` gives the same Error, exit 1; `okf index` then deletes the key.
- Note: Same superseded decision as 8.1-1, and it also breaks 11.2-9. The "not inherited by concepts" half holds (nothing propagates root keys; read).

- **Closed** (2026-12-18, lot 7, v0.3 §8.1). Re-run: `okf validate <P>/extensions --json` accepts a root containing only `x-owner: {name: Acme}` (0 diagnostics, exit 0). `okf index <P>/extensions` preserves the block, `okf info <P>/meta --json` shows `x-owner` as YAML text in `extensions`, and `okf parse <P>/meta/a.md` shows only the concept's own extension `x-note`. Tests: `RootIndexMetadataTests.Bundle_Metadata_exposes_title_description_license_extensions`, `RootIndexMetadataTests.Regenerate_keeps_a_root_without_okf_version`.

<a id="row-8-1-3"></a>

#### 8.1-3 — Diverges-Superseded — Major

A producer that regenerates `index.md` MUST keep the existing frontmatter of the bundle-root index.
- Cite: `src/OKF4net/IndexGenerator.cs:478-483`
```csharp
if (current?.Document?.Frontmatter.Get("okf_version") is { } okfVersion)
{
    var rootFrontmatter = new Frontmatter();
    rootFrontmatter.Set("okf_version", okfVersion);
    content = new OkfDocument(rootFrontmatter, body).Serialize();
}
```
- Evidence: `okf index meta2` drops `title`, `description`, `license`, `x-acme-owner` and its comment. A root index with no `okf_version` loses its whole block. Unquoted `0.10` is rewritten as `0.1`; quoted values stay quoted. Separately (no documented reason): a root index with a UTF-8 BOM loses everything, `okf_version` included, while `validate` had called it conformant with no diagnostic.
- Note: Superseded: the code comment "ONLY the okf_version key is sanctioned (§8)" (`IndexGenerator.cs:472-477`), pinned by `IndexTests.Regenerate_strips_extra_keys_from_root_index_keeping_only_okf_version` and `...Regenerate_drops_all_root_index_frontmatter_when_okf_version_absent`. The same function serves `okf index`, `okf_regenerate_indexes` (`OkfBundleTools.cs:1361`) and okfgen (`producers/.../BundleWriter.cs:314`), both read; the `index-input` snapshots carry no frontmatter.

- **Closed** (2026-12-18, lot 7, v0.3 §8.1). Regeneration retains the complete frontmatter, including roots without a version. A root without parsed frontmatter stays byte-identical when its first non-blank line begins with `---`, including after a BOM or when the line has trailing text. The CLI reports the fence problem. Tests: `RootIndexMetadataTests.Regenerate_keeps_the_whole_root_frontmatter_byte_for_byte`, `RootIndexMetadataTests.A_demoted_frontmatter_block_with_any_key_is_not_turned_into_body`.

<a id="row-8-1-4"></a>

#### 8.1-4 — Missing — Major

Producers SHOULD put a root `index.md` with `okf_version` in each bundle.
- Cite: searched `okf_version|OkfVersion|OkfSpec.` in `src/` and `producers/`. The only write is the carry-over of an existing value (`IndexGenerator.cs:478-483`, quoted in 8.1-3); `producers/` has no `okf_version` at all.
- Evidence: `okf index noroot` writes a root index with no frontmatter. The root indexes of the four bundles in `bundles/` shown by `head` (`acme_retail`, `ga4`, `meridian_transit`, `attestation_containers_demo`) start with no frontmatter.
- Note: `IndexGenerator`, and so okfgen and the agent tool, never adds a version, which also leaves their bundles invisible to `okf-mcp` discovery. Adding one to a bundle that has no root frontmatter would change the `index-input/index.md` snapshot and self-authored bundles; okfgen needs a 0.3 value.

- **Closed** (2026-12-18, lot 8, v0.3 §8.1, §12.1). fresh `okfgen generate` in [4.1-8](#row-4-1-8) wrote `okf_version: "0.3"` to the new root. `okf index <P>/noroot` wrote a listing without frontmatter. Repeating `okf index` on roots declaring `"0.2"`, `"0.3"` and `"9.9"` kept each version and the surrounding metadata bytes. Only `"0.2"` kept the bare source path's root retry, and only `"9.9"` warned `UnsupportedOkfVersion`. The library writes a version into a missing or frontmatter-free root only when explicitly requested with `IndexOptions.OkfVersionWhenAbsent`. Covered by `IndexGeneratorProviderTests.Regenerate_never_invents_a_version`, `The_opt_in_writes_the_version_only_when_the_root_has_no_frontmatter`, `The_opt_in_keeps_an_existing_root_untouched`, and the producer's `CliTests.A_new_bundle_declares_0_3_in_the_root_index_only`. See [lot 8 reading R-j](2026-12-18-lot8-readings.md).

<a id="row-8-1-5"></a>

#### 8.1-5 — Missing — Minor

`license` is an SPDX expression or a §6.2 path to a license file in the bundle.
- Cite: searched `license` (case-insensitive) in `src/**/*.cs`; apart from SPDX headers, no code reads a bundle `license`. `OkfDocument.FrontmatterResources()` covers concept fields only, and the validator calls it per concept only (`Validate.cs:713`).
- Evidence: the only observable behaviour is that `license: CC-BY-4.0` is rejected (8.1-1).
- Note: There is no accessor, resolution or check for the path form.

- **Closed** (2026-12-18, lot 7, v0.3 §8.1, §6.2). Re-run: `okf validate <P>/meta --json` accepts the in-bundle `COPYING.txt`. `okf validate <P>/spdx --json` accepts `(MIT OR CC-BY-4.0) AND LicenseRef-Custom`. The same command on `<P>/badlicense` (`MIT AND`) and `<P>/outside` (`../COPYING.txt`) warns `InvalidBundleLicense`. All four exit 0. The SPDX check covers syntax. Test: `RootIndexMetadataTests.License_is_a_path_or_an_spdx_expression_or_warned`.

### §9 Log files

<a id="row-9-1"></a>

#### 9-1 — Implemented — Minor

`log.md` MAY be at any level.
- Cite: `src/OKF4net/Validate.cs:978-983`
```csharp
foreach (var key in bundle.LogKeys)
{
    var first = diagnostics.Count;
    await ValidateLogAsync(bundle, key, diagnostics, ct).ConfigureAwait(false);
    StampKey(diagnostics, first, key);
}
```
- Evidence: a nested `lg/sub/log.md` loads and validates.
- Note: `AppendLog` writes the root log only, which a MAY allows.

<a id="row-9-2"></a>

#### 9-2 — Partial — Major

The log is a flat list of entries grouped by date, newest first.
- Cite: `src/OKF4net/BundleConceptWriter.cs:1580-1584`
```csharp
else
{
    // New LogDay at the head: days are newest-first (§9).
    days.Insert(0, new LogDay(day, [entry]));
}
```
- Evidence: oldest-first order, duplicate date groups, and entries with no date group are each conformant with no diagnostic. `writer.ps1`: `AppendLog(..., 2026-05-01)` on a log headed by 2026-05-22 puts 05-01 first.
- Note: Order and grouping are never checked (the verdict effect belongs to 11.1-2, group G). A new day goes to the head whatever its date; this matters for the public `date` argument or a future-dated log.

- **Closed under the Q1 severity reading** (2026-12-18, lot 7, v0.3 §9). Re-run: `okf validate <P>/log-warnings --json` produces `LogEntryOutsideDay`, `LogDayOutOfOrder` and `LogDateDuplicate` (0 errors, exit 0). The API probe inserts May 1 after the existing May 22 group and inserts a second May 22 entry at that group's end. Tests: `ValidateTests.Out_of_order_duplicate_and_ungrouped_entries_warn`, `BundleConceptWriterLogTests.A_new_day_is_inserted_at_its_date_position`, `BundleConceptWriterLogTests.A_same_day_entry_is_added_after_the_last_line_of_that_day`.

<a id="row-9-3"></a>

#### 9-3 — Diverges-Undocumented — Critical

Date headings MUST be `YYYY-MM-DD`.
- Cite: `src/OKF4net/ChangeLog.cs:78-79` and `:86`
```csharp
var t = line.TrimEnd().TrimStart();
if (t.StartsWith("## ", StringComparison.Ordinal))
// [line 86]
currentDate = t.Substring(3).Trim();
```
- Evidence: a valid log containing `## Setup` inside a fenced block, or as 4-space indented code, gives `[error] log date heading is not ISO-8601 ... "Setup"`, exit 1. Conversely `## 2026-02-30` passes, as do `# 2026/01/01`, `### 22 May 2026`, `##<TAB>2026/05/22` and a setext date `22/05/2026`.
- Note: A bad `## ` date is correctly an Error (the 2026-07-31 report's "Partial, Warning" row is out of date), but the line scan rejects conformant bundles because it ignores fences and code. The calendar gap is stated in the `IsIsoDate` doc (`ChangeLog.cs:230-234`) without a reason; a fix touches `ChangeLog.Parse`, which the writer and `okf_changes_since` share.

- **Closed** (2026-12-18, lot 7, v0.3 §9). Re-run: `okf validate <P>/log-hidden --json` accepts a closed ATX date heading and ignores apparent headings in fenced and indented code, an HTML comment and an HTML block (0 diagnostics, exit 0). `okf validate <P>/log-dates --json` gives three `LogDateInvalid` errors for `2026-02-30`, a tab after `##` followed by `2026/05/22`, and an impossible setext date (exit 1). Only top-level level-two headings open days. Year `0000` is valid and follows the Gregorian leap-year rule. Tests: `ChangeLogTests.IsIsoDate_is_calendar_aware`, `ChangeLogTests.A_heading_in_a_code_block_or_comment_is_not_a_day`, `ChangeLogTests.A_setext_date_heading_is_a_day`, `ValidateTests.Invalid_log_date_heading_is_an_error`.

<a id="row-9-4"></a>

#### 9-4 — Partial — Major

Entries are prose; the leading bold word is only a convention.
- Cite: `src/OKF4net/ChangeLog.cs:98-102`
```csharp
var body = BulletBody(t);
if (body != null && currentDate != null)
{
    currentEntries!.Add(ParseEntry(body));
}
```
- Evidence: `writer.ps1`: after `AppendLog`, the intro paragraph, the non-bullet prose entry under 2026-05-22 and a bullet's wrapped continuation line are all deleted from `log.md`. Validation accepts them, and no bold word is required.
- Note: Only the first line of a `*`/`-` bullet is read, so `okf_changes_since` misses the rest (read) and an append destroys it. The `AppendLog` doc says "non-conforming prose ... [is] not preserved" (`BundleConceptWriter.cs:1486-1488`), which does not justify dropping wrapped or prose entries.

- **Closed** (2026-12-18, lot 7, v0.3 §9). `AppendLog` inserts text within its date section, stopping at the next top-level heading of any level, and preserves the existing source and its line endings. A blank line separates the new bullet from a setext heading when needed. The writer parses the candidate and commits only if the new entry is last in its day and every prior day and entry survives. It returns an error for insertions hidden by an unclosed code fence, HTML comment or preformatted block. `ChangeLog.ToMarkdown` indents continuation lines so they round-trip as one entry. Tests: `BundleConceptWriterLogTests` and `ChangeLogTests.Rendered_parse_output_round_trips_the_entry_model`.

<a id="row-9-5"></a>

#### 9-5 — Diverges-Superseded — Critical

`log.md` has no frontmatter.
- Cite: `src/OKF4net/ChangeLog.cs:66` (doc at 57-65), used by `Validate.cs:1083`
```csharp
public static ChangeLog Parse(string text) => ParseFrom(text, FrontmatterBlockLength(text, out _));
```
- Evidence: a root `log.md` with `type: Log` frontmatter, a nested one with list frontmatter, bad-YAML frontmatter and an unterminated fence are all conformant with no diagnostic. `writer.ps1` shows `AppendLog` writing the block back.
- Note: Superseded: CHANGELOG #258 and the `ChangeLog.Parse`/`AppendLog` docs (v0.2 §9 said nothing on this); the bundle is non-conformant under v0.3 §9 with §11.1 condition 2. `bundles/acme_retail/log.md` and `bundles/meridian_transit/log.md` carry such a block and today validate conformant; also affects `ChangeLogTests.Parse_skips_a_leading_frontmatter_block` (skipping on read and keeping bytes on append can stay; the diagnostic is what is missing).

- **Closed** (2026-12-18, lot 7, v0.3 §9, §11.1). Validation reports `LogHasFrontmatter` for every leading block delimited by exact `---` lines, including a mapping, an empty block, comments, a list, a scalar or invalid YAML. Readers skip mappings and retain Markdown recovery when the contents do not parse as a mapping. A lone opening thematic break leaves the date headings visible without a frontmatter diagnostic. Append preserves the original text. Tests include `ValidateTests.A_log_with_frontmatter_is_an_error_and_the_block_is_ignored`, `ValidateTests.A_log_with_a_non_mapping_envelope_is_an_error_even_when_its_body_is_readable` and `BundleConceptWriterLogTests.A_log_frontmatter_survives_a_retried_append`.

### §10 Attested computations

<a id="row-10-1-1"></a>

#### 10.1-1 — Implemented — Minor

A sanctioned computation is a standalone concept of type `Attested Computation`; users of the value link to it.
- Cite: `src/OKF4net/Frontmatter.cs:153-155`
```
    /// <summary><c>true</c> if <see cref="Type"/> is exactly <c>"Attested Computation"</c> (§10, ordinal comparison).</summary>
    public bool IsAttestedComputation =>
        string.Equals(Type, "Attested Computation", StringComparison.Ordinal);
```
- Evidence: probe O runs concepts recognised by this type; linking to them uses ordinary §6 links (read, not probed).

<a id="row-10-2-1"></a>

#### 10.2-1 — Implemented — Major

`runtime` is REQUIRED for this type.
- Cite: `src/OKF4net.Attestation/AttestationOrchestrator.cs:419-421` (also `src/OKF4net/Validate.cs:672-674`, a Warning)
```
        if (string.IsNullOrEmpty(contract.Runtime) || !_runtimes.TryGet(contract.Runtime, out var runtime) || runtime is null)
        {
            return Fail($"no runtime configured for '{contract.Runtime}'");
        }
```
- Evidence: probe O: `no-runtime`, `empty-runtime` and `list-runtime` give `displayable=False`, `no runtime configured for ''`, and no stage runs. `okf validate` warns `attested computation missing required 'runtime'` for `no-runtime`, exit 0.
- Note: A Warning is the right severity because v0.3 §11.1 does not include this key. The 2026-07-31 report's S10.2-1 `Partial` no longer needs to apply.

<a id="row-10-2-2"></a>

#### 10.2-2 — Partial — Major

`parameters`: optional list of `{name,type,required}`; `name` and `type` REQUIRED; `required` defaults to false.
- Cite: `src/OKF4net/AttestedComputation.cs:60-63` and `:73-76`
```
        if (value is not YamlSequence seq)
        {
            return [];
        }
            var name = m.Get("name")?.AsDisplayString() ?? "";
            var required = m.Get("required")?.AsBool() ?? false;
```
- Evidence: probe O: `params-noreq` runs, so the default is false. `params-single` (`parameters: {name: year, type: integer, required: true}`) is `displayable=True` with no `year`, so the required parameter is silently dropped. `params-noname` is blocked with `missing required parameter ''`, `params-notype` is still enforced, and quoted `required: "true"` reads as false; validate warns only on the missing name.
- Note: The single-mapping and keyless-entry behaviours conflict with 11.2-3 and 11.2-4 (group G owns them). `AllowlistParameterBinder` type-checks only integer/number/boolean/string/date; `timestamp` and runtime-specific types pass unchecked (`src/OKF4net.Attestation.Containers/Internal/DeclaredParameterFilter.cs:52-61`, read, not probed). Closing this touches `ParseParameters` and the validator (a new diagnostic is a public enum member).

- **Update** (2026-12-11, lot 4, v0.3 §10.2, §11.2). Re-run of probe O via the scratch API: `params-noreq` executes and is displayable; `params-single` is refused for missing `year`; `params-noname`, `params-notype` and a non-mapping parameter are omitted from `Parameters`, set `HasIgnoredParameters=true`, and are refused by `Capture` before execution. Quoted `required: "true"` and `"false"` both mean required, so no run occurs without `year`. `okf validate <P>/O --json` warns `ComputationParameterMissingName`, `ComputationParameterMissingType` and `ComputationParameterRequiredNotBoolean` as appropriate. **Still open for lot 7:** the container binder's `timestamp` type check; the fake runtime probe does not test it. Tests: `SingleItemListTests.A_single_parameter_mapping_is_one_parameter`, `IncompleteEntryTests.A_parameter_without_name_or_type_is_ignored_and_warned`, `A_computation_with_an_ignored_parameter_is_not_run`, `A_required_that_is_not_a_boolean_means_required`, `An_absent_or_false_required_remains_optional`.

- **Closed for the container remainder** (2026-12-18, lot 7, v0.3 §10.2). Re-run: `okf validate <P>/comps --json` gives no parameter warning for `params.md` declaring `date` and `timestamp`. The API probe passes `2024-02-29` and `2024-02-29T04:05:06.789+02:00` through `AllowlistParameterBinder` with the code unchanged. It refuses an impossible date, a date-time in a date slot, a date-only or zoneless timestamp, and a Boolean timestamp. The probe exercises the binder directly. Tests: `AllowlistParameterBinderTests.The_container_filter_rejects_a_mistyped_timestamp_or_date`, `AllowlistParameterBinderTests.The_container_filter_preserves_valid_temporal_and_runtime_specific_values`.

<a id="row-10-2-3"></a>

#### 10.2-3 — Diverges-Superseded — Major

`computation`: optional path (§6.2) to a file, used in place of a fenced block.
- Cite: `src/OKF4net/Providers/ResourceKeyResolver.cs:72-77`; superseded decision S6.2-1 (`docs/spec-conformance/2026-07-31-okf-spec-gap-report.md:494`)
```
        var relative = rawPath.TrimStart('/');
        var segments = new List<string>();
        if (kind == FrontmatterResourceKind.ConceptRelative && conceptKey.Parent is { } parent)
        {
            segments.AddRange(parent.Segments);
        }
```
- Evidence: probe O: `computations/bare-path.md` has `computation: refs/query.sql`, and both `refs/query.sql` and `computations/refs/query.sql` exist. The executor received `SELECT 'ROOT-FILE'` with `displayable=True`, whereas v0.3 §6 names `SELECT 'SIBLING-FILE'`. `computation: /refs/my%20query.sql` resolves as `Missing` although `refs/my query.sql` exists.
- Note: The wrong file is executed and attested with no diagnostic. This is the §10 effect of 6-3, 6-6 and 6.2-3 (group D owns them, so synthesis should not double-count). Closing it touches `ResourceKeyResolver`, `FrontmatterResourceClassifier`, `ConceptRelativeHint`, the bare-path bundles listed in Observations and possibly the `validate-computation.out` snapshot (a semantic diff).

- **Closed** (2026-12-18, lot 6, v0.3 §10.2, §6, §6.2). Re-run: `okf validate <P>/p4-wrongfile --json` has no computation path warning. The scratch API's fake executor receives `SELECT 'SIBLING-FILE'` with a root decoy present and `SELECT 'ENCODED-FILE'` from `/refs/my%20query.sql`, both with `Displayable=True`. Tests: `AttestationOrchestratorTests.A_computation_next_to_its_concept_wins_over_the_same_name_at_the_root`, `File_based_computation_resolved_and_read`, `OkfPathResolverTests.Percent_decoding_is_per_segment_before_the_escape_check`.

<a id="row-10-2-4"></a>

#### 10.2-4 — Partial — Major

`executor`: optional `{resource: run instructions or code, receipt: list of fields a run must return}`.
- Cite: `src/OKF4net/Yaml/YamlValue.cs:79-82` (used by `ParseExecutor`, `AttestedComputation.cs:89-90`); the check is at `AttestationOrchestrator.cs:475-477`
```
    internal static IReadOnlyList<string> AsStringList(YamlValue? value)
        => value is YamlSequence seq
            ? seq.Items.Select(v => v.AsDisplayString()).Where(s => s is not null).Select(s => s!).ToList()
            : [];
```
- Evidence: probe O: `receipt: [job_id]` with a receipt lacking it gives `displayable=False`, `receipt is missing declared field(s): job_id`. `receipt: job_id` (scalar) with the same receipt gives `displayable=True`; validate warns `executor.receipt is not a list of receipt field names`.
- Note: A declared evidence requirement is dropped and the check fails open. §11.2 rule 2 names `(tags, sources, verified, parameters)`; whether that list is exhaustive is debatable, but "one item is a one-item list" would enforce `job_id`. `executor.resource` is only handed to the host, which matches the spec.

- **Update** (2026-12-11, lot 4, v0.3 §10.2, §11.2). Re-run of probe O via the scratch API: both `executor: {receipt: job_id}` and `executor: {receipt: [job_id]}` give `displayable=False`, `receipt is missing declared field(s): job_id`, when the executor returns an empty receipt. `okf validate <P>/O --json` gives neither case `ExecutorReceiptInvalid`. The lot 4 design §5 explicitly applies the singleton rule to `executor.receipt`; the original uncertainty about an exhaustive list is settled for this implementation. Test: `SingleItemListTests.A_scalar_receipt_is_enforced` (also tests the field-present success case). This update covers the singleton requirement only; the remainder of the executor contract stays open for lot 7.

- **Closed** (2026-12-18, lot 7, v0.3 §10.2, §11.2). Re-run: `okf validate <P>/comps --json` gives `ExecutorReceiptItemIgnored` for `[job_id, {}]` (exit 0). The API probe sees `Executor.HasIgnoredReceiptItems=True` and the run refuses `executor.receipt` before execution, with `Displayable=False`. Empty nested sequences and mappings also set `HasIgnoredReceiptItems` and produce `ExecutorReceiptItemIgnored`. The lot 4 singleton rule above still applies. Tests: `ValidateTests.The_validator_warns_for_a_malformed_computation_and_an_ignored_receipt_item`, `AttestationOrchestratorTests.A_receipt_list_with_a_non_scalar_item_is_refused_not_ignored`, `SingleItemListTests.A_scalar_receipt_is_enforced`.

<a id="row-10-2-5"></a>

#### 10.2-5 — Diverges-Superseded — Major

`attester`: optional; `resource` is a path (§6.2) to deterministic code that takes a receipt and returns a verdict, consumer side.
- Cite: `src/OKF4net.Attestation/AttestationOrchestrator.cs:299-304`; path resolution as in 10.2-3 (superseded: S6.2-1)
```
            switch (attester.State)
            {
                case ExecutableResourceState.Undeclared:
                    return Refused("no attester.resource is declared, so the computation cannot be attested and is not run", imageOutdated: false);
                case ExecutableResourceState.Url:
                    return Refused($"attester resource '{attester.RawPath}' is a URL, which is never read, so the computation cannot be attested and is not run", imageOutdated: false);
```
- Evidence: probe P: from `computations/bare.md`, `attester.resource: att/a.py` captured `# ROOT-ATTESTER` although `computations/att/a.py` exists. The verdict side is `IAttester` returning `AttestationVerdict(Passed, Detail)`; `ContainerAttester.cs:140-144` reads `ok` and `reason` (read, not probed).
- Note: The only superseded part is the bare-path base (cross-ref 6-3, group D). S10.5-1 (D6) is not superseded: for an undeclared attester, refusing now agrees with v0.3 §10.2's "MUST NOT show a value as attested", although we also refuse to run. Refusing a URL attester remains a stricter host policy (a safe failure) that v0.3 does not address.

- **Closed** (2026-12-18, lot 6, v0.3 §10.2, §6, §6.2). Re-run: `okf validate <P>/p4-wrongfile --json` has no attester path warning. The scratch API captures `# SIBLING-ATTESTER` for bare `att/a.py` when a root decoy also exists, and the fake attester receives those same bytes. Tests: `AttestationOrchestratorTests.A_computation_next_to_its_concept_wins_over_the_same_name_at_the_root`, `AttesterSourceText_carries_the_resolved_attester_script`, `Attester_resource_can_be_concept_relative`. Host policy S10.5-1 still governs undeclared and URL attesters.

<a id="row-10-2-6"></a>

#### 10.2-6 — Implemented — Critical

[GATE] Consumers MUST NOT show a value as attested when the concept has no `runtime` or no `attester`.
- Cite: `src/OKF4net.Attestation/AttestationOrchestrator.cs:296-297` (the runtime gate is at `:419`)
```
        var attester = survey.Attester;
        if (attester.State != ExecutableResourceState.Pinned || attester.Key is null || attester.Version is null)
```
- Evidence: probe O: `no-attester`, `empty-attester`, `attester-emptymap`, `attester-scalar`, `attester-url`, `attester-missing`, `no-runtime`, `empty-runtime` and `list-runtime` are all `displayable=False` and the executor never receives code. A grep of Viewer, Cli, Catalog and Render found no surface that labels a value or concept as attested.
- Note: Met on every bundle-driven path. One host-only API path is not gated: `RunCapturedAsync` with a hand-built public `AttestationCapture` returned `displayable=True` for the `no-attester` concept (probe O, `FORGED-CAPTURE`), because it never re-checks `contract.Attester`. No agent tool can reach that path.

<a id="row-10-3-1"></a>

#### 10.3-1 — Diverges-Superseded — Major

Inline computation: the first fenced code block in the section headed `Computation`, at any ATX level; the section ends at the next heading of the same or higher level.
- Cite: `src/OKF4net/Internal/ComputationExtractor.cs:55` and `:81-84`; superseded: `docs/superpowers/specs/2026-07-29-okf-attested-computation-design.md` decision 6 (line 45) and line 123 (H1 only), plus the class comment (lines 5-9, "immediately follows"), written against v0.2's "under `# Computation`"
```
                if (lines[i].Trim() == Heading)
...
        if (!TryMatchFenceOpen(lines[i2], out var fenceChar, out var openLen))
        {
            return null;
        }
```
- Evidence: probe O. Reported missing although v0.3 finds a computation: `## Computation`, `### Computation`, `# Computation #`, prose before the fence, a fence under a `## Variant` subheading, and a fence inside a list item. With `## Computation` (fence FIRST-SPEC) before `# Computation` (fence SECOND), the executor ran SECOND. Correct: two fences give the first, a fence in a later same-level section is missing, and setext is ignored.
- Note: One section can make us run a different computation from the one v0.3 designates, and validate falsely warns `has no computation` for h2, h3 and prose. All consumers share `ComputationExtractor`, and `ComputationExtractorTests.Prose_between_heading_and_fence_yields_no_inline` pins the old rule. The repository's sample computations (one fence directly under `# Computation`) would not change.

- **Closed** (2026-12-18, lot 7, v0.3 §10.3). Re-run: `okf validate <P>/comps --json` gives no missing-computation warning for `inline.md`. The API probe's fake runtime receives `FIRST` from `## Computation ##`, after prose and a `### Variant` heading and before a later `# Computation` section. Tests: `ComputationExtractorTests.The_computation_is_the_first_fence_of_the_Computation_section_at_any_level`, `ComputationExtractorTests.Prose_before_the_fence_does_not_hide_it`, `ComputationExtractorTests.A_fence_in_a_list_item_or_quote_inside_the_section_counts`.

<a id="row-10-3-2"></a>

#### 10.3-2 — Partial — Minor

If `computation` is present, the computation is that file.
- Cite: `src/OKF4net/OkfDocument.cs:333-339`
```
        var path = Frontmatter.ComputationContract.ComputationPath;
        if (!string.IsNullOrEmpty(path))
        {
            return new SanctionedComputation(ComputationSource.File, null, path);
        }
        return new SanctionedComputation(ComputationSource.Inline, ComputationExtractor.ExtractInline(Body), null);
```
- Evidence: probe O: `both` runs the file, and `missing-file` with an inline fence does not fall back. `computation: ""`, a null value and (per code) an empty list run the inline block, which is correct under 11.2-2. `computation: [/refs/query.sql]` and `computation: {path: ...}` silently ran the INLINE block with `displayable=True` and no validator warning.
- Note: A present but wrongly shaped value should not select different code without a word; refusing it or warning would close this. The `ComputationAmbiguous` warning sees only what the H1-only extractor finds, so a `## Computation` fence beside `computation:` is not flagged (read, not probed).

- **Closed** (2026-12-18, lot 7, v0.3 §10.3). Re-run: `okf validate <P>/comps --json` warns `ComputationMalformed` for `computation: [/query.py]` and `ComputationAmbiguous` for a path alongside a level-two inline section. The API probe executes `# FILE` for the valid path, refuses the missing file, and sees `HasMalformedComputation=True` and `Displayable=False` for the list. Neither refusal reaches execution. A number, boolean or explicitly timestamp-tagged `computation` is also malformed even if a correspondingly named file exists. Tests: `ComputationExtractorTests.File_based_takes_path_and_ignores_body`, `AttestationOrchestratorTests.Capture_refuses_a_malformed_computation_value`, `ValidateTests.The_validator_warns_for_a_malformed_computation_and_an_ignored_receipt_item`.

<a id="row-10-3-3"></a>

#### 10.3-3 — Partial — Major

No fence in the section, or a missing file, means the computation is missing; consumers MUST treat the concept as not attestable.
- Cite: `src/OKF4net/Internal/ComputationExtractor.cs:106-109` (with `:55` `lines[i].Trim() == Heading`)
```
    private static bool TryMatchFenceOpen(string line, out char fenceChar, out int openLen)
    {
        var trimmedStart = line.TrimStart();
        if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
        {
```
- Evidence: probe O: `no-fence`, `empty-fence` and `missing-file` are not run (correct). But three cases that are missing, or different, in CommonMark ran with `displayable=True`: a 4-space-indented `    # Computation` (indented code, not a heading); a 4-space-indented fence (indented code, not a fence); and a `# Computation` plus fence inside `<!-- -->` before the real section, where the commented-out `SELECT 'COMMENTED-OUT'` ran instead of `SELECT 'REAL'`.
- Note: The two stated cases are handled. The line-based locator also accepts text that a Markdown reader does not show as a computation, including hidden text that a reviewer would not see in rendered form; the host allowlist (#154) mitigates this only when configured.

- **Closed** (2026-12-18, lot 7, v0.3 §10.3). Re-run: `okf validate <P>/comps --json` warns `ComputationMissingBody` for the fence beyond a same-level setext boundary and `FrontmatterPathMissing` for `absent.py`. The API probe refuses both with `Displayable=False` and no execution. A commented-out heading and fence before the real section are ignored, and the fake runtime receives `FIRST`. A complete `<script/>` can open a CommonMark HTML block and hide both headings and fences (§4.2). An outline exceeding 100 container levels warns `ComputationOutlineLimitReached` and refuses inline capture. Tests: `MarkdownOutlineTests.Self_closing_raw_text_tags_can_start_an_html_block`, `AttestationOrchestratorTests.An_outline_container_limit_refuses_the_computation_before_binding`, `ComputationExtractorTests.A_setext_heading_ends_the_section`, `ComputationExtractorTests.A_heading_in_a_comment_or_code_is_not_a_heading`, `ComputationExtractorTests.An_indented_fence_in_a_code_block_is_not_a_fence`, `AttestationOrchestratorTests.Unresolvable_computation_file_fails_before_binding`.

<a id="row-10-3-4"></a>

#### 10.3-4 — N/A

Producers SHOULD put exactly one fenced block in the section.
- Cite: no writer of ours generates a `Computation` section. A grep of `producers/**/*.cs` for `# Computation`, `Attested`, `computation` and `attester` found nothing.
- Evidence: a script count over `bundles/*/computations/*.md` found exactly one fence in each of the six computation concepts. Probe O: `twofences` uses the first, with no validator warning.

<a id="row-10-3-5"></a>

#### 10.3-5 — Partial — Major

The agent MAY only supply values for declared parameters; it MUST NOT write or edit the computation.
- Cite: `src/OKF4net.Agents/OkfBundleTools.cs:429` and `:445`; `src/OKF4net.Attestation/AttestationOrchestrator.cs:424-427`
```
            AIFunctionFactory.Create(WriteConceptTool, "okf_write_concept"),
...
            tools.Add(new TopLevelDuplicateParameterGuard(AIFunctionFactory.Create(RunComputationToolAsync, "okf_run_computation")));
...
        // Step 4: every required parameter must be supplied; extra values are ignored (§10.3).
```
- Evidence: probe A, default `GetTools()`: `okf_read_concept`, then `okf_write_concept` replacing the SQL with `SELECT 'AGENT-AUTHORED'` (accepted), then `okf_get_computation`, then `okf_run_computation`. The result was `displayable: yes`, `verdict: passed` (the fake attester compares `executed_sql` with the sanctioned text), the executor received the agent's SQL, and the old `verified` human stamp stayed in the file. Probe O: an undeclared value `extra` reaches the host binder unfiltered.
- Note: The run surface accepts values only, but neither the writer nor the observation gate protects an Attested Computation body (or its `runtime` and `attester` fields) from the same agent. The opt-in mitigations are `OkfToolMode.ReadOnly`, `RequireApprovalForWrites` and `AllowedCodeDigests`; the default has none. Only `AllowlistParameterBinder` filters undeclared values (read, not probed).

- **Closed for the default model tools** (2026-12-18, lot 7, v0.3 §10.3, design Q3). Re-run: `okf validate <P>/comps --json` loads the concepts. The API probe's `GetTools()` read and write calls on `inline` give “computation writes are disabled for attested computations and their executable resources”. The guard uses a refreshed image and covers declared `computation`, `attester.resource` and `executor.resource` keys, including missing targets and equivalent percent-encoded or dot-segment paths. The bound index and log writers also refuse protected targets. A declaration added externally after the check and before commit remains a host-trust window. The observed write succeeds after the host enables `OkfBundleTools.AllowComputationWrites`. Regression tests in `ObservationTests` cover missing keys, manual refresh and reserved-file writes. The fake runtime binder receives exactly `at,day` when the caller also supplies `extra`. Tests: `ObservationTests.okf_write_concept_refuses_an_attested_computation_by_default`, `ObservationTests.okf_write_concept_refuses_the_concept_that_names_a_computation_file`, `ObservationTests.The_host_can_allow_computation_writes`, `AttestationOrchestratorTests.The_binder_receives_declared_values_only`.

<a id="row-10-3-6"></a>

#### 10.3-6 — Partial — Major

The consumer binds; the attester independently re-binds and compares with the expanded artifact in the receipt.
- Cite: `src/OKF4net.Attestation.Containers/SqlClientComputationExecutor.cs:100`; the kwargs are at `ContainerAttester.cs:111-123`
```
            sys.stdout.write(json.dumps({'executed_sql': sql, 'result': result}, default=str))
```
- Evidence: read, not probed (no containers). The orchestrator passes the contract, computation, bound artifact, values and receipt to the host's `IAttester` and compares nothing itself. The SQL wrapper's `executed_sql` is the unexpanded string it was sent, and a Script receipt is whatever the sanctioned script prints.
- Note: The interface supports independent re-binding, but the reference container host supplies no engine-produced expanded artifact, so an `executed_sql` comparison cannot fail (`bundles/meridian_transit/attesters/ridership_shape.py` and `bundles/README.md` say so). `fare_cap.py` recomputes from the inputs; closing this needs a runtime that returns an engine-attested `executed_sql` or `compiled_sql`.

- **Closed as a documented divergence** (2026-12-18, lot 7, v0.3 §10.3, design Q4). Re-run: `okf validate <P>/comps --json` checks the disposable bundle. The API probe exercises the reference binder and observes unchanged code with separate values. The fake runtime's echo comparison passes for `FIRST` and `# FILE`. In the reference SQL host's wrapper, `executed_sql` still echoes the text supplied by the host. There is no engine-attested expanded artifact and the sample `executed_sql` comparison cannot fail under that host. The wrapper was read for this probe. Tests for the narrower guarantees: `AllowlistParameterBinderTests.Bound_text_is_the_sanctioned_text_whatever_the_values`, `SqlClientComputationExecutorTests.Sends_the_bound_SQL_unchanged_with_values_in_the_same_envelope`, `AttestationOrchestratorTests.A_computation_file_replaced_after_the_load_is_refused_and_never_executed`. [Container demo receipt caveat](../../bundles/README.md) · [Lot 7 readings](2026-12-18-lot7-readings.md)

<a id="row-10-6-1"></a>

#### 10.6-1 — Implemented — Major

`verified` is recorded in the bundle; attestation is per run and not recorded in the bundle.
- Cite: `src/OKF4net.Attestation/AttestationOrchestrator.cs:16-18` (the run returns only an in-memory outcome, `:508`)
```
/// attester are caught and surfaced via <see cref="AttestationOutcome.Error"/>,
/// never propagated. The orchestrator never writes to the bundle (§10.6:
/// attestation is per-run, not stored).
```
- Evidence: read, not probed. The Attestation and Containers sources contain no call to a bundle writer or to `RecordVerifications`; `OkfContextProvider` memory capture keeps only the last user and assistant message text.

<a id="row-10-6-x1"></a>

#### 10.6-X1 — Implemented — Minor

(Added: §10.6 plain-indicative rule, not in the list.) A stale definition can still attest correctly, and a recently verified one still needs attestation on every run.
- Cite: `src/OKF4net/StalePolicy.cs:32-35`; the display gate is `AttestationOrchestrator.cs:507`, `receiptShapeOk && verdict is { Passed: true } && staleAdmitted`
```
    public bool Admits(Lifecycle lc, DateTimeOffset now) => Mode switch
    {
        StaleMode.Use => true,
        StaleMode.Strict => !lc.IsStale(now),
```
- Evidence: probe O: `stale` gives `displayable=True stale=Stale`. `verified` never enters the `displayable` expression (read).

### §11 Conformance

<a id="row-11-1-1"></a>

#### 11.1-1 — Diverges-Superseded — Critical

Conformant when each frontmatter block in a `.md` file under the bundle root parses as a YAML mapping.
- Cite: `src/OKF4net/Validate.cs:391-398` turns every load problem into an Error, whether or not it is a frontmatter parse failure.
```csharp
foreach (var problem in bundle.ParseProblems)
{
    diagnostics.Add(new Diagnostic(
        Severity.Error,
```
  Also `src/OKF4net/ConceptId.cs:272-275` (`char.IsAsciiLetterOrDigit(c) || c == '_';`), and `src/OKF4net/Bundle.cs:432-435`:
```csharp
catch (System.Text.DecoderFallbackException)
{
    throw new BundleLoadException("I/O error: stream did not contain valid UTF-8");
}
```
- Evidence (probed):
  - Correct: `a2` (list frontmatter, scalar frontmatter, bad flow sequence, unterminated fence) gives 5 `UnparseableDocument` errors, exit 1. A `README.md` without frontmatter gives no parse error.
  - Valid YAML 1.2 mappings rejected, `a3`: anchors/aliases, `!!str` tag, flow sequence over two lines, double-quoted scalar over two lines and a `? ` complex key each give Error, exit 1.
  - Valid frontmatter rejected for the file NAME, `b4`: `my concept.md`, `été.md`, `-x.md` and `(draft) x,y.md` each give `[error] unparseable concept document: Missing required frontmatter keys: Invalid concept id segment: "my concept"`.
  - Dot-paths are walked, `b1`: `.hidden.md`, `.claude/skills/x/SKILL.md` and `.github/PULL_REQUEST_TEMPLATE.md` (no frontmatter at all) each give an Error, exit 1.
  - A non-UTF-8 `README.md` without frontmatter, `b2`: `error: I/O error: stream did not contain valid UTF-8`, exit 1, nothing is validated.
  - `rule.md` (a leading thematic break, never closed) gives `Unterminated YAML frontmatter block`.
- Note: The YAML-subset refusals (README "A documented YAML subset") and the ASCII concept-id rule (`docs/superpowers/specs/2026-07-31-okf4net-producer-ergonomics-api-design.md:73`, "decision for now") were choices made against v0.2; v0.3 §4, §6 (`my%20concept.md`) and §3.2 settle them the other way. Closing this touches `YamlParser` (or an explicit scoped divergence), public `ConceptId` validation, dot-path filtering (3.2-7), the loader's UTF-8 abort and the misleading "Missing required frontmatter keys:" prefix; the missing-`type` Error is the pointer to 3.2-3 (see 11.2-6). In the other direction, an empty `---`/`---` block (YAML null, not a mapping) is accepted as empty frontmatter (`OkfDocument.cs:177-182`, probe `a1/emptyfm.md`), which would go unreported once `MissingType` is no longer an Error.
- **Update** (2026-12-03, lot 2, #324): the YAML part is done; the row stays open for lot 6 (file names, dot paths, the UTF-8 abort, the misleading prefix). The `a3` constructs (anchors and aliases, `!!str`, a flow sequence and a double-quoted scalar over two lines, a `? ` complex key) now parse: re-run as `okf validate b4` -> exit 0, conformant. A null root (`~`, `null`, an explicit empty document) is now refused; the empty block of `a1/emptyfm.md` is still an empty frontmatter, for lot 3 (the part of [4-4](#row-4-4) still open). Tests: see 4-4.

- **Update** (2026-12-11, lot 3). Dot paths and non-UTF-8 non-concepts are now excluded, and empty/comment-only blocks are errors: the `dots`, `utf`, `empty` and `comments` commands above were re-run. `okf validate <P>/a1 --json` (one metric, untyped AGENTS, plain README, empty-block file) now gives 1 concept, 2 `MissingType` warnings and one `UnparseableDocument` (exit 1). `okf validate <P>/empty-index` reports `UnparseableIndex` for an empty root block (exit 1). Supplemental `okf index <P>/empty-index` preserves its bytes (exit 0), but prints `no index files written (empty bundle?)`, without the expected named parse failure; that reporting behavior is not claimed fixed here. Tests: the `NonConceptFileTests`, `DotNameTests` and `DocumentTests` cited above, plus `DocumentTests.A_root_index_with_an_empty_block_is_a_validation_error_and_is_left_unchanged`. **Identifier characters before the lot 6 closure ([3.2-1](#row-3-2-1)):** `okf validate <P>/names` with a typed `my concept.md` still reports the invalid-id error with the misleading `Missing required frontmatter keys:` prefix (exit 1).

- **Update** (2026-12-18, lot 6, v0.3 §11.1, §3.2). Re-run: `okf validate <P>/names --json` gives nine concepts, zero errors and exit 0, closing the identifier characters and associated misleading prefix. `okf validate <P>/b4 --json` accepts four additional names with an anchor/alias, `!!str`, multiline scalars and a complex key. `okf validate <P>/dots --json` counts only the visible concept. `okf validate <P>/utf --json` gives `NotUtf8` with exit 0, while the lot 6 `okf validate <P>/utf-typed --json` probe exited 1 with a bundle-level I/O error and emitted no JSON report. Re-runs on `a1`, `comments` and `empty-index` give the expected parse diagnostics and exit 1. `okf index <P>/empty-index` still reports “no index files written (empty bundle?)”. Tests: `Lot6NameTests.A_concept_named_with_a_space_or_an_accent_is_a_concept`, `DotNameTests.Dot_files_and_directories_are_not_loaded`, `BundleTests.Invalid_utf8_without_an_opening_fence_is_a_non_concept`, `DocumentTests.A_concept_file_with_an_empty_block_is_a_validation_error`, `A_root_index_with_an_empty_block_is_a_validation_error_and_is_left_unchanged`.

- **Closed** (2026-12-18, lot 8, v0.3 §4, §11.1). `okf validate <P>/utf-fenced --json` emitted a per-file `NotUtf8` error with a null field for an invalid byte in frontmatter, and for overlong, surrogate and truncated UTF-8 sequences in the body. The report still counted the valid sibling concept and exited 1. `<P>/utf-large` gave the same result for a file with 10 MiB of invalid bytes after the frontmatter. `<P>/utf-unfenced` and `<P>/utf-bom` each counted the sibling concept, reported `NotUtf8` at warning severity and exited 0. Covered by `NonConceptFileTests.Invalid_utf8_after_the_fence_is_a_parse_error_and_loading_continues`.

<a id="row-11-1-2"></a>

#### 11.1-2 — Diverges-Superseded — Critical

Conformant when each reserved file (`index.md`, `log.md`) agrees with §8 and §9 when present.
- Cite: `src/OKF4net/Validate.cs:1041-1050`
```csharp
var onlyVersion = doc.Frontmatter.AsMapping().Keys.All(k => k == "okf_version");
if (!onlyVersion)
{
    diagnostics.Add(new Diagnostic(
        Severity.Error,
```
  And `src/OKF4net/ChangeLog.cs:76-79`, a line scan that knows nothing of fences, indented code or comments:
```csharp
foreach (var line in LfLines.Split(text[start..]))
{
    var t = line.TrimEnd().TrimStart();
    if (t.StartsWith("## ", StringComparison.Ordinal))
```
- Evidence (probed):
  - Rejects what v0.3 allows: `c2` (root index with `okf_version`, `title`, `description`, `license`, `x-acme-owner`), `c3` (`title` only) and `c10` give `RootIndexExtraFrontmatter` Error, exit 1.
  - False errors in `log.md`: `d3` (`## Not a date` inside a fenced block), `d4` (inside indented code), `d10` (inside an HTML comment) and `d9` (`## 2026-05-22 ##`, a valid closed ATX heading) each give `LogDateInvalid` Error, exit 1.
  - Silent on what §9 forbids: `d1`/`d2` (`log.md` with frontmatter) exit 0 with no diagnostic. So do `d5` (oldest first), `d6` (`## 2026-02-30`, `## 2026-04-31`), `d7` (dates as H1, H3, setext or `##<TAB>`) and `d8` (no date group).
  - Silent for §8: `c5` (subdirectory index with an empty `---` block) and `c6` (index with no section or heading, and an empty index) exit 0.
  - Correct: `c4` (subdirectory index with keys) and `c8` (non-mapping block) are Errors. `c7` (index opening with an unclosed `---` thematic break) is also an Error.
- Note: The "only `okf_version`" Error is a recorded decision (`docs/superpowers/specs/2026-07-31-okf-v02-reserved-file-conformance-fix-design.md:91`, pinned by `ValidateTests.cs:360` and `MachineOutputTests.cs:110`) that v0.3 §8.1 reverses; skipping a log's frontmatter (#258, `ChangeLog.cs:54-65`) conflicts with v0.3 §9 "`log.md` has no frontmatter". Closing touches `RootIndexExtraFrontmatter`, `validate-reserved.out` (its second line and counts, a semantic diff), and the `log.md` of `bundles/acme_retail` and `bundles/meridian_transit`, which would become non-conformant. Whether bad ordering or a missing section heading must be an Error is a reading of "agrees with"; the false errors and the frontmatter case are not.

- **Closed under the Q1 severity reading** (2026-12-18, lot 7, v0.3 §8, §9, §11.1). Re-run: `okf validate <P>/meta --json` and `<P>/log-hidden` give 0 errors. `ChangeLogTests.A_self_closing_script_tag_hides_a_day_until_the_blank_line` covers a day heading inside a CommonMark HTML block opened by `<script/>`. `<P>/nested`, `<P>/log-fm`, `<P>/log-dates` and `<P>/log-unreadable` give `IndexHasFrontmatter`, `LogHasFrontmatter`, `LogDateInvalid` and `UnparseableLog` respectively (exit 1). `<P>/formats` and `<P>/log-warnings` exit 0 with format warnings. `okf validate` on the reserved fixture copy still exits 1 with 3 errors. Tests: `GoldenParityTests.Validate_reserved_fixture_matches_golden`, `RootIndexMetadataTests.A_subdirectory_index_with_an_empty_mapping_block_is_flagged`, `ValidateTests.A_log_with_frontmatter_is_an_error_and_the_block_is_ignored`, `ValidateTests.Unreadable_log_bytes_are_an_error`, `ValidateTests.Out_of_order_duplicate_and_ungrouped_entries_warn`. [Lot 7 readings](2026-12-18-lot7-readings.md)

<a id="row-11-2-1"></a>

#### 11.2-1 — Implemented — Major

A consumer SHOULD show a failed attestation, and not silently drop it.
- Cite: `src/OKF4net.Attestation/AttestationOrchestrator.cs:540-543`
```csharp
if (verdict is { Passed: false } failed)
{
    reasons.Add(string.IsNullOrEmpty(failed.Detail) ? "attestation did not pass" : $"attestation did not pass: {failed.Detail}");
}
```
  And `src/OKF4net.Agents/OkfBundleTools.cs:2547-2551`:
```csharp
text.Line($"- displayable: {(outcome.Displayable ? "yes" : "no")}");

if (outcome.Verdict is { } verdict)
{
    text.Write($"- verdict: {(verdict.Passed ? "passed" : "failed")}");
```
- Evidence: read, not probed. `tests/OKF4net.Tests/Agents/OkfComputationToolsTests.cs` asserts `displayable: no` on several refusal paths (read by grep, not run).
- Note: The outcome always carries the verdict, the reasons and any error, including a skipped attestation (bad receipt shape) and a throwing attester.

<a id="row-11-2-2"></a>

#### 11.2-2 — Diverges-Undocumented — Critical

A null value, an empty string and an empty list are the same as an absent key.
- Cite: `src/OKF4net/Validate.cs:497` and `:564`
```csharp
if (fm.Get("generated") is not null and not YamlNull and not YamlMapping)
```
```csharp
else if (sourcesRaw is not null and not YamlNull)
```
  And `src/OKF4net/IndexGenerator.cs:573`: `... doc.Frontmatter.Title ?? stem ...`
- Evidence (probed). Null behaves like absent everywhere tried; `[]` and `""` often do not.
  - `e3`: `generated: ""` or `[]` gives `GeneratedMalformed`; `verified: ""` gives `VerifiedMalformed`; `sources: ""` gives `SourcesMalformed`; `status: ""` gives `unknown status ""`; `status: []` gives `StatusNotScalar`; `stale_after: ""` gives `StaleAfterInvalid`; `timestamp: ""` gives `LegacyTimestamp`.
  - API probe: `stale_after: ""` gives `StaleAfterMalformed=True` and `status: ""` gives `StatusIsKnown=False`.
  - `e4`: `generated: {by: "", at: ""}` and empty source sub-keys are diagnosed as invalid actor or date instead of absent. `verified: [{by: "", at: ""}]` counts as machine-confirmed.
  - `e5`: `executor.receipt: ""` gives `ExecutorReceiptInvalid`.
  - `e2`: `type: ""`, null or `[]` gives `MissingType` Error (see 11.2-6).
  - `e6`: `title: ""` makes `okf index` write `* [](empty-title.md)`, while an absent or null title falls back to the file stem. An Attested Computation with `resource: ""` warns `missing recommended frontmatter field resource`, while the same concept without the key does not.
- Note: The `resource: ""` asymmetry is documented (`Frontmatter.cs:42-52`, S4.1-8) and is now superseded; the other cases have no recorded reason. Closing it needs one shared "absent" normalisation in the typed accessors, the validator, `IndexGenerator` and the viewer/agent title fallbacks; it must land before or with 5.4-2 and 5.5-5, otherwise `status: ""` and `stale_after: ""` would become "unknown" and "never fresh".

- **Closed** (2026-12-11, lot 4, v0.3 §11.2 rule 1). Re-run: `okf validate <P>/empty --as-of 2026-11-30 --json`, with `null`, `""` and `[]` for `generated`, `verified`, `sources`, `status`, `stale_after`, `timestamp`, `executor.receipt` and computation `resource`, gives none of the former shape/date/status/legacy warnings and no recommended-resource warning. The API probe confirms absent typed values with raw keys retained. `okf index <P>/title` writes `[empty-title](empty-title.md)` for `title: ""`. `okf validate <P>/incomplete --as-of 2026-11-30 --json` warns about missing rather than invalid empty `generated.by` and `verified.by`/`at`; the empty verification no longer raises trust. Tests: `AbsentValueTests.Empty_values_read_as_absent_keys` (spec-defined fields and subfields), `An_empty_title_falls_back_to_the_file_stem_in_the_index`, `Empty_stale_after_and_status_are_absent`, `A_rewrite_keeps_the_empty_value_as_written`. `{}`, `0` and `false` are not absent under this rule. The empty-`type` membership path was already closed in lot 3 (11.2-6).

<a id="row-11-2-3"></a>

#### 11.2-3 — Diverges-Superseded — Critical

For list fields (`tags`, `sources`, `verified`, `parameters`) consumers MUST accept one item as a one-item list; a scalar `tags` value is one tag and is not split at commas.
- Cite: `src/OKF4net/Frontmatter.cs:166-171`
```csharp
/// The optional <c>tags</c> list. Non-scalar elements are dropped; a
/// non-sequence <c>tags</c> value (including a bare scalar) yields an
/// empty list.
/// </summary>
public IReadOnlyList<string> Tags => YamlValue.AsStringList(_map.Get("tags"));
```
  `src/OKF4net/Provenance.cs:32-35` (`if (value is not YamlSequence seq) { return []; }`) and `src/OKF4net/AttestedComputation.cs:60-63` do the same. Only `verified` complies (`Trust.cs:32`, `YamlMapping m => [StampFrom(m)],`).
- Evidence: API probe with `tags: sales, emea`, a single `sources` mapping and a single `parameters` mapping gives `tags=0 sources=0 params=0`, and a tag filter finds nothing. CLI `f1`: `sources: {id: s1, resource: missing.md}` gives `sources must be a list of entries`, then a false `body cites footnote [^s1] but no sources entry has id "s1"`, and its path is never checked. A scalar `tags` and a single `parameters` mapping are dropped with no diagnostic; a bare `verified` mapping gives human-reviewed. No comma splitting happens.
- Note: The drop is a documented choice against v0.2 (the doc comments above, `SourcesMalformed`), which v0.3 §11.2 reverses. It reaches search and tag filters, the viewer index and graph facets, footnote attribution, path checks, the executable-resource contract and the binders' allowlist; it is a behaviour change to public accessors.

- **Closed** (2026-12-11, lot 4, v0.3 §11.2 rule 2). Re-run: the scratch API reads `tags: sales, emea`, a single `sources` mapping, a single `parameters` mapping and a single `verified` mapping as one item each; the search tag filter matches the whole `sales, emea` tag. `okf validate <P>/singleton --as-of 2026-11-30 --json` reports the missing source path, with no `SourcesMalformed` or false missing-footnote warning. The valid verification gives human-reviewed. Tests: `SingleItemListTests.A_scalar_tags_value_is_one_tag_not_split`, `A_single_sources_mapping_is_one_source_with_its_path_checked`, `A_single_parameter_mapping_is_one_parameter`, `A_single_verified_mapping_is_one_event`, `Empty_list_items_are_ignored_without_shape_warnings`, `Reading_singletons_and_editing_another_field_keeps_their_yaml`. Receipt handling is recorded separately in 10.2-4.

<a id="row-11-2-4"></a>

#### 11.2-4 — Diverges-Undocumented — Critical

Consumers ignore a family entry that lacks its REQUIRED key, and SHOULD warn about it.
- Cite: `src/OKF4net/Trust.cs:38-46`
```csharp
public static TrustTier DeriveTier(IReadOnlyList<Stamp> verified)
{
    if (verified.Count == 0)
    {
        return TrustTier.Unverified;
    }

    return verified.Any(s => s.By is { IsHuman: true }) ? TrustTier.HumanReviewed : TrustTier.MachineConfirmed;
```
  And `src/OKF4net.Attestation/AttestationOrchestrator.cs:425-427`: `.Where(p => p.Required && !parameterValues.ContainsKey(p.Name))`
- Evidence (probed):
  - `okf audit e4`: `verified: [{by: "human:al"}]` with no `at` gives 1 human-reviewed. `[{}]`, `verified: {}`, `[{at: ...}]` and `[{by: "", at: ""}]` give 4 machine-confirmed.
  - `validate`: a missing `verified.at` produces NO warning at all (there is no `VerifiedMissingAt` code).
  - `f2`: a source without `resource` warns but is not ignored (its `id` still satisfies the footnote check). A parameter without `type` gets no warning, and neither does a string item in `parameters`. A parameter without `name` warns but stays in the contract.
  - `okf verify` on `verified: {}` rewrites it as the list `[ {}, stamp ]`.
- Note: An unnamed `required: true` parameter makes every run fail with `missing required parameter ''` (read, not probed), and an invalid event raises the trust tier, which is the unsafe direction (also gates 5.2-4 and 5.3-2). `generated` without `by` warns, but its `at` is still used; whether `generated` counts as a family "entry" is ambiguous. Closing touches `Trust`, `Provenance`, `AttestedComputation`, new `DiagnosticCode` members (append only), audit counts, viewer chips and the agent contract summary.

- **Closed** (2026-12-11, lot 4, v0.3 §11.2 rule 3, with the approved `generated` reading below). Re-run: `okf audit <P>/incomplete --as-of 2026-11-30 --json` reports all 10 concepts unverified, including the five previously trust-raising incomplete verification shapes. `okf validate <P>/incomplete --as-of 2026-11-30 --json` warns `VerifiedMissingBy`/`VerifiedMissingAt`, `SourceMissingResource`, and missing parameter name/type; a dropped source id no longer satisfies a body footnote. The API probe confirms shorter `Verified`, `Sources` and `Parameters`, and probe O confirms ignored parameters prevent execution. `okf verify <P>/writer keep empty --by human:ada --at 2026-12-11T00:00:00Z` retains the incomplete block entries and their comments byte for byte, appends the new stamp, and retains the empty mapping as a list item. Tests: `IncompleteEntryTests.An_event_without_by_or_at_does_not_count`, `A_source_without_resource_is_ignored_and_warned`, `A_parameter_without_name_or_type_is_ignored_and_warned`, `A_non_mapping_parameter_warns_about_its_missing_name_and_type`, `A_computation_with_an_ignored_parameter_is_not_run`, `Verify_keeps_the_entries_it_ignores`, `Verify_appends_after_incomplete_and_empty_entries_without_rewriting_them`.
  - **Approved reading (`generated`):** design §6 keeps `generated.at` when `by` is missing and emits `GeneratedMissingBy`. Unlike an incomplete verification event, discarding this change date could make an older verification appear current and increase trust. Re-run: `generated: {by: "", at: 2026-06-30}` in `<P>/incomplete/generated.md` warns and the API audit still gives `LastChangedAt=2026-06-30T00:00:00Z`. Test: `IncompleteEntryTests.A_generated_without_by_keeps_its_date`. Full trust-currency derivation remains lot 5.

<a id="row-11-2-5"></a>

#### 11.2-5 — Implemented — Critical

A defined key with a value outside its vocabulary is kept; the consumer MAY warn.
- Cite: `src/OKF4net/Validate.cs:640-643`
```csharp
if (!lc.StatusIsKnown)
{
    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, $"unknown status {DebugQuote.Quote(fm.Get("status")!.AsDisplayString() ?? string.Empty)}; treated as stable", DiagnosticCode.StatusUnknown, "status"));
}
```
- Evidence: `f3` (`status: archived` / `Deprecated` / `[draft]`, unreadable timestamps, odd actors, `usage_count: many`, `runtime: cobol`, parameter `type: money`) gives warnings only, exit 0. The raw values stay in the frontmatter mapping (read: `Frontmatter` keeps the whole `YamlMapping`).
- Note: Projecting an unknown status to Stable ("treated as stable", `Lifecycle.cs:73`) conflicts with §5.4 and belongs to 5.4-2. The typed accessors drop `usage_count: many` and `required: "yes"` while the mapping keeps them. `team:fin` and `svc:x` are warned "not a valid §7 actor", although v0.3 §7 defines `team:` and allows other schemes (group E).

<a id="row-11-2-6"></a>

#### 11.2-6 — Diverges-Superseded — Critical

In all the cases of 11.2-2..5 the bundle stays conformant.
- Cite: `src/OKF4net/Validate.cs:840-844` (raised as `Severity.Error` / `MissingType` at `:444-452`)
```csharp
private static bool HasConformantType(OkfDocument document)
{
    var value = document.Frontmatter.Get("type");
    return value is not null && !value.IsEmptyValue;
}
```
- Evidence: `e2`: `type:` null, `""`, `[]` (also `{}`, `0`, `false`) gives 6 `MissingType` errors, exit 1. `e3`, `e4`, `e5` and `f1`-`f3` (every other family shape tried) give 0 errors, exit 0. `a1`: an `AGENTS.md` with frontmatter but no `type`, a `README.md` without frontmatter and a file with an empty block give 3 `MissingType` errors, exit 1, beside one clean `type: T` concept.
- Note: Only the empty-`type` path breaks this: the v0.2 §11 condition 2 (S11-2, "Implemented") is gone, and v0.3 §11.1 says such a file is not a concept (pointer to 3.2-3, owned by group A). Closing touches `MissingType` severity, `ValidateConformance`, loader and concept counts, `okf parse`/`verify` wording, and tests. `type: [x]` or `{a: b}` passes today as a concept whose `Type` is null.

- **Closed** (2026-12-11, lot 3, v0.3 §3.2, §11.1). Re-run: `okf validate <P>/e2 --json` with six files whose `type` is respectively `null`, `""`, `[]`, `{}`, `0`, `false` gives 0 concepts, 0 errors and 6 `MissingType` warnings, conformant (exit 0). `okf validate <P>/a1 --json` now fails only for the empty frontmatter block, as §11.1 requires, not for untyped AGENTS/README (1 error, 2 warnings, exit 1). Tests: `NonConceptFileTests.Each_empty_type_value_is_no_type`, `A_bundle_of_non_concepts_only_is_conformant`, `DocumentTests.A_concept_file_with_an_empty_block_is_a_validation_error`.

<a id="row-11-2-7"></a>

#### 11.2-7 — Implemented — Critical

A consumer MUST NOT reject a bundle for missing optional frontmatter fields.
- Cite: `src/OKF4net/Validate.cs:482-486`
```csharp
if (value is null || value.IsEmptyValue)
{
    diagnostics.Add(new Diagnostic(
        Severity.Warning,
        concept.Path,
```
- Evidence: type-only concepts give warnings only (`b3`, exit 0). `okf verify w1 min --by human:al` on a type-only concept records, exit 0. API probe: `WriteConcept` and `AppendToConceptAtomic` on a type-only concept return `Error: Missing required frontmatter keys: title, description`.
- Note: Loading, validation and verify comply. The two writer refusals are the documented producer-grade level (`OkfDocument.Validate`), classed here as producer behaviour; a reviewer who counts "refusing to write" strictly should treat the `AppendToConceptAtomic` case, which refuses to modify an existing conformant concept (used by `FileMemoryStore` and context-provider capture), as Diverges-Intentional.

<a id="row-11-2-8"></a>

#### 11.2-8 — Implemented — Critical

A consumer MUST NOT reject a bundle for unknown `type` values.
- Cite: `src/OKF4net/Validate.cs:842-843`
```csharp
var value = document.Frontmatter.Get("type");
return value is not null && !value.IsEmptyValue;
```
- Evidence: `f3` (`type: Weird Type`) and `b3` (`type: T`) load and validate with no type diagnostic, exit 0.

<a id="row-11-2-9"></a>

#### 11.2-9 — Diverges-Superseded — Critical

A consumer MUST NOT reject a bundle for unknown extension keys.
- Cite: `src/OKF4net/Validate.cs:1048`
```csharp
"root index.md frontmatter must declare only `okf_version` (§12)",
```
- Evidence: `f4` (unknown keys at the top level, nested maps, inside `sources`, `generated` and `verified` of a concept) gives 0 errors, exit 0. `c2` (root `index.md` with `x-acme-owner`) gives an Error, exit 1.
- Note: Concepts comply; the root index does not, although v0.3 §8.1 permits extension keys there. Same old decision and same fix as 11.1-2 (S8-2 and the 2026-07-31 reserved-file design); unknown keys whose VALUES use YAML outside the subset are also rejected (11.1-1).

- **Closed** (2026-12-18, lot 7, v0.3 §4.1, §8.1, §11.2). Re-run: `okf validate <P>/extensions --json` returns 0 errors and warnings (exit 0) with an unknown nested extension on the index and on a concept. `okf info <P>/meta --json` projects the root extension, and `okf index <P>/extensions` keeps it. Tests: `RootIndexMetadataTests.A_root_index_with_title_description_license_and_extension_keys_is_valid`, `RootIndexMetadataTests.Bundle_Metadata_exposes_title_description_license_extensions`.

<a id="row-11-2-10"></a>

#### 11.2-10 — Implemented — Critical

A consumer MUST NOT reject a bundle for broken links.
- Cite: `src/OKF4net/Validate.cs:745-752`
```csharp
foreach (var (source, raw) in bundle.BrokenLinks())
{
    diagnostics.Add(new Diagnostic(
        Severity.Info,
        null,
        source,
        $"link target does not resolve to a concept in the bundle: {raw}",
```
- Evidence: `f4` (missing relative, missing absolute, `../../../etc/passwd`, malformed percent escapes, missing image, UNC-like target) gives only `info BrokenLink`, exit 0. Missing or escaping frontmatter paths are warnings (`Validate.cs:721-735`; `f1`/`f3` exit 0).
- Note: The `Info` message says "does not resolve to a concept" also for assets and other valid non-concept targets (§6.1; group D).

<a id="row-11-2-11"></a>

#### 11.2-11 — Implemented — Critical

A consumer MUST NOT reject a bundle for missing `index.md` files.
- Cite: `src/OKF4net/Validate.cs:971-976`
```csharp
foreach (var key in bundle.IndexKeys)
{
    var first = diagnostics.Count;
    await ValidateIndexAsync(bundle, key, diagnostics, ct).ConfigureAwait(false);
```
- Evidence: `e1` (concepts, no index anywhere) validates with no index diagnostic, exit 0.
- Note: `okf-mcp` auto-discovery needs a root index with `okf_version` to FIND a bundle (`OkfBundleDiscovery.DeclaresOkfVersion`; read, not probed). That is a discovery convention and rejects no explicitly given bundle.

### §12 Versioning

<a id="row-12-1"></a>

#### 12-1 — Implemented — Minor

A bundle MAY declare `okf_version` in the root index frontmatter.
- Cite: `src/OKF4net/Bundle.cs:1131`
```csharp
return doc.Frontmatter.Get("okf_version")?.AsDisplayString();
```
- Evidence: `okf info` and `info --json` report `0.3`.
- Note: Value typing and BOM defects are under 8.1-1 and 8.1-3.

<a id="row-12-2"></a>

#### 12-2 — Implemented — Major

A consumer that does not know the declared version SHOULD try best effort and SHOULD NOT refuse the bundle.
- Cite: `src/OKF4net/Validate.cs:1054-1060`
```csharp
if (declaredVersion is not null && !string.Equals(declaredVersion, OkfSpec.Version, StringComparison.Ordinal))
{
    diagnostics.Add(new Diagnostic(
        Severity.Warning,
```
- Evidence: root `okf_version` of `"0.3"`, `"0.1"` or `"1.0"` gives a Warning, exit 0; `info` and `index` work. `okf-mcp` discovery accepts any scalar version string (`OkfBundleDiscovery.cs:149-151`: `Get("okf_version")?.AsDisplayString() is not null`; read, not probed).
- Note: A real v0.3 root index with `title`/`description`/`license` is still refused by `validate`, but because of the extra keys (8.1-1), not the version.

<a id="row-12-1-1"></a>

#### 12.1-1 — Implemented — Minor

For bundles declaring <=0.2 or nothing, a consumer MAY apply the path fallback and the v0.1 fallbacks.
- Cite: `src/OKF4net/Frontmatter.cs:164` (and `OkfDocument.Sources()`, 12.1-3)
```csharp
public string? LastChangedAt => GeneratedAt ?? Timestamp;
```
- Evidence: probe `ro` declares `"0.3"` and `audit --json` still takes `lastChangedAt` from `timestamp`.
- Note: The v0.1 fallbacks are not gated on the declared version, so they also apply to 0.3 bundles. The path fallback is 6.2-3 (group D).
- Synthesis note: `Implemented` covers the v0.1 fallbacks only. The bare-path fallback was closed separately in lot 6 (6.2-3). See lot 8 readings R-b and R-e for the other fallbacks.

<a id="row-12-1-2"></a>

#### 12.1-2 — Implemented — Minor

(App. B) Consumers MAY use a legacy `timestamp` when `generated` is absent.
- Cite: `src/OKF4net/Audit.cs:379`
```csharp
LastChangedAt = LatestInstant([frontmatter.LastChangedAt]),
```
- Evidence: `audit ro --review-outdated --json` gives `lastChangedAt` 2026-05-01 for a timestamp-only concept, and also for one whose `generated` has `by` but no `at`. `validate` warns `timestamp is a legacy field`.
- Note: The fallback triggers on a missing `generated.at`, which is slightly wider than "`generated` is absent".

<a id="row-12-1-3"></a>

#### 12.1-3 — Implemented — Minor

(App. B) Consumers MAY parse a legacy `# Citations` body list in v0.1 documents.
- Cite: `src/OKF4net/OkfDocument.cs:304-308` (the fallback mapping follows at 310-312)
```csharp
var citations = Citations();
if (citations.Count == 0)
{
    return [];
}
```
- Evidence: `[1] [Doc](url)` is listed by `okf parse` and warned by `validate`. `1. [Doc](url)` and `- [Doc](url)` are not recognised.
- Note: Only the `[n]` line form is parsed, on any declared version. In `src/`, the `Sources()` fallback has no caller (library API only; grep).

## Sample bundles today

**Update (2026-12-11, lot 4):** `okf validate bundles/acme_retail --json` was re-run: 9 concepts, 0 errors, 4 `MissingRecommendedField resource` warnings, 0 info, exit 0. The 18 date-only warnings in the original audit table below are gone. The reserved-file issues remain outside this lot.

| Bundle | Concepts | E / W / I | Diagnostics | Under v0.3 |
|---|---|---|---|---|
| `bundles/acme_retail` | 9 | 0 / 22 / 0 | 18 `LegacyDateOnlyTimestamp` (9 `sources.last_modified`, 7 `stale_after`, 1 `usage_window.from`, 1 `.to`), 4 `MissingRecommendedField resource` | All 18 date-only warnings are wrong (§5: date-only is a valid form). The 4 are allowed soft advice, but v0.3 §4.1 lists `resource` as optional, not recommended. Missing: `log.md` has frontmatter (§9, §11.1-2), so it is reported conformant when it is not. |
| `bundles/attestation_containers_demo` | 3 (`README.md` is one, `type: Reference`) | 0 / 1 / 0 | `MissingRecommendedField resource` (on `README`) | Allowed soft advice only. |
| `bundles/ga4` | 9 | 0 / 0 / 0 | none | No change found. |
| `bundles/meridian_transit` | 8 | 0 / 4 / 0 | 4 `MissingRecommendedField resource` | Allowed soft advice. Missing: `log.md` has frontmatter (§9), so same wrong "conformant" verdict. |

All four exit 0. No bundle's root index declares `okf_version` (no `index.md` has frontmatter), so v0.3 §6.2/§12.1 lets a consumer apply the root fallback to the bare path fields in `acme_retail` and `meridian_transit` (for example `resource: skills/run-on-bq.md` under `computations/`); without the fallback they do not resolve (group D). In the concepts that have a `verified` list in those two bundles, the listed `at` values are all equal to or later than `generated.at`, so §5.3 currency lowers none of their tiers (checked by script on the frontmatter text).
