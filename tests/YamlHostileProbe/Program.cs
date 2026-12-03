// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net;
using OKF4net.Yaml;

// Runs one hostile case, named by args[0], through the library's PUBLIC entry
// points and prints one line per step:
//
//   YamlValue.Parse:     "YamlParseException line=<n>: <message>" | "accepted"
//   OkfDocument.Parse:   "DocumentParseException: <message>"      | "accepted"
//   YamlValue.ToYamlString (emit cases only):
//                        "YamlEmitException: <message>"           | "emitted"
//
// then exits 0. Any other exception prints "unexpected <type>: <message>" and
// exits 2; an unknown case exits 3. A stack overflow cannot be caught at all:
// the runtime kills the process with a non-zero exit code, which is exactly
// what the harness (tests/OKF4net.Tests/Yaml/YamlHostileInputTests.cs) is
// there to see without dying itself.
//
// The "value-*" cases build values in code, where the parser's 1000 rule does
// not apply, and print one "<question>: <answer>" line per equality or hash
// question asked of them (YamlValue.Equals / GetHashCode, issue #158). Deeper
// than any stack, cyclic (YamlMapping is mutable, so a mapping can hold
// itself), or sharing subtrees: each must answer, never crash and never hang
// (the harness's deadline catches a hang).
//
// The "emit-*" cases build values in code that reuse one object in several
// places (a collection: YamlMapping is mutable, YamlSequence is immutable and
// meant to be shared; or a long string, as a value or a key) and print what
// YamlValue.ToYamlString did with them (issue #189). The OKF YAML subset has
// no anchors or aliases, so every reuse is written in full: reuse that
// multiplies the output (a diamond chain doubles it per level, one collection
// or string held by many slots multiplies it by their count) must be refused
// with a YamlEmitException, and so must any text past the emitter's total
// output limit — never written until memory runs out (the harness's deadline
// catches a hang; an OutOfMemoryException or ArgumentOutOfRangeException is
// "unexpected"). A value that holds itself is refused by the 1000 rule.
//
// The other text cases aim at the bounds of design §6.1: alias expansion
// (nodes, characters, nesting), a %TAG prefix copied into many tags, integer
// range, implicit key length and flow nesting; and at large inputs that must be
// accepted within the harness's deadline (many keys that differ late, many
// anchors, aliases at their bound, also on the small stack).
//
// The "small-stack-*" cases run on a new thread with a 256 KB stack: smaller
// than a 1000-deep document (block or flow) needed when the parser recursed. The
// YAML 1.2 reader never recurses, so the parse cases are accepted whatever the
// stack (the sequence case's frontmatter step is then refused because its root is
// a sequence, not a mapping); the emitter still recurses, and reaches its stack
// guard (RuntimeHelpers.TryEnsureSufficientExecutionStack) rather than the 1000
// rule. They report a refusal, or success if the stack happens to suffice —
// never a crash.
const int SmallStack = 256 * 1024;

var name = args.Length == 1 ? args[0] : string.Empty;
List<string>? lines = name switch
{
    "small-stack-block-mappings" => OnSmallStack(() => ParseBoth(BlockThenFlow(1000, 0))),
    "small-stack-block-sequences" => OnSmallStack(() => ParseBoth(BlockSequences(1000))),
    "small-stack-flow" => OnSmallStack(() => ParseBoth("k: " + new string('[', 999) + "v" + new string(']', 999))),
    "small-stack-emit" => OnSmallStack(() => [Emit(Built(1000))]),
    // The "alias-nodes" shape with 99 aliases, the last count the bound accepts.
    "small-stack-aliases" => OnSmallStack(() => ParseBoth(ListAliased(items: 1_000, aliases: 99))),
    "value-deep-built" => DeepBuiltEquality(),
    "value-cycles" => CyclicEquality(),
    "value-diamonds" => DiamondEquality(),
    "emit-diamonds" => [Emit(Diamonds(60, "v"))],
    "emit-wide-reuse" => [Emit(WideReuse())],
    "emit-cycle" => [Emit(SelfLoop("a", "b"))],
    "emit-reused-string" => [Emit(ReusedString(sameYamlString: true))],
    "emit-shared-string-instance" => [Emit(ReusedString(sameYamlString: false))],
    "emit-reused-key" => [Emit(ReusedKey())],
    "emit-total-size" => [Emit(TotalSize())],
    _ => Build(name) is { } yaml ? ParseBoth(yaml) : null,
};

