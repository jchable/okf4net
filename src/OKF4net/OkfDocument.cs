// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Diagnostics.CodeAnalysis;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>
/// The OKF concept document: YAML frontmatter + markdown body. Its exact
/// parse, serialize, and validation behaviour keeps documents round-tripping
/// compatibly between OKF implementations.
///
/// Link/citation extraction (§6.1 and Appendix B.1) is provided by <see cref="Links"/> and
/// <see cref="Citations"/>, which delegate to <see cref="LinkScanner"/>.
/// </summary>
public sealed class OkfDocument : IEquatable<OkfDocument>
{
    private const string FrontmatterDelim = "---";
    private bool _inSnapshot;

    /// <summary>
    /// Whether <paramref name="line"/> is a frontmatter fence: it is exactly
    /// <c>---</c> (OKF v0.3 §4, design §6.3). <paramref name="line"/> is a line
    /// without its terminator, which may be LF, CRLF or a lone CR
    /// (<see cref="TextLines"/>). Anything else is not a fence: <c>---</c>
    /// followed by spaces or tabs (a fence until this lot, now a YAML document
    /// marker inside the block, named by the error messages of <see cref="Parse"/>),
    /// an indented <c>---</c> (YAML content: a block scalar's line, a plain
    /// scalar's continuation, or invalid YAML), a line with a leading U+FEFF
    /// (<see cref="Parse"/> reads a BOM-prefixed file as having no frontmatter).
    ///
    /// The single shared predicate <see cref="Parse"/> (through
    /// <see cref="FrontmatterEnvelope"/>, which the targeted edit
    /// <see cref="FrontmatterEdit"/> reads with) and <see cref="ChangeLog"/>
    /// call, so they cannot disagree about where the
    /// frontmatter/body boundary sits (finding #C7-2: they used to, which silently
    /// moved body content into the edited frontmatter).
    /// </summary>
    internal static bool IsFenceLine(string line) => string.Equals(line, FrontmatterDelim, StringComparison.Ordinal);

    /// <summary>
    /// The YAML frontmatter block (empty if the file had none). Each access on a document
    /// loaded into a bundle returns an isolated <see cref="OKF4net.Frontmatter"/> (OKF v0.3 §4.1).
    /// Typed getters read without copying. The first raw access or edit copies
    /// the alias-expanded tree once for that instance.
    /// </summary>
    public Frontmatter Frontmatter => _inSnapshot ? StoredFrontmatter.SnapshotView() : StoredFrontmatter;

    /// <summary>Test seam that counts materialised defensive frontmatter copies.</summary>
    internal static long FrontmatterCopyCount;

    /// <summary>The original YAML frontmatter, for readers that neither edit it nor expose it.</summary>
    internal Frontmatter StoredFrontmatter { get; }

    /// <summary>Protects the parser-owned frontmatter before the bundle publishes this document.</summary>
    internal void SealForSnapshot() => _inSnapshot = true;

    /// <summary>
    /// Everything after the frontmatter. When <see cref="Parse"/> read a frontmatter block,
    /// its line breaks are LF (CRLF always; a lone CR when the opening fence ends with one),
    /// the blank separator line is removed and the last line's line break is dropped (a body
    /// that ends with blank lines keeps the line breaks before them).
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is evictable, even if its body is cached. Use <see cref="GetBodyAsync"/>.</exception>
    public string Body
    {
        get
        {
            if (_body is not (byte[] or EvictableBodyCache.Slot))
            {
                return (string)_body;
            }

            using var body = ReadBody();
            return new string(body.Text);
        }
    }

    private object _body;
    private int _compactBodyHash;

    internal bool HasEvictableBody => _body is EvictableBodyCache.Slot;

    internal EvictableBodyCache.Slot BodySlot => (EvictableBodyCache.Slot)_body;

    internal bool HadInlineComputation => _body is EvictableBodyCache.Slot { HasInlineComputation: true };

    /// <summary>Returns the parsed body for a resident document, or false for an evictable document.</summary>
    public bool TryGetBody([NotNullWhen(true)] out string? body)
    {
        body = HasEvictableBody ? null : Body;
        return body is not null;
    }

