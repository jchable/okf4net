# Serve large bundles with compact and evictable bodies (#153)

## Contract

The default load keeps its UTF-16 bodies and its #151 estimate, preflight, refusal order and exception. Existing hosts get the same scores, diagnostics and output bytes. A host may opt into compact resident bodies (M2) or compact bodies with eviction (M3). M3 keeps the whole concept graph and all validation information. It can serve a bundle whose bodies exceed the ceiling if the skeleton fits. It still refuses a skeleton that exceeds the ceiling.

OKF v0.3 §3.1–§3.2 and §11.1 still determine membership, §4 determines the parsed body, §5.1 and Appendix B.1 determine provenance, §6 determines links, and §§8–11 determine reserved files, computation and validation. These rules apply before eviction. Retrieval policy changes how already-loaded text is kept and searched.

The provider seam (§6), #152 (§§3.2–3.6), and #151's implementation and recorded ruling establish the current contracts. This checkout has no separate #151 design under `docs/superpowers/specs`. `CLAUDE.md`, `MemoryCeilingTests` and `SnapshotMemoryCalibrationTests` specify the current accounting and refusal behavior. [Provider seam](2026-10-07-bundle-provider-seam-design.md), [#152 design](2026-11-03-async-bundle-provider-design.md), [#151 implementation](https://github.com/jchable/okf4net/commit/f6d2ce75d309ea1ffbb3f8df6cf667a5087994e5).

## Host and document API

The following are phase 2 signatures. Existing signatures remain available. All new public members get XML documentation.

```csharp
// OKF4net.Providers
public enum BundleBodyStorageMode { Compact = 0, Evictable = 1 }
public enum BundleBodySearchMode { Exact = 0, Fast = 1 }

public sealed record BundleBodyOptions
{
    public BundleBodyStorageMode Storage { get; init; } = BundleBodyStorageMode.Compact;
    public BundleBodySearchMode Search { get; init; } = BundleBodySearchMode.Exact;
    public long? MaxCacheBytes { get; init; }
}

// Added to BundleLoadOptions
public BundleBodyOptions? BodyOptions { get; init; }

// Added to BundleObject. The existing constructor initializes it to version.
public BundleObjectVersion? BodyReadVersion { get; init; }

// OKF4net. Added to OkfDocument
public bool TryGetBody([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? body);
public ValueTask<string> GetBodyAsync(CancellationToken ct = default);
public ValueTask<OkfDocument> MaterializeAsync(CancellationToken ct = default);
public ValueTask<SanctionedComputation> ComputationAsync(CancellationToken ct = default);

// OKF4net.Viewer. Added to SiteModel
public static ValueTask<ViewerSite> BuildAsync(Bundle bundle, CancellationToken ct = default);

// OKF4net.Catalog. Added to KnowledgeCatalogOptions
public Func<KnowledgeCatalogSource, BundleBodyOptions?>? BodyOptionsFor { get; init; }
```

| Configuration | Behavior |
| --- | --- |
| `BodyOptions == null` | #151 load and exact search. A ceiling remains optional. |
| `Compact` | Keep all parsed concept bodies as UTF-8. Refuse when the compact image exceeds the ceiling, if set. |
| `Evictable` | Require a positive `MemoryCeilingBytes`. Use the residual ceiling for cached bodies, further capped by optional `MaxCacheBytes`. Zero forces every evictable body out. |

Reject unknown enum values, a negative cache cap, and a cache cap or FAST with `Compact`, before provider I/O. Use `ArgumentOutOfRangeException` for invalid values and `ArgumentException` for invalid combinations. A cache cap above the residual ceiling is valid. If there is room for every body, keep every body and use exact scoring even with FAST selected. The host can pass the same `BundleLoadOptions` to an existing `BundleHandle` shared by tools, context and `OkfBundleKnowledgeSource`. The catalog composes `BodyOptionsFor` with `MemoryCeilingFor` in the same source-open path and error handling. These are host options. Catalog manifests, CLI arguments and MCP environment variables gain no settings in this phase.

`Body` remains a synchronous `string` property without `[Obsolete]`. It returns an available body, decoding a resident UTF-8 buffer as needed, or throws `InvalidOperationException` with the fixed message `The concept body is not resident. Use GetBodyAsync.` It does neither I/O nor a synchronous wait on a pending flight, even on a filesystem provider. `TryGetBody` returns false with a null output on a miss. An available empty body returns true and an empty string. `GetBodyAsync` tests cancellation even on a hit and may complete synchronously. An evicted body is re-read only from the snapshot that created the document. The scoped break applies to callers opting into eviction and to synchronous operations that actually require a missing body.

`MaterializeAsync` supplies a detached, string-backed document for existing synchronous text APIs (`Serialize`, `Links`, `Citations`, `Sources`, equality). Preserve the document's frontmatter and parse metadata with the same shallow frontmatter semantics as the source. It may return the original when it is already string-backed. Callers own the resulting text and copies. Synchronous helpers on an evicted document continue their existing metadata-only branches and otherwise reach the explicit `Body` refusal. Equality keeps its reference and frontmatter short-circuits and refuses if it needs missing text. Capture the ordinal string hash of the parsed body at load so `GetHashCode` stays stable through eviction and agrees with a materialized document. Use the hash for negative comparisons only. `ComputationAsync` shares the current §10.3 selection logic, reads a body only for the existing inline branch, and keeps file-based sanctioning and execution checks intact.

## Loading and accounting

`Bundle.LoadAsync` and the synchronous entry points still use `LoadCoreAsync`. Keep the existing provider scope, version-before-listing rule, bounded listing, validation of the whole key tree, strict decoder, permissive classification and key-order publication. `OkfDocument.HasConformantType`, `Frontmatter.Present`, `YamlValue.AsList`, the YAML parser and link/path resolution remain the authorities. A skipped file retains only its current classification, syntax hints or parse problem, and existing key/version bookkeeping. Invalid UTF-8 still uses the opening-fence distinction. The read and body storage design applies to accepted concepts. Reserved files are handled separately below.

