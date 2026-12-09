// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml.Suite;

/// <summary>
/// Writes reader events in the notation of <c>yaml-test-suite</c>'s <c>test.event</c> files,
/// one event per line, each line ended by LF.
/// </summary>
internal static class SuiteEventNotation
{
    /// <summary>The suite notation of <paramref name="events"/>.</summary>
    internal static string Format(IEnumerable<YamlEvent> events)
    {
        var text = new StringBuilder();
        foreach (var e in events)
        {
            switch (e.Kind)
            {
                case YamlEventKind.StreamStart:
                    text.Append("+STR");
                    break;
                case YamlEventKind.StreamEnd:
                    text.Append("-STR");
                    break;
                case YamlEventKind.DocumentStart:
                    text.Append(e.Explicit ? "+DOC ---" : "+DOC");
                    break;
                case YamlEventKind.DocumentEnd:
                    text.Append(e.Explicit ? "-DOC ..." : "-DOC");
                    break;
                case YamlEventKind.MappingStart:
                    text.Append(e.Flow ? "+MAP {}" : "+MAP");
                    AppendProperties(text, e);
                    break;
                case YamlEventKind.SequenceStart:
                    text.Append(e.Flow ? "+SEQ []" : "+SEQ");
                    AppendProperties(text, e);
                    break;
                case YamlEventKind.MappingEnd:
                    text.Append("-MAP");
                    break;
                case YamlEventKind.SequenceEnd:
                    text.Append("-SEQ");
                    break;
                case YamlEventKind.Alias:
                    text.Append("=ALI *").Append(e.Value);
                    break;
                case YamlEventKind.Scalar:
                    text.Append("=VAL");
                    AppendProperties(text, e);
                    text.Append(' ').Append(StyleMark(e.Style));
                    AppendEscaped(text, e.Value ?? "");
                    break;
                default:
                    throw new InvalidOperationException($"unknown event kind {e.Kind}");
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    private static void AppendProperties(StringBuilder text, YamlEvent e)
    {
        if (e.Anchor is not null)
        {
            text.Append(" &").Append(e.Anchor);
        }

        if (e.Tag is not null)
        {
            text.Append(" <").Append(e.Tag).Append('>');
        }
    }

    private static char StyleMark(YamlScalarStyle style) => style switch
    {
        YamlScalarStyle.Plain => ':',
        YamlScalarStyle.SingleQuoted => '\'',
        YamlScalarStyle.DoubleQuoted => '"',
        YamlScalarStyle.Literal => '|',
        YamlScalarStyle.Folded => '>',
        _ => throw new InvalidOperationException($"unknown scalar style {style}"),
    };

    private static void AppendEscaped(StringBuilder text, string value)
    {
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': text.Append("\\\\"); break;
                case '\0': text.Append("\\0"); break;
                case '\b': text.Append("\\b"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default: text.Append(c); break;
            }
        }
    }
}
