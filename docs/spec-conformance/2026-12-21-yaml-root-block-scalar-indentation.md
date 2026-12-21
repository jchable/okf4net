# YAML root block scalar indentation (#335), 2026-12-21

[YAML 1.2.2 §8.1.1.1](https://yaml.org/spec/1.2.2/#8111-block-indentation-indicator)
defines explicit block scalar content indentation as `n + m`, where `m` is
the indicator. With `n = -1` at the document root, that reading strips one
space for `|2-`. [libyaml's scanner](https://github.com/yaml/libyaml/blob/0.2.5/src/scanner.c)
adds the indicator to the current indentation when it is nonnegative and
uses the indicator alone at the root.

OKF4net follows libyaml here for interoperability. An explicit indicator `m`
on a root block scalar sets its content indentation to `m`. The reader keeps
any additional leading spaces as content. The rule applies to literal and
folded scalars, with or without a document start marker, and with the chomping
indicator in either order. Nested scalars still use the enclosing collection's
indentation as their base, and scalars without an indentation indicator still
detect their indentation from the content.

This affects standalone YAML reading. [OKF v0.3 §4](../spec/SPEC.md#4-concept-documents)
requires a mapping at the frontmatter root. The YAML emitter writes strings
as plain or double-quoted scalars, so its output needs no adjustment.

The vendored yaml-test-suite has two valid root scalar cases with an explicit
indentation indicator, `2G84/02` (`--- |1-`) and `2G84/03` (`--- |1+`). Both
expect an empty string, which agrees with either indentation rule. `2G84/00`
and `2G84/01` reject the invalid indicators `|0` and `|10`.

The [parser tests](../../tests/OKF4net.Tests/Yaml/YamlParserTests.cs) pin the choice.

- `Root_block_scalar_uses_the_explicit_indentation`
- `Nested_block_scalar_indicators_are_relative_to_the_collection_indent`
- `Root_block_scalar_detects_indentation_without_an_indicator`