1. Parse one ordered, bounded window at a time in the two opt-in modes, retaining at most `Limits.MaxConcurrentRequests` prefetched results (one for the sync load). Drop each consumed result from the window. Never hold a second corpus of decoded text. The legacy declared-length preflight remains exactly as it is. A listed object length is no longer a retained-cost lower bound after opt-in. Before reading, use only irrevocable new-mode charges known from the key tree. As each key is consumed, check that the running non-evictable charges can still fit.
2. Scan body links once, before releasing the text. Capture body validation findings here in M3. Encode the **parsed** body with strict UTF-8 into an exact-length array. Use the same body extraction from `OkfDocument.Parse` (shared `FrontmatterEnvelope` and line-joining rules) for rehydration. Retain the scalar facts needed to extract the same slice and apply the same normalization on a pinned re-read, or call the extracted shared routine on that text. Do not retain the source file string, a slice backed by it, or a duplicate decoded body in the document. Standalone constructors, parse/build APIs and writer input stay string-backed, including arbitrary .NET strings they already accept.
3. Keep IDs, paths, YAML and parse metadata, accepted and rejected keys, versions, diagnostics, links, backlink/replacement indices, executable-resource survey and root metadata in the skeleton. Run the existing resource survey and finish resolving links and validation before publication. Update the charge as each retained component becomes known, trimming cache entries as the remaining budget falls. The initial LRU admits bodies in the existing concept order, newest at the tail. A body too large for the available cache is skipped, including when the cache is zero. When an object has no safe re-read token, its compact body is mandatory resident storage and counts in the skeleton. If mandatory charges alone exceed the ceiling, throw the existing translated memory-ceiling exception, with the charge that crossed it. A failed refresh keeps the previous image.
4. Finish the skeleton charge and compute the final cache capacity. If the total full-body charge fits, require all bodies resident at publication. Running mandatory charges grow monotonically, and the admission pass cannot have discarded an entry if the final full set fits. In this case immutable compact slots can remain permanently resident. Otherwise use the generation's LRU. A miss larger than the fixed capacity can be served to the caller and is immediately eligible for collection after that caller releases it.

`Internal/SnapshotMemory` is the only accounting implementation. Keep the existing legacy formula and use the same components for the new representations, replacing the full-source UTF-16 term for accepted compacted concepts with a conservative charge for retained frontmatter text and a charge for the actual UTF-8 body allocation. Add calibrated components for the new retained state, including key/version and selector strings, per-document slots, validation records, collection capacity and LRU bookkeeping. Preserve existing alias, expanded-tag, name and link charges. Charge new-mode parse problems, reserved validation and resource state by what stays reachable. An incremental charge must be booked before securing storage reachable from the snapshot. Include field links added after parsing in the final ceiling check.

```text
S = estimated bytes for everything held outside the evictable cache
L = memory ceiling, C = optional host cache cap
capacity = min(L - S, C ?? (L - S))     # Evictable, after S <= L
cache charge = sum(aligned byte-array allocation + cache entry overhead)
EstimatedMemoryBytes = S + current cache charge
```

Charge an array header, aligned allocated length, and entry/index storage including capacity retained after removes. Use per-concept cache slots plus recency indices, with fixed slot memory in `S` and the allocated byte arrays charged on admission. Count an allocation once. Use checked or saturating arithmetic without overflow bypasses. `EstimatedMemoryBytes` is a point-in-time read for M3 and stays constant for resident images. Separate read/build buffers, in-flight decoding, query results, excerpts, render models and retained old images are outside this per-image estimate. The #151 refresh allowance is still one new image plus the current one. An evictable document can keep its generation's body store alive, so long-lived document references can retain earlier caches. The read degree and object size bound still matter for peak memory, including the S3 transport buffer. There is no process heap or shared budget guarantee.

### Keeping validation exact

The existing validator reads three concept-body inputs and also reads reserved files and probes resources live. A snapshot of every diagnostic string taken at load would freeze `stale_after` at the wrong time. M3 builds an ordered validation plan using the same validation rules. At parse time invoke the existing scanners and extractors for unmatched footnote IDs (§5.1), conventional headings (§4.2), the legacy citations warning (Appendix B.1), and inline-computation presence and outline limits (§10.3). Keep the findings or the booleans needed by their original validation slots. Drop inline code after testing its presence. Retain neither unneeded heading lists nor body text for validation. The same helpers take a string on the legacy path.

Finish the normal §11 validation pass at load for M3, substituting those prepared findings at the original call sites. Run §6.2 probes and reserved-file validation against this generation while it is being built. Share the root index read used for metadata, including its failure outcome, so root metadata and its validation describe the same read. Use the existing index/log parsers and error typing. Preserve finding order, severity, code, path, key and message, including the key-stamping and final broken-link pass. Keep the ordered static findings plus a marker at each `ConceptStale` insertion point. `Validate` and `ValidateAsync` on an M3 image resolve these markers from the requested clock on each call. The rest of the report is generation data, including the §6.2 and reserved-file findings. The provider's existing nontransactional listing and loading semantics still apply across objects. A later storage edit belongs to the next published image.

Charge findings and marker storage to `SnapshotMemory` during plan construction, dropping temporary body findings as they are consumed. A global provider failure while preparing validation prevents publishing the opt-in image. File-local index/log findings remain diagnostics as today. The legacy and Compact validation timing, error classification and live reserved-file behavior remain as today. Audit, graph and backlinks continue reading the resident frontmatter and resolved links, independent of body availability.

## Pinned reads and lifetime

Attach to each evictable slot its admitted `BundleKey`, initial `BundleObject.Version`, and `BodyReadVersion` if different. The latter is a provider-issued opaque value accepted in the existing `IBundleProvider.ReadAsync(key, expected, ct)` argument. In-memory, embedded and filesystem providers can keep the constructor default. Existing forwarding decorators pass through the object and expected argument. Any decorator that reconstructs a `BundleObject` must copy `BodyReadVersion`, including null. No interface member, provider-wide mutable token map or extra HEAD/list request is needed.

On a cache miss use the admitted key only, with the same dot exclusion and `Bundle.IsKeyAllowed` check as `ReadResourceTextBoundedAsync` and the provider's strict path guard. Send the captured expected token through the single bounded `Bundle.ReadTextAtAsync` core. Extend its internal result so the load can capture the selector alongside the canonical content version, keeping existing callers as projections. On re-read also compare the returned canonical version with the snapshot's version before decoding/extracting or publishing the body. The provider contract must report the version of the bytes actually delivered. Preserve stream disposal, byte counting, strict UTF-8 and bounds on every attempt. Cache admission occurs only after successful validation of the read and extraction of the same §4 body.

| Backend | Conditional read and mismatch |
| --- | --- |
| Filesystem | Reuse the existing `ReadAsync(expected)` exact-name and strict confinement checks and comparison against the SHA-256 of bytes actually read. There is no historical filesystem read. If the file differs or disappears, classify as refresh needed even if mtime and size still match. No bytes from that read reach the caller. |
| Embedded | The provider's existing expected-content check pins immutable resources. Use the same bounded read path. |
| S3 | Today `ReadAsync` always sends an unconditional GET then verifies the canonical SHA-256 token. Keep that contract for legacy callers, writes and sanctioned resources. On the initial GET capture an opaque selector from the **same response** as the bytes. Prefer an actual immutable VersionId over a quoted strong ETag and use the latter if the version ID is absent or `null`. If neither is admissible, return a null body selector. On an M3 miss send the captured VersionId as the GET version or the captured ETag as `If-Match`. Require the returned bytes to match the initial canonical version even if a backend ignores a condition. |