if (lines is null)
{
    Console.Error.WriteLine("usage: YamlHostileProbe <case>");
    return 3;
}

foreach (var line in lines)
{
    Console.WriteLine(line);
}

return lines.Exists(l => l.StartsWith("unexpected ", StringComparison.Ordinal)) ? 2 : 0;

static List<string> ParseBoth(string yaml) =>
[
    Describe(() => YamlValue.Parse(yaml)),
    // The same text as a concept's frontmatter: the realistic hostile path.
    Describe(() => OkfDocument.Parse("---\n" + yaml + "\n---\nbody\n")),
];

static string Describe(Action parse)
{
    try
    {
        parse();
        return "accepted";
    }
    catch (YamlParseException e)
    {
        return $"YamlParseException line={e.Line}: {e.Message}";
    }
    catch (DocumentParseException e)
    {
        return $"DocumentParseException: {e.Message}";
    }
    catch (Exception e)
    {
        return $"unexpected {e.GetType().Name}: {e.Message}";
    }
}

static string Emit(YamlValue value)
{
    try
    {
        value.ToYamlString();
        return "emitted";
    }
    catch (YamlEmitException e)
    {
        return $"YamlEmitException: {e.Message}";
    }
    catch (Exception e)
    {
        return $"unexpected {e.GetType().Name}: {e.Message}";
    }
}

static string Ask(string question, Func<object> answer)
{
    try
    {
        return $"{question}: {answer()}";
    }
    catch (Exception e)
    {
        return $"unexpected {e.GetType().Name}: {e.Message}";
    }
}

static List<string> DeepBuiltEquality()
{
    // 100 000 collections: far past the 1000 rule and any thread's stack.
    var a = Built(100_000);
    var b = Built(100_000);
    var c = Built(100_000, leaf: "w");
    return
    [
        Ask("do equal copies compare equal", () => a.Equals(b)),
        Ask("does a copy with another leaf compare equal", () => a.Equals(c)),
        Ask("do equal copies hash alike", () => a.GetHashCode() == b.GetHashCode()),
    ];
}

static List<string> CyclicEquality()
{
    // Two mappings, each holding itself under two keys: a cycle of width 2,
    // whose unfolding doubles at every level.
    var a = SelfLoop("a", "b");
    var b = SelfLoop("a", "b");

    // The same unfolding reached through a cycle of length 2: m -> n -> m.
    var m = new YamlMapping();
    var n = new YamlMapping();
    m.Insert("a", n);
    m.Insert("b", n);
    n.Insert("a", m);
    n.Insert("b", m);

    // A different key somewhere in the cycle.
    var other = SelfLoop("a", "c");

    // A length-2 cycle whose root matches a's but whose SECOND node has
    // another key: the difference is only reached through a back edge, after
    // a's node has already been met once (with the root) and must be compared
    // again with a new partner.
    var p = new YamlMapping();
    var q = new YamlMapping();
    p.Insert("a", q);
    p.Insert("b", q);
    q.Insert("a", p);
    q.Insert("c", p);
    return
    [
        Ask("does a cycle equal an identical cycle", () => a.Equals(b)),
        Ask("does it equal a longer cycle with the same unfolding", () => a.Equals(m)),
        Ask("do all three hash alike", () => a.GetHashCode() == b.GetHashCode() && a.GetHashCode() == m.GetHashCode()),
        Ask("does it equal a cycle with another key", () => a.Equals(other)),
        Ask("does it equal a tree", () => a.Equals(Built(3))),
        Ask("does it equal a longer cycle that differs only in its second node", () => a.Equals(p)),
        Ask("does that cycle equal it", () => p.Equals(a)),
    ];
}

