// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Agents;
using OKF4net.Attestation;
using OKF4net.Internal;
using OKF4net.Providers;

namespace OKF4net.Tests.Providers;

/// <summary>
/// #247: a failure of the PROVIDER (its storage or transport down, a timeout, a credential, a
/// bound) is not a finding about the object being read. <see cref="Bundle.ReadResourceTextAsync"/>
/// keeps the two apart — a local problem keeps its I/O, access or decoding exception, a global
/// one is a <see cref="BundleLoadException"/> naming the exception type only — and every
/// consumer follows the error-priority rule of #139 (2026-10-12: global failures abort,
/// per-resource states are local): the validator fails instead of reporting
/// <c>UnparseableIndex</c>/<c>UnparseableLog</c>, a capture fails instead of refusing, and a tool
/// reports an error instead of a skip note. The load is the exception that is pinned here too: its
/// survey and root-index read keep every raw I/O failure local, since one bad entry must never
/// make the whole bundle unloadable. No provider text reaches a message.
/// </summary>
public class GlobalProviderFailureTests
{
    private const string Secret = "secret-token=123 at https://store.example/bucket";

    private const string Attester = "def attest(**_):\n    return {}\n";

    private const string Computation =
        "---\ntype: Attested Computation\ntitle: Rev\ndescription: Revenue.\nruntime: bigquery\nexecutor: { receipt: [job_id] }\n"
        + "computation: q.sql\nattester: { resource: att.py }\n---\n";

    /// <summary>A host provider's own failure — a network, a credential — with storage internals in its message.</summary>
    private sealed class HostNetworkException() : BundleProviderException(Secret);

    /// <summary>
    /// A raw <see cref="IOException"/> as the filesystem gives one when its storage is
    /// unreachable: <c>ERROR_BAD_NETPATH</c> on Windows, <c>ETIMEDOUT</c> elsewhere (110 on Linux,
    /// 60 on Darwin and the BSDs).
    /// </summary>
    private static IOException StorageUnreachable() => new(
        Secret,
        OperatingSystem.IsWindows() ? unchecked((int)0x80070035) : OperatingSystem.IsLinux() ? 110 : 60);

    private static InMemoryBundleProvider Storage() => new InMemoryBundleProvider()
        .Add("index.md", "# Bundle\n\n* [Rev](rev.md) - Revenue.\n")
        .Add("rev.md", Computation)
        .Add("q.sql", "SELECT 1\n")
        .Add("att.py", Attester)
        .Add("log.md", "# Log\n\n## 2026-07-22\n\n* **Creation**: Bootstrapped.\n");