S3's current `PinningHandler` admits only an empty read query or `x-id=GetObject`. Introduce a structured read expectation in its existing operation context. Permit only the intended `versionId` query, decoded once and exactly equal to the expected opaque value, optionally with the exact existing `x-id`. Admit exactly the expected `If-Match` on an ETag read. Preserve the existing endpoint, bucket, key, credential, deadline, redirect and bound checks. Reject duplicate, ambiguous, malformed or unexpected selectors and headers. Capture response metadata before `BoundingHandler` strips non-MD5 ETags for SDK interoperability. Bound and validate selector text, bind the token to its key, and keep it out of model text. Keep the canonical digest in the body selector so the provider can classify a success with different bytes as a mismatch. A 412, missing pinned object/version, delete marker or returned conflicting version is a mismatch. Permission, malformed response, timeout and integrity errors stay explicit failures. A versioned request denied by the store does not retry as an unconditional request. Validate the SDK wire spelling on the pinned minimum and latest configured versions and the supported real stores. M3 expands a narrow S3 read path, so guard counter-tests are a release gate.

A changed or disappeared body surfaces as `BundleVersionMismatchException` from `GetBodyAsync`. Other failures keep the existing load/resource exception distinctions. A strict-decoder failure, oversized read or provider error cannot become a successful score or a blank body. Only a mismatch marks the snapshot as needing refresh. Remember that condition for the key in its existing bounded slot, to avoid retrying an impossible pin. A transient failure leaves the slot retryable. Cancellation belonging to a caller propagates as cancellation.

Each published `Bundle` owns its skeleton, cache and per-key flights. `BundleHandle` attaches a generation-bound mismatch callback before its existing atomic image publication. The callback weakly references the handle, compares the current image by identity under the same short publication gate and invalidates once for that image. The next `GetCurrentAsync` uses the existing reload obligation even under Manual. A late old-image miss cannot invalidate its successor, and a failed reload leaves the obligation pending. A directly loaded `Bundle` has no handle. Its caller gets the typed mismatch and must acquire a new image. A request never retries on a new image partway through.

At most one provider body fill per generation runs at a time initially. Under the cache gate, check residency and the single active flight. Join its result for the same key, or await its end and retry the gate decision for another key. An unrelated flight's failure cannot become this key's failure. If none is active, publish the new flight under the gate before starting I/O. Clear it on every outcome after any cache admission. A same-key waiter receives the shared body even with a zero cache. Never hold a lock across I/O or an `await`. Waiting uses the caller's token. As with reload, the started shared fill uses no one caller's token. A caller cancelling neither cancels another waiter nor leaves detached queued work. Provider timeouts still apply. The completing flight validates the version, admits the body under the LRU byte budget, and wakes waiters asynchronously. If the candidate exceeds the budget, waiters can still consume the validated body directly from the flight. Its decoded result is not retained by the cache. LRU touches, eviction, and charging use the same cache gate. Refresh may complete while old requests are still serving their image.

## Search and reporting

```csharp
// OKF4net
public enum ConceptBodySearchIssueKind { RefreshNeeded = 0, Unavailable = 1 }
public sealed record ConceptBodySearchIssue(ConceptId ConceptId, ConceptBodySearchIssueKind Kind);
public sealed record ConceptSearchCoverage(
    bool UsesEvictableBodies, int ScoredWithoutBody, IReadOnlyList<ConceptBodySearchIssue> Issues);
public sealed record ConceptSearchHit(ScoredConcept Match, string? Excerpt);
public sealed record ConceptSearchResult(IReadOnlyList<ConceptSearchHit> Hits, ConceptSearchCoverage Coverage);

// Added to ConceptSearch
public static ValueTask<ConceptSearchResult> SearchAsync(
    Bundle bundle, string query, string? tag = null, bool includeExcerpts = false, CancellationToken ct = default);

// OKF4net.Catalog. Added to KnowledgeSearchResult and KnowledgeDiagnostic
public ConceptSearchCoverage? BodyCoverage { get; init; }

// Append to KnowledgeDiagnosticCode
// BodySearchCoverage, BodySearchRefreshNeeded, BodySearchUnavailable
```

Share query splitting, tag filtering, the score function and result ordering with the synchronous `ConceptSearch.Search`. There is one implementation of the scoring weights. Split on whitespace, retain repeated terms, use `OrdinalIgnoreCase` substrings of title (3), joined tags plus a space plus description (2), and parsed body (1). Empty/whitespace tag means no tag filter. A nonblank tag is an exact case-insensitive tag filter. Keep only positive scores and order by descending score, then ascending `ConceptId`, with stable original order for identical keys. A blank query performs no scoring or I/O and reports zero. The existing sync method requires all eligible bodies it examines to be resident and uses the same explicit refusal as `Body` on a miss.

**EXACT.** Obtain each eligible body's text before scoring. Scan sequentially and release it after scoring and the optional excerpt. Expect one provider read per cold eligible concept, including ones whose metadata score is zero. On the first unavailable required body in candidate order, return no ranked hits and one typed issue for its concept. Count zero scored without a body. This distinguishes failure from a completed zero-hit query. A caller cancellation throws. An unsolicited provider cancellation is an unavailable read. On a stable generation, eviction does not affect scores, hit order or tie-breaking.

**FAST.** Take one logical view of residency per query. Under the cache gate, inspect and score the eligible bodies against that view without awaiting, reloading or touching LRU order. Sort after releasing the gate. Use the full score for available bodies and title plus joined tags/description for misses, including zero scores. The decision depends only on the generation, query, filter and cache contents at that point. Warming the cache can change a later ranking. Count one omission for each eligible miss, even if it would not appear in the final top window. A key already marked changed appears as `RefreshNeeded` in the ordered issue list and is still counted if scored metadata-only. FAST searches initiate zero concept body reads. Holding the gate for this CPU scan is an explicit 0.9.0 tradeoff. Measure its effect on other readers before shipping.

Extract excerpts from the same body used to score. FAST misses have a null excerpt. Keep the existing first matching folded line and the existing behavior on all-resident images. For an image with evictable bodies, limit returned excerpts to 512 UTF-16 code units after the existing folding and matching, with a final ellipsis on truncation and no split surrogate pair. This bounds excerpt retention for complete catalog lists even when a matching line spans an object. Match the full line before clipping. Remain in the one `ConceptSearch.Excerpt` implementation. Excerpt limits do not change scores. Preserve the catalog's empty excerpt projection for a null excerpt. On legacy tool searches, continue extracting only shown excerpts from resident documents. On M3 tool and catalog searches, compute wanted excerpts on the scoring pass to avoid a second GET.

