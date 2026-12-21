// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Reflection;
using System.Runtime.CompilerServices;
using OKF4net.Providers;

namespace OkfProducer.Tests;

/// <summary>
/// Keeps the library's per-user commit lock files (#178) out of the real <c>LocalApplicationData</c> while the
/// producer tests write bundles through the filesystem provider. The library's override is internal and
/// <c>OKF4net</c> grants no friend assembly to this project, so it is set by reflection, for the test process only.
/// </summary>
internal static class CommitLockTestCache
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        var property = typeof(FileSystemBundleProvider).GetProperty(
            "DefaultCommitLockCacheForTest", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("The library's test override of the commit lock directory was not found.");
        var cache = Directory.CreateTempSubdirectory("okfgen-test-locks-").FullName;
        property.SetValue(null, cache);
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
