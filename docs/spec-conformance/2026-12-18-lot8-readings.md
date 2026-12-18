# OKF v0.3 lot 8 readings, 2026-12-18

- **§5.2, generated content.** okfgen treats the source commit that supplies the
  generated content as its last meaningful change. It records that commit's
  UTC committer time as `generated.at` in `overview.md` and every `code/` concept.
  The overview also records the SHA in `x-okfgen-revision`. With no readable HEAD,
  the producer omits both fields. Uncommitted edits can contribute to the output,
  so the timestamp and verification currency only see those edits after they are committed.
- **§3.2 and §11.2, concept membership.** The shared absence rule covers null,
  empty text, and empty lists. An empty mapping also fails the non-empty `type`
  requirement for membership. Zero, `false`, and non-empty mappings qualify as
  present values even though §4.1 asks producers to write a string.
- **§8.1, bundle version.** The recommendation to declare a version applies to a
  producer generating the whole bundle. okfgen opts into `okf_version: "0.3"`
  when the root index has no frontmatter. Index regeneration preserves all
  existing root frontmatter, including any prior declaration.
