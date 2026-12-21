// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Internal;
using OKF4net.Providers;

namespace OKF4net;

/// <summary>
/// How a link target is interpreted under §6.1.
/// </summary>
public enum LinkKind
{
    /// <summary>Begins with <c>/</c>: resolved relative to the bundle root (OKF v0.3 §6).</summary>
    Absolute,

    /// <summary>A relative path such as <c>./other.md</c> (§6.1).</summary>
    Relative,

    /// <summary>An external URI (<c>https://…</c>, <c>mailto:…</c>, …).</summary>
    External,

    /// <summary>A pure in-document anchor (<c>#section</c>).</summary>
    Anchor,

    /// <summary>Anything else (e.g. an empty target).</summary>
    Other,
}

/// <summary>
/// A markdown link found in a concept body.
/// </summary>
public sealed record ConceptLink(string Text, string Target, LinkKind Kind)
{
    /// <summary>
    /// Classifies a raw target string per OKF v0.3 §6.
    /// </summary>
    public static LinkKind Classify(string target)
    {
        var path = target.AsSpan().Trim(OkfPathResolver.EdgeWhitespace);
        if (path.IsEmpty)
        {
            return LinkKind.Other;
        }

        if (path[0] == '#')
        {
            return LinkKind.Anchor;
        }

        return OkfPathResolver.Classify(path) switch
        {
            FrontmatterResourceKind.Url => LinkKind.External,
            FrontmatterResourceKind.BundleRelative => LinkKind.Absolute,
            _ => LinkKind.Relative,
        };
    }

    /// <summary>
    /// Resolves an internal link to the concept id it points at, given the id
    /// of the concept the link appears in.
    /// Returns <c>null</c> unless the path resolves lexically to an in-bundle
    /// <c>.md</c> key that can form a concept id (OKF v0.3 §6–§6.1).
    /// Checks the path only. For the actual target kind, use <see cref="Bundle.LinksFrom"/>.
    /// </summary>
    public ConceptId? Resolve(ConceptId source) =>
        ResolvePath(source.ToKey()) is { Kind: PathResolutionKind.Key, Key: { } key } ? ConceptTarget(key) : null;

    internal PathResolution ResolvePath(BundleKey source) =>
        Kind is LinkKind.Absolute or LinkKind.Relative
            ? OkfPathResolver.Resolve(source, Target, PathContext.Link)
            : new(PathResolutionKind.Unresolvable);

    internal static ConceptId? ConceptTarget(BundleKey key)
    {
        if (!key.IsMarkdown)
        {
            return null;
        }

        try
        {
            return ConceptId.FromKey(key);
        }
        catch (ConceptIdException)
        {
            return null;
        }
    }
}

/// <summary>
/// A numbered entry under the <c># Citations</c> heading (Appendix B.1, legacy).
/// </summary>
public sealed record Citation(uint Number, string? Text, string? Target, string Raw);

/// <summary>
/// Dependency-free scanner for markdown links and numbered <c># Citations</c> entries.
/// </summary>
public static class LinkScanner
{
    /// <summary>
    /// Extracts the markdown links of a body, skipping code and raw HTML: inline links
    /// <c>[text](dest)</c> — a destination in angle brackets included — and reference
    /// links <c>[text][label]</c>, <c>[label][]</c> and <c>[label]</c> resolved against the
    /// body's link reference definitions (OKF v0.3 §6.1). Images may be part of a link's
    /// text. A reference link's <see cref="ConceptLink.Target"/> is its definition's destination. A bracket
    /// starting with <c>^</c> is a footnote, never a reference link.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is null.</exception>
    public static IReadOnlyList<ConceptLink> ExtractLinks(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return ExtractLinks(body.AsSpan());
    }

    internal static IReadOnlyList<ConceptLink> ExtractLinks(ReadOnlySpan<char> body)
    {
        var links = new List<LocatedLink>();
        CodeFreeLinePairs(body, links: links);
        return links.ConvertAll(l => l.Link);
    }

    /// <summary>Extracts image destinations for the viewer (OKF v0.3 §3.2).</summary>
    internal static IReadOnlyList<string> ExtractImageTargets(string body)
    {
        var images = new List<string>();
        CodeFreeLinePairs(body, images: images);
        return images;
    }

    /// <summary>
    /// Extracts numbered citation entries from the <c># Citations</c>
    /// section (Appendix B.1, legacy).
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is null.</exception>
    public static IReadOnlyList<Citation> ExtractCitations(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return ExtractCitations(body.AsSpan());
    }

    internal static IReadOnlyList<Citation> ExtractCitations(ReadOnlySpan<char> body)
    {
        var result = new List<Citation>();
        var inSection = false;
        foreach (var line in LfLines.SplitSpans(body))
        {
            var trimmed = body[line.Start..line.ContentEnd].Trim();
            if (trimmed.StartsWith('#'))
            {
                if (inSection)
                {
                    // A new heading ends the citations section.
                    break;
                }

                var title = trimmed[1..].TrimStart('#').Trim();
                inSection = title.Equals("citations", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection || trimmed.Length == 0)
            {
                continue;
            }

            var citation = ParseCitationLine(trimmed.ToString());
            if (citation is not null)
            {
                result.Add(citation);
            }
        }

        return result;
    }

    /// <summary>
    /// Extracts the keys of footnote <b>references</b> in a body — the <c>key</c> in
    /// running text such as <c>claim.[^key]</c> — skipping code blocks, inline code
    /// spans and backslash-escaped brackets, and not counting a footnote <b>definition</b>'s own label
    /// (<c>[^key]: …</c> at the start of a line). Keys are returned once each, in
    /// first-seen order.
    ///
    /// Reuses <see cref="CodeFreeLines"/> so "skip code" has one implementation for
    /// both links and citations. That matters here more than for links: <c>[^a-z]</c>
    /// is a negated character class, ordinary inside a regex or a SQL pattern, and
    /// must never be read as a citation.
    /// </summary>
    internal static IReadOnlyList<string> ExtractFootnoteReferences(ReadOnlySpan<char> body)
    {
        var keys = new List<string>();
        // Membership for the de-duplication; the list keeps first-seen order. A
        // scan of the list here was quadratic in a body's distinct keys (#148).
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in CodeFreeLines(body))
        {
            var scanFrom = 0;
            var definition = FootnoteDefinition.Match(line);
            if (definition.Success)
            {
                // The label of a definition is not a citation; its text may still cite.
                scanFrom = definition.Length;
            }

            foreach (System.Text.RegularExpressions.Match m in FootnoteReference.Matches(line, scanFrom))
            {
                // `\[^x]` is a literal bracket; `\\[^x]` is a literal backslash, then a reference.
                var backslashes = 0;
                while (m.Index - backslashes > 0 && line[m.Index - backslashes - 1] == '\\')
                {
                    backslashes++;
                }

                if (backslashes % 2 == 1)
                {
                    continue;
                }

                var key = m.Groups[1].Value;
                if (seen.Add(key))
                {
                    keys.Add(key);
                }
            }
        }

        return keys;
    }

    /// <summary>
    /// The body's ATX headings (<c>#</c> through <c>######</c>), in order — inside block
    /// quotes and list items too — as their level, their text with any closing <c>#</c>
    /// sequence removed, and that text as it reads: raw HTML, code span delimiters and link
    /// destinations dropped, whitespace collapsed — a code span's content is text a reader
    /// sees. Code is skipped, so a <c># comment</c> in a Python or shell fence is not a
    /// heading. Setext headings (text underlined with <c>===</c>/<c>---</c>) are not
    /// recognized.
    /// </summary>
    internal static IReadOnlyList<(int Level, string Text, string Visible)> ExtractAtxHeadings(ReadOnlySpan<char> body)
    {
        var headings = new List<(int Level, string Text, string Visible)>();
        CodeFreeLinePairs(body, headings: headings);
        return headings;
    }

    /// <summary>Projects headings, fences and optional atomic block ranges from the shared CommonMark pass.</summary>
    internal static MarkdownOutline ExtractOutline(ReadOnlySpan<char> body, bool includeAtomicBlocks = false)
    {
        var headings = new List<OutlineHeading>();
        var fences = new List<OutlineFence>();
        List<OutlineAtomicBlock>? atomicBlocks = includeAtomicBlocks ? [] : null;
        var containerLimitReached = false;
        CodeFreeLinePairs(body, outlineHeadings: headings, outlineFences: fences,
            onContainerLimitReached: () => containerLimitReached = true, atomicBlocks: atomicBlocks);
        return new MarkdownOutline(headings, fences, containerLimitReached: containerLimitReached, atomicBlocks: atomicBlocks);
    }

    /// <summary>Projects headings and prose entries from the CommonMark pass, skipping standalone code and HTML.</summary>
    /// <param name="body">The Markdown source.</param>
    /// <param name="htmlBlankBoundaries">Optional zero-based line indices where a top-level HTML block ends at a blank line or EOF.</param>
    internal static MarkdownOutline ExtractProseOutline(string body, List<int>? htmlBlankBoundaries = null)
    {
        var headings = new List<OutlineHeading>();
        var entries = new List<OutlineEntry>();
        var containerLimitReached = false;
        CodeFreeLinePairs(body, outlineHeadings: headings, outlineEntries: entries, htmlBlankBoundaries: htmlBlankBoundaries,
            onContainerLimitReached: () => containerLimitReached = true);
        return new MarkdownOutline(headings, [], entries, containerLimitReached);
    }

    /// <summary>Removes the continuation indentation contributed by a top-level list marker.</summary>
    internal static string RemoveListIndentation(string text, int indent)
    {
        if (indent == 0 || text.AsSpan().IndexOfAny('\r', '\n') < 0)
        {
            return text;
        }

        var first = TextLines.Next(text, 0);
        var prose = new System.Text.StringBuilder(text.Length);
        prose.Append(text.AsSpan(0, first.TerminatorEnd));
        for (var start = first.TerminatorEnd; start < text.Length;)
        {
            var span = TextLines.Next(text, start);
            var line = text[start..span.TerminatorEnd];
            var cursor = new LineCursor(0, 0, 0);
            cursor.Consume(line, indent).AppendRemainder(line, prose);
            start = span.TerminatorEnd;
        }

        return prose.ToString();
    }

    /// <summary>
    /// Parses an ATX heading: up to three spaces, one to six <c>#</c>, then the end of the
    /// line or a space or tab and the text, less any closing run of <c>#</c> that follows
    /// whitespace. Hand-written rather than a regex, which is what it replaced: a lazy
    /// <c>(.*?)</c> before an optional closing sequence retried that sequence at every
    /// character, so one long line of spaces took tens of seconds.
    /// </summary>
    private static (int Level, int Start, int Length)? AtxHeadingContent(string line)
    {
        var hashes = RunLength(line, 0, '#');
        var rest = hashes;
        if (hashes is < 1 or > 6 || (rest < line.Length && line[rest] is not (' ' or '\t')))
        {
            return null;
        }

        var start = rest;
        var stop = line.Length;
        while (start < stop && line[start] is ' ' or '\t')
        {
            start++;
        }

        while (stop > start && line[stop - 1] is ' ' or '\t')
        {
            stop--;
        }

        var end = stop;
        while (end > start && line[end - 1] == '#')
        {
            end--;
        }

        if (end == start)
        {
            stop = start;
        }
        else if (end < stop && line[end - 1] is ' ' or '\t')
        {
            stop = end;
            while (stop > start && line[stop - 1] is ' ' or '\t')
            {
                stop--;
            }
        }

        return (hashes, start, stop - start);
    }

