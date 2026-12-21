// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Runtime.CompilerServices;
using OKF4net.Providers;

namespace OKF4net.TestSupport;

internal static class CommitLockTestCache
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        var cache = Directory.CreateTempSubdirectory("okf4net-test-locks-").FullName;
        FileSystemBundleProvider.DefaultCommitLockCacheForTest = cache;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(cache, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Cleanup is best effort during process exit.
            }
        };
    }
}
