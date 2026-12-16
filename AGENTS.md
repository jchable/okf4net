# AGENTS.md

Instructions for coding agents other than Claude Code. The full project rules are in [CLAUDE.md](CLAUDE.md): read its "Hard rules" and the paragraph of the project you touch before editing. This file only restates what must never be missed.

## Build and test

```sh
dotnet build OKF4net.sln                                                       # warnings are errors
dotnet test OKF4net.sln --filter "FullyQualifiedName~ConceptIdTests"           # one test class
dotnet test OKF4net.sln --filter "Category!=ContainerIntegration&Category!=S3Integration"   # the CI's set
dotnet format OKF4net.sln --verify-no-changes
```

.NET SDK 10.0+. Report a command you could not run, with the reason; never claim a result you did not see.

## Rules that are never negotiable

- **No third-party runtime dependency** in `src/OKF4net`, `src/OKF4net.Cli`, `src/OKF4net.Render`, `src/OKF4net.Catalog`, `src/OKF4net.Attestation`, `src/OKF4net.Providers.EmbeddedResources`. Test-only packages are fine.
- **Never regenerate a snapshot to make a failing test pass.** A failing snapshot is a real failure to investigate in the C# code. Whether a snapshot may change depends on what the diff changes, not on the file: a presentation-only diff (same facts, elements, relations, valid structure, written effects and exit codes) is regenerated with the scoped update mode, after reading the diff, as `tests/fixtures/README.md` describes (it holds the five criteria and the two-run procedure). A semantic diff, and **every edit to an input bundle** in `tests/fixtures/`, needs the maintainer's explicit arbitration and a dated entry in that README first: stop and report. Doubt resolves to semantic.
- **Spec fidelity.** `docs/spec/SPEC.md` (OKF v0.3) and `docs/spec/SPEC-v0.2.md` are vendored and never edited. A behaviour change cites the v0.3 section it implements. `OkfSpec.Version` stays `"0.2"` until the last lot.
- **One implementation per seam.** Do not fork `ConceptSearch`, `Internal/LfLines`, `Internal/CliArgs`, `Internal/AuditText`, the YAML reader/emitter, or the provider write path; CLAUDE.md names each.
- **Code the .NET suite cannot run** (viewer JavaScript, the Python in `Attestation.Containers`, `*.targets`) has its own guard; run it (see CLAUDE.md) and do not rely on a green xunit run.
- New source files start with `// SPDX-License-Identifier: LGPL-3.0-or-later`; file-scoped namespaces; XML doc comments on public API; nullable enabled.

## Working rules

- Work only in the worktree you were started in. Do not touch other worktrees, and never `git add -A` (stage the files you changed by name).
- Do not commit, push, merge, tag, publish or open a PR unless the task says so.
- Stop and report instead of deciding: a semantic snapshot change or any edit to a fixture bundle, a public API break not named in the task, a new dependency, a divergence from the spec.
