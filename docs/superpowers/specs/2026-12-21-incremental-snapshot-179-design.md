# Incremental snapshot updates (#179)

By default a `BundleConceptWriter` sharing a handle invalidates it after a
commit, before the callback. The next access reloads under the existing
policy. Default handles retain no derivation state, make no verification
walks and keep the original memory estimate.

Hosts may opt in with `new BundleHandle(provider, publishOwnWrites: true)`
for providers whose object reads are expensive relative to one listing.
The writer checks the resident image's token before committing. After the
commit, the handle reserves the single-flight slot and leaves a reload
pending while it verifies the write. It reads a fresh bundle token before
one bounded listing (#142 D15 a). Both listings must provide a version or
modification time for every entry used by the snapshot. A name and length
alone could miss an external edit that the fresh bundle token already
includes. Unchanged objects must match their saved listing facts. A
written key must match the written length and the reported object version
or commit timestamp. A deletion requires the key to be absent. The image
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
same memory estimator charges a derived image and an opted-in full load
for their listing, per-object Markdown and link state, and executable-resource
observations. The legacy constants are kept for the default estimate.
An opted-in load discards the derivation state if the listing does not
provide sufficient evidence.

Publication atomically replaces the whole image and only succeeds at the
generation the derivation reserved. An explicit `Invalidate()` racing the
write keeps its reload obligation. Cancellation, inconclusive evidence,
unavailable state that would require reading an object, and verification or
derivation exceptions all leave the reload pending before the callback
runs. Publication is available with the default load configuration on
writable providers. Writers without a handle
leave refresh to the host. Bulk index regeneration continues to invalidate
after the operation, including after a partial pass.

Ruling: Incremental derivation requires default body storage
(`BodyOptions` omitted) as part of the default load configuration.
Compact and Evictable images retain no write-publication state. On a
committed write, the handle invalidates before the callback, and the next
access loads a fresh image in the configured storage mode.

The provider's token and listing define what the handle can observe. As with
a skipped policy refresh, an external edit that keeps a name, length and
reported modification time unchanged can stay invisible. The filesystem
test preserves those facts while changing another file's bytes. The derived
image retains the old concept and a forced reload sees the edit.

The equivalence test runs 200 seeded sequences split between a versioned
in-memory provider and its counting decorator. It checks every commit
against an opted-in full load, checks unchanged concept identity and verifies
two token reads and one verification listing per commit. Creating a key
also uses the writer's existing safety listing. Concept writes, atomic body
appends, verification stamps and log appends use the real writer. The
sequences use direct storage commits for deletes, invalid or untyped
Markdown and index changes, which the concept writer cannot produce.
Coverage includes a case-only rename, NFC and NFD twins, names with spaces,
`#` and Unicode, self links, replaced and linked concept deletion, cycles
and removal of deprecation, and §12.1 executable resource fallback for
version 0.2 and undeclared bundles. A link to `sub` changes from Missing to
Directory when a child is created. The explicit directory destination
`sub/` classifies as Directory throughout.

## Retained memory

The calibration measures the managed heap with each image alive and again
after releasing it, using three measurements per load configuration and the
smallest retained size. It subtracts the default image's measured size
from the opted-in image's measured size to isolate publication state. Short
and long asset names set the listing and character charges. Comparing
versioned assets with Markdown isolates the saved object state. One-link,
link-heavy and external-link shapes measure the saved scans, including
strings that a default graph drops. Missing and pinned resource shapes
give the probe and read charges. The test requires the extra estimate to
cover the measured delta with at least 10% margin and checks the combined
model on 100 copies of ga4 with listing versions enabled.

## Write and reload cost

Publication does one token read before each eligible commit, then one
token read and one listing after it. The two token walks, listing, key-tree
validation, graph work and resource survey all run under the writer lease.
The normal writer and the selected refresh policy still do their own work.

Windows x64, .NET 10 Release build, 3,000 small concepts, updating one
existing concept with `BundleConceptWriter.WriteConceptAsync`. Each mode
warmed up with three write/access pairs and timed twelve more pairs using a
`Manual` handle. The delayed counting provider delegates to the same
filesystem with an asynchronous `Task.Delay(2 ms)` before each object
read and the default concurrency of 16 on reload. The observed mean delay
was 12.0 ms across reload reads and 7.7 ms on the opted-in writer's
individual reads on this Windows run.

| Provider | Publication | Write (ms) | Next access (ms) | Total (ms) |
|---|---|---:|---:|---:|
| Filesystem | Off | 15.91 | 341.54 | 357.45 |
| Filesystem | On | 384.70 | 0.00 | 384.70 |
| Counting filesystem with delayed reads | Off | 20.63 | 2,736.23 | 2,756.86 |
| Counting filesystem with delayed reads | On | 303.85 | 0.00 | 303.86 |

The delayed provider counted 3,001 object reads, one listing and one
token read per write/access pair with publication off. With publication
on it counted one object read, one listing and two token reads per pair.
On the bare filesystem the extra 368.79 ms per write exceeded the 341.54 ms
reload it could avoid. With the delayed provider, the 283.22 ms extra per
write breaks even when about 10.4% of writes would otherwise trigger their
own 2,736.23 ms reload. This compares the write premium to the next-access
saving. Workloads that batch writes before reading can amortize the default
reload. The repository's S3 provider is read-only.
