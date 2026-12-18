// SPDX-License-Identifier: LGPL-3.0-or-later
import { Link } from 'react-router-dom'
import DocsLayout from '../../layouts/DocsLayout'
import { PageDoc, Chapter, MapTable, Next } from '../../components/doc'

export default function Spec() {
  return (
    <DocsLayout
      title="Spec mapping — OKF4net docs"
      description="OKF v0.3 sections mapped to the OKF4net types that implement them, including bundle metadata, conformance and compatibility."
      current="spec"
    >
      <PageDoc
        path={
          <>
            docs/<b>spec.md</b>
          </>
        }
        type="Reference"
        title={
          <>
            OKF v0.3, <em>section by section.</em>
          </>
        }
        lede={
          <>
            Browse the OKF4net APIs by section of the{' '}
            <a href="https://github.com/open-knowledge-format/open-knowledge-format/blob/main/SPEC.md">upstream spec</a>{' '}
            and see <Link to="/docs/library">library.md</Link> for usage examples.
          </>
        }
      />

      <div className="docbody">
        <Chapter id="one-rule" title="Conformance" refText="§11.1 and §11.2">
          <p>
            Bundle conformance requires each applicable frontmatter block to parse as a YAML mapping and
            reserved files to follow §8 and §9. <code>BundleValidator</code> reports errors and warnings.
            A Markdown file without a non-empty <code>type</code> stays outside the concept graph.
            The producer-side <code>OkfDocument.Validate()</code> additionally requires <code>title</code> and{' '}
            <code>description</code>.
          </p>
          <p>
            Consumers accept unknown types and keys, broken links, missing indexes and absent optional fields.
            <code>Bundle</code> collects per-file parse problems so valid concepts remain available.
          </p>
        </Chapter>

        <Chapter id="whats-new" title="What's new in v0.3" refText="§13 — changes from v0.2">
          <ul className="plain">
            <li>
              Bare path fields resolve from the containing directory (§6.2).
              Older or undeclared bundles can retry missing targets from the root (§12.1).
            </li>
            <li>
              Only verification events at least as recent as the last meaningful change contribute to the trust tier (§5.3).
            </li>
            <li>
              Root indexes can declare bundle metadata (§8.1), concepts can name replacements (§5.4),
              and path fields can contribute edges to the graph (§6.4).
            </li>
          </ul>
        </Chapter>

        <Chapter id="mapping" title="Section by section" refText="§ → what it defines → type">
          <MapTable
            head={['Section', 'Implemented by']}
            rows={[
              [
                <>§2 Terminology</>,
                <>
                  <code>ConceptId</code> — bundle, concept, and the <strong>concept id</strong> (a file path with{' '}
                  <code>.md</code> removed).
                </>,
              ],
              [
                <>§3 Bundle structure</>,
                <><code>Bundle</code> — a directory tree of UTF-8 markdown; <code>index.md</code>/<code>log.md</code> reserved.</>,
              ],
              [<>§3.2 Concepts, assets and other files</>, <><code>Bundle.Concepts</code>, <code>Bundle.NonConceptFiles</code>, and <code>ResolvedLink.TargetKind</code>.</>],
              [
                <>§4 Concept documents</>,
                <><code>OkfDocument</code>, <code>Frontmatter</code> — YAML frontmatter delimited by <code>---</code>, then a markdown body.</>,
              ],
              [<>§4.2 Body</>, <><code>OkfDocument.Computation()</code> and Markdown rendering in <code>okf-render</code>.</>],
              [
                <>§5 Provenance, trust, and lifecycle</>,
                <>
                  <code>Frontmatter.Sources</code>/<code>Generated</code>/<code>Verified</code>/
                  <code>TrustTier</code>/<code>Status</code>/<code>StaleAfter</code>, and the{' '}
                  <code>Actor</code>/<code>Trust</code>/<code>Provenance</code>/<code>Lifecycle</code> value types.
                </>,
              ],
              [<>§5.2 Generation and verification stamps</>, <><code>BundleConceptWriter.RecordVerifications</code> and <code>ContentChange</code>.</>],
              [<>§5.3 Trust tiers</>, <><code>Trust.CurrentEvents</code>, <code>Trust.DeriveTier</code>, and <code>Frontmatter.TrustTier</code>.</>],
              [<>§5.4 Lifecycle and replacements</>, <><code>Lifecycle</code>, <code>ConceptStatus</code>, <code>Frontmatter.SupersededBy</code>, and <code>Bundle.ReplacementOf</code>.</>],
              [<>§5.5 Freshness</>, <><code>Lifecycle.FreshnessAt</code>, <code>Freshness</code>, and <code>StalePolicy</code>.</>],
              [
                <>§5.3–§5.5 Corpus audit</>,
                <>
                  <code>ConceptAudit</code>, <code>AuditQuery</code>, <code>AuditReport</code> — the corpus-level
                  query behind <code>okf audit</code> and <code>okf_audit</code>: counts for the whole bundle, plus
                  a filterable worklist.
                </>,
              ],
              [
                <>§6 Cross-linking and paths</>,
                <><code>LinkScanner</code>, <code>Bundle.LinksFrom</code>/<code>Backlinks</code> — absolute or relative markdown links; broken links tolerated.</>,
              ],
              [
                <>§6.2 Path-valued fields</>,
                <>
                  <code>OkfDocument.FrontmatterResources()</code>, <code>Bundle.TryResolveResourceKey</code>/
                  <code>ReadResourceText(BundleKey)</code> — the path-valued fields (<code>resource</code>, each{' '}
                  <code>sources[i].resource</code>, and §10.2's <code>computation</code>,{' '}
                  <code>executor.resource</code>, <code>attester.resource</code>, <code>superseded_by</code>).
                  A leading slash selects the root. Other local paths start at the containing directory.
                </>,
              ],
              [<>§6.4 Bundle graph</>, <><code>Bundle.LinksFrom</code> and <code>Bundle.Backlinks</code> include body links and concept edges from path fields.</>],
              [<>§7 Actor convention</>, <><code>Actor.Parse</code> — <code>human:</code>/<code>process:</code>/<code>&lt;producer&gt;/&lt;version&gt;</code>.</>],
              [<>§8 Index files</>, <><code>IndexGenerator</code> — <code>index.md</code> directory listings for progressive disclosure.</>],
              [<>§8.1 Bundle metadata</>, <><code>Bundle.Metadata</code> (<code>BundleMetadata</code>), shown by <code>okf info</code>.</>],
              [<>§9 Log files</>, <><code>ChangeLog</code> — <code>log.md</code> date-grouped change history.</>],
              [
                <>§10 Attested computations</>,
                <>
                  <code>Frontmatter.ComputationContract</code>, <code>OkfDocument.Computation()</code> — shipped in{' '}
                  <strong>0.3.1-preview.1</strong> alongside the host-plugged{' '}
                  <a href="https://www.nuget.org/packages/OKF4net.Attestation">OKF4net.Attestation</a> orchestrator
                  (bind → execute → attest → stale-gate). The contracts it plugs now have a container-based
                  implementation in the repository — see <Link to="/docs/agents#attestation">agents.md</Link>.
                </>,
              ],
              [<>§11.1 Bundle conformance</>, <><code>BundleValidator</code>, <code>ValidationReport.IsConformant</code>, and <code>OkfDocument.ValidateConformance()</code> for concept eligibility.</>],
              [<>§11.2 Consumer rules</>, <><code>Bundle</code>, <code>BundleValidator</code>, and typed <code>Frontmatter</code> accessors.</>],
              [<>§12 Versioning</>, <><code>Bundle.OkfVersion</code>, <code>OkfSpec.Version</code> — optional <code>okf_version</code> declaration.</>],
              [<>§12.1 Compatibility fallback</>, <><code>Bundle.TryResolveResourceKey</code> and <code>Bundle.ResolveResourceKeyAsync</code>.</>],
              [<>§13 Changes from v0.2</>, <><code>Bundle</code> resolves paths and <code>Trust.CurrentEvents</code> determines which verifications count.</>],
              [
                <>Appendix B Changes from v0.1</>,
                <>
                  <code>Frontmatter.LastChangedAt</code> (falls back to legacy <code>timestamp</code>),{' '}
                  <code>OkfDocument.Sources()</code> (falls back to a legacy <code>{'# Citations'}</code> list).
                </>,
              ],
            ]}
          />
        </Chapter>

        <Chapter id="reserved" title="Reserved files" refText="§8, §9 — not concepts">
          <p>
            Two filenames are structural, not concepts: <code>index.md</code> (generated listings) and{' '}
            <code>log.md</code> (change history). OKF4net surfaces them separately — <code>Bundle.IndexKeys</code>{' '}
            and <code>Bundle.LogKeys</code> — and neither counts toward <code>Bundle.Count</code>. Regenerate indexes
            with <code>IndexGenerator.RegenerateIndexes</code> and parse logs with <code>ChangeLog.Parse</code>.
            Invalid reserved files can fail conformance (§11.1). Format findings such as out-of-order log days are reported as warnings.
          </p>
        </Chapter>

        <Chapter id="fidelity" title="Fidelity" refText="implementation and tests">
          <p>
            OKF4net implements the vendored OKF v0.3 spec. The test suite checks CLI snapshots and machine
            outputs against expected results. The repository records its interpretation of ambiguous rules
            and the reference container host’s execution-evidence divergence in <code>docs/spec-conformance/</code>.
          </p>
          <ul className="plain">
            <li>
              <strong>Permissive by construction.</strong> <code>Bundle.Load</code> collects parse failures in{' '}
              <code>ParseProblems</code> and retains broken links as graph edges to missing concepts — §11's
              tolerance, made structural.
            </li>
            <li>
              <strong>Frontmatter is preserved whole.</strong> Typed getters read from the full ordered mapping, including unknown keys (§4.1).
            </li>
            <li>
              <strong>YAML 1.2 Core Schema.</strong> Frontmatter uses the library’s YAML 1.2 reader (§4).
            </li>
            <li>
              <strong>"Citations" isn't a section anymore.</strong> Appendix B.1's legacy body <code>{'# Citations'}</code>{' '}
              fallback is what used to be v0.1's §8 — superseded by frontmatter <code>sources</code> (§5.1); a{' '}
              <code>references/</code> subdirectory (§6.3) is a naming convention for external material, not a
              requirement.
            </li>
          </ul>
          <Next>
            → <Link to="/docs/library">library.md</Link> — the types up close ·{' '}
            <a href="https://github.com/open-knowledge-format/open-knowledge-format/blob/main/SPEC.md">
              the upstream spec ↗
            </a>
          </Next>
        </Chapter>
      </div>
    </DocsLayout>
  )
}
