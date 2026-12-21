// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Diagnostics;
using OKF4net.Providers;

namespace OKF4net.Tests.Providers;

/// <summary>Exercises the filesystem commit across independent processes (#178).</summary>
public class FileSystemBundleProviderProcessTests
{
    private const string Seed = "---\ntype: Note\n---\n\nBody\n";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_conditional_writes_preserve_both_updates_only_with_the_os_lock(bool useLock)
    {
        using var bundle = new TempDir();
        using var cache = new TempDir();
        for (var round = 0; round < 3; round++)
        {
            var file = bundle.Write("concept.md", Seed);
            using var first = new Probe(bundle.Path, "first", useLock ? cache.Path : "");
            Assert.Equal("checked", await first.ReadLineAsync());

            var otherSpelling = Path.Combine(bundle.Path, ".");
            var upperCase = Path.Combine(Path.GetDirectoryName(bundle.Path)!, Path.GetFileName(bundle.Path).ToUpperInvariant());
            if (Directory.Exists(upperCase))
            {
                otherSpelling = upperCase;
            }

            using var second = new Probe(otherSpelling, "second", useLock ? cache.Path : "");
            var secondFirstLine = await second.ReadLineAsync();

            // With the lock, the second is waiting to check. Without it, both have already
            // accepted the original bytes. Release the commits in order on both code paths.
            await first.CommitAsync();
            await first.AssertCommittedAsync();
            if (secondFirstLine == "contended")
            {
                Assert.Equal("checked", await second.ReadLineAsync());
            }

            await second.CommitAsync();
            await second.AssertCommittedAsync();

            Assert.Equal(useLock ? Seed + "first\nsecond\n" : Seed + "second\n", File.ReadAllText(file));
            Assert.Equal(useLock ? "contended" : "checked", secondFirstLine);
            Assert.Equal(["concept.md"], Directory.EnumerateFileSystemEntries(bundle.Path).Select(Path.GetFileName));
        }
    }

