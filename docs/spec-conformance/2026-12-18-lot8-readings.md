# OKF v0.3 lot 8 readings, 2026-12-18

- **§5.2, generated content.** okfgen treats the source commit that supplies the
  generated content as its last meaningful change. It records that commit's
  committer timestamp in UTC in `overview.md` as `generated.at`, alongside its
  SHA in `x-okfgen-revision`. With no Git HEAD available, the producer uses the
  run time and omits the revision. Uncommitted edits can contribute to the output.
- **§8.1, bundle version.** The recommendation to declare a version applies to a
  producer generating the whole bundle. okfgen opts into `okf_version: "0.3"`
  when the root index has no frontmatter. Index regeneration preserves all
  existing root frontmatter, including any prior declaration.
