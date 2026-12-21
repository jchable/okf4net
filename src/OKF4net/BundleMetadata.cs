// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>Metadata declared by a bundle's root <c>index.md</c> (OKF v0.3 §8.1).</summary>
public sealed class BundleMetadata
{
    private readonly YamlMapping _extensions = new();

    internal BundleMetadata(YamlMapping? frontmatter = null)
    {
        if (frontmatter is null)
        {
            return;
        }

        OkfVersion = ReadText(frontmatter, "okf_version");
        Title = ReadText(frontmatter, "title");
        Description = ReadText(frontmatter, "description");
        License = ReadText(frontmatter, "license");

        foreach (var (key, value) in frontmatter.Entries)
        {
            if (key is not YamlString { Tag: null, Value: "okf_version" or "title" or "description" or "license" })
            {
                _extensions.PushRaw(key, value);
            }
        }
    }

    /// <summary>The declared OKF version, or <see langword="null"/> if absent or non-scalar.</summary>
    public string? OkfVersion { get; }

    /// <summary>The bundle's display name, when supplied.</summary>
    public string? Title { get; }

    /// <summary>The declared scope of the bundle, when supplied.</summary>
    public string? Description { get; }

    /// <summary>The declared license text, which may be an SPDX expression or a path.</summary>
    public string? License { get; }

    /// <summary>An editable copy of all other root keys in source order, with their original YAML types and tags.</summary>
    public YamlMapping Extensions => YamlReader.CopyMapping(_extensions);

    internal static string? ReadText(YamlMapping frontmatter, string field) =>
        Frontmatter.Present(frontmatter.Get(field))?.AsDisplayString();
}
