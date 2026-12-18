# OKF v0.3 lot 8 readings, 2026-12-18

1. **R-a — Log day headings (§9).** Every top-level level-two heading in
   `log.md` is read as a day heading. A heading such as `## Notes` produces
   `LogDateInvalid` because that level defines the date groups in the log.
   **Upstream question.** Should §9 explicitly reserve all top-level level-two
   headings for dates?
2. **R-b — Legacy fallbacks (§12.1, Appendix B.1).** The declared version gates
   only the path fallback. The legacy `timestamp` can still supply a change
   date when `generated` is absent, and the `# Citations` fallback still works
   in a bundle declaring 0.3. A legacy change date can only restrict which
   reviews count as current. Reading legacy citations can surface a warning
   and grants no trust.
   **Upstream question.** May consumers keep these two compatibility reads
   under later version declarations when they only lower trust or warn?
3. **R-c — Network-path references (§6).** A leading `//` is external because
   URI references use it to introduce an authority. In-bundle root paths
   begin with a single slash.
   **Upstream question.** Should §6 explicitly distinguish the two prefixes?
4. **R-d — Timestamp precision and leap seconds (§5).** The timestamp reader
   keeps up to seven fractional digits, the precision of .NET ticks, and
   truncates further digits. It reads `23:59:60` as the next midnight because
   the runtime cannot represent a separate leap-second instant.
   **Upstream question.** What precision and normalization should consumers
   use when these timestamps are compared for trust or freshness?
5. **R-e — Legacy citation syntax (Appendix B.1).** The legacy reader recognizes
   `[N] ...` lines under `# Citations`. Markdown bullet and ordered lists stay
   body prose because the fallback recognizes the historical numbered marker.
   **Upstream question.** Does the appendix's “list” refer specifically to
   `[N] ...` lines?
6. **R-f — Asset-only directories (§8).** The generator has long listed a
   directory containing only non-Markdown files as `dir/index.md`. It keeps
   the directory visible but writes no index there because there are no
   concepts to list. §8 allows the `subdir/` spelling.
   **Upstream question.** Should an index link directly to the directory when
   there is no child index?
7. **R-g — Host-supplied attestation captures (§10.2, §10.5).** A capture
   produced by `Capture` requires a readable in-bundle attester.
   `RunCapturedAsync` also accepts a hand-built capture without attester
   source text because the host is trusted to supply the captured inputs.
   **Upstream question.** Is a trusted host allowed to supply an attester
   out of band when consuming a pre-built capture?
8. **R-h — BOM on a root index (§4, §8.1).** A leading byte-order mark
   prevents the opening fence from matching exactly. The root index's
   metadata becomes available again when the BOM is removed.
   The companion code task adds a validation warning for the displaced fence.
   **Upstream question.** Should consumers strip an initial UTF-8 BOM before
   matching the opening fence, or warn about it and require repair?
9. **R-i — Generated content (§5.2).** okfgen uses the source commit as its
   proxy for the last meaningful change. It records the committer time in UTC
   as `generated.at` in `overview.md` and in every `code/` concept, and the SHA
   in the overview's `x-okfgen-revision`. With no readable Git HEAD it omits both
   fields. Uncommitted edits can contribute content beyond the recorded commit,
   so the timestamp (and verification currency) only follows them after a commit.
   **Upstream question.** Is the commit timestamp sufficient for a generated
   bundle, and how should a producer date output that includes uncommitted edits?
10. **R-j — Bundle version (§8.1).** A producer generating the whole bundle
    knows which version to declare. okfgen opts into `okf_version: "0.3"`
    when the root index is new or has no frontmatter. General index
    regeneration preserves any existing frontmatter and leaves an implicit
    version implicit by default so the §12.1 path fallback remains available.
    **Upstream question.** Should §8.1 distinguish creating a bundle from
    regenerating an index for an existing bundle?
11. **R-k — Markdown in index descriptions (§8).** Generated entries fold
    titles and descriptions to one line. The title is escaped where needed
    to preserve its enclosing link. Descriptions keep their Markdown,
    including links, because line folding is enough to keep them in the
    same list item.
    **Upstream question.** Are inline links and other inline Markdown valid
    in the description after the entry's primary link?
12. **R-l — Concept membership (§3.2, §11.2).** The shared absence rule covers
    null, empty text and empty lists; for membership an empty mapping also
    fails the non-empty `type` requirement. `0`, `false` and non-empty mappings
    qualify as present values although §4.1 asks producers to write a string.
    **Upstream question.** Is a non-text `type` a conformant concept type?
