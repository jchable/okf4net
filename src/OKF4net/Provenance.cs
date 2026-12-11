// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>
/// One provenance source entry (§5.1). <see cref="Resource"/> is required within the entry; a
/// missing one makes the reader ignore the entry (v0.3 §11.2 rule 3). <see cref="UsageWindow"/> is an
/// optional per-entry override of the shared, top-level <c>usage_window</c> (§5.1: "A single entry
/// MAY carry its own <c>usage_window</c> to override the shared one."); <see langword="null"/> means
/// the entry has no override and falls back to the shared window. See
/// <see cref="Frontmatter.EffectiveUsageWindow"/> for the resolution rule between the two.
/// </summary>
public readonly record struct Source(string? Id, string Resource, string? Title, Actor? Author, long? UsageCount, string? LastModified, UsageWindow? UsageWindow = null);

/// <summary>
/// A §5.1 <c>{ from, to }</c> datetime range framing <c>usage_count</c>. It occupies two positions:
/// the shared, top-level sibling of <c>sources</c> (<see cref="Frontmatter.UsageWindow"/>), and a
/// single entry's own override of it (<see cref="Source.UsageWindow"/>) — so one instance no longer
/// frames <em>every</em> <c>usage_count</c> in a document. Use
/// <see cref="Frontmatter.EffectiveUsageWindow"/> to get the window that actually applies to a given
/// entry rather than reading either position alone.
/// </summary>
public readonly record struct UsageWindow(string? From, string? To);

/// <summary>Parses the §5.1 provenance frontmatter. Lenient: non-conforming shapes yield empty/default rather than throwing.</summary>
public static class Provenance
{
    /// <summary>Parses <c>sources</c> as a sequence or a single mapping (OKF v0.3 §11.2); empty, non-mapping and resource-less entries are ignored.</summary>
    public static IReadOnlyList<Source> ParseSources(YamlValue? value)
    {
        var list = new List<Source>();
        foreach (var item in YamlValue.AsList(value))
        {
            if (item is not YamlMapping m)
            {
                continue;
            }

            var resource = Frontmatter.Present(m.Get("resource"))?.AsDisplayString();
            if (resource is null)
            {
                continue;
            }

            var author = Frontmatter.Present(m.Get("author"))?.AsDisplayString();
            list.Add(new Source(
                Id: Frontmatter.Present(m.Get("id"))?.AsDisplayString(),
                Resource: resource,
                Title: Frontmatter.Present(m.Get("title"))?.AsDisplayString(),
                Author: author is null ? null : Actor.Parse(author),
                UsageCount: Frontmatter.Present(m.Get("usage_count"))?.AsInt(),
                LastModified: Frontmatter.Present(m.Get("last_modified"))?.AsDisplayString(),
                UsageWindow: ParseUsageWindow(Frontmatter.Present(m.Get("usage_window")))));
        }

        return list;
    }

    /// <summary>Parses the <c>usage_window</c> mapping; a non-mapping value yields null.</summary>
    public static UsageWindow? ParseUsageWindow(YamlValue? value)
        => value is YamlMapping m ? new UsageWindow(Frontmatter.Present(m.Get("from"))?.AsDisplayString(), Frontmatter.Present(m.Get("to"))?.AsDisplayString()) : null;

    /// <summary>
    /// Serializes §5.1 provenance sources to the <see cref="YamlSequence"/> <see cref="ParseSources"/>
    /// reads back. Each entry uses the canonical key order <c>id, resource, title, author,
    /// usage_count, last_modified, usage_window</c> (the order <see cref="ParseSources"/> itself
    /// reads them in); a <see langword="null"/> field on a <see cref="Source"/> is omitted from its
    /// mapping rather than written as an explicit YAML null. <see cref="Source.UsageWindow"/> is
    /// written whenever it is non-null, even when both its bounds are null: the empty mapping
    /// <c>usage_window: {}</c> is a present-but-empty override, distinct from an absent key, and is
    /// preserved as such rather than collapsed. <paramref name="sources"/> is enumerated exactly
    /// once, and the order of its elements is preserved unchanged in the returned sequence (no
    /// sorting, no deduplication).
    /// </summary>
    public static YamlSequence ToYaml(IEnumerable<Source> sources)
    {
        var items = new List<YamlValue>();
        foreach (var source in sources)
        {
            var map = new YamlMapping();
            if (source.Id is not null)
            {
                map.Insert("id", new YamlString(source.Id));
            }

            map.Insert("resource", new YamlString(source.Resource ?? ""));

            if (source.Title is not null)
            {
                map.Insert("title", new YamlString(source.Title));
            }

            if (source.Author is not null)
            {
                map.Insert("author", new YamlString(source.Author.Value.Raw));
            }

            if (source.UsageCount is not null)
            {
                map.Insert("usage_count", new YamlInt(source.UsageCount.Value));
            }

            if (source.LastModified is not null)
            {
                map.Insert("last_modified", new YamlString(source.LastModified));
            }

            if (source.UsageWindow is { } window)
            {
                map.Insert("usage_window", UsageWindowToYaml(window));
            }

            items.Add(map);
        }

        return new YamlSequence(items);
    }

    /// <summary>
    /// Serializes one §5.1 <c>usage_window</c> to the mapping <see cref="ParseUsageWindow"/> reads
    /// back: key order <c>from, to</c>, a <see langword="null"/> bound omitted, and a window with no
    /// bounds kept as the empty mapping rather than collapsed. The one serialization of a window,
    /// shared by a per-entry override (<see cref="ToYaml"/>) and the shared top-level window
    /// (<see cref="OkfDocumentBuilder.SharedUsageWindow"/>).
    /// </summary>
    internal static YamlMapping UsageWindowToYaml(UsageWindow window)
    {
        var windowMap = new YamlMapping();
        if (window.From is not null)
        {
            windowMap.Insert("from", new YamlString(window.From));
        }

        if (window.To is not null)
        {
            windowMap.Insert("to", new YamlString(window.To));
        }

        return windowMap;
    }
}
