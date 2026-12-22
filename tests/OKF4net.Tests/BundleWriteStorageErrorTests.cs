// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Agents;
using OKF4net.Providers;
using OKF4net.Tests.Providers;

namespace OKF4net.Tests;

/// <summary>Storage errors exposed by the writer and its model-facing tools disclose only bundle names and exception types.</summary>
public class BundleWriteStorageErrorTests
{
    private const string Fm = "type: Metric\ntitle: DAU\ndescription: Daily active users.\n";
    private const string HostPath = @"C:\private\bundle\.okf-write-test.tmp";
    private const string Concept = "metrics/dau";

    private static InMemoryBundleProvider Storage() =>
        new InMemoryBundleProvider(canWrite: true).Add("metrics/dau.md", "---\n" + Fm + "---\n\nbody\n");

    [Theory]
    [InlineData("write", "'metrics/dau'")]
    [InlineData("append", "'metrics/dau'")]
    [InlineData("log", "log.md")]
    [InlineData("verify", "'metrics/dau'")]
    public async Task Writer_commit_failures_name_the_target_and_type(string operation, string subject)
    {
        var writer = new BundleConceptWriter(Storage().FailWrite(1, new UnauthorizedAccessException(HostPath)));
        var result = operation switch
        {
            "write" => await writer.WriteConceptAsync(Concept, Fm, "updated\n"),
            "append" => await writer.AppendToConceptAtomicAsync(Concept, Fm, body => body + "updated\n"),
            "log" => await writer.AppendLogAsync("Update", "updated"),
            "verify" => (await writer.RecordVerificationsAsync([Concept], "human:ada")).Message,
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };

        Assert.Equal($"Error: {subject} could not be written (UnauthorizedAccessException)", result);
    }

    [Theory]
    [InlineData("write")]
    [InlineData("log")]
    [InlineData("verify")]
    [InlineData("index")]
    public async Task Model_facing_write_tools_do_not_expose_host_paths(string operation)
    {
        var tools = new OkfBundleTools(new BundleHandle(Storage().FailWrite(1, new IOException(HostPath))));
        await tools.ReadConceptTool(Concept);

        var result = operation switch
        {
            "write" => await tools.WriteConceptTool(Concept, Fm, "updated\n"),
            "log" => await tools.AppendLogTool("Update", "updated"),
            "verify" => await tools.VerifyAsync(Concept, "human:ada"),
            "index" => await tools.RegenerateIndexesTool(),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };

        Assert.Contains("Error: ", result, StringComparison.Ordinal);
        Assert.Contains("could not be written (IOException)", result, StringComparison.Ordinal);
        Assert.DoesNotContain(HostPath, result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("log", "Error: 'log.md' could not be read (IOException)")]
    [InlineData("verify", "Error: concept \"metrics/dau\" could not be read (IOException)")]
    public async Task Writer_read_failures_name_the_target_and_type(string operation, string expected)
    {
        var storage = Storage();
        storage.FailReadsWith = new IOException(HostPath);
        var writer = new BundleConceptWriter(storage);

        var result = operation == "log"
            ? await writer.AppendLogAsync("Update", "updated")
            : (await writer.RecordVerificationsAsync([Concept], "human:ada")).Message;

        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task A_library_provider_failure_keeps_its_message()
    {
        var failure = new BundleWriteNotCommittedException(BundleKey.Parse("log.md"), new IOException(HostPath));
        var writer = new BundleConceptWriter(Storage().FailWrite(1, failure));

        Assert.Equal($"Error: {failure.Message}", await writer.AppendLogAsync("Update", "updated"));
    }

    [Fact]
    public async Task A_notification_failure_keeps_its_message()
    {
        var writer = new BundleConceptWriter(Storage(), onWriteCommitted: () => throw new IOException("notification failed"));

        Assert.Equal("Error: notification failed", await writer.AppendLogAsync("Update", "updated"));
    }
}
