// SPDX-License-Identifier: LGPL-3.0-or-later
import { Link } from 'react-router-dom'
import DocsLayout from '../../layouts/DocsLayout'
import { PageDoc, Chapter, MapTable, Warn, Next } from '../../components/doc'

// Whitespace-significant code samples (blank lines are part of the displayed
// code) mixing inline syntax-highlighting spans with literal text — kept as
// verbatim HTML strings per the technique established in Home.tsx/Mcp.tsx.
const manifestHtml = `{
  <span class="s">"version"</span>: <span class="s">1</span>,
  <span class="s">"sources"</span>: [
    { <span class="s">"id"</span>: <span class="s">"products"</span>, <span class="s">"path"</span>: <span class="s">"./bundles/products"</span>, <span class="s">"role"</span>: <span class="s">"knowledge"</span> },
    { <span class="s">"id"</span>: <span class="s">"mem-user"</span>, <span class="s">"path"</span>: <span class="s">"./memory/user"</span>, <span class="s">"role"</span>: <span class="s">"memory"</span>, <span class="s">"tier"</span>: <span class="s">"user"</span> }
  ]
}`

const wireUpHtml = `<span class="k">using</span> OKF4net.Catalog;
<span class="k">using</span> OKF4net.Catalog.Hosting;

services.AddKnowledge(o =&gt; o.AddCatalogFile(<span class="s">"./catalog.json"</span>));
services.AddMemory();

<span class="c">// Elsewhere, resolve and search:</span>
IKnowledgeResolver resolver = provider.GetRequiredService&lt;IKnowledgeResolver&gt;();
KnowledgeContext result = <span class="k">await</span> resolver.SearchAsync(<span class="k">new</span> KnowledgeQuery(<span class="s">"refund policy"</span>));`

/**
 * `/docs/catalog` — reference for `OKF4net.Catalog` and
 * `OKF4net.Catalog.Hosting`: the `catalog.json` manifest, `FileKnowledgeCatalog`,
 * the multi-source resolver, trust/staleness on results, scoped memory, and
 * DI wiring. This page did not exist before this task — the packages had
 * zero presence on the site. Every claim traces to a direct read of
 * `src/OKF4net.Catalog/*.cs` and `src/OKF4net.Catalog.Hosting/*.cs` (see the
 * audit in `docs/superpowers/specs/2026-07-28-website-v0.2-content-refresh-design.md`).
 */
