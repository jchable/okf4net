// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using OKF4net.Internal;

namespace OKF4net.Yaml;

/// <summary>
/// Block-style YAML 1.2 emitter, defining this implementation's quoting
/// rules, escape sequences, indentation, and float formatting (design §6.4).
///
/// The emitter targets one property: re-parsing its output reproduces the
/// input value (<c>parse(emit(v)) == v</c>), with mapping key order and tags
/// preserved. It writes the values the reader builds, a tag in a form that
/// needs no directive (<see cref="FormatTag"/>), a collection key or an
/// over-long key as an explicit <c>? </c> key, with two exceptions, each refused
/// with a <see cref="YamlEmitException"/>: a tag that is neither a local tag nor a
/// URI with a scheme, which only a <c>%TAG</c> directive can express (the reader
/// keeps <c>!e!x</c> under <c>%TAG !e! x</c> as <c>x</c>); and a value whose text
/// would pass an output bound (<see cref="MaxRepeatedOutputChars"/> for what is
/// written again of one object, a long string an alias shares included;
/// <see cref="MaxOutputChars"/> for the whole text).
/// A value built in code that no reader would give back is refused the same way:
/// two keys of one mapping that YAML holds equal, or a tag the reader would not keep.
/// It writes no anchors or aliases. It is not intended to be byte-identical to
/// any other YAML writer.
///
/// <para>Known gap: a string holding a lone surrogate (half of a UTF-16 pair) is
/// written raw. YAML text is made of Unicode scalar values, which a lone
/// surrogate is not, so no escape can write it; the reader refuses the text,
/// and the library's UTF-8 encoder writes U+FFFD in its place on disk.</para>
/// </summary>
public static class YamlEmitter
{
    private const int IndentStep = 2;