The scorer and catalog source return typed coverage, including zero for an executed complete search. `UsesEvictableBodies` denotes a snapshot with an active LRU, including one whose cache happens to be warm. `KnowledgeSearchResult.BodyCoverage` is null for a source that did not search or a third-party source with no coverage contract. At the presentation boundary emit the following closed vocabulary through `ModelTextBuilder`, formatting counts invariantly and providing no keys, provider messages, tokens or endpoints in these lines.

| Condition | Model text |
| --- | --- |
| An evictable image was searched, or coverage is incomplete | `Concepts scored without their body: {N}.` |
| Any issue is `RefreshNeeded` | `Concept body changed since the bundle was loaded. Refresh required.` |
| Any issue is `Unavailable` | `A required concept body could not be read. Search unavailable.` |

Legacy and all-resident complete output omits the zero line to preserve existing bytes. Counts still travel in the typed result. Show the coverage line even on a FAST miss-only query, or if truncation, lifecycle filtering or source weighting removes every hit. On EXACT failure do not render the ordinary “No results” wording. Use one internal agent formatter for these lines. Keep the existing folding/fencing of titles, queries, excerpts and full bodies and the existing result-family diversification.

| Surface | Projection |
| --- | --- |
| `OkfBundleTools.SearchAsync` (`okf_search`) | Capture one bundle, get coverage, then use its skeleton to format ranked hits and replacements. On EXACT failure print only the coverage and failure lines. Use the same result for no hits and for the diversified top 20, with their existing labels when the search completed. |
| `OkfContextProvider` direct | Acquire the snapshot once. Pass it to score and detail formatting. For the M3 root block, pin the index to the version and selector captured during validation. An absent index uses the snapshot listing. An unavailable or changed index uses the same snapshot listing and the fixed line `Root index unavailable at the loaded version. Showing the bundle listing.` A version mismatch also requests refresh. Keep the existing live root browse path on resident defaults. Separate the internal detail path from the registered observation-checking tool so it never registers a write observation. A selected hit can cause a pinned read outside ranking, up to the configured injection limit. A mismatch or read failure skips that block and adds the corresponding fixed diagnostic. Keep the scoring count. On the M3 path include the status lines ahead of content, accounting for their token cost before final assembly. A status that alone exceeds a positive budget takes precedence over content. Zero-budget behavior stays as today. |
| `OkfBundleKnowledgeSource` / `FileMemoryStore` | Await the shared scorer. Return the ranked passages and `BodyCoverage`. Emit a diagnostic with the same `BodyCoverage` for every evictable search, even with zero misses. Use `BodySearchUnavailable`, `BodySearchRefreshNeeded`, then `BodySearchCoverage` as precedence. A complete resident search has no coverage diagnostic. Memory scopes keep their resident load options and current tier ordering. |
| Grouped/fused resolvers and scoped `OkfContextProvider` | Preserve per-source coverage diagnostics, including when a source contributes zero passages and alongside `SourceStale`. Suppress the aggregate `NoMatches` diagnostic when body coverage was incomplete and there were no hits. The model context currently drops catalog diagnostics. Consume these typed body diagnostics from both knowledge and memory, sum omission counts over searched sources reporting coverage diagnostics, and emit the fixed lines once before passages. Preserve typed per-source counts in catalog diagnostics. A successful scoped response made entirely from resident-default sources keeps its current bytes. |

## Body reader inventory and migration

The issue's count was an estimate. On the phase 1 base, `rg -n '\.Body\b' src producers samples tests` gives 245 token matches on 236 lines in 40 files. There are 28 executable, qualified `OkfDocument.Body` reads across 11 `src` files, plus three across two producer source files. This excludes writer/builder inputs whose body is already a string property of a different type, XML references, and unqualified uses in `OkfDocument`. The line references below are from that base.

| Source sites | Phase 2 migration |
| --- | --- |
| `OKF4net/ConceptSearch.cs:108` | Explicit body input to the single scorer. Async acquisition or FAST residency view. |
| `OKF4net/Validate.cs:753,858,1036` | Prepare the concept findings before eviction. `:1209,1210` use a local parsed index and stay synchronous inside the existing async validator. |
| `OKF4net/BundleConceptWriter.cs:1093,1696,2734,2758,2782` | Keep local parsed or constructed documents resident. Edits continue using fresh provider reads and existing conditioned writes. Never substitute a cached body for the write base. |
| `OKF4net/IndexGenerator.cs:597`; `OKF4net/Internal/FrontmatterEdit.cs:111,127,160,1175` | Keep local parsed or constructed documents resident. Body edits, index generation, and read-back checks keep their existing seams. |
| `OKF4net.Agents/OkfBundleTools.cs:665,2391` | One pinned async body read for details and the scorer's excerpt for M3 search. Keep registered observations and existing expected-version checks. Publish observations only after successful body read. |
| `OKF4net.Catalog/FileMemoryStore.cs:218`; `OKF4net.Catalog/OkfBundleKnowledgeSource.cs:171` | Use the scorer's excerpt and coverage. |
| `OKF4net.Cli/OkfCli.cs:1090,1143,1145,1193` (two at 1193) | Keep direct isolated `parse` and `fmt` operations resident. Neither uses an evictable document. |
| `OKF4net.Viewer/SiteModel.cs:133,139` | Acquire once per concept and pass the body through the existing display projection and site display budget. `BuildAsync` awaits pinned reads with cancellation. `Build` shares the projection and uses the resident accessor, with explicit refusal. `okf-render` still loads a resident bundle and needs no new switch. An async mismatch fails site construction before a caller can write a mixed site. |
| `OKF4net/OkfDocument.cs:701` and unqualified references at `:135,140,173,178,195,206,207,216,382,515,571,578,647,707` | Backing storage and construction, syntax hints, serialization, scanning, inline computation, equality and hashing. Keep the body-text routines shared as described above. |
| `producers/src/OkfProducer.Core/Generation/BundleWriter.cs:116,1857`; `producers/src/OkfProducer.Cli/GenerateRun.cs:658` | Generated or locally parsed resident documents. Retain synchronous access. |

`HtmlWriter.cs:797` reads `ViewerPage.Body`, which is already projected text. The five `ConceptGenerator.cs` occurrences are builder calls. `ListingWalker.cs` and `BoundingHandler.cs` read or set HTTP captures. No sample has a direct access. Indirect reads also matter. `Bundle.cs:572,1810` scans raw links before eviction or uses the supplied link scan. The validator's `UsesLegacyCitations` call at line 808 becomes a prepared finding. `AttestationOrchestrator.CaptureAsync` and agent computation calls at `OkfBundleTools.cs:1849,2146,2188` use the shared async selection or an existing metadata/pinned-file check where sufficient. Propagate inline read failure into the existing capture/tool failure boundary. Keep conditionally pinned executable-file reads and the current prohibition on running legacy inline code. The writer and CLI also use `Serialize` and the CLI uses `Links` and `Citations` on resident documents.

