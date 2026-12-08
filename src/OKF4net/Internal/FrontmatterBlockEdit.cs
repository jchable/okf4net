// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Internal;

/// <summary>
/// Replaces or inserts ONE top-level frontmatter key's block in a document's
/// raw text, leaving every other byte — comments, line endings, scalar
/// spellings, key order — untouched. This is what lets
/// <c>BundleConceptWriter.RecordVerifications</c> stamp <c>verified</c>
/// (§5.2) without re-emitting the whole frontmatter through
/// <see cref="YamlEmitter"/>: whole-frontmatter re-emission is
/// <see cref="YamlEmitter"/>'s ordinary, documented behaviour for every OTHER
/// write path in this library (it explicitly disclaims byte-for-byte
/// identity with the source), but <c>RecordVerifications</c>'s own contract
/// already promises "preserving every other frontmatter key and the body" —
/// which sharing that behaviour did not deliver: it normalized CRLF to LF,
/// dropped comments, and reflowed folded/flow scalars everywhere in the
/// document, not just where the stamp landed.
///
/// <para>Interim (lot 2, design decision 5): PR C replaces this type with the
/// targeted-edit engine. Lines end at LF, CRLF or a lone CR
/// (<see cref="TextLines"/>), as for <see cref="OkfDocument.Parse"/>.</para>
///
/// <para><b>Block rule:</b> a key's block starts at the line that DEFINES
/// that key for the YAML reader (<see cref="YamlReader"/>: the column-0 line
/// of the root mapping's entry whose key is that untagged string — so
/// <c>key:</c>, <c>"key":</c>, <c>'key':</c>, and <c>key :</c> are all
/// recognized, exactly as <see cref="Yaml.YamlMapping.Get"/> would find them;
/// see finding #C7-1, where a hand-rolled column-0-prefix check missed the
/// quoted/spaced spellings and inserted a silently shadowed duplicate
/// instead) and ends before the next line whose first character is neither a
/// space nor <c>#</c> (the next top-level key), or before the closing
/// <c>---</c>. A key line whose value does not start on it also absorbs a
/// following column-0 <c>-</c>/<c>- …</c> run — YAML's indentless
/// block-sequence form, which used to look like "the next top-level key" to
/// this type and cut the block off mid-sequence. A column-0 comment line inside the block
/// belongs to it and is replaced with it (documented in the README); a
/// TRAILING run of blank lines does not (see
/// <see cref="ReplaceTopLevelKey"/>'s implementation) and normally survives
/// untouched -- EXCEPT a blank line sitting immediately before an absorbed
/// trailing comment, which is boxed in and replaced along with it, since the
/// trim only strips blanks that are themselves the very last absorbed lines.
/// The frontmatter fence itself is located by
/// <see cref="OkfDocument.IsFenceLine"/> — the SAME predicate
/// <see cref="OkfDocument.Parse"/> uses, so the two can never disagree about
/// where the frontmatter/body boundary sits (finding #C7-2: they used to,
/// which let a fence-shaped line inside another key's block-scalar body
/// silently swap places with the real closing fence for one of the two
/// readers but not the other). That predicate accepts only a line that is
/// exactly <c>---</c> (OKF v0.3 §4), so an indented
/// <c>---</c> -- e.g. a line of another key's block-scalar body -- is content
/// for this scan exactly as it is for <c>Parse</c>. This type used to refuse a
/// closing fence that was not at column 0 (finding #C7-A), because
/// <c>Parse</c> then trimmed and could take such a line as the fence, putting
/// a genuine <c>verified</c> entry after it into the "body" where this edit
/// could not see it. With the column-0 predicate that misread cannot happen,
/// and the refusal could no longer trigger, so it was removed.</para>
///
/// <para>The document is re-parsed by the caller after the edit, and the
/// caller is expected to verify the result by FULL STRUCTURAL EQUALITY
/// against the intended document (frontmatter + body), not by a weaker
/// sanity check like a stamp count — this type reads the YAML only to locate
/// the key and validates nothing it writes, and a corrupted edit (e.g. the shadowed-duplicate case above) can
/// still re-parse into something superficially plausible.</para>
/// </summary>
internal static class FrontmatterBlockEdit
{
    /// <summary>
    /// Replaces <paramref name="key"/>'s top-level block in
    /// <paramref name="documentText"/> with <paramref name="emittedBlock"/>,
    /// or inserts it just before the closing <c>---</c> fence when the key is
    /// absent. <paramref name="documentText"/> may use any line ending, INCLUDING
    /// a mix of them (a CRLF line in an otherwise-LF file, or vice versa):
    /// every line this method does not touch keeps its own original
    /// terminator byte-for-byte, because the untouched prefix and suffix are
    /// literal substrings of <paramref name="documentText"/>, never rejoined
    /// under one chosen separator. Only the NEWLY INSERTED block's internal
    /// line endings are chosen (the replaced key line's own terminator, or —
    /// when inserting — the closing fence's, falling back to CRLF-if-any-
    /// where-else-in-the-document-else-LF only in the rare case that
    /// reference line itself has none, e.g. a fence with no trailing
    /// newline).
    /// </summary>
    /// <param name="documentText">The whole file, frontmatter fence and body included.</param>
    /// <param name="key">The top-level frontmatter key to replace or insert, e.g. <c>"verified"</c>.</param>
    /// <param name="emittedBlock">
    /// The YAML for that key as <see cref="YamlEmitter"/> produces it (e.g.
    /// <c>"key:\n  - by: …\n    at: …\n"</c>), LF-terminated regardless of the
    /// document's own line ending — this method re-splits it and joins with
    /// the chosen terminator (see above).
    /// </param>
    /// <exception cref="DocumentValidationException">
    /// <paramref name="documentText"/> has no opening or no closing frontmatter fence.
    /// </exception>
    internal static string ReplaceTopLevelKey(string documentText, string key, string emittedBlock)
    {
        var spans = TextLines.SplitSpans(documentText);

        string Content(int i) => documentText.Substring(spans[i].Start, spans[i].ContentEnd - spans[i].Start);

        string TerminatorOf(LineSpan span)
        {
            var length = span.TerminatorEnd - span.ContentEnd;
            return length > 0
                ? documentText.Substring(span.ContentEnd, length)
                : (documentText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");
        }

        if (spans.Count == 0 || !OkfDocument.IsFenceLine(Content(0)))
        {
            throw new DocumentValidationException("document has no frontmatter fence to edit", []);
        }

        var close = -1;
        for (var i = 1; i < spans.Count; i++)
        {
            if (OkfDocument.IsFenceLine(Content(i)))
            {
                close = i;
                break;
            }
        }

        if (close < 0)
        {
            throw new DocumentValidationException("document has no closing frontmatter fence", []);
        }

        // No separate column-0 check on `close` (finding #C7-A's refusal used to
        // live here): OkfDocument.IsFenceLine only accepts the line "---", so the
        // fence found above is at column 0 by construction.
        FindKeyLine(documentText, spans, close, key, out var keyLine, out var keyHasInlineValue);

        int start;
        int end;
        string terminator;
        if (keyLine >= 0)
        {
            start = keyLine;
            end = keyLine + 1;
            while (end < close)
            {
                var content = Content(end);
                if (content.Length == 0 || content[0] is ' ' or '\t' or '#')
                {
                    end++;
                    continue;
                }

                // YAML's indentless block-sequence form (`key:\n- a\n- b`,
                // no extra indent on the items) is only legal when the key
                // line itself carried no inline value (the value's content
                // starts on a later line). Absorbing a column-0 `-`/`- …` run otherwise would
                // swallow a line that could not possibly belong to this
                // key's already-inline value in the first place (the
                // original document would already have failed to parse).
                if (!keyHasInlineValue && (content == "-" || content.StartsWith("- ", StringComparison.Ordinal)))
                {
                    end++;
                    continue;
                }

                break;
            }

            // A trailing run of blank lines is formatting BETWEEN entries,
            // not part of this key's own value -- unlike the column-0
            // comment case above (documented, deliberate: a comment
            // immediately after the block is replaced along with it), a
            // blank line here has no annotation relationship to the value
            // and deleting it would be a silent, unrelated change. Only
            // TRAILING blanks are excluded: one embedded between two
            // absorbed continuation lines still reads as part of the
            // (unusual, but not impossible) shape being replaced.
            while (end > start + 1 && Content(end - 1).Length == 0)
            {
                end--;
            }

            terminator = TerminatorOf(spans[start]);
        }
        else
        {
            start = close;
            end = close;
            terminator = TerminatorOf(spans[close]);
        }

        var blockLines = LfLines.Split(emittedBlock.TrimEnd('\n'));
        var blockText = string.Join(terminator, blockLines) + terminator;

        // Everything outside [start, end) is a literal substring of the
        // original text, never rejoined under a chosen separator -- this is
        // what preserves every OTHER line's own terminator byte-for-byte,
        // even in a document that mixes CRLF and LF (finding #C7-3).
        return documentText[..spans[start].Start] + blockText + documentText[spans[end].Start..];
    }

    /// <summary>
    /// Locates the line that DEFINES <paramref name="key"/> at the top level, by reading the
    /// block with the YAML reader (interim, design decision 5 of the lot 2 plan): the line of
    /// the root mapping's entry whose key is the untagged string <paramref name="key"/> — every
    /// spelling YAML reads as that key (<c>key:</c>, <c>"key":</c>, <c>'key':</c>, <c>key :</c>),
    /// exactly where <see cref="YamlMapping.Get"/> finds it (finding #C7-1) — when that entry
    /// starts at column 0 and is not written as an explicit <c>?</c> key; -1 otherwise.
    /// <paramref name="keyHasInlineValue"/> is whether the value's content starts on that line.
    /// </summary>
    /// <exception cref="YamlParseException">The block is not one valid YAML document (the caller parsed it first).</exception>
    private static void FindKeyLine(string documentText, List<LineSpan> spans, int close, string key, out int keyLine, out bool keyHasInlineValue)
    {
        keyLine = -1;
        keyHasInlineValue = false;
        var root = YamlReader.ReadSingle(documentText, spans[0].TerminatorEnd, spans[close].Start).Root;
        if (root is null || root.Kind != YamlNodeKind.Mapping)
        {
            return;
        }

        foreach (var entry in root.Entries)
        {
            if (entry.Key.Value is not YamlString { Tag: null } name || !string.Equals(name.Value, key, StringComparison.Ordinal))
            {
                continue;
            }

            var line = LineOf(spans, entry.Key.PropertiesStart);
            if (entry.ExplicitKey || spans[line].Start != entry.Key.PropertiesStart)
            {
                return;
            }

            keyLine = line;
            keyHasInlineValue = entry.Value.ContentStart < spans[line].TerminatorEnd;
            return;
        }
    }

    /// <summary>The index of the line of <paramref name="spans"/> that holds <paramref name="offset"/>.</summary>
    private static int LineOf(List<LineSpan> spans, int offset)
    {
        var low = 0;
        var high = spans.Count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (spans[mid].Start <= offset)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        return low;
    }
}
