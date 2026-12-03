# yaml-test-suite (vendored)

The data of the public YAML conformance suite, copied here as test data. It is
embedded in no package and no binary; only `tests/OKF4net.Tests` reads it, from
the repository. Nothing here is ours to edit.

| | |
| --- | --- |
| Origin | <https://github.com/yaml/yaml-test-suite> |
| Tag | `data-2022-01-17` |
| Commit | `6e6c296ae9c9d2d5c4134b4b64d01b29ac19ff6f` |
| Downloaded | 2026-12-03 |
| Licence | MIT, in [`LICENSE`](LICENSE): the file `License` at the root of upstream `main`, fetched the same day (the data tag holds none) |

## What `data/` holds

A case is every directory that holds an `in.yaml`; its id is its path under
`data/` (`229Q`, `2G84/00`).

| Count | |
| --- | --- |
| 402 | cases |
| 94 | cases with an `error` file (`in.yaml` must be refused) |
| 282 | cases with `in.json` |
| 402 | cases with `test.event` |
| 1887 | files under `data/` |

Upstream's `name/` and `tags/` directories were left out. They hold only
symbolic links, which index the same cases by title and by tag, so they carry no
data of their own, and a Windows checkout does not reliably recreate links.

## Checksum

Set checksum (sha256): 676c4b3d60295d97cb40131fd25f199f8997b513cf0164627c4f651df4927e44

It is the SHA-256 of, for each file under `data/` in ordinal order of its
`/`-separated relative path: the UTF-8 path, one `0x00` byte, the file length as
8 big-endian bytes, the file bytes. `YamlTestSuiteProvenanceTests` computes it,
checks the counts above, and prints both lines when the checksum differs.

`.gitattributes` marks this directory `-text` and `.editorconfig` unsets its
normalisation rules: the files hold tabs, trailing blanks and, for some, no
final newline, and those bytes are part of what the cases test. `-text` also
keeps a Windows checkout from adding CRs.

## Updating

Take a newer `data-*` tag from upstream, replace `data/` whole (leaving `name/`
and `tags/` out), and update this file, the counts in the test and the entry in
`NOTICE`.
