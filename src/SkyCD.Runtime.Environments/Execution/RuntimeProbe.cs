using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SkyCD.Runtime.Environments.Execution;

internal static class RuntimeProbe
{
    public static async Task<Version?> VersionAsync(string path, string[] arguments, string prefix,
        IReadOnlyDictionary<string, string?> environment, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var output = await RuntimeProcess.RunAsync(path, arguments, timeout.Token, environment);
            return output?.StartsWith(prefix, StringComparison.Ordinal) == true &&
                Version.TryParse(output[prefix.Length..].Split(' ', 2)[0], out var version) ? version : null;
        }
        catch (Win32Exception) { return null; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
    }

    public static Dictionary<string, string?> EnvironmentFor(string executable)
    {
        var directory = Path.GetDirectoryName(executable)!;
        var searchPath = Environment.GetEnvironmentVariable("PATH");
        return new Dictionary<string, string?>
        {
            ["PATH"] = string.IsNullOrEmpty(searchPath) ? directory : directory + Path.PathSeparator + searchPath
        };
    }
}