static YamlMapping SelfLoop(string first, string second)
{
    // A mapping holding itself under two keys.
    var map = new YamlMapping();
    map.Insert(first, map);
    map.Insert(second, map);
    return map;
}

static List<string> DiamondEquality()
{
    // 60 levels, each a mapping holding the SAME next level under two keys:
    // a tree of 2^60 paths built from 60 objects. Walking every path never
    // ends; a walk that visits each shared pair once ends at once.
    var a = Diamonds(60, "v");
    var b = Diamonds(60, "v");
    var c = Diamonds(60, "w");
    return
    [
        Ask("do equal diamond chains compare equal", () => a.Equals(b)),
        Ask("does a copy with another leaf compare equal", () => a.Equals(c)),
        Ask("do equal diamond chains hash alike", () => a.GetHashCode() == b.GetHashCode()),
    ];
}

static YamlValue Diamonds(int levels, string leaf)
{
    // levels mappings, each holding the SAME next level under two keys.
    YamlValue inner = new YamlString(leaf);
    for (var i = 0; i < levels; i++)
    {
        var map = new YamlMapping();
        map.Insert("l", inner);
        map.Insert("r", inner);
        inner = map;
    }

    return inner;
}

static YamlValue WideReuse()
{
    // One mapping of 10 000 entries held 100 000 times by one sequence: two
    // levels deep and about 20 000 objects, but a billion lines written out.
    var shared = new YamlMapping();
    for (var i = 0; i < 10_000; i++)
    {
        shared.Insert($"k{i}", new YamlString("v"));
    }

    return new YamlSequence(Enumerable.Repeat<YamlValue>(shared, 100_000).ToList());
}

static YamlValue ReusedString(bool sameYamlString)
{
    // One 1 000 000-character string written 3 000 times by one sequence,
    // through the same YamlString or through 3 000 YamlStrings sharing the one
    // .NET string: about 2 MB of value, 3 billion characters written out.
    var big = new string('x', 1_000_000);
    var one = new YamlString(big);
    var items = new List<YamlValue>(3_000);
    for (var i = 0; i < 3_000; i++)
    {
        items.Add(sameYamlString ? one : new YamlString(big));
    }

    return new YamlSequence(items);
}

static YamlValue ReusedKey()
{
    // 3 000 one-entry mappings whose keys are all the same 1 000 000-character
    // .NET string.
    var big = new string('k', 1_000_000);
    var items = new List<YamlValue>(3_000);
    for (var i = 0; i < 3_000; i++)
    {
        var map = new YamlMapping();
        map.Insert(big, new YamlString("v"));
        items.Add(map);
    }

    return new YamlSequence(items);
}

static YamlValue TotalSize()
{
    // One 1 000-character string, short enough to be reused freely, held
    // 300 000 times: 300 million characters written out, past the emitter's
    // total output limit.
    var line = new YamlString(new string('x', 1_000));
    return new YamlSequence(Enumerable.Repeat<YamlValue>(line, 300_000).ToList());
}

static List<string> OnSmallStack(Func<List<string>> work)
{
    List<string> result = [];
    var thread = new Thread(() => result = work(), SmallStack);
    thread.Start();
    thread.Join();
    return result;
}

