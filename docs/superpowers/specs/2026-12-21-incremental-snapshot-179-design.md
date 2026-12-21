# Incremental snapshot updates (#179)

A `BundleConceptWriter` sharing a handle checks the resident image's token
under its write lease before committing. After the commit, the handle reserves
the single-flight slot and leaves a reload pending while it verifies the write.
It reads the fresh bundle token **before** one bounded listing (#142 D15 a).
All other objects must match the saved names, lengths, and versions or
modification times where reported. For the written key, the listing must
show the written length and match any available object-version or commit
timestamp evidence. A deletion requires the key to be absent. The image
records the fresh bundle token.

The loader and derivation share the tree validator, Markdown classification
(OKF v0.3 §3.2 and §4), link and replacement construction (§5.4, §6 and §12.1),
metadata parser (§8.1), and executable-resource survey (§10.3). Derivation
parses and scans only the changed Markdown and shares the other concept
instances. It resolves graph edges against the new tree and reuses equal
outbound and backlink lists. This covers links to newly created, removed and
reclassified targets, including directory and legacy root-relative resolution.
It rebuilds index and log key lists (§8–§9), parses the new root index text,
and carries forward saved resource observations when they still apply. The
same memory estimator charges both paths for the listing, parsed object state
and executable-resource observations.

Publication atomically replaces the whole image and only succeeds at the
generation the derivation reserved. An explicit `Invalidate()` racing the
write keeps its reload obligation. Cancellation, inconclusive evidence,
unavailable state that would require reading an object, and verification or
derivation exceptions all leave the reload pending. This optimization
currently uses the default load configuration. Writers without a handle
leave refresh to the host. Bulk index regeneration continues to invalidate
after the operation, including after a partial pass.

The provider's token and listing define what the handle can observe. As with
a skipped policy refresh, an external edit that keeps a name, length and
reported modification time unchanged can stay invisible. The filesystem
test preserves those facts while changing another file's bytes. The derived
image retains the old concept and a forced reload sees the edit.

The equivalence test runs 100 seeded sequences each over a filesystem
provider and its counting decorator. It checks every commit against a
separate full load, checks unchanged concept identity, and verifies that the
derivation opens no objects. The sequences cover adds, updates, deletes, a
case-only rename in two commits, links, replacement and other path fields,
computation and attester resources, invalid frontmatter, membership changes,
and root and nested reserved files.
