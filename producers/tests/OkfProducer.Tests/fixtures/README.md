# Producer fixtures — the golden bundle and the repository it is generated from

Two directories:

- **`fixture-repo/`** — a deliberately tiny C# repository, the input.
- **`golden/`** — the OKF bundle the producer generates from it, the output, committed byte for byte.

`CheckTests` regenerates `golden/` over a copy of itself and compares the bytes; `BlastRadiusTests`
mutates a copy of `fixture-repo/` and asserts exactly which concepts move.

**The committed `golden/` is this solution's only CROSS-PROCESS determinism oracle**, and that is
worth knowing before deleting it as redundant with `DeterminismTests`. Those two runs happen in one
process, so they share the per-process string hash seed: any ordering that leaked from a dictionary
compares equal to itself and the test stays green. The bytes here were written by a different
process on a different day, so they do not.

## Read this first: the same capture mechanics as `tests/fixtures/`, without its arbitration layer

The repository's other golden directory, `tests/fixtures/golden/`, also holds **our own** output and
is also regenerable — since 2026-10-01, under the two regimes its README states (a presentation diff
is regenerated and reviewed; a semantic diff or an input edit needs explicit arbitration and a dated
entry first), with an update mode that must be given the names of the tests to rewrite.

**This golden has no protected subset**, so it keeps the simpler shape: it captures **our own**
output, it is regenerable by construction, and it **must** be regenerated whenever the generator
changes intentionally — then the diff is reviewed as part of that change. The refusal-to-assert on
update and the two-run procedure are shared with `tests/fixtures/`; the arbitration layer is not,
because nothing here carries a conformance verdict.

The corollary matters too: a diff you did **not** intend is a real failure. `--check` exists to make
an unintended one loud, so read the diff before you accept it.

## Regenerating

```sh
OKFGEN_UPDATE_GOLDEN=1 dotnet test producers/OkfProducer.sln --filter "FullyQualifiedName~CheckTests.Check_passes_on_an_unchanged_bundle"
```

**That command exits RED, by design, and a green run would be the bug.** It rewrites `golden/` from
scratch (it is machine output, so it is captured, never merged into) and then *refuses to assert*,
failing with a notice saying so. The reason is worth stating: in update mode the expected side is
produced by the very harness that produced the actual side, so a comparison between them is a
tautology — and a tautology reported green is exactly how a stale variable left in someone's shell
disarms a golden test without anyone noticing.

So the procedure is two runs, not one. Rewrite, review
`git diff producers/tests/OkfProducer.Tests/fixtures/golden`, then **re-run without the variable** to
actually check it, and commit the diff with the change that caused it.

**Two intentional changes will rewrite the whole golden**, and neither is drift:

- **A version bump.** `generated.by` is derived from `OkfProducer.Core`'s assembly version
  (`okfgen/0.1.0`), so bumping it rewrites the `generated` block of every concept. The engine
  versions sit beside it in `generated.x-okfgen-engines`, on `overview` alone, and a package bump rewrites
  that line the same way. Regenerate, read the diff, commit it as part of the bump.
- **A tool-version bump.** Determinism is guaranteed *at a fixed extractor version*, not in the
  absolute: a tree-sitter grammar or Roslyn upgrade can move symbols, spans or descriptions over
  unchanged source (§6.2). Same treatment — a reviewed migration, never a silent drift.

## Line endings: the guarantee depends on `.gitattributes`

Everything here is committed with **LF** endings and compared **byte for byte**, so it is covered by

```
producers/tests/OkfProducer.Tests/fixtures/** -text
```

in the repository root `.gitattributes`. Without that line git would translate endings on checkout on
Windows, and the comparison would fail on a fresh clone for a reason no diff of this directory would
show — the files would be right in the repository and wrong on disk. This has already happened once
in this plan, on a fixture that survived only because nobody had checked it out.
`producers/` is outside CI by decision, so nothing else will catch the next instance.

## What `fixture-repo/` contains, and why each piece is there

Thirty-seven concepts, one occurrence of each shape. A golden of 480 concepts is not reviewable in a
diff, and a diff nobody can read is not a test.

It said "fifteen" until the review that also found the shape table below had gained no row for any of
the declaration shapes `Shapes.cs` added — in the document a reviewer is pointed at *before* accepting
a golden diff. Both are corrected; if you grow the fixture, grow this table in the same commit, or the
next reader accepts a diff against a description of a bundle that no longer exists.

