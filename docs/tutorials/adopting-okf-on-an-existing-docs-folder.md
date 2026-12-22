# Walkthrough: turn an existing project's docs into an OKF bundle

Most teams that adopt OKF already have a folder of Markdown. This walkthrough
converts a real, third-party one — the user documentation of
[MkDocs](https://github.com/mkdocs/mkdocs) (BSD-2-Clause, 19 Markdown files) —
with nothing but a short script and the `okf` command-line tool, and says
exactly where it needed a human.

Every command below was run on 2026-12-21 against the pinned commit
`2862536793b3c67d9d83c33e0dd6d50a791928f8` with `okf` from this repository
(OKF spec v0.3). Nothing of MkDocs is committed here: you clone it, convert the
copy, and throw it away. The script is
[`adopt-docs-folder/add-frontmatter.js`](adopt-docs-folder/add-frontmatter.js).

## 1. Get the docs

```sh
git clone --depth 1 https://github.com/mkdocs/mkdocs.git
git -C mkdocs checkout 2862536793b3c67d9d83c33e0dd6d50a791928f8   # only to reproduce this exact run
mkdir bundle && cp -r mkdocs/docs/. bundle/
```

## 2. See what OKF says about it as it is

```sh
okf validate bundle
```

```text
[warning] bundle\about\contributing.md: skipping non-concept Markdown file: no frontmatter
… (18 lines, one per file)
0 concept(s); 0 error(s), 18 warning(s), 0 info.
✓ conformant with OKF v0.3
```

A folder of plain Markdown is a valid, empty bundle: **zero concepts**. A
Markdown file is a concept only when its frontmatter has a non-empty `type`
(OKF v0.3 §3.2). That frontmatter is the whole adoption cost.

## 3. Add the frontmatter

Producer-grade frontmatter is `type`, `title` and `description` (validation
warns when `resource` and `tags` are missing too). All four can be derived from
what the docs already say:

| key | taken from |
| --- | --- |
| `type` | the directory (`dev-guide` → `developer-guide`, `about` → `project-info`, everything else → `guide`) |
| `title` | the first `# H1` |
| `description` | the first paragraph, folded to one line |
| `resource` | the upstream URL of the file, pinned to the commit (provenance) |
| `tags` | `mkdocs` and the section |

One thing has to be done **before** the script, and one needed a human **after**:

- **`index.md` is reserved.** OKF uses `index.md` for the generated directory
  listing (§8), and MkDocs' home page is `docs/index.md`. `okf index`
  regenerates every `index.md`, so it replaced the home page's text with a
  listing in the first run of this walkthrough, without a warning. Rename it
  first: `mv bundle/index.md bundle/home.md` (the script keeps `resource`
  pointing at the original name).
- **One description was wrong.** The first paragraph of `user-guide/cli.md` is
  a `mkdocs-click` directive's option list, so the heuristic produced
  `":module: mkdocs.__main__ :command: cli …"`. The script has an `overrides`
  table for exactly this; any description a script derives is a draft to skim.

```sh
mv bundle/index.md bundle/home.md
node adopt-docs-folder/add-frontmatter.js bundle \
  "https://github.com/mkdocs/mkdocs/blob/2862536793b3c67d9d83c33e0dd6d50a791928f8/docs/"
```

```yaml
---
type: guide
title: "Command Line Interface"
description: "Reference for the mkdocs command line: the build, serve, new, gh-deploy and get-deps commands and their options."
resource: "https://github.com/mkdocs/mkdocs/blob/2862536793b3c67d9d83c33e0dd6d50a791928f8/docs/user-guide/cli.md"
tags: [mkdocs, user-guide]
---
# Command Line Interface
```

## 4. Generate the indexes, validate, look around

```sh
okf index bundle        # 4 index file(s) regenerated (running it again changes nothing)
okf validate bundle
```

```text
[warning] bundle\dev-guide\plugins.md: heading "##### Examples of config definitions" is not the conventional "# Examples" heading (§4.2)
… (5 warnings, all of this kind)
19 concept(s); 0 error(s), 5 warning(s), 0 info.
✓ conformant with OKF v0.3
```

The five remaining warnings are the spec's *recommended* section names
(`# Schema`, `# Examples`) matching nothing in prose written for humans. They
are advice, and nothing here needs to change for them.

```sh
okf info bundle
```

```text
concepts:   19
index.md:   4
types:
     5  developer-guide
    11  guide
     3  project-info
links:      220 internal (0 broken)
```

All 220 relative links between the pages resolve, so `okf graph bundle` has a
real graph to show (218 distinct edges; `--dot` prints it for Graphviz), and
`okf audit bundle` reports 19 concepts, all `unverified`, none stale. Nobody has
reviewed these pages yet. When a maintainer does, `okf verify bundle <id> --by
human:<name>` records it (§5.2), and the next audit shows it.

## What this shows

- The conversion was mechanical for 18 of the 19 files (an H1, then a
  paragraph), and the validator reports what is left.
- OKF does not move your content: concepts keep their path, body and links,
  and the 220 links needed no rewriting.
- The two traps are both about names: an existing `index.md` is replaced, and a
  derived description is only as good as the paragraph it came from.
- Serving the result is one more command: `okf-render bundle --out site` wrote
  a browsable static site of 52 files from this bundle (with its graph page),
  and `okf-mcp bundle` lets an agent search and read it.
