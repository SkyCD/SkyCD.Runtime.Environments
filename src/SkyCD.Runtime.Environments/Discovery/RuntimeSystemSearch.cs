using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SkyCD.Runtime.Environments.Discovery;

internal sealed class RuntimeSystemSearch
{
    private readonly Func<IEnumerable<string>> directories;
    private readonly bool useStandardLocations;

    public RuntimeSystemSearch(Func<IEnumerable<string>>? directories = null, Func<string, bool>? isNativeExecutable = null)
    {
        useStandardLocations = directories is null;
        this.directories = directories ?? (() =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        IsNativeExecutable = isNativeExecutable ?? RuntimeExecutableSearch.IsNativeExecutable;
    }

    public Func<string, bool> IsNativeExecutable { get; }

    public string[] Directories => directories().Where(Path.IsPathFullyQualified)
        .Distinct(PathComparer).ToArray();

    public bool UseStandardLocations => useStandardLocations;

    public IAsyncEnumerable<string> FindAsync(string name, string[] searchDirectories,
        IEnumerable<string> windowsDirectories, CancellationToken cancellationToken) =>
        RuntimeExecutableSearch.FindAsync(name, searchDirectories, useStandardLocations, windowsDirectories, cancellationToken);

    public static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string ResolveDirectory(string path)
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        return directory.ResolveLinkTarget(true) is { } target
            ? Path.Combine(target.FullName, Path.GetFileName(path))
            : path;
    }

    public static string ResolveIdentity(string path)
    {
        try
        {
            var resolved = ResolveDirectory(path);
            return File.ResolveLinkTarget(resolved, true)?.FullName ?? resolved;
        }
        catch (IOException) { return path; }
        catch (UnauthorizedAccessException) { return path; }
    }
}