    private static void AssertNamesTypeOnly(BundleLoadException e, string key, Exception cause)
    {
        Assert.Contains($"'{key}'", e.Message, StringComparison.Ordinal);
        Assert.Contains(cause.GetType().Name, e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", e.Message, StringComparison.Ordinal);
        Assert.Same(cause, e.InnerException);
    }

    // ---- Bundle.ReadResourceTextAsync -------------------------------------------------

    [Fact]
    public async Task A_provider_failure_reading_a_resource_is_a_BundleLoadException_not_an_IOException()
    {
        var storage = Storage();
        var bundle = Bundle.Load(storage);
        var cause = new HostNetworkException();
        storage.FailReadOf("q.sql", cause);

        var e = await Assert.ThrowsAsync<BundleLoadException>(async () => await bundle.ReadResourceTextAsync(BundleKey.Parse("q.sql")));
        AssertNamesTypeOnly(e, "q.sql", cause);

        // The synchronous spelling is the same implementation.
        var sync = Assert.Throws<BundleLoadException>(() => bundle.ReadResourceText(BundleKey.Parse("q.sql")));
        AssertNamesTypeOnly(sync, "q.sql", cause);
    }

    [Fact]
    public async Task A_bound_exceeded_by_the_provider_is_global_and_named_by_its_category()
    {
        var storage = Storage();
        var bundle = Bundle.Load(storage);
        storage.FailReadOf("q.sql", new BundleLimitExceededException(BundleBound.Entries, 7));

        var e = await Assert.ThrowsAsync<BundleLoadException>(async () => await bundle.ReadResourceTextAsync(BundleKey.Parse("q.sql")));
        Assert.Contains("entries", e.Message, StringComparison.Ordinal);
        Assert.IsType<BundleLimitExceededException>(e.InnerException);
    }

    [Fact]
    public async Task A_raw_IOException_saying_the_storage_is_unreachable_is_global()
    {
        var storage = Storage();
        var bundle = Bundle.Load(storage);
        var cause = StorageUnreachable();
        storage.FailReadOf("q.sql", cause);

        var e = await Assert.ThrowsAsync<BundleLoadException>(async () => await bundle.ReadResourceTextAsync(BundleKey.Parse("q.sql")));
        AssertNamesTypeOnly(e, "q.sql", cause);
    }

    [Fact]
    public async Task A_problem_of_the_object_keeps_its_local_exception()
    {
        var storage = Storage().Add("bad.sql", [0x53, 0xFF, 0xFE]);
        var bundle = Bundle.Load(storage);
        var key = BundleKey.Parse("q.sql");

        storage.FailReadOf("q.sql", new BundleObjectNotFoundException(key));
        await Assert.ThrowsAsync<FileNotFoundException>(async () => await bundle.ReadResourceTextAsync(key));

        storage.FailReadOf("q.sql", new BundleObjectTooLargeException(key, 10, 5));
        await Assert.ThrowsAsync<BundleObjectTooLargeException>(async () => await bundle.ReadResourceTextAsync(key));

        storage.FailReadOf("q.sql", new BundleAccessRefusedException(key, Secret));
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await bundle.ReadResourceTextAsync(key));
        Assert.DoesNotContain("secret", refused.Message, StringComparison.Ordinal);

        storage.FailReadOf("q.sql", new UnauthorizedAccessException(Secret));
        var denied = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await bundle.ReadResourceTextAsync(key));
        Assert.DoesNotContain("secret", denied.Message, StringComparison.Ordinal);

        // An I/O failure nothing says is the storage's — a lock, a plain IOException — is the object's.
        storage.FailReadOf("q.sql", new IOException(Secret));
        var io = await Assert.ThrowsAsync<IOException>(async () => await bundle.ReadResourceTextAsync(key));
        Assert.DoesNotContain("secret", io.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<DecoderFallbackException>(async () => await bundle.ReadResourceTextAsync(BundleKey.Parse("bad.sql")));
    }

    // ---- StorageFailure: which raw IOExceptions are global --------------------------

    [Fact]
    public void The_reparse_guard_treats_exactly_three_Win32_storage_errors_as_absent()
    {
        var absentCodes = new List<int>();
        for (var code = 0; code <= ushort.MaxValue; code++)
        {
            var error = new IOException("x", unchecked((int)0x80070000) | code);
            if (StorageFailure.IsAbsentVolumeOrShare(error))
            {
                absentCodes.Add(code);
                Assert.Equal(OperatingSystem.IsWindows(), StorageFailure.IsStorageFailure(error));
            }
        }

        Assert.Equal(new[] { 21, 53, 67 }, absentCodes); // NOT_READY, BAD_NETPATH, BAD_NET_NAME
        Assert.False(StorageFailure.IsAbsentVolumeOrShare(new IOException("x", 53)));
    }

