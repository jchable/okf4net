// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Collections;
using OKF4net.Providers;
using OKF4net.Viewer;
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
    public void Document_projections_remain_detached_from_the_loaded_document()
    {
        // Regression guard: these projections already built fresh values before #181.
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

    [Theory]
    [InlineData(nameof(Bundle.LinksFrom))]
    [InlineData(nameof(Bundle.Backlinks))]
    [InlineData(nameof(Bundle.ObjectVersions))]
    [InlineData(nameof(Bundle.IndexKeys))]
    [InlineData(nameof(Bundle.LogKeys))]
    [InlineData(nameof(Bundle.ParseProblems))]
    [InlineData(nameof(Bundle.RejectedKeys))]
    [InlineData(nameof(Bundle.RejectedPrefixes))]
    [InlineData(nameof(Bundle.PortabilityIssues))]
    [InlineData(nameof(Bundle.Concepts))]
    [InlineData(nameof(Bundle.NonConceptFiles))]
    [InlineData(nameof(Bundle.ExecutableResources))]
#pragma warning disable CS0618 // The obsolete projections are part of the shared image as well.
    [InlineData(nameof(Bundle.IndexFiles))]
    [InlineData(nameof(Bundle.LogFiles))]
    [InlineData(nameof(Bundle.ParseErrors))]
    public void Bundle_collections_refuse_mutation(string member)
    {
        using var handle = OpenGraph();
        var bundle = handle.Current;
        var note = ConceptId.Parse("note");
        var target = ConceptId.Parse("guide/target");
        switch (member)
        {
            case nameof(Bundle.LinksFrom):
                AssertReadOnly(bundle.LinksFrom(note));
                Assert.Same(bundle.LinksFrom(note), bundle.LinksFrom(note));
                break;
            case nameof(Bundle.Backlinks):
                AssertReadOnly(bundle.Backlinks(target));
                Assert.Same(bundle.Backlinks(target), bundle.Backlinks(target));
                break;
            case nameof(Bundle.ObjectVersions): AssertReadOnly(bundle.ObjectVersions); break;
            case nameof(Bundle.IndexKeys): AssertReadOnly(bundle.IndexKeys); break;
            case nameof(Bundle.LogKeys): AssertReadOnly(bundle.LogKeys); break;
            case nameof(Bundle.ParseProblems): AssertReadOnly(bundle.ParseProblems); break;
            case nameof(Bundle.RejectedKeys):
                var before = bundle.RejectedKeys.ToArray();
                Assert.NotEmpty(before);
                var writable = Assert.IsAssignableFrom<ISet<BundleKey>>(bundle.RejectedKeys);
                Assert.Throws<NotSupportedException>(writable.Clear);
                Assert.True(bundle.RejectedKeys.SetEquals(before));
                break;
            case nameof(Bundle.RejectedPrefixes): AssertReadOnly(bundle.RejectedPrefixes); break;
            case nameof(Bundle.PortabilityIssues): AssertReadOnly(bundle.PortabilityIssues); break;
            case nameof(Bundle.Concepts): AssertReadOnly(bundle.Concepts); break;
            case nameof(Bundle.NonConceptFiles): AssertReadOnly(bundle.NonConceptFiles); break;
            case nameof(Bundle.ExecutableResources): AssertReadOnly(bundle.ExecutableResources); break;
            case nameof(Bundle.IndexFiles): AssertReadOnly(bundle.IndexFiles); break;
            case nameof(Bundle.LogFiles): AssertReadOnly(bundle.LogFiles); break;
            case nameof(Bundle.ParseErrors): AssertReadOnly(bundle.ParseErrors); break;
        }

        var second = handle.Current;
        Assert.Same(bundle, second);
        Assert.Contains(second.LinksFrom(note), link => Equals(target, link.Target));
        Assert.Equal(note, Assert.Single(second.Backlinks(target)));
        Assert.Equal("Original", second.Get(note)!.Document.Frontmatter.Title);
    }
#pragma warning restore CS0618

    [Fact]
    public void Concept_ids_and_bundle_keys_refuse_mutation()
    {
        using var handle = OpenGraph();
        var concept = handle.Current.Get(ConceptId.Parse("guide/target"))!;
        AssertReadOnly(concept.Id.Segments);
        AssertReadOnly(concept.Key!.Segments);
    }

    [Theory]
    [InlineData("concepts")]
    [InlineData("id segments")]
    [InlineData("key segments")]
    [InlineData("executable resources")]
    [InlineData("executable resource keys")]
    [InlineData("executable resource values")]
    [InlineData("required frontmatter keys")]
    [InlineData("recommended frontmatter fields")]
    public void Read_only_views_do_not_expose_writable_storage_via_sync_root(string member)
    {
        using var handle = OpenGraph();
        var bundle = handle.Current;
        var concept = bundle.Get(ConceptId.Parse("guide/target"))!;
        object view = member switch
        {
            "concepts" => bundle.Concepts,
            "id segments" => concept.Id.Segments,
            "key segments" => concept.Key!.Segments,
            "executable resources" => bundle.ExecutableResources,
            "executable resource keys" => bundle.ExecutableResources.Keys,
            "executable resource values" => bundle.ExecutableResources.Values,
            "required frontmatter keys" => Frontmatter.RequiredKeys,
            "recommended frontmatter fields" => Frontmatter.RecommendedFields,
            _ => throw new ArgumentOutOfRangeException(nameof(member)),
        };
        AssertSafeSyncRoot(view);
    }

    [Theory]
    [InlineData("pages")]
    [InlineData("parse errors")]
    [InlineData("frontmatter")]
    [InlineData("links")]
    [InlineData("backlinks")]
    [InlineData("images")]
    [InlineData("concepts")]
    [InlineData("tags")]
    [InlineData("ghosts")]
    [InlineData("edges")]
    [InlineData("types")]
    [InlineData("tree")]
    [InlineData("children")]
    public void Viewer_snapshot_collections_refuse_mutation(string member)
    {
        using var handle = OpenGraph();
        var bundle = handle.Current;
        var site = SiteModel.Build(bundle);
        var note = site.Pages.Single(p => p.Id.ToString() == "note");
        var target = site.Pages.Single(p => p.Id.ToString() == "guide/target");
        switch (member)
        {
            case "pages": AssertReadOnly(site.Pages); break;
            case "parse errors": AssertReadOnly(site.ParseErrors); break;
            case "frontmatter": AssertReadOnly(note.Frontmatter); break;
            case "links": AssertReadOnly(note.Links); break;
            case "backlinks": AssertReadOnly(target.Backlinks); break;
            case "images": AssertReadOnly(note.ImageTargets); break;
            case "concepts": AssertReadOnly(site.Index.Concepts); break;
            case "tags": AssertReadOnly(site.Index.Concepts.Single(c => c.Id == note.Id).Tags); break;
            case "ghosts": AssertReadOnly(site.Index.Ghosts); break;
            case "edges": AssertReadOnly(site.Index.Edges); break;
            case "types": AssertReadOnly(site.Index.Types); break;
            case "tree": AssertReadOnly(site.Index.Tree); break;
            case "children": AssertReadOnly(site.Index.Tree.Single(n => n.Name == "guide").Children); break;
        }

        Assert.Same(bundle, handle.Current);
        Assert.Contains(handle.Current.LinksFrom(note.Id), link => Equals(target.Id, link.Target));
    }

    [Fact]
    public void Snapshot_validators_are_detached_from_host_storage()
    {
        var validators = new List<Func<BundleKey, string?>> { key => key.Name == "refused.md" ? "host refusal" : null };
        var provider = new InMemoryBundleProvider().Add("note.md", Document);
        var bundle = Bundle.Load(provider, new BundleLoadOptions { ExtraKeyValidators = validators });
        validators.Clear();

        AssertReadOnly(bundle.Options.ExtraKeyValidators!);
        Assert.False(bundle.IsKeyAllowed(BundleKey.Parse("refused.md"), out _));
    }

    private static BundleHandle OpenGraph() => new(new InMemoryBundleProvider(BundleKeyConstraintSets.Linux)
        .Add("note.md", Document + "\n[Target](guide/target.md) [Missing](missing.md)\n\n![Image](details.png)")
        .Add("guide/target.md", "---\ntype: Attested Computation\n---\n")
        .Add("index.md", "---\nokf_version: '0.3'\n---\n")
        .Add("log.md", "Log")
        .Add("details.txt", "Details")
        .Add("details.png", "Image")
        .Add("body.md", "Body only")
        .Add("con.md", "Body only")
        .Add("bad.md", "---\nbroken: [\n---\n")
        .Add("refused.md", Document)
        .Add("refused.md/child.txt", "Child"),
        new BundleLoadOptions { ExtraKeyValidators = [key => key.Name == "refused.md" ? "host refusal" : null] });

    private static void AssertReadOnly<T>(IReadOnlyList<T> items)
    {
        var before = items.ToArray();
        Assert.NotEmpty(before);
        var writable = Assert.IsAssignableFrom<IList<T>>(items);
        Assert.Throws<NotSupportedException>(() => writable[0] = default!);
        Assert.Equal(before, items);
        AssertSafeSyncRoot(items);
    }

    private static void AssertReadOnly<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> items) where TKey : notnull
    {
        var first = items.First();
        if (items is IDictionary<TKey, TValue> writable)
        {
            Assert.Throws<NotSupportedException>(() => writable[first.Key] = default!);
        }
        else
        {
            Assert.Throws<InvalidCastException>(() => (IDictionary<TKey, TValue>)items);
        }
        Assert.Equal(first.Value, items[first.Key]);
        AssertSafeSyncRoot(items);
        AssertSafeSyncRoot(items.Keys);
        AssertSafeSyncRoot(items.Values);
    }

    private static void AssertSafeSyncRoot(object view)
    {
        if (view is ICollection collection)
        {
            Assert.Same(view, collection.SyncRoot);
        }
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
