# OKF4net

[![CI](https://github.com/jchable/okf4net/actions/workflows/ci.yml/badge.svg)](https://github.com/jchable/okf4net/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/OKF4net.svg)](https://www.nuget.org/packages/OKF4net)
[![License: LGPL-3.0-or-later](https://img.shields.io/badge/License-LGPL--3.0--or--later-blue.svg)](LICENSE)
[![Docs](https://img.shields.io/badge/docs-jchable.github.io%2Fokf4net-6f42c1.svg)](https://jchable.github.io/okf4net/)

A **zero-dependency .NET (C#) implementation** of the [Open Knowledge Format
(OKF) v0.3](https://github.com/open-knowledge-format/open-knowledge-format/blob/main/SPEC.md) —
Google's open, human- and agent-friendly format for representing *knowledge* as
a directory of markdown files with YAML frontmatter.

> OKF is intentionally minimal: "if you can `cat` a file, you can read OKF; if
> you can `git clone` a repo, you can ship it." This project honors that
> spirit — it is implemented entirely on the .NET **base class library**, with
> **no third-party dependencies** (it includes its own YAML 1.2 reader,
> markdown link scanner, directory walker, and CLI argument parsing).
>
> OKF4net is an independent, zero-dependency .NET implementation of the Open
> Knowledge Format, built from the OKF v0.3 specification. It is backed by an
> extensive test suite, including snapshot comparisons of the CLI's output and full-projection
> tests of its machine outputs (see [`tests/fixtures/`](tests/fixtures/README.md)). Everything it builds is
> LGPL-3.0-or-later; see [`NOTICE`](NOTICE).

**📖 [Documentation & project site → jchable.github.io/okf4net](https://jchable.github.io/okf4net/)** —
a guided project overview, getting-started walkthroughs, and developer docs:
[getting started](https://jchable.github.io/okf4net/docs/getting-started/) ·
[guides](https://jchable.github.io/okf4net/docs/guides/) ·
[CLI reference](https://jchable.github.io/okf4net/docs/cli/) ·
[library reference](https://jchable.github.io/okf4net/docs/library/) ·
[MCP](https://jchable.github.io/okf4net/docs/mcp/) ·
[spec mapping](https://jchable.github.io/okf4net/docs/spec/).
This README is the technical reference; the site is the friendlier entry point
for newcomers.

**Tutorials** (in this repository, every step run against the current code):
[library users](docs/tutorials/library-users.md) — write, index, load and
validate a bundle through the provider API ·
[agent builders](docs/tutorials/agent-builders.md) — expose a bundle through
`OKF4net.Agents` and `okf-mcp` ·
[adopting OKF on an existing docs folder](docs/tutorials/adopting-okf-on-an-existing-docs-folder.md) —
a real third-party project's docs converted with `okf` (#164).

<!-- -->

> **Want to contribute?** OKF4net is a young, welcoming project with a clear
> [roadmap](ROADMAP.md) and issues labelled
> [`good first issue`](https://github.com/jchable/okf4net/labels/good%20first%20issue).
> No prior OKF knowledge required — see [Contributing & roadmap](#contributing--roadmap).

## What OKF is

- A **bundle** is a directory tree holding UTF-8 markdown concepts and other
  files (the unit of distribution).
- A **concept** is a non-reserved `.md` file with a readable YAML **frontmatter**
  mapping containing a non-empty `type`, followed by a markdown **body**.
- A **concept id** is the file's path within the bundle with `.md` removed
  (`tables/users.md` → `tables/users`). IDs preserve spaces, accents and case
  in names permitted by the bundle provider. Catalog, scope and memory
  identifiers still use ASCII.
- Concepts **cross-link** via ordinary Markdown links. `/tables/users.md`
  starts at the bundle root, while `other.md` and `./other.md` start beside
  the file containing the link. Include `.md` for a concept and percent-encode
  spaces and reserved characters, as in `my%20concept.md`.
- The reserved `index.md` and `log.md` files provide directory listings and
  change history, respectively (v0.3 §8–§9). Index headings group linked entries.
  Only the root index can have frontmatter, with optional `okf_version`,
  `title`, `description`, `license` and extension keys. A license can name
  an in-bundle file or use SPDX expression syntax. `Bundle.Metadata` exposes
  those fields on `BundleMetadata` as `OkfVersion`, `Title`, `Description`,
  `License` and `Extensions`. The metadata applies to the bundle.
- Logs group prose or list entries under calendar-valid `YYYY-MM-DD` level-two
  headings, newest first. A leading bold kind is optional. Frontmatter in a
  log is an error.
- **Conformance** requires frontmatter blocks to parse as YAML mappings and
  reserved files to follow their structure. Other `.md` files without a non-empty
  `type` are skipped with a warning (v0.3 §3.2, §11.1); unknown types and keys,
  broken links and missing optional fields are tolerated.

See [mapping to the spec](#mapping-to-the-spec) below for the section-by-section
mapping, or the longer
[What OKF is](https://jchable.github.io/okf4net/what-okf-is/) page on the site.

## Projects & packages

OKF4net ships as several projects. The core library is the foundation; each
other project layers a specific integration on top and points back to it.

| Project                  | NuGet package             | Responsibility                                                              | Deep dive                                                     |
|--------------------------|---------------------------|----------------------------------------------------------------------------|--------------------------------------------------------------|
| `OKF4net`                | `OKF4net`                 | Zero-dependency core library: parse, validate, index, graph OKF bundles.   | [Library overview](#library-overview)                        |
| `OKF4net.Cli`            | `OKF4net.Cli` (the `okf` dotnet tool; also Native AOT `okf` binaries) | The `okf` command-line tool (`validate`/`audit`/`verify`/`info`/`index`/`graph`/`passages`/`parse`/`fmt`). | [As a CLI](#as-a-cli)                                    |
| `OKF4net.Render`         | — (Native AOT `okf-render` binary, no PackageId) | Standalone CLI: generates a browsable HTML site from a bundle. | [As a CLI](#as-a-cli)                                        |
| `OKF4net.Viewer`         | — (ships inside the `okf-render` binary, not packed by `release.yml`) | Static HTML site generation for a bundle; backs `okf-render`. | [As a CLI](#as-a-cli)                                        |
| `OKF4net.Agents`         | `OKF4net.Agents`          | Microsoft Agent Framework tools + `OkfContextProvider` (context & memory). | [Microsoft Agent Framework](#using-okf4net-with-microsoft-agent-framework) |
| `OKF4net.Catalog`        | `OKF4net.Catalog`         | Catalog of OKF bundles (local or any provider): `catalog.json` + resolver. | [Local catalog](#local-catalog-okf4netcatalog) · [README](src/OKF4net.Catalog/README.md) |
| `OKF4net.Catalog.Hosting`| `OKF4net.Catalog.Hosting` | `IServiceCollection` integration (`AddKnowledge`) for the catalog.         | [README](src/OKF4net.Catalog.Hosting/README.md)              |
| `OKF4net.Catalog.EmbeddedResources` | `OKF4net.Catalog.EmbeddedResources` | `"provider": "embedded"` in `catalog.json`: a bundle embedded in an assembly the host hands over. | [README](src/OKF4net.Catalog.EmbeddedResources/README.md) |
| `OKF4net.Catalog.S3` | `OKF4net.Catalog.S3` | `"provider": "s3"` in `catalog.json`, over connections the host declares. | [README](src/OKF4net.Catalog.S3/README.md) |
| `OKF4net.Providers.EmbeddedResources` | `OKF4net.Providers.EmbeddedResources` | A bundle shipped inside your assembly: the `OkfBundle` MSBuild item and a read-only provider; BCL only. | [README](src/OKF4net.Providers.EmbeddedResources/README.md) |
| `OKF4net.Providers.S3` | `OKF4net.Providers.S3` | A bundle in Amazon S3 or an S3-compatible store (read-only, async; depends on `AWSSDK.S3`). | [README](src/OKF4net.Providers.S3/README.md) |
| `OKF4net.Mcp`            | `OKF4net.Mcp`             | Local MCP server exposing an OKF bundle to Claude Desktop / Claude Code.    | [Use OKF in Claude (MCP)](#use-okf-in-claude-mcp) · [README](src/OKF4net.Mcp/README.md) |
| `OKF4net.Attestation`    | `OKF4net.Attestation`    | Host-plugged §10 attested-computation orchestration (bind → execute → attest). | [Attested computation](#attested-computation-okf4netattestation) · [README](src/OKF4net.Attestation/README.md) |
| `OKF4net.Attestation.Containers` | — (not packed by `release.yml`; needs a container engine on `PATH`) | Runs a bundle's sanctioned script/SQL and its attester in real containers (Docker/Podman/nerdctl), never reimplemented in C#. | [README](src/OKF4net.Attestation.Containers/README.md) |

## Library overview

| Type / namespace                          | Responsibility                                                            |
|--------------------------------------------|----------------------------------------------------------------------------|
| `OKF4net.Yaml.YamlValue` / `YamlMapping`   | The value model of frontmatter: YAML 1.2 core-schema values, plus the tag a value keeps outside it |
| `OKF4net.Yaml.YamlValue.Parse` / `YamlEmitter` | YAML 1.2 reader entry point (core schema), and the emitter of its one canonical form |
| `OKF4net.OkfDocument`                      | Frontmatter + body; parse / serialize / validate (§4)                      |
| `OKF4net.Frontmatter`                      | Typed accessors over an order-preserving mapping (§4.1)                    |
| `OKF4net.ConceptId`                        | `ConceptId` ↔ path conversion and segment validation (§2)                  |
| `OKF4net.Actor` / `Trust` / `Provenance` / `Lifecycle` | Provenance, trust, and lifecycle value types and parsing (§5, §7) |
| `OKF4net.LinkScanner`                      | Markdown link extraction, classification, legacy citations (§6.1, Appendix B.1)   |
| `OKF4net.Bundle`                           | `Bundle.Load` — walk a tree, build the concept graph + backlinks (§3, §6)  |
| `OKF4net.IndexGenerator`                   | Generate `index.md` directory listings (§8)                                |
| `OKF4net.ChangeLog`                        | Parse / build `log.md` update histories (§9)                               |
| `OKF4net.BundleValidator`                  | §11 conformance checking with severity-tagged diagnostics                  |

The split follows the OKF reference implementation's `bundle/` package
(`document.py`, `index.py`, `paths.py`) so behaviour stays spec-compatible:
the document parser, validator, and index generator are verified by an
extensive test suite, including snapshot comparisons of the CLI's output.

### Design choices

- **Frontmatter preserves everything.** Rather than deserializing into a fixed
  type (which would drop producer-defined keys), `Frontmatter` keeps the full
  ordered mapping and layers typed getters (`Type`, `Title`, `Tags`, …) on
  top. This satisfies the spec's requirement that consumers preserve unknown
  keys when round-tripping.
- **Permissive loading.** `Bundle.Load` collects frontmatter parse failures in
  `ParseProblems` and keeps going. `Concepts`, `Count`, `IsEmpty` and `Get` see
  only concepts; `NonConceptFiles` records other non-reserved `.md` keys and
  reasons (`NoFrontmatter`, `NoType`, `NotUtf8`). Links to existing non-concepts and
  reserved Markdown files are valid, neither broken nor graph edges (v0.3 §6.1).
  `ResolvedLink.TargetIsNonConceptFile` distinguishes them; `Exists` still means a concept exists.
  Invalid UTF-8 produces a per-file `NotUtf8` diagnostic with no field.
  With an exact opening `---` followed by CR or LF, it is a validation error
  and the file enters `ParseProblems`. Otherwise it is a warning. Loading
  continues in both cases.
  `info` and audit reports (including JSON and `okf_audit`) show `nonConceptFileCount`
  (`non-concepts` in text) only when nonzero; filtered CLI audit lists are unchanged.
- **Two levels of validation.** `OkfDocument.ValidateConformance()` checks
  concept eligibility (a non-empty `type`, v0.3 §3.2), not bundle conformance.
  The §11.2 absence rule covers missing or null `type`, empty text, and empty lists.
  The §3.2 membership test also excludes empty mappings. Zero, `false`, and
  non-empty mappings qualify as present values.
  `OkfDocument.Validate()` is the stricter producer-side check: `type`, `title` and `description`
  (`Frontmatter.RequiredKeys`). `timestamp` is a legacy Appendix B.1 field since the
  v0.2 bump and is not required.
- **Value reading (OKF v0.3 §5, §11.2; lot 4).** Typed accessors treat `null`,
  `""` and `[]` as absent, including subkeys; raw `Frontmatter.Get`/`AsMapping`
  keep them for inspection and editing. Empty titles use the file stem. Empty
  `status` means stable and empty `stale_after` means no deadline. `{}` is not
  absent. `tags`, `sources`, `verified`, `parameters` and `executor.receipt`
  accept one item as a list of one and ignore empty list items. A scalar
  `tags: sales, emea` is one tag; write `[sales, emea]` for two.
  Verification entries without `by` or `at`, sources without `resource`, and
  parameters without `name` or `type` are ignored with warnings. Typed lists
  can therefore be shorter than the stored lists, and incomplete verification
  events no longer raise trust. Writers retain ignored entries. `generated`
  without `by` warns but keeps its change date so older reviews do not appear
  current merely because an actor is missing.
- **Dates (OKF v0.3 §5; lot 4).** `generated.at`, `verified[].at`, `stale_after`,
  `sources[].last_modified`, and `usage_window.from`/`to` (also per-source)
  accept a full date (`2026-06-30`, midnight UTC) or RFC 3339 date-time with
  seconds and an offset (`2026-06-30T14:00:00Z`). Lowercase `t`/`z`, leap seconds
  and offsets through `±23:59` are accepted; fractions beyond seven digits
  are truncated. Other spellings warn and yield no instant. The legacy
  `timestamp` fallback keeps its tolerant reading. An unreadable event date
  makes that event non-current. An unreadable date in a generation mapping
  makes every event non-current. An unreadable deadline yields
  `Freshness.Unreadable` and is refused by `StalePolicy` in `Strict` and
  `Tolerate` modes. See the
  [migration notes](CHANGELOG.md#unreleased) for the public API changes.
- **YAML 1.2, core schema.** Frontmatter is read as YAML 1.2 (revision
  1.2.2) with the core schema, the reading OKF v0.3 §4 fixes, by the library's
  own reader. The reader follows the YAML grammar, and the public
  [yaml-test-suite](https://github.com/yaml/yaml-test-suite) judges it: every
  one of its 402 cases reads as the suite records (an `error` case is refused),
  with LF, CRLF or lone-CR line breaks; every valid case builds except the two
  that hold a duplicate key (`2JQS`, `X38W`), refused as below; and each of the
  279 valid cases that record their values as JSON builds exactly those values
  (282 cases hold an `in.json`; the other three are `error` cases, refused).
  The suite is vendored under
  [`tests/yaml-test-suite/`](tests/yaml-test-suite/README.md) (MIT) as test
  data; no package or binary carries it.

  *What is read.*
  - The text between the two fences is one YAML document whose root is a
    mapping. An empty or comment-only block, a null root (`~`, `null`,
    `--- # nothing`), a non-mapping root and a second document are errors.
    Write `{}` for an empty mapping; without `type`, it is a non-concept.
  - Everything YAML 1.2 allows inside it: anchors and aliases (an alias is a
    copy of the anchored value), tags, flow collections and quoted scalars over
    several lines, complex `?` keys, compact sequences (`- - x`), every escape
    (`\x41`, `\U0001F600`, `\e`, `\N`, `\_`, `\L`, `\P`, `\a`, `\v`),
    block scalars with an indentation indicator (`|2`). Directives and
    document markers are YAML too, on any line that is not exactly `---`:
    `%YAML 1.x` is accepted and the block read as YAML 1.2 all the same
    (another 1.x version gets a warning), another major version is refused.
    A directive must be followed by a document start, and a bare `---` line is
    the closing fence, so a block with a `%YAML` or `%TAG` directive starts its
    document with a line such as `--- # tags`.
  - A plain scalar resolves by the core-schema table: `null`, `Null`, `NULL`,
    `~` and the empty value are null; `true`/`false` in those three casings are
    booleans; `[-+]?[0-9]+`, `0o[0-7]+` and `0x[0-9a-fA-F]+` are integers;
    `1.5`, `.5`, `12.`, `1e3`, `-2E+05`, `.inf`, `+.Inf` and `.nan` are floats;
    everything else is text. So `007` is the integer 7 and `0x1F` is 31, while
    `yes`, `no`, `on`, `off` and dates stay text. A quoted or block scalar is
    always text. A core tag applies whatever the style (`!!str 007` is the text
    `007`, `!!int "12"` the integer 12, `!!int abc` an error). Any other tag is
    kept on the value (`YamlValue.Tag`, in its resolved form) and the content
    read as text, sequence or mapping. An integer outside the signed 64-bit
    range is refused (quote it if it is an identifier); a float out of range
    rounds as IEEE 754 does (`1e400` is `.inf`).
  - Two keys of one mapping that YAML holds equal (same tag, same value: `a`
    and `"a"`, `1` and `01`, two mappings with the same entries in another
    order) are refused, at any depth; the error names the key and both lines.
    The core schema has no merge key, so `<<` is an ordinary key, and a repeated
    `<<` is a duplicate too.
  - A line ends at LF, CRLF or a lone CR.
  - YAML 1.2 refuses what the old subset let through: a plain value holding
    `: ` (`description: Note: text`; put it in quotes), a plain scalar starting
    with `@` or `` ` ``, `[a,,b]`, an unknown escape (`"a\qb"`), a raw control
    character, a "blank" line made of a no-break space or a form feed, text
    glued to a closing quote, a byte-order mark outside a quoted scalar
    anywhere but before the document (`k: a<BOM>b`; a quoted `"a<BOM>b"` is
    accepted, so remove it or quote the value that holds it). Each
    message gives the line, counted from the first line after the opening
    fence, and says what to do when that is simple.

  `YamlMapping.Get`, `ContainsKey`, `Insert`, `Remove` and `Keys` (so
  `Frontmatter.ExtensionKeys`) see the untagged text keys only: YAML holds `!x
  title: T` a different key from `title`, and it stays reachable through
  `Entries`.

  *Resource bounds.* They are the only reasons valid YAML is refused, each
  checked before the work it guards (the alias bounds before any copy) and
  named in its message:

  | Bound (per document) | Value | Message |
  |---|---|---|
  | Nesting of collections, in the text and in the value as aliases expand it | 1 000 | `nesting depth limit exceeded` |
  | Nodes copied by aliases, descendants and mapping keys included | 100 000 | `alias expansion limit exceeded: more than 100000 nodes copied by aliases` |
  | Characters copied by aliases: the scalars' text and the tags the copies keep | 16 777 216 | `alias expansion limit exceeded: more than 16777216 characters copied by aliases` |
  | Indentation the copies would take when written (2 × their depth, per copied node) | 16 777 216 characters | `alias expansion limit exceeded: more than 16777216 characters of indentation copied by aliases` |
  | Characters of the tags resolved through a handle (`!!`, a `%TAG` prefix) | 16 777 216 | `tag expansion limit exceeded: more than 16777216 characters of resolved tags` |
  | An alias inside the node it names (`&a [*a]`) | refused | `alias *a refers to the node that contains it` |
  | An integer outside the signed 64-bit range | refused | `integer out of the signed 64-bit range; quote the value if it is an identifier` |

  YAML itself limits an implicit key to 1 024 characters; a longer one is
  refused with a message that says to write it as an explicit key after `? `.
  The reader never recurses, and its work grows linearly with its input (a key
  that is a mapping sorts its entries, the one n log n term). What
  aliases and tags add to a loaded image counts toward the memory estimate
  (see "Loading through a provider" below).

  *What the emitter writes* (`YamlEmitter`, `OkfDocument.Serialize`, every
  write path). One canonical block form: no anchors or aliases (a copy is
  written in full), no flow collections except an empty `[]` or `{}`, a
  multi-line text as one double-quoted line with `\n` escapes. It quotes a text
  the reader would not read back as the same text, and also one a YAML 1.1
  reader would take for a boolean or a number (`y`, `n`, `yes`, `no`, `on`,
  `off` in their case variants, `0b101`, `1_000`, `1:30`), keys included; dates
  stay plain. Inside double quotes it escapes DEL, the C1 controls, U+FFFE and
  U+FFFF. It writes back a tag the reader kept, in a form that needs no
  directive (`!name`, `!!name`, `!<uri>`, with `%XX` escapes; a tagged root as
  `--- !tag`), and creates none. A key that is a collection, or a text longer
  than 1 024 characters once written, is written as an explicit `? ` key. It
  throws `YamlEmitException` for a mapping built in code with two keys YAML
  holds equal, for a tag it cannot write back (a core tag, `!`, a tag only a
  `%TAG` directive can express) or a tag on a non-text scalar, and when its
  output bounds are passed (a value shared by reference written again past
  16 MiB, a text past 256 MiB, too deep for the stack). So it can refuse a value
  the reader accepted, when escaping or sharing takes that value past those
  bounds. It writes a whole file on a creation, for `okf fmt`, and for
  `WriteConcept` over a file whose text can be read but gives no usable frontmatter or, under `None`, after three
  conflicts (see the table under the writer below): any other write over an
  existing file writes in this form only what it changes.

  *What a write keeps* (v0.3 §4: a producer that modifies a file does not
  re-serialize what it did not change). Every write over an existing file
  (`WriteConcept` and `okf_write_concept`, `AppendToConceptAtomic` and so
  memory capture and `FileMemoryStore`, `okf verify` and `okf_verify`, the root
  `index.md`) starts from the file's text and the document wanted, and rewrites
  only the nodes that differ, each at the smallest grain that holds it: a
  scalar written on one line, replaced in place, in a flow collection too (its
  key, the spacing and an end-of-line comment stay); else the value of the
  nearest block entry or item that holds the change; an entry added after the
  last one of its block collection; an entry removed with its whole lines.
  Every byte outside those zones stays: comments,
  quoting, number spellings (`007`, `0.30`), layout, tags, line breaks, and the
  file's key order (a key the document leaves out is removed, a new one goes
  last in its mapping). A comment on the lines of a rewritten or removed value
  goes with it; a comment line before an entry or after its last line stays.
  Comments are tied to lines, not to values: a new key lands before an indented
  comment line that ends the previous key's list, list items are matched by
  position (removing the first item leaves its end-of-line comment on the line
  that then holds the next one), and a new `verified` stamp is written in block
  form beside stamps written in flow.
  The whole frontmatter is emitted again, every value kept but its comments,
  quoting and layout lost, when an anchor that an alias uses ties the change to
  what does not change, when the change sits under a root key written with
  `? ` (under a nested one, the value of the entry around it is rewritten),
  when the root mapping is written in flow (`{ … }`), or when the root
  mapping's tag changes. Written lines take the
  line break of the line they replace, inserted ones that of the line before
  them. The body is compared as `OkfDocument.Parse` reads it (CRLF as LF,
  trailing line breaks not counted): an equal body keeps every byte, so a write
  can neither add nor remove trailing blank lines; a body that continues the
  old one keeps its bytes and gets the new lines in the file's line break; any
  other replaces everything after the closing fence. In a file whose opening
  fence ends with a lone CR, every CR of the body written is a line break, as
  the reader takes it. The result is read back and must be the wanted document
  (`.nan` equal to itself), or the edit is made again at a coarser grain; an
  edit that still cannot be made without changing a value writes nothing and
  returns an error. `okfgen --update` still writes each concept anew.

  *Fences.* A fence is a line that is exactly `---`, ended by LF, CRLF or a
  lone CR (v0.3 §4). A first line that is `---` followed by spaces or tabs
  opens no frontmatter; `okf validate` flags it with a warning next to the
  `MissingType` warning, as it does an indented or BOM-prefixed first line. As
  a closing line it does not close the block, and the error names its file
  line. An indented `---` inside the block is YAML content, valid or not by the
  grammar. A file whose line breaks are all lone CRs has a frontmatter, and its
  `Body` has LF line breaks like any other. `log.md` uses the same fence rule
  to recognize a leading YAML mapping. Its Markdown outline also recognizes
  day headings across LF, CRLF and lone CR.

  *Warnings* (`okf validate`; none changes the verdict): a value the library
  reads as text written so that YAML reads a number or a boolean
  (`ScalarNotText`, with the field and the value read: `title: 007` shows as
  `7`; put it in quotes), a tag outside the core schema (`CustomYamlTag`), a
  `<<` key (`MergeKey`), a `%YAML` directive other than 1.2
  (`YamlVersionDirective`), and a first line that is `---` followed by blanks
  (`FrontmatterFenceTrailingBlanks`). The text fields are those a typed getter
  reads as text, whatever the concept's `type`: `type`, `title`,
  `description`, `resource`, `tags`, `timestamp`, `status`, `stale_after`,
  `generated` and `verified` `by`/`at`, the text members of `sources`,
  `usage_window`, `runtime`, `parameters[].name`/`type`, `computation`,
  `executor.resource`/`receipt`, `attester.resource`, and the root index's
  `okf_version`.

## Usage

### As a library

A concern-by-concern API walkthrough lives in the
[library docs on the site](https://jchable.github.io/okf4net/docs/library/),
and [the library users' tutorial](docs/tutorials/library-users.md) builds a
bundle end to end with the asynchronous provider API; below is the short
version.

```csharp
using OKF4net;

var bundle = Bundle.Load("./my_bundle");
Console.WriteLine($"{bundle.Count} concepts");

// Conformance check (§11).
var report = BundleValidator.Validate(bundle);
if (report.IsConformant)
{
    Console.WriteLine($"conformant with OKF v{OkfSpec.Version}");
}

// Traverse outgoing concept edges.
var id = ConceptId.Parse("tables/orders");
foreach (var link in bundle.LinksFrom(id))
{
    if (link.TargetKind == LinkTargetKind.Concept && link.Target is { } target)
    {
        Console.WriteLine($"{id} -> {target} ({link.Field ?? "body"})");
    }
}
foreach (var backlink in bundle.Backlinks(id))
{
    Console.WriteLine($"cited by {backlink}");
}
```

Markdown links and frontmatter path fields use the same local path rules
(v0.3 §6). A URI scheme such as `https:` or `urn:`, or a leading `//`, denotes
an external reference. For a local target, the resolver removes the query
and fragment, decodes each segment once and checks that traversal stays inside
the bundle. Path matching is case-sensitive. Writers refuse case-only siblings.

`OkfDocument.FrontmatterResources()` enumerates `resource`,
`sources[].resource`, `computation`, `executor.resource`, `attester.resource`
and `superseded_by` when present. A source value with an unencoded space and
no URI scheme or `//` is handled as a scope descriptor. For a path field with
no leading `/`, `Bundle.ResolveResourceKeyAsync` retries a missing local
object from the root when the bundle declares `okf_version` 0.2 or earlier
or omits it. Body links and fields in bundles with newer or unreadable
versions have no root retry.

`LinksFrom` includes each internal body-link occurrence and each path-field
edge to a concept, once per field and target. `ResolvedLink.Field` is null
for body links, `Key` holds the candidate when available, and `TargetKind`
describes the destination. `Target` is nullable. Links to assets, directories
and other Markdown files can be valid. `BrokenLinks` reports missing Markdown
body targets, and `Backlinks` lists each source concept once. For a deprecated
concept, `Bundle.ReplacementOf` follows `Frontmatter.SupersededBy` and returns
the replacement or a reason a chain could not be followed.

Parsing and round-tripping a single document:

```csharp
using OKF4net;

var doc = OkfDocument.Parse("---\ntype: Metric\ntitle: DAU\n---\n\n# Body\n");
Console.WriteLine(doc.Frontmatter.Type); // "Metric"
doc.ValidateConformance(); // throws DocumentValidationException on failure

// Serialize() preserves frontmatter key order and the body.
var text = doc.Serialize();
```

Reading and appending to a bundle's `log.md` change history (§9):

`ChangeLog.Parse` reads days from top-level ATX and setext headings of level two
and ends each day at the next top-level heading. It skips a leading YAML mapping
and keeps multiline entry text without the list marker indentation.
`ChangeLog.ToMarkdown` indents continuation lines for round trips.
`ChangeLog.IsIsoDate` checks the Gregorian calendar, including year `0000`.
Validation reports any leading block delimited by exact `---` lines as
`LogHasFrontmatter`. `AppendLog` inserts text at the end of a matching day or
adds a new day in date order. It uses the file's line endings and writes only
if the new entry and all previous days and entries read back. An insertion
hidden by an unclosed code fence, HTML comment or preformatted block returns an error.

```csharp
using OKF4net;

var log = ChangeLog.Parse(File.ReadAllText("./my_bundle/log.md"));
foreach (var day in log.Days) // newest first, by convention
{
    foreach (var entry in day.Entries)
    {
        Console.WriteLine($"{day.Date} {entry.Kind}: {entry.Text}"); // Kind is null without a **bold** marker
    }
}

// Appending goes through the writer, not through File.WriteAllText: it writes
// through the bundle's provider, under the write lock, conditioned on the
// version it read, and throws BundleReadOnlyException over a read-only provider.
// (ChangeLog, LogDay and LogEntry remain the immutable model to parse and render.)
var writer = new BundleConceptWriter("./my_bundle");
Console.WriteLine(writer.AppendLog("Update", "Documented the refunds table."));
```

### Loading through a provider

`Bundle.Load(string root)` is now an overload over the default
`FileSystemBundleProvider` (it still throws `BundleLoadException` for a root
that is not a directory, before delegating). A host can load through any `IBundleProvider`
(`OKF4net.Providers`) — a key space of objects, read-only unless the provider
declares `Capabilities.CanWrite` — with `await Bundle.LoadAsync(provider, new
BundleLoadOptions { Limits = …, KeyPolicy = … }, ct)`. The provider contract is
asynchronous at the I/O edges (`ValueTask`, `IAsyncEnumerable`, a required
`CancellationToken`); queries on the loaded image stay synchronous. A provider
whose operations always complete before they return says so with
`Capabilities.CompletesSynchronously` (the filesystem provider does): only such a
provider serves the synchronous entry points (`Bundle.Load(string)`, the writer's
and the index generator's `string` overloads, `BundleValidator.Validate`), which
never wait — a pending read is cancelled and the call throws
`InvalidOperationException` naming the async overload, and a synchronous write is
refused before any I/O starts. `LoadAsync` reads the concepts with at most
`BundleLimits.MaxConcurrentRequests` reads in flight, and reports the failing key
of the smallest rank whatever finished first. Every image reports the memory it
takes as an estimate, `Bundle.EstimatedMemoryBytes`: a linear model over the size
of the concept objects read, their names (key and location) and the links they hold, plus terms for what a
frontmatter builds beyond its own bytes (the nodes its text writes out, their
collections and mapping entries, the nodes its aliases copy and the collections
among those, and the tags its values keep: `[{},{},…]` takes about thirty times
its text, and a kilobyte of YAML can copy 100 000 nodes), calibrated against
retained bytes. Non-concepts retain only their keys and classifications, which are
counted too; their discarded text remains conservatively charged. It
is an approximation, not a heap measurement. A host can bound it with
`BundleLoadOptions.MemoryCeilingBytes` (no ceiling by default). A load that would
exceed the ceiling is refused with `BundleMemoryCeilingExceededException`, inside
the `BundleLoadException`, carrying the ceiling and the estimate. The refusal
comes before any read when the sizes the listing declares already exceed it,
and the load checks the running estimate as it reads concepts. It also checks
the graph's charge before returning the image. The ceiling bounds one image.
During a refresh the previous image is still held, so the peak can reach twice
the ceiling. A `BundleHandle` whose reload is refused keeps serving its previous
image, flagged stale. The default estimate uses a fixed charge per link and can
undercount long resolved keys and target IDs.

Hosts can opt into compact resident bodies at load time.

```csharp
using OKF4net;
using OKF4net.Providers;

var provider = new FileSystemBundleProvider("/path/to/bundle");
var options = new BundleLoadOptions
{
    MemoryCeilingBytes = 128L * 1024 * 1024,
    BodyOptions = new BundleBodyOptions { Storage = BundleBodyStorageMode.Compact },
};
var bundle = await Bundle.LoadAsync(provider, options);
```

Compact mode keeps each parsed concept body (OKF v0.3 §4) resident as UTF-8.
The ceiling accounts for retained storage as loading progresses, including
the UTF-8 arrays, frontmatter, scanned link text and resolved link paths.
The estimate excludes temporary read and decode buffers. Pooled decode buffers
are cleared on return, and bodies above 1,048,576 UTF-16 code units use unpooled
buffers. Body-heavy ASCII bundles can see the largest savings.
CJK-heavy or frontmatter-heavy bundles can have a similar or larger estimate.
`OkfDocument.Body` decodes to a string on each access. Serialization, validation,
search scores, ranking and output bytes follow the same rules in both modes.
`ConceptSearch.SearchAsync` offers the same ranking with optional excerpts and
reports complete body coverage for either resident representation.
Omit `BodyOptions` to keep the default UTF-16 storage and its declared-size
preflight.

Hosts that need to fit a larger bundle can opt into evictable bodies. This
keeps frontmatter, graph links and the keys and versions needed for pinned
reads in memory. The required positive ceiling must fit this skeleton.

```csharp
using OKF4net;
using OKF4net.Providers;

var provider = new FileSystemBundleProvider("/path/to/bundle");
using var handle = new BundleHandle(provider, new BundleLoadOptions
{
    MemoryCeilingBytes = 128L * 1024 * 1024,
    BodyOptions = new BundleBodyOptions
    {
        Storage = BundleBodyStorageMode.Evictable,
        Search = BundleBodySearchMode.Fast,
        MaxCacheBytes = 32L * 1024 * 1024,
    },
});
var image = await handle.GetCurrentAsync();
var search = await ConceptSearch.SearchAsync(image, "revenue", includeExcerpts: true);
Console.WriteLine($"Concepts scored without their body: {search.Coverage.ScoredWithoutBody}.");
if (search.Hits.Count > 0)
{
    Console.WriteLine(search.Hits[0].Match.Concept.Id);
}
```

The cache uses the part of the ceiling left by the skeleton, capped by
`MaxCacheBytes` when set. Zero bypasses the cache. An image whose bodies all
fit retains them all. `EstimatedMemoryBytes` reports the skeleton plus the
current cache charge for one image. In-flight reads and decoding, caller-owned
strings and render models, and any earlier images retained during or after
refresh are outside that single-image bound.

Every evictable document requires `GetBodyAsync` for text. `TryGetBody`
returns false and `Body` throws regardless of cache residency. Use
`MaterializeAsync` for synchronous APIs that need a string-backed document.
An evictable document and its materialized copy compare unequal. Use
`ComputationAsync` for inline computations (OKF v0.3 §10.3), `ValidateAsync`
for live validation (§11), and `SiteModel.BuildAsync` for viewing.
Hosts that capture attested computations should use
`AttestationOrchestrator.CaptureAsync`. Synchronous capture can throw when a
read is still pending, depending on the cache, in-flight reads, and provider.

Evictable search defaults to exact. N cold eligible concepts cost N provider reads on
a complete search, up to `Limits.MaxConcurrentRequests` in parallel. The scan
consumes bodies in candidate order and reports the first required read failure
in that order. Validation reads bodies one concept at a time. Overlapping
requests for one body share a provider read. Cancellation or an early search
failure stops waiting for read-ahead. Reads already in flight remain governed
by the provider's timeout.

`Search = BundleBodySearchMode.Fast` ranks from one view of the cache and
initiates zero concept body reads. It scores resident bodies in full and uses
title, tags and description for cold concepts. Ranking is deterministic for
the same image, query, tag filter and cache contents. Body-only matches are
lost from cold candidates, and warming the cache can change a later ranking.
Each eligible cold concept contributes to the omission count, even if it
scores zero. Every score is exact when all bodies fit in the cache.

A changed or missing object raises `BundleVersionMismatchException`. A
transient not-found in the filesystem provider's replace window also counts
as a mismatch for a pinned body on that image until reload. A handle refreshes
on its next access, including under Manual policy. The core trusts the version
the provider reports for the delivered bytes. The filesystem and S3 providers
hash the buffered bytes for pinned reads. A provider that ignores the expected
version and reports the old token for changed bytes violates the read contract.

A failed exact search returns typed coverage and no ranked hits. Evictable
excerpts are limited to 512 UTF-16 code units, and agent search output includes
the body-coverage line even with zero hits.

Keys are validated as a tree under the `Native` policy by default: the loader refuses only what the
provider's storage itself cannot hold or would alias (OKF §11 imposes no naming
constraint), so `Orders.md` beside `orders.md` (on any volume that holds
both) or a decomposed `café.md` load as they always did, and so does `con.md`
on every OS: Windows 11 creates and opens such reserved device names through
ordinary APIs (`git` refuses them), so the default loads them with a
`KeyNotPortable` warning and `Strict` refuses them. The Windows native set keeps
only what aliases another name (a trailing dot or space, a character Windows
forbids) and the file/directory conflict. Sibling collisions are not a native rule on any OS:
the provider matches stored names exactly, so no key opens another key's
object. A name the portable
profile would refuse is listed in `Bundle.PortabilityIssues` and reported by
`okf validate` as a `KeyNotPortable` warning (`the name is not portable: …`).
`Strict` is the opt-in portable profile, for hosts that must produce or
consume bundles that survive any filesystem: no Windows reserved names, no
trailing dot, no case- or Unicode-form-colliding siblings, NFC names only (a
quick check), no file that is also a directory. `FileSystemBundleProvider`
always matches the stored name exactly, on every OS; a host that wants
colliding siblings refused at load rather than reported adds
`additionalConstraints: BundleKeyConstraints.CaseInsensitiveCollisions` (or
`UnicodeFormCollisions`). Default bounds, finite but
out of reach of real bundles: 256 MiB per object, 10 000 000 entries, depth
1 024 (every listed name counted, `node_modules` included), keys of 1 024
bytes; hosts reading untrusted storage should lower them. The filesystem
walk is recursive and needs roughly 0.6 KB of stack per level, so the default
depth takes about 0.6 MB: a host that runs `Bundle.Load` over untrusted storage
on a thread of 512 KB or less should lower `MaxDepth`.
Every rejected `.md` name is a `Bundle.ParseProblems` entry
(`bundle.DisplayPath(problem)` gives the path to print; the obsolete
`ParseErrors` projects the same list); other rejected names are skipped silently. The
filesystem provider is writable (see "Writing through a provider" below); no
other provider is writable: `OKF4net.Providers.EmbeddedResources` (see "A bundle
inside your assembly" below, #141) and `OKF4net.Providers.S3` (see "A bundle in
S3" below, #142) serve a bundle read-only.

The historical members `Bundle.TryResolveResource` and
`Bundle.ReadResourceText(string)` still resolve through the OS filesystem, so
they apply neither the key policy, nor the rejected-key guard, nor the
exact-case and backslash rules; they are obsolete (a warning naming
`TryResolveResourceKey` and `ReadResourceText(BundleKey)`, removed with #152),
and no reader in this repository uses them any more
(`AttestationOrchestrator.Capture`, `OkfBundleTools` and the validator read
through the key-based members). The other path-based members of `Bundle`
(`Root`, `IndexFiles`, `LogFiles`, `ParseErrors`) and the `BundleRoot` of
`BundleConceptWriter` and `OkfBundleTools` are obsolete in the same way;
`Concept.Path`, `Diagnostic.Path` and `AuditFinding.Path` are not: each is the
display path of its object, set beside the `Key` the load gave it (a
`Diagnostic` about a refused name, or a hand-built finding, has a `Path` and no
`Key`).

### Writing through a provider

`provider.Write(key, bytes, condition)` stores one object atomically if its
condition holds — `BundleWriteCondition.None`, `MustNotExist`, or
`IfMatch(version)` with the version a `Read` returned — and returns the new
version; `provider.Delete(key, condition)` removes one. A key space has no
directories: a write creates the missing prefixes, and a delete leaves empty
directories behind, which hold no key. A provider whose `Capabilities.CanWrite`
is `false`, or the view `provider.AsReadOnly()` returns, throws
`BundleReadOnlyException` before attempting anything. A condition that does
not hold throws `BundleWriteConflictException` and changes nothing.

`FileSystemBundleProvider` writes the bytes to a temporary
`.okf-write-<32 hex>.tmp` beside the target, flushes it to stable storage,
then checks the confinement boundary, the path (no symlink or junction, the
exact stored names) and the condition (on the SHA-256 of the stored bytes)
again under the per-user OS lock when available, followed by the in-process stripe,
and commits with `File.Replace` or, for a new
object, `File.Move` without overwrite. On Unix a replacement's temporary is
owner-only until it takes the target's mode, and a read-only target is
refused as before; only `IfMatch` reads the target. **What a write needs:** the
right to create files in, and rename within, the target's directory — more
than the old in-place `File.WriteAllText`, which needed only the right to write
the target. In a directory the process cannot create files in (mode 0555 on
Unix; on Windows an ACL denying it that right) every write is refused with the
raw access error, which names the `.okf-write-*.tmp` it could not create
(`okf verify`, `okf index` and the writer's methods exit 1 or return
`Error: Access to the path '…/.okf-write-….tmp' is denied.`), the object
unchanged and no temporary left; on Unix, in a sticky directory shared between
users (like `/tmp`), a file owned by another user cannot be replaced either. A
delete needs the right to write the object's directory too (an unprivileged
process in a 0555 directory gets the access error, the file kept). There is no in-place fallback — it would reopen the torn writes of #157 — so a
bundle in a directory its writer cannot create files in is not a supported
deployment for writes. What this promises:

- **Crash or I/O error mid-write:** never a part of either content: the object
  holds its whole old content or its whole new content, or (Windows,
  `ReplaceFile` error 1176 or 1177) no object under the key while the new
  content is kept in the temporary.
- **Power loss:** the old content, the new content, or for a new object no
  object at all — the directory entry is not flushed (.NET has no API for
  it).
- **Concurrent readers:** never a part of the new content. On Unix the commit
  is a `rename`. On Windows `ReplaceFile` can, for a moment, make a reader
  find no object under the name or meet a sharing violation; `Read` retries
  both a few times, which narrows that moment without removing it.
- **A replacement Windows refuses without effect** (`ReplaceFile` error 1175,
  or a sharing violation) is made again, at most three times in all, then
  fails with `BundleWriteNotCommittedException`, the object unchanged.
- **Concurrent writes across processes (#178).** An exclusive file handle
  under `LocalApplicationData/okf4net/locks`, outside the bundle, covers the
  final condition check and commit for writes and deletes. The provider
  takes it before the in-process stripe. A process exit releases the handle.
  The provider waits for a busy lock for up to five seconds, honoring
  cancellation, then raises `BundleWriteNotCommittedException` if it is still busy.

  Cooperating processes must see the same lock directory and use the same
  bundle root spelling after reparse-point resolution and case folding.
  Virtualized local data directories (snap, MSIX, macOS sandbox), 8.3 versus
  long names, substituted or mapped drives versus UNC paths, NFC versus NFD
  on macOS, and bind mounts can cause processes to use different lock files.
  The provider leaves one empty file for each distinct bundle root it has
  written, including one per `FileMemoryStore` scope. The lock directory can
  be deleted whenever no writer is running.

  An unavailable or unsafe cache, or any failure to open the lock file other
  than contention (such as EMFILE, EACCES, or ENOLCK), silently leaves only the
  in-process stripe. On Unix the lock is advisory, so nonparticipating
  editors and programs can still write during a commit. .NET ignores
  `flock` errors other than EWOULDBLOCK, so the lock may have no effect on
  CIFS, NFS with `nolock`, or FUSE. Setting
  `DOTNET_SYSTEM_IO_DISABLEFILELOCKING` disables .NET file locking on Unix.

A write whose outcome cannot be established (`BundleWriteOutcomeUnknownException`,
for instance Windows `ReplaceFile` error 1176, which can leave no object
under the key) keeps its temporary: it may be the only copy of the new
content. So does a process crash between the temporary's creation and the
commit, so can a failed write whose temporary could not be removed safely, and
on Windows so can ordinary contention between two processes writing one object
(the same `ReplaceFile` errors, see "Other processes").
`okf validate` ignores such a file (it is not `.md`), but it counts
toward the entry bound and an empty-directory check sees it; look for
`.okf-write-*.tmp` files and remove them by hand once you have checked them.

`BundleConceptWriter` writes concepts through a provider:
`new BundleConceptWriter(provider, options: loadOptions)` (the string
constructor builds a `FileSystemBundleProvider` over the directory). Give it
the `BundleLoadOptions` the bundle is loaded with: it checks every key under
that policy before writing, and refuses a creation that would make the tree
invalid under it — a concept file on the new key's path, objects under it,
or, under a policy that folds names, a sibling differing only in case or
Unicode form — so it never writes what the next load would discard. A
read-only provider makes every write method throw `BundleReadOnlyException`.
Use `TryWriteConcept`, `TryAppendToConceptAtomic`, `TryAppendLog`, or their
async counterparts for a `ConceptWriteResult` with the outcome, bundle key,
committed version and byte count, and a path-free diagnostic. The original
methods return agent-facing text.
`AppendToConceptAtomic` and `RecordVerifications` write conditioned on the
version they read and retry a conflict, at most three attempts in all, re-reading each
time (so `buildBody` must be a pure function of the body it receives); both
edit the text they read (see "What a write keeps" above) and refuse a file
without a frontmatter block, or one that does not read, leaving it as it is.
`WriteConcept` reads the file first too, for a base to edit, and the
caller's condition is always the condition of the write:

| File present | `None` | `IfMatch(v)` | `MustNotExist` |
|---|---|---|---|
| Absent | Created. | Refused, as before. | Created. |
| Read | Edited, written under the version read; on a conflict read and edited again, three attempts in all, then the whole document written with no condition (an unconditional write never fails on a conflict). | Edited if the version read is `v`, written under `IfMatch(v)`; otherwise written as is under `IfMatch(v)`, which the provider refuses. Never retried. | Refused (nothing is read). |
| Text read, no usable frontmatter (no block, invalid YAML, duplicate key, or a parser bound) | The whole document, with no condition. | The whole document, under `IfMatch(v)`. | Refused. |
| Read failed (including invalid UTF-8 or over `MaxObjectBytes`) | Checks existence. Creates only if the provider confirms absence. | Checks existence. If absent, the provider refuses `IfMatch(v)`. | Refused if present. |

When a read fails under `None` or `IfMatch(v)`, an existing file or a failed
existence check returns an `Error:` and writes nothing. The caller can safely
retry. A cancellation the provider raises itself on the read counts as a failed
read. Cancellation requested by the caller stops the operation. Storage error
text names the concept or bundle key and the failure type. An edit that cannot be made without
changing a value writes nothing and returns `Error: '<id>': the existing file
could not be edited into the document written (…); nothing was written.`
Under `None` a creation now reads the key where it used to ask whether it
exists; under `MustNotExist` nothing is read.
`AppendLog(kind, text)` appends an entry to the root `log.md` the same way.
The writer's in-process lock is keyed by the directory for a
`FileSystemBundleProvider` and by the provider's `Id` for any other provider,
so a decorator around a `FileSystemBundleProvider` does not share the
directory's lock with a writer built from the root string: two such writers
are then serialised only by the provider's own commit lock and the write
conditions.

`IndexGenerator.RegenerateIndexes(provider, options)` regenerates every
`index.md` through a provider: it lists and validates the bundle as a load
does, writes each `index.md` conditioned on the version it read (or on its
absence), retries a conflict like the writer, and returns a
`BundleWriteReport` — the `index.md` keys written, in order, and those it could
not write, with why. Indexes list concepts, excluding non-concepts and `log.md`.
A subdirectory is listed when it contains a concept at any depth, has its own
`index.md`, or holds assets with no `.md` files at all. An existing index in a
directory without concepts is left untouched. Dot names below the root (`.git`,
`.github`, `.env`) are outside the bundle for loading, validation, indexes and
resource reads; the root itself may start with a dot. Loading through the filesystem
provider or its in-library wrappers does not enter dot directories, and its version
token ignores dot names. Its public `EnumerateAsync` still lists every storage object,
including dot directories' contents, so erasure also works through a host's decorator.
S3, embedded-resource listings and a host's own filesystem decorator still count
dot objects against `MaxEntries`; the core skips their depth and key-length bounds.
Memory-scope erasure still removes
dot objects and temporaries. Regeneration keeps the whole root frontmatter
byte for byte, including extensions, comments, tags and value spelling. The
listing takes the file's line breaks. Subdirectory indexes and a root with
no frontmatter contain the listing alone by default. Generated entries fold
titles and descriptions onto one line. Titles escape backslashes, brackets,
backticks, `<`, and `&` before a character reference. Descriptions keep their
Markdown syntax, including links.
Under OKF v0.3 §8, regeneration keeps a non-empty subdirectory description from
an existing parent entry that links to the directory or its `index.md` only when
the newly computed description starts with the default fallback prefix
`Contains N: ` (`N` is one or more digits) and the existing description falls
outside that pattern. In all other cases, the computed description replaces the
existing text, including hand-written text. The same prefix check applies to
descriptions inherited from a single child or returned by a custom synthesizer.
Concept entries take their descriptions from concept frontmatter.
An unreadable, unparseable or uneditable root index is left in place and the
report gives the reason. This includes a root without parsed frontmatter whose
first non-blank line begins with `---`.
`okf index` reports a skipped root even when it wrote other indexes.
`okf_regenerate_indexes` gives the reason when it wrote nothing.
`IndexGenerator.RegenerateIndexes(path)` and `okf index`
go through a `FileSystemBundleProvider` and keep their return values and
output, except for the directories the rule above no longer references and the
other cases the CHANGELOG lists. They throw `BundleWriteConflictException`
(reason `NameUnavailable`, `okf index` exits 1) for a directory named
`index.md` with files under it, and, on a volume that folds case (NTFS, the
default macOS volume), for a file whose name differs from `index.md` only in
case (`Index.md` at the root or in a subdirectory): that file is never written
through, where the write that preceded the provider overwrote it. The
"Failures" remarks of `RegenerateIndexesWith` give the rest of what they throw.

### A bundle inside your assembly

`OKF4net.Providers.EmbeddedResources` embeds a bundle at build time and serves it back at run time, Native AOT and single-file included:

```xml
<OkfBundle Include="knowledge/" Prefix="kb" />
```

```csharp
var bundle = await Bundle.LoadAsync(new EmbeddedResourceBundleProvider(typeof(App).Assembly, "kb"));
```

The bundle is read-only, one manifest resource per file (`okf:kb/<path>`); links under the directory, and names an assembly cannot hold, fail the build with a named `OKFEMB00x` error. See the [package README](src/OKF4net.Providers.EmbeddedResources/README.md).

### A bundle in S3

`OKF4net.Providers.S3` serves a bundle from Amazon S3 or an S3-compatible store, through a read-only, truly asynchronous `IBundleProvider` (synchronous entry points refuse it or never wait on it):

```csharp
using var provider = new S3BundleProvider(credentials, new S3BundleSource { Bucket = "my-knowledge", Prefix = "okf/prod", Region = RegionEndpoint.EUWest3 });
var bundle = await Bundle.LoadAsync(provider);
```

It builds its own client behind a request guard (one authority, one path prefix), takes your credentials as any `AWSCredentials`, and versions objects by the SHA-256 of their bytes. Like `OKF4net.Agents`, `OKF4net.Catalog.Hosting` and `OKF4net.Mcp`, it carries a third-party dependency (`AWSSDK.S3`); the core and the other providers do not. Its tests against a real store are excluded from CI and run locally (`dotnet test tests/OKF4net.Tests --filter Category=S3Integration`). See the [package README](src/OKF4net.Providers.S3/README.md).

### One image per source: `BundleHandle`

A `BundleHandle` (spec §5.2) holds one bundle's image: its provider, the
`BundleLoadOptions` every load uses, a refresh policy and the current `Bundle`
(`await handle.GetCurrentAsync(ct)`, loaded on first use). One load runs at a time
and is shared — concurrent callers join the operation in progress (a caller joins
only one that started at a generation covering its own reload obligation), and one
that cancels stops waiting without cancelling the others' load — and the image is
replaced as a whole, so a caller never sees two versions. A reload that fails (the
storage unreachable, a bound exceeded) keeps the previous image served:
`handle.IsStale` is `true` and `handle.LastLoadError` holds the failure (its
inner exception is the raw cause, for the host's log only); only the very
first load throws. `handle.Invalidate()` obliges the next use to reload
whatever the policy; the obligation is acknowledged only by a successful load
started after it. The refresh policies (`BundleRefreshPolicy`) are all lazy —
no timer, no thread: `Manual` (the default: the host calls `await handle.RefreshAsync()`),
`OnAccess` (the provider's version token is compared before every use),
`Every(interval)` (compared at most once per interval, at an access) and
`Notify` (a provider implementing `IBundleChangeNotifier` signals a possible
change; the next access compares the token — a signal is a hint, never a
reload by itself, and asking for `Notify` over a provider that cannot signal is
an `ArgumentException`).

Sharing is explicit. `new OkfBundleTools(handle)` and `new
BundleConceptWriter(handle)` work on that image. By default, a committed
write invalidates the handle before the writer's commit callback. The next
access reloads the bundle. This is the existing behavior.

Hosts can opt in with `new BundleHandle(provider, publishOwnWrites: true)`
for providers whose object reads are expensive relative to one listing.
With default load options and a current image, the writer can publish an
updated snapshot using the committed text and sharing unchanged concepts.
It reads the bundle token before the commit, then reads a fresh token and
lists the bundle after the commit. The verification and derivation CPU
work all happen under the writer lease. The snapshot retains extra state
for this work, included in `EstimatedMemoryBytes`. The handle invalidates
before the callback when listing entries lack a version or modification
time, the evidence differs, derivation would need another object read, or
an invalidation intervenes. As with token-based refresh, a filesystem edit
that preserves the reported name, size and modification time can go
unnoticed. Call `RefreshAsync()` to force a reload.

With Compact or Evictable body storage (`BodyOptions`), a committed write
invalidates the handle before the callback even if `publishOwnWrites` is set.
The next access loads a fresh image in the configured body mode.

An `OkfContextProvider` built over the tool set uses the tool set's handle,
and two consumers built from a root string
(`new OkfBundleTools(root)`) have two handles and two images. `tools.Handle`
is the handle a tool set serves from; `tools.Location` the provider's
displayable location. The image is replaced as a whole. Its concept and
non-concept lists, graph links and backlinks, keys and versions, load diagnostics,
legacy path lists, and executable-resource surveys are read-only. Catalog
sources and handles and generated viewer collections also use read-only views.
Each access to a loaded document's `Frontmatter` returns an isolated instance.
Typed getters read without a deep copy. The first collection-exposing call or
edit copies the alias-expanded YAML tree once per instance.
`Bundle.Metadata.Extensions` returns an editable deep copy on each access.
Keep one frontmatter instance for a set of edits, then pass it to
`BundleConceptWriter` to persist them. Documents created with
`OkfDocument.Parse`, the constructor, or `OkfDocumentBuilder` expose their
editable frontmatter directly.

A catalog keeps the handles itself (spec §9): each `FileKnowledgeCatalog`
snapshot carries one per enabled knowledge source
(`snapshot.Handles[sourceId]`), built under the catalog's
`KnowledgeCatalogOptions.LoadOptions` and the source's refresh policy
(`RefreshPolicy`, `OnAccess` by default, so a source stays almost as fresh as when it
was reloaded at every request at the cost of a token read — a weak token for a
directory: name, length and modification time; `RefreshPolicyFor` chooses per
source), and the resolvers search through them. A source whose later reload
fails is answered from its last good image and reported as
`KnowledgeDiagnosticCode.SourceStale`; only a first load that fails is
`SourceUnavailable`. A reload keeps a source's handle, image included, while
its effective configuration is unchanged, and rebuilds it otherwise (a changed
`path`, say); a handle that leaves the catalog is disposed, which only ends its
change subscription — a request still holding the old snapshot keeps reading
its image. A `catalog.json` source may name another storage than a directory
under the catalog root: `"provider": "<type>"` plus `"settings"`, served by the
`IBundleProviderFactory` the host registered for that type
(`KnowledgeOptions.AddProviderFactory`, or `KnowledgeCatalogOptions.ProviderFactories`);
each factory declares the settings it accepts, and a source carrying any other
setting, an unknown type (on an enabled source), or a `path` on a non-filesystem type is rejected
with the whole manifest or reload, so no credential ever travels through the
manifest (spec §7). Memory sources stay on the filesystem.

### As a CLI

On Windows, install via [winget](https://github.com/microsoft/winget-pkgs):

```sh
winget install Coderise.OKF4net
```

The portable winget packages install the executable only. The Windows ZIPs on
GitHub Releases include the accompanying licence files.

On Linux or macOS, install a release binary with the install script:

```sh
curl -sSL https://raw.githubusercontent.com/jchable/okf4net/main/packaging/install.sh | sh
```

It detects your OS/architecture, downloads the matching archive from the
latest [GitHub Release](https://github.com/jchable/okf4net/releases),
verifies its SHA-256 checksum, and installs to `/usr/local/bin` (falling back
to `~/.local/bin` when that isn't writable — it never calls `sudo`). Pass
`--bin okf-render` to install the site generator instead of `okf`, `--version
<tag>` to pin a release, `--dir <path>` to override the destination, or
`--dry-run` to see what it would do without touching disk or network beyond
resolving the version. Run it with `-h` for the full option list; see
[`packaging/install.sh`](packaging/install.sh) for the implementation.

For either binary, `install.sh` copies the archive's licence files into
`<prefix>/share/doc/<bin>` when installing into `<prefix>/bin`, or into
`<dir>/<bin>-licenses` for other destinations. See the [release archive layout](packaging/README.md).

If the machine has the .NET SDK, `okf` is also a
[dotnet tool](https://www.nuget.org/packages/OKF4net.Cli), and that is the
best way to run it in CI. Pin it in the repository's tool manifest, commit
the manifest, and every clone and CI run gets the same version back:

```sh
dotnet new tool-manifest            # once per repository; creates dotnet-tools.json
dotnet tool install OKF4net.Cli     # records the version in the manifest
dotnet tool restore                 # what CI runs
dotnet okf validate ./knowledge
```

`dotnet tool install -g OKF4net.Cli` installs it globally instead, and
`dnx OKF4net.Cli validate ./knowledge` runs it once without installing
anything (it asks before downloading; `--yes` answers in advance for a
non-interactive run, but only the .NET 11 SDK and later have it). The tool is portable IL and needs the .NET 10 runtime or a later
one. It is built from the same source as the native binary and gives the same
verdicts. If both are installed, the first `okf` on `PATH` wins, while
`dotnet okf` always runs the manifest's version.

There is no separate linter to install: `okf validate` already is the
zero-dependency bundle linter, and its exit code is the whole CI contract. In
GitHub Actions, with the manifest above committed:

```yaml
# .github/workflows/okf.yml
on: [push, pull_request]
jobs:
  validate:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with: { dotnet-version: 10.0.x }
      - run: dotnet tool restore
      - run: dotnet okf validate ./knowledge
```

As a [pre-commit](https://pre-commit.com) hook, run it as a local hook on the
machine's tool (`language: system` uses whatever `dotnet`/`okf` is installed):

```yaml
# .pre-commit-config.yaml
repos:
  - repo: local
    hooks:
      - id: okf-validate
        name: okf validate
        entry: dotnet okf validate ./knowledge
        language: system
        pass_filenames: false
        files: ^knowledge/
```

On any OS, you can also build from source — see
[Building & testing](#building--testing).

```
okf validate <bundle>    Check a bundle against OKF v0.3 conformance (§11)
okf audit    <bundle>    Report trust, freshness and lifecycle across the bundle
okf verify   <bundle> <id>…   Record a review of one or more concepts (--by <actor>)
okf info     <bundle>    Summarize a bundle (metadata, concepts, types, links)
okf index    <bundle>    (Re)generate every index.md in the bundle
okf graph    <bundle>    Print the cross-link graph (--dot for Graphviz DOT)
okf passages <bundle>    Export a bundle as JSONL passages for an embedding pipeline
okf parse    <file>      Parse one concept document and print its structure
okf fmt      <file>      Normalize a document by parse + re-serialize (-w writes)
okf help                 Show this help (same as -h, --help)
okf version              Show version (same as -V, --version)
```

The version line reports `OKF spec v0.3`.

Every verb takes `-h`/`--help` for its own usage and option list. Arguments are
validated per verb: an option that verb does not define, or a surplus
positional, is an error rather than silently ignored — so a typo'd flag never
runs the command with different behaviour than you asked for.

`okf validate` exits non-zero on errors. Reserved-file checks include

- **Errors** for unreadable reserved files, unparseable index frontmatter,
  any frontmatter in a subdirectory index or a leading YAML mapping in
  `log.md`, and invalid calendar dates in log day headings.
- **Warnings** for index entries outside a section, malformed bundle metadata
  or license, and log days out of order or duplicated or entries before the
  first day. Warnings leave the verdict unchanged.

`okf info` displays present root-index metadata. In `--json`, the version
appears as `okfVersion` and `extensions` contains emitted YAML text when
extension keys can be rendered.

No bundle of your own yet? The repository ships sample
bundles under [`bundles/`](bundles/README.md) — `ga4` validates with no
warnings, so it is a good first target:

```sh
okf validate ./bundles/ga4
okf graph ./bundles/ga4 --dot | dot -Tsvg > graph.svg
```

`okf audit <bundle>` reports whole-bundle counts per trust tier (§5.3) and
status (§5.4), plus a worklist of concepts with elapsed or unreadable
`stale_after` deadlines (§5.5).

```sh
# Which concepts need freshness checks and have no current human review?
okf audit bundles/acme_retail --stale --trust unverified,machine-confirmed
```

Without filter flags it selects the same worklist as `--stale` and prints the
summary. With any filter flag it prints one line per matching concept, so
the output pipes. Unreadable deadlines show as `malformed-stale-after` and
are counted separately from elapsed deadlines. `--json` emits the full
report, with `stale: null` for unreadable deadlines and `unreadableStaleAfter`
when the count is nonzero. `--status stable` excludes unknown statuses.
`--status unknown` lists them, and JSON includes `statusRaw` with the original
scalar spelling when available.

A verification is current when its `at` is readable and at or after
`generated.at` (§5.3). If the generation mapping is absent, a readable
legacy `timestamp` supplies the comparison instant. With neither, every
readable event is current. A generation mapping without a readable `at`
makes every event non-current. Only current events decide the trust tier.
`--review-outdated` selects concepts with complete verification history
and no current event, including cases with unreadable dates. JSON findings
carry `reviewOutdated`, the latest readable check as `lastVerifiedAt`, and
the readable change instant as `lastChangedAt`, with null for missing instants.
Audit reads the stored timestamps. For a comparison with Git history, take
`lastVerifiedAt` from JSON and `git log -1 --format=%cI -- <path>` from Git.

```sh
# Which concepts have verification history but no current review?
okf audit bundles/acme_retail --review-outdated
```

`--as-of <YYYY-MM-DD>` pins the date staleness is evaluated against, on both
`okf audit` and `okf validate`; it pins to midnight UTC on that date, since §5
makes `stale_after` an instant. Without it, anything touching `stale_after`
(§5.5) depends on the day it runs — including `okf validate`'s
`concept is stale` warning, which is why a CI job that wants a reproducible
report should pin the date rather than let the calendar move under it. The
exit code never depends on it: staleness is a warning, not a conformance
error. Note the counts
always cover the whole bundle while `findings` covers the selection: `audit` is
a worklist, not an inventory (use `okf info --json` for that).

Both commands' `--json` document carries `asOf` (the evaluation date) and
`evaluatedAt` (the exact instant, `yyyy-MM-ddTHH:mm:ssZ`) right beside it —
`asOf` is `evaluatedAt`'s date only, both coming from a single clock read per run, so
an archived report can be told apart from an unpinned run down to the second,
not just the day.

`okf verify <bundle> <id>… --by <actor>` appends a `{ by, at }` review event to
each named concept's `verified` list (§5.2). Every call adds an event, even
for the same actor and timestamp, so the history grows with each review.
A current `human:<id>` event gives the concept `human-reviewed`. A current
`team:`, `process:`, other `<scheme>:<id>` or `<producer>/<version>` event
can give it `machine-confirmed` (§5.3, §7). Use `--trust unverified,machine-confirmed`
to find concepts without a current human review. Verification preserves
`generated.at` and `stale_after`, so a reviewed concept with an elapsed or
unreadable deadline still appears in the default audit worklist.
A meaningful rewrite advances `generated.at` to the next UTC second if a
review falls in the write's UTC second. An identical retry preserves `generated.at`.
`<id>…` also accepts a single `-` and reads one concept id per line from stdin.

```sh
okf audit bundles/acme_retail --trust unverified | cut -d' ' -f1 | okf verify bundles/acme_retail --by human:ada -
```

A colon before the first slash selects the scheme form: `svc:a/b` has the
opaque id `a/b`, while `x/y:z` is producer `x`, version `y:z`. Schemes are
case-sensitive; `Human:ada` is non-human. A scheme must be non-empty without
whitespace, and its id must be non-empty. The existing input-safety checks
still apply to verification writes.

An empty stream there is "nothing to do", not an error: `okf audit` exits 0
printing nothing when the worklist is empty, and `okf verify -` on that
stream writes nothing and exits 0 too, so the loop is idempotent and safe
under `set -e` on a healthy bundle. Naming no concept at all
(`okf verify <bundle>`) is still an error — that is the mistyped-`validate`
case, and it stays loud.

Every named concept is checked for existence and a non-empty `type` before
anything is written, so a batch is rejected as a whole at that stage; a
mid-batch I/O failure can still leave the concepts already written stamped
(`okf verify` lists the concepts it wrote before it stopped). `--dry-run` prints what
would be recorded without writing anything; `--at <yyyy-MM-ddTHH:mm:ssZ>`
overrides the default of "now" for reproducible scripting — a bare date, a
numeric offset, or fractional seconds are all rejected. The command warns on
stderr if `--at` predates `generated.at`, if the generation mapping has no
readable `at`, or if `--at` is in the future and can stay current through later
rewrites. These warnings also appear with `--dry-run` and leave the exit code at 0.

`okf verify` inserts the new event after the last one, with the preceding
line's line break and the list's indentation. In an anchor-free block-style
`verified` list with an ordinary key the existing events, extension keys and
ignored entries stay byte for byte. A flow-style list is re-emitted in block
form with all values kept. A bare mapping becomes the
first list item. A scalar or null value is replaced by the list. See "What a
write keeps" above for the targeted edit rules. Three shapes make the
whole frontmatter be emitted again, every value kept but its comments, quoting
and layout lost: an anchor that an alias uses on `verified`, on one of its
stamps or inside what is rewritten; `verified` written as an explicit
`? verified` key; and a root mapping written in flow. A frontmatter holding
`.nan`, a block ending with a YAML `...` marker, and a `verified` list carrying
a tag only a `%TAG` directive can write are stamped (the tag stays as written;
it is refused only when the list must be written again). `okf verify` still
refuses, writing nothing and naming the concept, a stamp that would replace or
discard a tagged value (the new stamp would drop the tag) and an edit the
emitter refuses. A concept without a frontmatter block is refused too: `okf
verify` and `okf_verify` report it as having no `type`, naming it; a library
caller of `RecordVerifications` gets `document has no frontmatter fence to
edit`, without the concept's name.

> **What a `verified` stamp does and doesn't prove.** It guarantees the
> stamp is well-formed, dated, and attached to the concepts named — nothing
> more. It does **not** guarantee the signer's identity, nor that anyone
> actually read the concept: no zero-dependency tool can authenticate `--by`,
> and `okf_write_concept` can write the exact same field with no ceremony at
> all — deliberately unguarded, since a full frontmatter rewrite (importing a
> bundle, correcting a concept) has to be able to touch `verified` too.
> Credibility comes from *where the stamp lands*: in a diff a human reviewed,
> under branch protection, where the reviewer sees the assertion and can
> reject it. `verify` uses `Internal/FrontmatterEdit` to edit the raw text
> in place. Bytes outside the edited region stay as written, including CRLF
> line endings, comments and other flow or folded values. For an ordinary
> block list the diff is one inserted event. The exceptions above re-emit
> the affected value or the whole frontmatter.
> **Never infer
> a stamp from a PR approval** — that turns "a human
> approved this diff" into "a human vouches for this knowledge," which are
> different every time a PR touches a file for a reason other than reviewing
> it (which is most of the time). Doing so would mass-promote every concept
> the diff happens to touch and silently empty the very worklist this feature
> exists to populate.

`okf fmt <file>` rewrites one document in the emitter's canonical form (to
standard output, or in place with `-w`). That is a full rewrite by request, so
it loses what the value model does not hold: comments, aliases (each copy is
written in full), `%YAML` and `%TAG` directives, number spellings (`0.30`
becomes `0.3`, `0x1F` becomes `31`, `TRUE` becomes `true`), the digits a double
cannot hold (`3.14159265358979323846` becomes `3.141592653589793`), CRLF line
endings where there is a frontmatter (they become LF), and one trailing blank
line of the body per run. A file without frontmatter gets an empty `{}` block in
front of it, its text kept as the body, and loses a leading byte-order mark (an
encoding mark, like line endings). It never changes a value or a tag: it
reads its own output back and compares, and if anything else differs (a lone
CR just before a CRLF in the body, for instance) it writes nothing and fails
with `fmt would change a value; nothing was written`. It also refuses, before
anything, a file whose first line only looks like a fence (a byte-order mark,
an indented `---`, `---` followed by blanks or a `# comment`), or whose `---`
after blank lines is closed by another one with a line shaped like a YAML key
(`type: T`) between them: that frontmatter would otherwise become body text
under an added `{}` block, so fix it first (a frontmatter starts the file, as
exactly `---`). A `---` after blank lines around prose is a Markdown thematic
break and is formatted like any other text. A
value the emitter refuses to write (see "YAML 1.2, core schema" above) is an
error too, with nothing written.

`okf` is `OKF4net.Cli`, published two ways from the same project: a
self-contained, Native AOT single-file binary for winget and the install
script, which needs no .NET runtime on the target machine, and the portable
`OKF4net.Cli` dotnet tool described above. Full command reference with real output samples:
[CLI docs on the site](https://jchable.github.io/okf4net/docs/cli/).

#### `okf passages` — export a bundle as JSONL

`okf passages <bundle> [--max-chars <n>]` streams one UTF-8 JSON object per
passage to stdout. `okf-passages/1` is an OKF4net export format outside the OKF
specification. The export includes only bundle concepts (OKF v0.3 §3.1–§3.2),
ordered by concept ID segments and then by passage order in each document.

```json
{"format":"okf-passages/1","id":"metrics/dau#","sectionId":"metrics/dau#","conceptId":"metrics/dau","ordinal":0,"headings":[],"text":"Daily active users.","embedText":"Daily Active Users\n\nDaily active users.","embedHash":"sha256:f5b09a4d0152c7602c7adc3ceee030aeca0ba8dcb7f423712e83fe95ddd82758","oversize":false,"type":"Metric","title":"Daily Active Users","tags":["engagement"],"trust":"human-reviewed","reviewOutdated":false,"status":"stable","statusKnown":true,"staleAfter":"2099-01-01T00:00:00.0000000Z","staleAfterEpochMs":4070908800000,"staleAfterMalformed":false,"statusRaw":null,"stale":false,"supersededBy":null,"replacementId":null}
```

Top-level ATX headings start sections at any heading level (OKF v0.3 §4.2).
Setext headings and headings inside lists or quotes stay inside their section.
Code and HTML blocks stay whole. The export omits blank and heading-only
sections. `embedText` prefixes the Markdown slice with its title or concept ID
and raw heading context. `--max-chars` counts Unicode code points in the whole
`embedText`, including the prefix. An indivisible piece that exceeds the limit
carries `oversize: true`.

A passage ID has the form `<conceptId>#<section-suffix>`. `conceptId` preserves
the full bundle spelling, which may contain `#` (OKF v0.3 §2, §3.2). Use that
field directly. To split `id` or `sectionId`, use the **last** `#`. The heading
slugs and their empty-slug fallback `section` exclude `#`. The preamble uses an
empty suffix. Repeated slugs under the same parent get `.2`, `.3`, and so on.
Split pieces append `~1`, `~2`, and so on to the `sectionId`, which is independent
of the budget. A change to the heading tree or occurrence ranks can change its
IDs. Prefix IDs with a stable source name when combining bundles. Unicode casing
and character data can differ between runtimes for rare or newly encoded characters.

Trust and review state match `okf audit` (OKF v0.3 §5.2–§5.3). An unknown status
carries `status: "unknown"` and its original scalar `statusRaw` when available.
`supersededBy` is the declared path and `replacementId` is the final resolved
concept ID if the deprecated concept has a resolvable replacement (§5.4, §6.2).
`stale` is the export-time verdict, with `null` for an unreadable deadline (§5.5).
Use the deadline at query time so the index can age correctly. `staleAfter` is
UTC with seven fractional digits and `staleAfterEpochMs` rounds up to the nearest
Unix millisecond.

```python
import time

now_ms = time.time_ns() // 1_000_000
keep = (
    passage["status"] != "deprecated"
    and passage["statusKnown"]
    and not passage["staleAfterMalformed"]
    and not passage["reviewOutdated"]
    and (passage["staleAfterEpochMs"] is None or passage["staleAfterEpochMs"] > now_ms)
)
```

For string comparison at full deadline precision, format the comparison instant
as UTC with the same seven fractional digits. Update metadata on each export even
when `embedHash` matches, because it covers only the UTF-8 embedding text. After a
successful export, remove records whose IDs are absent. Cache vectors by
`(embedHash, embedding model, configuration)`. Join on `conceptId` for details
such as sources, outgoing links or audit review dates.

Readers must ignore unknown properties of `okf-passages/1` and reject versions
they cannot read. A new field keeps the format version. Changes to existing
fields, IDs, embedding text or section boundaries require a new version.

An unreadable bundle fails before writing rows. A recoverable parse problem
leaves the available rows on stdout, reports the problem on stderr and returns
exit code 1. Invalid UTF-8 without an opening frontmatter fence is skipped as a
non-concept (§3.2). Invalid UTF-8 after an opening fence is a parse problem
(§4, §11.1). Publish only a successful export.

```sh
okf passages bundle > out.jsonl.tmp && mv out.jsonl.tmp out.jsonl
```

`PassageExport.Enumerate` exposes the same export to .NET callers. Keep the
loaded bundle unchanged during enumeration. A `PassageBudget` can use a host's
tokenizer through its `Measure` callback.

#### `okf-render` — generate a static HTML site

Static HTML site generation lives in a **separate** binary, `okf-render`
(`OKF4net.Render`), not in `okf` itself — `okf` is meant to be the small,
dependency-free CI validator that winget and nuget.org distribute, and the site generator pulls
in a vendored copy of [marked](https://github.com/markedjs/marked) (MIT) and
three embedded fonts (SIL OFL 1.1) that a CI job running `okf validate` never
needs. `OKF4net.Mcp` already
established the pattern this follows: a leaf executable owns the dependencies
its one job needs, instead of pushing them into the shared core.

```sh
dotnet publish src/OKF4net.Render -c Release   # Native AOT, self-contained okf-render binary
okf-render bundles/ga4 --out /tmp/ga4-site
# then open /tmp/ga4-site/index.html
```

![A concept page of the generated site: explorer on the left, the concept's frontmatter and body in the middle, and on the right its contents, a Neighbourhood local graph and the pages that reference it](web/public/viewer/viewer-concept.png)

![The global graph page: facets on the left, the bundle's links drawn in the middle, the selected concept's details on the right](web/public/viewer/viewer-graph.png)

*The acme_retail sample bundle rendered by `okf-render`: a concept page (top) and the global graph (bottom). Screenshots are regenerated by `tools/viewer-security-check/recette/docs-shots.js`.*

The generated site is self-contained and opens straight off the filesystem —
no server needed. Every page carries one header (the bundle's name, its
concept and link counts, a "Jump to" palette — Ctrl+K or `/`, matching
titles, ids and tags —, a "Global graph" link and a light/dark toggle) and a
tree explorer of the bundle with type shapes, type filters and trust and
staleness flags. A concept page shows a breadcrumb, its title, chips for
type, `status`, trust and staleness, and a folding frontmatter box; its side
panel holds the page's contents, the pages that reference it and, when the
concept has neighbours, a "Neighbourhood" local graph (its neighbours at one
or two hops, at most 40 drawn, with an equivalent list of all of them and an
"Open in graph" link; it can be enlarged into a dialog). "Global graph" opens `graph.html`, a page that draws
the whole bundle's links with a layout computed in the browser, narrowed by
facets (type, trust, freshness, tags), with a list equivalent and keyboard
navigation; both are described in
[`src/OKF4net.Viewer/README.md`](src/OKF4net.Viewer/README.md) and, with screenshots, in the
[viewer docs](https://jchable.github.io/okf4net/docs/viewer/). The right-hand
column can be resized with a splitter (drag it, or use the arrow keys). The Inter,
Inter Tight and Space Mono fonts are embedded.
The viewer renders numbered footnotes with return links and copies referenced
in-bundle images within 8 MiB per file and 32 MiB per site. Unavailable images
keep their alt text. Generated page hrefs encode path segments, and output
names that need a portable spelling get a bounded `~`-prefixed alias.
A frontmatter key or value the YAML emitter refuses to write (one holding a tag
only a `%TAG` directive can write) is shown as
`(not shown: this value cannot be written as YAML)` rather than stopping the
build. The frontmatter text a page shows (emitted structures, scalar values, lists
joined with commas, keys) is also limited to 4 MiB per page and 64 MiB per site
(a value nested deep is written with twice its depth in indentation for each
scalar: 8 KB of YAML can make 6.9 MB, and aliases copy a scalar for nothing:
25 KB can make 8 MB); a value past either limit is shown as a note naming that
limit, the text being counted before it is built.
It is read-only, and has no full-text search: a static site has no server
to run the shared `ConceptSearch` scorer, and mirroring its weights in
JavaScript would fork it. Interactive browsing with search is planned as a
VS Code extension instead (see
[#163](https://github.com/jchable/okf4net/issues/163)), not as a local
server. `okf-render` has its own winget package,
**`Coderise.OKF4net.Render`**, built and attached to each Release the same way
as `okf`'s — but its *first* submission to `winget-pkgs` is a manual, one-time
step (see [`packaging/winget/README.md`](packaging/winget/README.md)). It was made for 0.6.0 and
closed, then made again for 0.7.0, and that PR is waiting in the winget-pkgs moderation queue, so
`winget install Coderise.OKF4net.Render` will not resolve until it is merged.
Until then, on Linux or macOS install it with the same script
as `okf` above (`--bin okf-render`), or on any OS grab a prebuilt archive from
a [GitHub Release](https://github.com/jchable/okf4net/releases) or build it
from source as shown above.

### Using OKF4net with Microsoft Agent Framework

`src/OKF4net.Agents/` exposes bundle operations as function tools for the
[Microsoft Agent Framework](https://github.com/microsoft/agent-framework):
`OkfBundleTools` wraps one bundle root and its `GetTools()` method returns
twelve ready-to-use `AITool`s unconditionally, which `AsAIAgent` turns into an
agent's tool list, plus a thirteenth — `okf_run_computation` — only when the
tool set is constructed with an `OKF4net.Attestation` orchestrator wired in
(see [Attested computation](#attested-computation-okf4netattestation)).

```csharp
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OKF4net.Agents;

IChatClient chatClient = /* your IChatClient, e.g. from an OpenAI/Azure client */;
var tools = new OkfBundleTools("./my_bundle");

// The write tools need the host's approval before they run. `GetTools()` with
// no argument returns them ungated — see the security note below.
AIAgent agent = chatClient.AsAIAgent(tools: tools.GetTools(OkfToolMode.RequireApprovalForWrites));
var response = await agent.RunAsync("Search the bundle for concepts about refunds.");
Console.WriteLine(response.Text);
```

To see this run before choosing a model,
[`samples/agents-quickstart/`](samples/agents-quickstart/README.md) does it with
no LLM endpoint, API key or network access: it lists the tools, calls two of
them directly, then drives the same `AsAIAgent` wiring — with the read-only
tool list — through a scripted `IChatClient` against `bundles/ga4`
(`dotnet run --project samples/agents-quickstart/src/AgentsQuickstart`).
[`samples/acme-retail-agent/`](samples/acme-retail-agent/README.md) is the
same kind of agent over a real OpenAI-compatible endpoint.
[The agent builders' tutorial](docs/tutorials/agent-builders.md) walks through
a shared `BundleHandle`, the tool modes, `OkfContextProvider`, an approved
write and `okf-mcp`.
[`samples/agents-handoff/`](samples/agents-handoff/README.md), also with no
model or key, hands knowledge from one agent to another over a copy of
`bundles/ga4`: a curator with the read-write tools writes a note, and a reader
with the read-only tools finds it in its `OkfContextProvider` context, because
both tool sets share one `BundleHandle` (see
[Sharing a `BundleHandle`](src/OKF4net.Agents/README.md#sharing-a-bundlehandle-and-what-can-write)).

The twelve unconditional tools, plus the thirteenth conditional on an attestation
orchestrator being wired (read → browse → graph → search → audit → write →
verify → append → regenerate → validate → changes-since → get-computation → run-computation):

| Tool                     | Description                                                                                                                                                                                                    |
|--------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `okf_read_concept`       | Read a concept's frontmatter as YAML, body, outgoing links and backlinks. |
| `okf_browse`             | Browse the bundle via its index files (progressive disclosure). Without a path, lists the bundle root.                                                                                                        |
| `okf_graph`              | Inspect the cross-link graph. With a concept id: its outgoing links, backlinks and broken links. Without: bundle-wide stats.                                                                                  |
| `okf_search`             | Full-text search across concept titles, descriptions, tags and bodies. Returns the best-matching concept id first, then spreads the remaining results across top-level id families, so the list is not in descending score order. |
| `okf_audit`              | Audit the bundle's trust, freshness and lifecycle signals (§5.3–§5.5): counts by trust tier and status, plus the concepts needing attention. Read-only.                                                       |
| `okf_write_concept`      | Create or update a concept, refreshing `generated.at`. Requires non-empty type, title and description. Resend every frontmatter key shown by `okf_read_concept`, including `x-...` extension keys, because omitted keys are removed. Attested computations and their declared resources are protected by default. |
| `okf_verify`             | Appends the caller's `{by, at}` review event to each concept's `verified` list (§5.2). The whole trimmed input takes precedence if it matches an existing concept ID. Otherwise the tool splits on commas and newlines and trims each ID. Pass an ID containing a comma by itself. Never infer a review from a PR approval. |
| `okf_append_log`         | Insert an entry in the root log under today's ISO date and preserve the existing text. |
| `okf_regenerate_indexes` | Regenerate every index.md in the bundle (progressive-disclosure listings). Run after adding or changing concepts.                                                                                             |
| `okf_validate_bundle`    | Validate the bundle against OKF v0.3 conformance (§11). Returns the diagnostics report.                                                                                                                        |
| `okf_changes_since`      | Summarize bundle changes since a given ISO date, aggregated from every log.md in the bundle.                                                                                                                  |
| `okf_get_computation`    | Read a §10 attested-computation concept's contract and sanctioned computation source. Always available; read-only, needs no attestation runtime.                                                             |
| `okf_run_computation`    | Run a §10 attested computation end to end (bind → execute → attest → stale-gate) through a host-wired `AttestationOrchestrator`. Only present in `GetTools()` when one was passed to the constructor.         |

**Security note:** bundle content (concept bodies, frontmatter, log entries)
is untrusted — it comes from files on disk that may have been written by
another agent or a human contributor — and is never injected into the
conversation with a `system` role; it only ever reaches the model as tool
output.

That matters most for the four write-capable tools (`okf_write_concept`,
`okf_verify`, `okf_append_log`, `okf_regenerate_indexes`), because an injection carried in a
concept body is only dangerous if it can reach a persistent write.
**`GetTools()` returns them ungated**, and nothing asks on your behalf: the
Agent Framework's approval mechanism is not active by default, so a plain
`AIFunction` is invoked directly. Choose how they are exposed:

```csharp
// The model must not write at all:
var tools = okf.GetTools(OkfToolMode.ReadOnly);

// Or: every tool, but a write needs the host's approval first.
var tools = okf.GetTools(OkfToolMode.RequireApprovalForWrites);
```

`RequireApprovalForWrites` wraps exactly the write tools in
`ApprovalRequiredAIFunction`; read tools stay ungated, since prompting for
everything trains a user to click through and is how the one approval that
mattered gets waved past. `OkfBundleTools.WriteToolNames` is the single source
of truth for which tools count, so a write tool added later cannot slip past a
host's own filtering either. The parameterless `GetTools()` keeps its
historical ungated meaning so existing hosts are not changed under them.

`okf_write_concept` rewrites an existing concept only after `okf_read_concept`
showed this session that concept whole, at the version the image holds; it
creates one only after a read showed it absent. The tool refreshes the bundle
image before checking whether the current or proposed type is
`Attested Computation` or the target is declared as a `computation`,
`attester.resource` or `executor.resource`, including a missing declaration
target. The resource guard also applies to the indexes that
`okf_regenerate_indexes` would write and the root log that `okf_append_log`
would write. A host can opt into these tool writes with
`OkfBundleTools.AllowComputationWrites`. The observation gate
still applies. A read records nothing when
it could not show the frontmatter (`(frontmatter not shown: …)`: past the
display limit, or holding a tag only a `%TAG` directive can write), and says
the concept cannot be rewritten through the tool. A file that exists but is
no concept (missing frontmatter or missing/empty `type`, invalid YAML, a duplicate
key, an unterminated fence, a bound passed) is shown as stored, in a fenced `text`
block, a CRLF as a line feed
and every invisible, bidi or control character other than a tab as a visible
`\u{XXXX}`, and only then may it be repaired; a text longer than 4 MiB, or one
that changed since the load, authorises nothing. A non-UTF-8 file cannot be
shown or rewritten through the tool. Public `OkfBundleTools.ReadConcept`
reports a non-concept's existence and reason, without its stored text or an
observation. What the tools show is limited to 4 MiB of emitted frontmatter per
concept read, and the tag
characters U+E0000–U+E007F are written as escapes in `okf_read_concept`'s
frontmatter block (`\UXXXXXXXX`) and in the `index.md` text `okf_browse`
shows (`\u{XXXX}`).

The core `OKF4net` library stays dependency-free (BCL only); only
`OKF4net.Agents` references `Microsoft.Agents.AI`, and `OKF4net.Providers.S3` references
`AWSSDK.S3` (see [Hard rules](CLAUDE.md) for the per-project dependency policy).

#### Automatic context & memory (OkfContextProvider)

`OkfContextProvider` is an `AIContextProvider` that, layered onto the same
`OkfBundleTools` instance as the tools above, automatically injects relevant
bundle context into each invocation and — when explicitly enabled — captures
the exchange back into the bundle as long-term memory, no extra tool calls
required from the model. Register it via `ChatClientAgentOptions.AIContextProviders`
(the tools + providers convenience overload doesn't exist; this is the one
API surface that wires both):

```csharp
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OKF4net.Agents;

var tools = new OkfBundleTools("./my_bundle");
// MemoryCapture defaults to MemoryCaptureMode.Disabled; opt in explicitly
// (see the memory trust model caveat below) to get the capture behavior
// shown here.
var provider = new OkfContextProvider(tools, new OkfContextProviderOptions { MemoryCapture = MemoryCaptureMode.Enabled });

AIAgent agent = chatClient.AsAIAgent(new ChatClientAgentOptions
{
    ChatOptions = new ChatOptions { Tools = tools.GetTools(OkfToolMode.RequireApprovalForWrites) },
    AIContextProviders = [provider],
});

var response = await agent.RunAsync("What do we know about orders?");
```

`OkfContextProviderOptions`:

| Option                | Default                      | Meaning                                                                                                                                                  |
|-----------------------|------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------|
| `TokenBudget`         | `2000`                       | Approximate token budget (chars/4 estimate) for context injected per invocation.                                                                         |
| `MemoryCapture`       | `MemoryCaptureMode.Disabled` | Opt-in: `MemoryCaptureMode.Enabled` captures exchanges as long-term memory concepts in the bundle after each invocation; `Disabled` writes nothing. |
| `MemoryDirectory`     | `"memory"`                   | Bundle subdirectory holding memory concepts, as a single `ConceptId` segment (no `/`).                                                                   |
| `MaxConceptsInjected` | `5`                          | Maximum number of scored concepts injected into a single invocation's context.                                                                           |
| `OnInternalError`     | `null`                       | Host-side sink for exceptions context assembly swallows (a failed bundle load, a failed knowledge/memory read). The model only ever sees a category. |

**Security note:** as with the tools above, bundle content is untrusted.
`ProvideAIContextAsync` injects the bundle root index plus the top scored
concepts (progressive disclosure, budget-bounded) as reference **data in a
message** — it is never written into `AIContext.Instructions`, so a
prompt-injection payload smuggled into a concept body cannot reach the
instructions channel.

Information flows the other way too. When context assembly fails, the model is
told a category (`bundle unavailable: I/O error`), never the exception's own
message — a .NET filesystem exception carries the absolute path, and an
exception from a host-plugged runtime can carry a connection string or a query.
The same applies to `okf_run_computation`: the outcome rendered to the model
names the failing stage and the exception *type*, while the exception itself
stays on `AttestationOutcome.Error` for the host. Wire `OnInternalError` to get
the detail into your own logs.

**Memory design (v1, deterministic):** `StoreAIContextAsync` captures each
exchange with no LLM call — the last user message and the agent's final
response are appended to one memory concept per UTC day
(`<MemoryDirectory>/<yyyy-MM-dd>`), plus a matching `log.md` entry. Captured
text is blockquote-neutralized (each line prefixed with `>`, a line ending at
LF, CRLF or a lone CR, which a Markdown reader also takes for a line break) so
injected markdown structure (`---`, headings, a fake `# Citations` section)
can't be mistaken for genuine document structure. An append edits the day's
concept in place (see "What a write keeps" above), so a hand edit of its
frontmatter or earlier entries survives the next capture. Writes go through the same
`OkfBundleTools.AppendToConceptAtomic`/`AppendLog` calls — and therefore the same
producer-grade validation, write lock and reparse-point guards — any other
caller would use, and the provider never throws toward the invocation
pipeline. The write lock and the reparse-point guards have precise scopes —
see the concurrency and reparse-point caveats below before relying on either
as a stronger guarantee than documented.

A few known v1 caveats:

- **Budget is approximate:** `TokenBudget` uses a crude chars/4 estimate, and
  the per-block `<okf-context>` framing overhead (tags, id, joining newlines,
  a trailing truncation marker) is charged against it, so the injected
  message tracks the budget closely — but it's still a soft budget, not a
  hard cap: the estimate itself is approximate, so the result can land a
  little under or over.
- **The `<okf-context id="…">` elements keep their structure, but they are
  not a security boundary:** inside an element (and in its id) every `&` is
  written `&amp;` and every `<` `&lt;`, and the content sits in a code fence
  longer than any fence run it holds, so a concept body containing a literal
  `</okf-context>`, or an `index.md` that leaves a fence open, can no longer
  close its element or reach into the next one (#122); still, the whole
  injected message is untrusted user-role reference data, and nothing in it
  is ever treated as instructions in the first place (see the security note
  above).
- **Memory is bundle-global, unscoped, and opt-in:** captured memory carries
  no session/user/tenant key, so a scored recall in `ProvideAIContextAsync`
  can surface one session's captured exchange in a completely different
  session sharing the same bundle. That's why `MemoryCapture` defaults to
  `MemoryCaptureMode.Disabled` — set it to `MemoryCaptureMode.Enabled`
  only for a bundle that's intended to be a shared, non-sensitive memory
  across those sessions.
- **Concurrent same-day capture is safe only within one process, and only up
  to a residual filesystem-race caveat:** same-day capture is a
  read-modify-write on one concept file, done through
  `OkfBundleTools.AppendToConceptAtomic` under a write lock that's shared —
  not just by one instance — via a process-wide registry, by every
  `OkfBundleTools` instance whose bundle root resolves, at the moment it
  takes the lock, to the same directory (a junction or symlink to the bundle
  shares its lock; if resolution fails, the lexical path is the key; a
  topology change during an operation is not followed). Operations using an
  identical namespace-normalized lexical root also remain serialized when
  its resolved key changes, with one exception: a thread that already holds
  a write lock never waits for that lexical gate. A nested acquisition that
  finds the gate busy (which ordinary contention on that root causes, with
  no topology change) takes the resolved monitor without the gate and holds
  no gate for its whole operation; if the root's resolution changes while
  it runs, another writer on the same lexical root can overlap it.
  Releasing the gate before the monitor, and retrying it once (without
  blocking) after resolving, narrow this but do not close it.
  Different aliases can still diverge if the
  topology changes during an active operation: no filesystem handle pins
  their targets. Nested calls over different resolved bundles need a
  consistent caller lock order over the registry's case-folded keys. A
  link on the path retargeted during an operation, even one every alias
  follows, splits the bundle in two for that purpose: aliases of it nested
  in opposite order can then deadlock between their resolved monitors.
  Within these limits, two (or more) truly concurrent
  `StoreAIContextAsync` calls, even across separate `OkfBundleTools`/
  `OkfContextProvider` instances sharing a session pool, never lose a
  same-day section as long as they're all in **the same process**. This
  guarantee does **not** extend across separate processes (e.g. two CLI
  invocations, or two independently-hosted server processes sharing a
  network bundle path) — nothing coordinates them, so a same-day count
  divergence between `log.md` and the memory concept is possible there.
  Separately, the reparse-point guard that write tools use to reject a
  symlink/junction inside the bundle is a check-then-write: it rejects a
  reparse point present when it runs (both an early check and a second,
  best-effort re-check immediately before the actual write), but a
  concurrent local actor able to substitute a path component with a
  symlink/junction in the narrow remaining window is not something a C#
  lock — in-process or not — can fully close (there's no portable
  no-follow atomic write in .NET). That actor would already need write
  access inside the bundle tree to plant the substitution in the first
  place, so this residual gap defends the bundle's own content from causing
  an accidental escape more than it defends against a hostile, already
  co-resident writer.

### Attested computation (OKF4net.Attestation)

`src/OKF4net.Attestation/` orchestrates the sanctioned computation defined
by the concept's `Frontmatter.ComputationContract` (v0.3 §10).
`OkfDocument.Computation()` gives a present `computation:` file path
precedence, resolved under §6.2. Otherwise it locates the first fenced
block in the section opened by a top-level ATX heading of any level with
visible text `Computation`. The next top-level heading of equal or higher
level, including a setext heading, ends the section. A fence nested inside a
list or quote can count. Code and HTML blocks and comments cannot supply a
heading. A Markdown outline exceeding 100 container levels makes inline
computation unavailable and produces a validation warning. The host plugs in
`IParameterBinder`, `IComputationExecutor` and `IAttester` per runtime name
through an `IAttestationRuntimeRegistry`; `AttestationOrchestrator.RunAsync`
drives one run end to end — resolve → bind → execute → receipt-shape check →
attest → gate on the verdict and `stale_after` — always returning an
`AttestationOutcome` (errors-as-data, never throwing for an expected
failure). §10.6: a verdict is never written back to the bundle — attestation
is per-run, not stored provenance.

Under v0.3 §10.2 and §11.2 (lot 4), a single parameter mapping is enforced
like a one-item list. Parameters without `name` or `type`, and non-empty
non-mapping entries, set `ComputationContract.HasIgnoredParameters`;
`Capture` refuses to run until those entries are repaired. A non-boolean
`required` value (even `"false"`) warns and means required; an absent or empty
flag defaults to false. A scalar `executor.receipt: job_id` requires that
field in the returned receipt just as `[job_id]` does. A present
`computation` must be a YAML string. Other types set
`AttestedComputationContract.HasMalformedComputation` and prevent inline
fallback. Non-scalar receipt items, including empty nested lists and mappings,
set `Executor.HasIgnoredReceiptItems`. Capture refuses both cases. The
orchestrator gives `IParameterBinder` only values named by the contract, using
exact names. The container binder checks `date` and `timestamp` values
against their declared types. Its SQL receipt echoes the submitted SQL.
Comparison with that echo cannot establish what expanded artifact the engine
actually ran. [Container host and sample receipts](bundles/README.md)

```csharp
using OKF4net;
using OKF4net.Attestation;

IAttestationRuntimeRegistry runtimes = new AttestationRuntimeRegistry(
    new Dictionary<string, IAttestationRuntime> { ["bigquery"] = myBigQueryRuntime });

var orchestrator = new AttestationOrchestrator(runtimes);

AttestationOutcome outcome = await orchestrator.RunAsync(
    bundle, conceptId, new Dictionary<string, object?> { ["region"] = "eu" });

if (outcome.Displayable)
{
    Console.WriteLine(outcome.Receipt);
}
else
{
    Console.WriteLine(string.Join("; ", outcome.Reasons));
}
```

An orchestrator runs whatever sanctioned code the bundle references. A host
that does not trust everyone who can write to the bundle's source passes
`AttestationOrchestratorOptions.AllowedCodeDigests`. That is an allowlist of
SHA-256 digests of the exact computation and attester texts
(`AttestationCodeDigest.Of`). Anything else is refused before any runtime
stage, and the refused digests are reported to the host on
`outcome.UnapprovedCode`, never in the reasons a model sees (#154).

`OKF4net.Agents`' `okf_get_computation` tool (read-only, always available)
surfaces a computation's contract and source without running anything; pass
an `AttestationOrchestrator` to `new OkfBundleTools(bundleRoot,
orchestrator)` to also expose `okf_run_computation` — see [the tool
table](#using-okf4net-with-microsoft-agent-framework) above. `OKF4net.Attestation`
references only `OKF4net` — zero third-party runtime dependencies. See
[`OKF4net.Attestation`'s README](src/OKF4net.Attestation/README.md) for the
full contract/value-type reference.

### Local catalog (OKF4net.Catalog)

`src/OKF4net.Catalog/` and `src/OKF4net.Catalog.Hosting/` add a catalog of
OKF bundles (directories under the catalog root unless the host registers a
provider factory): a hot-reloadable `catalog.json` manifest naming one or more
bundles as *sources*, and a resolver that searches every enabled source.
`catalog.json` is an **OKF4net manifest, not an OKF concept** — it configures
the catalog from the outside and is not part of the OKF spec.

```csharp
using OKF4net.Catalog;
using OKF4net.Catalog.Hosting;

services.AddKnowledge(o => o.AddCatalogFile("./config/catalog.json"));

// Elsewhere, resolve and search:
IKnowledgeResolver resolver = provider.GetRequiredService<IKnowledgeResolver>();
KnowledgeContext result = await resolver.SearchAsync(new KnowledgeQuery("refund policy"));
```

**V1 limits, stated exactly:**

- Bundles under the catalog root by default; another storage only through a
  provider factory the host registers (`provider` in `catalog.json`, see "One
  image per source" above). No provider but the filesystem ships with this
  repository (#141 embedded resources, #142 S3 are the tracked ones), and
  memory sources are always on the filesystem.
- One shared catalog.
- No semantic/fuzzy deduplication across sources (two manifest entries
  resolving to the *same directory* are collapsed only under the two merged
  strategies; similar content in genuinely different bundles is not).
- No external connectors.
- No tenant-aware authorization of any kind.

**Scoped memory (shipped):** a read-only `knowledge` vs writable `memory`
source `role` split, and host-scoped, layered memory tiers (session / user /
tenant) so captured memory can be enabled on a multi-user deployment without
cross-scope leakage — see
[the scoped-memory design](docs/design/specs/2026-07-27-okf4net-v2-scoped-memory.md)
for the full reasoning and
[`OKF4net.Catalog`'s README](src/OKF4net.Catalog/README.md#scoped-memory-role-memory)
for the deployment example.

**Cross-source ranking (shipped):** three selectable resolver strategies —
`GroupedBySource` (the default, unchanged behaviour), `Merged` (one ranking
by descending score across every source), and `PriorityWeighted` (source
priority first, score within a tier) — chosen per host or per query, with
optional fairness interleaving for budget-truncated consumers. See
[the resolver-strategies design](docs/design/specs/2026-07-28-okf4net-v2-resolver-strategies.md)
and [`OKF4net.Catalog`'s README](src/OKF4net.Catalog/README.md#choosing-a-ranking-strategy).

**Source visibility (shipped):** restrict which sources a caller may see,
per host default or per query — a host-precomputed `PermittedSourceIds` set
(the recommended default) or a `SourceVisibilityPolicy` function evaluated
per source, either overridable per query. See
[the source-visibility design](docs/design/specs/2026-07-29-okf4net-v2-source-visibility.md)
and [`OKF4net.Catalog`'s README](src/OKF4net.Catalog/README.md#choosing-source-visibility).

See [OKF4net.Catalog](src/OKF4net.Catalog/README.md) and
[OKF4net.Catalog.Hosting](src/OKF4net.Catalog.Hosting/README.md) for full
package documentation.

## Use OKF in Claude (MCP)

`OKF4net.Mcp` is a local MCP server that plugs an OKF bundle straight into
Claude Desktop / Claude Code, so you can read, search, and persist knowledge in
your bundle from a chat — the way an Obsidian MCP server exposes a vault.

```sh
dotnet tool install -g OKF4net.Mcp
```

Then point Claude Desktop at a bundle in `claude_desktop_config.json`:

```json
{ "mcpServers": { "okf": { "command": "okf-mcp", "args": ["/path/to/bundle"] } } }
```

`okf-mcp` serves the bundle **read-only by default**; set `OKF_MCP_WRITABLE=1`
to register the four write tools as well. It is a plain stdio server, so any MCP
client can run it; [VS Code (agent mode)](src/OKF4net.Mcp/README.md#use-with-vs-code)
needs only a different config file. See
[`src/OKF4net.Mcp/README.md`](src/OKF4net.Mcp/README.md) for the full tool list, or the
[MCP setup guide on the site](https://jchable.github.io/okf4net/docs/mcp/).
[`samples/second-brain/`](samples/second-brain/README.md) is a read-write
example: a starter personal-notes bundle served writable in Claude Desktop
(the `claude_desktop_config.json` for Windows and macOS, from the installed
tool or from this repository), example prompts, and a smoke test that drives
`okf-mcp` over stdio without Claude Desktop. It also says what a write does
not do: `okf_write_concept` leaves `index.md` and `log.md` alone, and they
change only when `okf_regenerate_indexes` and `okf_append_log` are called.

## Mapping to the spec

This table is also published as the
[spec-mapping page on the site](https://jchable.github.io/okf4net/docs/spec/).

| Spec section                          | Implemented by                                                 |
|----------------------------------------|-----------------------------------------------------------------|
| §2 Terminology / concept id           | `OKF4net.ConceptId` preserves the bundle file path with `.md` removed |
| §3 Bundle structure                   | `OKF4net.Bundle`, `Bundle.ReservedFilenames`                   |
| §3.2 Concepts, assets and other files | `Bundle.Concepts`, `Bundle.NonConceptFiles`, `ResolvedLink.TargetKind`, bounded image copying in `okf-render` |
| §4 Concept documents                  | `OKF4net.OkfDocument`, `OKF4net.Frontmatter`                   |
| §4.2 Body                            | `OkfDocument.Computation()` (fence within an ATX `Computation` section), tables and footnotes in `okf-render` |
| §5 Provenance, trust, and lifecycle   | `Frontmatter.Sources`/`Generated`/`Verified`/`TrustTier`/`Status`/`StaleAfter`, `Actor`/`Trust`/`Provenance`/`Lifecycle` |
| §5.2 Generation and verification stamps | `Frontmatter.Generated`/`Verified`, `BundleConceptWriter.RecordVerifications` for history and `ContentChange` for generation timestamps |
| §5.3 Trust tiers | `Trust.CurrentEvents` and `Trust.DeriveTier`, exposed as `Frontmatter.CurrentVerified` and `Frontmatter.TrustTier` |
| §5.4 Lifecycle and replacements | `Lifecycle`, `ConceptStatus`, `Frontmatter.SupersededBy`, `Bundle.ReplacementOf` |
| §5.5 Freshness | `Lifecycle.FreshnessAt`, `Freshness`, `StalePolicy` |
| §5.3–§5.5 Corpus audit | `ConceptAudit`, `AuditQuery`, `AuditReport` behind `okf audit`, `okf_audit` and the metadata in `okf passages` |
| §6 Links and paths                   | `LinkScanner`, `ConceptLink.Classify` / `Resolve`, `ResourceKeyResolver.Resolve`, shared `OkfPathResolver` internally |
| §6.2 Path-valued fields               | `OkfDocument.FrontmatterResources()`, `Bundle.ResolveResourceKeyAsync` / `Bundle.TryResolveResourceKey` with the §12.1 fallback, `Bundle.ReadResourceText(BundleKey)` |
| §6.4 Bundle graph                    | `Bundle.LinksFrom` / `Bundle.Backlinks` for body links and concept edges from path fields |
| §7 Actor convention                   | `OKF4net.Actor.Parse` — `human:`/`process:`/`<producer>/<version>` |
| §8 Index files                        | `OKF4net.IndexGenerator`                                       |
| §8.1 Bundle metadata | `Bundle.Metadata` (`BundleMetadata`), shown by `okf info` |
| §9 Log files                          | `OKF4net.ChangeLog`                                            |
| §10 Attested Computation              | `Frontmatter.ComputationContract`, `OkfDocument.Computation()`, [`OKF4net.Attestation`](src/OKF4net.Attestation/README.md) (`AttestationOrchestrator`) |
| §11.1 Bundle conformance | `BundleValidator`, `ValidationReport.IsConformant`, `OkfDocument.ValidateConformance()` for concept eligibility |
| §11.2 Consumer rules | `Bundle` for permissive loading, `BundleValidator` for diagnostics, `Frontmatter` for typed field access |
| §12 Versioning                        | `Bundle.OkfVersion`, `OKF4net.OkfSpec.Version`                 |
| §12.1 Compatibility fallback | `Bundle.ResolveResourceKeyAsync` / `Bundle.TryResolveResourceKey` retry a missing file-relative path field from the root for older or undeclared bundles |
| §13 Changes from v0.2 | `Bundle` resolves bare path fields from the containing directory, and `Trust.CurrentEvents` filters verification events against the last content change |
| Appendix B Changes from v0.1 (legacy fallbacks) | `Frontmatter.LastChangedAt` (falls back to legacy `timestamp`), `OkfDocument.Sources()` (falls back to a legacy `# Citations` list) |

### OKF4net version ↔ OKF spec version

| OKF4net                                | OKF spec | Highlights                                                                                                                                   |
|----------------------------------------|----------|-----------------------------------------------------------------------------------------------------------------------------------------------|
| [0.1.0](CHANGELOG.md#010---2026-07-22) | v0.1     | Core library + `okf` CLI (`validate`/`info`/`index`/`graph`/`parse`/`fmt`), Native AOT                                                       |
| [0.1.1](CHANGELOG.md#011---2026-07-24) | v0.1     | winget distribution; project website and developer docs                                                                                      |
| [0.2.0](CHANGELOG.md#020---2026-07-27) | v0.1     | `OKF4net.Agents` (Agent Framework tools + context provider), `OKF4net.Catalog(.Hosting)`, `OKF4net.Mcp` server, scoped long-term memory (V2) |
| [0.3.0](CHANGELOG.md#030---2026-07-28) | v0.2     | Provenance/trust/lifecycle frontmatter model, v0.1 legacy-field fallbacks, v0.2 validator diagnostics                                        |
| [0.3.1-preview.1](CHANGELOG.md#031-preview1---2026-07-30) | v0.2 | Per-caller source visibility, §10 Attested Computation (new `OKF4net.Attestation` package, `okf_get_computation`/`okf_run_computation`), §6.2 path-valued frontmatter resolution |
| [0.4.0](CHANGELOG.md#040---2026-07-30) | v0.2     | `okf-mcp` bundle auto-discovery, `OkfBundleTools.WriteToolNames`, `ComputationExtractor` fence-safety fix, path-containment comparison hardening |
| [0.5.0](CHANGELOG.md#050---2026-07-31) | v0.2     | `--json` diagnostics on `validate`/`info`, §11 conformance now enforced for malformed reserved files, YAML multi-line scalar support, producer-facing in-memory concept API |
| [0.6.0](CHANGELOG.md#060---2026-10-01) | v0.2     | `okf audit` / `okf verify` (§5.2–§5.5), `okf-render` split out of `okf`, `okf-mcp` read-only by default, §6.2 paths resolved from the bundle root, container-based §10 host (unpublished), hardened model-facing output and link guards |
| [0.7.0](CHANGELOG.md#070---2026-10-14) | v0.2     | Interactive `okf-render` sites (explorer, palette, local and global link graphs), `okf` as the `OKF4net.Cli` dotnet tool, one YAML nesting rule, `okf verify` output hardened against forged lines, bounded `YamlValue` equality and emitter |
| [0.8.0](CHANGELOG.md#080---2026-11-19) | v0.2     | Bundle providers (asynchronous `IBundleProvider`, shared `BundleHandle`), new `OKF4net.Providers.EmbeddedResources` and `OKF4net.Providers.S3` packages, a provider failure no longer read as a problem of the file, agent tools that show round-tripping frontmatter and return plain text over `okf-mcp`, `generated.by` naming the library version |
| [0.8.1](CHANGELOG.md#081---2026-12-15) | v0.2     | Security patch: `okf-mcp` ships `System.Text.Json` 11.0.1 (two denial-of-service advisories); the S3 provider reads again with AWSSDK.S3 4.1.4+ |
| [0.9.0](CHANGELOG.md#090---2026-12-21) | v0.3 | YAML 1.2 Core Schema frontmatter, bundle metadata and conformance diagnostics, current verification and freshness, path-field graph edges and concept replacements, opt-in index versioning, v0.3 bundle generation with `okfgen` (plus Python, Go, Rust and TypeScript support), S3-backed catalog and MCP sources, `okf passages`, opt-in compact and evictable bodies for large bundles, isolated loaded snapshots, and a per-user commit lock for concurrent writers |

## Contributing & roadmap

Contributions are welcome and the barrier to entry is deliberately low — the
library is pure BCL C# with no third-party runtime dependencies, so there is
no framework to learn before you can help.

- **Where the project is going:** [`ROADMAP.md`](ROADMAP.md).
- **Good first issues:** [browse the label](https://github.com/jchable/okf4net/labels/good%20first%20issue)
  — each names the files to touch and the test to make pass.
- **Bigger pieces:** [`help wanted`](https://github.com/jchable/okf4net/labels/help%20wanted).
- **Questions before you code:** open a [Discussion](https://github.com/jchable/okf4net/discussions).
- **How to build, test, and submit:** [`CONTRIBUTING.md`](CONTRIBUTING.md).

## Building & testing

```sh
dotnet build OKF4net.sln           # core library + okf CLI + okf-render + test project
dotnet test OKF4net.sln            # unit + integration tests (incl. golden CLI comparisons)
dotnet publish src/OKF4net.Cli -c Release     # Native AOT, self-contained okf binary
dotnet pack src/OKF4net.Cli -c Release        # the portable okf dotnet tool (OKF4net.Cli)
dotnet publish src/OKF4net.Render -c Release  # Native AOT, self-contained okf-render binary
```

Just want the `okf` binary on Windows, not a source build? `winget install
Coderise.OKF4net` (see [As a CLI](#as-a-cli)).

## License

OKF4net is licensed under the **GNU Lesser General Public License v3.0 or
later (LGPL-3.0-or-later)** — see [`LICENSE`](LICENSE) for the full LGPLv3
text and [`LICENSE.GPL-3.0`](LICENSE.GPL-3.0) for the GPLv3 text it
incorporates by reference.

That is the licence of the code of every OKF4net library and program, all of it
original work. These packages published to NuGet — `OKF4net`, `OKF4net.Agents`,
`OKF4net.Catalog`, `OKF4net.Catalog.Hosting`, `OKF4net.Attestation`,
`OKF4net.Providers.EmbeddedResources`, `OKF4net.Providers.S3`,
`OKF4net.Catalog.EmbeddedResources`, `OKF4net.Catalog.S3` and `OKF4net.Cli` —
contain no third-party code: where one depends on a third-party package, it
only declares it.

What this project distributes does include third-party work in three places:

- **`OKF4net.Mcp` (`okf-mcp`)** is a .NET tool, so its package carries the
  packages it depends on, unmodified and each under its own licence (MIT,
  Apache-2.0 or BSD-3-Clause). The list, with their licence texts and notices,
  is in [`THIRD-PARTY-NOTICES.md`](src/OKF4net.Mcp/THIRD-PARTY-NOTICES.md),
  shipped in the package.
- **The Native AOT binaries** (`okf`, `okf-render`) have the .NET runtime and
  base class libraries compiled into them (MIT). Both release archives carry
  `NOTICE`, `LICENSE`, `LICENSE.GPL-3.0`, and the runtime's MIT licence and
  third-party notices under `licenses/`.
- **`OKF4net.Viewer`** and `okf-render`, as follows.

`OKF4net.Viewer` (not itself published to NuGet) vendors a copy of
[marked](https://github.com/markedjs/marked) (MIT) for client-side markdown
rendering, and the Inter, Inter Tight and Space Mono fonts (SIL Open Font
License 1.1). Their licence texts are written beside them under
`assets/fonts/` (the fonts') and `assets/licenses/` (marked's) and travel with
the `okf-render` archives; all of it is embedded in that library and shipped
inside the `okf-render` binary it backs; `okf` itself never references them. See [`NOTICE`](NOTICE)
for the full accounting, including those vendored copies and the two kinds of
Apache-2.0 material also in this repository — the vendored
[OKF specification](docs/spec/README.md) and the upstream sample bundles
under [`bundles/`](bundles/README.md), both Copyright Google LLC and
documentation/sample data rather than code, covered by
[`LICENSE.Apache-2.0`](LICENSE.Apache-2.0) and not packaged for
distribution.

This is an independent implementation and is not affiliated with or endorsed by
Google.
