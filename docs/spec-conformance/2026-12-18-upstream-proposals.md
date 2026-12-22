## Draft for the OKF4net maintainer

I propose sending these replies and questions upstream after the v0.3 review.

- **#166 · Concept ID characters.** §2 defines the ID as the bundle path
  minus `.md`, and §6 defines UTF-8 percent encoding for destinations. Lot 6
  preserves the stored spelling, including spaces, accents and punctuation
  permitted by the provider. Links encode path segments when needed. This
  answers the identifier question as it was asked for v0.2.
- **#167 · Relative path base.** §6 resolves a bare path from the directory
  of the containing Markdown file and a leading slash from the bundle root.
  Lot 6 applies the §12.1 fallback to missing file-relative path fields in
  older or undeclared bundles. Markdown body links use only the §6 rules.
- **Q1 · Reserved-file conformance.** Which structural deviations from §8
  and §9 should fail §11.1? We currently report prohibited frontmatter and
  invalid log dates as errors. We warn about entries outside sections or day
  groups and about duplicated or out-of-order log days.
- **Q2 · Discovery without a marker.** May automatic discovery require
  `okf_version` even when a root `index.md` with other metadata identifies
  the bundle under §2 and §8.1? Our server accepts unmarked bundles with an
  explicit root, and the marker constrains automatic writable discovery.
- **Q4 · Execution evidence (10.3-6).** What evidence satisfies §10.3 for a
  driver-bound runtime whose engine exposes neither executed nor compiled
  SQL? Our reference host pins the sanctioned text and binds values
  separately. Its `executed_sql` receipt echoes the supplied text, so that
  comparison provides no independent evidence of the engine’s artifact.

Re-check [upstream PR #51](https://github.com/open-knowledge-format/open-knowledge-format/pull/51) at release for changes to
its status and the draft v0.4 JSON schemas.