### Existing test accesses

Keep the assertions on existing resident and locally built documents. Add opt-in tests alongside them. The producer's `Generation/` paths below are under `producers/tests/OkfProducer.Tests`. Other rows are under `tests/OKF4net.Tests`. These are qualified property references after excluding builder calls and S3's separate `TransportBoundsTests` HTTP captures. The list includes other body-bearing test records so the audit can be reproduced without guessing the receiver type.

| Test files | Lines |
| --- | --- |
| Producer `CliTests.cs` | 1706 |
| Producer `Generation/CheckTests.cs` | 216, 815 |
| Producer `Generation/CodeConceptGeneratorTests.cs` | 39, 55, 65, 96, 107, 145, 186, 189, 246, 289, 290, 324, 500, 508, 517, 567, 584, 611, 615, 635, 653, 673, 691, 710, 711, 740, 758, 772, 787, 802, 817, 830, 849, 862, 873, 893, 917, 918 |
| Producer `Generation/ConceptGeneratorTests.cs` | 24, 330, 343, 357, 373, 398, 426, 447, 549 |
| Producer `Generation/ContainmentTests.cs` | 49, 50, 51, 52, 62, 70, 73, 82, 98, 114, 133, 134, 151, 160, 166, 178, 179, 225, 226, 227, 228, 253, 276, 277, 308, 400, 433, 452, 470, 490, 549 |
| Producer `Generation/DeterminismTests.cs`, `LiftedMarkdownAgreementTests.cs`, `PruningTests.cs` | 159, 170, 171, 179, 198 / 161, 188 / 1268, 1296 |
| `AbsentValueTests.cs`, `SingleItemListTests.cs`, `IncompleteEntryTests.cs` | 130 / 146 / 240, 244 |
| `Agents/ContextProviderIntegrationTests.cs`, `Agents/ReadConceptFrontmatterRoundTripTests.cs` | 137, 138 / 78 |
| `Agents/OkfContextProviderMemoryTests.cs` | 152, 153, 154, 155, 156, 187, 190, 191, 192, 193, 194, 195, 217, 218, 219, 224, 259, 284, 285, 286, 320, 321, 354, 384, 385, 431, 443, 444, 506, 514, 515 |
| `BundleConceptWriterLockTests.cs`, `BundleConceptWriterRetryTests.cs`, `BundleConceptWriterTests.cs`, `BundleConceptWriterTrustTests.cs` | 156, 327 / 512, 772 / 86, 131, 197, 345, 714, 879, 888 / 258 |
| `BundleTests.cs`, `ChangeLogTests.cs`, `CliParseFmtInfoTests.cs`, `OkfDocumentBuilderTests.cs` | 276 / 135 / 255 / 23, 230 |
| `Catalog/FileMemoryStoreProviderTests.cs`, `Catalog/OkfBundleKnowledgeSourceTests.cs` | 35, 36 / 218 |
| `DocumentTests.cs` | 25, 30, 63, 81, 97, 105, 142, 227, 261, 293, 372, 592, 597 |
| `FrontmatterEditTests.cs` | 62, 184, 392, 397, 418, 443, 495, 514, 517, 597, 679, 730, 850, 859 |
| `FrontmatterEnvelopeTests.cs` | 24, 46, 50, 64, 73, 96, 115, 216, 270, 279 |
| `Providers/BundleProviderLoadTests.cs`, `Providers/LoadOrderTests.cs`, `Providers/ParallelLoadTests.cs`, `Providers/SyncBridgeTests.cs` | 34, 360 / 120 / 97 / 80 |
| `RecordVerificationTests.cs` | 60, 880, 1402 |
| `Viewer/PageHeadTests.cs`, `Viewer/PageModelTests.cs`, `Viewer/SiteModelTests.cs` | 103 / 72 / 123 |

## Phase 2 order and acceptance

Start each step with the named failing test and observe the expected failure before implementing. Keep phase 2 commits independently testable. Read the base and candidate fixtures in place. Golden tests and fixture bundles are read-only for this issue.

1. **Compaction.** Add `BundleBodyOptions`, `BundleBodyStorageMode`, `BundleBodySearchMode` and `BundleLoadOptions.BodyOptions`. Add compact storage, common body extraction and new-mode charges. Start with `CompactBodyTests`, `DocumentTests`, `FrontmatterEnvelopeTests` and `MemoryCeilingTests`. Check identical parsed body and serialization, BOM/fence/blank-line rules, CRLF and lone CR, ASCII, non-ASCII including supplementary characters, empty bodies, equality and hash, and a ceiling that refuses the legacy image but accepts the compact image. Retain the legacy preflight and largest-bound regression tests. Measure data before fixing new constants.
2. **Resident validation.** Add `EvictableValidationTests` for ordered full finding and graph/backlink/audit equality with the resident baseline, using the same fixed clock, across malformed/non-concept inputs, §6.2 paths, reserved files, legacy citations, nested Markdown, and both §10.3 forms. Shift the clock without reloading. Use a provider recording reads to show zero concept and reserved reads for post-load M3 validation, including after a file changes. Establish parity before adding eviction. Check the existing `GoldenParityTests` and `MachineOutputTests` without changes.
3. **Snapshot storage.** Add the cache, `BodyReadVersion`, document access APIs, and handle invalidation. In `EvictableBodyTests`, force a zero cache and a cache that holds just one body. Check exact LRU promotion/admission, no decode retention, empty vs absent, oversized cache entry bypass, typed mismatch from a decorating provider, same-size filesystem edits, missing/rejected keys, overlong/invalid UTF-8 reads, strict revalidation and returned-version disagreement. `BundleHandleAsyncTests` and new `BodyCacheConcurrencyTests` use gated completions with no timing assumptions. Assert one read for overlapping same-key misses, independent waiter cancellation, cancellation before admission, shared provider failure/retry, budget under concurrent admissions, and refresh during a read with the old generation held. Remove the version check or merge the generations as counter-proofs. Confirm a failed reload leaves the old image and a subsequent access retries the obligation. Use the isolated `SnapshotMemoryCalibrationTests` below before claiming M3 can meet a ceiling.
4. **S3 pins.** Extend `ProviderS3ClientTests`, `GuardTests` and `S3IntegrationTests`. Test concrete outbound conditional requests, a pinned older version, opaque ETag, a 412, missing version, permission failure, an ignored condition returning changed bytes, and the existing unconditional reads and integrity behavior. Exercise the request-guard admission at the minimum and latest SDK, plus the real-store matrix and the existing S3 AOT job. No SDK bump or runtime dependency.
5. **Scoring and excerpt parity.** Add the public `ConceptSearch.SearchAsync` and result types. Extend `ConceptSearchTests` and add `EvictableConceptSearchTests`. Before changing the scorer, capture expected ordered `(id, score)` via the existing search on the representative Acme Retail, GA4 and v0.3 fixture corpora. Compare resident, compact and zero-cache EXACT over the same read-only corpora and queries. Include a body-only short substring such as `rev` in `revenue`, whitespace and repeated terms, Unicode case handling, field conjunctions, tags, ties, empty/no-match queries and family diversification. Pin expected scores independently for discriminating examples so two calls to the new core cannot agree on a regression. Check one read per eligible cold concept, FAST zero reads and exact expected title/tag/description-only ranking, positive and zero-score omissions, fixed residency under concurrent fills, and no fabricated results on mismatch or a provider failure.
6. **Consumers.** Introduce `KnowledgeCatalogOptions.BodyOptionsFor`, `BodyCoverage` on the two catalog result types and the three enum values, then migrate tool, context, catalog, viewer and computation consumers. Extend `OkfSearchTests`, `OkfContextProviderTests`, `OkfContextProviderScopedTests`, `OkfBundleKnowledgeSourceTests`, `CatalogHandleTests`, `FileMemoryStoreProviderTests`, `SiteModelTests` and `AttestationOrchestratorTests`. Assert model text with zero hits, budget truncation, mixed sources, mismatches and refresh interleaving. Keep control characters and provider errors out of the model lines. Check `SiteModel.BuildAsync` byte parity and failure before output. Retest observation gating and pinning of sanctioned files.
7. **Docs and release gate.** Replace the design-only #153 changelog note with the user-facing behavior and scoped migration. Update the core README load and memory section with a complete host example and the single-image bound, the catalog README with per-source configuration and coverage diagnostics, the S3 README with conditional GET behavior and permissions for pinned versions, and the viewer docs with the async projection guidance. Run Release build (zero warnings), format verification, affected test classes, and the CI-filtered suite. Run the S3 guard jobs above. Run the non-.NET viewer/embedded guards if their code changes. A semantic snapshot change, fixture edit, additional public break or spec divergence needs maintainer arbitration before work proceeds.

