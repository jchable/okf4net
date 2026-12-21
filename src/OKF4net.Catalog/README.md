# OKF4net.Catalog

A catalog of [Open Knowledge Format (OKF) v0.3](https://github.com/open-knowledge-format/open-knowledge-format/blob/main/SPEC.md)
knowledge bundles for .NET: a hot-reloadable `catalog.json` manifest naming
one or more bundles as *sources*, and a resolver that searches every enabled
source and returns results grouped by source.

**OKF** is the Open Knowledge Format — a directory tree of markdown files with
YAML frontmatter (see [OKF4net](https://www.nuget.org/packages/OKF4net) for
the format core). `catalog.json` is **not** an OKF concept and is not part of
the OKF spec: it is an **OKF4net manifest**, a small piece of catalog
configuration that points at OKF bundles from the outside. Nothing about the
manifest format is portable to another OKF implementation.

This package references only `OKF4net` (the format core) — no third-party
runtime dependencies.

## What it does

- **Loads and validates `catalog.json`.** `FileKnowledgeCatalog` parses the
  manifest, validates every enabled source's `path` against the catalog root
  (rejecting absolute paths, paths that escape the root, missing directories,
  and reparse points in between), and publishes the result as an immutable,
  versioned `KnowledgeCatalogSnapshot`. An invalid *initial* manifest throws
  `CatalogException` (fail-fast at startup).
- **Hot-reloads, best-effort.** A debounced `FileSystemWatcher` on the
  manifest file triggers automatic reloads. This is best-effort only — OS/
  filesystem/container layers can miss or duplicate watcher events. Call
  `IKnowledgeCatalog.ReloadAsync()` directly whenever you need a reliable,
  synchronous guarantee that an edit has been picked up. A reload is
  errors-as-data: a malformed or invalid replacement manifest leaves the
  current snapshot untouched and records the reject reasons in
  `LastReloadDiagnostics` instead of throwing.
- **Searches every enabled source, with a selectable ranking strategy.**
  `IKnowledgeResolver` fans a query out across every enabled
  `KnowledgeCatalogSource` (using the same `ConceptSearch` scorer the
  `OKF4net.Agents` tools use). How the results come back is your choice:
  - `GroupedBySource` (default) — each source's own ranked results
    concatenated, source by source, in priority order. No fusion or dedup.
  - `Merged` — one cross-source ranking by descending score, with priority
    as a tie-break only.
  - `PriorityWeighted` — one cross-source ranking by source priority first,
    score only within a priority tier.

  Both merged strategies also collapse two manifest entries that resolve to
  the same storage (the provider's id: the same directory for the filesystem,
  trailing separator aside; searching that bundle once, not twice) and accept an
  optional fairness quota that interleaves sources so one prolific source
  cannot crowd out the rest of a budget-truncated result.

## Minimal `catalog.json`

```json
{
  "version": 1,
  "sources": [
    { "id": "products", "path": "./bundles/products", "priority": 10, "enabled": true },
    { "id": "support", "path": "./bundles/support", "priority": 0, "enabled": true }
  ]
}
```

- `id` — unique within the manifest, a single OKF concept-id segment.
- `path` — relative to the manifest's own directory; must resolve inside the
  catalog root.
- `priority` (optional, default `0`) — higher priority sources are searched
  first and their passages appear first in a grouped result.
- `enabled` (optional, default `true`).
- `role` (optional, default `"knowledge"`) — `"knowledge"` (read-only, searched
  by the resolver) or `"memory"` (writable, scoped by tier — see below); any
  other string is rejected.
- `tier` — required when `role` is `"memory"`, one of `"session"`, `"user"`,
  or `"tenant"`; not allowed otherwise.

## Quick start

```csharp
using OKF4net.Catalog;

var options = new KnowledgeCatalogOptions
{
    CatalogFilePath = "./config/catalog.json",
    CatalogRoot = "./config",
};

using var catalog = new FileKnowledgeCatalog(options);
IKnowledgeResolver resolver = new GroupedKnowledgeResolver(catalog);

KnowledgeContext result = await resolver.SearchAsync(new KnowledgeQuery("refund policy"));

foreach (var passage in result.Passages)
{
    Console.WriteLine($"[{passage.SourceId}] {passage.ConceptId} ({passage.Score}): {passage.Excerpt}");
}

foreach (var diagnostic in result.Diagnostics)
{
    Console.WriteLine($"[{diagnostic.Code}] {diagnostic.Message}");
}
```

`CatalogRoot` is a strict containment boundary. When constructing
`KnowledgeCatalogOptions` directly, its shared path components with
`CatalogFilePath` must have identical spelling, including case. A
case-variant root is rejected as `OutsideRoot` even on a case-insensitive
filesystem. `AddKnowledge(o => o.AddCatalogFile(...))` derives both values
from one resolved path and therefore satisfies this requirement automatically.

`KnowledgeContext` is deliberately never a bare string: `Passages` (grouped by
source, in source-priority then per-source descending-score order) and
`Diagnostics` (e.g. `NoEnabledSources`, `SourceUnavailable`, `SourceStale`, `NoMatches`) let a
caller distinguish "no results" from "a source failed" from "no source is
enabled" without parsing text.

## Scoped memory (`role: "memory"`)

A `role: "memory"` source is written by capture (e.g.
`OkfContextProviderOptions.CaptureTier` in `OKF4net.Agents`), not searched by
`IKnowledgeResolver` — it feeds an `IMemoryStore` instead. Configure one
source per tier you need:

```json
{
  "version": 1,
  "sources": [
    { "id": "kb", "path": "./bundles/products", "role": "knowledge" },
    { "id": "mem-user", "path": "./memory/user", "role": "memory", "tier": "user" },
    { "id": "mem-tenant", "path": "./memory/tenant", "role": "memory", "tier": "tenant" },
    { "id": "mem-session", "path": "./memory/session", "role": "memory", "tier": "session" }
  ]
}
```

```csharp
using OKF4net.Catalog;
using OKF4net.Catalog.Hosting;

services.AddKnowledge(o => o.AddCatalogFile("./config/catalog.json"));
services.AddMemory();

// Elsewhere:
IMemoryStore memory = provider.GetRequiredService<IMemoryStore>();
await memory.DeleteScopeAsync(scope, MemoryTier.Session); // e.g. when a conversation ends
```

**There is no code-level distinction between ephemeral and persistent
tiers** — every `role:"memory"` source's `path`, like every other source's,
must be relative to the manifest directory and resolve inside the catalog
root (`CatalogPathResolver.TryResolve` rejects absolute paths, paths that
escape the root, and reparse points anywhere along the way), so a source
cannot point directly at an OS temp directory or a symlink into one.
"Ephemeral" therefore isn't a per-source path trick; it's one of two real
choices:

- Run the **whole catalog root** on ephemeral storage (e.g. a container's
  tmpfs mount or ephemeral volume) — every source under it, including a
  session-tier source like `mem-session` above at its own ordinary relative
  `path`, is then ephemeral by construction. The catalog root itself is
  exempt from the reparse-point walk, so this is the one place a mount
  point is fine.
- Treat any tier's subtree as revocable at will via
  `IMemoryStore.DeleteScopeAsync` — nothing purges automatically, but
  nothing stops a host from calling it the moment a conversation ends.

**V1 limitation:** `OKF4net.Catalog.Hosting`'s `AddMemory()` resolves the set
of `role:memory` sources once, at first `IMemoryStore` resolution from the
container, and does not pick up a source added/removed/edited afterward
(including via `IKnowledgeCatalog.ReloadAsync()`) — see `AddMemory`'s own XML
doc for the full explanation. Per-scope path resolution (the tenant/user/session
segments) stays fully live on every call; only the fixed set of configured
tiers is frozen.

## Choosing a ranking strategy

Set a default for the whole host, and override it per query where needed:

```csharp
using OKF4net.Catalog;
using OKF4net.Catalog.Hosting;

services.AddKnowledge(o =>
{
    o.AddCatalogFile("./config/catalog.json");
    o.DefaultResolverStrategy = KnowledgeResolverStrategy.Merged;
    o.DefaultFairnessQuota = 2;   // optional; null (the default) disables it
});

// Per-query override, through the same injected IKnowledgeResolver:
var context = await resolver.SearchAsync(new KnowledgeQuery("refund policy")
{
    ResolverStrategy = KnowledgeResolverStrategy.PriorityWeighted,
});
```

`DefaultResolverStrategy` defaults to `GroupedBySource`, so upgrading changes
no existing deployment's result ordering until you opt in.

A fairness quota caps how many *consecutive* passages one source may
contribute before another source's next-best passage is pulled ahead. It
reorders and never drops, so it matters only to consumers that truncate
early — an agent context provider spending a token budget top-down, for
instance, which would otherwise let one source's whole run consume the
budget.

## Choosing source visibility

Restrict which sources a caller may see, per host default or per query:

```csharp
services.AddKnowledge(o =>
{
    o.AddCatalogFile("./config/catalog.json");
    o.DefaultSourceVisibilityPolicy = (scope, source) =>
        // Fails CLOSED, not open: a caller with no TenantId (KnowledgeAccessScope.Local,
        // the default when a host resolves no scope at all) sees NOTHING here -- an empty
        // "" ?? fallback would make StartsWith("") true for every source, silently exposing
        // every tenant's catalog to an unauthenticated/unscoped caller. Matches a source
        // named EXACTLY as the tenant, or "tenantId-" followed by anything -- the "-" is an
        // explicit segment separator, not just a prefix, so a short tenant id (e.g. "acme")
        // can never accidentally match an unrelated one (e.g. "acmeland-kb"). Do not drop
        // the "-" to make a bare-named source match "more easily": that reopens exactly
        // that collision.
        scope.TenantId is { Length: > 0 } tenantId
        && (source.Id == tenantId || source.Id.StartsWith(tenantId + "-", StringComparison.Ordinal));
});

// Per-query override, through the same injected IKnowledgeResolver:
var context = await resolver.SearchAsync(new KnowledgeQuery("refund policy")
{
    Scope = new KnowledgeAccessScope(tenantId: "acme"),
    PermittedSourceIds = new HashSet<string> { "acme-support", "acme-billing" },
});
```

Two mutually exclusive mechanisms — setting both on the same query throws:

- `PermittedSourceIds` — a host-precomputed set of source IDs, the
  recommended default. A host does whatever lookup it needs (tenant,
  application, or both) and hands the resulting set to the query; `OKF4net.Catalog`
  never needs to know how it was computed. Always wins over any host-level
  default policy for that one call.
- `SourceVisibilityPolicy` — a function evaluated per source, for rules a
  flat ID list can't express conveniently. Configurable once per host
  (`DefaultSourceVisibilityPolicy`) and overridable per query, mirroring
  `DefaultResolverStrategy`.

Neither has any effect on a query that sets neither field and a host that
configures no default: every enabled source stays visible to every caller,
exactly as before this feature existed.

`KnowledgeAccessScope` has no value-equality override (reference equality
only) -- a `SourceVisibilityPolicy` function should compare `TenantId`/
`UserId`/`SessionId` individually, not compare two `KnowledgeAccessScope`
instances with `==`/`Equals`.

## Bundle providers and handles

Each `FileKnowledgeCatalog` snapshot owns one `BundleHandle` per enabled
knowledge source (`snapshot.Handles[sourceId]`), and every resolver searches
through them: an unchanged source is loaded once across requests, and a
change in its storage is seen at the next request under the default
`OnAccess` policy (`KnowledgeCatalogOptions.RefreshPolicy`, overridable per
source with `RefreshPolicyFor`; `LoadOptions` sets the bounds and key policy
of every load, and `MemoryCeilingFor` gives a source its own memory ceiling,
`BundleLoadOptions.MemoryCeilingBytes`, set by the host and never read from
`catalog.json`. A source refused for its ceiling is `SourceUnavailable` on a
first load and `SourceStale` on a refresh, like any failed load). For a directory the version token is weak (names, lengths and
modification times): two edits of the same size within one modification-time
tick can be missed until the next change, and `Handle.Refresh()` or
`Handle.Invalidate()` forces a re-read. A reload keeps a source's handle while
its effective configuration is unchanged and rebuilds it otherwise; a handle
that leaves the catalog is disposed, which only ends its change subscription.
A snapshot built by hand, or by `CatalogManifestParser.TryParse`, carries no
handle: a resolver then resolves the source's path and loads at each request,
as before.

Set `BodyOptionsFor` to opt a knowledge source into evictable bodies. It
composes with `MemoryCeilingFor` and the catalog's `LoadOptions`.
Invalid body settings report `CatalogDiagnosticCode.InvalidBodyOptions`
when the catalog reads the host configuration.

```csharp
using OKF4net.Catalog;
using OKF4net.Providers;

using var catalog = new FileKnowledgeCatalog(new KnowledgeCatalogOptions
{
    CatalogRoot = Path.GetFullPath("./knowledge"),
    CatalogFilePath = Path.GetFullPath("./knowledge/catalog.json"),
    MemoryCeilingFor = source => source.Id == "warehouse" ? 128L * 1024 * 1024 : null,
    BodyOptionsFor = source => source.Id == "warehouse"
        ? new BundleBodyOptions { Storage = BundleBodyStorageMode.Evictable, MaxCacheBytes = 32L * 1024 * 1024 }
        : null,
});
```

Evictable search is exact. N cold eligible concepts cost N provider reads on
a complete search, up to `Limits.MaxConcurrentRequests` in parallel.
`KnowledgeSearchResult.BodyCoverage` is populated for every search over an
evictable image, including a complete search with no passages. Its `Diagnostic`
is populated only when the source could not be searched or coverage is
incomplete. A required read failure withholds that source's ranked hits.
Resolvers expose typed coverage on `KnowledgeContext.BodyCoverage`, preserve
the diagnostics alongside `SourceStale`, and omit `NoMatches` when body coverage
was incomplete. Memory scopes keep their resident body storage.

A reload that fails does not lose a source: its last good image is served and
the search reports `KnowledgeDiagnosticCode.SourceStale` (the exception type
of the cause, `BundleAccessRefusedException` or `DirectoryNotFoundException` for
instance, never its message; the failure itself stays on `Handle.LastLoadError`). Only a source whose
first load fails is `SourceUnavailable`. A host provider should report its own
failures with the provider contract's exceptions (`BundleProviderException` and
its derived types) or `IOException`: the core translates provider, I/O and
access exceptions only. Any other exception a provider throws during a load or
a token read is reported by `SearchAsync` as `SourceUnavailable` for that
source alone, by the exception's type name (never its message) and without
passages; the other sources are still searched, and a cancellation of the
caller's token still propagates (one a provider raises itself, a timeout for
instance, is reported the same way, by type name).

