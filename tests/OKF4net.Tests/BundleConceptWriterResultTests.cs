// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests;

public class BundleConceptWriterResultTests
{
    private const string Id = "metrics/dau";
    private const string Yaml = "type: Metric\ntitle: DAU\ndescription: Daily active users.\n";
    private const string Body = "body\n";
    private const string IndexReminder = "Remember to run okf_regenerate_indexes.";
    private static readonly BundleKey Key = BundleKey.Parse(Id + ".md");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Writes_report_creation_and_update_with_the_provider_version_and_byte_count(bool asynchronous)
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        var writer = new BundleConceptWriter(storage);
        var frontmatter = Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(Yaml));

        var created = asynchronous
            ? await writer.TryWriteConceptAsync(Id, Yaml, Body)
            : writer.TryWriteConcept(Id, Yaml, Body);
        AssertCommitted(storage, Key, created, ConceptWriteOutcome.Created);

        var updated = asynchronous
            ? await writer.TryWriteConceptAsync(Id, frontmatter, "new café body\n", BundleWriteCondition.IfMatch(created.Version!.Value))
            : writer.TryWriteConcept(Id, frontmatter, "new café body\n", BundleWriteCondition.IfMatch(created.Version!.Value));
        AssertCommitted(storage, Key, updated, ConceptWriteOutcome.Written);
        Assert.NotEqual(created.Version, updated.Version);

        var oldWriter = new BundleConceptWriter(new InMemoryBundleProvider(canWrite: true));
        Assert.Equal($"Written {Id} (new, {created.ByteCount} bytes). {IndexReminder}", oldWriter.WriteConcept(Id, Yaml, Body));
        Assert.Equal($"Written {Id} (updated, {updated.ByteCount} bytes). {IndexReminder}", oldWriter.WriteConcept(Id, frontmatter, "new café body\n"));
    }

    [Fact]
    public void Refused_input_has_a_reason_without_echoing_a_host_path()
    {
        var writer = new BundleConceptWriter(new InMemoryBundleProvider(canWrite: true));
        const string HostPath = "/.private/host/secret.md";

        var result = writer.TryWriteConcept(HostPath, Yaml, Body);

        AssertRejected(result, ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidTarget, null);
        Assert.DoesNotContain(HostPath, result.Message);
        Assert.Equal($"Error: invalid concept id \"{HostPath}\". Concept ids are '/'-separated bundle key segments without leading dots or line-unsafe characters.",
            writer.WriteConcept(HostPath, Yaml, Body));
    }

    [Fact]
    public async Task A_condition_conflict_reports_the_target_without_a_commit()
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        var writer = new BundleConceptWriter(storage);
        Assert.StartsWith("Written", writer.WriteConcept(Id, Yaml, Body));

        var result = await writer.TryWriteConceptAsync(Id, Yaml, "other body", BundleWriteCondition.MustNotExist);

        AssertRejected(result, ConceptWriteOutcome.Conflict, ConceptWriteReason.ConditionFailed, Key);
        Assert.Equal($"Error: '{Id}' already exists; the write was refused. Read it before writing it.",
            await writer.WriteConceptAsync(Id, Yaml, "other body", BundleWriteCondition.MustNotExist));
    }

    [Fact]
    public async Task A_conditional_creation_reports_created_when_the_observed_file_disappears()
    {
        var key = BundleKey.Parse("race.md");
        var storage = new InMemoryBundleProvider(canWrite: true).Add("race.md", "old content");
        var writer = new BundleConceptWriter(new DeletesOnFirstProbe(storage, key));

        var result = await writer.TryWriteConceptAsync("race", Yaml, Body, BundleWriteCondition.MustNotExist);

        AssertCommitted(storage, key, result, ConceptWriteOutcome.Created);

        var legacyWriter = new BundleConceptWriter(new DeletesOnFirstProbe(storage, key));
        Assert.Equal($"Written race (updated, {result.ByteCount} bytes). {IndexReminder}",
            await legacyWriter.WriteConceptAsync("race", Yaml, Body, BundleWriteCondition.MustNotExist));
    }

    private sealed class DeletesOnFirstProbe(InMemoryBundleProvider inner, BundleKey target) : SyncTestProvider
    {
        private bool _deleted;

        public override string Id => inner.Id;
        public override string Location => inner.Location;
        public override BundleProviderCapabilities Capabilities => inner.Capabilities;
        public override BundleKeyConstraints NativeConstraints => inner.NativeConstraints;

        protected override BundleVersion GetVersionSync(BundleLimits limits) => inner.GetVersion(limits);
        protected override IEnumerable<BundleListing> EnumerateSync(BundleKey? prefix, BundleLimits limits) => inner.Enumerate(prefix, limits);
        protected override BundleObject ReadSync(BundleKey key, BundleObjectVersion? expected) => inner.Read(key, expected);
        protected override BundleObjectVersion WriteSync(BundleKey key, ReadOnlyMemory<byte> content, BundleWriteCondition condition) =>
            inner.Write(key, content, condition);
        protected override void DeleteSync(BundleKey key, BundleWriteCondition condition) => inner.Delete(key, condition);

        protected override bool ExistsSync(BundleKey key)
        {
            var exists = inner.Exists(key);
            if (!_deleted && exists && key.Equals(target))
            {
                inner.Delete(key, BundleWriteCondition.None);
                _deleted = true;
            }

            return exists;
        }
    }

    [Fact]
    public void An_io_failure_reports_a_path_free_error_in_both_result_forms()
    {
        const string Detail = "Cannot write /private/host/secret.md";
        var storage = new InMemoryBundleProvider(canWrite: true)
            .FailWrite(1, new IOException(Detail)).FailWrite(2, new IOException(Detail));
        var writer = new BundleConceptWriter(storage);

        var result = writer.TryWriteConcept(Id, Yaml, Body);

        AssertRejected(result, ConceptWriteOutcome.Failed, ConceptWriteReason.StorageFailure, Key);
        Assert.DoesNotContain(Detail, result.Message);
        Assert.DoesNotContain(Detail, result.ToString());
        Assert.Equal($"Error: '{Id}' could not be written (IOException)", writer.WriteConcept(Id, Yaml, Body));
    }

    [Fact]
    public void An_unknown_commit_is_distinguishable_from_a_confirmed_storage_failure()
    {
        var exception = new BundleWriteOutcomeUnknownException(Key, new IOException("Cannot inspect /private/host/secret.md"));
        var storage = new InMemoryBundleProvider(canWrite: true).FailWrite(1, exception).FailWrite(2, exception);
        var writer = new BundleConceptWriter(storage);

        var result = writer.TryWriteConcept(Id, Yaml, Body);

        AssertRejected(result, ConceptWriteOutcome.Failed, ConceptWriteReason.OutcomeUnknown, Key);
        Assert.DoesNotContain("/private/host/secret.md", result.Message);
        Assert.Equal($"Error: {exception.Message}", writer.WriteConcept(Id, Yaml, Body));
    }

    [Fact]
    public async Task Programming_errors_and_caller_cancellation_still_propagate()
    {
        var readOnly = new BundleConceptWriter(new InMemoryBundleProvider());
        Assert.Throws<BundleReadOnlyException>(() => readOnly.TryWriteConcept(Id, Yaml, Body));

        var storage = new InMemoryBundleProvider(canWrite: true);
        var writer = new BundleConceptWriter(storage);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await writer.TryAppendLogAsync("Update", "Entry.", ct: new CancellationToken(canceled: true)));
        Assert.DoesNotContain(storage.Calls, call => call.StartsWith("write ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_failed_notification_preserves_the_committed_version_in_the_typed_result()
    {
        const string Detail = "Could not notify /private/host/secret.md";
        var storage = new InMemoryBundleProvider(canWrite: true);
        var writer = new BundleConceptWriter(storage, () => throw new IOException(Detail));

        var result = writer.TryWriteConcept(Id, Yaml, Body);

        AssertCommitted(storage, Key, result, ConceptWriteOutcome.Created, ConceptWriteReason.NotificationFailed);
        Assert.DoesNotContain(Detail, result.Message);
        Assert.Equal($"Error: {Detail}", writer.WriteConcept(Id, Yaml, Body));
    }

    [Fact]
    public async Task Atomic_append_and_log_append_return_commit_metadata_and_keep_their_legacy_text()
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        var writer = new BundleConceptWriter(storage);
        var appended = writer.TryAppendToConceptAtomic(Id, Yaml, old => (old ?? "") + Body);
        AssertCommitted(storage, Key, appended, ConceptWriteOutcome.Created);
        var updated = await writer.TryAppendToConceptAtomicAsync(Id, Yaml, old => old + Body);
        AssertCommitted(storage, Key, updated, ConceptWriteOutcome.Written);

        var logKey = BundleKey.Parse("log.md");
        var date = new DateOnly(2026, 12, 18);
        var newLog = writer.TryAppendLog("Update", "First entry.", date);
        AssertCommitted(storage, logKey, newLog, ConceptWriteOutcome.Created);
        var updatedLog = await writer.TryAppendLogAsync("Update", "Second entry.", date);
        AssertCommitted(storage, logKey, updatedLog, ConceptWriteOutcome.Written);

        var oldWriter = new BundleConceptWriter(new InMemoryBundleProvider(canWrite: true));
        Assert.Equal($"Written {Id} (new, {appended.ByteCount} bytes). {IndexReminder}",
            oldWriter.AppendToConceptAtomic(Id, Yaml, _ => Body));
        Assert.Equal("Appended a 'Update' entry under 2026-12-18 in log.md.",
            await oldWriter.AppendLogAsync("Update", "First entry.", date));
    }

    private static void AssertCommitted(InMemoryBundleProvider storage, BundleKey key, ConceptWriteResult result,
        ConceptWriteOutcome outcome, ConceptWriteReason reason = ConceptWriteReason.None)
    {
        using var stored = storage.Read(key);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(key, result.Key);
        Assert.Equal(stored.Version, result.Version);
        Assert.Equal(stored.Content.Length, result.ByteCount);
        Assert.Equal(outcome == ConceptWriteOutcome.Created, result.IsNew);
        Assert.Equal(reason, result.Reason);
    }

    private static void AssertRejected(ConceptWriteResult result, ConceptWriteOutcome outcome, ConceptWriteReason reason, BundleKey? key)
    {
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(key, result.Key);
        Assert.Null(result.Version);
        Assert.Equal(0, result.ByteCount);
        Assert.False(result.IsNew);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }
}
