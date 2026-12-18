# CommonMark outline differential check

Run this standalone check with Node.js and the .NET 10 SDK or later.

```sh
cd tools/commonmark-diff
npm install
npm test
```

The script compares commonmark.js 0.31.2 with the OKF4net outline returned by a small .NET probe. It checks each heading's form, level, visible text, nesting and starting line along with each fenced block's info string, code, nesting and opening line. A block quote or list item adds one level of nesting. Heading whitespace is collapsed and inline HTML tokens are omitted. The check reports each differing file and exits with status 1 if any case differs.

The default corpus includes fenced and indented code, raw HTML and comments, quoted and list-nested blocks, setext headings, all six ATX levels, closing hashes and formatted headings. The script also runs each file with CRLF, lone CR and a leading BOM. It reads Markdown bodies directly. Pass additional files or directories to check a different corpus.

The probe receives the input's original line endings, and the reference parser receives LF to account for an extra blank line commonmark.js 0.31.2 reports after a terminal lone CR. An expanded corpus can expose differences in inline text. OKF4net classifies emphasis delimiters using Unicode code points and returns the specified code point for a numeric character reference. This version of commonmark.js classifies adjacent UTF-16 code units and applies HTML's C1 numeric-reference substitutions.

```sh
npm test -- corpus ../../tests/fixtures/okf_v02_computation
```

The npm dependency and .NET probe belong to this tool. Run the check directly from this directory. The solution and CI have no steps for it.
