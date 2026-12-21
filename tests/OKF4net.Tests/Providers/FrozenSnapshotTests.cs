// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests.Providers;

/// <summary>Mutation attempts through the public surface of a shared bundle document.</summary>
public class FrozenSnapshotTests
{
    private const string Document = """
        ---
        type: Note
        title: Original
        resource: details.txt
        tags: [original]
        sources: [{resource: details.txt}]
        verified: [{by: reviewer, at: '2026-12-19'}]
        parameters: [{name: year, type: integer}]
        executor: {receipt: [job_id]}
        x-nested: !custom { items: !ordered [{value: original}] }
        ? {complex: key}
        : {complex: value}
        ---
        [Details](details.txt)

        # Citations

        1. [Details](details.txt)
        """;

    [Theory]
    [InlineData("Set")]
    [InlineData("Insert")]
    [InlineData("Remove")]
    [InlineData("Get")]
    [InlineData("Items")]
    [InlineData("AsSequence")]
    [InlineData("Entries.Key")]
    [InlineData("Entries.Value")]
    public void Frontmatter_mutations_are_local_to_the_copy(string route)
    {
        using var handle = Open();
        var first = handle.Current;
        var id = ConceptId.Parse("note");
        var document = first.Get(id)!.Document;
        var original = OkfDocument.Parse(Document);
        var version = first.Version;
        var editable = document.Frontmatter;
        Assert.Equal(original.Frontmatter, editable);
        var map = editable.AsMapping();
        var nested = editable.Get("x-nested")!.AsMapping()!;
        var sequence = Assert.IsType<YamlSequence>(nested.Get("items"));

        switch (route)
        {
            case "Set": editable.Set("title", "Changed"); break;
            case "Insert": map.Insert("new", "Changed"); break;
            case "Remove": map.Remove("title"); break;
            case "Get": nested.Remove("items"); break;
            case "Items": sequence.Items[0].AsMapping()!.Insert("value", "Changed"); break;
            case "AsSequence": sequence.AsSequence()![0].AsMapping()!.Remove("value"); break;
            case "Entries.Key": map.Entries[^1].Key.AsMapping()!.Insert("complex", "Changed"); break;
            case "Entries.Value": map.Entries[^1].Value.AsMapping()!.Remove("complex"); break;
        }

        Assert.NotEqual(original.Frontmatter, editable);
        Assert.Equal(original, document);
        var second = handle.Current;
        Assert.Same(first, second);
        Assert.Equal(version, second.Version);
        Assert.Equal(original.Serialize(), second.Get(id)!.Document.Serialize());
    }

    [Fact]
    public void Document_projections_do_not_share_mutable_storage()
    {
        using var handle = Open();
        var document = Assert.Single(handle.Current.Concepts).Document;
        var original = OkfDocument.Parse(Document);
        var editable = document.Frontmatter;

        TryReplaceFirst(editable.Tags);
        TryReplaceFirst(editable.Sources);
        TryReplaceFirst(editable.Verified);
        TryReplaceFirst(editable.CurrentVerified);
        TryReplaceFirst(editable.ComputationContract.Parameters);
        TryReplaceFirst(editable.ComputationContract.Executor!.Value.Receipt);
        TryReplaceFirst(((YamlSequence)editable.Get("tags")!).Items);
        TryReplaceFirst(editable.Get("tags")!.AsSequence()!);
        TryReplaceFirst(editable.AsMapping().Entries);
        TryReplaceFirst(document.Links());
        TryReplaceFirst(document.Citations());
        TryReplaceFirst(document.Sources());
        TryReplaceFirst(document.FrontmatterResources());

        var reread = Assert.Single(handle.Current.Concepts).Document;
        Assert.Equal(original, reread);
        Assert.Equal(original.Body, reread.Body);
        Assert.Equal(original.Links(), reread.Links());
        Assert.Equal(original.Citations(), reread.Citations());
        Assert.Equal(original.Sources(), reread.Sources());
        Assert.Equal(original.FrontmatterResources(), reread.FrontmatterResources());
        Assert.Equal(original.Computation(), reread.Computation());
    }

    [Fact]
    public void Bundle_cannot_replace_a_document_through_the_concept_list()
    {
        using var handle = Open();
        var bundle = handle.Current;
        var original = Assert.Single(bundle.Concepts);

        TryReplaceFirst(bundle.Concepts);

        Assert.Same(original, Assert.Single(handle.Current.Concepts));
        Assert.Same(original, bundle.Get(original.Id));
    }

    [Fact]
    public void Root_index_extensions_are_detached()
    {
        using var handle = Open();
        var bundle = handle.Current;
        var extensions = bundle.Metadata.Extensions;
        extensions.Get("x-root")!.AsMapping()!.Insert("nested", "Changed");
        extensions.Insert("x-new", "Changed");

        Assert.Same(bundle, handle.Current);
        Assert.Equal(YamlValue.Parse("{x-root: {nested: original}}"), handle.Current.Metadata.Extensions);
    }

    private static BundleHandle Open() => new(new InMemoryBundleProvider()
        .Add("note.md", Document)
        .Add("index.md", "---\nokf_version: '0.3'\nx-root: {nested: original}\n---\n"));

    private static void TryReplaceFirst<T>(IReadOnlyList<T> items)
    {
        if (items is IList<T> writable && writable.Count > 0)
        {
            try
            {
                writable[0] = default!;
            }
            catch (NotSupportedException)
            {
                // Some projections already refuse writes through IList<T>.
            }
        }
    }
}
