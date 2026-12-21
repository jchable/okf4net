// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests;

/// <summary>
/// Optimistic concurrency in <see cref="BundleConceptWriter"/> (spec §4, decisions B4, B5): a write
/// conditioned by its caller is never retried, a read-modify-write is retried on a conflict at most
/// three times with a growing random delay, re-reading each time and calling <c>buildBody</c> once
/// per attempt. The conflicts come from a writer outside the writer's lock, scripted through the
/// in-memory provider, or real through two provider instances over one directory.
/// </summary>
public class BundleConceptWriterRetryTests
{
    private const string Fm = "type: Metric\ntitle: DAU\ndescription: Daily active users.\n";
    private const string Doc = "---\ntype: Metric\ntitle: DAU\ndescription: Daily active users.\n---\n\nbody\n";
    private const string Changed = "---\ntype: Metric\ntitle: DAU\ndescription: Daily active users.\nowner: elsewhere\n---\n\nchanged elsewhere\n";

    private static byte[] InvalidUtf8() => [.. Encoding.UTF8.GetBytes("---\ntype: Metric\ntitle: D"), 0xFF, .. Encoding.UTF8.GetBytes("\ndescription: d\n---\n\nbody\n")];

    private static BundleKey K(string s) => BundleKey.Parse(s);

    private static string Text(IBundleProvider p, string key)
    {
        using var obj = p.Read(K(key));
        return new StreamReader(obj.Content, Encoding.UTF8).ReadToEnd();
    }

    private static BundleObjectVersion VersionOf(IBundleProvider p, string key)
    {
        using var obj = p.Read(K(key));
        return obj.Version;
    }

    private static (BundleConceptWriter Writer, List<TimeSpan> Delays) WriterOver(IBundleProvider p)
    {
        var delays = new List<TimeSpan>();
        var writer = new BundleConceptWriter(p) { Sleep = delays.Add, UtcNow = () => new DateTime(2026, 8, 28, 9, 14, 0, DateTimeKind.Utc) };
        return (writer, delays);
    }

    /// <summary>What a write returns when its notification raised <see cref="WriterNotifyingWithAConflict"/>'s conflict: the notification's own text (B46).</summary>
    private const string NotificationConflict = "Error: 'elsewhere.md' changed since it was read; the write was refused";

    /// <summary>
    /// A writer whose write notification raises a conflict of another operation — on its first
    /// call only, or on every call — after the write it follows is committed (external review,
    /// F6), with the number of its calls.
    /// </summary>
    private static (BundleConceptWriter Writer, List<TimeSpan> Delays, Func<int> Notifications) WriterNotifyingWithAConflict(IBundleProvider p, bool always)
    {
        var delays = new List<TimeSpan>();
        var notifications = 0;
        var writer = new BundleConceptWriter(p, onWriteCommitted: () =>
        {
            if (++notifications == 1 || always)
            {
                throw new BundleWriteConflictException(K("elsewhere.md"));
            }
        })
        {
            Sleep = delays.Add,
            UtcNow = () => new DateTime(2026, 8, 28, 9, 14, 0, DateTimeKind.Utc),
        };
        return (writer, delays, () => notifications);
    }