    [Fact]
    public void Only_the_codes_of_an_unreachable_storage_are_global()
    {
        Assert.True(StorageFailure.IsStorageFailure(StorageUnreachable()));

        // The object's own failures, whatever the platform.
        Assert.False(StorageFailure.IsStorageFailure(new IOException("x")));
        Assert.False(StorageFailure.IsStorageFailure(new FileNotFoundException("x")));
        Assert.False(StorageFailure.IsStorageFailure(new DirectoryNotFoundException("x")));
        Assert.False(StorageFailure.IsStorageFailure(new PathTooLongException("x")));
        Assert.False(StorageFailure.IsStorageFailure(new BundleObjectTooLargeException(BundleKey.Parse("a"), 2, 1)));

        if (OperatingSystem.IsWindows())
        {
            Assert.True(StorageFailure.IsStorageFailure(new IOException("x", unchecked((int)0x80070015)))); // ERROR_NOT_READY
            Assert.True(StorageFailure.IsStorageFailure(new IOException("x", unchecked((int)0x80070040)))); // ERROR_NETNAME_DELETED
            Assert.True(StorageFailure.IsStorageFailure(new IOException("x", unchecked((int)0x800704CF)))); // ERROR_NETWORK_UNREACHABLE
            Assert.False(StorageFailure.IsStorageFailure(new IOException("x", unchecked((int)0x80070020)))); // ERROR_SHARING_VIOLATION: the file is locked
            Assert.False(StorageFailure.IsStorageFailure(new IOException("x", unchecked((int)0x80070021)))); // ERROR_LOCK_VIOLATION
            Assert.True(StorageFailure.IsStorageFailure(new IOException("x", unchecked((int)0x8007045D)))); // ERROR_IO_DEVICE (after the load only)
            Assert.False(StorageFailure.IsStorageFailure(new IOException("x", unchecked((int)0x80070017)))); // ERROR_CRC: a bad sector of one file
            Assert.False(StorageFailure.IsStorageFailure(new IOException("x", 0x35))); // the right code, but not a Win32 HRESULT
        }
        else
        {
            Assert.True(StorageFailure.IsStorageFailure(new IOException("x", 5))); // EIO
            Assert.True(StorageFailure.IsStorageFailure(new IOException("x", OperatingSystem.IsLinux() ? 116 : 70))); // ESTALE
            Assert.False(StorageFailure.IsStorageFailure(new IOException("x", 6))); // ENXIO: a socket inside the bundle, opened as a file
            Assert.False(StorageFailure.IsStorageFailure(new IOException("x", 19))); // ENODEV: a device node without a driver
            Assert.False(StorageFailure.IsStorageFailure(new IOException("x", 11))); // EAGAIN / EDEADLK: a lock
            Assert.False(StorageFailure.IsStorageFailure(new IOException("x", 21))); // EISDIR
        }
    }

    // ---- BundleValidator: index.md and log.md -----------------------------------------

    [Theory]
    [InlineData("index.md")]
    [InlineData("log.md")]
    public async Task A_provider_failure_reading_a_reserved_file_fails_the_validation(string reserved)
    {
        var storage = Storage();
        var bundle = Bundle.Load(storage);
        var cause = new HostNetworkException();
        storage.FailReadOf(reserved, cause);

        var e = await Assert.ThrowsAsync<BundleLoadException>(async () => await BundleValidator.ValidateAsync(bundle, new FixedClock(new DateOnly(2026, 8, 1))));
        AssertNamesTypeOnly(e, reserved, cause);
        Assert.Throws<BundleLoadException>(() => BundleValidator.Validate(bundle, new FixedClock(new DateOnly(2026, 8, 1))));
    }

    [Theory]
    [InlineData("index.md")]
    [InlineData("log.md")]
    public async Task An_unreachable_filesystem_storage_fails_the_validation(string reserved)
    {
        var storage = Storage();
        var bundle = Bundle.Load(storage);
        storage.FailReadOf(reserved, StorageUnreachable());

        await Assert.ThrowsAsync<BundleLoadException>(async () => await BundleValidator.ValidateAsync(bundle, new FixedClock(new DateOnly(2026, 8, 1))));
    }

    [Fact]
    public async Task Append_log_keeps_the_host_path_out_of_a_filesystem_lookup_error()
    {
        const string hostPath = "C:/host-private/volume";
        using var temp = new TempDir();
        temp.Write("index.md", "# Bundle\n");
        temp.Write("log.md", "# Log\n\n## 2026-07-22\n\n* **Creation**: Bootstrapped.\n");
        var storage = new FileSystemBundleProvider(temp.Path);
        var bundle = Bundle.Load(storage);
        var writer = new BundleConceptWriter(storage);
        var cause = new IOException(hostPath, OperatingSystem.IsWindows() ? unchecked((int)0x80070015) : 5);
        storage.ExactListingForTest = (directory, pattern) => pattern switch
        {
            "log.md" => throw cause,
            "*" => MatchThenFail(Path.Combine(directory, "index.md"), cause),
            _ => Directory.EnumerateFileSystemEntries(directory, pattern),
        };

        var result = await writer.AppendLogAsync("Update", "Entry.");

        Assert.DoesNotContain(hostPath, result, StringComparison.Ordinal);
        Assert.StartsWith("Error: ", result);
        Assert.Contains("'log.md'", result, StringComparison.Ordinal);
        var failure = await Assert.ThrowsAsync<BundleLoadException>(
            async () => await BundleValidator.ValidateAsync(bundle));
        Assert.DoesNotContain(hostPath, failure.Message, StringComparison.Ordinal);
        Assert.Contains("'log.md'", failure.Message, StringComparison.Ordinal);
        var lookupFailure = Assert.IsType<IOException>(failure.InnerException);
        Assert.DoesNotContain(hostPath, lookupFailure.Message, StringComparison.Ordinal);
        Assert.Equal(cause.HResult, lookupFailure.HResult);
        Assert.Same(cause, lookupFailure.InnerException);
    }