    /// <summary>
    /// The nesting rule is the parser's, read from one place
    /// (<see cref="YamlLimits.MaxNestingDepth"/>): a node's depth is the number
    /// of collections, empty ones included, from the root down to and
    /// including it; the root collection has depth 1; a value nested deeper
    /// than the limit is refused with a catchable <see cref="YamlEmitException"/>
    /// rather than written. So, as far as nesting goes, a value the parser reads
    /// this emitter writes, and a value this emitter writes the parser reads
    /// back. It is also this emitter's stack guard: a pathologically deep
    /// <see cref="YamlValue"/> tree, however it was constructed, is refused
    /// before it can overflow the stack. On a thread too small for a value
    /// within the rule, the same exception is raised when
    /// <see cref="RuntimeHelpers.TryEnsureSufficientExecutionStack"/> reports no
    /// stack left (<see cref="YamlLimits.InsufficientStackMessage"/>).
    /// Reaching the refusal is errors-as-data on every caller's path — see
    /// <see cref="YamlEmitException"/>.
    /// </summary>
    private static void CheckDepth(int depth)
    {
        if (depth > YamlLimits.MaxNestingDepth)
        {
            throw new YamlEmitException(YamlLimits.NestingDepthExceededMessage);
        }

        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new YamlEmitException(YamlLimits.InsufficientStackMessage);
        }
    }

    /// <summary>
    /// Counts <paramref name="value"/> at <paramref name="depth"/> when it is
    /// an EMPTY collection, which is written inline (<c>[]</c>, <c>{}</c>)
    /// without recursing but is a collection all the same.
    /// </summary>
    private static void CheckInlineCollection(YamlValue value, int depth)
    {
        if (value is YamlMapping or YamlSequence)
        {
            CheckDepth(depth);
        }
    }

    /// <summary>
    /// The sharing rule: how many characters, at most, one emit writes for
    /// values it has already written (16 MiB). A <see cref="YamlValue"/> built
    /// in code can hold one object in several places: a collection
    /// (<see cref="YamlMapping"/> is mutable; an immutable
    /// <see cref="YamlSequence"/> is meant to be shared), or a string — the
    /// same <see cref="YamlString"/>, or several sharing one .NET string, as
    /// values or as mapping keys. This emitter writes no anchors or aliases,
    /// so it writes such a reuse again in full — re-parsing the text gives an
    /// equal value, since equality is structural. But reuse can multiply the
    /// output without bound: a chain of mappings each holding the next one
    /// under two keys doubles it per level (60 levels, 60 objects, 2^60
    /// leaves), one collection held by many slots multiplies it by their count,
    /// and so does one long string (a 1 000 000-character string held 3 000
    /// times: about 2 MB of value, 3 billion characters of text).
    ///
    /// So the emitter tracks, by reference, the non-empty collections and the
    /// .NET strings of at least <see cref="LongStringChars"/> characters it has
    /// written during the current emit. It counts the characters written while
    /// re-writing one of those collections (a reuse inside a reuse counted
    /// once) and every line holding one of those strings again outside such a
    /// collection, and refuses with a catchable <see cref="YamlEmitException"/>
    /// (<see cref="SharedOutputExceededMessage"/>) before writing the line that
    /// would take the count past this limit — never after. The limit is on the
    /// characters reuse writes, not on how fast the text grows: reuse that
    /// grows it only linearly is refused too once it writes that much (3 000 000
    /// slots alternating between two one-item sequences, about 24 MB of text, is
    /// refused, while the same value built from distinct sequences is written).
    ///
    /// What the rule does not count stays small: the first write of anything,
    /// and strings shorter than <see cref="LongStringChars"/>, which cost at
    /// most that much (plus indentation) per slot the value itself holds.
    /// Values the parser returns share only the scalars an alias copies (each
    /// copied collection is a new one), so the rule counts for them only a long
    /// string an alias repeats; reuse that stays small (one list under two keys) is
    /// written as before. A limit, rather than a refusal of every reuse, keeps
    /// that ordinary case working. Whatever the rule lets through, the text is
    /// still bounded by <see cref="MaxOutputChars"/>. A collection that holds
    /// itself is refused too, by whichever rule it reaches first: the nesting
    /// rule (<see cref="CheckDepth"/>) for a small cycle, this one when each
    /// level writes enough (more than about 16 KiB) to pass the limit before
    /// the nesting limit is reached. Reaching the refusal is errors-as-data on
    /// every caller's path, like the nesting refusal — see <see cref="YamlEmitException"/>.
    /// </summary>
    internal const int MaxRepeatedOutputChars = 16 * 1024 * 1024;

    /// <summary>
    /// The length from which a string written again counts for the sharing rule
    /// (<see cref="MaxRepeatedOutputChars"/>): 1 KiB. Shorter strings are reused
    /// all the time and legitimately — interned literals, one producer name in
    /// every stamp — and re-writing one costs at most this much output per slot
    /// the value allocated, so leaving them out keeps ordinary emits free of
    /// bookkeeping (no set lookup per scalar) at a bounded price, which
    /// <see cref="MaxOutputChars"/> caps in total. The price is also time: each
    /// slot is rendered anew, and a string that may be written plain is
    /// re-checked by the parser each time, so a value made of one short string
    /// held by millions of slots costs CPU in proportion to its text until the
    /// output rule refuses it — seconds, not a hang.
    /// </summary>
    internal const int LongStringChars = 1024;

    /// <summary>
    /// The output rule: the longest text one emit writes, in characters
    /// (256 MiB, 512 MB of UTF-16). Any value whose text would be longer is
    /// refused with a catchable <see cref="YamlEmitException"/>
    /// (<see cref="OutputSizeExceededMessage"/>) before the line that would pass
    /// it is written; a string longer than the limit is refused before any work
    /// on it, and quoting stops once past it. So the text can never outgrow the
    /// buffer (no <see cref="ArgumentOutOfRangeException"/> from it, which no
    /// caller's errors-as-data path catches), and memory is bounded by a small
    /// multiple of the limit, not by the shape of the value: the buffer and the
    /// final string, each at most the limit, plus, while one line is written, a
    /// few copies of its longest string (its quoted form, or the parser's check
    /// of one that may be plain) — a few GB at the very worst. That is a bound,
    /// not a guarantee the process has it: on a smaller heap, a value near the
    /// limit can still end in an <see cref="OutOfMemoryException"/>. The limit
    /// is a quarter of .NET's longest string, and orders of magnitude above any
    /// frontmatter: a value that large is not a legitimate concept header. It
    /// is the one place where a value the parser reads may be refused by the
    /// emitter, and only past a document of comparable size.
    /// </summary>
    internal const int MaxOutputChars = 256 * 1024 * 1024;

    /// <summary>The message of the sharing refusal, stating its constants.</summary>
    internal const string SharedOutputExceededMessage =
        "shared value limit exceeded: the emitter writes no anchors or aliases, so every reuse of a collection "
        + "or of a string of 1024 characters or more is written in full, and the reuses would write more than 16777216 characters";

    /// <summary>
    /// The refusal of a mapping built in code with two keys YAML holds equal (design §6.4,
    /// point 3); the second key follows, shown by <see cref="YamlKeyComparer.Display"/>.
    /// </summary>
    internal const string DuplicateKeysMessage = "mapping has duplicate keys: ";

    /// <summary>
    /// The refusal of a key whose equality with the other keys of its mapping cannot be
    /// decided: one that contains itself, or nests collections past the nesting rule.
    /// </summary>
    internal const string KeyTooLargeMessage = "mapping key too large to compare";

    /// <summary>
    /// The end of the refusal of a tag the reader would not give back (after
    /// <c>tag &lt;tag&gt; </c>): see <see cref="FormatTag"/>.
    /// </summary>
    internal const string UnwritableTagMessage =
        "cannot be written: only a local tag ('!' and a name) or a URI with a scheme, outside the core schema, reads back as a tag";

    /// <summary>
    /// The end of the refusal of a tag on a null, a boolean, an integer or a float (after
    /// <c>tag &lt;tag&gt; on a scalar that is not a string: </c>): the reader builds a
    /// tagged scalar as text, so the value would not read back.
    /// </summary>
    internal const string TaggedNonStringMessage = "a tagged scalar reads back as a string";

    /// <summary>The message of the output refusal, stating its constant.</summary>
    internal const string OutputSizeExceededMessage =
        "output size limit exceeded: the text would be longer than 268435456 characters";

    /// <summary>
    /// The output limit of a text shown rather than written (ruling R31), in characters: 4 MiB.
    /// A value nested deep around many scalars is written with twice its depth in indentation
    /// for each of them, so about 50 KB of valid YAML, within every bound of the reader, takes
    /// some 50 MB of text. Nothing refuses it on read (no refusal of valid YAML is added for
    /// it), and a write keeps the file's own text (the targeted edit), so what shows it bounds
    /// it: <c>okf_read_concept</c>'s frontmatter block (<see cref="EmitEscapingInvisible"/>) and
    /// <c>okf-render</c>'s structured frontmatter values, one budget per page, under
    /// a site-wide one of 64 MiB (<see cref="EmitForDisplay"/>, ruling R36), each
    /// showing its "not shown" note past it.
    /// </summary>
    internal const int MaxDisplayChars = 4 * 1024 * 1024;

    /// <summary>The message of the refusal of <see cref="MaxDisplayChars"/>, stating its constant.</summary>
    internal const string DisplaySizeExceededMessage =
        "display size limit exceeded: the text shown would be longer than 4194304 characters";

    /// <summary>
    /// One emit's output and its bookkeeping for the sharing rule
    /// (<see cref="MaxRepeatedOutputChars"/>) and the output rule
    /// (<see cref="MaxOutputChars"/>). Every line goes through
    /// <see cref="WriteLine"/>, which checks both before appending.
    /// </summary>
    private sealed class EmitState(int maxRepeatedChars, int maxOutputChars, bool escapeInvisible)
    {
        /// <summary>Whether strings holding an <see cref="IsInvisibleOrBreaking"/> character are quoted with it escaped (<see cref="EmitEscapingInvisible"/>).</summary>
        public bool EscapeInvisible => escapeInvisible;

        /// <summary>
        /// The non-empty collections and long strings written so far, by
        /// reference: equality is structural, sharing is not. Created on first
        /// use, so a scalar emit allocates nothing for it.
        /// </summary>
        private HashSet<object>? _written;

        /// <summary>How many collections being re-written enclose the current one (0 outside any).</summary>
        private int _repeatDepth;

        /// <summary>The output length when the outermost re-written collection was entered.</summary>
        private int _repeatStart;

        /// <summary>Characters counted so far, outside the re-written collection being written, if any.</summary>
        private long _repeatedChars;

        public StringBuilder Output { get; } = new();

        /// <summary>The output limit this emit enforces (<see cref="YamlEmitter.MaxOutputChars"/> in production).</summary>
        public int OutputLimit => maxOutputChars;

        /// <summary>
        /// Characters of tags written so far through a handle (<c>!name</c>, <c>!!name</c>),
        /// counted as the reader counts them against <see cref="YamlLimits.MaxResolvedTagChars"/>:
        /// the tag's resolved length.
        /// </summary>
        public long ShorthandTagChars { get; set; }

        private YamlKeyInterner? _keys;

        /// <summary>
        /// The integers of the keys that are not untagged strings, for the duplicate-key
        /// rule: one interner per emit, so a key met in several mappings, or a shared
        /// subtree of one, is read once. Created on first use.
        /// </summary>
        public YamlKeyInterner Keys => _keys ??= new YamlKeyInterner(int.MaxValue);

        /// <summary>Records <paramref name="collection"/> as entered; returns whether it was written before.</summary>
        public bool Enter(YamlValue collection)
        {
            _written ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
            if (_written.Add(collection))
            {
                return false;
            }

            if (_repeatDepth++ == 0)
            {
                _repeatStart = Output.Length;
            }

            return true;
        }

        /// <summary>Records leaving a collection <see cref="Enter"/> answered <paramref name="repeated"/> for.</summary>
        public void Leave(bool repeated)
        {
            if (repeated && --_repeatDepth == 0)
            {
                _repeatedChars += Output.Length - _repeatStart;
            }
        }

        /// <summary>
        /// Whether <paramref name="value"/> is a string of at least
        /// <see cref="LongStringChars"/> characters whose .NET string this emit
        /// already wrote; records it otherwise.
        /// </summary>
        public bool IsRepeatedLongString(YamlValue value)
        {
            if (value is not YamlString { Value: { Length: >= LongStringChars } s })
            {
                return false;
            }

            _written ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
            return !_written.Add(s);
        }

        /// <summary>
        /// Writes <c>pad key marker[ scalar]\n</c> (a header line when
        /// <paramref name="scalar"/> is null) after checking that it passes
        /// neither limit. The line counts for the sharing rule when it is
        /// inside a re-written collection, or holds a repeated long string
        /// (<paramref name="repeatedLongString"/>).
        /// </summary>
        public void WriteLine(string pad, string? key, char marker, string? scalar, bool repeatedLongString)
        {
            var length = (long)pad.Length + (key?.Length ?? 0) + 2 + (scalar is null ? 0 : 1 + scalar.Length);
            if (Output.Length + length > maxOutputChars)
            {
                throw new YamlEmitException(OutputSizeExceededMessage);
            }

            if (_repeatDepth > 0 || repeatedLongString)
            {
                var inCollection = _repeatDepth > 0 ? Output.Length - _repeatStart : 0;
                if (_repeatedChars + inCollection + length > maxRepeatedChars)
                {
                    throw new YamlEmitException(SharedOutputExceededMessage);
                }

                if (_repeatDepth == 0)
                {
                    _repeatedChars += length;
                }
            }

            Output.Append(pad).Append(key).Append(marker);
            if (scalar is not null)
            {
                Output.Append(' ').Append(scalar);
            }

            Output.Append('\n');
        }
    }

    /// <summary>
    /// Emits a value as YAML text (always ends with "\n").
    /// </summary>
    /// <exception cref="YamlEmitException">
    /// <paramref name="value"/> nests collections deeper than the parser's
    /// limit (<see cref="CheckDepth"/>), reuses collections or long strings so
    /// much that writing each reuse in full passes
    /// <see cref="MaxRepeatedOutputChars"/>, or would be written as a text
    /// longer than <see cref="MaxOutputChars"/>.
    /// </exception>
    public static string Emit(YamlValue value) => EmitWithLimits(value, MaxRepeatedOutputChars, MaxOutputChars);

    /// <summary>
    /// <see cref="Emit(YamlValue)"/> with the two limits as parameters, so tests
    /// can reach them with small values. The refusal messages still state the
    /// production constants.
    /// </summary>
    internal static string EmitWithLimits(YamlValue value, int maxRepeatedChars, int maxOutputChars) =>
        EmitWithLimits(value, maxRepeatedChars, maxOutputChars, escapeInvisible: false);

    /// <summary>
    /// <see cref="Emit(YamlValue)"/> for text shown to a reader rather than
    /// written to disk (#256: the frontmatter <c>okf_read_concept</c> shows,
    /// hence the context provider's injection): every string, value or key,
    /// holding a character <see cref="IsInvisibleOrBreaking"/> accepts is
    /// double-quoted, never plain, with each such character written as a
    /// <c>\uXXXX</c> escape, so nothing invisible, reordering or line-breaking
    /// is left raw in the text. The tag characters U+E0000–U+E007F, outside the
    /// BMP (a surrogate pair, <see cref="ModelText.IsTagPair"/>: invisible, and
    /// read by a model as the ASCII they mirror), are quoted the same way and
    /// written as a <c>\UXXXXXXXX</c> escape (ruling R32); no other character
    /// outside the BMP is escaped. The reader decodes those escapes, so the
    /// round trip stays exact (<c>parse(emit(v)) == v</c>). A written tag is
    /// ASCII (<see cref="FormatTag"/>), so it holds no such character.
    /// <see cref="Emit(YamlValue)"/>, what every writer to disk uses, does not
    /// take this option.
    /// </summary>
    /// <exception cref="YamlEmitException">
    /// As for <see cref="Emit(YamlValue)"/>, but the whole text is limited to
    /// <see cref="MaxDisplayChars"/> (<see cref="DisplaySizeExceededMessage"/>).
    /// </exception>
    internal static string EmitEscapingInvisible(YamlValue value) =>
        EmitForDisplay(value, MaxDisplayChars, escapeInvisible: true);

    /// <summary>
    /// <see cref="Emit(YamlValue)"/> for a text shown, whose length is limited to
    /// <paramref name="maxChars"/>, at most <see cref="MaxDisplayChars"/> (a caller showing
    /// several values passes what is left of that budget). A text past it is refused with
    /// <see cref="DisplaySizeExceededMessage"/>; every other refusal is <see cref="Emit(YamlValue)"/>'s.
    /// </summary>
    /// <exception cref="YamlEmitException">As described.</exception>
    internal static string EmitForDisplay(YamlValue value, int maxChars, bool escapeInvisible = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxChars);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxChars, MaxDisplayChars);
        try
        {
            return EmitWithLimits(value, MaxRepeatedOutputChars, maxChars, escapeInvisible);
        }
        catch (YamlEmitException e) when (e.Message.EndsWith(OutputSizeExceededMessage, StringComparison.Ordinal))
        {
            // The output rule under the display limit: say which limit it was.
            throw new YamlEmitException(DisplaySizeExceededMessage);
        }
    }

    /// <summary>
    /// Whether <paramref name="c"/> is a BMP character <see cref="EmitEscapingInvisible"/>
    /// escapes: a C0 control; a C1 control (U+0080–U+009F, NEL included); the
    /// soft hyphen U+00AD; a bidi control (U+061C, U+200E/U+200F,
    /// U+202A–U+202E, U+2066–U+2069); a zero-width or invisible character
    /// (U+180E, U+200B–U+200D, U+2060–U+2064, U+FEFF); a line or paragraph
    /// separator (U+2028, U+2029).
    /// </summary>
    internal static bool IsInvisibleOrBreaking(char c) => (int)c switch
    {
        < 0x20 => true,
        >= 0x80 and <= 0x9F => true,
        0xAD or 0x61C or 0x180E or 0xFEFF => true,
        >= 0x200B and <= 0x200F => true,
        >= 0x2028 and <= 0x202E => true,
        >= 0x2060 and <= 0x2064 => true,
        >= 0x2066 and <= 0x2069 => true,
        _ => false,
    };

    private static string EmitWithLimits(YamlValue value, int maxRepeatedChars, int maxOutputChars, bool escapeInvisible)
    {
        var state = new EmitState(maxRepeatedChars, maxOutputChars, escapeInvisible);
        switch (value)
        {
            case YamlMapping or YamlSequence when !IsInline(value):
                // A tagged root collection: `--- <tag>` on the first line (plan decision 4), the
                // block below it at column 0. In a frontmatter this line sits inside the fences:
                // only a line of exactly `---` is a fence (design §6.3).
                if (WrittenTag(value, state) is { } rootTag)
                {
                    state.WriteLine("", "--", '-', rootTag, false);
                }

                if (value is YamlMapping m)
                {
                    EmitMapping(m, 0, 1, state);
                }
                else
                {
                    EmitSequence((YamlSequence)value, 0, 1, state);
                }

                break;
            default:
                CheckInlineCollection(value, 1);
                var text = Inline(value, state);
                if ((long)text.Length + 1 > maxOutputChars)
                {
                    throw new YamlEmitException(OutputSizeExceededMessage);
                }

                state.Output.Append(text).Append('\n');
                break;
        }

        return state.Output.ToString();
    }

    /// <summary>Whether <paramref name="value"/> is written on one line: anything but a non-empty collection.</summary>
    private static bool IsInline(YamlValue value) => value is not (YamlMapping { IsEmpty: false } or YamlSequence { Items.Count: > 0 });

    /// <summary>Emits a non-empty mapping, at depth <paramref name="depth"/>, in block style.</summary>
    private static void EmitMapping(YamlMapping map, int indent, int depth, EmitState state)
    {
        CheckDepth(depth);
        var repeated = state.Enter(map);

        // A mapping written again was checked the first time (and a shared one may be
        // written many times: the check must not multiply with it).
        if (!repeated)
        {
            RefuseDuplicateKeys(map, state);
        }

        var pad = new string(' ', indent);
        foreach (var (key, value) in map.Entries)
        {
            var keyText = EmitKey(key, state, out var explicitKey);
            var repeatedKey = state.IsRepeatedLongString(key);
            if (explicitKey)
            {
                // `? ` and the key, then the value after a bare `:` (design §6.4, point 4).
                EmitExplicitKey(key, keyText, pad, indent, depth, repeatedKey, state);
                keyText = null;
                repeatedKey = false;
            }

            EmitNode(pad, keyText, ':', value, indent, depth, repeatedKey, state);
        }

        state.Leave(repeated);
    }

    /// <summary>
    /// Writes <c>pad key marker</c> and <paramref name="value"/> after it: a non-empty
    /// collection as a header line (holding its tag, if any) then a block at
    /// <paramref name="indent"/> plus two, anything else on the line itself.
    /// <paramref name="depth"/> is that of the collection holding the value.
    /// </summary>
    private static void EmitNode(string pad, string? key, char marker, YamlValue value, int indent, int depth, bool repeatedKey, EmitState state)
    {
        switch (value)
        {
            case YamlMapping m when !m.IsEmpty:
                state.WriteLine(pad, key, marker, WrittenTag(m, state), repeatedKey);
                EmitMapping(m, indent + IndentStep, depth + 1, state);
                break;
            case YamlSequence s when s.Items.Count > 0:
                state.WriteLine(pad, key, marker, WrittenTag(s, state), repeatedKey);
                EmitSequence(s, indent + IndentStep, depth + 1, state);
                break;
            default:
                CheckInlineCollection(value, depth + 1);
                var repeatedValue = state.IsRepeatedLongString(value);
                state.WriteLine(pad, key, marker, Inline(value, state), repeatedKey || repeatedValue);
                break;
        }
    }

    /// <summary>Emits a non-empty sequence, at depth <paramref name="depth"/>, in block style.</summary>
    private static void EmitSequence(YamlSequence seq, int indent, int depth, EmitState state)
    {
        CheckDepth(depth);
        var repeated = state.Enter(seq);

        var pad = new string(' ', indent);
        foreach (var item in seq.Items)
        {
            EmitNode(pad, null, '-', item, indent, depth, false, state);
        }

        state.Leave(repeated);
    }

    /// <summary>
    /// Emits a scalar (or an empty collection) inline. Non-empty collections
    /// never reach here in block context; as a defensive fallback both render
    /// as "[]" (not "{}" for a non-empty mapping) if they somehow do. A string
    /// is refused rather than rendered past <paramref name="maxOutputChars"/>.
    /// </summary>
    private static string EmitScalar(YamlValue value, int maxOutputChars, bool escapeInvisible) => value switch
    {
        YamlNull => "null",
        YamlBool { Value: true } => "true",
        YamlBool { Value: false } => "false",
        YamlInt i => i.Value.ToString(CultureInfo.InvariantCulture),
        YamlFloat f => FormatFloat(f.Value),
        YamlString s => EmitString(s.Value, maxOutputChars, escapeInvisible),
        YamlSequence { Items.Count: 0 } => "[]",
        YamlMapping { IsEmpty: true } => "{}",
        YamlSequence or YamlMapping => "[]",
        _ => throw new InvalidOperationException($"unreachable YamlValue kind: {value.GetType()}"),
    };

    /// <summary>A value written on one line (<see cref="IsInline"/>), its tag first when it has one.</summary>
    private static string Inline(YamlValue value, EmitState state)
    {
        var tag = WrittenTag(value, state);
        var text = EmitScalar(value, state.OutputLimit, state.EscapeInvisible);
        return tag is null ? text : tag + " " + text;
    }

    /// <summary>
    /// The written form of <paramref name="value"/>'s tag (<see cref="FormatTag"/>), or
    /// <see langword="null"/> when it has none. A tag on a null, a boolean, an integer or a
    /// float is refused: the reader builds a tagged scalar as a <see cref="YamlString"/>
    /// (design §6.2), so such a value would not read back.
    /// </summary>
    private static string? WrittenTag(YamlValue value, EmitState state)
    {
        if (value.Tag is not { } tag)
        {
            return null;
        }

        if (value is not (YamlString or YamlSequence or YamlMapping))
        {
            throw new YamlEmitException($"tag {ShownTag(tag)} on a scalar that is not a string: {TaggedNonStringMessage}");
        }

        return FormatTag(tag, state);
    }

    /// <summary>A tag as a refusal message shows it: as <see cref="YamlKeyComparer.Display"/> shows a key's tag.</summary>
    private static string ShownTag(string tag) => YamlKeyComparer.Escape(tag, YamlKeyComparer.ShownKeyLength);

    /// <summary>
    /// Writes a resolved tag in a form that needs no directive (design §6.4, point 2), which
    /// the reader resolves back to the same tag: <c>!name</c> for a local tag, <c>!!name</c>
    /// for <c>tag:yaml.org,2002:name</c>, <c>!&lt;uri&gt;</c> for any other tag that is a URI
    /// with a scheme. A character a shorthand (<c>ns-tag-char</c>) or a verbatim tag
    /// (<c>ns-uri-char</c>) cannot hold raw is written as the <c>%XX</c> escapes of its UTF-8
    /// bytes, <c>%</c> itself included; the reader decodes them. So a written tag is ASCII.
    /// <para>The reader bounds the characters of tags it resolves through a handle
    /// (<see cref="YamlLimits.MaxResolvedTagChars"/>); a verbatim tag does not count. Once
    /// the shorthands of one emit would pass that bound, the rest are written verbatim
    /// (<c>!&lt;!name&gt;</c>, <c>!&lt;tag:yaml.org,2002:name&gt;</c>), so the text still
    /// reads back.</para>
    /// </summary>
    /// <exception cref="YamlEmitException">
    /// The tag is one the reader would not give back: empty, the non-specific <c>!</c>, one
    /// of the core schema's seven tags (the reader applies it and keeps no tag), or neither
    /// a local tag nor a URI with a scheme (only a <c>%TAG</c> directive could write it, as
    /// <c>!e!x</c> under <c>%TAG !e! x</c>), or a tag holding a lone surrogate.
    /// </exception>
    private static string FormatTag(string tag, EmitState state)
    {
        var core = YamlCoreSchema.IsCoreTag(tag);
        var local = tag.Length > 1 && tag[0] == '!';
        var yamlOrg = !core && tag.Length > YamlCoreSchema.TagPrefix.Length && tag.StartsWith(YamlCoreSchema.TagPrefix, StringComparison.Ordinal);
        if (local || yamlOrg)
        {
            if (state.ShorthandTagChars + tag.Length <= YamlLimits.MaxResolvedTagChars)
            {
                var suffix = local ? tag.AsSpan(1) : tag.AsSpan(YamlCoreSchema.TagPrefix.Length);
                if (PercentEncode(suffix, tagChars: true) is { } shorthand)
                {
                    state.ShorthandTagChars += tag.Length;
                    return (local ? "!" : "!!") + shorthand;
                }
            }
        }
        else if (core || !HasScheme(tag))
        {
            throw new YamlEmitException($"tag {ShownTag(tag)} {UnwritableTagMessage}");
        }

        return PercentEncode(tag, tagChars: false) is { } uri
            ? "!<" + uri + ">"
            : throw new YamlEmitException($"tag {ShownTag(tag)} {UnwritableTagMessage}");
    }

    /// <summary>
    /// Whether <paramref name="tag"/> starts with a URI scheme (RFC 3986: a letter, then
    /// letters, digits, <c>+</c>, <c>-</c> or <c>.</c>, then <c>:</c>), the form the reader
    /// requires of a verbatim tag that is not local.
    /// </summary>
    private static bool HasScheme(string tag)
    {
        if (tag.Length < 2 || !char.IsAsciiLetter(tag[0]))
        {
            return false;
        }

        for (var i = 1; i < tag.Length; i++)
        {
            var c = tag[i];
            if (c == ':')
            {
                return true;
            }

            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="text"/> with every character that is not a tag character
    /// (<paramref name="tagChars"/>) or a URI character, and every <c>%</c>, written as the
    /// <c>%XX</c> escapes of its UTF-8 bytes. <see langword="null"/> when the text holds a
    /// lone surrogate, which has no UTF-8 form.
    /// </summary>
    private static string? PercentEncode(ReadOnlySpan<char> text, bool tagChars)
    {
        var written = new StringBuilder(text.Length);
        Span<byte> bytes = stackalloc byte[4];
        var i = 0;
        while (i < text.Length)
        {
            if (Rune.DecodeFromUtf16(text[i..], out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                return null;
            }

            i += consumed;
            var c = rune.Value;
            if (c != '%' && (tagChars ? YamlScanner.IsTagChar(c) : YamlScanner.IsUriChar(c)))
            {
                written.Append((char)c);
                continue;
            }

            var length = rune.EncodeToUtf8(bytes);
            for (var b = 0; b < length; b++)
            {
                written.Append('%').Append(bytes[b].ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return written.ToString();
    }

    /// <summary>
    /// Refuses <paramref name="map"/> when two of its keys are equal as YAML holds keys equal
    /// (design §6.4, point 3; the comparator of <see cref="YamlKeyComparer"/>, as the reader
    /// refuses them). Untagged string keys, the usual case, are compared as text, without
    /// building any canonical form; every other key by its integer from the emit's
    /// <see cref="YamlKeyInterner"/>, so the work stays linear however keys nest or share.
    /// An untagged string never equals another kind of key, so the two sets never meet.
    /// </summary>
    private static void RefuseDuplicateKeys(YamlMapping map, EmitState state)
    {
        var entries = map.Entries;
        if (entries.Count < 2)
        {
            return;
        }

        HashSet<string>? strings = null;
        HashSet<int>? others = null;
        foreach (var (key, _) in entries)
        {
            bool added;
            if (key is YamlString { Tag: null } s)
            {
                added = (strings ??= new HashSet<string>(entries.Count, StringComparer.Ordinal)).Add(s.Value);
            }
            else
            {
                if (!state.Keys.TryGetId(key, out var id))
                {
                    throw new YamlEmitException(KeyTooLargeMessage);
                }

                added = (others ??= []).Add(id);
            }

            if (!added)
            {
                throw new YamlEmitException(DuplicateKeysMessage + YamlKeyComparer.Display(key));
            }
        }
    }

    /// <summary>
    /// Emits a float scalar: special tokens for non-finite values, otherwise
    /// the shortest round-tripping representation (see <see cref="DebugFormat"/>)
    /// with a "." guaranteed to be present so the value re-parses as a float
    /// rather than a string.
    /// </summary>
    internal static string FormatFloat(double f)
    {
        if (double.IsNaN(f))
        {
            return ".nan";
        }

        if (double.IsPositiveInfinity(f))
        {
            return ".inf";
        }

        if (double.IsNegativeInfinity(f))
        {
            return "-.inf";
        }

        var s = DebugFormat(f);
        if (s.Contains('.'))
        {
            return s;
        }

        var eIdx = s.IndexOf('e');
        return eIdx >= 0
            ? string.Concat(s.AsSpan(0, eIdx), ".0", s.AsSpan(eIdx))
            : s + ".0";
    }

    /// <summary>
    /// Renders the shortest round-tripping decimal digit sequence in plain
    /// decimal notation with a forced fractional digit (e.g. <c>1.0</c>) when
    /// the magnitude is in the "general format" range
    /// (<c>1e-4 &lt;= |f| &lt; 1e16</c>, or exactly zero), and in lowercase
    /// exponential notation with no forced fractional digit (e.g. <c>1e30</c>)
    /// otherwise. Used for the float <c>Debug</c>-style rendering this emitter
    /// targets.
    /// </summary>
    private static string DebugFormat(double f)
    {
        var negative = double.IsNegative(f);
        var abs = Math.Abs(f);
        var (digits, exp) = abs == 0.0 ? ("0", 0) : DecomposeShortest(abs);
        var sign = negative ? "-" : "";
        var useDecimal = abs == 0.0 || (abs >= 1e-4 && abs < 1e16);

        if (useDecimal)
        {
            var (intPart, fracPart) = PlaceDecimalPoint(digits, exp + 1);
            if (fracPart.Length == 0)
            {
                fracPart = "0"; // Debug forces at least one fractional digit.
            }

            return $"{sign}{intPart}.{fracPart}";
        }

        var mantissa = digits.Length > 1 ? $"{digits[0]}.{digits[1..]}" : digits;
        return $"{sign}{mantissa}e{exp.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// The plain <c>Display</c>-style rendering used by
    /// <see cref="YamlValue.AsDisplayString"/>: like <see cref="DebugFormat"/>
    /// but always plain decimal notation (never scientific, regardless of
    /// magnitude) and no forced fractional digit (e.g. <c>3</c>, not <c>3.0</c>).
    /// </summary>
    internal static string FormatDisplayFloat(double f)
    {
        if (double.IsNaN(f))
        {
            return "NaN";
        }

        if (double.IsPositiveInfinity(f))
        {
            return "inf";
        }

        if (double.IsNegativeInfinity(f))
        {
            return "-inf";
        }

        var negative = double.IsNegative(f);
        var abs = Math.Abs(f);
        var (digits, exp) = abs == 0.0 ? ("0", 0) : DecomposeShortest(abs);
        var (intPart, fracPart) = PlaceDecimalPoint(digits, exp + 1);
        var sign = negative ? "-" : "";
        return fracPart.Length == 0 ? $"{sign}{intPart}" : $"{sign}{intPart}.{fracPart}";
    }

    /// <summary>
    /// Splits a significant-digit string at <paramref name="pointPos"/>
    /// (counted from the left, may be outside <c>[0, digits.Length]</c>),
    /// padding with zeros as needed, to render plain (non-exponential)
    /// decimal notation.
    /// </summary>
    private static (string IntPart, string FracPart) PlaceDecimalPoint(string digits, int pointPos)
    {
        if (pointPos <= 0)
        {
            return ("0", new string('0', -pointPos) + digits);
        }

        if (pointPos >= digits.Length)
        {
            return (digits + new string('0', pointPos - digits.Length), "");
        }

        return (digits[..pointPos], digits[pointPos..]);
    }

    /// <summary>
    /// Decomposes a positive finite <paramref name="absValue"/> into its
    /// shortest round-tripping significant digits and a decimal exponent,
    /// such that the value equals <c>digits[0].digits[1..] * 10^exponent</c>.
    /// Relies on .NET's default (culture-invariant) <see cref="double.ToString()"/>
    /// already being the shortest round-tripping representation (true since
    /// .NET Core 3.0), just re-normalized here since .NET's own choice of
    /// decimal vs. scientific notation, and exponent padding, differ from the
    /// format this emitter targets.
    /// </summary>
    private static (string Digits, int Exponent) DecomposeShortest(double absValue)
    {
        var s = absValue.ToString(CultureInfo.InvariantCulture);
        var exp = 0;
        var eIdx = s.IndexOfAny(['E', 'e']);
        var mantissa = s;
        if (eIdx >= 0)
        {
            mantissa = s[..eIdx];
            exp = int.Parse(s[(eIdx + 1)..], CultureInfo.InvariantCulture);
        }

        var dotIdx = mantissa.IndexOf('.');
        var intPart = dotIdx >= 0 ? mantissa[..dotIdx] : mantissa;
        var fracPart = dotIdx >= 0 ? mantissa[(dotIdx + 1)..] : "";

        var allDigits = intPart + fracPart;
        var pointPos = intPart.Length;

        var firstNonZero = 0;
        while (firstNonZero < allDigits.Length && allDigits[firstNonZero] == '0')
        {
            firstNonZero++;
        }

        if (firstNonZero == allDigits.Length)
        {
            return ("0", 0); // absValue was zero (shouldn't normally reach here).
        }

        var lastNonZero = allDigits.Length - 1;
        while (lastNonZero > firstNonZero && allDigits[lastNonZero] == '0')
        {
            lastNonZero--;
        }

        var digits = allDigits[firstNonZero..(lastNonZero + 1)];
        var exponent = pointPos - firstNonZero - 1 + exp;
        return (digits, exponent);
    }

    /// <summary>Emits a string as a plain scalar when safe, otherwise double-quoted.</summary>
    private static string EmitString(string s, int maxOutputChars, bool escapeInvisible)
    {
        CheckStringLength(s, maxOutputChars);
        return IsSafePlain(s, escapeInvisible) ? s : DoubleQuote(s, maxOutputChars, escapeInvisible);
    }

    /// <summary>
    /// Refuses, before any work on it, a string longer than the whole text may
    /// be (<paramref name="maxOutputChars"/>, <see cref="MaxOutputChars"/> in
    /// production): it could never be written, and quoting it could take more
    /// memory than the text itself.
    /// </summary>
    private static void CheckStringLength(string s, int maxOutputChars)
    {
        if (s.Length > maxOutputChars)
        {
            throw new YamlEmitException(OutputSizeExceededMessage);
        }
    }

    /// <summary>
    /// Emits a mapping key. A non-string scalar key, and a string key that
    /// <see cref="IsSafePlain"/> rejects, come out exactly as the same value would.
    /// A string key that <see cref="IsSafePlain"/> accepts is still written
    /// double-quoted, with the same escapes as a quoted value, when the reader
    /// would not read the line <c>key: v</c> as that key and that value
    /// (<see cref="IsSafePlainKey"/>): the reader decides, so the rule cannot
    /// drift from it. Keys that read back stay plain (<c>a[b]</c>, <c>a"b"c</c>),
    /// as do ordinary keys.
    ///
    /// <para><paramref name="explicitKey"/> is set when the key must be written
    /// after <c>? </c> (design §6.4, point 4): a collection (the text returned is
    /// then <see langword="null"/> for a non-empty one, <c>[]</c> or <c>{}</c> for
    /// an empty one), or a string whose text would be longer than the 1 024
    /// characters YAML allows an implicit key
    /// (<see cref="YamlLimits.MaxImplicitKeyLength"/>, counted in code points
    /// as the reader counts them, the key's tag and the space after it
    /// included); such a string is written plain when <see cref="IsSafePlain"/>
    /// accepts it, double-quoted otherwise. A tag comes first, written by
    /// <see cref="FormatTag"/> (<c>!t k: v</c>).</para>
    /// </summary>
    private static string? EmitKey(YamlValue key, EmitState state, out bool explicitKey)
    {
        explicitKey = false;
        switch (key)
        {
            case YamlMapping { IsEmpty: false } or YamlSequence { Items.Count: > 0 }:
                explicitKey = true;
                return null;
            case YamlMapping or YamlSequence:
                explicitKey = true;
                return Inline(key, state);
            case YamlString { Value: var s }:
                // One IsSafePlain call: a key it rejects is quoted like a value, one it
                // accepts stays plain unless it does not read back as a key.
                CheckStringLength(s, state.OutputLimit);
                var tag = WrittenTag(key, state);
                var tagLength = tag is null ? 0 : tag.Length + 1;
                var plain = IsSafePlain(s, state.EscapeInvisible);
                var fitsImplicit = tagLength + CodePoints(s) <= YamlLimits.MaxImplicitKeyLength;
                if (plain && fitsImplicit && IsSafePlainKey(s))
                {
                    return tag is null ? s : tag + " " + s;
                }

                var text = plain && !fitsImplicit ? s : DoubleQuote(s, state.OutputLimit, state.EscapeInvisible);
                explicitKey = tagLength + CodePoints(text) > YamlLimits.MaxImplicitKeyLength;
                return tag is null ? text : tag + " " + text;
            default:
                return Inline(key, state);
        }
    }

    /// <summary>
    /// Writes the <c>? </c> part of an explicit key at <paramref name="pad"/>: a scalar (or an
    /// empty collection) after <c>? </c>, a non-empty collection as a block at the entry's
    /// indentation plus two whose first line follows <c>? </c> (<c>? - a</c>, then <c>  - b</c>),
    /// or, when the collection has a tag, follows a line <c>? &lt;tag&gt;</c>.
    /// The value follows after a bare <c>:</c>, written by the caller.
    /// </summary>
    private static void EmitExplicitKey(YamlValue key, string? keyText, string pad, int indent, int depth, bool repeatedKey, EmitState state)
    {
        if (IsInline(key))
        {
            CheckInlineCollection(key, depth + 1);
            state.WriteLine(pad, null, '?', keyText, repeatedKey);
            return;
        }

        var tag = WrittenTag(key, state);
        if (tag is not null)
        {
            state.WriteLine(pad, null, '?', tag, false);
        }

        var start = state.Output.Length;
        if (key is YamlMapping m)
        {
            EmitMapping(m, indent + IndentStep, depth + 1, state);
        }
        else
        {
            EmitSequence((YamlSequence)key, indent + IndentStep, depth + 1, state);
        }

        // The block's first line starts with indent + 2 spaces: its last two become `? `,
        // so the line keeps its length and every limit counted on it holds.
        if (tag is null)
        {
            state.Output[start + indent] = '?';
        }
    }

    /// <summary>The Unicode code points of <paramref name="s"/>: a surrogate pair counts once.</summary>
    private static int CodePoints(string s)
    {
        var count = s.Length;
        for (var i = 1; i < s.Length; i++)
        {
            if (char.IsLowSurrogate(s[i]) && char.IsHighSurrogate(s[i - 1]))
            {
                count--;
            }
        }

        return count;
    }

    /// <summary>
    /// Whether <paramref name="s"/>, which <see cref="IsSafePlain"/> accepts, may be written as
    /// a plain mapping key: the reader reads <c>s: v</c> as a mapping of one entry whose key is
    /// the string <paramref name="s"/> and whose value is the string <c>v</c>. A text the reader
    /// refuses (an implicit key longer than YAML allows, say) is not such a key.
    /// </summary>
    private static bool IsSafePlainKey(string s)
    {
        try
        {
            return YamlValue.Parse(s + ": v") is YamlMapping { Count: 1 } map
                && map.Entries[0].Key.Equals(new YamlString(s))
                && map.Entries[0].Value.Equals(new YamlString("v"));
        }
        catch (YamlParseException)
        {
            return false;
        }
    }

    private static readonly char[] Indicators =
    [
        '-', '?', ':', ',', '[', ']', '{', '}', '#', '&', '*', '!', '|', '>', '\'', '"', '%', '@', '`', ' ',
    ];

    /// <summary>
    /// Whether a string can be emitted as a plain (unquoted) scalar without
    /// being misread on re-parse. The conditions are all required, so their
    /// order changes no answer; the character checks come first so that the
    /// parser, last, only ever reads one line that cannot open a structure.
    /// Handing it the whole string first cost about 23 times the string's size
    /// for a multi-line one (the parser keeps an entry per line and copies
    /// them), enough to run a legal value out of memory. Under
    /// <paramref name="escapeInvisible"/>, a string holding any
    /// <see cref="IsInvisibleOrBreaking"/> character, or a tag character
    /// (<see cref="ModelText.IsTagPair"/>), is never plain, so that
    /// <see cref="DoubleQuote"/> escapes it.
    /// </summary>
    private static bool IsSafePlain(string s, bool escapeInvisible)
    {
        if (s.Length == 0)
        {
            return false;
        }

        if (s.StartsWith(' ') || s.EndsWith(' '))
        {
            return false;
        }

        var first = s[0];
        if (Indicators.Contains(first))
        {
            return false;
        }

        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (escapeInvisible && (IsInvisibleOrBreaking(c) || ModelText.IsTagPair(s, i)))
            {
                return false;
            }

            switch (c)
            {
                case '\n' or '\t' or '\r':
                    return false;
                case ':' when i + 1 >= s.Length || s[i + 1] == ' ':
                    return false;
                case '#' when i > 0 && s[i - 1] == ' ':
                    return false;
            }
        }

        // Must not be read as a boolean or a number by a YAML 1.1 reader (design §6.4, point 1),
        if (IsYaml11LookAlike(s))
        {
            return false;
        }

        // nor reinterpreted as null/bool/number by this one.
        try
        {
            return YamlValue.Parse(s).Equals(new YamlString(s));
        }
        catch (YamlParseException)
        {
            // An odd string the parser refuses: fall through to quoting.
            return false;
        }
    }

    /// <summary>
    /// Renders a string as a double-quoted scalar with C-style escapes. An
    /// escape is up to six characters, so the quoted text is refused as soon
    /// as it passes <paramref name="maxOutputChars"/> rather than grown past it.
    /// A C0 control without a named escape, and every character
    /// <see cref="IsNotPrintable"/> accepts, is written <c>\uXXXX</c>; under
    /// <paramref name="escapeInvisible"/>, every <see cref="IsInvisibleOrBreaking"/>
    /// character without a named escape is too, and every tag character
    /// U+E0000–U+E007F (a surrogate pair, <see cref="ModelText.IsTagPair"/>) is
    /// written <c>\UXXXXXXXX</c> (ruling R32).
    /// </summary>
    private static string DoubleQuote(string s, int maxOutputChars, bool escapeInvisible)
    {
        var outSb = new StringBuilder(Math.Min(s.Length, maxOutputChars) + 2);
        outSb.Append('"');
        for (var i = 0; i < s.Length; i++)
        {
            if (outSb.Length > maxOutputChars)
            {
                throw new YamlEmitException(OutputSizeExceededMessage);
            }

            var c = s[i];
            if (escapeInvisible && ModelText.IsTagPair(s, i))
            {
                outSb.Append("\\U").Append(char.ConvertToUtf32(c, s[i + 1]).ToString("X8", CultureInfo.InvariantCulture));
                i++;
                continue;
            }

            switch (c)
            {
                case '\\':
                    outSb.Append("\\\\");
                    break;
                case '"':
                    outSb.Append("\\\"");
                    break;
                case '\n':
                    outSb.Append("\\n");
                    break;
                case '\t':
                    outSb.Append("\\t");
                    break;
                case '\r':
                    outSb.Append("\\r");
                    break;
                case '':
                    outSb.Append("\\b");
                    break;
                case '':
                    outSb.Append("\\f");
                    break;
                case '\0':
                    outSb.Append("\\0");
                    break;
                default:
                    if (c < 0x20 || IsNotPrintable(c) || (escapeInvisible && IsInvisibleOrBreaking(c)))
                    {
                        outSb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        outSb.Append(c);
                    }

                    break;
            }
        }

        outSb.Append('"');
        return outSb.ToString();
    }

    /// <summary>
    /// Whether <paramref name="c"/>, above the C0 controls, is a character YAML 1.2 does not
    /// allow raw anywhere in a stream (YAML 1.2.2 rule 1, <c>c-printable</c>), so that libyaml
    /// and PyYAML refuse a file holding it even inside quotes: DEL, a C1 control, U+FFFE or
    /// U+FFFF. NEL (U+0085) is printable, but is escaped all the same: a YAML 1.1 reader
    /// reads it inside quotes as a line break and folds it into a space. Surrogates are not
    /// here: a pair is written raw, and a lone one has no escape (see the class remarks).
    /// </summary>
    private static bool IsNotPrintable(char c) => (int)c is (>= 0x7F and <= 0x9F) or 0xFFFE or 0xFFFF;

    /// <summary>
    /// Whether a YAML 1.1 reader would read the plain scalar <paramref name="s"/> as a
    /// boolean, an integer or a float (design §6.4, point 1; plan decision 3): PyYAML's
    /// implicit resolvers for those three types, the de facto YAML 1.1 readers, plus the single
    /// letters <c>y</c>, <c>Y</c>, <c>n</c>, <c>N</c> of the YAML 1.1 boolean type. Dates are
    /// not concerned, and <c>1.2.3</c> is no float. Recognised by hand in one pass, never by a
    /// regular expression, so the cost is linear in <paramref name="s"/>. The expressions,
    /// from PyYAML's <c>resolver.py</c> (each anchored at both ends, <c>re.X</c>):
    /// <code>
    /// bool:  yes|Yes|YES|no|No|NO|true|True|TRUE|false|False|FALSE|on|On|ON|off|Off|OFF
    ///        (and, from the YAML 1.1 bool type, y|Y|n|N)
    /// int:   [-+]?0b[0-1_]+
    ///      | [-+]?0[0-7_]+
    ///      | [-+]?(?:0|[1-9][0-9_]*)
    ///      | [-+]?0x[0-9a-fA-F_]+
    ///      | [-+]?[1-9][0-9_]*(?::[0-5]?[0-9])+
    /// float: [-+]?(?:[0-9][0-9_]*)\.[0-9_]*(?:[eE][-+][0-9]+)?
    ///      | \.[0-9][0-9_]*(?:[eE][-+][0-9]+)?
    ///      | [-+]?[0-9][0-9_]*(?::[0-5]?[0-9])+\.[0-9_]*
    ///      | [-+]?\.(?:inf|Inf|INF)
    ///      | \.(?:nan|NaN|NAN)
    /// </code>
    /// (PyYAML's <c>$</c> also matches before a final line break; a string holding one is
    /// never plain, so that case does not arise.)
    /// </summary>
    internal static bool IsYaml11LookAlike(string s)
    {
        switch (s)
        {
            case "y" or "Y" or "n" or "N"
                or "yes" or "Yes" or "YES" or "no" or "No" or "NO"
                or "true" or "True" or "TRUE" or "false" or "False" or "FALSE"
                or "on" or "On" or "ON" or "off" or "Off" or "OFF":
                return true;
        }

        var signed = s.Length > 0 && s[0] is '-' or '+';
        var rest = s.AsSpan(signed ? 1 : 0);
        if (rest.Length == 0)
        {
            return false;
        }

        if (rest[0] == '.')
        {
            var afterDot = rest[1..];
            if (afterDot is "inf" or "Inf" or "INF")
            {
                return true;
            }

            // The two forms below take no sign.
            if (signed)
            {
                return false;
            }

            if (afterDot is "nan" or "NaN" or "NAN")
            {
                return true;
            }

            // \.[0-9][0-9_]*(?:[eE][-+][0-9]+)?
            return afterDot.Length > 0 && char.IsAsciiDigit(afterDot[0]) && IsExponentOrEnd(afterDot[DigitsOrUnderscores(afterDot, 1)..]);
        }

        if (!char.IsAsciiDigit(rest[0]))
        {
            return false;
        }

        if (rest.Length > 2 && rest[0] == '0' && rest[1] is 'b' or 'x')
        {
            // 0b[0-1_]+ and 0x[0-9a-fA-F_]+
            var hex = rest[1] == 'x';
            foreach (var c in rest[2..])
            {
                if (!(c == '_' || (hex ? char.IsAsciiHexDigit(c) : c is '0' or '1')))
                {
                    return false;
                }
            }

            return true;
        }

        // The leading run [0-9][0-9_]* that every other form starts with.
        var run = DigitsOrUnderscores(rest, 1);
        var head = rest[..run];
        var tail = rest[run..];
        if (tail.Length == 0)
        {
            // 0[0-7_]+, 0, or [1-9][0-9_]*
            return head[0] != '0' || !head[1..].ContainsAnyExcept("01234567_");
        }

        if (tail[0] == '.')
        {
            // \.[0-9_]*(?:[eE][-+][0-9]+)? after the run
            return IsExponentOrEnd(tail[DigitsOrUnderscores(tail, 1)..]);
        }

        if (tail[0] != ':')
        {
            return false;
        }

        // (?::[0-5]?[0-9])+ : each group is ':' then one digit, or two digits the first of
        // which is 0 to 5 (the run after ':' is all digits, so it is read whole).
        var i = 0;
        while (i < tail.Length && tail[i] == ':')
        {
            var from = ++i;
            while (i < tail.Length && char.IsAsciiDigit(tail[i]))
            {
                i++;
            }

            var digits = i - from;
            if (digits != 1 && !(digits == 2 && tail[from] <= '5'))
            {
                return false;
            }
        }

        if (i == tail.Length)
        {
            // The integer form starts with [1-9].
            return head[0] != '0';
        }

        // The float form: \.[0-9_]* to the end.
        return tail[i] == '.' && DigitsOrUnderscores(tail, i + 1) == tail.Length;

        static int DigitsOrUnderscores(ReadOnlySpan<char> text, int from)
        {
            while (from < text.Length && (char.IsAsciiDigit(text[from]) || text[from] == '_'))
            {
                from++;
            }

            return from;
        }

        // (?:[eE][-+][0-9]+)? then the end.
        static bool IsExponentOrEnd(ReadOnlySpan<char> text) =>
            text.Length == 0
            || (text.Length > 2 && text[0] is 'e' or 'E' && text[1] is '-' or '+' && !text[2..].ContainsAnyExceptInRange('0', '9'));
    }
}