A source may name its storage:

```json
{ "id": "remote", "provider": "s3", "settings": { "bucket": "docs", "prefix": "okf/prod" } }
```

`provider` defaults to `filesystem` (the only type shipped here, named by
`path` under the catalog root and confined to it on every access). Any other
type needs an `IBundleProviderFactory` the host registers
(`KnowledgeOptions.AddProviderFactory(factory)` or
`KnowledgeCatalogOptions.ProviderFactories`); the factory declares the
settings it accepts, and the whole reload is rejected for a source that
carries any other setting (`IllegalSetting`), an unregistered type on an
enabled source (`UnknownProvider`), a `path` on a non-filesystem type
(`IllegalPath`), or a factory that throws (`ProviderUnavailable`, naming the
exception type only). Credentials never travel through the manifest: the host
gives them to the factory. A `role:"memory"` source must stay on the
filesystem (`IllegalMemoryProvider`).

Two factories ship as separate packages:
[`OKF4net.Catalog.EmbeddedResources`](../OKF4net.Catalog.EmbeddedResources/README.md)
for a bundle embedded in an assembly the host passes, never one the manifest
names, and [`OKF4net.Catalog.S3`](../OKF4net.Catalog.S3/README.md) for a bundle
in S3, over connections the host declares.

### Deleting a memory scope