    [Fact]
    public async Task A_storage_failure_during_a_filesystem_lookup_fails_the_loaded_bundle_read()
    {
        using var temp = new TempDir();
        temp.Write("index.md", "# Bundle\n");
        var storage = new FileSystemBundleProvider(temp.Path);
        var bundle = Bundle.Load(storage);
        var cause = StorageUnreachable();
        storage.ExactListingForTest = (_, _) => throw cause;

        var failure = await Assert.ThrowsAsync<BundleLoadException>(
            async () => await bundle.ReadResourceTextAsync(BundleKey.Parse("index.md")));
        var lookupFailure = Assert.IsType<IOException>(failure.InnerException);
        AssertNamesTypeOnly(failure, "index.md", lookupFailure);
        Assert.Equal(cause.HResult, lookupFailure.HResult);
        Assert.Same(cause, lookupFailure.InnerException);
    }

    [Fact]
    public async Task A_storage_failure_during_a_filesystem_lookup_fails_validation()
    {
        using var temp = new TempDir();
        temp.Write("index.md", "# Bundle\n");
        var storage = new FileSystemBundleProvider(temp.Path);
        var bundle = Bundle.Load(storage);
        var cause = StorageUnreachable();
        storage.ExactListingForTest = (_, _) => throw cause;

        var failure = await Assert.ThrowsAsync<BundleLoadException>(
            async () => await BundleValidator.ValidateAsync(bundle, new FixedClock(new DateOnly(2026, 8, 1))));
        var lookupFailure = Assert.IsType<IOException>(failure.InnerException);
        AssertNamesTypeOnly(failure, "index.md", lookupFailure);
        Assert.Equal(cause.HResult, lookupFailure.HResult);
        Assert.Same(cause, lookupFailure.InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Filesystem_exact_lookups_use_partial_matches_and_exists_hides_listing_failures(bool scoped)
    {
        using var temp = new TempDir();
        temp.Write("index.md", "# Bundle\n");
        var storage = new FileSystemBundleProvider(temp.Path);
        var bundle = Bundle.Load(storage);
        var cause = StorageUnreachable();
        var key = BundleKey.Parse("index.md");
        using var scope = scoped ? ((IProviderScope)storage).BeginScope() : null;

        storage.ExactListingForTest = (_, _) => throw cause;
        Assert.False(await storage.ExistsAsync(key, CancellationToken.None));

        storage.ExactListingForTest = (directory, _) =>
            MatchThenFail(Path.Combine(directory, "index.md"), cause);
        Assert.True(await storage.ExistsAsync(key, CancellationToken.None));
        Assert.Equal("# Bundle\n", (await bundle.ReadResourceTextAsync(key)).Text);

        // The partial listing was not memoised. A fresh listing can still fail.
        storage.ExactListingForTest = (_, _) => throw new UnauthorizedAccessException();
        Assert.False(await storage.ExistsAsync(key, CancellationToken.None));
        await Assert.ThrowsAsync<FileNotFoundException>(async () => await bundle.ReadResourceTextAsync(key));
    }

    private static IEnumerable<string> MatchThenFail(string path, IOException cause)
    {
        yield return path;
        throw cause;
    }

    [Fact]
    public void A_local_problem_of_a_reserved_file_is_still_a_diagnostic()
    {
        var storage = Storage();
        var bundle = Bundle.Load(storage);
        var clock = new FixedClock(new DateOnly(2026, 8, 1));

        storage.FailReadOf("index.md", new BundleObjectTooLargeException(BundleKey.Parse("index.md"), 10, 5));
        storage.Add("log.md", [0x23, 0x20, 0xFF, 0xFE, 0x0A]); // not UTF-8
        var report = BundleValidator.Validate(bundle, clock);
        Assert.Contains(report.Diagnostics, d => d.Code == DiagnosticCode.UnparseableIndex && d.Message.StartsWith("index.md could not be read", StringComparison.Ordinal));
        Assert.Contains(report.Diagnostics, d => d.Code == DiagnosticCode.UnparseableLog && d.Message.StartsWith("log.md could not be read", StringComparison.Ordinal));

        // A plain I/O failure of the object, and a vanished one, stay local too.
        storage.FailReadOf("index.md", new IOException(Secret));
        storage.FailReadOf("log.md", new BundleObjectNotFoundException(BundleKey.Parse("log.md")));
        report = BundleValidator.Validate(bundle, clock);
        var index = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.UnparseableIndex);
        Assert.DoesNotContain("secret", index.Message, StringComparison.Ordinal);
        Assert.Contains(report.Diagnostics, d => d.Code == DiagnosticCode.UnparseableLog);
    }

    // ---- Bundle.Load: the survey and the root index ------------------------------------

    /// <summary>
    /// The load does not classify raw I/O failures (#247 review, B1): an <c>EIO</c> can be one bad
    /// sector, an <c>ENXIO</c> a socket inside the bundle, so one entry must never make the whole
    /// bundle unloadable. Every raw <see cref="IOException"/> of the survey is the resource's state.
    /// </summary>
    [Theory]
    [InlineData("plain")]
    [InlineData("unreachable")]
    [InlineData("device-io")]
    [InlineData("enxio")]
    public void Every_raw_IOException_during_the_survey_is_a_state_and_the_load_succeeds(string kind)
    {
        var bundle = Bundle.Load(Storage().FailReadOf("att.py", RawIOException(kind)));

        Assert.Equal(ExecutableResourceState.Unreadable, bundle.ExecutableResources[ConceptId.Parse("rev")].Attester.State);
        Assert.Equal(ExecutableResourceState.Pinned, bundle.ExecutableResources[ConceptId.Parse("rev")].Computation.State);
    }

    [Theory]
    [InlineData(1, ExecutableResourceState.Missing)]
    [InlineData(2, ExecutableResourceState.Unreadable)]
    public void A_filesystem_listing_failure_in_the_survey_stays_local(int failingLookup, ExecutableResourceState expected)
    {
        using var temp = new TempDir();
        temp.Write("rev.md", Computation);
        temp.Write("q.sql", "SELECT 1\n");
        temp.Write("att.py", Attester);
        // Use the load's default bounds, with a separate provider memo too small to keep the root listing.
        var storage = new FileSystemBundleProvider(temp.Path, limits: new BundleLimits { MaxEntries = 1 });
        var attesterLookups = 0;
        storage.ExactListingForTest = (directory, pattern) =>
        {
            if (pattern == "att.py" && ++attesterLookups == failingLookup)
            {
                throw StorageUnreachable();
            }

            return Directory.EnumerateFileSystemEntries(directory, pattern);
        };

        var bundle = Bundle.Load(storage);

        var survey = bundle.ExecutableResources[ConceptId.Parse("rev")];
        Assert.Equal(failingLookup, attesterLookups);
        Assert.Equal(expected, survey.Attester.State);
        Assert.Equal(ExecutableResourceState.Pinned, survey.Computation.State);
    }

    [Fact]
    public void A_filesystem_listing_failure_reading_the_root_index_leaves_the_version_undeclared()
    {
        using var temp = new TempDir();
        temp.Write("rev.md", Computation);
        temp.Write("index.md", "---\nokf_version: \"0.3\"\n---\n# Bundle\n");
        var storage = new FileSystemBundleProvider(temp.Path, limits: new BundleLimits { MaxEntries = 1 });
        Assert.Equal("0.3", Bundle.Load(storage).OkfVersion);

        storage.ExactListingForTest = (directory, pattern) => pattern == "index.md"
            ? throw StorageUnreachable()
            : Directory.EnumerateFileSystemEntries(directory, pattern);

        var bundle = Bundle.Load(storage);

        Assert.Null(bundle.OkfVersion);
        Assert.Equal(1, bundle.Count);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("unreachable")]
    [InlineData("device-io")]
    [InlineData("enxio")]
    public void Every_raw_IOException_reading_the_root_index_declares_no_version_and_the_load_succeeds(string kind)
    {
        var bundle = Bundle.Load(Storage().Add("index.md", "---\nokf_version: \"0.2\"\n---\n# B\n").FailReadOf("index.md", RawIOException(kind)));

        Assert.Null(bundle.OkfVersion);
        Assert.Equal(1, bundle.Count);
    }

    /// <summary>A plain <see cref="IOException"/>, the storage-unreachable one, <c>EIO</c>/<c>ERROR_IO_DEVICE</c> (global after the load), and <c>ENXIO</c> (a socket opened as a file on Linux).</summary>
    private static IOException RawIOException(string kind) => kind switch
    {
        "plain" => new IOException("disk"),
        "unreachable" => StorageUnreachable(),
        "device-io" => new IOException("x", OperatingSystem.IsWindows() ? unchecked((int)0x8007045D) : 5),
        _ => new IOException("x", OperatingSystem.IsWindows() ? unchecked((int)0x80070006) : 6),
    };

    // ---- AttestationOrchestrator.Capture -------------------------------------------------

    [Fact]
    public async Task A_provider_failure_during_a_capture_propagates_instead_of_refusing()
    {
        var storage = Storage();
        var bundle = Bundle.Load(storage);
        var concept = bundle.Get(ConceptId.Parse("rev"))!;
        Assert.NotNull(AttestationOrchestrator.Capture(bundle, concept).Capture);

        var cause = new HostNetworkException();
        storage.FailReadOf("att.py", cause);
        var e = Assert.Throws<BundleLoadException>(() => AttestationOrchestrator.Capture(bundle, concept));
        AssertNamesTypeOnly(e, "att.py", cause);

        storage.FailReadOf("att.py", new IOException("disk")); // still the object's: a refusal, the image possibly behind
        storage.FailReadOf("q.sql", StorageUnreachable());
        await Assert.ThrowsAsync<BundleLoadException>(async () => await AttestationOrchestrator.CaptureAsync(bundle, concept, null, CancellationToken.None));

        storage.FailReadOf("q.sql", new IOException("disk"));
        var refused = AttestationOrchestrator.Capture(bundle, concept);
        Assert.Null(refused.Capture);
        Assert.True(refused.ImageOutdated);
    }

    // ---- OkfBundleTools ---------------------------------------------------------------------

    [Fact]
    public async Task ChangesSince_reports_a_provider_failure_as_an_error_not_a_skipped_log()
    {
        var storage = Storage();
        using var handle = new BundleHandle(storage);
        var tools = new OkfBundleTools(handle);
        Assert.Contains("Bootstrapped.", await tools.ChangesSinceAsync("2026-07-01"), StringComparison.Ordinal);

        storage.FailReadOf("log.md", new HostNetworkException());
        var report = await tools.ChangesSinceAsync("2026-07-01");

        Assert.StartsWith("Error: provider failure reading 'log.md' (HostNetworkException)", report, StringComparison.Ordinal);
        Assert.DoesNotContain("Skipped", report, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetComputation_reports_a_provider_failure_as_an_error_naming_the_type_only()
    {
        var storage = Storage();
        using var handle = new BundleHandle(storage);
        var tools = new OkfBundleTools(handle);
        _ = await handle.GetCurrentAsync(CancellationToken.None); // the handle loads lazily: load it BEFORE the failure, or it is the load (the survey) that fails and the computation-file read is never reached

        storage.FailReadOf("q.sql", StorageUnreachable());
        var shown = await tools.GetComputationAsync("rev");

        Assert.StartsWith("Error: provider failure reading 'q.sql' (IOException)", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", shown, StringComparison.Ordinal);
    }
}
