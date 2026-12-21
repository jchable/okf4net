# Frozen snapshot documents (#181)

A loaded `Bundle` owns its concept documents (OKF v0.3 §3.2 and §4.1). Each public read of a loaded document's `Frontmatter` returns an editable deep copy. Keep that copy for a set of edits, then pass it to the writer to persist them. Standalone documents from parsing, construction, or the builder still expose their editable frontmatter directly.

| Mutation path | Protection |
| --- | --- |
| `Frontmatter.Set`, `AsMapping`, and `Get` | A loaded document returns a detached `Frontmatter` and root YAML mapping. The typed getters for tags, sources, verification events, and computation parameters and receipts already project fresh collections. The other typed fields return scalars or value types. |
| `YamlMapping.Insert`, `Remove`, and internal `PushRaw` | The copy includes every mapping, including those reached through `Get`, `YamlValue.AsMapping`, or `Entries`, and those used as keys. `Entries` already protects its list structure. |
| `YamlSequence.Items` and `YamlValue.AsSequence` | Each copied sequence owns its item storage, and every nested collection is copied. A cast to a writable collection can affect only the detached data. |
| `YamlValue.Tag` and scalar `Value` members | Tags are internal init-only and scalar payloads are get-only. Copies share the immutable scalars and tag strings. |
| `OkfDocument.Frontmatter`, `Body`, and document helpers | Frontmatter is the only mutable stored member. `Body` is a string, `Links`, `Citations`, `Sources`, and `FrontmatterResources` produce results per call, and `Computation` returns a value with strings. `Bundle.Concepts` protects its list structure so a caller cannot replace a stored document by downcasting. |
| `Bundle.Metadata.Extensions` (§8.1) | Return a detached YAML mapping with the same protection for nested root-index extension values. |

The mutation audit searched `src/`, `producers/`, `samples/`, and `tests/`. No application caller in `src/`, `producers/src/`, or `samples/` changes YAML obtained from a loaded `Bundle`. `BundleConceptWriter` shallow-copies caller input and copies a nested generation stamp before updating it. Its other edits and the edits in `IndexGenerator`, CLI `fmt`, and producer `BundleWriter.MergeFrontmatter` and `BundleDrift` use separately parsed or newly built data. `OkfDocumentBuilder` likewise builds its own mapping. The attestation test that changes a loaded executor contract exercises the isolation guarantee. The malformed input test covers the storage-originated error. The validator's synthetic cycle test supplies standalone frontmatter to the same diagnostic walk, since parsed bundle documents cannot contain a YAML cycle.

The existing iterative YAML collection copier preserves tags, typed keys, order, and values. The public copy costs time and transient storage linear in the frontmatter size. Loading adds one marker field per `OkfDocument` and one list wrapper per bundle. The isolated `SnapshotMemoryCalibrationTests` guard the retained-memory estimate.

- **Stored frontmatter.** Core search, validation, graph construction, audit, and resource enumeration read it directly. Agent tools and context, catalog search and memory, viewer index and pages, and CLI JSON read it to project scalars, fresh collections, or rendered text.
- **Public copies.** Callers obtaining mutable frontmatter or root-index extensions receive detached data. Attestation uses the public accessor once per concept per operation and reuses the copy across the stages of a run.
- **Standalone documents.** Root-index loading, MCP bundle discovery, CLI parsing and formatting, and the writer, editor, and index generator read freshly parsed or constructed frontmatter. Their reads do not invoke the snapshot copy branch.
