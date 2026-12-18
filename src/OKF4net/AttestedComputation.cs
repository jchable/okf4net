// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>Where a <c>computation</c> field's payload lives (§10.2): inline in the frontmatter, or referenced by path.</summary>
public enum ComputationSource
{
    /// <summary>The computation's source code is embedded directly in the frontmatter.</summary>
    Inline,

    /// <summary>The computation's source code is referenced by a bundle-relative path.</summary>
    File,
}

/// <summary>One entry of the <c>parameters</c> list (§10.2). The reader ignores entries without <c>name</c> or <c>type</c> (v0.3 §11.2).</summary>
public readonly record struct ComputationParameter(string Name, string? Type, bool Required);

/// <summary>The <c>executor</c> mapping (§10.2): the skill/tool that runs the computation, and the receipt fields it must produce.</summary>
public readonly record struct Executor(string? Resource, IReadOnlyList<string> Receipt)
{
    /// <summary>Whether a present non-scalar receipt item was ignored (v0.3 §10.2, §11.2). Such a contract must not be executed.</summary>
    public bool HasIgnoredReceiptItems { get; init; }
}

/// <summary>The <c>attester</c> mapping (§10.2): the process that verifies an execution's receipt.</summary>
public readonly record struct Attester(string? Resource);

/// <summary>
/// The full §10.2 Attested Computation contract projected from a concept's
/// frontmatter: <c>runtime</c>, <c>parameters</c>, <c>computation</c>,
/// <c>executor</c>, <c>attester</c>.
/// </summary>
public readonly record struct AttestedComputationContract(
    string? Runtime,
    IReadOnlyList<ComputationParameter> Parameters,
    string? ComputationPath,
    Executor? Executor,
    Attester? Attester)
{
    /// <summary>Whether a non-empty parameter entry was ignored because it was not a mapping or lacked <c>name</c> or <c>type</c> (v0.3 §11.2). Such a contract must not be executed.</summary>
    public bool HasIgnoredParameters { get; init; }

    /// <summary>Whether a present <c>computation</c> value is something other than a YAML string (v0.3 §10.3, §11.2). Such a contract must not be executed.</summary>
    public bool HasMalformedComputation { get; init; }
}

/// <summary>A sanctioned <c>computation</c> field value (§10.2): either inline code or a path to it.</summary>
public readonly record struct SanctionedComputation(ComputationSource Source, string? InlineCode, string? Path);

/// <summary>Parsing for the §10.2 Attested Computation contract fields. Lenient: malformed shapes degrade to defaults rather than throwing (§3 permissive loading); judgment is deferred to the validator.</summary>
public static class AttestedComputation
{
    /// <summary>
    /// Projects the whole-frontmatter §10.2 contract (<c>runtime</c>,
    /// <c>parameters</c>, <c>computation</c>, <c>executor</c>,
    /// <c>attester</c>) from <paramref name="map"/>. Never throws.
    /// </summary>
    public static AttestedComputationContract Project(YamlMapping map)
    {
        var runtime = Frontmatter.Present(map.Get("runtime"))?.AsDisplayString();
        var parameters = ParseParameters(Frontmatter.Present(map.Get("parameters")), out var hasIgnoredParameters);
        var computation = Frontmatter.Present(map.Get("computation"));
        var computationPath = computation is YamlString { Tag: null } path ? path.Value : null;
        var executor = ParseExecutor(Frontmatter.Present(map.Get("executor")));
        var attester = ParseAttester(Frontmatter.Present(map.Get("attester")));
        return new AttestedComputationContract(runtime, parameters, computationPath, executor, attester)
        {
            HasIgnoredParameters = hasIgnoredParameters,
            HasMalformedComputation = computation is not null && computationPath is null,
        };
    }

    private static IReadOnlyList<ComputationParameter> ParseParameters(YamlValue? value, out bool hasIgnoredParameters)
    {
        hasIgnoredParameters = false;
        var list = new List<ComputationParameter>();
        foreach (var item in YamlValue.AsList(value))
        {
            if (item is not YamlMapping m)
            {
                hasIgnoredParameters = true;
                continue;
            }

            var name = Frontmatter.Present(m.Get("name"))?.AsDisplayString();
            var type = Frontmatter.Present(m.Get("type"))?.AsDisplayString();
            if (name is null || type is null)
            {
                hasIgnoredParameters = true;
                continue;
            }

            // §10.2 defaults an absent required to false. An unreadable flag is
            // conservative: do not make a possibly required parameter optional.
            var rawRequired = Frontmatter.Present(m.Get("required"));
            var required = rawRequired is not null && (rawRequired.AsBool() ?? true);
            list.Add(new ComputationParameter(name, type, required));
        }

        return list;
    }

    private static Executor? ParseExecutor(YamlValue? value)
    {
        if (value is not YamlMapping m)
        {
            return null;
        }

        var resource = Frontmatter.Present(m.Get("resource"))?.AsDisplayString();
        var receipt = new List<string>();
        var rawReceipt = m.Get("receipt");
        var hasIgnoredReceiptItems = rawReceipt is YamlSequence sequence
            && sequence.Items.Any(item => item is YamlSequence or YamlMapping);
        // §10.2 lists the evidence a run must return; retain the fact that any
        // present item was unreadable so execution cannot drop that requirement.
        foreach (var item in YamlValue.AsList(rawReceipt))
        {
            if (item.AsDisplayString() is { } field)
            {
                receipt.Add(field);
            }
            else
            {
                hasIgnoredReceiptItems = true;
            }
        }

        return new Executor(resource, receipt) { HasIgnoredReceiptItems = hasIgnoredReceiptItems };
    }

    private static Attester? ParseAttester(YamlValue? value)
        => value is YamlMapping m ? new Attester(Frontmatter.Present(m.Get("resource"))?.AsDisplayString()) : null;
}