    [Fact]
    public void A_write_conditioned_on_the_version_read_lands_only_on_that_version()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, _) = WriterOver(storage);
        var v1 = VersionOf(storage, "metrics/dau.md");

        Assert.StartsWith("Written metrics/dau (updated,", writer.WriteConcept("metrics/dau", Fm, "second\n", BundleWriteCondition.IfMatch(v1)), StringComparison.Ordinal);
        Assert.Equal(
            "Error: 'metrics/dau' changed since it was read, or no longer exists; the write was refused. Read it again before writing it.",
            writer.WriteConcept("metrics/dau", Fm, "third\n", BundleWriteCondition.IfMatch(v1)));
        Assert.EndsWith("second\n", Text(storage, "metrics/dau.md"), StringComparison.Ordinal);

        Assert.Equal(
            "Error: 'metrics/new' changed since it was read, or no longer exists; the write was refused. Read it again before writing it.",
            writer.WriteConcept("metrics/new", Fm, "x\n", BundleWriteCondition.IfMatch(v1)));
        Assert.False(storage.Exists(K("metrics/new.md")));
    }

    /// <summary>
    /// An <c>IfMatch</c> write is never a creation, so it skips the tree check that a creation
    /// makes (<see cref="BundleTreeCheck"/>): under a policy that folds case, with a case twin
    /// stored, the write over the absent key still reaches the provider and is refused as the
    /// condition that did not hold — the conflict text, no listing of the bundle — where the tree
    /// check would have answered with the twin's name after a full enumeration.
    /// </summary>
    [Fact]
    public void An_IfMatch_write_over_an_absent_key_beside_a_case_twin_is_a_conflict_without_listing_the_bundle()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("Metrics/DAU.md", Doc);
        var writer = new BundleConceptWriter(storage, options: new BundleLoadOptions { KeyPolicy = BundleKeyPolicy.Strict });
        var twinVersion = VersionOf(storage, "Metrics/DAU.md");
        storage.ClearCalls();

        var result = writer.WriteConcept("metrics/dau", Fm, "x\n", BundleWriteCondition.IfMatch(twinVersion));

        Assert.Equal("Error: 'metrics/dau' changed since it was read, or no longer exists; the write was refused. Read it again before writing it.", result);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("enumerate", StringComparison.Ordinal));
        Assert.Contains(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
        Assert.False(storage.Exists(K("metrics/dau.md")));
    }

    [Fact]
    public void A_creation_conditioned_on_absence_refuses_an_existing_concept()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, _) = WriterOver(storage);
        var frontmatter = Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(Fm));

        Assert.Equal(
            "Error: 'metrics/dau' already exists; the write was refused. Read it before writing it.",
            writer.WriteConcept("metrics/dau", frontmatter, "x\n", BundleWriteCondition.MustNotExist));
        Assert.Equal(Doc, Text(storage, "metrics/dau.md"));
        Assert.StartsWith("Written metrics/rev (new,", writer.WriteConcept("metrics/rev", frontmatter, "x\n", BundleWriteCondition.MustNotExist), StringComparison.Ordinal);
    }

    /// <summary>A caller's condition is never retried: retrying would overwrite what the caller has not seen (spec §4).</summary>
    [Fact]
    public void A_write_conditioned_by_its_caller_is_never_retried()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, delays) = WriterOver(storage);
        var v1 = VersionOf(storage, "metrics/dau.md");
        storage.BeforeNextWrite(p => p.Add("metrics/dau.md", Changed));
        storage.ClearCalls();

        Assert.StartsWith("Error: 'metrics/dau' changed since it was read", writer.WriteConcept("metrics/dau", Fm, "mine\n", BundleWriteCondition.IfMatch(v1)), StringComparison.Ordinal);

        Assert.Single(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
        Assert.Empty(delays);
        Assert.Equal(Changed, Text(storage, "metrics/dau.md"));
    }

    // ---- WriteConcept over the concept it reads first (design §6.5, "Conditions d'écriture") ----

    /// <summary>A hand-written concept a re-serialization would change (comment, quotes, CRLF).</summary>
    private const string Hand = "---\r\ntype: Metric  # kind\r\ntitle: 'DAU'\r\ndescription: Daily active users.\r\n---\r\n\r\nbody\r\n";

    private const string FmMau = "type: Metric\ntitle: MAU\ndescription: Daily active users.\n";

    private static IEnumerable<string> Writes(InMemoryBundleProvider p) => p.Calls.Where(c => c.StartsWith("write ", StringComparison.Ordinal));

    /// <summary>What <see cref="OkfDocument.Serialize"/> writes for <paramref name="fm"/> and <paramref name="body"/>: the whole emitted document.</summary>
    private static string Emitted(string fm, string body) => new OkfDocument(Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(fm)), body).Serialize();

    private static BundleObjectVersion VersionOfBytes(byte[] bytes) => new(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task A_transient_read_failure_leaves_the_existing_bytes_for_a_targeted_retry(bool asynchronous, bool ifMatch)
    {
        const string hostPath = @"C:\private\bundle\metrics\dau.md";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Hand);
        var provider = new HookedReads(storage)
        {
            BeforeRead = n =>
            {
                if (n == 1)
                {
                    throw new IOException(hostPath);
                }
            },
        };
        var writer = new BundleConceptWriter(provider);
        var condition = ifMatch ? BundleWriteCondition.IfMatch(VersionOf(storage, "metrics/dau.md")) : BundleWriteCondition.None;
        storage.ClearCalls();

        async Task<string> WriteAsync() => asynchronous
            ? await writer.WriteConceptAsync("metrics/dau", FmMau, "body\n", condition)
            : writer.WriteConcept("metrics/dau", FmMau, "body\n", condition);

        Assert.Equal("Error: 'metrics/dau' could not be read (IOException)", await WriteAsync());
        Assert.Empty(Writes(storage));
        using (var current = storage.Read(K("metrics/dau.md")))
        using (var bytes = new MemoryStream())
        {
            current.Content.CopyTo(bytes);
            Assert.Equal(Encoding.UTF8.GetBytes(Hand), bytes.ToArray());
        }

        Assert.StartsWith("Written metrics/dau (updated,", await WriteAsync(), StringComparison.Ordinal);
        Assert.Equal(Hand.Replace("'DAU'", "MAU", StringComparison.Ordinal), Text(storage, "metrics/dau.md"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_absent_key_is_created_even_if_the_read_failed(bool failRead)
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        var provider = new HookedReads(storage)
        {
            BeforeRead = failRead ? _ => throw new IOException("read failed") : null,
        };
        var writer = new BundleConceptWriter(provider);

        Assert.StartsWith("Written metrics/dau (new,", await writer.WriteConceptAsync("metrics/dau", FmMau, "body\n"), StringComparison.Ordinal);
        Assert.Equal(Emitted(FmMau, "body\n"), Text(storage, "metrics/dau.md"));
    }

    [Fact]
    public async Task An_unreadable_key_with_a_failed_existence_check_is_not_written()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Hand);
        var provider = new HookedReads(storage)
        {
            BeforeRead = _ => throw new IOException("read failed"),
            BeforeExists = () => throw new UnauthorizedAccessException(@"C:\private\bundle\metrics\dau.md"),
        };
        var writer = new BundleConceptWriter(provider);

        Assert.Equal("Error: 'metrics/dau' could not be read (UnauthorizedAccessException)", await writer.WriteConceptAsync("metrics/dau", FmMau, "body\n"));
        Assert.Empty(Writes(storage));
        Assert.Equal(Hand, Text(storage, "metrics/dau.md"));
    }

    /// <summary>
    /// An unconditional write over a concept that keeps changing: each attempt reads, edits and
    /// writes under the version read; after three conflicts the whole emitted document is written
    /// with no condition, so the call succeeds. Two delays, between the three attempts.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_unconditional_write_retries_then_overwrites(bool asynchronous)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Hand);
        var provider = new HookedReads(storage) { AfterRead = n => storage.Add("metrics/dau.md", Hand.Replace("body", $"changed {n}", StringComparison.Ordinal)) };
        var delays = new List<TimeSpan>();
        var writer = new BundleConceptWriter(provider)
        {
            Sleep = delays.Add,
            DelayAsync = (d, _) =>
            {
                delays.Add(d);
                return Task.CompletedTask;
            },
        };

        var result = asynchronous
            ? await writer.WriteConceptAsync("metrics/dau", FmMau, "mine\n")
            : writer.WriteConcept("metrics/dau", FmMau, "mine\n");

        Assert.StartsWith("Written metrics/dau (updated,", result, StringComparison.Ordinal);
        Assert.Equal(
            ["write metrics/dau.md IfMatch", "write metrics/dau.md IfMatch", "write metrics/dau.md IfMatch", "write metrics/dau.md None"],
            Writes(storage));
        Assert.Equal(3, provider.Reads);
        Assert.Equal(2, delays.Count);
        Assert.Equal(Emitted(FmMau, "mine\n"), Text(storage, "metrics/dau.md"));
    }

    /// <summary>A conflict on the first attempt only: the second attempt edits the text it read then.</summary>
    [Fact]
    public void An_unconditional_write_that_meets_a_change_edits_the_new_text()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, delays) = WriterOver(storage);
        storage.BeforeNextWrite(p => p.Add("metrics/dau.md", Hand));

        Assert.StartsWith("Written metrics/dau (updated,", writer.WriteConcept("metrics/dau", FmMau, "body\n"), StringComparison.Ordinal);

        Assert.Equal(["write metrics/dau.md IfMatch", "write metrics/dau.md IfMatch"], Writes(storage));
        Assert.Single(delays);
        Assert.Equal(Hand.Replace("'DAU'", "MAU", StringComparison.Ordinal), Text(storage, "metrics/dau.md"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void WriteConcept_retries_a_commit_lock_timeout_within_its_attempt_budget(int timeouts)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Hand);
        var provider = new HookedReads(storage);
        var (writer, delays) = WriterOver(provider);
        for (var n = 1; n <= timeouts; n++)
        {
            storage.FailWrite(n, new BundleWriteNotCommittedException(K("metrics/dau.md"), new TimeoutException()));
        }

        var result = writer.TryWriteConcept("metrics/dau", Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(FmMau)), "body\n");

        var exhausted = timeouts == 3;
        var attempts = exhausted ? 3 : 2;
        Assert.Equal(attempts, provider.Reads);
        Assert.Equal(attempts - 1, delays.Count);
        Assert.Equal(Enumerable.Repeat("write metrics/dau.md IfMatch", attempts), Writes(storage));
        Assert.Equal(exhausted ? ConceptWriteOutcome.Failed : ConceptWriteOutcome.Written, result.Outcome);
        Assert.Equal(exhausted ? ConceptWriteReason.StorageFailure : ConceptWriteReason.None, result.Reason);
        Assert.Equal(exhausted ? Hand : Hand.Replace("'DAU'", "MAU", StringComparison.Ordinal), Text(storage, "metrics/dau.md"));
    }

    [Fact]
    public void WriteConcept_reports_a_commit_lock_timeout_on_the_unconditional_fallback()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Hand);
        var (writer, delays) = WriterOver(storage);
        var key = K("metrics/dau.md");
        for (var n = 1; n <= 3; n++)
        {
            storage.FailWrite(n, new BundleWriteConflictException(key));
        }

        storage.FailWrite(4, new BundleWriteNotCommittedException(key, new TimeoutException()));

        var result = writer.TryWriteConcept("metrics/dau", Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(FmMau)), "body\n");

        Assert.Equal(ConceptWriteOutcome.Failed, result.Outcome);
        Assert.Equal(ConceptWriteReason.StorageFailure, result.Reason);
        Assert.Equal(2, delays.Count);
        Assert.Equal(["write metrics/dau.md IfMatch", "write metrics/dau.md IfMatch", "write metrics/dau.md IfMatch", "write metrics/dau.md None"], Writes(storage));
        Assert.Equal(Hand, Text(storage, "metrics/dau.md"));
    }

    /// <summary>
    /// <c>IfMatch(v)</c>: at version <c>v</c> the write is the targeted edit, under <c>IfMatch(v)</c>;
    /// at another version it is attempted as is, refused with the message of before, never retried.
    /// </summary>
    [Fact]
    public void An_if_match_write_edits_only_at_that_version()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Hand);
        var (writer, delays) = WriterOver(storage);
        var v = VersionOf(storage, "metrics/dau.md");
        storage.ClearCalls();

        Assert.StartsWith("Written metrics/dau (updated,", writer.WriteConcept("metrics/dau", FmMau, "body\n", BundleWriteCondition.IfMatch(v)), StringComparison.Ordinal);
        Assert.Equal(Hand.Replace("'DAU'", "MAU", StringComparison.Ordinal), Text(storage, "metrics/dau.md"));
        Assert.Equal(["write metrics/dau.md IfMatch"], Writes(storage));

        storage.ClearCalls();
        Assert.Equal(
            "Error: 'metrics/dau' changed since it was read, or no longer exists; the write was refused. Read it again before writing it.",
            writer.WriteConcept("metrics/dau", Fm.Replace("DAU", "WAU", StringComparison.Ordinal), "body\n", BundleWriteCondition.IfMatch(v)));
        Assert.Equal(["write metrics/dau.md IfMatch"], Writes(storage));
        Assert.Empty(delays);
        Assert.Equal(Hand.Replace("'DAU'", "MAU", StringComparison.Ordinal), Text(storage, "metrics/dau.md"));
    }

    /// <summary><c>MustNotExist</c> over a file: refused with the message of before, and the file is not even read.</summary>
    [Theory]
    [InlineData("yaml")]
    [InlineData("frontmatter")]
    public void A_must_not_exist_write_over_a_file_is_refused(string overload)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Hand);
        var (writer, _) = WriterOver(storage);
        storage.ClearCalls();

        var result = overload == "yaml"
            ? writer.WriteConcept("metrics/dau", FmMau, "x\n", BundleWriteCondition.MustNotExist)
            : writer.WriteConcept("metrics/dau", Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(FmMau)), "x\n", BundleWriteCondition.MustNotExist);

        Assert.Equal("Error: 'metrics/dau' already exists; the write was refused. Read it before writing it.", result);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("read ", StringComparison.Ordinal));
        Assert.Equal(Hand, Text(storage, "metrics/dau.md"));
    }

    /// <summary>
    /// When the file can be read but its encoding or frontmatter gives no base (design §6.5), the
    /// whole emitted document is written under the caller's condition.
    /// </summary>
    [Theory]
    [InlineData("duplicate-key", false)]
    [InlineData("invalid-yaml", false)]
    [InlineData("invalid-utf8", false)]
    [InlineData("duplicate-key", true)]
    [InlineData("invalid-yaml", true)]
    [InlineData("invalid-utf8", true)]
    [InlineData("too-deep", false)]
    [InlineData("too-deep", true)]
    [InlineData("no-frontmatter", false)]
    [InlineData("no-frontmatter", true)]
    public void A_write_over_a_file_without_a_base_writes_the_whole_document(string kind, bool ifMatch)
    {
        var bytes = kind switch
        {
            "too-deep" => Encoding.UTF8.GetBytes("---\ntype: " + new string('[', 1100) + new string(']', 1100) + "\ntitle: DAU\ndescription: d\n---\n\nbody\n"),
            "no-frontmatter" => Encoding.UTF8.GetBytes("# just a body\n"),
            "duplicate-key" => Encoding.UTF8.GetBytes("---\ntype: Metric\ntype: Other\ntitle: DAU\ndescription: d\n---\n\nbody\n"),
            "invalid-yaml" => Encoding.UTF8.GetBytes("---\ntype: [Metric\ntitle: DAU\n---\n\nbody\n"),
            "invalid-utf8" => InvalidUtf8(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", bytes);
        var writer = new BundleConceptWriter(storage);
        var condition = ifMatch ? BundleWriteCondition.IfMatch(VersionOfBytes(bytes)) : BundleWriteCondition.None;
        storage.ClearCalls();

        var result = writer.WriteConcept("metrics/dau", FmMau, "mine\n", condition);

        Assert.StartsWith("Written metrics/dau (updated,", result, StringComparison.Ordinal);
        Assert.Equal([ifMatch ? "write metrics/dau.md IfMatch" : "write metrics/dau.md None"], Writes(storage));
        Assert.Equal(Emitted(FmMau, "mine\n"), Text(storage, "metrics/dau.md"));
    }

    [Fact]
    public async Task An_async_write_repairs_invalid_utf8_with_the_whole_document()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", InvalidUtf8());
        var writer = new BundleConceptWriter(storage);

        var result = await writer.WriteConceptAsync("metrics/dau", FmMau, "mine\n");

        Assert.StartsWith("Written metrics/dau (updated,", result, StringComparison.Ordinal);
        Assert.Equal(["write metrics/dau.md None"], Writes(storage));
        Assert.Equal(Emitted(FmMau, "mine\n"), Text(storage, "metrics/dau.md"));
    }

    [Fact]
    public void Invalid_utf8_is_a_parse_failure_for_verification()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", InvalidUtf8());
        var writer = new BundleConceptWriter(storage);

        var outcome = writer.RecordVerifications(["metrics/dau"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Equal(VerificationTargetProblemKind.ParseFailure, writer.CheckVerificationTargets(["metrics/dau"])?.Kind);
        Assert.StartsWith("Error: concept \"metrics/dau\" could not be parsed as a valid OKF document: ", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(Writes(storage));
    }

    [Fact]
    public void Invalid_utf8_is_refused_as_invalid_content_when_appending()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", InvalidUtf8());
        var writer = new BundleConceptWriter(storage);

        var result = writer.TryAppendToConceptAtomic("metrics/dau", Fm, body => body + "appended\n");

        Assert.Equal(ConceptWriteOutcome.Refused, result.Outcome);
        Assert.Equal(ConceptWriteReason.InvalidContent, result.Reason);
        Assert.Empty(Writes(storage));
    }

    [Theory]
    [InlineData("too-large", "300-byte bound")]
    [InlineData("read-refused", "could not be inspected")]
    [InlineData("provider-bug", "InvalidOperationException")]
    public void An_existing_file_that_cannot_be_read_is_left_untouched(string kind, string diagnostic)
    {
        var bytes = kind switch
        {
            "too-large" => Encoding.UTF8.GetBytes(Doc + new string('x', 600)),
            _ => Encoding.UTF8.GetBytes(Hand),
        };
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", bytes);
        if (kind == "read-refused")
        {
            storage.FailReadsWith = new BundleAccessRefusedException(K("metrics/dau.md"), "a link");
        }
        else if (kind == "provider-bug")
        {
            storage.FailReadsWith = new InvalidOperationException(@"C:\private\bundle\metrics\dau.md");
        }

        var writer = new BundleConceptWriter(storage, options: new BundleLoadOptions { Limits = new BundleLimits { MaxObjectBytes = 300 } });
        var result = writer.WriteConcept("metrics/dau", FmMau, "mine\n");

        Assert.StartsWith("Error: ", result, StringComparison.Ordinal);
        Assert.Contains(diagnostic, result, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\private", result, StringComparison.Ordinal);
        Assert.Empty(Writes(storage));
    }

    /// <summary>A cancellation while the current file is read stops the write: nothing is written, the cancellation propagates.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancelled_read_stops_the_write(bool ifMatch)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Hand);
        using var cts = new CancellationTokenSource();
        var provider = new HookedReads(storage)
        {
            BeforeRead = _ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            },
        };
        var writer = new BundleConceptWriter(provider);
        var condition = ifMatch ? BundleWriteCondition.IfMatch(VersionOf(storage, "metrics/dau.md")) : BundleWriteCondition.None;
        storage.ClearCalls();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await writer.WriteConceptAsync("metrics/dau", FmMau, "mine\n", condition, cts.Token));

        Assert.Empty(Writes(storage));
        Assert.Equal(Hand, Text(storage, "metrics/dau.md"));
    }

    /// <summary>
    /// R30: a cancellation the provider raises on the read while the caller's token is not
    /// cancelled (a timeout of its own, say) leaves the existing file untouched, sync and async.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_cancellation_the_provider_raises_itself_on_the_read_is_a_read_failure(bool asynchronous, bool ifMatch)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Hand);
        var provider = new HookedReads(storage) { BeforeRead = _ => throw new OperationCanceledException("the provider's own timeout") };
        var writer = new BundleConceptWriter(provider);
        var condition = ifMatch ? BundleWriteCondition.IfMatch(VersionOf(storage, "metrics/dau.md")) : BundleWriteCondition.None;
        using var notCancelled = new CancellationTokenSource();
        storage.ClearCalls();

        var result = asynchronous
            ? await writer.WriteConceptAsync("metrics/dau", FmMau, "mine\n", condition, notCancelled.Token)
            : writer.WriteConcept("metrics/dau", FmMau, "mine\n", condition);

        Assert.Equal("Error: 'metrics/dau' could not be read (OperationCanceledException)", result);
        Assert.Empty(Writes(storage));
        Assert.Equal(Hand, Text(storage, "metrics/dau.md"));
    }

    /// <summary>The refusal of an append or a stamp whose read the provider cancelled on its own.</summary>
    private const string ProviderCancelledRead = "Error: concept \"metrics/dau\" could not be read: the provider cancelled the read (OperationCanceledException).";

    /// <summary>
    /// Final review (M4): an append refuses rather than overwrite, so a cancellation the provider
    /// raises on its read while the caller's token is not cancelled is the usual refusal naming the
    /// concept, nothing written, sync and async; a cancelled caller's token still propagates.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_append_whose_read_the_provider_cancels_itself_is_refused(bool asynchronous)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var provider = new HookedReads(storage) { BeforeRead = _ => throw new OperationCanceledException("the provider's own timeout") };
        var writer = new BundleConceptWriter(provider);
        using var notCancelled = new CancellationTokenSource();
        storage.ClearCalls();

        var result = asynchronous
            ? await writer.AppendToConceptAtomicAsync("metrics/dau", Fm, body => body + "\nappended\n", notCancelled.Token)
            : writer.AppendToConceptAtomic("metrics/dau", Fm, body => body + "\nappended\n");

        Assert.Equal(ProviderCancelledRead, result);
        Assert.Empty(Writes(storage));
        Assert.Equal(Doc, Text(storage, "metrics/dau.md"));
    }

    /// <summary>The other side of M4: the caller's own cancellation on an append's read still propagates.</summary>
    [Fact]
    public async Task An_append_whose_caller_cancels_on_the_read_throws()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        using var cts = new CancellationTokenSource();
        var provider = new HookedReads(storage)
        {
            BeforeRead = _ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            },
        };
        var writer = new BundleConceptWriter(provider);
        storage.ClearCalls();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await writer.AppendToConceptAtomicAsync("metrics/dau", Fm, body => body + "\nappended\n", cts.Token));

        Assert.Empty(Writes(storage));
        Assert.Equal(Doc, Text(storage, "metrics/dau.md"));
    }

    /// <summary>
    /// Final review (M4): a stamp refuses rather than overwrite, so a cancellation the provider
    /// raises on a read (the target check's, read 1, or the stamp's own, read 2) while the caller's
    /// token is not cancelled is the usual refusal naming the concept, nothing written, sync and
    /// async.
    /// </summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task A_stamp_whose_read_the_provider_cancels_itself_is_refused(bool asynchronous, int failingRead)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var provider = new HookedReads(storage)
        {
            BeforeRead = n =>
            {
                if (n == failingRead)
                {
                    throw new OperationCanceledException("the provider's own timeout");
                }
            },
        };
        var writer = new BundleConceptWriter(provider);
        using var notCancelled = new CancellationTokenSource();
        storage.ClearCalls();

        var outcome = asynchronous
            ? await writer.RecordVerificationsAsync(["metrics/dau"], "human:ada", null, notCancelled.Token)
            : writer.RecordVerifications(["metrics/dau"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Equal(ProviderCancelledRead, outcome.Message);
        Assert.Empty(outcome.Records);
        Assert.Empty(Writes(storage));
        Assert.Equal(Doc, Text(storage, "metrics/dau.md"));
    }

    /// <summary>The other side of M4: the caller's own cancellation on a stamp's read still propagates.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_stamp_whose_caller_cancels_on_the_read_throws(int failingRead)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        using var cts = new CancellationTokenSource();
        var provider = new HookedReads(storage)
        {
            BeforeRead = n =>
            {
                if (n == failingRead)
                {
                    cts.Cancel();
                    throw new OperationCanceledException(cts.Token);
                }
            },
        };
        var writer = new BundleConceptWriter(provider);
        storage.ClearCalls();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await writer.RecordVerificationsAsync(["metrics/dau"], "human:ada", null, cts.Token));

        Assert.Empty(Writes(storage));
        Assert.Equal(Doc, Text(storage, "metrics/dau.md"));
    }

    /// <summary>A read-only provider and a refused id are refused as before, before anything is read.</summary>
    [Fact]
    public void A_refused_write_reads_nothing()
    {
        var readOnly = new InMemoryBundleProvider().Add("metrics/dau.md", Hand);
        Assert.Throws<BundleReadOnlyException>(() => new BundleConceptWriter(readOnly).WriteConcept("metrics/dau", FmMau, "x\n"));
        Assert.Empty(readOnly.Calls);

        var storage = new InMemoryBundleProvider(canWrite: true).Add("index.md", Hand);
        var (writer, _) = WriterOver(storage);
        storage.ClearCalls();
        Assert.StartsWith("Error:", writer.WriteConcept("index", FmMau, "x\n"), StringComparison.Ordinal);
        Assert.Empty(storage.Calls);
    }

    [Fact]
    public void An_append_that_meets_a_change_reads_again_and_builds_on_it()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, delays) = WriterOver(storage);
        storage.BeforeNextWrite(p => p.Add("metrics/dau.md", Changed));
        var seen = new List<string?>();

        var result = writer.AppendToConceptAtomic("metrics/dau", Fm, body =>
        {
            seen.Add(body);
            return body + "\nappended\n";
        });

        Assert.StartsWith("Written metrics/dau (updated,", result, StringComparison.Ordinal);
        Assert.Equal(["body", "changed elsewhere"], seen);
        var after = OkfDocument.Parse(Text(storage, "metrics/dau.md"));
        Assert.Equal("elsewhere", after.Frontmatter.Get("owner")!.AsDisplayString());
        Assert.Equal("changed elsewhere\nappended", after.Body.TrimEnd('\n'));
        var delay = Assert.Single(delays);
        Assert.InRange(delay.TotalMilliseconds, 10, 40);
    }

    /// <summary>Each attempt edits the text that attempt read (design §6.5): what the other writer wrote stays, byte for byte.</summary>
    [Fact]
    public void A_retried_append_edits_the_text_it_read_last()
    {
        const string theirs = "---\r\n# theirs\r\ntype: 'M'\r\ntitle: T\r\ndescription: D\r\n---\r\n\r\nchanged elsewhere\r\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, _) = WriterOver(storage);
        storage.BeforeNextWrite(p => p.Add("metrics/dau.md", theirs));

        var result = writer.AppendToConceptAtomic("metrics/dau", Fm, body => body + "\nappended\n");

        Assert.StartsWith("Written metrics/dau (updated,", result, StringComparison.Ordinal);
        Assert.Equal(theirs + "appended\r\n", Text(storage, "metrics/dau.md"));
    }

    [Fact]
    public void A_creation_that_meets_a_concept_created_meanwhile_reads_it_and_builds_on_it()
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        var (writer, _) = WriterOver(storage);
        storage.BeforeNextWrite(p => p.Add("metrics/dau.md", Doc));
        var seen = new List<string?>();

        var result = writer.AppendToConceptAtomic("metrics/dau", Fm, body =>
        {
            seen.Add(body);
            return (body ?? "first") + "\nmine\n";
        });

        Assert.StartsWith("Written metrics/dau (updated,", result, StringComparison.Ordinal);
        Assert.Equal([null, "body"], seen);
        Assert.Equal(["read metrics/dau.md", "enumerate ", "write metrics/dau.md MustNotExist", "read metrics/dau.md", "write metrics/dau.md IfMatch"], storage.Calls);
    }

    [Fact]
    public void After_three_conflicting_attempts_the_append_gives_up_with_an_error_and_writes_nothing()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, delays) = WriterOver(storage);
        var calls = 0;

        var result = writer.AppendToConceptAtomic("metrics/dau", Fm, body =>
        {
            calls++;
            storage.ConflictOnNextWrite();
            return body + "\nappended\n";
        });

        Assert.Equal("Error: 'metrics/dau' kept changing while it was being written; the write was refused after 3 attempts.", result);
        Assert.Equal(3, calls);
        Assert.Equal(Doc, Text(storage, "metrics/dau.md"));
        Assert.Equal(2, delays.Count);
        Assert.InRange(delays[0].TotalMilliseconds, 10, 40);
        Assert.InRange(delays[1].TotalMilliseconds, 30, 120);
    }

    [Fact]
    public void The_retry_delays_are_random_and_grow()
    {
        var first = Enumerable.Range(0, 200).Select(_ => BundleConceptWriter.RetryDelay(1).TotalMilliseconds).ToList();
        var second = Enumerable.Range(0, 200).Select(_ => BundleConceptWriter.RetryDelay(2).TotalMilliseconds).ToList();
        Assert.All(first, d => Assert.InRange(d, 10, 40));
        Assert.All(second, d => Assert.InRange(d, 30, 120));
        Assert.True(first.Distinct().Count() > 1 && second.Distinct().Count() > 1);
        Assert.True(second.Average() > first.Average());
    }

    [Fact]
    public void A_verification_that_meets_a_change_stamps_the_new_content()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, delays) = WriterOver(storage);
        storage.BeforeNextWrite(p => p.Add("metrics/dau.md", Changed));

        var outcome = writer.RecordVerifications(["metrics/dau"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        var after = OkfDocument.Parse(Text(storage, "metrics/dau.md"));
        Assert.Equal("elsewhere", after.Frontmatter.Get("owner")!.AsDisplayString());
        Assert.Equal("human:ada", Assert.Single(after.Frontmatter.Verified).By!.Value.Raw);
        Assert.Single(delays);
    }

    [Fact]
    public void A_verification_batch_whose_second_concept_keeps_changing_reports_the_first_as_written()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("a.md", Doc).Add("b.md", Doc);
        var (writer, _) = WriterOver(storage);
        for (var nth = 2; nth <= 4; nth++)
        {
            storage.FailWrite(nth, new BundleWriteConflictException(K("b.md")));
        }

        var outcome = writer.RecordVerifications(["a", "b"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Equal("Error: 'b' kept changing while it was being written; the write was refused after 3 attempts. — already written: a", outcome.Message);
        Assert.Equal(["a"], outcome.Records.Select(r => r.ConceptId));
        Assert.Equal(Doc, Text(storage, "b.md"));
    }

    /// <summary>
    /// A conflict the write notification raises once the write is committed (external review, F6)
    /// is not a refusal of the write's own condition (B48): a caller's <c>IfMatch</c> write, through
    /// either overload, lands once and notifies once, and returns the notification's text — never
    /// "changed since it was read". Once or on every call, the same.
    /// </summary>
    [Theory]
    [InlineData(false, "yaml")]
    [InlineData(true, "yaml")]
    [InlineData(false, "frontmatter")]
    [InlineData(true, "frontmatter")]
    public void A_conflict_raised_by_the_notification_of_a_conditioned_write_is_not_its_refusal(bool always, string overload)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, delays, notifications) = WriterNotifyingWithAConflict(storage, always);
        var condition = BundleWriteCondition.IfMatch(VersionOf(storage, "metrics/dau.md"));
        storage.ClearCalls();

        var result = overload == "yaml"
            ? writer.WriteConcept("metrics/dau", Fm, "mine\n", condition)
            : writer.WriteConcept("metrics/dau", Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(Fm)), "mine\n", condition);

        Assert.Equal(NotificationConflict, result);
        Assert.Equal(["write metrics/dau.md IfMatch"], storage.Calls.Where(c => c.StartsWith("write ", StringComparison.Ordinal)));
        Assert.Equal(1, notifications());
        Assert.Empty(delays);
        Assert.EndsWith("\nmine\n", Text(storage, "metrics/dau.md"), StringComparison.Ordinal);
    }

    /// <summary>
    /// The same for a read-modify-write (F6): the reviewer's append, its notification raising a
    /// conflict once or every time, is committed once — <c>buildBody</c> ran once, the body holds
    /// one appended copy, nothing was retried, the notification ran once.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_conflict_raised_by_the_notification_of_an_append_neither_retries_nor_appends_again(bool always)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", Doc);
        var (writer, delays, notifications) = WriterNotifyingWithAConflict(storage, always);
        storage.ClearCalls();
        var builds = 0;

        var result = writer.AppendToConceptAtomic("metrics/dau", Fm, body =>
        {
            builds++;
            return body + "\nADDED\n";
        });

        Assert.Equal(NotificationConflict, result);
        Assert.Equal(1, builds);
        Assert.Equal(1, notifications());
        Assert.Empty(delays);
        Assert.Equal(["read metrics/dau.md", "write metrics/dau.md IfMatch"], storage.Calls);
        Assert.Equal(2, Text(storage, "metrics/dau.md").Split("ADDED").Length);
    }

    /// <summary>
    /// And for a verification batch (F6): a notification raising a conflict, once or every time,
    /// prepares and writes nothing again — one write and one notification per concept, both
    /// concepts recorded, stamped once, and the message says the notification failed.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_conflict_raised_by_the_notification_of_a_verification_writes_nothing_again(bool always)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("a.md", Doc).Add("b.md", Doc);
        var (writer, delays, notifications) = WriterNotifyingWithAConflict(storage, always);
        storage.ClearCalls();

        var outcome = writer.RecordVerifications(["a", "b"], "human:ada", "2026-10-19T00:00:00Z");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Equal("Recorded 2 verification(s) by human:ada at 2026-10-19T00:00:00Z; the write notification failed: 'elsewhere.md' changed since it was read; the write was refused", outcome.Message);
        Assert.Equal(["a", "b"], outcome.Records.Select(r => r.ConceptId));
        Assert.Equal(2, notifications());
        Assert.Empty(delays);
        Assert.Equal(["write a.md IfMatch", "write b.md IfMatch"], storage.Calls.Where(c => c.StartsWith("write ", StringComparison.Ordinal)));
        Assert.All(["a.md", "b.md"], key => Assert.Single(OkfDocument.Parse(Text(storage, key)).Frontmatter.Verified));
    }

    /// <summary>
    /// A notification that fails does not hide a real conflict of the next concept (F6): the first
    /// concept is written and notified once, the second meets a conflict on every attempt and is
    /// reported as that concept's conflict, after its three attempts.
    /// </summary>
    [Fact]
    public void A_failing_notification_leaves_the_real_conflict_of_the_next_concept_reported_as_such()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("a.md", Doc).Add("b.md", Doc);
        var (writer, delays, notifications) = WriterNotifyingWithAConflict(storage, always: true);
        for (var nth = 2; nth <= 4; nth++)
        {
            storage.FailWrite(nth, new BundleWriteConflictException(K("b.md")));
        }

        var outcome = writer.RecordVerifications(["a", "b"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Equal("Error: 'b' kept changing while it was being written; the write was refused after 3 attempts. — already written: a", outcome.Message);
        Assert.Equal(["a"], outcome.Records.Select(r => r.ConceptId));
        Assert.Equal(1, notifications());
        Assert.Equal(2, delays.Count);
        Assert.Single(OkfDocument.Parse(Text(storage, "a.md")).Frontmatter.Verified);
        Assert.Equal(Doc, Text(storage, "b.md"));
    }

    /// <summary>
    /// Two writers append to one concept through two provider instances whose ids differ, so the
    /// writers do not share a lock: only the provider's conditional commit stands between them.
    /// Each round both read the same version before either writes (a barrier in <c>buildBody</c>'s
    /// first call), so exactly one meets a conflict, reads again and retries — fifty rounds, and
    /// no append is ever lost.
    /// </summary>
    [Fact]
    public void Two_writers_without_a_shared_lock_lose_no_append_over_fifty_rounds()
    {
        using var tmp = new TempDir();
        var writers = new[] { "alias-1", "alias-2" }
            .Select(id => new BundleConceptWriter(new IdAlias(new FileSystemBundleProvider(tmp.Path), id)) { Sleep = _ => { } })
            .ToArray();
        Assert.NotSame(writers[0].CurrentLockObjectForTest(), writers[1].CurrentLockObjectForTest());

        for (var round = 0; round < 50; round++)
        {
            using var bothRead = new Barrier(2);
            var builds = new int[2];
            var results = new string?[2];
            var threads = Enumerable.Range(0, 2).Select(i => new Thread(() =>
            {
                results[i] = writers[i].AppendToConceptAtomic("notes/shared", Fm, body =>
                {
                    if (++builds[i] == 1)
                    {
                        bothRead.SignalAndWait(TimeSpan.FromSeconds(10));
                    }

                    return (body ?? string.Empty) + $"[{round}.{i}]";
                });
            })).ToArray();
            foreach (var t in threads)
            {
                t.Start();
            }

            foreach (var t in threads)
            {
                Assert.True(t.Join(TimeSpan.FromSeconds(30)), "a writer did not finish");
            }

            Assert.All(results, r => Assert.StartsWith("Written notes/shared", r, StringComparison.Ordinal));
            Assert.Equal(3, builds.Sum()); // one writer built once, the other twice
            var body = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "notes", "shared.md"))).Body;
            Assert.Contains($"[{round}.0]", body, StringComparison.Ordinal);
            Assert.Contains($"[{round}.1]", body, StringComparison.Ordinal);
        }

        Assert.Empty(new FileSystemBundleProvider(tmp.Path).ListOrphanedTemporaries(BundleLimits.Default));
    }

    /// <summary>A provider seen under another <see cref="IBundleProvider.Id"/>: same storage, another writer lock (B11).</summary>
    private sealed class IdAlias(IBundleProvider inner, string id) : SyncTestProvider
    {
        public override string Id => id;

        public override string Location => inner.Location;

        public override BundleProviderCapabilities Capabilities => inner.Capabilities;

        public override BundleKeyConstraints NativeConstraints => inner.NativeConstraints;

        protected override BundleVersion GetVersionSync(BundleLimits limits) => inner.GetVersion(limits);

        protected override IEnumerable<BundleListing> EnumerateSync(BundleKey? prefix, BundleLimits limits) => inner.Enumerate(prefix, limits);

        protected override BundleObject ReadSync(BundleKey key, BundleObjectVersion? expected) => inner.Read(key, expected);

        protected override bool ExistsSync(BundleKey key) => inner.Exists(key);

        protected override BundleObjectVersion WriteSync(BundleKey key, ReadOnlyMemory<byte> content, BundleWriteCondition condition) => inner.Write(key, content, condition);

        protected override void DeleteSync(BundleKey key, BundleWriteCondition condition) => inner.Delete(key, condition);
    }

    /// <summary>
    /// The same storage, with a hook before and after each read (numbered from 1): a read that
    /// fails, or another writer landing right after a read.
    /// </summary>
    private sealed class HookedReads(InMemoryBundleProvider inner) : SyncTestProvider
    {
        public Action<int>? BeforeRead { get; init; }

        public Action? BeforeExists { get; init; }

        public Action<int>? AfterRead { get; init; }

        public int Reads { get; private set; }

        public override string Id => inner.Id;

        public override string Location => inner.Location;

        public override BundleProviderCapabilities Capabilities => inner.Capabilities;

        public override BundleKeyConstraints NativeConstraints => inner.NativeConstraints;

        protected override BundleVersion GetVersionSync(BundleLimits limits) => inner.GetVersion(limits);

        protected override IEnumerable<BundleListing> EnumerateSync(BundleKey? prefix, BundleLimits limits) => inner.Enumerate(prefix, limits);

        protected override BundleObject ReadSync(BundleKey key, BundleObjectVersion? expected)
        {
            var n = ++Reads;
            BeforeRead?.Invoke(n);
            var read = inner.Read(key, expected);
            AfterRead?.Invoke(n);
            return read;
        }

        protected override bool ExistsSync(BundleKey key)
        {
            BeforeExists?.Invoke();
            return inner.Exists(key);
        }

        protected override BundleObjectVersion WriteSync(BundleKey key, ReadOnlyMemory<byte> content, BundleWriteCondition condition) => inner.Write(key, content, condition);

        protected override void DeleteSync(BundleKey key, BundleWriteCondition condition) => inner.Delete(key, condition);
    }
}
