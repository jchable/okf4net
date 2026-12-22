// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Security.Cryptography;

namespace OKF4net.Tests;

/// <summary>
/// The two specification texts vendored under <c>docs/spec/</c> have the size
/// and the <c>sha256</c> written below, and <c>docs/spec/README.md</c> carries
/// each <c>sha256</c> somewhere in its text.
/// <para>
/// What this guards: the <c>-text</c> attribute <c>.gitattributes</c> puts on both
/// paths (a checkout that rewrites line endings changes the size and the hash,
/// and fails here on the system where it happens), a hand edit of either file,
/// and a re-vendoring that leaves <c>docs/spec/README.md</c> behind.
/// </para>
/// <para>
/// What it does not show: that the rest of the provenance table (commit, date,
/// line count, which column a hash sits in) is right, nor that either text is
/// the one upstream published. The
/// expected values below were taken from upstream once, at the commits the
/// provenance table names; this test only says the files have not moved since.
/// </para>
/// </summary>
public class VendoredSpecTests
{
    [Theory]
    [InlineData("SPEC.md", "a1fcc51be23fce5c1e4e198f0a71af6046a5286503959caa4009311f74fac3f1", 53835)]
    [InlineData("SPEC-v0.2.md", "26aa5da029278939f914e578107242d9607d4f2dc5fe153272b82f9ed1030101", 37748)]
    public void A_vendored_spec_text_is_byte_for_byte_the_one_its_provenance_table_records(
        string fileName, string sha256, int size)
    {
        var dir = Path.Combine(TestPaths.RepoRoot(), "docs", "spec");
        var bytes = File.ReadAllBytes(Path.Combine(dir, fileName));

        Assert.Equal(size, bytes.Length);
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Assert.Contains(sha256, File.ReadAllText(Path.Combine(dir, "README.md")), StringComparison.Ordinal);
    }
}