For retained-memory calibration, extend the existing non-parallel collection. Warm up, hold the image while measuring `GC.GetTotalMemory(true)`, release it across the existing no-inline boundary, prove the weak reference died, and keep the smallest of three deltas. Keep the provider independently alive. Use the existing Windows/Linux tolerance for representative shapes and its macOS ruling. Keep legacy cases and constants. Add body-dominated ASCII and Unicode, short bodies/header overhead, large keys/selector tokens, warning-heavy documents, many resolved links, reserved-file findings, and zero/partial/full caches. Measure before and after reversible fill/eviction and distinguish steady state from peak. Assert the estimate never crosses the configured ceiling and conservatively covers measured retained bytes for targeted new boundary cases, while the established representative tolerance still holds. Demonstrate a body-dominated image accepted at a ceiling the resident compact version refuses, and a skeleton-only overshoot that still refuses. A failed bound triggers a correction to the formula or retention model.

## Alternatives and release risks

Plain UTF-8 is the M2 representation. ASCII-dominated bodies can approach half the previous **body payload** size. Short strings, CJK-heavy bodies and frontmatter/graph-heavy bundles can see less benefit or a larger estimate. Decode one body at a time. Defer compression. It adds CPU, bounded decompression and calibration work, with especially uncertain value on the search hot path.

A word index changes the result for `rev` versus `revenue`. Substring-preserving n-grams or suffix structures can cost more than the bodies. Keep the substring scorer. Cold EXACT scans perform up to one remote GET per eligible concept, and the initial load already reads every concept. Benchmark representative and body-dominated corpora with realistic backend latency, cache sizes and concurrent requests. Report loads/searches, p50/p95 latency, GETs, bytes, CPU, peak allocations and retained heap. FAST moves work to metadata and deliberately loses body-only matches from cold candidates. Disclose that loss even when no hits survive.

M4 local disk spill could reduce repeat network traffic for EXACT but adds a second store carrying bundle text. It would require owner-only permissions, strict link/confinement checks on the cache directory and each read/write, crash and quota cleanup, identity/version naming and tenant isolation. Pinned provider reads are sufficient for correctness. Defer disk spill. Partial subtree loading and shared budgets across sources remain outside #153.

M3 should wait beyond 0.9.0 if the skeleton/validation charge leaves too little cache on representative bundles, if cold EXACT is unusable for the intended remote workload, if FAST's cache gate stalls other consumers, or if conditional S3 reads cannot pass the pinning and SDK guard matrix. Measure before deciding. Cut compression, disk spill and performance tuning first. If still blocked, ship the separately testable opt-in M2 stage and defer M3 as a whole, keeping #151 refusal. Shipping a silent approximate mode or an unpinned re-read would break the contract.

## Rulings after design review (binding; they override anything above that disagrees)

The review of this design (code-checked at 080a5fd5) found one blocking and several important defects. The maintainer's orchestrator ruled as follows. The phase-2 order below replaces "Phase 2 order and acceptance".

