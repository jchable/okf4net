---
name: spec-gap-report
description: >
  Generate a detailed Markdown report of gaps between the current upstream
  OKF spec (open-knowledge-format/open-knowledge-format, SPEC.md) and the
  OKF4net implementation, with a severity per gap and documented/intentional
  divergences called out separately from real gaps. Explicit-invocation-only
  skill (`/spec-gap-report`); a deliberately heavyweight, on-demand audit.
disable-model-invocation: true
---

# OKF spec gap report

Produces a dated report at `docs/spec-conformance/YYYY-MM-DD-okf-spec-gap-report.md`
enumerating every **atomic statement** in the current upstream OKF spec,
OKF4net's implementation status for each, and a severity — with
documented/intentional divergences called out separately from real,
undocumented gaps.

**Non-goals:** this is not a CI check, not a spec-conformance test suite (no
code or executable assertions, just a report for a human to act on), not
responsible for fixing anything it finds or for updating `ROADMAP.md`, and
it must never imply touching `tests/fixtures/` to resolve a finding — those
are snapshots of our own CLI output that the project's `CLAUDE.md` forbids
regenerating to make a test pass. The report describes gaps; closing one (without touching
golden fixtures) is a separate, human-directed follow-up.

## 1. Fetch the current spec

### 1.1 Confirm the upstream is still the live one

The spec has moved twice: `GoogleCloudPlatform/knowledge-catalog`
(`okf/SPEC.md`), then `GoogleCloudPlatform/open-knowledge-format`, then
`open-knowledge-format/open-knowledge-format`, the last known home
(checked 2026-11-30). **Each old copy still downloads fine**, so a
successful fetch proves nothing: a report against a frozen copy would
silently say that nothing changed. Before fetching, read the top of both
files of the repository below — the first move was announced in a README
only, the second in both:

```sh
REPO=open-knowledge-format/open-knowledge-format
for f in README.md SPEC.md; do
  echo "== $f"
  curl -fsSL "https://raw.githubusercontent.com/$REPO/main/$f" | head -n 15
done
gh api "repos/$REPO" --jq '{archived, pushed_at}'
```

If either file says the repository is deprecated, frozen, or moved, or
`archived` is `true`: follow the pointer, repeat this check on the new
repository until one carries no such notice, and tell the user that this
skill's `REPO` needs updating. If a notice names no successor, stop and
ask. (A `deprecated` further down is probably the §5.4 `status` value, not
a notice.)

### 1.2 Fetch at a pinned commit

```sh
SHA=$(gh api "repos/$REPO/commits/main" --jq .sha)
curl -fsSL "https://raw.githubusercontent.com/$REPO/$SHA/SPEC.md" -o <scratchpad>/SPEC.md
sha256sum <scratchpad>/SPEC.md
```

If `curl` fails (network policy, rate limit), fall back to:

```sh
CONTENT=$(gh api "repos/$REPO/contents/SPEC.md?ref=$SHA" --jq '.content')
echo "$CONTENT" | base64 -d > <scratchpad>/SPEC.md 2>/dev/null || echo "$CONTENT" | base64 -D > <scratchpad>/SPEC.md
```

