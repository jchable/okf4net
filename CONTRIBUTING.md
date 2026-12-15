# Contributing to OKF4net

Thanks for your interest in contributing! This document explains how to set up
a development environment, run the tests, and submit changes.

## Where to start

New here? Pick an issue labelled
[`good first issue`](https://github.com/jchable/okf4net/labels/good%20first%20issue) —
each is scoped, names the files involved, and states how to verify it. For larger
work see [`help wanted`](https://github.com/jchable/okf4net/labels/help%20wanted)
and the [roadmap](ROADMAP.md). Unsure? Open a
[Discussion](https://github.com/jchable/okf4net/discussions) and we'll help you find
something. Three commands get you building and testing (see below): `dotnet build`,
`dotnet test`, `dotnet format`.

## Prerequisites

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) or later — that's it.
  OKF4net has **zero third-party runtime dependencies** by design; please keep
  it that way (test-only packages like xunit are fine).

## Building and testing

```sh
dotnet build OKF4net.sln              # core library + okf CLI + okf-render + test project
dotnet test OKF4net.sln               # unit + integration tests
dotnet publish src/OKF4net.Cli -c Release      # Native AOT okf binary
dotnet publish src/OKF4net.Render -c Release   # Native AOT okf-render binary
```

All warnings are treated as errors, so a clean build is required.

### Snapshot fixtures — do not reformat, do not regenerate blindly

`tests/fixtures/golden/` holds **snapshots of this project's own CLI output**:
several tests compare generated output (index files, formatted documents, CLI
output) as text against them — after path-separator normalisation for the
outputs that embed paths. They are regenerable under two regimes stated in
`tests/fixtures/README.md`: a presentation-only diff goes through the scoped
update mode and a review of the diff; a semantic diff, or any edit to an input
bundle, needs explicit arbitration and a dated entry first. Conformance is
verified against the spec by tests that cite a §, not by these files. They are
protected by `.gitattributes` (`-text`) and excluded from `.editorconfig`
normalization. Never let an editor or formatter touch them — trailing
whitespace, final newlines, and line endings are all significant.

## Code style

- Formatting is enforced in CI with `dotnet format --verify-no-changes`; run
  `dotnet format OKF4net.sln` before pushing.
- Follow the existing conventions: file-scoped namespaces, XML doc comments on
  public API, nullable reference types enabled.
- New source files need the SPDX header used across the codebase:
  `// SPDX-License-Identifier: LGPL-3.0-or-later`

## Spec fidelity

OKF4net targets the [OKF v0.3 spec](docs/spec/SPEC.md), vendored verbatim in
`docs/spec/` (its provenance is in [`docs/spec/README.md`](docs/spec/README.md));
the code is being brought from v0.2 to v0.3 change by change, and the open gaps
are the open rows of the
[gap report](docs/spec-conformance/2026-11-30-okf-spec-gap-report.md).
Behavioural changes must conform to v0.3 — cite the relevant section with its
version (`v0.3 §4`) in your PR description. The spec is the authority; where this implementation deliberately reads it differently, or departs from the OKF reference implementation's behaviour, the reason is recorded in `docs/spec-conformance/`.

## Design documents

Larger changes are designed in `docs/superpowers/specs/` (their implementation
plans live in `docs/superpowers/plans/`). A design should carry a status line
near the top — a `Status:` or `Statut :` line, bold or not, in the document's
own language (several are in French and are not translated); some older ones
have none. Where there is one, it is the one part of a design that must stay
true: the change that ships the work updates it, in the same PR, to say it is
implemented and where (merge PR, release, main paths), and a design that is
abandoned or superseded says so. The body records the
design as approved and is not kept in step with the code unless its status line
says it is; the code, the README and `docs/spec/SPEC.md` are the authority.
`docs/design/` is different: historical migration specs and plans, context only.

## Submitting changes

1. Fork and create a topic branch from `main`.
2. Add or update tests for any behaviour change — the test suite is the
   contract (including golden comparisons for CLI-visible output).
3. Make sure `dotnet test` and `dotnet format --verify-no-changes` pass.
4. Open a pull request with a clear description of the what and why.

Bug reports and feature requests go through
[GitHub issues](https://github.com/jchable/okf4net/issues); please use the
provided templates.

## License of contributions

By contributing, you agree that your contributions are licensed under the
project license, **LGPL-3.0-or-later** (see [LICENSE](LICENSE) and
[NOTICE](NOTICE)).