| Shape | Where | Concept |
|---|---|---|
| a package manifest | `src/Fixture.csproj` | `packages/fixture` |
| a documentation file | `README.md` | `docs/fixture-repository` |
| a namespace (synthesized container) | `namespace N` | `code/csharp/n` |
| a nested container | `namespace N.Sub` | `code/csharp/n/sub` |
| a type | `Scanner`, `Registry`, `Formatter` | `code/csharp/n/scanner`, … |
| a merged overload pair (§3.2) | `Registry.Register` ×2 | `code/csharp/n/registry/register` |
| a resolved call (§4.5) | `Register` → `Scanner.Normalize` | `## Calls` on `register` |
| an unresolved call | `Count` → `int.Parse(raw)`, rendered `` `Parse` `` | `## Calls (unresolved)` on `count` |
| a description from a doc comment | most members | `x-okfgen-description-source: doc-comment` |
| a description from a signature | `Registry.Count` | `x-okfgen-description-source: generated` |
| a private member, which gets no concept (§5.4) | `Scanner.Cache` | — none, deliberately |
| a symbol a mutation deletes (§6.3) | `Scanner.Gone` | `code/csharp/n/scanner/gone` |

The declaration shapes `src/Shapes.cs` adds, which exist to make the span-capping and identity rules
fail visibly rather than silently:

| Shape | Where | Concept |
|---|---|---|
| an interface | `IShape` | `code/csharp/n/shapes/i-shape` |
| a struct | `Point` | `code/csharp/n/shapes/point` |
| a record | `Boxed` | `code/csharp/n/shapes/boxed` |
| an enum, whose members are deliberately not concepts | `Corner` | `code/csharp/n/shapes/corner` |
| three types differing only by generic arity (§3.2) | `Holder`, `Holder<T>`, `Holder<T,U>` | `holder`, `holder-1`, `holder-2` |
| a constructor | `Boxed(..)` | under `boxed` |
| an event | `Point.Moved` | under `point` |
| a two-declarator field | `Point.X, Y` | `point/x`, `point/y` |
| a block-scoped namespace | `namespace N.Shapes { }` | `code/csharp/n/shapes` |
| an `internal` type, and its `public` member, both out of scope | `Hidden`, `Hidden.Never` | — none, deliberately |
| a type whose header spans three lines (R48's cap) | `Size` | `code/csharp/n/shapes/size` |

Two shapes `Shapes.cs` contains and the golden does **not** hold a concept for, said plainly because
the file's own header once implied the opposite: an **explicit interface implementation**
(`IEquatable<Boxed>.Equals`) and a **local function**. Both are `Private` — neither carries an access
modifier — so `FileEligibility.IsInScope` filters them with `--include-internal` off, which is the
default this capture uses. They exercise the extractor, not the emitted bundle.

Two placement rules the tests depend on, so keep them if you edit the fixture:

- **`Scanner.Gone` is the last declaration in its file.** Deleting text above another declaration
  moves that declaration's lines and rewrites its concept, and the blast-radius test would then be
  measuring the edit's position instead of the deletion.
- **Nothing calls `Scan`.** Adding an overload of a method gives its name two declarations, which
  makes every call to it ambiguous and therefore *unresolved* — so a call to `Scan` would make the
  caller's concept move too, for a reason that has nothing to do with overload merging.

## What the golden does NOT cover

`fixture-repo/` is a plain directory, not a git repository, and the tests copy it to a temporary
directory **outside** every git checkout before generating. So:

- Generation omits `generated.at` and `x-okfgen-revision`. Keep the frozen capture-time
  `generated.at` line in `golden/overview.md` after an update. It exercises compatibility with
  older bundles because `--check` excludes the two overview fields outside a Git repository.
- **The golden therefore does not exercise the HEAD-commit stamp of §6.1 at all.**
  `DeterminismTests` covers that path against this repository's own history and against a throwaway
  git repository whose commit dates it controls, and
  `CheckTests.Inside_a_git_repository_the_stamp_fields_are_compared_like_any_other` covers the other
  row of §6.2's exclusion table.

This is deliberate (ruling R5): nesting a real git repository inside this one to serve a fixture is a
heavier mechanism than the property under test needs. `BlastRadiusTests` builds one in a temporary
directory when it needs a HEAD, which is where that cost belongs.

## OKF v0.3 migration (2026-12-18, lot 8)

The lot 8 D4 ruling authorizes the producer golden changes for review. The
captures use `x-okfgen-description-source` on code concepts,
`generated.x-okfgen-engines` on `overview.md`, and `okf_version: "0.3"`
on the root `index.md`. The `overview.md` timestamp keeps its frozen capture value.