    /// <summary>
    /// Extracts the entries of an <c>index.md</c> body (§8): each list item whose
    /// content begins with an inline link, paired with the description text that
    /// follows the link (a leading <c>-</c>, <c>–</c>, <c>—</c> or <c>:</c> separator
    /// and surrounding whitespace removed; empty when there is none). Fenced code is
    /// skipped, and a list item that does not start with a link is not an entry.
    ///
    /// Structure — the bullet and the link — is read from the code-blanked line, so a
    /// link written inside an inline code span is never mistaken for an entry. The
    /// description is read from the paragraph as written, so an inline code span in it
    /// (<c>— `runtime: python`</c>) counts as the visible text it is.
    /// </summary>
    internal static IReadOnlyList<(ConceptLink Link, string Description)> ExtractIndexEntries(string body)
    {
        var entries = new List<(ConceptLink, string)>();
        foreach (var (link, text, _, _) in ExtractIndexListItems(body))
        {
            if (link is not null)
            {
                entries.Add((link, text));
            }
        }

        return entries;
    }

    /// <summary>
    /// Every non-empty list item of an <c>index.md</c> body, in order. An item that
    /// begins with an inline link carries that link and the description after it, as
    /// <see cref="ExtractIndexEntries"/> returns them; any other item carries a
    /// <c>null</c> link and its first line's text as written, and says whether a link
    /// appears anywhere in it — a bold link, a link after an icon, a link on a
    /// continuation line. Thematic breaks (<c>* * *</c>, <c>- - -</c>) are not items, and
    /// code is skipped. Each item carries its one-based starting line.
    /// </summary>
    internal static IReadOnlyList<(ConceptLink? Link, string Text, bool ContainsLink, int Line)> ExtractIndexListItems(
        string body, List<OutlineHeading>? headings = null)
    {
        var items = new List<(ConceptLink?, string, bool, int)>();
        var located = new List<LocatedLink>();
        var lines = CodeFreeLinePairs(body, links: located, outlineHeadings: headings);

        // Links come from the paragraph pass, so one whose text or destination wraps is
        // found on the line it starts on. Each line's links, by where they start.
        var startingOn = located.ToLookup(l => l.Line);
        for (var n = 0; n < lines.Count; n++)
        {
            var (raw, blanked) = lines[n];
            if (BulletContentStart(raw, blanked) is not { } i)
            {
                continue;
            }

            var first = raw[i] == '[' ? startingOn[n].FirstOrDefault(l => l.Column == i) : null;
            var start = n;
            if (first is null)
            {
                var containsLink = startingOn[n].Any(l => l.Column >= i);
                while (n + 1 < lines.Count && IsParagraphContinuation(lines[n + 1]))
                {
                    n++;
                    containsLink |= startingOn[n].Any();
                }

                items.Add((null, lines[start].Raw[i..].Trim(), containsLink, start + 1));
                continue;
            }

            var link = first.Link;
            n = first.EndLine;
            var description = new StringBuilder(WithoutDescriptionSeparator(lines[n].Raw[first.EndColumn..]));

            // A list item's paragraph continues onto the following lines, indented or
            // not, until a blank line or the start of another block — so a description
            // wrapped there is still the entry's.
            while (n + 1 < lines.Count && IsParagraphContinuation(lines[n + 1]))
            {
                // OKF v0.3 §8 descriptions can wrap. Keep a final literal backslash
                // and drop a Markdown hard-break marker only before a continuation.
                var previous = lines[n].Raw.AsSpan();
                if (description.Length > 0 && (previous.Length - previous.TrimEnd('\\').Length) % 2 == 1)
                {
                    description.Length--;
                    while (description.Length > 0 && char.IsWhiteSpace(description[^1]))
                    {
                        description.Length--;
                    }
                }

                n++;
                var continuation = lines[n].Raw;
                if (description.Length == 0)
                {
                    description.Append(WithoutDescriptionSeparator(continuation));
                }
                else
                {
                    description.Append(' ').Append(continuation.Trim());
                }
            }

            items.Add((link, description.ToString(), true, start + 1));
        }

        return items;
    }

    private static string WithoutDescriptionSeparator(string text) =>
        text.Trim().TrimStart('-', '–', '—', ':').TrimStart();

    /// <summary>A link and where it stands: the line and column of its <c>[</c> and of the offset just past it.</summary>
    private sealed record LocatedLink(int Line, int Column, int EndLine, int EndColumn, ConceptLink Link);

    /// <summary>
    /// The offset of a bullet list item's content when the line opens one (<c>*</c>,
    /// <c>-</c> or <c>+</c>, then a space or tab), or <c>null</c> for any other line,
    /// a thematic break, or an item with no content. Whitespace is read on the raw line:
    /// blanking turns an inline code span into spaces, so <c>`code` - text</c> would
    /// otherwise read as a bullet, and <c>* `x` [a](b)</c> as an item opening with a link.
    /// </summary>
    private static int? BulletContentStart(string raw, string blanked)
    {
        var i = 0;
        while (i < raw.Length && raw[i] is ' ' or '\t')
        {
            i++;
        }

        if (i + 1 >= raw.Length || blanked[i] is not ('*' or '-' or '+') || raw[i + 1] is not (' ' or '\t'))
        {
            return null;
        }

        if (ThematicBreak.IsMatch(blanked))
        {
            return null;
        }

        i += 2;
        while (i < raw.Length && raw[i] is ' ' or '\t')
        {
            i++;
        }

        return i < raw.Length ? i : null;
    }

    /// <summary>
    /// Whether a line continues the paragraph above it. Code lines reach here as the empty
    /// placeholders <see cref="CodeFreeLinePairs"/> leaves in their place, so a fence or
    /// indented code block ends a paragraph just as a blank line does; a block quote, list
    /// item, heading or thematic break starts a block of its own.
    /// </summary>
    private static bool IsParagraphContinuation((string Raw, string Blanked) line)
    {
        var content = line.Raw.TrimStart(' ', '\t');
        return content.Length != 0
            && content[0] != '>'
            && ListItemContentColumn(0, content) is null
            && AtxHeadingContent(content) is null
            && !ThematicBreak.IsMatch(content)
            && OpensFence(content) is null;
    }

