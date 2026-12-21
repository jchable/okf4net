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

        for (var attempt = 1; ; attempt++)
        {
            using var snapshot = await provider.ReadAsync(key, expected: null, CancellationToken.None);
            using var reader = new StreamReader(snapshot.Content);
            var content = Encoding.UTF8.GetBytes(reader.ReadToEnd() + args[1] + "\n");
            try
            {
                await provider.WriteAsync(key, content, BundleWriteCondition.IfMatch(snapshot.Version), CancellationToken.None);
                Console.WriteLine("committed");
                return;
            }
            catch (BundleWriteConflictException e) when (e.Reason == BundleWriteConflictReason.ConditionFailed && attempt < 3)
            {
                // Retry the read-modify-write with the new version.
            }
        }
    }
}
