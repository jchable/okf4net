// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

/// <summary>OKF v0.3 §3.2 rule 4, on slash-separated names below the bundle root.</summary>
internal static class BundleNames
{
    internal static bool HasDotSegment(string name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] == '.' && (i == 0 || name[i - 1] == '/'))
            {
                return true;
            }
        }

        return false;
    }
}