`IMemoryStore.DeleteScopeAsync` returns a `MemoryDeleteResult(Tiers, Error)`:
one `MemoryTierDeletion` per tier whose scope held a key, was refused or could
not be listed, or held no key but left empty directories that could not be
removed, with a `BundleWriteReport` of the keys deleted and those that failed
(an object held
open on Windows, say, is reported by its exception type and key). A failed
deletion can be run again. Once every object is gone, the scope's now-empty
directories are removed too (never following a link), because their names carry
the lowercased tenant, user and session ids. This does **not** erase an id
completely: the parent directories of the scope are kept and still carry the ids
above it (`memory-session/<tenant>-<hash>/<user>-<hash>/` after that user's
sessions are deleted, `memory-user/<tenant>-<hash>/` after the last user), so do
not describe it to a data subject as a complete erasure of their identifier.

That directory cleanup belongs to the store built from tier roots (the one
`AddMemory()` registers). A host that builds `FileMemoryStore` from its own
providers (`new FileMemoryStore(IReadOnlyDictionary<MemoryTier, IBundleProvider>)`,
one per tier, each scope being the view of its key prefix) gets key deletion
only, even over a `FileSystemBundleProvider`: the emptied directories, and the
ids in their names, stay. Over such a provider a refused write or deletion is
reported as data (`MemoryWriteResult.Error`, the tier's `MemoryTierDeletion`),
a read-only one included.

### Migration: memory scope names with a reserved base

A tenant, user or session identifier whose part before its first `.` is a
Windows reserved device name (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`,
`LPT1`–`LPT9`, any case — `con.foo`, `aux.a.b`) now encodes with a leading
`_` (`_con.foo-<hash>`), the hash unchanged. Such scopes never worked on
Windows; on Linux and macOS their existing directories keep the old name and
are no longer found — reads, enumeration and `DeleteScopeAsync` address the
prefixed name, and the old directory is neither read, migrated nor deleted
until you rename it:

```sh
mv memory-tenant/con.foo-0123456789abcdef memory-tenant/_con.foo-0123456789abcdef
```

and the same for every such segment, at any level (tenant, user or session),
under `memory-user/` and `memory-session/`. No other identifier changes.

## V1 limits

- Bundles under the catalog root unless the host registers a provider
  factory (see above); no provider factory but the filesystem ships with
  this package — the embedded-resource and S3 ones are the separate packages
  [`OKF4net.Catalog.EmbeddedResources`](../OKF4net.Catalog.EmbeddedResources/README.md)
  and [`OKF4net.Catalog.S3`](../OKF4net.Catalog.S3/README.md) — and memory
  sources named in `catalog.json` are always on the filesystem.
- One shared catalog per `FileKnowledgeCatalog` instance.
- No semantic/fuzzy deduplication — two concepts with similar content in
  genuinely different bundles are both returned. Only under the two merged
  strategies are two manifest entries resolving to the *same directory*
  collapsed; the default `GroupedBySource` strategy does not dedup.
- No tenant-aware authorization of any kind.

See [the project README](https://github.com/jchable/okf4net) for the full
documentation, and NOTICE for the licensing of this package and of the
material vendored in the repository it is built from.

Licensed LGPL-3.0-or-later.