export default function Catalog() {
  return (
    <DocsLayout
      title="Catalog — OKF4net docs"
      description="OKF4net.Catalog: a hot-reloadable catalog.json manifest naming one or more OKF bundles — directories, or storage behind a host-registered bundle provider — as sources, a multi-source resolver with per-caller source visibility, trust and staleness on every result, and a scoped memory store for host-scoped, multi-tenant agent deployments."
      current="catalog"
    >
      <PageDoc
        path={
          <>
            docs/<b>catalog.md</b>
          </>
        }
        type="Reference"
        title={
          <>
            Name your bundles once, <em>search them all.</em>
          </>
        }
        lede={
          <>
            <code>OKF4net.Catalog</code> names one or more OKF bundles as <strong>sources</strong> in a
            hot-reloadable <code>catalog.json</code> manifest, then searches every enabled one. A source is a
            directory under the catalog root, or any storage behind an <code>IBundleProvider</code> the host
            registers. It's an
            OKF4net-specific manifest, not an OKF concept — it configures the catalog from the outside and
            isn't part of the OKF spec itself.
          </>
        }
      />

      <div className="docbody">
        <Chapter id="install" title="Install" refText="two packages, one for hosting">
          <pre className="block">$ dotnet add package OKF4net.Catalog</pre>
          <p>
            The catalog core — manifest, resolver, memory store. References only <code>OKF4net</code>.
          </p>
          <pre className="block">$ dotnet add package OKF4net.Catalog.Hosting</pre>
          <p>
            Add this too for <code>AddKnowledge</code>/<code>AddMemory</code> — an <code>IServiceCollection</code>{' '}
            host. The sole project in the repo taking a <code>Microsoft.Extensions.*</code> dependency.
          </p>
        </Chapter>

        <Chapter id="manifest" title="The catalog.json manifest" refText="strict, never-throw parser">
          <MapTable
            head={['Field', 'Default / rule']}
            rows={[
              ['id', 'required — a valid single concept-id segment, unique within the manifest'],
              ['path', 'required for a filesystem source — resolved relative to the manifest directory, must stay inside the catalog root; rejected on any other provider (IllegalPath)'],
              ['provider', '"filesystem" — or a type the host registered an IBundleProviderFactory for; an unregistered type on an enabled source is rejected (UnknownProvider)'],
              ['settings', 'object of string values, only for a non-filesystem provider; each name must be one the factory declares (IllegalSetting) — credentials never travel through the manifest'],
              ['priority', '0 — higher-priority sources sort first within the grouped results'],
              ['enabled', "true — a disabled source's path is never resolved or checked against the filesystem"],
              ['role', '"knowledge" — or "memory"; any other string is rejected (IllegalRole)'],
              ['tier', 'required only when role is "memory": one of session, user, or tenant'],
            ]}
          />
          <pre className="block" dangerouslySetInnerHTML={{ __html: manifestHtml }} />
          <p>
            A malformed manifest never throws mid-parse — every problem (wrong version, empty sources, a
            duplicate or invalid id, an illegal role/tier combination, an embedded NUL, an absolute or
            out-of-root path, a reparse point in the path, …) comes back as a structured diagnostic instead.
          </p>
        </Chapter>

        <Chapter id="catalog" title="FileKnowledgeCatalog" refText="fail-fast load, errors-as-data reload">
          <p>
            Construction is <strong>fail-fast</strong>: an invalid initial manifest throws
            (<code>CatalogException</code>) rather than publishing a partial or empty catalog — a caller like a
            DI container at startup never gets a silently broken state. Every reload after that first
            successful load is <strong>errors-as-data</strong>: <code>ReloadAsync()</code> re-reads and
            re-validates a whole new snapshot before ever touching the live one, and only swaps it in if{' '}
            <em>every</em> enabled source's path is still valid — one bad source rejects the entire reload, not
            just that source, and the previous good snapshot keeps serving. A monotonic{' '}
            <code>Generation</code> counter increments only on a successful swap, so a caller can tell whether a
            search reflects the latest reload. A debounced (250ms default) file watcher on the manifest file
            itself triggers reloads automatically, but it's best-effort — <code>ReloadAsync()</code> is the only
            path with a delivery guarantee.
          </p>
        </Chapter>

        <Chapter id="providers" title="Providers & handles" refText="§5.2, §5.3, §9 — one image per source">
          <p>
            Each snapshot owns one <code>BundleHandle</code> per enabled knowledge source (
            <code>snapshot.Handles[sourceId]</code>), and every resolver searches through them: an unchanged source is
            loaded once across requests, not at every search. The handle's refresh policy defaults to{' '}
            <code>OnAccess</code> — the provider's version token is compared before each use, so a change in storage
            is seen at the next request (for a directory the token is weak: names, lengths and modification times).
            Set it with <code>KnowledgeOptions.RefreshPolicy</code>, or per source with{' '}
            <code>KnowledgeCatalogOptions.RefreshPolicyFor</code>; <code>Handle.Refresh()</code> and{' '}
            <code>Invalidate()</code> force a re-read. <code>MemoryCeilingFor</code> gives a source its own memory
            ceiling, set by the host, never read from <code>catalog.json</code>: a source over it is unavailable on a
            first load and served stale on a refresh.
          </p>
          <p>
            A reload that fails does not lose a source: its last good image keeps being served and the search reports{' '}
            <code>KnowledgeDiagnosticCode.SourceStale</code> (naming the type of the failure's cause, never its
            message) alongside the passages. Only a source whose <em>first</em> load fails is{' '}
            <code>SourceUnavailable</code>. A source on another storage needs an{' '}
            <code>IBundleProviderFactory</code> — <code>ProviderType</code>, <code>AcceptedSettings</code>,{' '}
            <code>Create(source)</code> — registered with <code>KnowledgeOptions.AddProviderFactory</code> (or{' '}
            <code>KnowledgeCatalogOptions.ProviderFactories</code>); a factory that throws is{' '}
            <code>ProviderUnavailable</code>. Two factories ship as separate packages:{' '}
            <code>OKF4net.Catalog.EmbeddedResources</code>, which serves the assemblies the host passes to it, and{' '}
            <code>OKF4net.Catalog.S3</code>, where the host declares named connections and a manifest chooses only
            the connection, bucket, prefix and display name.{' '}
            <code>role: "memory"</code> sources must stay on the filesystem (<code>IllegalMemoryProvider</code>).
          </p>
        </Chapter>

        <Chapter id="resolver" title="The multi-source resolver" refText="three selectable ranking strategies">
          <p>
            Every strategy searches all enabled <code>Knowledge</code>-role sources (sources with{' '}
            <code>role: "memory"</code> are never searched here — they feed the memory store instead), and a{' '}
            <code>StalePolicy</code> on the query (<code>Use</code> by default — admit everything) is applied
            across the combined result set. What differs is the <em>order</em> results come back in, which
            matters most to a caller that stops reading early — an agent spending a token budget top-down, say.
            Pick one per host, or override it per query:
          </p>
          <ul className="plain">
            <li>
              <strong>
                <code>GroupedBySource</code>
              </strong>{' '}
              (the default) — each source's own ranked results concatenated, source by source, in priority
              then id order. No cross-source fusion or deduplication.
            </li>
            <li>
              <strong>
                <code>Merged</code>
              </strong>{' '}
              — one ranking by descending score across every source, with source priority as a tie-break only.
            </li>
            <li>
              <strong>
                <code>PriorityWeighted</code>
              </strong>{' '}
              — source priority first, score ordering only within a priority tier, so a higher-priority source
              never falls behind a lower-priority one however strong the latter's match.
            </li>
          </ul>
          <p>
            The two merged strategies also collapse two manifest entries that resolve to the same storage (the
            provider's id — the same directory, for the filesystem), searching that bundle once rather than twice. Two <em>different</em> directories that happen to
            share a concept id are never merged — a concept id is relative to its own bundle root and is not a
            globally stable identity. Both accept an optional fairness quota that caps how many consecutive
            passages one source may contribute; it reorders and never drops, so it changes what a
            budget-truncated caller sees without changing what a caller reading the whole list gets.
          </p>
        </Chapter>

        <Chapter id="visibility" title="Source visibility" refText="restrict which sources a caller may search">
          <p>
            <code>KnowledgeQuery</code> gains a <code>Scope</code> (<code>KnowledgeAccessScope</code>, default{' '}
            <code>Local</code>) and two mutually-exclusive ways to restrict which enabled{' '}
            <code>Knowledge</code>-role sources a given caller may see:
          </p>
          <ul className="plain">
            <li>
              <strong>
                <code>PermittedSourceIds</code>
              </strong>{' '}
              — a host-precomputed set of source ids. The recommended default; there's no host-level default
              for it, since a static set can't represent "differs by tenant".
            </li>
            <li>
              <strong>
                <code>SourceVisibilityPolicy</code>
              </strong>{' '}
              — a per-source function, with an optional <code>KnowledgeOptions.DefaultSourceVisibilityPolicy</code>{' '}
              host default; the function can still vary per call by reading the scope it's given.
            </li>
          </ul>
          <p>
            Setting both on the same query is rejected. A query-level <code>PermittedSourceIds</code> always
            wins over a configured default when set. <code>OkfContextProvider</code>'s scoped (V2) mode passes
            the same <code>KnowledgeAccessScope</code> it already resolves for memory into the knowledge query
            too, so visibility and memory scoping stay consistent for one caller.
          </p>
        </Chapter>

        <Chapter id="trust" title="Trust & staleness" refText="§5 — TrustTier, Lifecycle, StalePolicy">
          <p>
            Every <code>KnowledgePassage</code> carries the matching concept's <code>TrustTier</code> (default{' '}
            <code>Unverified</code>) and full <code>Lifecycle</code> (<code>Status</code>,{' '}
            <code>StaleAfter</code>), read straight off its frontmatter — a host can filter or render
            provenance without re-parsing anything. Staleness is a method, not a stored flag:{' '}
            <code>Lifecycle.IsStale(now)</code>. <code>StalePolicy</code> has three modes: <code>Use</code>{' '}
            (admit everything, the default — never a silent drop), <code>Strict</code> (exclude anything
            stale), and <code>Tolerate(graceDays)</code> (admit until <code>stale_after + graceDays</code>).
          </p>
        </Chapter>

        <Chapter id="memory" title="Scoped memory (role: memory)" refText="session → user → tenant">
          <p>
            A <code>role: "memory"</code> source is written by capture (an agent's{' '}
            <Link to="/docs/agents">context provider</Link>), never searched by the resolver — it feeds an{' '}
            <code>IMemoryStore</code> instead, via <code>FileMemoryStore</code>, which reads, enumerates and deletes through a{' '}
            <code>FileSystemBundleProvider</code> per tier. All three tiers —{' '}
            <code>Session</code>, <code>User</code>, <code>Tenant</code> — are backed by durable storage, read
            in most-specific-first order (session → user → tenant) so a host can layer per-session scratch
            memory over durable per-user and per-tenant memory. Each present scope segment is path-encoded as
            <code>{'{lowercased}'}-{'{hash}'}</code> (a truncated SHA-256 of the case-sensitive raw value), so
            case-variant tenant or user ids never collide on a case-insensitive filesystem. RGPD/audit
            needs are covered by <code>DeleteScopeAsync</code> and <code>EnumerateAsync</code> — both
            errors-as-data, never throwing on an expected filesystem condition. <code>DeleteScopeAsync</code> returns a{' '}
            <code>MemoryDeleteResult(Tiers, Error)</code>: one <code>MemoryTierDeletion</code> per tier, a report of the
            keys deleted and those that failed, with why.
          </p>
          <p>
            A host that keeps its memory elsewhere can build the store from one{' '}
            <code>IBundleProvider</code> per tier instead of tier directories; over a read-only provider every write
            and deletion comes back as data, with nothing written. Through a provider you pass in, a deletion removes
            keys only: the emptied directories, whose names carry the ids, stay. Only the directory constructor also
            erases them.
          </p>
        </Chapter>

        <Chapter id="hosting" title="Hosting (AddKnowledge / AddMemory)" refText="the one Microsoft.Extensions.* dependency">
          <p>
            <code>OKF4net.Catalog.Hosting</code> is the sole project in the dependency graph allowed a{' '}
            <code>Microsoft.Extensions.*</code> package — <code>AddKnowledge</code> registers{' '}
            <code>IKnowledgeCatalog</code>/<code>IKnowledgeResolver</code> lazily (no file I/O until the first
            resolve), and <code>AddMemory</code> registers <code>IMemoryStore</code> from whichever{' '}
            <code>role:memory</code> sources the manifest declares. Register the factory of a custom provider type with{' '}
            <code>o.AddProviderFactory(factory)</code> and set the refresh policy of every source's handle with{' '}
            <code>o.RefreshPolicy</code>; both are validated at registration.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: wireUpHtml }} />
          <Warn title="ADDMEMORY IS FROZEN AT STARTUP">
            <p>
              <code>AddMemory</code> resolves the set of <code>role:memory</code> sources once, at the first{' '}
              <code>IMemoryStore</code> resolution from the container. A later catalog{' '}
              <code>ReloadAsync()</code> does <strong>not</strong> pick up a memory source added, removed, or
              edited afterward — that requires rebuilding the DI container. The knowledge resolver has no such
              limit: it re-reads the live catalog on every search.
            </p>
          </Warn>
        </Chapter>

        <Next>
          → <Link to="/docs/agents">docs/agents.md</Link> — the context provider that reads and writes through
          this catalog
        </Next>
      </div>
    </DocsLayout>
  )
}