    // A CommonMark thematic break: three or more of the same `*`, `-` or `_`, optionally
    // separated by spaces or tabs, after at most three spaces of indentation.
    private static readonly System.Text.RegularExpressions.Regex ThematicBreak =
        new(@"^ {0,3}([*\-_])(?:[ \t]*\1){2,}[ \t]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // A footnote reference: `[^key]`. GFM footnote labels may not contain whitespace
    // or brackets; this is deliberately that permissive rather than [A-Za-z0-9_-]+,
    // so a key the renderer accepts is never silently skipped here.
    private static readonly System.Text.RegularExpressions.Regex FootnoteReference =
        new(@"\[\^([^\]\s\[]+)\]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // A footnote definition label at line start, allowing CommonMark's up-to-three
    // spaces of indentation: `[^key]:`.
    private static readonly System.Text.RegularExpressions.Regex FootnoteDefinition =
        new(@"^ {0,3}\[\^[^\]\s\[]+\]:", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Returns the body's lines with fenced code blocks removed and inline
    /// code spans blanked out.
    /// </summary>
    private static List<string> CodeFreeLines(ReadOnlySpan<char> body) =>
        CodeFreeLinePairs(body).ConvertAll(pair => pair.Blanked);

    /// <summary>
    /// The one implementation of "skip code": every line of the body, paired as it was
    /// written (<c>Raw</c>) and with its inline code spans blanked to spaces
    /// (<c>Blanked</c>) — except a line of a code block, which becomes an empty pair, so
    /// line adjacency survives and code still separates what comes before it from what
    /// comes after. Blanking replaces one character with one space, so both strings have
    /// the same length and every offset means the same position in each — which lets a
    /// caller find structure on <c>Blanked</c> (so nothing inside code is mistaken for a
    /// link) and still read visible text from <c>Raw</c>.
    ///
    /// Blocks are recognized as CommonMark defines them, in one line-by-line pass that
    /// follows its block-parsing strategy (§5): each line first matches the open
    /// containers — a block quote by its <c>&gt;</c>, a list item by indentation reaching
    /// its content column — then may open new ones, and what is left is read as a leaf
    /// block, with indentation measured from the innermost container's content:
    /// <list type="bullet">
    /// <item>Columns count tabs to the next multiple of four from the start of the line, and
    /// a container that needs only part of a tab leaves the rest as indentation (§2.2).</item>
    /// <item>A container that a line does not match closes, and every block inside it
    /// with it — unless the line is lazy continuation text of an open paragraph. A list
    /// item that began with a blank line ends at the next one (§5.2). An item may
    /// interrupt a paragraph only with content and, when ordered, from 1.</item>
    /// <item>A fence opens on three or more backticks or tildes, and closes only on a run
    /// of the same character at least as long, indented at most three columns, with
    /// nothing after it but whitespace.</item>
    /// <item>A line indented four or more columns while no paragraph is open is indented
    /// code; inside an open paragraph it is continuation text.</item>
    /// <item>An HTML block (§4.6) is raw HTML: a comment, <c>&lt;script&gt;</c>,
    /// <c>&lt;pre&gt;</c>, <c>&lt;style&gt;</c> or <c>&lt;textarea&gt;</c>, a processing
    /// instruction, a declaration or CDATA runs to the line holding its end marker; a
    /// block-level tag, or a complete tag alone on its line — any closing tag included —
    /// runs to the next blank line (and the latter cannot interrupt a paragraph).</item>
    /// <item>A setext underline ends the paragraph it underlines; link reference
    /// definitions at a paragraph's start (§4.7) are not text.</item>
    /// <item>Inline code spans and raw inline HTML are blanked by <see cref="InlineLinks"/>
    /// over a whole paragraph or heading at once, in the pass that finds its links, so
    /// either may cross a line ending but never a block boundary, and neither starts
    /// inside a link's destination.</item>
    /// </list>
    /// Code, HTML block and definition text is blanked; code and HTML block lines become
    /// empty pairs. Checked against commonmark.js 0.31.2 on 300 000 random bodies built
    /// from these constructs, with no difference in which footnote references are visible.
    /// Nesting is capped at <see cref="MaxNesting"/>.
    ///
    /// When <paramref name="definitions"/> is given, every link reference definition the
    /// pass blanks is recorded in it — normalized label to destination, the first
    /// definition of a label winning. Links are added to <paramref name="links"/> in
    /// document order, and image targets are added to <paramref name="images"/>.
    /// The conventional-heading validator uses
    /// <paramref name="headings"/> for its ATX-only projection. The outline records both
    /// heading forms and fenced code blocks as they are found by this pass.
    /// </summary>
    private static List<(string Raw, string Blanked)> CodeFreeLinePairs(
        ReadOnlySpan<char> body,
        Dictionary<string, string>? definitions = null,
        List<LocatedLink>? links = null,
        List<(int Level, string Text, string Visible)>? headings = null,
        List<OutlineHeading>? outlineHeadings = null,
        List<OutlineFence>? outlineFences = null,
        List<OutlineEntry>? outlineEntries = null,
        List<int>? htmlBlankBoundaries = null,
        List<string>? images = null,
        Action? onContainerLimitReached = null,
        List<OutlineAtomicBlock>? atomicBlocks = null)
    {
        var result = new List<(string, string)>();
        var containers = new List<BlockContainer>();
        var opened = new List<BlockContainer>();
        definitions ??= new Dictionary<string, string>(StringComparer.Ordinal);

        // Open leaf blocks, each with the number of containers open when it began: it
        // ends as soon as one of them closes.
        (char Char, int Length)? fence = null;
        (int Kind, int Depth)? html = null;
        (int Line, int Depth, int Indent, string Info, StringBuilder Content)? outlineFence = null;
        var imageHtml = images is null ? null : new StringBuilder();
        OutlineAtomicBlock? atomicBlock = null;

        void RecordAtomicLine(AtomicBlockKind kind)
        {
            if (atomicBlocks is not null)
            {
                var line = result.Count + 1;
                atomicBlock = new OutlineAtomicBlock(atomicBlock?.FirstLine ?? line, line, kind);
            }
        }

        void EndAtomicBlock()
        {
            if (atomicBlock is { } block)
            {
                atomicBlocks!.Add(block);
                atomicBlock = null;
            }
        }

        void EndFence()
        {
            if (outlineFence is { } block)
            {
                outlineFences!.Add(new OutlineFence(block.Info, block.Content.ToString(), block.Depth, block.Line));
                outlineFence = null;
            }

            fence = null;
        }

        void EndImageHtml()
        {
            if (imageHtml is not { Length: > 0 })
            {
                return;
            }

            var raw = imageHtml.ToString();
            imageHtml.Clear();
            var scanner = new InlineHtml(raw);
            for (var start = raw.IndexOf('<'); start >= 0; start = raw.IndexOf('<', start + 1))
            {
                var end = scanner.TokenEnd(start, captureImage: true, out var src);
                if (end > start)
                {
                    if (src is { } source)
                    {
                        images!.Add(raw[source]);
                    }

                    start = end - 1;
                }
            }
        }

        // The open paragraph's lines, as result indices and the offset its text starts at
        // past the container markers.
        var paragraph = new List<(int Index, int Offset)>();
        var paragraphDepth = 0;
        (int Line, int Start, int Indent)? rootItem = null;

        // CommonMark ignores a leading BOM. Keep projected source offsets relative to the
        // original body so callers can take slices with the original line endings.
        var sourceOffset = body.StartsWith('\uFEFF') ? 1 : 0;
        body = body[sourceOffset..];
        var spans = TextLines.SplitSpans(body);

        void EndRootItem(int end)
        {
            if (rootItem is { } item)
            {
                outlineEntries!.Add(new OutlineEntry(item.Line, item.Start, sourceOffset + end, item.Indent));
                rootItem = null;
            }
        }

        // Every run of inline content — a paragraph or a heading — with the length of the
        // link reference definitions it opens with, read once the whole body is: a reference
        // link may use a definition that comes after it, and whether it forms decides what
        // after its `]` is a span or a tag.
        var inline = new List<((int Index, int Offset)[] Lines, int DefinitionsEnd, HeadingBlock? Heading)>();

        void EndParagraph(HeadingBlock? heading = null)
        {
            if (paragraph.Count == 0)
            {
                return;
            }

            // Link reference definitions at the start of a paragraph are not rendered
            // (§4.7), so they are blanked whole; inline parsing sees only what follows.
            var joined = string.Join('\n', paragraph.Select(p => result[p.Index].Item1[p.Offset..]));
            var definitionsEnd = LinkReferenceDefinitionsEnd(joined, definitions);
            if (outlineHeadings is null || heading is not null || links is not null)
            {
                inline.Add(([.. paragraph], definitionsEnd, heading));
            }
            else if (outlineEntries is not null && paragraphDepth == 0 && definitionsEnd < joined.Length)
            {
                // Definition lines at the start of this paragraph have already been
                // identified. Translate the joined LF offset to the original source.
                var remaining = definitionsEnd;
                foreach (var (index, offset) in paragraph)
                {
                    var span = spans[index];
                    var length = span.ContentEnd - span.Start - offset;
                    if (remaining <= length)
                    {
                        outlineEntries.Add(new OutlineEntry(index + 1,
                            sourceOffset + span.Start + offset + remaining,
                            sourceOffset + spans[paragraph[^1].Index].ContentEnd));
                        break;
                    }

                    remaining -= length + 1;
                }
            }

            paragraph.Clear();
        }

        // A setext underline heads a paragraph only if text remains once its link reference
        // definitions are taken out; under definitions alone it is continuation text. Only a
        // paragraph opening on `[` can be all definitions, so others are not re-read.
        bool ParagraphHoldsOnlyDefinitions()
        {
            var (firstIndex, firstOffset) = paragraph[0];
            var first = result[firstIndex].Item1;
            var start = firstOffset;
            while (start < first.Length && first[start] is ' ' or '\t')
            {
                start++;
            }

            if (start >= first.Length || first[start] != '[')
            {
                return false;
            }

            var joined = string.Join('\n', paragraph.Select(p => result[p.Index].Item1[p.Offset..]));
            return LinkReferenceDefinitionsEnd(joined, null) >= joined.Length;
        }

        foreach (var span in spans)
        {
            var line = body[span.Start..span.ContentEnd].ToString().Replace('\0', '\uFFFD');
            var lastText = line.Length - 1;
            while (lastText >= 0 && line[lastText] is ' ' or '\t')
            {
                lastText--;
            }

            (int Star, int Dash, int Underscore)? thematicFacts = null;

            // 1. Match the open containers. At most MaxNesting of them, each reading a
            // bounded stretch of the line, so every line costs time linear in its length.
            var cursor = new LineCursor(0, 0, 0);
            var matched = 0;
            for (; matched < containers.Count; matched++)
            {
                var container = containers[matched];
                var (indent, content, contentColumn) = cursor.Indentation(line, 4);
                if (container.Quote)
                {
                    if (indent > 3 || content > lastText || line[content] != '>')
                    {
                        break;
                    }

                    cursor = LineCursor.AfterQuoteMarker(line, content, contentColumn);
                }
                else if (cursor.Offset > lastText)
                {
                    // A blank line keeps a list item open — unless the item has had no
                    // content yet, which a blank line ends (§5.2).
                    if (container.Empty)
                    {
                        break;
                    }

                    cursor = cursor with { Offset = line.Length };
                }
                else
                {
                    if (cursor.Indentation(line, container.Column).Columns < container.Column)
                    {
                        break;
                    }

                    cursor = cursor.Consume(line, container.Column);
                    containers[matched] = container with { Empty = false };
                }
            }

            var allMatched = matched == containers.Count;

            // 2. Inside a fence or an HTML block whose containers all continue.
            if (allMatched && fence is { } open)
            {
                RecordAtomicLine(AtomicBlockKind.FencedCode);
                var (indent, start, _) = cursor.Indentation(line, 4);
                var run = RunLength(line, start, open.Char);
                if (start <= lastText && indent <= 3 && run >= open.Length && start + run > lastText)
                {
                    EndFence();
                    EndAtomicBlock();
                }
                else if (outlineFence is { } fenced)
                {
                    var content = cursor.Consume(line, Math.Min(indent, fenced.Indent));
                    content.AppendRemainder(line, fenced.Content);
                    fenced.Content.Append('\n');
                }

                result.Add((string.Empty, string.Empty));
                continue;
            }

            if (allMatched && html is { } block)
            {
                if (block.Kind >= 6 && cursor.Offset > lastText)
                {
                    if (block.Depth == 0)
                    {
                        htmlBlankBoundaries?.Add(result.Count);
                    }

                    EndImageHtml();
                    EndAtomicBlock();
                    html = null;
                    result.Add((line, line));
                    continue;
                }

                RecordAtomicLine(AtomicBlockKind.Html);
                if (block.Kind <= 5 && EndsHtmlBlock(block.Kind, line.AsSpan(cursor.Offset)))
                {
                    html = null;
                    EndAtomicBlock();
                }

                if (block.Kind >= 6)
                {
                    imageHtml?.Append(line.AsSpan(cursor.Offset)).Append('\n');
                }

                result.Add((string.Empty, string.Empty));
                continue;
            }

            // 3. Open new containers.
            opened.Clear();
            var inner = cursor;
            (int Offset, int Indent)? rootItemContent = null;
            while (true)
            {
                var atContainerLimit = matched + opened.Count == MaxNesting;
                if (atContainerLimit && onContainerLimitReached is null)
                {
                    break;
                }

                var (indent, start, startColumn) = inner.Indentation(line, 4);
                if (indent > 3 || start > lastText)
                {
                    break;
                }

                if (line[start] == '>')
                {
                    if (atContainerLimit)
                    {
                        onContainerLimitReached?.Invoke();
                        break;
                    }

                    opened.Add(new BlockContainer(true, 0, false));
                    inner = LineCursor.AfterQuoteMarker(line, start, startColumn);
                    continue;
                }

                // The viewer's §4.2 footnotes use a four-column continuation.
                // Reuse the block container so images in notes get the same code,
                // reference definition and HTML handling as the surrounding body.
                if (images is not null && line.AsSpan(start).StartsWith("[^", StringComparison.Ordinal)
                    && FootnoteDefinition.Match(line[start..]) is { Success: true } note)
                {
                    if (atContainerLimit)
                    {
                        onContainerLimitReached?.Invoke();
                        break;
                    }

                    var content = start + note.Length;
                    while (content < line.Length && line[content] is ' ' or '\t')
                    {
                        content++;
                    }

                    var column = startColumn + content - start;
                    opened.Add(new BlockContainer(false, 4, false));
                    inner = new LineCursor(content, column, column);
                    continue;
                }

                if (IsThematicBreakAt(line, start, lastText, ref thematicFacts)
                    || ListItemAt(line, start, startColumn, lastText) is not { } item)
                {
                    break;
                }

                // A list item may interrupt a paragraph only if it has content and, when
                // ordered, starts at 1 (§5.2); otherwise this line continues the paragraph.
                // The paragraph is what this line would continue only when every container
                // around it matched — as commonmark.js decides it — so a line that left a
                // quote is free to start any list.
                if (allMatched && paragraph.Count > 0 && opened.Count == 0 && (item.Empty || item.OrderedNotOne))
                {
                    break;
                }

                if (atContainerLimit)
                {
                    onContainerLimitReached?.Invoke();
                    break;
                }

                if (outlineEntries is not null && matched == 0 && opened.Count == 0)
                {
                    rootItemContent = (item.Content.Offset, item.ContentColumn);
                }

                opened.Add(new BlockContainer(false, item.ContentColumn - inner.Column, item.Empty));
                inner = item.Content;
            }

            var (leafIndent, leafStart, _) = inner.Indentation(line, 4);
            var leaf = line[leafStart..];
            var leafBlank = leafStart > lastText;

            // 4. Close what this line did not continue — unless it is lazy continuation.
            if (!allMatched)
            {
                if (opened.Count == 0 && paragraph.Count > 0 && !leafBlank
                    && (leafIndent > 3 || !StartsLeafBlock(leaf)))
                {
                    paragraph.Add((result.Count, inner.Offset));
                    result.Add((line, line));
                    continue;
                }

                containers.RemoveRange(matched, containers.Count - matched);
                if (matched == 0)
                {
                    EndRootItem(span.Start);
                }

                EndFence();
                EndAtomicBlock();
                EndImageHtml();
                html = null;
                if (paragraphDepth > matched)
                {
                    EndParagraph();
                }
            }

            if (opened.Count > 0)
            {
                EndParagraph();
                EndAtomicBlock();
                containers.AddRange(opened);
                if (rootItemContent is { } content)
                {
                    rootItem = (result.Count + 1, sourceOffset + span.Start + content.Offset, content.Indent);
                }
            }

            var paragraphOpen = paragraph.Count > 0;

            // 5. The leaf block.
            if (leafBlank)
            {
                EndParagraph();
                result.Add((line, line));
                continue;
            }

            if (leafIndent < 4 || paragraphOpen)
            {
                EndAtomicBlock();
            }

            if (leafIndent >= 4)
            {
                if (!paragraphOpen)
                {
                    // A later indented line extends the range over its pending blank lines.
                    RecordAtomicLine(AtomicBlockKind.IndentedCode);
                    result.Add((string.Empty, string.Empty));
                    continue;
                }
            }
            else if (OpensFence(leaf) is { } fenceOpen)
            {
                EndParagraph();
                fence = fenceOpen;
                RecordAtomicLine(AtomicBlockKind.FencedCode);
                if (outlineFences is not null)
                {
                    var info = MarkdownHeadingText.Unescape(leaf[fenceOpen.Length..].Trim());
                    outlineFence = (result.Count + 1, containers.Count, leafIndent, info, new());
                }

                result.Add((string.Empty, string.Empty));
                continue;
            }
            else if (HtmlBlockStart(leaf, paragraphOpen) is var kind and > 0)
            {
                EndParagraph();
                html = kind <= 5 && EndsHtmlBlock(kind, leaf) ? null : (kind, containers.Count);
                RecordAtomicLine(AtomicBlockKind.Html);
                if (html is null)
                {
                    EndAtomicBlock();
                }
                if (kind >= 6)
                {
                    imageHtml?.Append(leaf).Append('\n');
                }

                result.Add((string.Empty, string.Empty));
                continue;
            }
            else if (paragraphOpen && IsSetextUnderline(leaf) && !ParagraphHoldsOnlyDefinitions())
            {
                // The paragraph above becomes a heading, and ends here.
                EndParagraph(new HeadingBlock(leaf[0] == '=' ? 1 : 2, false, paragraphDepth, 0, 0));
                result.Add((line, line));
                continue;
            }
            else if (AtxHeadingContent(leaf) is { } atx)
            {
                EndParagraph();
                inline.Add(([(result.Count, inner.Offset)], 0,
                    new HeadingBlock(atx.Level, true, containers.Count, leafStart - inner.Offset + atx.Start, atx.Length)));
                result.Add((line, line));
                continue;
            }
            else if (ThematicBreak.IsMatch(leaf))
            {
                EndParagraph();
                result.Add((line, line));
                continue;
            }

            if (paragraph.Count == 0)
            {
                paragraphDepth = containers.Count;
            }

            paragraph.Add((result.Count, inner.Offset));
            result.Add((line, line));
        }

        if (html is { Kind: >= 6, Depth: 0 })
        {
            htmlBlankBoundaries?.Add(result.Count);
        }

        EndParagraph();
        EndFence();
        EndAtomicBlock();
        EndRootItem(body.Length);
        EndImageHtml();

        foreach (var (lines, definitionsEnd, heading) in inline)
        {
            var joined = string.Join('\n', lines.Select(p => result[p.Index].Item1[p.Offset..]));
            if (outlineHeadings is not null && heading is { } block)
            {
                var text = block.IsAtx ? joined.Substring(block.Start, block.Length) : joined[definitionsEnd..].Trim();
                var projection = new MarkdownHeadingText(text);
                new InlineLinks(text, definitions, projection).Scan(images: null);
                outlineHeadings.Add(new OutlineHeading(block.Level, block.IsAtx, block.Depth, projection.GetText(), lines[0].Index + 1)
                {
                    SourceText = outlineEntries is null && atomicBlocks is null ? string.Empty : text,
                });
                if (links is null)
                {
                    continue;
                }
            }

            var hidden = joined.ToCharArray(0, definitionsEnd);
            Blank(hidden, 0, definitionsEnd);
            var scan = new InlineLinks(joined[definitionsEnd..], definitions);
            var found = scan.Scan(images);
            if (links is not null && found.Count > 0)
            {
                var lineStarts = new int[lines.Length];
                for (var k = 1; k < lines.Length; k++)
                {
                    lineStarts[k] = lineStarts[k - 1] + result[lines[k - 1].Index].Item1.Length - lines[k - 1].Offset + 1;
                }

                (int Line, int Column) Locate(int offset)
                {
                    var k = Array.BinarySearch(lineStarts, offset + definitionsEnd);
                    k = k < 0 ? ~k - 1 : k;
                    return (lines[k].Index, lines[k].Offset + offset + definitionsEnd - lineStarts[k]);
                }

                foreach (var (start, end, link) in found)
                {
                    var (line, column) = Locate(start);
                    var (endLine, endColumn) = Locate(end);
                    links.Add(new LocatedLink(line, column, endLine, endColumn, link));
                }
            }

            var blanked = string.Concat(new string(hidden), scan.Blanked).Split('\n');
            for (var k = 0; k < lines.Length; k++)
            {
                var (index, offset) = lines[k];
                var raw = result[index].Item1;
                result[index] = (raw, string.Concat(raw.AsSpan(0, offset), blanked[k]));
            }

            if (heading is { IsAtx: true } atx && headings is not null)
            {
                // A heading as it reads: blanked, but with what its code spans show put back.
                var visible = scan.Blanked.ToCharArray();
                foreach (var (from, to) in scan.CodeSpanContents)
                {
                    joined.CopyTo(from, visible, from, to - from);
                }

                var headingText = joined.Substring(atx.Start, atx.Length);
                var display = new string(visible, atx.Start, atx.Length);
                headings.Add((atx.Level, headingText, string.Join(' ', display.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))));
            }
        }

        return result;
    }

    private readonly record struct HeadingBlock(int Level, bool IsAtx, int Depth, int Start, int Length);

    /// <summary>
    /// The offset just past the link reference definitions a paragraph's text starts with
    /// (CommonMark §4.7), or 0. Each is <c>[label]:</c>, a destination — <c>&lt;…&gt;</c>, or
    /// non-space characters with balanced parentheses — and an optional title in
    /// <c>"…"</c>, <c>'…'</c> or <c>(…)</c> separated from it by whitespace, each part
    /// allowed to start on the next line, and nothing after but whitespace. A
    /// <c>[^label]:</c> line is a footnote definition (GFM), whose text is rendered, so it
    /// is not one. Linear: a successful definition consumes what it scans, and the first
    /// failure ends the search.
    /// </summary>
    private static int LinkReferenceDefinitionsEnd(string text, Dictionary<string, string>? definitions)
    {
        var pos = 0;
        while (LinkReferenceDefinitionEnd(text, pos, out var label, out var destination) is var end and > 0)
        {
            if (definitions is not null)
            {
                definitions.TryAdd(NormalizeLinkLabel(label), destination);
            }

            pos = end;
        }

        return pos;
    }

    /// <summary>
    /// A link label as CommonMark matches it (§4.7): surrounding whitespace removed, runs of
    /// spaces, tabs and line endings collapsed to one space, and case folded — the way
    /// commonmark.js folds it, lower-casing then upper-casing.
    /// </summary>
    private static string NormalizeLinkLabel(string label)
    {
        var sb = new StringBuilder(label.Length);
        var space = false;
        foreach (var c in label.AsSpan().Trim())
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                space = true;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(c);
        }

        return sb.ToString().ToLowerInvariant().ToUpperInvariant();
    }

    private static int LinkReferenceDefinitionEnd(string s, int pos, out string label, out string destination)
    {
        label = string.Empty;
        destination = string.Empty;
        // A paragraph's lines lose their leading whitespace (§4.8), so any spaces and tabs may
        // come first — the rest of a tab after `>`, a continuation line's indentation. The
        // paragraph's first line is never indented code: the block pass has ruled that out.
        var i = pos;
        while (i < s.Length && s[i] is ' ' or '\t')
        {
            i++;
        }

        if (i + 1 >= s.Length || s[i] != '[' || s[i + 1] == '^')
        {
            return -1;
        }

        // The label: no unescaped brackets, at most 999 characters, not all whitespace.
        var j = i + 1;
        var hasText = false;
        while (j < s.Length && s[j] != ']')
        {
            if (s[j] == '[' || j - i > 999)
            {
                return -1;
            }

            hasText |= !char.IsWhiteSpace(s[j]);
            j += s[j] == '\\' && j + 1 < s.Length ? 2 : 1;
        }

        if (j + 1 >= s.Length || !hasText || s[j + 1] != ':')
        {
            return -1;
        }

        var labelText = s[(i + 1)..j];
        var dest = SkipSpaceAndOneLineEnding(s, j + 2);
        if (dest >= s.Length)
        {
            return -1;
        }

        int destEnd;
        if (s[dest] == '<')
        {
            var k = dest + 1;
            while (k < s.Length && s[k] is not ('>' or '<' or '\n'))
            {
                k += s[k] == '\\' && k + 1 < s.Length && s[k + 1] != '\n' ? 2 : 1;
            }

            if (k >= s.Length || s[k] != '>')
            {
                return -1;
            }

            destEnd = k + 1;
            destination = DecodeDestination(s[(dest + 1)..k]);
        }
        else
        {
            var k = dest;
            var depth = 0;
            while (k < s.Length && s[k] > ' ')
            {
                if (s[k] == '\\' && k + 1 < s.Length && IsAsciiPunctuation(s[k + 1]))
                {
                    k += 2;
                    continue;
                }

                if (s[k] == '(')
                {
                    depth++;
                }
                else if (s[k] == ')' && --depth < 0)
                {
                    return -1;
                }

                k++;
            }

            if (k == dest || depth != 0)
            {
                return -1;
            }

            destEnd = k;
            destination = DecodeDestination(s[dest..k]);
        }

        // A title, when one parses and ends its line; otherwise the destination must.
        label = labelText;
        var title = SkipSpaceAndOneLineEnding(s, destEnd);
        if (title > destEnd && title < s.Length && s[title] is '"' or '\'' or '(')
        {
            var close = s[title] == '(' ? ')' : s[title];
            var k = title + 1;
            while (k < s.Length && s[k] != close && !(close == ')' && s[k] == '('))
            {
                k += s[k] == '\\' && k + 1 < s.Length ? 2 : 1;
            }

            if (k < s.Length && s[k] == close && EndOfSpacedRest(s, k + 1) is var titleEnd and >= 0)
            {
                return titleEnd;
            }
        }

        return EndOfSpacedRest(s, destEnd);
    }

    private static int SkipSpaceAndOneLineEnding(string s, int i)
    {
        while (i < s.Length && s[i] is ' ' or '\t')
        {
            i++;
        }

        if (i < s.Length && s[i] == '\n')
        {
            i++;
            while (i < s.Length && s[i] is ' ' or '\t')
            {
                i++;
            }
        }

        return i;
    }

    /// <summary>
    /// The offset past the end of the line (its <c>\n</c> included) when only spaces remain
    /// on it from <paramref name="i"/>, or <c>-1</c>. §4.7 says "No further character may
    /// occur"; commonmark.js, the reference implementation, tolerates trailing spaces and
    /// not tabs, and this follows it.
    /// </summary>
    private static int EndOfSpacedRest(string s, int i)
    {
        while (i < s.Length && s[i] == ' ')
        {
            i++;
        }

        return i >= s.Length ? s.Length : s[i] == '\n' ? i + 1 : -1;
    }

    /// <summary>
    /// How deeply block quotes and list items may nest before further markers are read as
    /// text. Each line is matched against every open container, so without a bound a
    /// hostile body — thousands of nested markers, then thousands of lines — is quadratic.
    /// CommonMark sets no limit; 100 is markdown-it's default nesting limit, far beyond
    /// any bundle a person writes.
    /// </summary>
    private const int MaxNesting = 100;

    /// <summary>
    /// An open block quote (<see cref="Quote"/>) or list item, whose content starts
    /// <see cref="Column"/> columns past its parent's; <see cref="Empty"/> while a list
    /// item has had no content, since a blank line then ends it.
    /// </summary>
    private readonly record struct BlockContainer(bool Quote, int Column, bool Empty);

    /// <summary>
    /// A position in a line, in columns as CommonMark counts them — a tab advancing to the
    /// next multiple of four from the start of the line (§2.2). <see cref="Offset"/> is the
    /// next character to read, which starts at <see cref="OffsetColumn"/>; when a container
    /// consumed only part of a tab, <see cref="Column"/> lies inside that tab and the rest
    /// of it still counts as indentation.
    /// </summary>
    private readonly record struct LineCursor(int Offset, int OffsetColumn, int Column)
    {
        private static int ColumnAfter(char c, int column) => c == '\t' ? column + 4 - (column % 4) : column + 1;

        /// <summary>
        /// The indentation from here in columns, the offset of the first character past it
        /// and that character's column — stopping once <paramref name="cap"/> columns are
        /// counted, since callers only compare against a small bound.
        /// </summary>
        public (int Columns, int ContentOffset, int ContentColumn) Indentation(string line, int cap)
        {
            var column = OffsetColumn;
            var i = Offset;
            while (i < line.Length && line[i] is ' ' or '\t' && column - Column < cap)
            {
                column = ColumnAfter(line[i], column);
                i++;
            }

            return (Math.Max(0, column - Column), i, column);
        }

        /// <summary>This cursor moved on by <paramref name="columns"/> columns of whitespace, splitting a tab if it must.</summary>
        public LineCursor Consume(string line, int columns)
        {
            var target = Column + columns;
            var column = OffsetColumn;
            var i = Offset;
            while (i < line.Length && line[i] is ' ' or '\t' && column < target)
            {
                var next = ColumnAfter(line[i], column);
                if (next > target)
                {
                    return new LineCursor(i, column, target);
                }

                column = next;
                i++;
            }

            return new LineCursor(i, column, Math.Max(column, target));
        }

        /// <summary>Append the literal suffix, completing a partially consumed tab with spaces.</summary>
        public void AppendRemainder(string line, System.Text.StringBuilder builder)
        {
            var offset = Offset;
            if (Column > OffsetColumn && offset < line.Length && line[offset] == '\t')
            {
                builder.Append(' ', ColumnAfter('\t', OffsetColumn) - Column);
                offset++;
            }

            builder.Append(line.AsSpan(offset));
        }

        /// <summary>The cursor past a block quote marker at <paramref name="marker"/> and the one optional space after it — one column of a tab.</summary>
        public static LineCursor AfterQuoteMarker(string line, int marker, int markerColumn)
        {
            var after = new LineCursor(marker + 1, markerColumn + 1, markerColumn + 1);
            return marker + 1 < line.Length && line[marker + 1] is ' ' or '\t' ? after.Consume(line, 1) : after;
        }
    }

    /// <summary>
    /// When a list item marker starts at <paramref name="start"/> (column
    /// <paramref name="startColumn"/>): the absolute column its content starts at, a cursor
    /// there, whether it has no content on this line, and whether it is an ordered item
    /// not numbered 1. As CommonMark counts the content column (§5.2): one to four columns
    /// after the marker, or one when there are five or more (the content is then indented
    /// code) or nothing follows. Reads a bounded stretch of the line.
    /// </summary>
    private static (int ContentColumn, LineCursor Content, bool Empty, bool OrderedNotOne)? ListItemAt(string line, int start, int startColumn, int lastText)
    {
        int width;
        var orderedNotOne = false;
        if (line[start] is '*' or '+' or '-')
        {
            width = 1;
        }
        else
        {
            var digits = 0;
            while (start + digits < line.Length && digits < 10 && char.IsAsciiDigit(line[start + digits]))
            {
                digits++;
            }

            if (digits is 0 or > 9 || start + digits >= line.Length || line[start + digits] is not ('.' or ')'))
            {
                return null;
            }

            orderedNotOne = !int.TryParse(line.AsSpan(start, digits), System.Globalization.CultureInfo.InvariantCulture, out var number) || number != 1;
            width = digits + 1;
        }

        var after = new LineCursor(start + width, startColumn + width, startColumn + width);
        if (after.Offset > lastText)
        {
            return (after.Column + 1, new LineCursor(line.Length, after.Column + 1, after.Column + 1), true, orderedNotOne);
        }

        if (line[after.Offset] is not (' ' or '\t'))
        {
            return null;
        }

        var (spaces, content, contentColumn) = after.Indentation(line, 5);
        return spaces >= 5
            ? (after.Column + 1, after.Consume(line, 1), false, orderedNotOne)
            : (contentColumn, new LineCursor(content, contentColumn, contentColumn), false, orderedNotOne);
    }

    /// <summary>
    /// Whether the rest of <paramref name="line"/> from <paramref name="start"/> is a
    /// thematic break: three or more of one of <c>*</c>, <c>-</c>, <c>_</c>, with only
    /// spaces or tabs besides. <paramref name="facts"/> caches, per line, the last offset
    /// holding anything else for each of the three, so a line of many markers is not
    /// rescanned at each one.
    /// </summary>
    private static bool IsThematicBreakAt(string line, int start, int lastText, ref (int Star, int Dash, int Underscore)? facts)
    {
        var c = line[start];
        if (c is not ('*' or '-' or '_'))
        {
            return false;
        }

        if (facts is null)
        {
            int star = -1, dash = -1, underscore = -1;
            for (var p = 0; p <= lastText; p++)
            {
                var ch = line[p];
                if (ch is ' ' or '\t')
                {
                    continue;
                }

                star = ch == '*' ? star : p;
                dash = ch == '-' ? dash : p;
                underscore = ch == '_' ? underscore : p;
            }

            facts = (star, dash, underscore);
        }

        var lastOther = c switch { '*' => facts.Value.Star, '-' => facts.Value.Dash, _ => facts.Value.Underscore };
        if (lastOther > start)
        {
            return false;
        }

        // Only `c` and whitespace remain, so this count runs at most a few times per line:
        // with three or more the loop that called it stops here.
        var count = 0;
        for (var p = start; p <= lastText && count < 3; p++)
        {
            count += line[p] == c ? 1 : 0;
        }

        return count >= 3;
    }

    /// <summary>A setext heading underline: one or more <c>=</c>, or one or more <c>-</c>, and nothing after but whitespace.</summary>
    private static bool IsSetextUnderline(string leaf) =>
        leaf.Length > 0 && leaf[0] is '=' or '-' && leaf.AsSpan(RunLength(leaf, 0, leaf[0])).Trim(" \t").IsEmpty;

    /// <summary>
    /// Whether <paramref name="leaf"/> (indented at most three columns) starts a block, so
    /// it ends an open paragraph instead of continuing it lazily. A setext underline is not
    /// one: it cannot make a heading of a paragraph it does not share containers with, so
    /// it is continuation text (CommonMark example 93).
    /// </summary>
    private static bool StartsLeafBlock(string leaf) =>
        OpensFence(leaf) is not null
        || AtxHeadingContent(leaf) is not null
        || ThematicBreak.IsMatch(leaf)
        || HtmlBlockStart(leaf, paragraphOpen: true) > 0;

    // The tag names that open an HTML block of kind 1 (raw text, up to its closing tag)
    // and of kind 6 (block-level, up to a blank line), from CommonMark §4.6.
    private static readonly string[] RawTextTags = ["script", "pre", "style", "textarea"];

    private static readonly HashSet<string> BlockLevelTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "base", "basefont", "blockquote", "body", "caption", "center",
        "col", "colgroup", "dd", "details", "dialog", "dir", "div", "dl", "dt", "fieldset",
        "figcaption", "figure", "footer", "form", "frame", "frameset", "h1", "h2", "h3", "h4", "h5",
        "h6", "head", "header", "hr", "html", "iframe", "legend", "li", "link", "main", "menu",
        "menuitem", "nav", "noframes", "ol", "optgroup", "option", "p", "param", "search", "section",
        "summary", "table", "tbody", "td", "tfoot", "th", "thead", "title", "tr", "track", "ul",
    };