static string? Build(string name) => name switch
{
    // 100 000 unclosed flow sequences on one line, under a key.
    "flow-sequences" => "k: " + new string('[', 100_000),

    // 100 000 unclosed flow mappings on one line, under a key.
    "flow-mappings" => "k: " + string.Concat(Enumerable.Repeat("{a: ", 100_000)),

    // 100 000 unclosed flow sequences as the whole document (no block root).
    "flow-root" => new string('[', 100_000),

    // A flow value as a block sequence item: "- [[[…".
    "flow-in-sequence-item" => "- " + new string('[', 100_000),

    // A flow value under a compact "- key:" mapping: "- k: [[[…".
    "flow-under-compact-mapping" => "- k: " + new string('[', 100_000),

    // 50 000 dashes, each opening a sequence nested in the previous one. The old
    // subset read 50 000 "-" lines at column 0 that way (refused on line 1001);
    // in YAML 1.2 those lines are ONE flat sequence of null items, which the
    // reader accepts (YamlParserTests.A_long_run_of_bare_dashes_is_one_flat_sequence).
    // YAML nests by dashes on one line instead ("- - - v", compact sequences), so
    // that is the input now, and the refusal is on line 1, where the whole
    // nesting is.
    "dash-lines" => string.Concat(Enumerable.Repeat("- ", 50_000)) + "v",

    // The same nesting entered as an indentation-relaxed (indentless) sequence
    // under a key: "k:" then 100 000 compact "- " on the next line. The old
    // input, 100 000 "-" lines at column 0, is a flat sequence in YAML 1.2 (see
    // "dash-lines"); the refusal is on line 2, the line of the dashes.
    "relaxed-sequence-under-key" => "k:\n" + string.Concat(Enumerable.Repeat("- ", 100_000)) + "v",

    // 50 000 levels mixing block and flow: 999 block mappings, then 49 001
    // flow mappings on the last key's line. Flow cannot contain block, so
    // this is the one way the two stack; the flow levels start counting
    // where the block levels stopped, and the 1001st collection overall is
    // the second flow mapping.
    "block-then-flow" => BlockThenFlow(999, 49_001),

    // At the limit (1000 block mappings, the deepest block shape per stack
    // frame), on this process's main thread: the guard must leave room for
    // everything it accepts.
    "limit-block-mappings" => BlockThenFlow(1000, 0),

    // A 1 000-item anchored list (1 001 nodes) aliased 101 times: the 100th
    // alias, on line 102, would pass 100 000 copied nodes.
    "alias-nodes" => ListAliased(items: 1_000, aliases: 101),

    // A 1 MiB anchored string aliased 17 times: 16 copies are exactly the
    // character bound, the 17th (line 19) passes it.
    "alias-text" => "a: &a " + new string('x', 1024 * 1024) + "\nb:\n" + string.Concat(Enumerable.Repeat("- *a\n", 17)),

    // A mapping spine 990 deep around 40 items, anchored, aliased 49 times on
    // line 2: within the node bound (2 021 nodes per copy), but each copy
    // would be written with about 2 million characters of block indentation.
    // About 5 KB that wrote a 53 MB page; the 9th alias passes the bound.
    "alias-indentation" => "x: &s " + string.Concat(Enumerable.Repeat("{a: ", 990)) + "[" + string.Join(",", Enumerable.Repeat("a", 40)) + "]"
        + new string('}', 990) + "\ny: [" + string.Join(", ", Enumerable.Repeat("*s", 49)) + "]",

    // An empty list tagged with a 1 MiB verbatim tag, aliased 17 times: the
    // copies keep the tag and are written with it, so 16 copies are exactly the
    // character bound and the 17th (line 19) passes it.
    "alias-tagged-text" => "a: &a !<tag:x," + new string('t', 1024 * 1024 - 6) + "> []\nb:\n" + string.Concat(Enumerable.Repeat("- *a\n", 17)),

    // Ten levels, each a list of ten aliases of the previous one: 10^10 leaves
    // if expanded. The copies pass the node bound on line 5.
    "alias-chain" => AliasChain(levels: 10, width: 10),

    // A collection holding an alias of itself.
    "alias-recursive" => "a: &a [*a]",

    // Three anchored flow lists of 400 levels, each wrapping an alias of the
    // one before: the text nests 401 deep at most, the expanded value 1201.
    "alias-nesting" => "a: &a " + Wrapped("v", 400) + "\nb: &b " + Wrapped("*a", 400) + "\nc: " + Wrapped("*b", 400),

    // A %TAG prefix of 100 000 characters used by 30 000 distinct tags: three
    // billion characters if resolved. The 168th use (line 170) passes 16 MiB.
    // The document starts with "--- #", not a bare "---", so that the same text
    // stays one block inside a concept's frontmatter fences.
    "tag-expansion" => TagExpansion(prefixLength: 100_000, tags: 30_000),

    // An integer of 10 000 digits.
    "int-huge" => "k: " + new string('7', 10_000),

    // A plain key of 100 000 characters before ": v".
    "long-implicit-key" => new string('k', 100_000) + ": v",

    // 100 000 unclosed flow sequences, one per line.
    "flow-deep-multiline" => string.Concat(Enumerable.Repeat("[\n", 100_000)),

    // 2 000 explicit sequence keys of 500 common items and one that differs.
    "complex-keys-shared-prefix" => ComplexKeys(keys: 2_000, commonItems: 500),

    // 50 000 anchored scalars, each aliased once.
    "many-anchors" => ManyAnchors(50_000),

    _ => null,
};

