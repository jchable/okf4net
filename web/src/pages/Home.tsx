// SPDX-License-Identifier: LGPL-3.0-or-later
import { Link } from 'react-router-dom'
import Layout from '../layouts/Layout'
import RawRenderedToggle from '../components/RawRenderedToggle'

// The two code samples below are whitespace-significant (blank lines are
// part of the displayed code) and mix inline syntax-highlighting spans with
// literal text, so they are kept as verbatim HTML strings — reproducing
// them as nested JSX would have JSX's automatic whitespace-collapsing strip
// the blank lines that are part of the sample.
const libraryUsageHtml = `<span class="k">using</span> OKF4net;

<span class="k">var</span> bundle = Bundle.Load(<span class="s">"./my_bundle"</span>);
Console.WriteLine(<span class="s">$"{bundle.Count} concepts"</span>);

<span class="c">// Conformance check (§11).</span>
<span class="k">var</span> report = BundleValidator.Validate(bundle);

<span class="c">// Traverse the cross-link graph.</span>
<span class="k">var</span> id = ConceptId.Parse(<span class="s">"tables/orders"</span>);
<span class="k">foreach</span> (<span class="k">var</span> b <span class="k">in</span> bundle.Backlinks(id))
    Console.WriteLine(<span class="s">$"cited by {b}"</span>);`

const cliSessionHtml = `$ okf validate ./bundles/ga4

9 concept(s); 0 error(s), 0 warning(s), 0 info.
<span class="ok">✓ conformant with OKF v0.3</span>

$ okf graph ./bundles/ga4 --dot | dot -Tsvg &gt; graph.svg`