    /// <summary>Returns the parsed §4 body, reading at the loaded version if it was evicted.</summary>
    /// <exception cref="BundleVersionMismatchException">The evicted object changed or disappeared.</exception>
    /// <exception cref="IOException">Storage could not supply the evicted object.</exception>
    /// <exception cref="System.Text.DecoderFallbackException">The evicted object could not be decoded as UTF-8.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled its wait.</exception>
    public ValueTask<string> GetBodyAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return _body is EvictableBodyCache.Slot slot ? slot.GetBodyAsync(ct) : ValueTask.FromResult(Body);
    }

    /// <summary>Returns a string-backed document with the same parsed text and metadata.</summary>
    /// <remarks>An evictable document and its materialized copy compare unequal under <see cref="Equals(OkfDocument?)"/>.</remarks>
    /// <exception cref="BundleVersionMismatchException">The evicted object changed or disappeared.</exception>
    /// <exception cref="IOException">Storage could not supply the evicted object.</exception>
    /// <exception cref="System.Text.DecoderFallbackException">The evicted object could not be decoded as UTF-8.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled its wait.</exception>
    public async ValueTask<OkfDocument> MaterializeAsync(CancellationToken ct = default)
    {
        var body = await GetBodyAsync(ct).ConfigureAwait(false);
        if (_body is string)
        {
            return this;
        }

        var materialized = (OkfDocument)MemberwiseClone();
        materialized._body = body;
        return materialized;
    }

    internal EvictableBodyCache.Slot EvictableBody(EvictableBodyCache cache, BundleKey key, BundleObjectVersion version, out string body)
    {
        body = (string)_body;
        _compactBodyHash = body.GetHashCode(StringComparison.Ordinal);
        // The §10.3 observation gate decides capturability from the image before it
        // authorizes a live read. Keep only the presence of sanctioned inline code.
        var hasInline = StoredFrontmatter.IsAttestedComputation
            && Computation() is { Source: ComputationSource.Inline, InlineCode.Length: > 0 };
        var slot = new EvictableBodyCache.Slot(cache, key, version, OkfEncodings.Strict.GetByteCount(body), hasInline);
        _body = slot;
        return slot;
    }

    /// <summary>Encodes the already parsed §4 body before the loader publishes the document.</summary>
    internal void CompactBody()
    {
        var body = (string)_body;
        _compactBodyHash = body.GetHashCode(StringComparison.Ordinal);
        _body = OkfEncodings.Strict.GetBytes(body);
    }

    internal int CompactBodyByteCount => ((byte[])_body).Length;

    /// <summary>Conservative source-text charge for the retained frontmatter's scalar text.</summary>
    internal int FrontmatterTextLength { get; private init; }

    /// <summary>Reads the body for a synchronous scan. Dispose before releasing or awaiting.</summary>
    internal BodyBuffer ReadBody() => HasEvictableBody
        ? throw new InvalidOperationException("The concept body is not resident. Use GetBodyAsync.")
        : new(_body);

    internal readonly ref struct BodyBuffer
    {
        private const int MaxPooledBodyChars = 1 << 20;
        private readonly char[]? _rental;

        internal ReadOnlySpan<char> Text { get; }

        internal BodyBuffer(object body)
        {
            if (body is byte[] bytes && bytes.Length != 0)
            {
                // A strict UTF-8 body never needs more UTF-16 code units than bytes.
                var capacity = bytes.Length <= MaxPooledBodyChars ? bytes.Length : OkfEncodings.Strict.GetCharCount(bytes);
                _rental = capacity <= MaxPooledBodyChars ? System.Buffers.ArrayPool<char>.Shared.Rent(capacity) : null;
                var buffer = _rental ?? new char[capacity];
                var length = OkfEncodings.Strict.GetChars(bytes.AsSpan(), buffer.AsSpan());
                Text = buffer.AsSpan(0, length);
            }
            else
            {
                Text = (body as string).AsSpan();
            }
        }

        /// <summary>Returns the rented buffer, if any, to the shared pool.</summary>
        public void Dispose()
        {
            if (_rental is not null)
            {
                System.Buffers.ArrayPool<char>.Shared.Return(_rental, clearArray: true);
            }
        }
    }

    /// <summary>
    /// Whether <see cref="Parse"/> read a fenced frontmatter mapping, even an empty
    /// mapping (<c>{}</c>). <see langword="false"/> for a document parsed without one (then
    /// <see cref="Body"/> is the whole text) and for any document built by the
    /// constructor. Not part of <see cref="Equals(OkfDocument?)"/>.
    /// </summary>
    internal bool HasFrontmatterBlock { get; private init; }

    /// <summary>
    /// The version the frontmatter block's <c>%YAML</c> directive declares, or
    /// <see langword="null"/> when it has none (or the document has no block, or
    /// was built by the constructor). The block is read as YAML 1.2 with the core
    /// schema whatever minor version it declares (design §6.1); the validator warns
    /// about another one (design §6.7). Not part of <see cref="Equals(OkfDocument?)"/>.
    /// </summary>
    internal string? YamlVersionDirective { get; private init; }

    /// <summary>
    /// The nodes the frontmatter's aliases copied, descendants included (0 without
    /// aliases, and for a document built by the constructor): the term the memory
    /// estimate counts for them (design §6.1, "Plafond mémoire"). Not part of
    /// <see cref="Equals(OkfDocument?)"/>.
    /// </summary>
    internal int AliasCopiedNodes { get; private init; }

    /// <summary>
    /// How many of <see cref="AliasCopiedNodes"/> are sequences or mappings, each a
    /// new object where a copied scalar is shared: the memory estimate counts the
    /// object besides the node. Not part of <see cref="Equals(OkfDocument?)"/>.
    /// </summary>
    internal int AliasCopiedCollections { get; private init; }

    /// <summary>
    /// The characters of the tags the frontmatter's values keep (0 without such
    /// tags, and for a document built by the constructor), alias copies sharing
    /// them: the term the memory estimate counts for them, since a tag expanded
    /// from a <c>%TAG</c> handle holds text the file does not. Not part of
    /// <see cref="Equals(OkfDocument?)"/>.
    /// </summary>
    internal long RetainedTagChars { get; private init; }

    /// <summary>
    /// The nodes written out in the frontmatter's text, keys and empty values included,
    /// as opposed to copied by an alias (0 for a document built by the constructor):
    /// each is a value, a slot in its collection and, for most, an object, which its
    /// few bytes of text do not pay for (design §6.1, "Plafond mémoire"). Not part of
    /// <see cref="Equals(OkfDocument?)"/>.
    /// </summary>
    internal long ParsedNodes { get; private init; }

    /// <summary>
    /// How many of <see cref="ParsedNodes"/> are sequences or mappings, each an object
    /// with its own storage. Not part of <see cref="Equals(OkfDocument?)"/>.
    /// </summary>
    internal long ParsedCollections { get; private init; }

    /// <summary>
    /// The entries of the mappings among <see cref="ParsedNodes"/>, each a pair in its
    /// mapping's list (and in its key index once a key is looked up). Not part of
    /// <see cref="Equals(OkfDocument?)"/>.
    /// </summary>
    internal long ParsedMappingEntries { get; private init; }

    /// <summary>
    /// How many of <see cref="ParsedNodes"/> keep a tag, each its own string, whose
    /// characters <see cref="RetainedTagChars"/> counts. Not part of
    /// <see cref="Equals(OkfDocument?)"/>.
    /// </summary>
    internal long RetainedTags { get; private init; }

    /// <summary>
    /// For a document <see cref="Parse"/> read as having no frontmatter block, why
    /// its first line looks like a fence but is not one: it would be a fence (see
    /// <see cref="IsFenceLine"/>) once a leading U+FEFF and leading and trailing
    /// spaces or tabs are removed, and it has a leading U+FEFF or leading blanks.
    /// The first line ends at LF, CRLF or a lone CR (<see cref="TextLines"/>).
    /// Returns <c>"is not at column 0"</c>, <c>"starts with a byte-order mark"</c>,
    /// both joined with <c>and</c>, or <see langword="null"/> when the first line is
    /// not such a line or the document has a frontmatter block. A column-0
    /// <c>---</c> followed by blanks only is not displaced: it has no cause here.
    /// Backs the §4 hint <see cref="DiagnosticCode.FrontmatterFenceNotAtColumn0"/>.
    /// </summary>
    internal string? DisplacedFirstLineFenceCause()
    {
        if (HasFrontmatterBlock || Body.Length == 0)
        {
            return null;
        }

        var first = TextLines.Next(Body, 0);
        var line = Body[first.Start..first.ContentEnd];
        var bom = line.StartsWith('\uFEFF');
        if (bom)
        {
            line = line[1..];
        }

        var indented = line.Length > 0 && line[0] is ' ' or '\t';
        if (!(bom || indented) || !IsFenceLine(line.Trim(' ', '\t')))
        {
            return null;
        }

        return (bom, indented) switch
        {
            (true, true) => "starts with a byte-order mark and is not at column 0",
            (true, false) => "starts with a byte-order mark",
            _ => "is not at column 0",
        };
    }

    /// <summary>
    /// For a document <see cref="Parse"/> read as having no frontmatter block,
    /// whether its first line is <c>---</c> followed by one or more spaces or
    /// tabs: at column 0, but not exactly <c>---</c>, so no fence (v0.3 §4). The
    /// line ends at LF, CRLF or a lone CR (<see cref="TextLines"/>). A line that
    /// also starts with a byte-order mark or blanks is not this case: it is
    /// <see cref="DisplacedFirstLineFenceCause"/>'s, so no document is both.
    /// Backs <see cref="DiagnosticCode.FrontmatterFenceTrailingBlanks"/>.
    /// </summary>
    internal bool FirstLineIsFenceWithTrailingBlanks()
    {
        if (HasFrontmatterBlock || Body.Length == 0)
        {
            return false;
        }

        var line = Body[..TextLines.Next(Body, 0).ContentEnd];
        var trimmed = line.TrimEnd(' ', '\t');
        return trimmed.Length < line.Length && IsFenceLine(trimmed);
    }

    /// <summary>
    /// For <c>okf fmt</c>: when this document, which <see cref="Parse"/> read as having no
    /// frontmatter block, holds a frontmatter its author meant that a rewrite would demote to body
    /// text, what is wrong, as one sentence naming the line and why, never quoting the text;
    /// <see langword="null"/> otherwise. That is its first non-blank line (<see cref="FindFenceLikeLine"/>)
    /// when it is line 1 and only looks like a fence (ruling R20); or, when it is a later line, only
    /// when a later fence-like line closes it and a line between them is shaped like a mapping key
    /// at column 0 (ruling R39: two horizontal rules around prose after a blank line are Markdown,
    /// and are formatted with their text kept).
    /// </summary>
    internal string? DemotedFrontmatterProblem()
    {
        if (HasFrontmatterBlock || FindFenceLikeLine(Body) is not { Problem: { } problem } line)
        {
            return null;
        }

        if (line.Number == 1)
        {
            return problem;
        }

        var start = line.Line.TerminatorEnd;
        var end = FindNextFenceLikeLine(Body, start);
        return end < Body.Length && HoldsKeyShapedLine(Body, start, end) ? problem : null;
    }

    /// <summary>
    /// Protects the root <c>index.md</c> during regeneration (OKF v0.3 §8.1).
    /// A fence-like first non-blank line is enough to preserve a root without parsed frontmatter.
    /// </summary>
    internal string? DemotedRootIndexFrontmatterProblem()
    {
        return !HasFrontmatterBlock ? FindFenceLikeLine(Body, forRootIndex: true)?.Problem : null;
    }

    private static int FindNextFenceLikeLine(string text, int start)
    {
        while (start < text.Length)
        {
            var line = TextLines.Next(text, start);
            if (IsFenceLike(text.AsSpan(line.Start, line.ContentEnd - line.Start), out _, out _, out _, out _))
            {
                return start;
            }

            start = line.TerminatorEnd;
        }

        return text.Length;
    }

    /// <summary>
    /// Finds the first non-blank line if it looks like a fence (rulings R20 and R39).
    /// Lines end at LF, CRLF or a
    /// lone CR (<see cref="TextLines"/>). A line is blank when nothing is left of it once every
    /// U+FEFF and every white-space character (<see cref="char.IsWhiteSpace(char)"/>, a no-break
    /// space included) is removed: a line holding only a byte-order mark is blank. The first line
    /// that is not blank is or looks like a fence when, once a leading U+FEFF and leading and
    /// trailing white space are removed, it is <c>---</c>, or <c>---</c> then white space and a
    /// YAML comment (<c>--- # c</c>); <see langword="null"/> when there is no such line.
    /// <para>The cause (<see cref="FenceLikeLine.Cause"/>) is <see cref="DisplacedFirstLineFenceCause"/>'s
    /// for a byte-order mark or indentation, else <c>has a comment after `---`</c>,
    /// <c>has spaces or tabs after `---`</c>, or <c>has blank characters other than spaces or
    /// tabs after `---`</c>; <see langword="null"/> for a line exactly <c>---</c>.</para>
    /// </summary>
    /// <param name="text">The whole text.</param>
    /// <param name="forRootIndex">For root-index regeneration (OKF v0.3 §4 and §8.1),
    /// detect a fence prefix with any leading mix of white space and U+FEFF, and any trailing text.</param>
    internal static FenceLikeLine? FindFenceLikeLine(string text, bool forRootIndex = false)
    {
        var number = 1;
        for (var start = 0; start < text.Length; number++)
        {
            var line = TextLines.Next(text, start);
            start = line.TerminatorEnd;
            var content = text.AsSpan(line.Start, line.ContentEnd - line.Start);
            if (IsBlankLine(content))
            {
                continue;
            }

            if (!IsFenceLike(content, out var bom, out var indented, out var comment, out var trailing, forRootIndex))
            {
                return null;
            }

            string? cause = (bom, indented) switch
            {
                (true, true) when content[0] != ByteOrderMark => "is not at column 0 and has a byte-order mark before `---`",
                (true, true) => "starts with a byte-order mark and is not at column 0",
                (true, false) => "starts with a byte-order mark",
                (false, true) => "is not at column 0",
                _ when comment => "has a comment after `---`",
                _ when trailing.IsEmpty => null,
                _ when trailing.TrimStart(" \t").IsEmpty => "has spaces or tabs after `---`",
                _ when !trailing.Trim().IsEmpty => "has trailing text after `---`",
                _ => "has blank characters other than spaces or tabs after `---`",
            };

            return new FenceLikeLine(number, line, cause);
        }

        return null;

        static bool IsBlankLine(ReadOnlySpan<char> content)
        {
            foreach (var c in content)
            {
                if (c != ByteOrderMark && !char.IsWhiteSpace(c))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Whether the line <paramref name="content"/> is or looks like a fence: once a leading U+FEFF
    /// and leading and trailing white space are removed, it is <c>---</c>, or <c>---</c> then white
    /// space and a YAML comment.
    /// </summary>
    private static bool IsFenceLike(ReadOnlySpan<char> content, out bool bom, out bool indented, out bool comment,
        out ReadOnlySpan<char> trailing, bool forRootIndex = false)
    {
        bom = content.Length > 0 && content[0] == ByteOrderMark;
        indented = false;
        var start = bom ? 1 : 0;
        for (; start < content.Length; start++)
        {
            if (char.IsWhiteSpace(content[start]))
            {
                indented = true;
            }
            else if (forRootIndex && content[start] == ByteOrderMark)
            {
                bom = true;
            }
            else
            {
                break;
            }
        }

        var core = content[start..];
        comment = false;
        trailing = default;
        if (!core.StartsWith(FrontmatterDelim, StringComparison.Ordinal))
        {
            return false;
        }

        trailing = core[FrontmatterDelim.Length..];
        var after = trailing.TrimEnd();
        comment = after.Length > 0 && char.IsWhiteSpace(after[0]) && after.TrimStart().StartsWith('#');
        return after.IsEmpty || comment || forRootIndex;
    }

    /// <summary>
    /// Whether a line of <paramref name="text"/> from <paramref name="start"/> to <paramref name="end"/>
    /// is shaped like a mapping key at column 0: it starts with neither white space nor <c>#</c>,
    /// nor a list or quote marker followed by a blank (<c>- </c>, <c>* </c>, <c>+ </c>, <c>&gt;</c>),
    /// and holds a <c>:</c> after its first character followed by a space, a tab or the line's end
    /// (<c>title: T</c>, <c>"q": v</c>, <c>key:</c>). Prose such as <c>Note: text</c> has the shape too.
    /// </summary>
    private static bool HoldsKeyShapedLine(string text, int start, int end)
    {
        while (start < end)
        {
            var line = TextLines.Next(text, start);
            start = line.TerminatorEnd;
            var content = text.AsSpan(line.Start, Math.Min(line.ContentEnd, end) - line.Start);
            if (content.IsEmpty || char.IsWhiteSpace(content[0]) || content[0] is '#' or '>'
                || (content[0] is '-' or '*' or '+' && (content.Length == 1 || char.IsWhiteSpace(content[1]))))
            {
                continue;
            }

            for (var i = 1; i < content.Length; i++)
            {
                if (content[i] == ':' && (i + 1 == content.Length || content[i + 1] is ' ' or '\t'))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>U+FEFF, which a UTF-8 file may open with.</summary>
    private const char ByteOrderMark = (char)0xFEFF;

    /// <summary>Creates a document from frontmatter and a body.</summary>
    public OkfDocument(Frontmatter frontmatter, string body)
    {
        StoredFrontmatter = frontmatter;
        _body = body;
    }

    /// <summary>
    /// Parses a document from raw file text (OKF v0.3 §4, design §6.1 and §6.3).
    ///
    /// The frontmatter block opens with a first line that is exactly <c>---</c>
    /// and closes at the next such line; a line ends at LF, CRLF or a lone CR.
    /// If the first line is not exactly <c>---</c>, the entire text is the body
    /// and the frontmatter is empty. The block between the fences, line breaks
    /// included, is read as one YAML 1.2 stream with the core schema: exactly one
    /// document whose root is a mapping is the frontmatter (OKF v0.3 §4).
    /// An empty block, or one holding only blanks and comments, is refused. Directives and
    /// document markers that are not a line of exactly <c>---</c> are YAML
    /// there, and so is an indented <c>---</c>.
    /// </summary>
    /// <exception cref="DocumentParseException">
    /// The frontmatter block is unterminated, holds more than one YAML document,
    /// holds no YAML node, has a root that is not a mapping (a null root included), or is not valid
    /// YAML 1.2 or passes a bound of the reader (duplicate key, nesting depth,
    /// alias expansion, integer range, among others). When a line of the block
    /// is <c>---</c> followed by spaces or tabs, the unterminated, invalid-YAML and
    /// not-a-mapping messages name it.
    /// </exception>
    public static OkfDocument Parse(string text)
    {
        var kind = FrontmatterEnvelope.Find(text, out var envelope, out var blankFenceLine);
        if (kind == FrontmatterEnvelopeKind.None)
        {
            return new OkfDocument(new Frontmatter(), text);
        }

        // Names a `---` line followed by blanks, a fence until this lot: the likely
        // cause of an unterminated block, of a YAML error, or of a root that is no mapping
        // (a document marker there: a second document, or an empty one).
        var blankFence = blankFenceLine > 0
            ? $" (file line {blankFenceLine} is `---` followed by spaces or tabs, which does not close the frontmatter)"
            : string.Empty;
        if (kind == FrontmatterEnvelopeKind.Unterminated)
        {
            throw new DocumentParseException("Unterminated YAML frontmatter block" + blankFence);
        }

        YamlDocumentRead read;
        try
        {
            // The original text, its line breaks included: a block scalar ending the
            // frontmatter keeps its last line break. Error lines count from the first
            // line after the opening fence (golden-locked: validate-reserved.out).
            read = YamlReader.ReadSingle(text, envelope.BlockStart, envelope.BlockEnd);
        }
        catch (YamlParseException e)
        {
            throw new DocumentParseException($"Invalid YAML in frontmatter: {e.Message}{blankFence}");
        }

        var frontmatter = read switch
        {
            { Value: YamlMapping m } => Frontmatter.FromMapping(m),
            _ => throw new DocumentParseException("Frontmatter must be a YAML mapping" + blankFence),
        };

        return new OkfDocument(frontmatter, ExtractParsedBody(text, envelope))
        {
            HasFrontmatterBlock = true,
            FrontmatterTextLength = envelope.BlockEnd - envelope.BlockStart,
            YamlVersionDirective = read.VersionDirective,
            AliasCopiedNodes = read.AliasCopiedNodes,
            AliasCopiedCollections = read.AliasCopiedCollections,
            RetainedTagChars = read.RetainedTagChars,
            ParsedNodes = read.ParsedNodes,
            ParsedCollections = read.ParsedCollections,
            ParsedMappingEntries = read.ParsedMappingEntries,
            RetainedTags = read.RetainedTags,
        };
    }

    internal static string ExtractParsedBody(string text)
    {
        if (FrontmatterEnvelope.Find(text, out var envelope, out _) != FrontmatterEnvelopeKind.Found)
        {
            throw new DocumentParseException("The loaded concept's frontmatter block is unavailable");
        }

        return ExtractParsedBody(text, envelope);
    }

    private static string ExtractParsedBody(string text, FrontmatterEnvelope envelope)
    {
        var body = JoinBodyLines(text[envelope.BodyStart..], envelope.OpenTerminator);
        return body.StartsWith('\n') ? body[1..] : body;
    }

    /// <summary>
    /// <paramref name="raw"/>, the text after the closing fence, with its line breaks as LF and
    /// the last line's own line break dropped (a trailing blank line keeps the one before it):
    /// the form of <see cref="Body"/> (design §6.5, point 6). After an opening
    /// fence ending with a lone CR, a lone CR is a line break too (<see cref="TextLines"/>);
    /// in an LF or CRLF file it is kept as the character it is (<see cref="LfLines"/>).
    /// </summary>
    private static string JoinBodyLines(string raw, string openTerminator)
    {
        if (openTerminator != "\r")
        {
            return string.Join("\n", LfLines.Split(raw));
        }

        return string.Join("\n", TextLines.SplitSpans(raw).Select(line => raw[line.Start..line.ContentEnd]));
    }

    /// <summary>Like <see cref="Parse"/>, but returns <c>false</c> instead of throwing.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out OkfDocument? doc, [NotNullWhen(false)] out string? error)
    {
        try
        {
            doc = Parse(text);
            error = null;
            return true;
        }
        catch (DocumentParseException e)
        {
            doc = null;
            error = e.Message;
            return false;
        }
    }

    /// <summary>
    /// Serializes the document back to text: frontmatter delimited by
    /// <c>---</c>, a blank line, then the body (terminated by a newline).
    ///
    /// <see cref="Parse"/> followed by <see cref="Serialize"/> preserves
    /// frontmatter key order and the body (modulo trailing-newline
    /// normalization). A body ending in a lone CR is terminated by a CRLF, so that
    /// the CR stays part of it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is evictable. Use <see cref="MaterializeAsync"/> first.</exception>
    public string Serialize()
    {
        // Only the emitter's final line feed is removed: any other character .NET calls
        // white space (NEL, NBSP, U+3000...) is content of the last value.
        var fmText = StoredFrontmatter.AsMapping().ToYamlString().TrimEnd('\n');

        // A lone LF after a final CR would make a CRLF, which Parse reads as one line
        // break and drops, CR included.
        var body = Body;
        if (!body.EndsWith('\n'))
        {
            body += body.EndsWith('\r') ? "\r\n" : "\n";
        }
        return $"{FrontmatterDelim}\n{fmText}\n{FrontmatterDelim}\n\n{body}";
    }

    /// <summary>
    /// Producer-side validation: requires <c>type</c>, <c>title</c>, and
    /// <c>description</c> to all be present and non-empty.
    ///
    /// To check whether the document qualifies as a concept (§3.2), which requires a non-empty
    /// <c>type</c>, use <see cref="ValidateConformance"/>.
    /// </summary>
    /// <exception cref="DocumentValidationException">One or more required keys are missing or empty.</exception>
    public void Validate()
    {
        var missing = new List<string>();
        foreach (var key in Frontmatter.RequiredKeys)
        {
            var value = StoredFrontmatter.Get(key);
            if (value is null || value.IsEmptyValue)
            {
                missing.Add(key);
            }
        }

        if (missing.Count > 0)
        {
            throw new DocumentValidationException(
                $"Missing required frontmatter keys: {string.Join(", ", missing)}", missing);
        }
    }

    /// <summary>
    /// Validates that this document qualifies as a concept (OKF v0.3 §3.2): its frontmatter
    /// must contain a non-empty <c>type</c> field. Optional fields are not required.
    /// A file that fails this check does not itself make a bundle non-conformant (§11.1).
    /// </summary>
    /// <exception cref="DocumentValidationException"><c>type</c> is missing or empty.</exception>
    public void ValidateConformance()
    {
        if (!HasConformantType)
        {
            throw new DocumentValidationException("Missing required frontmatter keys: type", ["type"]);
        }
    }

    /// <summary>
    /// Whether the document carries a non-empty <c>type</c> (OKF v0.3 §3.2).
    /// In addition to the §11.2 absence rule, an empty mapping has no value for membership.
    /// </summary>
    internal bool HasConformantType => Frontmatter.Present(StoredFrontmatter.Get("type")) is not (null or YamlMapping { IsEmpty: true });

    /// <summary>
    /// Extracts all inline markdown links from <see cref="Body"/>, skipping
    /// fenced code blocks and inline code spans. Delegates to
    /// <see cref="LinkScanner.ExtractLinks(string)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is evictable. Use <see cref="MaterializeAsync"/> first.</exception>
    public IReadOnlyList<ConceptLink> Links()
    {
        using var body = ReadBody();
        return LinkScanner.ExtractLinks(body.Text);
    }

    /// <summary>
    /// Extracts numbered citation entries from the <c># Citations</c>
    /// section of <see cref="Body"/> (Appendix B.1, legacy). Delegates to
    /// <see cref="LinkScanner.ExtractCitations(string)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is evictable. Use <see cref="MaterializeAsync"/> first.</exception>
    public IReadOnlyList<Citation> Citations()
    {
        using var body = ReadBody();
        return LinkScanner.ExtractCitations(body.Text);
    }

    /// <summary>
    /// The concept's provenance sources with v0.2 consumer semantics: the
    /// frontmatter <c>sources</c> field (§5.1) when present, otherwise the
    /// legacy <c># Citations</c> body list mapped to <see cref="Source"/>s
    /// (Appendix B.1 sanctions this fallback for v0.1 documents). Each citation maps
    /// to a source with <see cref="Source.Resource"/> = its link target (or
    /// raw text) and <see cref="Source.Title"/> = its link text.
    /// </summary>
    /// <remarks>
    /// Not to be confused with <see cref="Frontmatter.Sources"/>, which reads
    /// only the literal frontmatter <c>sources</c> field and never falls back
    /// to <c># Citations</c>; use this method for consumer-facing reads and
    /// <see cref="Frontmatter.Sources"/> only when the frontmatter-only value
    /// is specifically what is needed.
    /// </remarks>
    /// <exception cref="InvalidOperationException">An evictable document requires the legacy citation fallback. Use <see cref="MaterializeAsync"/> first.</exception>
    public IReadOnlyList<Source> Sources()
    {
        var fromFrontmatter = StoredFrontmatter.Sources;
        if (fromFrontmatter.Count > 0)
        {
            return fromFrontmatter;
        }

        var citations = Citations();
        if (citations.Count == 0)
        {
            return [];
        }

        return citations
            .Select(c => new Source(Id: null, Resource: c.Target ?? c.Raw, Title: c.Text, Author: null, UsageCount: null, LastModified: null))
            .ToList();
    }

    /// <summary>
    /// <c>true</c> when <see cref="Sources"/> would fall back to the legacy
    /// <c># Citations</c> body list: the frontmatter <c>sources</c> field
    /// (§5.1) is absent or empty, but the body has a <c># Citations</c>
    /// section with at least one entry. Lets consumers (and the validator)
    /// flag documents still using the pre-v0.2 citation form instead of the
    /// <c>sources</c> field.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is evictable. Use <see cref="MaterializeAsync"/> first.</exception>
    public bool UsesLegacyCitations()
    {
        using var body = ReadBody();
        return UsesLegacyCitations(body.Text);
    }

    internal bool UsesLegacyCitations(ReadOnlySpan<char> body) =>
        StoredFrontmatter.Sources.Count == 0 && LinkScanner.ExtractCitations(body).Count > 0;

    /// <summary>
    /// Resolves the OKF v0.3 §10.3 sanctioned computation: the frontmatter
    /// <c>computation</c> path (§10.2) when readable, otherwise the first
    /// fenced code block in the <c>Computation</c> section in <see cref="Body"/>
    /// when <c>computation</c> is absent. The section starts at a top-level ATX
    /// heading of any level and ends at the next top-level heading of the same
    /// or higher level. A malformed <c>computation</c> yields neither a path nor
    /// inline code. An inline computation is unavailable if the Markdown container
    /// nesting limit was exceeded.
    /// </summary>
    /// <exception cref="InvalidOperationException">The computation requires inspecting the body of an evictable document. Use <see cref="ComputationAsync"/>.</exception>
    public SanctionedComputation Computation()
    {
        if (ComputationFromFrontmatter() is { } computation)
        {
            return computation;
        }

        using var body = ReadBody();
        return InlineComputation(body.Text);
    }

    /// <summary>Returns the §10.3 sanctioned computation, retrieving the body only for inline code.</summary>
    /// <exception cref="BundleVersionMismatchException">The evicted object needed for inline code changed or disappeared.</exception>
    /// <exception cref="IOException">Storage could not supply the evicted object needed for inline code.</exception>
    /// <exception cref="System.Text.DecoderFallbackException">The evicted object needed for inline code could not be decoded as UTF-8.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled its wait.</exception>
    public async ValueTask<SanctionedComputation> ComputationAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!HasEvictableBody)
        {
            return Computation();
        }

        return ComputationFromFrontmatter()
            ?? InlineComputation(await GetBodyAsync(ct).ConfigureAwait(false));
    }

    internal SanctionedComputation? ComputationFromFrontmatter()
    {
        var contract = StoredFrontmatter.ComputationContract;
        if (contract.HasMalformedComputation)
        {
            return default(SanctionedComputation);
        }

        if (contract.ComputationPath is { } path)
        {
            return new SanctionedComputation(ComputationSource.File, null, path);
        }

        return null;
    }

    private static SanctionedComputation InlineComputation(ReadOnlySpan<char> body) =>
        new(ComputationSource.Inline, ComputationExtractor.ExtractInline(body), null);

    /// <summary>
    /// Enumerates the §6.2 path-valued frontmatter fields present on this
    /// document, in a fixed order: the top-level <c>resource</c>, each
    /// <c>sources[i].resource</c> (labelled <c>sources[i].resource</c>), the
    /// §10.2 <c>computation</c>, <c>executor.resource</c>, and
    /// <c>attester.resource</c>, followed by <c>superseded_by</c> (OKF v0.3 §6.2).
    /// See <see cref="FrontmatterResourceKind.ScopeDescriptor"/> for the scope form.
    /// Only non-empty string values are included;
    /// a field absent from the frontmatter is simply omitted.
    /// </summary>
    public IReadOnlyList<FrontmatterResource> FrontmatterResources()
    {
        var result = new List<FrontmatterResource>();

        void AddIfPresent(string field, string? rawPath, bool isSource = false)
        {
            if (!string.IsNullOrEmpty(rawPath))
            {
                var kind = isSource ? FrontmatterResourceClassifier.SourceKindOf(rawPath) : FrontmatterResourceClassifier.KindOf(rawPath);
                result.Add(new FrontmatterResource(field, rawPath, kind));
            }
        }

        AddIfPresent("resource", StoredFrontmatter.Resource);

        // v0.3 §6.2/§11.2: a path label names the stored position, including ignored entries.
        foreach (var (index, item) in YamlValue.AsIndexedList(StoredFrontmatter.Get("sources")))
        {
            if (item is YamlMapping mapping)
            {
                AddIfPresent($"sources[{index}].resource", Frontmatter.Present(mapping.Get("resource"))?.AsDisplayString(), isSource: true);
            }
        }

        var contract = StoredFrontmatter.ComputationContract;
        AddIfPresent("computation", contract.ComputationPath);
        AddIfPresent("executor.resource", contract.Executor?.Resource);
        AddIfPresent("attester.resource", contract.Attester?.Resource);
        AddIfPresent("superseded_by", StoredFrontmatter.SupersededBy);

        return result;
    }

    /// <summary>
    /// Compares the frontmatter and body. Resident bodies compare by ordinal text.
    /// </summary>
    /// <remarks>
    /// Evictable bodies compare by key and loaded version. For versionless bodies the resident
    /// bytes must also match. Equality never reads from a provider. An evictable document
    /// compares unequal to any resident document, including its own materialized copy.
    /// </remarks>
    public bool Equals(OkfDocument? other) =>
        other is not null
        && (ReferenceEquals(this, other)
            || (StoredFrontmatter.Equals(other.StoredFrontmatter) && BodyEquals(other)));

    private bool BodyEquals(OkfDocument other)
    {
        if (HasEvictableBody || other.HasEvictableBody)
        {
            return _body is EvictableBodyCache.Slot a && other._body is EvictableBodyCache.Slot b
                && a.Key.Equals(b.Key) && a.Version == b.Version
                && (a.Version.Token is not null || a.Bytes!.AsSpan().SequenceEqual(b.Bytes));
        }

        if (_body is byte[] left && other._body is byte[] right)
        {
            return left.AsSpan().SequenceEqual(right);
        }

        if (_body is string && other._body is string)
        {
            return string.Equals((string)_body, (string)other._body, StringComparison.Ordinal);
        }

        if (_body is null || other._body is null)
        {
            return _body == other._body;
        }

        using var leftBody = ReadBody();
        using var rightBody = other.ReadBody();
        return leftBody.Text.SequenceEqual(rightBody.Text);
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as OkfDocument);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(
        StoredFrontmatter.GetHashCode(),
        _body switch
        {
            string body => body.GetHashCode(StringComparison.Ordinal),
            EvictableBodyCache.Slot { Version.Token: not null } slot => slot.Version.GetHashCode(),
            _ => _compactBodyHash,
        });
}

/// <summary>
/// The first non-blank line of a text when it is or looks like a fence
/// (<see cref="OkfDocument.FindFenceLikeLine"/>).
/// </summary>
/// <param name="Number">Its line number, from 1.</param>
/// <param name="Line">Its span in the text.</param>
/// <param name="Cause">Why it only looks like a fence, completing <c>line N …</c>; <see langword="null"/> when it is exactly <c>---</c>.</param>
internal readonly record struct FenceLikeLine(int Number, LineSpan Line, string? Cause)
{
    /// <summary>
    /// What is wrong, as one sentence naming the line, never quoting it: for line 1,
    /// <c>line 1 {cause}, so it opens no frontmatter; fix line 1 first</c>; for a later line,
    /// <c>line N is `---` after blank lines only</c> or <c>line N {cause} and comes after blank
    /// lines only</c>, then <c>, so it opens no frontmatter; if it is meant to open one, make the
    /// file start with it, as exactly `---`</c> (ruling R39: the lines before it may be Markdown
    /// on purpose, so removing them is not advised blindly). <see langword="null"/> for line 1
    /// exactly <c>---</c>, a fence.
    /// </summary>
    public string? Problem => (Number, Cause) switch
    {
        (1, null) => null,
        (1, _) => $"line 1 {Cause}, so it opens no frontmatter; fix line 1 first",
        (_, null) => $"line {Number} is `---` after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`",
        _ => $"line {Number} {Cause} and comes after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`",
    };
}
