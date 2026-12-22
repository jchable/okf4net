# OKF v0.3 lot 7 readings

These are the 2026-12-18 rulings for the v0.3 upgrade. The upstream
questions are drafts for the maintainer to review and send in lot 8.

- **Q1 · Reserved-file severity (§8, §8.1, §9, §11.1).** Definitional
  requirements and MUST rules produce errors, including subdirectory index
  frontmatter, log frontmatter, invalid log dates and unreadable reserved
  files. Descriptive format produces warnings, including ungrouped index
  and log entries, duplicate or out-of-order log days, and bad root
  metadata shape. This follows the spec's modal wording and keeps the
  conformance verdict stable for departures from the illustrated format.
  **Upstream question.** Which of these format findings should make a
  bundle fail the §11.1 requirement that reserved files agree with §8 and §9?
- **Q2 · Discovery (§2, §8.1).** `okf-mcp` keeps `okf_version` as its
  sole automatic discovery marker. §2 defines a bundle root and leaves
  discovery policy to the consumer. Requiring a marker avoids attaching a
  writable server to an unrelated documentation directory. An explicit
  path or `OKF_BUNDLE_ROOT` can select an unmarked bundle. Lot 8 covers
  generating the marker.
  **Upstream question.** May automatic discovery require `okf_version`
  when the server also accepts an explicit root?
- **Q4 · Execution evidence (§10.3).** The reference container host captures
  and pins the sanctioned code, carries values separately through the binder,
  and gives the executor the captured text. The SQL wrapper echoes the text
  it received as `executed_sql`, so comparing that field with the sanctioned
  text cannot fail under this host. Independent comparison against an
  engine-attested expanded artifact remains a documented divergence.
  **Upstream question.** What evidence should a driver-bound runtime use for
  §10.3 when the engine exposes neither executed nor compiled SQL?
  [Container demo receipt caveat](../../bundles/README.md)