    /// <summary>
    /// The CommonMark HTML block kind (1–7) that <paramref name="leaf"/> opens, or 0. Kind
    /// 7 — a complete tag alone on its line — cannot interrupt a paragraph.
    /// </summary>
    private static int HtmlBlockStart(string leaf, bool paragraphOpen)
    {
        if (leaf.Length < 2 || leaf[0] != '<')
        {
            return 0;
        }

        var closing = leaf[1] == '/';
        var nameStart = closing ? 2 : 1;
        var nameEnd = nameStart;
        while (nameEnd < leaf.Length && (char.IsAsciiLetterOrDigit(leaf[nameEnd]) || leaf[nameEnd] == '-'))
        {
            nameEnd++;
        }

        var name = leaf[nameStart..nameEnd];
        var afterName = nameEnd < leaf.Length ? leaf[nameEnd] : ' ';

        if (!closing && afterName is ' ' or '\t' or '>' && RawTextTags.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (leaf.StartsWith("<!--", StringComparison.Ordinal))
        {
            return 2;
        }

        if (leaf.StartsWith("<?", StringComparison.Ordinal))
        {
            return 3;
        }

        if (leaf.StartsWith("<![CDATA[", StringComparison.Ordinal))
        {
            return 5;
        }

        if (leaf[1] == '!' && leaf.Length > 2 && char.IsAsciiLetter(leaf[2]))
        {
            return 4;
        }

        if (name.Length > 0 && BlockLevelTags.Contains(name)
            && (afterName is ' ' or '\t' or '>' || leaf.AsSpan(nameEnd).StartsWith("/>")))
        {
            return 6;
        }

        // As in commonmark.js 0.31.2, complete tags that did not match kinds 1–6
        // can start kind 7. A self-closing raw-text tag such as `<script/>` qualifies.
        if (!paragraphOpen && name.Length > 0
            && new InlineHtml(leaf).TokenEnd(0) is var end and > 0 && leaf.AsSpan(end).IsWhiteSpace())
        {
            return 7;
        }

        return 0;
    }

    /// <summary>Whether <paramref name="line"/> holds the end marker of an HTML block of kind 1–5.</summary>
    private static bool EndsHtmlBlock(int kind, ReadOnlySpan<char> line) => kind switch
    {
        1 => line.Contains("</script>", StringComparison.OrdinalIgnoreCase)
            || line.Contains("</pre>", StringComparison.OrdinalIgnoreCase)
            || line.Contains("</style>", StringComparison.OrdinalIgnoreCase)
            || line.Contains("</textarea>", StringComparison.OrdinalIgnoreCase),
        2 => line.Contains("-->", StringComparison.Ordinal),
        3 => line.Contains("?>", StringComparison.Ordinal),
        4 => line.Contains('>'),
        _ => line.Contains("]]>", StringComparison.Ordinal),
    };

    /// <summary>
    /// The column a list item's content starts at when <paramref name="content"/> (the
    /// line past its <paramref name="indent"/> columns) opens one, or <c>null</c>. Used
    /// only to recognize a list item on a line read out of context; the block pass counts
    /// columns with <see cref="ListItemAt"/>.
    /// </summary>
    private static int? ListItemContentColumn(int indent, string content)
    {
        int width;
        if (content.Length > 0 && content[0] is '*' or '+' or '-')
        {
            width = 1;
        }
        else
        {
            var digits = 0;
            while (digits < content.Length && digits < 10 && char.IsAsciiDigit(content[digits]))
            {
                digits++;
            }

            if (digits is 0 or > 9 || digits >= content.Length || content[digits] is not ('.' or ')'))
            {
                return null;
            }

            width = digits + 1;
        }

        if (width == content.Length)
        {
            return indent + width + 1;
        }

        if (content[width] is not (' ' or '\t'))
        {
            return null;
        }

        var (spaces, start) = Indentation(content[width..]);
        return start == content.Length - width || spaces >= 5
            ? indent + width + 1
            : indent + width + spaces;
    }

    /// <summary>
    /// A line's indentation in columns (a tab advancing to the next multiple of four, as
    /// CommonMark counts it) and the offset of its first non-whitespace character.
    /// </summary>
    private static (int Columns, int ContentStart) Indentation(string line) => Indentation(line, 0);

    /// <summary>
    /// As <see cref="Indentation(string)"/>, counting from offset <paramref name="from"/>
    /// and stopping once <paramref name="cap"/> columns are reached — callers only compare
    /// against a small bound, and a line of huge indentation must not be rescanned for each
    /// container it holds.
    /// </summary>
    private static (int Columns, int ContentStart) Indentation(string line, int from, int cap = int.MaxValue)
    {
        var columns = 0;
        var i = from;
        for (; i < line.Length && columns < cap; i++)
        {
            if (line[i] == ' ')
            {
                columns++;
            }
            else if (line[i] == '\t')
            {
                columns += 4 - (columns % 4);
            }
            else
            {
                break;
            }
        }

        return (columns, i);
    }

    private static int RunLength(string text, int start, char c)
    {
        var end = start;
        while (end < text.Length && text[end] == c)
        {
            end++;
        }

        return end - start;
    }

    /// <summary>
    /// The fence character and run length when <paramref name="content"/> opens a fence:
    /// three or more backticks or tildes, where a backtick fence's info string may not
    /// itself contain a backtick (that line is inline code, not a fence).
    /// </summary>
    private static (char Char, int Length)? OpensFence(string content)
    {
        foreach (var c in (ReadOnlySpan<char>)['`', '~'])
        {
            var run = RunLength(content, 0, c);
            if (run >= 3 && (c == '~' || content.IndexOf('`', run) < 0))
            {
                return (c, run);
            }
        }

        return null;
    }

    private static void Blank(char[] chars, int from, int to)
    {
        for (var c = from; c < to; c++)
        {
            if (chars[c] != '\n')
            {
                chars[c] = ' '; // line endings survive, so a caller can split lines back out
            }
        }
    }

    /// <summary>
    /// Raw HTML tokens in a text (CommonMark §6.6), found in time linear in the text:
    /// every search for an end marker or closing quote is a lookup in a table of next
    /// occurrences, built once on first use, so no attempt rescans what another did.
    /// </summary>
    private sealed class InlineHtml(string text)
    {
        private readonly Dictionary<string, int[]> next = [];

        /// <summary>
        /// The offset just past the raw HTML token starting at the <c>&lt;</c> at
        /// <paramref name="i"/>, or <c>-1</c> when none does: <c>&lt;!--&gt;</c>,
        /// <c>&lt;!---&gt;</c> or a comment to <c>--&gt;</c>; <c>&lt;?</c> to <c>?&gt;</c>;
        /// CDATA to <c>]]&gt;</c>; <c>&lt;!</c> and a letter to <c>&gt;</c>; a closing tag;
        /// or an open tag with well-formed attributes. Whitespace inside a tag may include
        /// line endings.
        /// </summary>
        public int TokenEnd(int i) => TokenEnd(i, captureImage: false, out _);

        public int TokenEnd(int i, bool captureImage, out Range? imageSource)
        {
            imageSource = null;
            var s = text.AsSpan(i);
            if (s.StartsWith("<!-->"))
            {
                return i + 5;
            }

            if (s.StartsWith("<!--->"))
            {
                return i + 6;
            }

            if (s.StartsWith("<!--"))
            {
                return After(Next("-->", i + 4), 3);
            }

            if (s.StartsWith("<?"))
            {
                return After(Next("?>", i + 2), 2);
            }

            if (s.StartsWith("<![CDATA["))
            {
                return After(Next("]]>", i + 9), 3);
            }

            if (s.Length > 2 && s[1] == '!' && char.IsAsciiLetter(s[2]))
            {
                return After(Next(">", i + 2), 1);
            }

            return s.Length > 1 && s[1] == '/' ? ClosingTagEnd(i + 2) : OpenTagEnd(i + 1, captureImage, out imageSource);
        }

        private static int After(int match, int length) => match < 0 ? -1 : match + length;

        private int TagNameEnd(int j)
        {
            if (j >= text.Length || !char.IsAsciiLetter(text[j]))
            {
                return -1;
            }

            j++;
            while (j < text.Length && (char.IsAsciiLetterOrDigit(text[j]) || text[j] == '-'))
            {
                j++;
            }

            return j;
        }

        private int SkipWhitespace(int j)
        {
            while (j < text.Length && text[j] is ' ' or '\t' or '\n')
            {
                j++;
            }

            return j;
        }

        private int ClosingTagEnd(int j)
        {
            j = TagNameEnd(j);
            if (j < 0)
            {
                return -1;
            }

            j = SkipWhitespace(j);
            return j < text.Length && text[j] == '>' ? j + 1 : -1;
        }

        private int OpenTagEnd(int j, bool captureImage, out Range? imageSource)
        {
            imageSource = null;
            var nameStart = j;
            j = TagNameEnd(j);
            if (j < 0)
            {
                return -1;
            }

            captureImage = captureImage && text.AsSpan(nameStart, j - nameStart).Equals("img", StringComparison.OrdinalIgnoreCase);
            while (true)
            {
                var afterSpace = SkipWhitespace(j);
                if (afterSpace < text.Length && text[afterSpace] == '>')
                {
                    return afterSpace + 1;
                }

                if (afterSpace + 1 < text.Length && text[afterSpace] == '/' && text[afterSpace + 1] == '>')
                {
                    return afterSpace + 2;
                }

                // An attribute must follow whitespace, and starts with a letter, `_` or `:`.
                if (afterSpace == j || afterSpace >= text.Length
                    || !(char.IsAsciiLetter(text[afterSpace]) || text[afterSpace] is '_' or ':'))
                {
                    return -1;
                }

                j = afterSpace + 1;
                while (j < text.Length && (char.IsAsciiLetterOrDigit(text[j]) || text[j] is '_' or '.' or ':' or '-'))
                {
                    j++;
                }

                var captureSource = captureImage && text.AsSpan(afterSpace, j - afterSpace).Equals("src", StringComparison.OrdinalIgnoreCase);
                captureImage &= !captureSource; // The HTML parser uses the first src.
                var equals = SkipWhitespace(j);
                if (equals >= text.Length || text[equals] != '=')
                {
                    continue; // no value
                }

                var value = SkipWhitespace(equals + 1);
                if (value >= text.Length)
                {
                    return -1;
                }

                if (text[value] is '"' or '\'')
                {
                    var quote = Next(text[value] == '"' ? "\"" : "'", value + 1);
                    if (quote < 0)
                    {
                        return -1;
                    }

                    if (captureSource)
                    {
                        imageSource = (value + 1)..quote;
                    }

                    j = quote + 1;
                }
                else
                {
                    j = value;
                    while (j < text.Length && text[j] is not (' ' or '\t' or '\n' or '"' or '\'' or '=' or '<' or '>' or '`'))
                    {
                        j++;
                    }

                    if (j == value)
                    {
                        return -1;
                    }

                    if (captureSource)
                    {
                        imageSource = value..j;
                    }
                }
            }
        }

        /// <summary>The first offset at or after <paramref name="from"/> where <paramref name="marker"/> occurs, or <c>-1</c>.</summary>
        private int Next(string marker, int from)
        {
            if (from > text.Length - marker.Length)
            {
                return -1;
            }

            if (!next.TryGetValue(marker, out var table))
            {
                table = new int[text.Length + 1];
                table[text.Length] = -1;
                for (var p = text.Length - 1; p >= 0; p--)
                {
                    table[p] = text.AsSpan(p).StartsWith(marker) ? p : table[p + 1];
                }

                next[marker] = table;
            }

            return table[from];
        }
    }

    /// <summary>
    /// Every backtick run of <paramref name="line"/> in order, whether a backslash
    /// escapes its first backtick, and for each run as an opener the index of its closing
    /// run, or <c>-1</c>.
    /// </summary>
    private static (List<(int Start, int Length)> Runs, bool[] Escaped, int[] Closer) CodeSpanRuns(string line)
    {
        // Every backtick run, in order. A backslash escapes only outside a span, where it
        // matters for an OPENER alone: an odd number of backslashes right before a run
        // makes its first backtick literal, so it opens with one fewer. Inside a span a
        // backslash is literal, so a CLOSER is matched on its full length (`C:\` closes).
        // The backslashes right before a would-be opener are never inside a span: if a
        // span enclosed them, it would enclose the run too, which is then no opener.
        var runs = new List<(int Start, int Length)>();
        for (var i = 0; i < line.Length;)
        {
            if (line[i] != '`')
            {
                i++;
                continue;
            }

            var run = RunLength(line, i, '`');
            runs.Add((i, run));
            i += run;
        }

        var escaped = new bool[runs.Count];
        for (var k = 0; k < runs.Count; k++)
        {
            var backslashes = 0;
            while (runs[k].Start - backslashes > 0 && line[runs[k].Start - backslashes - 1] == '\\')
            {
                backslashes++;
            }

            escaped[k] = backslashes % 2 == 1;
        }

        // For each run as an opener, the index of the next run whose full length equals
        // the opener's: one backward pass, so matching stays linear however many
        // unclosable runs a hostile line holds.
        var closer = new int[runs.Count];
        var lastSeen = new Dictionary<int, int>();
        for (var k = runs.Count - 1; k >= 0; k--)
        {
            var openLength = runs[k].Length - (escaped[k] ? 1 : 0);
            closer[k] = openLength > 0 && lastSeen.TryGetValue(openLength, out var j) ? j : -1;
            lastSeen[runs[k].Length] = k;
        }

        return (runs, escaped, closer);
    }

    // Both inline and reference destinations interpret escapes and entities in one
    // CommonMark pass before URI resolution (OKF v0.3 §4.2, §6.1).
    private static string DecodeDestination(string text) => MarkdownHeadingText.Unescape(text);

    // The characters a backslash escapes in CommonMark (§2.4).
    private static bool IsAsciiPunctuation(char c) =>
        c is (>= '!' and <= '/') or (>= ':' and <= '@') or (>= '[' and <= '`') or (>= '{' and <= '~');

    /// <summary>
    /// The links and images of one run of inline content — a paragraph, joined across its
    /// line endings, or a heading — as CommonMark finds them (§6.3, §6.4), following
    /// commonmark.js's bracket algorithm: every <c>[</c> and <c>![</c> is pushed as an opener,
    /// and at each <c>]</c> the innermost opener becomes an inline link if a destination
    /// follows, else a reference link if a label or its own text is defined. A link
    /// deactivates every opener before it except images, so a link never contains a link.
    /// A backslash-escaped bracket opens or closes nothing.
    ///
    /// Code spans (§6.1) and raw HTML (§6.6) are resolved in the same left-to-right pass,
    /// and blanked to spaces in <see cref="Blanked"/>: whichever of a span, a tag or a
    /// bracket starts first wins, and what follows a <c>]</c> that closes a link — its
    /// destination, title or label — is consumed by the link, so nothing in it opens a span
    /// or a tag. That lookahead reads the text as written, as commonmark.js does. Every
    /// search for an end is a lookup in a table built once on first use, so the scan is
    /// linear in the content however it nests.
    /// </summary>
    private sealed class InlineLinks(
        string raw, IReadOnlyDictionary<string, string> definitions, MarkdownHeadingText? heading = null)
    {
        /// <summary>Link text is kept for display only, so a pathological nest of images cannot make its copies quadratic.</summary>
        private const int MaxTextLength = 2000;

        private NextOccurrence? rawNext;
        private int[]? balance;
        private int[]? parenDrop;
        private int[]? nextSpace;
        private int[]? nextLineEnd;

        private NextOccurrence RawNext => rawNext ??= new NextOccurrence(raw.ToCharArray());

        /// <summary>The content with its code spans, raw HTML and what each link consumes after its <c>]</c> blanked to spaces, line endings kept; set by <see cref="Scan"/>.</summary>
        public string Blanked { get; private set; } = string.Empty;

        /// <summary>The offsets each code span's content runs from and to, delimiters excluded; set by <see cref="Scan"/>.</summary>
        public List<(int From, int To)> CodeSpanContents { get; } = [];

        /// <summary>Every link and image found, as its start offset (the <c>[</c>, or the <c>!</c> of an image), the offset past it, and the link, in document order.</summary>
        public List<(int Start, int End, ConceptLink Link)> Scan(List<string>? images)
        {
            var found = new List<(int Start, int End, ConceptLink Link)>();
            var foundImages = images is null ? null : new List<(int Start, string Target)>();
            var text = raw;
            Blanked = raw;
            var hasBracket = text.IndexOf(']') >= 0;
            var hasCode = raw.IndexOf('`') >= 0;
            var hasHtml = raw.IndexOf('<') >= 0;
            if (heading is null && !hasBracket && !hasCode && !hasHtml)
            {
                return found;
            }

            var chars = hasCode || hasHtml ? raw.ToCharArray() : null;
            var (runs, escaped, closer) = hasCode ? CodeSpanRuns(raw) : ([], [], []);
            var html = hasHtml ? new InlineHtml(raw) : null;
            var run = 0;

            var openers = new List<(int Index, bool Image, int Order, bool BracketAfter)>();
            var order = 0;
            var inactiveBelow = 0;
            for (var i = 0; i < text.Length;)
            {
                var c = text[i];

                // An escaped backtick still reaches the span logic below, which knows it
                // opens a run one backtick shorter.
                if (c == '\\' && i + 1 < text.Length && IsAsciiPunctuation(text[i + 1]) && !(hasCode && text[i + 1] == '`'))
                {
                    heading?.Hide(i, i + 1);
                    i += 2;
                    continue;
                }

                if (hasCode && c == '`')
                {
                    // Runs consumed inside an earlier span, tag or link are skipped here.
                    while (runs[run].Start + runs[run].Length <= i)
                    {
                        run++;
                    }

                    if (closer[run] < 0)
                    {
                        if (escaped[run])
                        {
                            heading?.Hide(runs[run].Start - 1, runs[run].Start);
                        }

                        i = runs[run].Start + runs[run].Length; // no closer: literal
                        run++;
                        continue;
                    }

                    var close = runs[closer[run]];
                    Blank(chars!, runs[run].Start + (escaped[run] ? 1 : 0), close.Start + close.Length);
                    CodeSpanContents.Add((runs[run].Start + runs[run].Length, close.Start));
                    if (heading is not null)
                    {
                        var start = runs[run].Start;
                        var literal = raw[(start + runs[run].Length)..close.Start].Replace('\n', ' ');
                        if (literal.StartsWith(' ') && literal.EndsWith(' ') && literal.AsSpan().ContainsAnyExcept(' '))
                        {
                            literal = literal[1..^1];
                        }

                        heading.Replace(escaped[run] ? start - 1 : start, close.Start + close.Length,
                            escaped[run] ? "`" + literal : literal);
                    }

                    i = close.Start + close.Length;
                    run = closer[run] + 1;
                    continue;
                }

                if (c == '<' && heading is not null && heading.ReadAutolink(i) is var autolinkEnd && autolinkEnd > i)
                {
                    i = autolinkEnd;
                    continue;
                }

                if (hasHtml && c == '<' && html!.TokenEnd(i, images is not null, out var imageSource) is var end and > 0)
                {
                    if (imageSource is { } src)
                    {
                        images!.Add(raw[src]);
                    }

                    Blank(chars!, i, end);
                    heading?.Hide(i, end);
                    i = end;
                    continue;
                }

                if (heading is not null)
                {
                    if (c is '*' or '_')
                    {
                        i = heading.AddDelimiter(i);
                        continue;
                    }

                    if (c == '&')
                    {
                        i = heading.ReadEntity(i);
                        continue;
                    }

                    if (c == '\\' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        heading.Hide(i, i + 1);
                    }
                }

                var image = c == '!' && i + 1 < text.Length && text[i + 1] == '[';
                if (c == '[' || image)
                {
                    if (openers.Count > 0)
                    {
                        openers[^1] = openers[^1] with { BracketAfter = true };
                    }

                    openers.Add((image ? i + 1 : i, image, order++, false));
                    i += image ? 2 : 1;
                    continue;
                }

                if (c != ']' || openers.Count == 0)
                {
                    i++;
                    continue;
                }

                var opener = openers[^1];
                openers.RemoveAt(openers.Count - 1);
                if ((opener.Image || opener.Order >= inactiveBelow)
                    && (Inline(i + 1) ?? Reference(opener.Index, opener.BracketAfter, i)) is { } match)
                {
                    if (opener.Image)
                    {
                        // Links parsed inside the image description render as alt text.
                        // Discard each consumed link once, when the image closes.
                        while (found.Count > 0 && found[^1].Start > opener.Index)
                        {
                            found.RemoveAt(found.Count - 1);
                        }

                        if (foundImages is not null)
                        {
                            while (foundImages.Count > 0 && foundImages[^1].Start > opener.Index)
                            {
                                foundImages.RemoveAt(foundImages.Count - 1);
                            }

                            foundImages.Add((opener.Index, match.Target));
                        }
                    }
                    else
                    {
                        var linkText = raw.Substring(opener.Index + 1, Math.Min(i - opener.Index - 1, MaxTextLength)).Replace('\n', ' ');
                        found.Add((opener.Index, match.End, new ConceptLink(linkText, match.Target, ConceptLink.Classify(match.Target))));
                        inactiveBelow = order;
                    }

                    // What the link consumed after its text — destination, title, label — is
                    // not text either, so a `[^k]` in a destination is no footnote.
                    Blank(chars ??= raw.ToCharArray(), i + 1, match.End);
                    if (heading is not null)
                    {
                        heading.EndEmphasis(opener.Index);
                        heading.Hide(opener.Image ? opener.Index - 1 : opener.Index, opener.Index + 1);
                        heading.Hide(i, match.End);
                    }

                    i = match.End;
                    continue;
                }

                i++;
            }

            if (chars is not null)
            {
                Blanked = new string(chars);
            }

            found.Sort((a, b) => a.Start.CompareTo(b.Start));
            if (foundImages is not null)
            {
                images!.AddRange(foundImages.Select(image => image.Target));
            }

            return found;
        }

        /// <summary>
        /// An inline link's destination when <c>(</c> is at <paramref name="open"/>, and the
        /// offset past its <c>)</c>: spaces and up to one line ending, a destination — in
        /// angle brackets, or without spaces and with balanced parentheses — then optionally
        /// whitespace and a title, and the <c>)</c>. The destination is returned with its
        /// backslash escapes resolved.
        /// </summary>
        private (string Target, int End)? Inline(int open)
        {
            if (open >= raw.Length || raw[open] != '(')
            {
                return null;
            }

            var dest = SkipSpaceAndOneLineEnding(raw, open + 1);
            string target;
            int after;
            if (dest < raw.Length && raw[dest] == '<')
            {
                var gt = RawNext.Next('>', dest + 1);
                var lt = RawNext.Next('<', dest + 1);
                var lineEnd = NextLineEnd(dest + 1);
                if (gt < 0 || (lt >= 0 && lt < gt) || (lineEnd >= 0 && lineEnd < gt))
                {
                    return null;
                }

                target = DecodeDestination(raw[(dest + 1)..gt]);
                after = gt + 1;
            }
            else
            {
                var end = DestinationEnd(dest);
                if (end < 0 || (end == dest && (dest >= raw.Length || raw[dest] != ')')))
                {
                    return null;
                }

                target = DecodeDestination(raw[dest..end]);
                after = end;
            }

            var p = SkipSpaceAndOneLineEnding(raw, after);
            if (p > after && p < raw.Length && raw[p] is '"' or '\'' or '(')
            {
                var close = raw[p] == '(' ? ')' : raw[p];
                var titleEnd = RawNext.Next(close, p + 1);
                if (titleEnd >= 0 && !(close == ')' && RawNext.Next('(', p + 1) is var nested and >= 0 && nested < titleEnd))
                {
                    p = SkipSpaceAndOneLineEnding(raw, titleEnd + 1);
                }
            }

            return p < raw.Length && raw[p] == ')' ? (target, p + 1) : null;
        }

        /// <summary>
        /// A reference link for the opener whose text starts after <paramref name="openIndex"/>
        /// and ends at the <c>]</c> at <paramref name="close"/>: the label that follows when one
        /// does (and only it), else the text itself when no bracket was opened inside it. A
        /// text or label starting with <c>^</c> is a footnote, never a link label.
        /// </summary>
        private (string Target, int End)? Reference(int openIndex, bool bracketAfter, int close)
        {
            if (definitions.Count == 0 || (close > openIndex + 1 && raw[openIndex + 1] == '^'))
            {
                return null;
            }

            var labelLength = LabelLength(close + 1);
            if (labelLength > 2 && raw[close + 2] == '^')
            {
                labelLength = 0;
            }

            string label;
            int end;
            if (labelLength > 2)
            {
                label = raw[(close + 2)..(close + labelLength)];
                end = close + 1 + labelLength;
            }
            else if (!bracketAfter && close - openIndex - 1 <= 999)
            {
                label = raw[(openIndex + 1)..close];
                end = labelLength == 2 ? close + 3 : close + 1;
            }
            else
            {
                return null;
            }

            return definitions.TryGetValue(NormalizeLinkLabel(label), out var destination) ? (destination, end) : null;
        }

        /// <summary>The length, brackets included, of a link label at <paramref name="start"/> — at most 999 characters, no unescaped bracket — or 0.</summary>
        private int LabelLength(int start)
        {
            if (start >= raw.Length || raw[start] != '[')
            {
                return 0;
            }

            var close = RawNext.Next(']', start + 1);
            var open = RawNext.Next('[', start + 1);
            return close < 0 || (open >= 0 && open < close) || close - start - 1 > 999 ? 0 : close - start + 1;
        }

        /// <summary>
        /// Where a destination without angle brackets that starts at <paramref name="start"/>
        /// ends — at the first whitespace, or at a <c>)</c> that would close more parentheses
        /// than it opened — or <c>-1</c> when its parentheses do not balance there.
        /// Parentheses escaped by a backslash do not count.
        /// </summary>
        private int DestinationEnd(int start)
        {
            if (balance is null)
            {
                // The parenthesis balance before each offset; a backslash-escaped parenthesis
                // does not count. Pairing escapes from the start is right for any start a
                // destination can have: it follows `(` or whitespace, never a backslash.
                var n = raw.Length;
                balance = new int[n + 1];
                for (var k = 0; k < n;)
                {
                    if (raw[k] == '\\' && k + 1 < n && IsAsciiPunctuation(raw[k + 1]))
                    {
                        balance[k + 1] = balance[k];
                        balance[k + 2] = balance[k];
                        k += 2;
                        continue;
                    }

                    balance[k + 1] = balance[k] + (raw[k] == '(' ? 1 : raw[k] == ')' ? -1 : 0);
                    k++;
                }

                // For each offset, the first `)` after it that brings the balance below its value there.
                parenDrop = new int[n + 1];
                var firstAtLevel = new Dictionary<int, int>();
                parenDrop[n] = -1;
                for (var k = n - 1; k >= 0; k--)
                {
                    if (raw[k] == ')' && balance[k + 1] < balance[k])
                    {
                        firstAtLevel[balance[k + 1]] = k;
                    }

                    parenDrop[k] = firstAtLevel.TryGetValue(balance[k] - 1, out var q) ? q : -1;
                }

                nextSpace = new int[n + 1];
                nextSpace[n] = -1;
                for (var k = n - 1; k >= 0; k--)
                {
                    nextSpace[k] = raw[k] is ' ' or '\t' or '\n' or '\r' or '\f' or '\v' ? k : nextSpace[k + 1];
                }
            }

            if (start >= raw.Length)
            {
                return start;
            }

            var space = nextSpace![start];
            var drop = parenDrop![start];
            if (drop >= 0 && (space < 0 || drop < space))
            {
                return drop;
            }

            var stop = space < 0 ? raw.Length : space;
            return balance[stop] == balance[start] ? stop : -1;
        }

        private int NextLineEnd(int from)
        {
            if (nextLineEnd is null)
            {
                nextLineEnd = new int[raw.Length + 1];
                nextLineEnd[raw.Length] = -1;
                for (var k = raw.Length - 1; k >= 0; k--)
                {
                    nextLineEnd[k] = raw[k] == '\n' ? k : nextLineEnd[k + 1];
                }
            }

            return from >= raw.Length ? -1 : nextLineEnd[from];
        }

    }

    /// <summary>
    /// The first offset at or after a given one holding a character not escaped by a
    /// backslash, per character, from tables built on first use. A scan started just past
    /// any bracket, quote or <c>&lt;</c> sees the same escapes as one from the start of
    /// the line (a backslash skips the next character either way), so one table per
    /// character serves every start.
    /// </summary>
    private sealed class NextOccurrence(char[] chars)
    {
        private bool[]? escaped;
        private readonly Dictionary<char, int[]> tables = [];

        public int Next(char c, int from)
        {
            if (from >= chars.Length)
            {
                return -1;
            }

            if (escaped is null)
            {
                escaped = new bool[chars.Length];
                for (var k = 0; k < chars.Length; k++)
                {
                    if (chars[k] == '\\' && k + 1 < chars.Length)
                    {
                        escaped[++k] = true;
                    }
                }
            }

            if (!tables.TryGetValue(c, out var table))
            {
                table = new int[chars.Length + 1];
                table[chars.Length] = -1;
                for (var k = chars.Length - 1; k >= 0; k--)
                {
                    table[k] = chars[k] == c && !escaped[k] ? k : table[k + 1];
                }

                tables[c] = table;
            }

            return table[from];
        }
    }

    /// <summary>
    /// Attempts to parse <c>[text](dest)</c> starting at <paramref name="start"/>
    /// (the <c>[</c>). Returns the text, destination, and index just past the
    /// closing <c>)</c>.
    /// </summary>
    private static InlineLinkMatch? ParseInlineLink(char[] chars, int start)
    {
        // Match the link text up to a balanced `]`.
        var i = start + 1;
        var depth = 1;
        var textStart = i;
        while (i < chars.Length)
        {
            var c = chars[i];
            if (c == '\\')
            {
                i++; // skip escaped char
            }
            else if (c == '[')
            {
                depth++;
            }
            else if (c == ']')
            {
                depth--;
                if (depth == 0)
                {
                    break;
                }
            }

            i++;
        }

        if (depth != 0 || i >= chars.Length)
        {
            return null;
        }

        var text = new string(chars, textStart, i - textStart);

        // Next non-space char must be '('.
        var j = i + 1;
        if (j >= chars.Length || chars[j] != '(')
        {
            return null;
        }

        j++;
        var destStart = j;
        var paren = 1;
        while (j < chars.Length)
        {
            var c = chars[j];
            if (c == '\\')
            {
                j++;
            }
            else if (c == '(')
            {
                paren++;
            }
            else if (c == ')')
            {
                paren--;
                if (paren == 0)
                {
                    break;
                }
            }

            j++;
        }

        if (paren != 0 || j >= chars.Length)
        {
            return null;
        }

        var dest = new string(chars, destStart, j - destStart);
        return new InlineLinkMatch(text, dest, j + 1);
    }

    /// <summary>
    /// Removes an optional <c>"title"</c> (or <c>'title'</c>) suffix from a
    /// link destination.
    /// </summary>
    private static string StripTitle(string dest)
    {
        var d = dest.Trim();
        var idx = d.IndexOfAny([' ', '\t']);
        if (idx >= 0)
        {
            var url = d[..idx];
            var rest = d[idx..].TrimStart();
            if (rest.StartsWith('"') || rest.StartsWith('\''))
            {
                return url;
            }
        }

        return d;
    }

    /// <summary>
    /// Parses a single <c>[n] …</c> citation line.
    /// </summary>
    private static Citation? ParseCitationLine(string line)
    {
        if (!line.StartsWith('['))
        {
            return null;
        }

        var rest = line[1..];
        var close = rest.IndexOf(']');
        if (close < 0)
        {
            return null;
        }

        // Unsigned parse rule: a single leading '+' is stripped before
        // parsing digits, but a leading '-' is never valid for an unsigned
        // value -- any leading '-' is rejected outright (including "-0"). Done
        // by hand rather than via NumberStyles.AllowLeadingSign, which would
        // uniquely accept "-0" for uint.
        var numberText = rest[..close].Trim();
        if (numberText.StartsWith('-'))
        {
            return null;
        }

        var digits = numberText.StartsWith('+') ? numberText[1..] : numberText;
        if (!uint.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        var after = rest[(close + 1)..].Trim();

        // If the remainder is itself a markdown link, capture its text and target.
        string? text = null;
        string? target = null;
        var chars = after.ToCharArray();
        var openIdx = Array.IndexOf(chars, '[');
        if (openIdx >= 0)
        {
            var parsed = ParseInlineLink(chars, openIdx);
            if (parsed is { } p)
            {
                text = p.Text;
                target = StripTitle(p.Dest);
            }
        }

        return new Citation(number, text, target, after);
    }

    private readonly record struct InlineLinkMatch(string Text, string Dest, int Next);
}