1. **No S3 selector, no VersionId, no If-Match, no `BodyReadVersion`, no `PinningHandler`/`BoundingHandler` change (review C1).** A re-read is the existing `ReadAsync(key, expected, ct)` with `expected` = the snapshot's canonical version token of that object. Every provider already compares the canonical SHA-256 of the bytes actually read and refuses a difference (filesystem `FileSystemBundleProvider.ReadAsync`, S3 `S3BundleProvider.ReadAsync`); `Bundle.ReadTextAtAsync` returns the version of the bytes delivered. A change or disappearance is a mismatch (`BundleVersionMismatchException`), never mixed content. S3 pays a full GET per miss; a denied or unconditional request widening of the request guard does not happen. Old step 4 (S3 pins) is deleted. The `S3` rows of the "Pinned reads" table and the paragraph after it no longer apply.
2. **Handle invalidation (review I1).** `BundleHandle` publishes the image with a `Volatile.Write` outside `_gate`. The mismatch callback therefore: fires at most once per image (an `Interlocked` flag on the `Bundle`); invalidates only when `ReferenceEquals(Volatile.Read(ref _image), thatImage)`; a benign extra reload when it loses the race against a publication is accepted and must be pinned by a test. Do not move publication under `_gate` unless a test shows a lost invalidation.
3. **No validation at load (review I2).** The "Keeping validation exact" design (prepared findings, `ConceptStale` markers, reserved-file and §6.2 probes at load, a global provider failure preventing publication) is DELETED. `BundleValidator.Validate`/`ValidateAsync` stay live as today. On an Evictable image `ValidateAsync` obtains each body it needs through `GetBodyAsync`, one concept at a time, releases it after the three body-dependent checks (unmatched footnotes §5.1, conventional headings §4.2, legacy citations Appendix B.1, inline computation presence §10.3), and gives byte-identical findings to the resident baseline (parity test, fixed clock). Cost is stated in the docs: one pinned read per concept per validation. The synchronous `Validate` on an Evictable image refuses with the fixed message `The concept body is not resident. Use ValidateAsync.`. Load itself keeps scanning links once before the text is released (graph, backlinks, audit stay exact and body-independent).
4. **Accounting and preflight (reviews I3, I4, minor).** In Compact and Evictable modes BOTH the legacy declared-length preflight (`OfObject(length)`) and the parallel-prefetch `OfText` stop are replaced by the new-mode accounting (charge by what is retained: UTF-8 body bytes for Compact, none for an evicted body, the cache charge when admitted); the legacy path is untouched. A per-link-character term (UTF-16 bytes of `Text` and `Target`) is added to `SnapshotMemory` for the two new modes only, with long-link calibration shapes before constants are fixed. `EstimatedMemoryBytes` becomes a computed property in Evictable mode; the constructor ceiling check tests the skeleton S only, never S plus cache.
5. **FAST scoring (review I5).** Take the residency view under the cache gate by copying the references of the immutable UTF-8 arrays and residency flags only; release the gate; decode and score outside it. No lock is held during a decode or a score.
6. **Fill model (review I6).** Per-key flights (same-key callers share one read), at most `Limits.MaxConcurrentRequests` fills in progress (a semaphore), no global single flight. A fill runs under no caller's token and is bounded by the provider's own request timeout (documented); a caller cancelling only stops waiting. An unrelated flight's failure never becomes another key's failure.
7. **Deterministic synchronous refusal (review I7).** A document created by an Evictable load ALWAYS refuses `Body` with the fixed message and `TryGetBody` returns false, whatever the LRU holds (no behaviour that depends on cache state); `GetBodyAsync` and `MaterializeAsync` are the access paths. Compact documents are always resident: `Body` decodes (ArrayPool-backed, see 8) and never refuses. The synchronous `ConceptSearch.Search` and `SiteModel.Build` refuse on an Evictable image with a message naming the async member. `Equals`/`GetHashCode` NEVER throw: equal frontmatter and, for Compact documents, ordinal-equal bodies; for evictable documents, reference equality or (same bundle key and same version token and equal frontmatter), since the version token is the canonical content hash of the whole file; the hash code uses frontmatter plus the version token.
8. **M2 cost gate (review I8).** Decoding goes through one internal helper that decodes into a pooled `char` buffer for scorers and validators (no per-call string allocation on search and validation), and a string only when a caller needs one. Stage A reports measured search and validation time and allocation on the representative corpora before/after, in the CHANGELOG-free design notes; a search regression above 25 % on an all-ASCII corpus blocks the stage.
9. **Option validation (review I9).** `BundleBodyOptions` is validated eagerly: `BundleHandle`'s constructor and `Bundle.LoadAsync`/`Load` validate before any provider I/O and throw `ArgumentException`/`ArgumentOutOfRangeException` that the handle does NOT wrap as a provider failure (validated at construction); the catalog validates the result of `BodyOptionsFor` in its source-configuration step and reports a configuration diagnostic (never `SourceUnavailable`).
10. **Public API ships with its stage.** Stage A publishes only `BundleBodyStorageMode.Compact` (single member) and no search or cap options. `Evictable`, `BundleBodySearchMode`, `MaxCacheBytes`, `GetBodyAsync` over evictable documents, `MaterializeAsync`, `ConceptSearchCoverage` and the catalog members ship in stage B (EXACT) and stage C (FAST). Inventory counts in "Body reader inventory" are an underestimate (290 tokens on 280 lines in 57 files); the `src` list of 28 executable reads in 11 files stands, and the audit is re-run by the stage that migrates each site.
11. **Smaller points.** Retained validation messages no longer exist (ruling 3). Excerpts of an Evictable image are clipped to 512 UTF-16 code units and the "Concepts scored without their body" line is always present for it, while Compact and legacy output stay byte-identical: say so in the README. The viewer `okf-render` keeps loading resident bundles; `SiteModel.BuildAsync` ships in stage B.

### Phase-2 order (replaces the order above)

- **Stage A — Compact bodies (M2).** `BundleBodyOptions { Storage = Compact }` on `BundleLoadOptions`; compact storage in `OkfDocument` (UTF-8 array, shared body extraction, pooled decode, captured hash); new-mode accounting and preflight (ruling 4); calibration; refusal-then-accept test at a ceiling; ordered-parity of `ConceptSearch`, validation and the CLI outputs between resident and Compact over the Acme Retail, GA4 and v0.3 corpora; the behaviour-neutral `ConceptSearch.SearchAsync` + coverage types over resident images (score parity). No consumer migration needed because `Body` stays synchronous.
- **Stage B — Evictable bodies, EXACT search (M3).** `Evictable`, cache (LRU under the residual ceiling), per-key flights, `GetBodyAsync`/`MaterializeAsync`, mismatch exception and handle invalidation (ruling 2), `ValidateAsync` over evictable images (ruling 3), EXACT `SearchAsync` consumed by `okf_search`, `OkfContextProvider`, `OkfBundleKnowledgeSource`/`FileMemoryStore`, `okf_read_concept` and computation reads, viewer `BuildAsync`, `KnowledgeCatalogOptions.BodyOptionsFor` and catalog coverage diagnostics.
- **Stage C — FAST search.** `BundleBodySearchMode.Fast`, the residency-view scorer (ruling 5), coverage reporting and the model-text lines, consumers' wording, measured gate effect.
Each stage ends with the release gate (Release build with zero warnings, format, the affected test classes, the CI-filtered suite, `SnapshotMemoryCalibrationTests` alone, producers solution) and must leave defaults byte-identical. If stage B proves unsafe or too costly, ship stage A alone and defer B/C with the CHANGELOG saying so.

## Stage A measurements

Windows x64, .NET 10.0.16, Release. Set `OKF_MEASURE_COMPACT=1` and run
`dotnet test OKF4net.sln -c Release --filter FullyQualifiedName~CompactBodyMeasurements --logger "console;verbosity=detailed"`.
The benchmark replicates the existing bundles in memory and runs the same queries
against both representations. The ASCII projection replaces non-ASCII characters
in the Acme Retail Markdown with question marks. Each time and allocation is a
per-operation median across seven warmed batches. Allocations come from
`GC.GetAllocatedBytesForCurrentThread` and include the search results and the
live validator's provider work. Estimated bytes are for one loaded image.

