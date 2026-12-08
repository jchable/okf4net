// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OKF4net.Tests.Yaml.Suite;

/// <summary>
/// The <c>yaml-test-suite</c> data vendored under <c>tests/yaml-test-suite/</c>
/// has the five counts written below and the set checksum its README records.
/// <para>
/// What this guards: the <c>-text</c> attribute <c>.gitattributes</c> puts on the
/// directory (a checkout that rewrites line endings changes the checksum, and
/// fails here on the system where it happens), a case file edited, added,
/// removed or renamed, a data file an ignore rule kept out of a commit, and a
/// re-vendoring that leaves the README's checksum behind.
/// </para>
/// <para>
/// What it does not show: that the data is the one upstream published (the
/// counts and the checksum were taken once, at the commit the README names), nor
/// that the rest of the README is right.
/// </para>
/// </summary>
public class YamlTestSuiteProvenanceTests
{
    private const string ChecksumPrefix = "Set checksum (sha256): ";

    [Fact]
    public void The_vendored_suite_is_the_one_its_readme_records()
    {
        var files = Directory.EnumerateFiles(YamlTestSuite.DataRoot, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            // The default skips hidden and system entries, which would then escape the checksum.
            AttributesToSkip = FileAttributes.None,
        })
            .Select(path => (Name: YamlTestSuite.RelativeToData(path), Path: path))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
        var cases = YamlTestSuite.All().ToList();

        Assert.Equal(402, cases.Count);
        Assert.Equal(94, cases.Count(c => c.IsError));
        Assert.Equal(282, cases.Count(c => c.InJson is not null));
        Assert.Equal(402, cases.Count(c => c.Events is not null));
        Assert.Equal(1887, files.Count);

        var checksum = SetChecksum(files);
        var recorded = File.ReadLines(Path.Combine(YamlTestSuite.Root, "README.md"))
            .SingleOrDefault(line => line.StartsWith(ChecksumPrefix, StringComparison.Ordinal));

        Assert.True(
            recorded == ChecksumPrefix + checksum,
            $"README.md records \"{recorded}\"; the files under data/ give \"{ChecksumPrefix}{checksum}\".");
    }

    /// <summary>
    /// SHA-256 of, for each file in the order given: the UTF-8 relative path, one
    /// <c>0x00</c> byte, the file length as 8 big-endian bytes, the file bytes.
    /// </summary>
    private static string SetChecksum(IEnumerable<(string Name, string Path)> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(long)];
        foreach (var (name, path) in files)
        {
            var bytes = File.ReadAllBytes(path);
            hash.AppendData(Encoding.UTF8.GetBytes(name));
            hash.AppendData([0]);
            BinaryPrimitives.WriteInt64BigEndian(length, bytes.LongLength);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