export default function Home() {
  return (
    <Layout
      title="OKF4net — knowledge is a directory of markdown files"
      description="OKF4net is a zero-dependency .NET implementation of the Open Knowledge Format (OKF) v0.3 — a C# library and a Native AOT okf CLI to parse, validate, index and graph bundles of markdown concepts."
      current="home"
    >
      {/* ============ HERO: this page is itself an OKF concept document ============ */}
      <div className="hero">
        <div className="hero-doc">
          <RawRenderedToggle />
        </div>
      </div>

      {/* ============ DOCUMENT BODY ============ */}
      <div className="docbody">
        <section className="chapter" id="okf">
          <div className="chead">
            <span className="h">##</span>
            <h2>What OKF is</h2>
            <span className="ref">§2–§3 — terminology, bundle structure</span>
          </div>
          <blockquote>If you can <code>cat</code> a file, you can read OKF; if you can <code>git clone</code> a repo, you can ship it.</blockquote>
          <p>The <a href="https://github.com/open-knowledge-format/open-knowledge-format/blob/main/SPEC.md">Open Knowledge Format</a> represents knowledge as a directory of UTF-8 markdown files with YAML frontmatter. No database, no binary format, no runtime — files that humans, git, and agents already understand.</p>
          <div className="concept-grid">
            <div className="cell">
              <div className="term">bundle</div>
              <p>A directory tree of markdown files — the unit of distribution.</p>
            </div>
            <div className="cell">
              <div className="term">concept</div>
              <p>One document: YAML frontmatter delimited by <code>---</code>, then a markdown body.</p>
            </div>
            <div className="cell">
              <div className="term">concept id</div>
              <p>The file's path with <code>.md</code> removed: <code>tables/users.md</code> → <code>tables/users</code>.</p>
            </div>
            <div className="cell">
              <div className="term">cross-links</div>
              <p>Ordinary markdown links between concepts — absolute or relative; backlinks derived.</p>
            </div>
          </div>
          <p>Bundle conformance checks frontmatter and reserved files (§11.1). Consumers accept unknown types and keys, broken links, and missing optional fields (§11.2).</p>
          <p className="next">→ <Link to="/what-okf-is">what-okf-is.md</Link> — reserved files, conformance, and the section-by-section spec mapping</p>
        </section>

        <section className="chapter" id="library">
          <div className="chead">
            <span className="h">##</span>
            <h2>The Library</h2>
            <span className="ref">§4, §6 — documents, cross-linking</span>
          </div>
          <p>Load a bundle, check conformance, walk the cross-link graph. <strong><code>Bundle.Load</code> never aborts on a bad file</strong> — parse failures land in <code>ParseProblems</code>, broken links stay in the graph as edges to missing concepts.</p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: libraryUsageHtml }} />
          <p><code>Frontmatter</code> keeps the <strong>full ordered mapping</strong> with typed getters on top — producer-defined keys survive round-trips byte for byte. Two validation levels: <code>ValidateConformance()</code> enforces only what §11 requires; <code>Validate()</code> matches the stricter producer-side check.</p>
          <p>A bundle need not be a directory: it is a key space of byte objects behind an asynchronous <code>IBundleProvider</code>, and a shared <code>BundleHandle</code> (§5.2) holds one image per source. Two read-only provider packages ship beside the filesystem one — <code>OKF4net.Providers.EmbeddedResources</code> (a bundle inside your assembly, Native AOT included) and <code>OKF4net.Providers.S3</code> (Amazon S3 or an S3-compatible store, on <code>AWSSDK.S3</code>).</p>
          <p className="next">→ <Link to="/library">library.md</Link> — install, examples, design choices · <Link to="/docs/library">docs/library.md</Link> — every member, signature by signature</p>
        </section>

        <section className="chapter" id="cli">
          <div className="chead">
            <span className="h">##</span>
            <h2>The CLI</h2>
            <span className="ref">§8–§11 — indexes, logs, conformance</span>
          </div>
          <p>Published as a <strong>self-contained Native AOT single-file binary</strong> — no .NET runtime on the target machine — or, in a repository that already builds with the .NET SDK, as the <code>OKF4net.Cli</code> dotnet tool pinned in a tool manifest. <code>okf validate</code> exits non-zero on a non-conformant bundle, so it drops straight into CI.</p>
          <table className="map">
            <tbody>
              <tr><th>Command</th><th>Does</th></tr>
              <tr><td>okf validate &lt;bundle&gt;</td><td>Check a bundle against OKF v0.3 conformance (§11). Exits non-zero on failure.</td></tr>
              <tr><td>okf audit &lt;bundle&gt;</td><td>Trust, freshness and lifecycle across the bundle (§5.3–§5.5)</td></tr>
              <tr><td>okf verify &lt;bundle&gt; &lt;id&gt;…</td><td>Record a review (§5.2) — clears the unverified worklist, not staleness</td></tr>
              <tr><td>okf info &lt;bundle&gt;</td><td>Concepts, types, links, version</td></tr>
              <tr><td>okf index &lt;bundle&gt;</td><td>(Re)generate every index.md (§8)</td></tr>
              <tr><td>okf graph &lt;bundle&gt;</td><td>Cross-link graph, <code>--dot</code> for Graphviz</td></tr>
              <tr><td>okf passages &lt;bundle&gt;</td><td>Export JSONL passages for embedding pipelines</td></tr>
              <tr><td>okf parse &lt;file&gt;</td><td>One document's structure</td></tr>
              <tr><td>okf fmt &lt;file&gt;</td><td>Normalize by parse + re-serialize (-w writes)</td></tr>
            </tbody>
          </table>
          <pre className="block" dangerouslySetInnerHTML={{ __html: cliSessionHtml }} />
          <p className="next">→ <Link to="/cli">cli.md</Link> — building the binary, session transcripts, CI recipes · <Link to="/docs/cli">docs/cli.md</Link> — every flag and exit code</p>
        </section>

        <section className="chapter" id="viewer">
          <div className="chead">
            <span className="h">##</span>
            <h2>The viewer</h2>
            <span className="ref">okf-render — a bundle as a website</span>
          </div>
          <p><code>okf-render</code> writes a bundle out as a <strong>static site you open straight from the disk</strong> — no server. A tree explorer with trust and staleness marks, a <em>Jump to</em> palette (<code>Ctrl+K</code>), one page per concept with a local link graph, and a global graph of the whole bundle with facets and a keyboard contract. Light and dark themes, read-only, no full-text search by design.</p>
          <p className="next">→ <Link to="/docs/viewer">docs/viewer.md</Link> — what is on the pages, with screenshots</p>
        </section>

        <section className="chapter" id="agents">
          <div className="chead">
            <span className="h">##</span>
            <h2>The Agent tools</h2>
            <span className="ref">Microsoft Agent Framework — twelve tools + bounded context</span>
          </div>
          <p><code>OKF4net.Agents</code> turns a bundle into <strong>twelve <code>AIFunction</code> tools</strong> (read, search, write, verify, validate, log, §10 attested computation, …) — a thirteenth, <code>okf_run_computation</code>, when an attestation orchestrator is wired in — plus <code>OkfContextProvider</code>, which injects budget-bounded reference data automatically — never as instructions — and, opt-in, captures exchanges as deterministic memory, single-bundle or scoped across tenants, users, and sessions.</p>
          <p className="next">→ <Link to="/docs/agents">docs/agents.md</Link> — the tools, the context provider, and scoped memory capture</p>
        </section>

        <section className="chapter" id="catalog">
          <div className="chead">
            <span className="h">##</span>
            <h2>Catalog</h2>
            <span className="ref">catalog.json — search many bundles, host multi-tenant memory</span>
          </div>
          <p><code>OKF4net.Catalog</code> names one or more bundles as <strong>sources</strong> in a hot-reloadable <code>catalog.json</code> manifest and searches every enabled one, ranked by a <strong>selectable resolver strategy</strong> — grouped by source, merged by score, or priority-weighted, with an optional fairness quota — and with trust and staleness carried on every result. A source is a directory, or storage behind a host-registered provider factory. Per-caller <strong>source visibility</strong> restricts which sources a given caller may search, by a host-precomputed set or a per-source policy function. A <code>role: "memory"</code> source, backed by <code>FileMemoryStore</code>, gives an agent deployment host-scoped, layered memory — session, user, and tenant — without cross-scope leakage.</p>
          <p className="next">→ <Link to="/docs/catalog">docs/catalog.md</Link> — the manifest, the resolver, and scoped memory</p>
        </section>

        <section className="chapter" id="mcp">
          <div className="chead">
            <span className="h">##</span>
            <h2>MCP — In Claude & your editor</h2>
            <span className="ref">MCP — the bundle as tools</span>
          </div>
          <p>Run <code>okf-mcp</code>, point it at a bundle, and its twelve operations become tools inside <strong>Claude Desktop, Claude Code, and Cursor</strong> — read, search, and write concepts from a conversation, over the <a href="https://modelcontextprotocol.io">Model Context Protocol</a>. Same engine as the library and the CLI, exposed to any MCP client.</p>
          <p>On <strong>Claude Code</strong>, skip the manual config: the <a href="https://github.com/jchable/okf4net-claude-plugin">OKF plugin</a> installs <code>okf-mcp</code>, an <code>okf</code> skill, and guided <code>/okf-init</code> / <code>/okf-validate</code> slash commands in one step — <code>/plugin marketplace add jchable/okf4net-claude-plugin</code>, then <code>/plugin install okf@okf4net</code>.</p>
          <p className="next">→ <Link to="/docs/mcp">docs/mcp.md</Link> — install <code>okf-mcp</code> and connect each client, step by step</p>
        </section>

        <section className="chapter" id="contribute">
          <div className="chead">
            <span className="h">##</span>
            <h2>Contributing</h2>
            <span className="ref">PR — the suite is the contract</span>
          </div>
          <p>One prerequisite: the .NET SDK. <strong>Zero third-party runtime dependencies</strong> is a design rule — contributions keep it that way. Behavioural changes cite their spec section (§) in the PR; the test suite is the contract.</p>
          <p className="next">→ <Link to="/contributing">contributing.md</Link> — setup, golden fixtures, code style, and how to submit</p>
          <div className="cta">
            <h2>Ship knowledge as files.</h2>
            <p>Star the repo, open an issue, or pick a good first one. The spec is short, the codebase is dependency-free, and the test suite tells you immediately whether you're right.</p>
            <div className="hero-actions">
              <a className="btn primary" href="https://github.com/jchable/okf4net">github.com/jchable/okf4net</a>
              <a className="btn" href="https://github.com/jchable/okf4net/issues">Open issues</a>
            </div>
          </div>
        </section>
      </div>
    </Layout>
  )
}
