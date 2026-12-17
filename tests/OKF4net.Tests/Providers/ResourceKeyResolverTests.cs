// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net.Tests.Providers;

public class ResourceKeyResolverTests
{
    private static readonly BundleKey Concept = BundleKey.Parse("computations/revenue.md");
    private static readonly BundleKey TopLevel = BundleKey.Parse("revenue.md");

    [Theory]
    [InlineData("https://example.test/q.sql")]
    [InlineData("s3://bucket/q.sql")]
    [InlineData("C:\\x.sql")]
    [InlineData("//server/share/x.sql")]
    [InlineData("///server/x.sql")]
    [InlineData("//")]
    public void An_external_reference_is_never_dereferenced(string raw)
    {
        Assert.Equal(ResourceKeyOutcome.Url, ResourceKeyResolver.Resolve(Concept, raw, out var key));
        Assert.Null(key);
    }

    [Theory]
    [InlineData("/references/a.sql", "references/a.sql")]
    [InlineData("references/a.sql", "computations/references/a.sql")]
    [InlineData("./a.sql", "computations/a.sql")]
    [InlineData("../references/a.sql", "references/a.sql")]
    [InlineData("a//./b.sql", "computations/a/b.sql")]
    [InlineData("%2e%2e/x.sql", "x.sql")]
    [InlineData("/./a.sql", "a.sql")]
    [InlineData("/e:q.sql", "e:q.sql")]
    [InlineData("./C:/x.sql", "computations/C:/x.sql")]
    public void Resolves_the_spec_table_rows_to_keys(string raw, string expected)
    {
        Assert.Equal(ResourceKeyOutcome.Candidate, ResourceKeyResolver.Resolve(Concept, raw, out var key));
        Assert.Equal(BundleKey.Parse(expected), key);
    }

    [Fact]
    public void Concept_relative_from_a_top_level_concept_resolves_from_the_root()
    {
        Assert.Equal(ResourceKeyOutcome.Candidate, ResourceKeyResolver.Resolve(TopLevel, "./a.sql", out var key));
        Assert.Equal(BundleKey.Parse("a.sql"), key);
    }

    [Theory]
    [InlineData("../../q.sql")]
    [InlineData("/../q.sql")]
    [InlineData("../../")]
    [InlineData("references/../../../")]
    public void Paths_climbing_above_the_root_are_unsafe(string raw)
    {
        Assert.Equal(ResourceKeyOutcome.Unsafe, ResourceKeyResolver.Resolve(Concept, raw, out var key));
        Assert.Null(key);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("references\\a.sql")]
    [InlineData("a\0b.sql")]
    [InlineData("\0/..")]
    [InlineData("/\0/..")]
    [InlineData("\0/../references/a.sql")]
    [InlineData("references\\a.sql/")]
    [InlineData("a\0b/")]
    public void Empty_or_malformed_values_are_unresolvable(string raw)
    {
        Assert.Equal(ResourceKeyOutcome.Unresolvable, ResourceKeyResolver.Resolve(Concept, raw, out var key));
        Assert.Null(key);
    }

    [Theory]
    [InlineData(".", ResourceKeyOutcome.Candidate)]
    [InlineData("./", ResourceKeyOutcome.Prefix)]
    public void A_bare_dot_names_the_concepts_own_prefix(string raw, ResourceKeyOutcome expected)
    {
        Assert.Equal(expected, ResourceKeyResolver.Resolve(Concept, raw, out var key));
        Assert.Equal(BundleKey.Parse("computations"), key);
        Assert.Equal(ResourceKeyOutcome.Root, ResourceKeyResolver.Resolve(TopLevel, raw, out var rootKey));
        Assert.Null(rootKey);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("../")]
    [InlineData("..")]
    [InlineData("/sub/..")]
    [InlineData("/a/b/../../")]
    [InlineData("/./")]
    public void A_value_resolving_to_the_root_itself_is_root(string raw)
    {
        Assert.Equal(ResourceKeyOutcome.Root, ResourceKeyResolver.Resolve(Concept, raw, out var key));
        Assert.Null(key);
    }

    [Theory]
    [InlineData("../")]
    [InlineData("../x/")]
    public void From_a_top_level_concept_a_climb_above_the_root_stays_unsafe(string raw)
    {
        Assert.Equal(ResourceKeyOutcome.Unsafe, ResourceKeyResolver.Resolve(TopLevel, raw, out var key));
        Assert.Null(key);
    }

    [Theory]
    [InlineData("references/a.sql/", "computations/references/a.sql")]
    [InlineData("/references/a.sql/", "references/a.sql")]
    [InlineData("references/a.sql//", "computations/references/a.sql")]
    [InlineData("references/a.sql/./", "computations/references/a.sql")]
    [InlineData("references/", "computations/references")]
    [InlineData("../references/", "references")]
    [InlineData("./C:/x/", "computations/C:/x")]
    public void A_trailing_slash_names_a_prefix(string raw, string expected)
    {
        Assert.Equal(ResourceKeyOutcome.Prefix, ResourceKeyResolver.Resolve(Concept, raw, out var key));
        Assert.Equal(BundleKey.Parse(expected), key);
    }

    [Fact]
    public void A_resolved_key_longer_than_the_bound_is_unresolvable()
    {
        var raw = "/" + new string('a', 1030);
        Assert.Equal(ResourceKeyOutcome.Unresolvable, ResourceKeyResolver.Resolve(Concept, raw, out _));
    }
}
