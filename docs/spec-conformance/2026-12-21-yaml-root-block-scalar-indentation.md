# YAML: a block scalar with an indentation indicator at the root of a document (#335)

Date: 2026-12-21. Reader: `src/OKF4net/Yaml/YamlScanner.cs` (block scalar scanning).

## The question

`YamlValue.Parse("|2-\n  a")` returns `" a"`. A block scalar whose header carries an explicit indentation
indicator `m` has its content at indentation `n + m`, where `n` is the indentation of the surrounding node
(YAML 1.2.2, section 8.1.1.1). At the root of a document `n` is -1, so the content sits at column `m - 1`: two spaces
are one space of indentation and one space of content. Anywhere else (a mapping value, a sequence item) `n` is the
indentation of the collection and the result is the one people expect.

libyaml (0.2.5) scans the same header as `indent = parser->indent >= 0 ? parser->indent + increment : increment`,
so at the root the content indentation is `m` itself and the same input reads as `"a"`. PyYAML ports that scanner.
This was read from the libyaml source and was not executed here; the other readers (the reference parser of the
specification, eemeli/yaml) were not checked.

No case of the vendored yaml-test-suite decides it: a root block scalar with an indicator appears only in
`2G84/00`..`03` (`|0` and `|10`, both errors, and two empty scalars); every other case with an indicator is nested.

## Decision: keep the specification's reading

The reader keeps `n = -1` at the root. Reasons:

- It is what the grammar says, and the reader's contract is to read YAML 1.2 and to refuse only what YAML 1.2
  refuses or what exceeds a documented resource bound (README, "bounds", and the lot 2 design section 6.1). Taking
  libyaml's reading would refuse input the grammar accepts (`|2-\n a`, `|1\na`, `>2\n a`, or any line indented by
  exactly `m - 1` spaces, which would then read as the end of the document): a refusal of valid YAML that is no
  resource bound.
- It cannot be observed from a bundle: a frontmatter must be a mapping, and a block scalar inside a mapping is not
  at the root. Only a direct caller of `YamlValue.Parse` or `YamlReader` with a root block scalar sees the difference.

The cost is a known difference from libyaml and PyYAML for that one shape. Taking their reading would be a change of
the reader's contract (a listed refusal of valid YAML, in the README table and the design's section 6.1), to be
arbitrated by the maintainer, not a bug fix.

## Pinned by

`YamlParserTests.Root_block_scalar_indicator_counts_from_minus_one_as_in_YAML_1_2` (the root cases, including the
`m - 1` ones that libyaml's reading would refuse), `Nested_block_scalar_indicators_are_relative_to_the_collection_indent`
and `Root_block_scalar_detects_indentation_without_an_indicator`.
