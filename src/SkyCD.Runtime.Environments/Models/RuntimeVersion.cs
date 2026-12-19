using System;

namespace SkyCD.Runtime.Environments.Models;

internal static class RuntimeVersion
{
    public static bool MeetsMinimum(Version version, Version? minimum) =>
        minimum is null || Normalize(version) >= Normalize(minimum);

    // A major/minor request is equivalent to that release with a zero patch.
    private static Version Normalize(Version version) => version.Build < 0
        ? new Version(version.Major, version.Minor, 0)
        : version;
}