(GNU `base64` wants `-d`, BSD/macOS `base64` wants `-D` — try both rather
than hardcoding one, since this fallback is most likely to be needed on
whichever platform it wasn't tested on.)

If `gh` is unavailable, fetch from `main` and say in the report that the
commit is unknown. If no fetch of the spec succeeds: stop and tell the user
— do not produce a report against an empty or partial spec.

### 1.3 Establish what changed

Extract the declared version:

```sh
grep -m1 -oE 'specifies OKF version \*\*[0-9]+\.[0-9]+\*\*' <scratchpad>/SPEC.md
```

Compare it to the latest row of `README.md`'s
`### OKF4net version ↔ OKF spec version` table. If the upstream version is
newer than what that table's latest row lists, this is **finding #1** in
the eventual report, ahead of any section-level detail — it reframes
everything else (gaps against a version OKF4net doesn't even target yet
matter less than gaps against the version it claims to support).

Also compare the fetched text with the vendored `docs/spec/SPEC.md`
(`docs/spec/README.md` gives its provenance, which may still name an older
upstream). Keep three things apart, because during an upgrade they differ:
the vendored text is the version the repository **targets**; `OkfSpec.Version`
is the version the code **declares**; and a `docs/spec/SPEC-v<x>.md` beside
the vendored copy, when there is one, is the **previous** version's text,
kept for the citations made against it. Say in the report which of the three
each comparison is made against. **Never edit or
overwrite the vendored copy here** — adopting a new version is part of the
upgrade work, not of this report. When the fetched spec has a section that
lists its changes from the previous version, use that list, breaking
changes first, as a priority checklist: every entry must be traceable to a
statement in the report. Do not rely on it alone; the textual diff can show
changes it does not mention.

## 2. Extract normative statements

Section-level comparison (§1..§13) is too coarse — a section can be
"mostly implemented" while hiding an unaddressed `MUST NOT`. Extract
**atomic statements** instead, each tagged with its nearest `§`
section/subsection anchor, using three patterns. A pure modal-keyword scan
misses real requirements, and the first two patterns together still do
(verified against the v0.3 text):

1. **Modal-keyword** sentences/list items containing `MUST`, `MUST NOT`,
   `SHOULD`, `SHOULD NOT`, `MAY`, or `RECOMMENDED`. A list under a lead-in
   carrying the keyword ("Consumers MUST NOT reject a bundle because of:",
   or §11.2's bare "Consumers:") yields one statement per item.
2. **Declarative-requirement** markers: numbered/bulleted items under a
   "conformant ... when:" / "conformant ... if:" style lead-in (§11.1), and
   inline `REQUIRED` / `**Required:**` labels (§4.1's `type` field).
3. **Plain-indicative rules** that fix observable behavior with no keyword
   at all. Examples: §3.2's "Files and directories whose names start with
   `.` are not part of the bundle", the numbered resolution rules of §6,
   §10.3's way of locating a computation, §11.2's "A null value, an empty
   string, and an empty list are the same as an absent key", and §5.3's
   list of trust tiers. No scan finds these: **read every non-informative
   subsection in full** and treat patterns 1 and 2 as a floor.

Extract all patterns from the spec **body only** — exclude anything
inside a fenced code block. §9's own worked `log.md` example embeds lines
like `## 2026-05-22` inside a fenced block; a bare heading/keyword scan
that doesn't exclude fenced ranges will misparse example content as real
spec text. Fences nest by length: a block opened with four backticks
contains three-backtick fences and closes only on a fence at least as long
(CommonMark), so a scan that toggles on every line of backticks loses
track. When identifying top-level section boundaries, anchor on
`^## [0-9]+\.` (a numbered `##` heading, this spec's actual convention),
still excluding fenced ranges, and end a section at **any** `##` heading,
so that the appendices do not fall into the last numbered one. A worked
example appendix yields no statements. An appendix of legacy fallbacks that
a numbered section refers to (v0.3: §12.1 → Appendix B) is read, its
statements filed under the referring section.

**Collapse duplicates via pointers.** §11 restates rules already stated
elsewhere almost verbatim, usually with an explicit citation — e.g. §11.2
has "MUST calculate trust tiers only from current verification events
(§5.3)", which restates §5.3's own "Consumers MUST calculate the trust tier
only from current events." A section listing changes from an earlier
version restates rules the same way and is treated the same way. When a
§11 bullet cites another
section in parentheses like this, treat it as a **pointer** to that
section's atomic statement, not a second one — only the pointed-to section
owns the classification, annotated as also gating §11 conformance (so its
severity reflects that gate, instead of creating a duplicate report row at
a different severity than its source).

This only applies when the cited section actually yields an atomic
statement to inherit into. Some §11 bullets cite a section that is
explicitly informative rather than normative — e.g. §11.2's "SHOULD show a
failed attestation, and not silently drop it (§10.5)" cites §10.5, which
the spec itself labels "This subsection is informative, not normative." A
citation to an informative-only (sub)section is **never** a pointer: it
stays as its own §11 atomic statement, because collapsing it into a
section with nothing extracted from it would silently delete the
statement rather than merely re-file it — exactly the "no silent gaps"
rule this document states under Edge cases.

§11 never collapses into one "§11: done" line: each §11.1 condition, each
§11.2 item that is not a pointer (the uncited numbered rules and each
reason a consumer must not reject a bundle included) is its own statement.

## 3. Verify against the implementation

For each atomic statement, start from `README.md`'s existing §→type
mapping table (the `## Mapping to the spec` section, headed "Spec section |
Implemented by") as an index into the codebase — e.g. §5 points at
`Frontmatter.Sources`/`Generated`/`Verified`/`TrustTier`/etc. Then actually
read the source (`src/OKF4net/*.cs` and sibling projects as relevant) and
the tests under `tests/OKF4net.Tests/` to see what the code really does —
not just that a plausibly-named type exists. The table follows the section
numbers of the version the repository implements: a section that is new,
renumbered, or retitled in the fetched spec may have no row or a misleading
one, so search the source for the behavior itself before concluding
anything. Consumers outside the core count too (the CLI, the viewer, the
agent tools, the catalog, and `producers/`, which writes bundles).

Given the volume (13 sections, 15+ source files and their tests), fan out
with the `Agent` tool: one agent per spec section (or small group of
adjacent subsections), each given that section's atomic statements plus
the relevant README table row(s), with a prompt shaped like:

> "For each of these OKF spec §N statements: [list], read
> src/OKF4net/<relevant files> and tests/OKF4net.Tests/<relevant files>
> and report, per statement: (1) a status — Implemented / Partial /
> Missing / Diverges / N/A, (2) a file:line citation **with a short
> verbatim quote of the cited code** — do not report a citation you have
> not actually read and quoted, (3) if the statement is a pointer to
> another section per the extraction rules, say so instead of
> re-classifying it."

The quoted-snippet requirement is not optional: a bare `file:line`
reference is cheap for an agent to fabricate without reading the code,
while a quoted snippet gives the synthesizing pass (and the human reading
the final report) a trivial way to sanity-check it's real. Worked example:
for §5.2's "Consumers MUST treat a bare mapping as a list with one item,"
the citation is `src/OKF4net/Trust.cs:29-35` (line numbers drift: re-read
them), quoting:

```csharp
public static IReadOnlyList<Stamp> ParseVerified(YamlValue? value) => value switch
{
    YamlMapping m => [StampFrom(m)],
    YamlSequence seq => seq.Items.OfType<YamlMapping>().Select(StampFrom).ToList(),
    _ => [],
};
```

— which is `Implemented`: a bare mapping (`YamlMapping m`) is normalized
to a one-element list (`[StampFrom(m)]`), matching the MUST.

The main thread (not a subagent) synthesizes all section agents' outputs
into the final report. Use the plain `Agent` tool for this fan-out, never
the `Workflow` orchestration tool — `Workflow` requires explicit per-session
user opt-in that this skill must not assume.

## 4. Classify each statement

Each atomic statement (after pointer-collapsing per §2 above) gets:

- **Status**: `Implemented` / `Partial` / `Missing` / `Diverges` / `N/A`
- **If `Diverges`**: sub-classify as **Intentional** (a citation exists in
  `README.md` / `CHANGELOG.md` / `docs/design/*.md` / a code comment
  explaining the choice, or in an earlier report under
  `docs/spec-conformance/`) or **Undocumented** (a real, unaddressed gap).
  **A documented reason is only as good as the text it was written
  against.** A choice recorded as a *reading* of a silent or ambiguous
  passage stops being Intentional when the fetched spec settles the
  question the other way: report it as `Diverges`, flagged as superseded,
  and cite both the old decision and the new text. Known case: S6.2-1
  resolves a bare path from the bundle root, and v0.3 §6 resolves it from
  the containing file's directory.
- **`N/A`**: for a statement with no meaningful implementation surface for
  a *library* — e.g. §5.5's "Omit `stale_after` when no review date is
  known. Do not invent one." is authoring guidance for whoever writes a
  concept (still check that no code of ours invents one). Use
  sparingly — only when there is genuinely no code-level counterpart, not
  as an escape hatch for statements that are merely hard to verify.
- **`Partial` vs. `Diverges`/Undocumented** (the two easiest to confuse):
  `Partial` means the implementation is on a trajectory toward the
  statement but doesn't fully satisfy it yet (parsed but not validated, or
  validated with only a `Warning` where the spec's `MUST` implies harder
  enforcement) — a plausible next PR closes it without changing existing
  behavior. `Diverges`/Undocumented means the implementation actively
  conflicts with the statement, not merely does less of it — closing it
  would require *changing* existing behavior. When in doubt, default to
  `Partial`: `Diverges` is the stronger claim and needs unambiguous
  evidence of conflicting (not just incomplete) behavior.
- **Severity**:
  - **Critical** — breaks §11 conformance (a §11.1 bundle condition, or a
    §11 consumer `MUST`/`MUST NOT` statement that is not itself a pointer,
    keyword-less rules for absent or oddly shaped values included). A
    validator that **rejects** what §11 declares conformant breaks it just
    as one that accepts what §11 forbids. This also covers a statement in its own (non-§11) section that is the target of
    a §11 pointer per §2 above — it takes Critical severity because it
    gates §11 conformance, even though the section it's filed under is
    outside §11.
  - **Major** — a `MUST`/`SHOULD` outside §11 whose violation changes
    observable behavior
  - **Minor** — a `MAY`, an edge case, or a cosmetic/informative-only
    divergence
  - `N/A`-status statements carry no severity.

## 5. Write the report

Before writing the report, spot-check the citations: re-read 3-5 cited
`file:line` ranges spread across different sections and confirm the quoted
snippet in each matches the real file at that location. This is what makes
the §3 quoted-snippet requirement actually load-bearing — a snippet that's
never checked back against the source is no better than a bare citation.
Correct or drop any citation that doesn't check out before finalizing the
report.

Write a Markdown file at
`docs/spec-conformance/YYYY-MM-DD-okf-spec-gap-report.md` (date = the day
the report is generated), containing, in order:

1. A summary block: the upstream repository, commit, `sha256` and spec
   version compared against, the OKF4net version/commit compared, counts by
   status × severity, and every (sub)section that yielded zero atomic
   statements under §2's three-pattern rule — so a reader can tell "nothing normative here by design" apart
   from "not examined."
2. The version-drift finding from §1 above, if any — first, before any
   section-level detail.
3. Per-section detail: each atomic statement, its status, severity, and
   citation (spec §, `file:line` with the quoted snippet from §3 above,
   and — for `Diverges`/Intentional findings — the doc/comment citing the
   reason).

Do **not** commit the report. Write the file, then tell the user it's
ready and let them decide whether to commit it — consistent with this
project's rule that commits only happen on explicit request.

Never suggest editing `tests/fixtures/` to resolve a finding, even for a
`Diverges` finding that involves v0.1-covered behavior — `CLAUDE.md`
forbids regenerating those snapshots to make a test pass.
Describing a gap is this skill's job; how (or whether) to close one is a
separate human decision.

## Edge cases

- **Spec fetch failure** (both the raw fetch and the `gh api` fallback
  fail): abort with a clear error, no partial report.
- **Upstream moved again**: §1.1 above. Never fall back to an older home,
  or to the vendored copy, to get a report out.
- **Spec structure changes** (more/fewer top-level sections than today's
  13, renumbering): §2 above already parses section boundaries dynamically
  (`^## [0-9]+\.`, excluding fenced ranges) rather than assuming exactly
  13 sections, so this stays correct as the spec evolves.
- **A statement with no obvious code location**: report it as `Missing`
  rather than silently skipping it — no silent gaps in the report.