    [Fact]
    public async Task Killing_the_process_in_the_commit_releases_the_os_lock()
    {
        using var bundle = new TempDir();
        using var cache = new TempDir();
        var file = bundle.Write("concept.md", Seed);
        using var first = new Probe(bundle.Path, "first", cache.Path);
        Assert.Equal("checked", await first.ReadLineAsync());
        using var second = new Probe(bundle.Path, "second", cache.Path);
        Assert.Equal("contended", await second.ReadLineAsync());

        await first.KillAsync();
        using var prompt = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        Assert.Equal("checked", await second.ReadLineAsync(prompt.Token));
        await second.CommitAsync();
        await second.AssertCommittedAsync(prompt.Token);
        Assert.Equal(Seed + "second\n", File.ReadAllText(file));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_held_os_lock_can_be_cancelled_or_time_out_without_committing(bool cancel)
    {
        using var bundle = new TempDir();
        using var cache = new TempDir();
        var file = bundle.Write("concept.md", Seed);
        using var first = new Probe(bundle.Path, "first", cache.Path);
        Assert.Equal("checked", await first.ReadLineAsync());

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var provider = new FileSystemBundleProvider(bundle.Path) { CommitLockCacheForTest = cache.Path };
        var key = BundleKey.Parse("concept.md");
        using var snapshot = await provider.ReadAsync(key, expected: null, CancellationToken.None);
        var condition = BundleWriteCondition.IfMatch(snapshot.Version);
        var started = Stopwatch.StartNew();
        if (cancel)
        {
            provider.CommitLockContendedForTest = cts.Cancel;
            var failure = await Assert.ThrowsAsync<OperationCanceledException>(() => provider.WriteAsync(key, "cancelled"u8.ToArray(), condition, cts.Token).AsTask());
            Assert.Equal(cts.Token, failure.CancellationToken);
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));
        }
        else
        {
            var failure = await Assert.ThrowsAsync<BundleWriteNotCommittedException>(() => provider.WriteAsync(key, "timed out"u8.ToArray(), condition, cts.Token).AsTask());
            Assert.Equal(key, failure.Key);
            Assert.IsType<TimeoutException>(failure.InnerException);
            Assert.DoesNotContain(cache.Path, failure.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.InRange(started.Elapsed, TimeSpan.FromSeconds(4.9), TimeSpan.FromSeconds(10));
        }

        Assert.Equal(Seed, File.ReadAllText(file));
        // The only temporary belongs to the child still paused in its commit.
        Assert.Single(Directory.EnumerateFiles(bundle.Path, ".okf-write-*.tmp"));
        await first.CommitAsync();
        await first.AssertCommittedAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unsafe_or_unavailable_cache_falls_back_without_adding_bundle_entries(bool insideBundle)
    {
        using var bundle = new TempDir();
        using var cache = new TempDir();
        var file = bundle.Write("concept.md", Seed);
        cache.Write("okf4net", "blocks cache creation");
        var local = insideBundle ? Path.Combine(bundle.Path, "local") : cache.Path;
        var provider = new FileSystemBundleProvider(bundle.Path) { CommitLockCacheForTest = local };
        var key = BundleKey.Parse("concept.md");
        using var snapshot = await provider.ReadAsync(key, expected: null, CancellationToken.None);

        await provider.WriteAsync(key, "updated"u8.ToArray(), BundleWriteCondition.IfMatch(snapshot.Version), CancellationToken.None);

        Assert.Equal("updated", File.ReadAllText(file));
        Assert.Equal(["concept.md"], Directory.EnumerateFileSystemEntries(bundle.Path).Select(Path.GetFileName));
    }

    [Fact]
    public void The_concept_writer_retries_a_commit_lock_timeout()
    {
        using var bundle = new TempDir();
        var file = bundle.Write("concept.md", Seed);
        var provider = new FileSystemBundleProvider(bundle.Path) { CommitLockCacheForTest = "" };
        var attempts = 0;
        provider.BeforeCommitForTest = (_, _) =>
        {
            if (++attempts == 1)
            {
                throw new BundleWriteNotCommittedException(BundleKey.Parse("concept.md"), new TimeoutException());
            }
        };
        var writer = new BundleConceptWriter(provider) { Sleep = _ => { } };

        var result = writer.RecordVerifications(["concept"], "human:ada", "2026-10-19T00:00:00Z");

        Assert.True(result.Recorded, result.Message);
        Assert.Equal(2, attempts);
        Assert.Single(OkfDocument.Parse(File.ReadAllText(file)).Frontmatter.Verified);
    }

    private sealed class Probe : IDisposable
    {
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(30));
        private readonly Process _process;
        private readonly Task<string> _stderr;

        internal Probe(string root, string append, string cache)
        {
            // Same discovery and build convention as YamlHostileInputTests.
            var testBin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var probe = Path.Combine(TestPaths.RepoRoot(), "tests", "FileSystemCommitProbe", "bin", testBin.Parent!.Name, testBin.Name, "FileSystemCommitProbe.dll");
            Assert.True(File.Exists(probe), $"probe not built at {probe}");
            var start = new ProcessStartInfo(TestProcess.DotnetHost())
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                ArgumentList = { probe, root, append, cache },
            };
            _process = Process.Start(start)!;
            _stderr = _process.StandardError.ReadToEndAsync();
        }

        internal async Task<string> ReadLineAsync(CancellationToken ct = default)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_deadline.Token, ct);
            var line = await _process.StandardOutput.ReadLineAsync(deadline.Token);
            if (line is null)
            {
                Assert.Fail($"unexpected end of probe output\n{await _stderr.WaitAsync(deadline.Token)}");
            }

            return line!;
        }

        internal async Task CommitAsync()
        {
            await _process.StandardInput.WriteLineAsync("commit".AsMemory(), _deadline.Token);
            await _process.StandardInput.FlushAsync(_deadline.Token);
        }

        internal async Task AssertCommittedAsync(CancellationToken ct = default)
        {
            Assert.Equal("committed", await ReadLineAsync(ct));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_deadline.Token, ct);
            await _process.WaitForExitAsync(deadline.Token);
            Assert.True(_process.ExitCode == 0, await _stderr.WaitAsync(deadline.Token));
        }

        internal async Task KillAsync()
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync(_deadline.Token);
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }

            _process.Dispose();
            _deadline.Dispose();
        }
    }
}