static string ListAliased(int items, int aliases) =>
    "a: &a [" + string.Join(", ", Enumerable.Repeat("x", items)) + "]\nb:\n"
    + string.Concat(Enumerable.Repeat("- *a\n", aliases));

static string AliasChain(int levels, int width)
{
    var sb = new StringBuilder("a0: &a0 [").AppendJoin(", ", Enumerable.Repeat("x", width)).Append("]\n");
    for (var i = 1; i < levels; i++)
    {
        sb.Append($"a{i}: &a{i} [").AppendJoin(", ", Enumerable.Repeat($"*a{i - 1}", width)).Append("]\n");
    }

    return sb.ToString();
}

static string Wrapped(string inner, int levels) => new string('[', levels) + inner + new string(']', levels);

static string TagExpansion(int prefixLength, int tags)
{
    var sb = new StringBuilder("%TAG !e! !").Append('p', prefixLength - 1).Append("\n--- # tags\n");
    for (var i = 0; i < tags; i++)
    {
        sb.Append($"- !e!t{i} v\n");
    }

    return sb.ToString();
}

static string ComplexKeys(int keys, int commonItems)
{
    var common = string.Concat(Enumerable.Repeat("x, ", commonItems));
    var sb = new StringBuilder();
    for (var i = 0; i < keys; i++)
    {
        sb.Append("? [").Append(common).Append(i).Append("]\n: v\n");
    }

    return sb.ToString();
}

static string ManyAnchors(int count)
{
    var sb = new StringBuilder("a:\n");
    for (var i = 0; i < count; i++)
    {
        sb.Append($"- &a{i} x\n");
    }

    sb.Append("b:\n");
    for (var i = 0; i < count; i++)
    {
        sb.Append($"- *a{i}\n");
    }

    return sb.ToString();
}

static string BlockThenFlow(int blockLevels, int flowLevels)
{
    // blockLevels "k:" lines, each opening a mapping one indent step deeper;
    // the last one carries flowLevels flow mappings and a scalar.
    var sb = new StringBuilder();
    for (var i = 0; i < blockLevels - 1; i++)
    {
        sb.Append(' ', 2 * i).Append("k:\n");
    }

    sb.Append(' ', 2 * (blockLevels - 1)).Append("k: ");
    for (var i = 0; i < flowLevels; i++)
    {
        sb.Append("{a: ");
    }

    return sb.Append('v').Append('}', flowLevels).Append('\n').ToString();
}

static string BlockSequences(int levels)
{
    // levels - 1 empty items "-", each one indent step deeper, opening the
    // next sequence; the last sequence holds a scalar.
    var sb = new StringBuilder();
    for (var i = 0; i < levels - 1; i++)
    {
        sb.Append(' ', 2 * i).Append("-\n");
    }

    return sb.Append(' ', 2 * (levels - 1)).Append("- v\n").ToString();
}

static YamlValue Built(int depth, string leaf = "v")
{
    // depth collections built without the parser, alternating mapping (odd
    // levels, the root included) and sequence, around a scalar.
    YamlValue inner = new YamlString(leaf);
    for (var level = depth; level >= 1; level--)
    {
        if (level % 2 == 1)
        {
            var map = new YamlMapping();
            map.Insert("k", inner);
            inner = map;
        }
        else
        {
            inner = new YamlSequence([inner]);
        }
    }

    return inner;
}