| Corpus | Concepts | Storage | Search (ms) | Search (B) | Validate (ms) | Validate (B) | EstimatedMemoryBytes |
| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: |
| Acme Retail | 1800 | Default | 1.601 | 1708176 | 97.569 | 352176880 | 19886400 |
| Acme Retail | 1800 | Compact | 1.339 | 1708176 | 104.512 | 352180396 | 19244400 |
| Acme Retail (ASCII) | 1800 | Default | 1.701 | 1708176 | 88.320 | 352176816 | 19870000 |
| Acme Retail (ASCII) | 1800 | Compact | 1.764 | 1708176 | 88.910 | 352176852 | 19236400 |
| GA4 | 1800 | Default | 1.423 | 1567392 | 65.754 | 283084784 | 18864400 |
| GA4 | 1800 | Compact | 1.379 | 1567392 | 68.418 | 283084784 | 16514000 |
| v0.2 fixture | 2000 | Default | 0.853 | 1202576 | 23.757 | 130018256 | 10808000 |
| v0.2 fixture | 2000 | Compact | 0.788 | 1202576 | 23.542 | 130018256 | 12086000 |
| v0.3 fixture | 2000 | Default | 1.058 | 1222568 | 29.693 | 135240864 | 10392000 |
| v0.3 fixture | 2000 | Compact | 0.963 | 1222568 | 30.801 | 135244376 | 11689000 |

Compact search took 3.7% longer on the all-ASCII projection, within the 25%
gate, and allocated the same number of bytes. The two replicated fixture
bundles have short bodies and many replicated reserved-file entries. Their
compact estimates also charge those entries and retained graph link text,
which outweigh the body savings.

`SnapshotMemoryCalibrationTests` ran in isolation with 1,000 documents per
new shape. The empty-body difference was 24,000 bytes for the compact arrays.
The short and long links added 11,984 retained bytes per document, including
3,992 bytes of body array growth. The remaining 7,992 bytes over 3,996
added link characters yielded 2.00 bytes per character.

| Shape | Default measured (B) | Compact measured (B) | Compact estimate (B) |
| --- | ---: | ---: | ---: |
| Empty bodies | 1324600 | 1348600 | 1556000 |
| ASCII bodies | 17348576 | 9348576 | 9556000 |
| CJK bodies | 9348576 | 11328192 | 11556000 |
| Supplementary-character bodies | 11348576 | 10348576 | 10556000 |
| Short retained links | 1964600 | 1948576 | 1958000 |
| Long retained links | 17943712 | 13932576 | 13942000 |

## Stage B measurements

Windows x64, .NET 10.0.16, Release. Set `OKF_MEASURE_EVICTABLE=1` and run
`dotnet test OKF4net.sln -c Release --filter FullyQualifiedName~Measure_exact_search_with_simulated_read_latency --logger "console;verbosity=detailed"`.
The benchmark replicates Acme Retail four times in memory (36 concepts) and
searches for `revenue` with excerpts. Each pinned provider read requests a
2 ms `Task.Delay`. The timing includes the Windows timer's scheduling
granularity. The first search starts from load-time admission and the second
search immediately repeats the query on the same image.

| Cache cap (B) | First search (ms) | First provider reads | Repeat search (ms) | Repeat provider reads | Estimated image (B) |
| --- | ---: | ---: | ---: | ---: | ---: |
| 0 | 557.016 | 36 | 551.796 | 36 | 354784 |
| 32000 | 547.953 | 36 | 555.386 | 36 | 384992 |
| Residual (all bodies fit) | 0.109 | 0 | 0.068 | 0 | 419616 |

The partial cache held the last entries visited. Each sequential pass displaced
those entries before reaching their positions again. The full cache was warm
as soon as the image finished loading.

`SnapshotMemoryCalibrationTests` ran alone. Each shape holds the provider
alive independently and uses the smallest retained-heap delta from three
measurements after a warm-up. The array comparison assumes an aligned 24-byte
array header. The largest observed extra retained cost was 96.18 B per slot
across the calibration runs. The estimate charges 112 B per slot, including
its recency links and flight reference, and 32 B plus aligned payload per
cached array.

| Shape | Concepts | Cache cap (B) | Estimated image (B) | Measured retained heap (B) |
| --- | ---: | ---: | ---: | ---: |
| ASCII | 1000 | 0 | 1644512 | 1404808 |
| ASCII | 1000 | 4016000 | 5660512 | 5416808 |
| ASCII | 1000 | 9000000 | 9676512 | 9428808 |
| Unicode | 1000 | 0 | 1644512 | 1390624 |
| Unicode | 1000 | 16000000 | 15676512 | 15428808 |
| Empty bodies and long keys | 1000 | 0 | 3148512 | 2692832 |
| Graph, reserved files and executable surveys | 500 | 0 | 2565812 | 2321336 |

## Stage C measurements

Windows x64, .NET 10.0.16, Release. Set `OKF_MEASURE_EVICTABLE=1` and run
`dotnet test OKF4net.sln -c Release --filter FullyQualifiedName~with_simulated_read_latency --logger "console;verbosity=detailed"`.
This uses the Stage B corpus (36 Acme Retail concepts), `revenue` query with
excerpts, and 2 ms simulated provider latency per read. The first pass starts
from load-time admission and includes first-use overhead. The second pass
immediately repeats the query. These are elapsed times from one run.

| Cache cap (B) | Mode | First (ms) | Repeat (ms) | Reads (first / repeat) | Omissions (first / repeat) |
| --- | --- | ---: | ---: | ---: | ---: |
| 0 | EXACT | 42.049 | 50.785 | 36 / 36 | 0 / 0 |
| 0 | FAST | 0.887 | 0.056 | 0 / 0 | 36 / 36 |
| 32,000 | EXACT | 40.896 | 44.560 | 36 / 36 | 0 / 0 |
| 32,000 | FAST | 0.148 | 0.122 | 0 / 0 | 19 / 19 |
| Residual (all bodies fit) | EXACT | 0.309 | 0.228 | 0 / 0 | 0 / 0 |
| Residual (all bodies fit) | FAST | 0.458 | 0.215 | 0 / 0 | 0 / 0 |

The gated concurrency test holds one FAST query immediately before decode.
Another FAST query and a pinned fill can both complete during that pause.
The first query still scores the resident array it captured before the fill
evicted it. A later query scores the newly admitted body.

Ruling: A fully resident FAST view goes through the shared scorer with every
body present and reports zero omissions. The catalog retains the Stage B
diagnostic precedence for unavailable bodies, refresh requests and omissions.

## Integration with incremental publication (#179)

Ruling: A handle can derive an image after its own write only with the
default load options, which omit `BodyOptions`. With Compact or Evictable
storage, even a handle with `publishOwnWrites: true` invalidates before the
commit callback. The next access reloads in the configured body mode.

The handle publishes the image and tracks the required generation in one
compare-and-swap state. The body mismatch callback still runs at most once
per image and checks the current bundle by identity before invalidating.
Publication between that check and invalidation can cause one extra reload.
The derivation compare-and-swap requires the state it reserved, so an
intervening invalidation keeps its reload pending.
