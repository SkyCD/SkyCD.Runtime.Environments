using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Execution;

namespace SkyCD.Runtime.Environments.Discovery;

internal static class RuntimeExecutableSearch
{
    internal static async IAsyncEnumerable<string> FindAsync(string name, string[] directories, bool useStandardLocations,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var windows = OperatingSystem.IsWindows();
        var comparer = windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var executable = windows ? name + ".exe" : name;
        var searchPath = string.Join(Path.PathSeparator, directories);
        var located = windows
            ? await LocateAsync(Path.Combine(Environment.SystemDirectory, "where.exe"), [executable], searchPath, cancellationToken)
            : await LocateAsync("/bin/sh", ["-c", "command -v \"$1\"", "runtime-environment", name], searchPath, cancellationToken);
        foreach (var path in (located ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            // Windows where also searches the working directory. Only accept its PATH results.
            if (windows && !directories.Contains(Path.GetDirectoryName(path), comparer)) continue;
            if (IsCandidate(path) && seen.Add(path)) yield return path;
        }

        foreach (var directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, executable);
            if (IsCandidate(path) && seen.Add(path)) yield return path;
        }

        if (useStandardLocations && OperatingSystem.IsLinux())
        {
            var output = await LocateAsync("/usr/bin/whereis", ["-b", name], searchPath, cancellationToken);
            var separator = output?.IndexOf(':') ?? -1;
            if (output is not null && separator >= 0)
            {
                foreach (var path in output[(separator + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (IsCandidate(path) && seen.Add(path)) yield return path;
                }
            }
        }

        if (!useStandardLocations) yield break;
        foreach (var directory in StandardDirectories(name))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, executable);
            if (IsCandidate(path) && seen.Add(path)) yield return path;
        }
    }

    internal static IEnumerable<string> FindVersionedPython(string[] directories, bool useStandardLocations)
    {
        if (OperatingSystem.IsWindows()) yield break;
        var search = useStandardLocations ? directories.Concat(StandardDirectories("python3")) : directories;
        foreach (var directory in search.Distinct(StringComparer.Ordinal))
        {
            string[] candidates;
            try { candidates = Directory.GetFiles(directory, "python3.*"); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var path in candidates.OrderBy(static candidate => candidate, StringComparer.Ordinal))
            {
                if (Version.TryParse(Path.GetFileName(path).AsSpan("python".Length), out _) && IsCandidate(path))
                    yield return path;
            }
        }
    }

    private static bool IsCandidate(string path) => Path.IsPathFullyQualified(path) && File.Exists(path) &&
        (!OperatingSystem.IsWindows() ||
         Path.GetFileName(Path.GetDirectoryName(path))?.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase) != true);

    private static IEnumerable<string> StandardDirectories(string name)
    {
        if (!OperatingSystem.IsWindows()) return OperatingSystem.IsMacOS()
            ? ["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin", "/opt/local/bin"]
            : ["/usr/local/bin", "/usr/bin", "/bin"];

        if (name == "node")
        {
            return new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
                .Select(Environment.GetFolderPath).Where(Path.IsPathFullyQualified)
                .Select(path => Path.Combine(path, "nodejs"));
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local)) return [];
        if (name == "uv") return [Path.Combine(local, "Programs", "uv")];
        var python = Path.Combine(local, "Programs", "Python");
        try { return Directory.Exists(python) ? Directory.GetDirectories(python, "Python3*") : []; }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static async Task<string?> LocateAsync(string command, string[] arguments, string searchPath,
        CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(command) || !File.Exists(command)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            return await RuntimeProcess.RunAsync(command, arguments, timeout.Token, searchPath: searchPath);
        }
        catch (Win32Exception) { return null; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
    }

    internal static bool IsNativeExecutable(string path)
    {
        try
        {
            var candidate = new FileInfo(path);
            if (candidate.Length < 4) return false;
            using var file = candidate.OpenRead();
            Span<byte> header = stackalloc byte[4];
            if (file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length) return false;

            if (OperatingSystem.IsWindows())
            {
                file.Position = 0;
                using var pe = new System.Reflection.PortableExecutable.PEReader(file);
                return pe.PEHeaders.PEHeader is not null && !pe.PEHeaders.IsDll &&
                    pe.PEHeaders.CorHeader is null;
            }

            return OperatingSystem.IsMacOS()
                ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header) is
                    0xFEEDFACE or 0xCEFAEDFE or 0xFEEDFACF or 0xCFFAEDFE or 0xCAFEBABE or 0xBEBAFECA or 0xCAFEBABF or 0xBFBAFECA
                : header.SequenceEqual("\u007fELF"u8);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (BadImageFormatException) { return false; }
    }
}
