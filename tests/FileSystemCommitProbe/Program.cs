// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Providers;

namespace FileSystemCommitProbe;

internal static class Program
{
    private static async Task Main(string[] args)
    {
        var provider = new FileSystemBundleProvider(args[0])
        {
            CommitLockCacheForTest = args[2],
            CommitLockContendedForTest = () => Console.WriteLine("contended"),
        };
        var key = BundleKey.Parse("concept.md");
        provider.BeforeCommitForTest = (_, _) =>
        {
            Console.WriteLine("checked");
            if (Console.ReadLine() != "commit")
            {
                throw new InvalidOperationException("The test did not release the commit.");
            }
        };

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var conflicts = 0;
        while (true)
        {
            using var snapshot = await provider.ReadAsync(key, expected: null, deadline.Token);
            using var reader = new StreamReader(snapshot.Content);
            var content = Encoding.UTF8.GetBytes(reader.ReadToEnd() + args[1] + "\n");
            try
            {
                await provider.WriteAsync(key, content, BundleWriteCondition.IfMatch(snapshot.Version), deadline.Token);
                Console.WriteLine("committed");
                return;
            }
            catch (BundleWriteConflictException e) when (e.Reason == BundleWriteConflictReason.ConditionFailed)
            {
                if (++conflicts == 3)
                {
                    throw;
                }
            }
            catch (BundleWriteNotCommittedException e) when (e.InnerException is TimeoutException && !deadline.IsCancellationRequested)
            {
                // A slow test runner can hold the first process past a single lock wait.
            }
        }
    }
}
