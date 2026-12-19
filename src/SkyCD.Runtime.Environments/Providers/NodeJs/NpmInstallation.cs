using System;
using System.IO;
using System.Text.Json;

namespace SkyCD.Runtime.Environments.Providers.NodeJs;

internal static class NpmInstallation
{
    internal static string? FindCli(string nodeDirectory)
    {
        var cli = OperatingSystem.IsWindows()
            ? Path.Combine(nodeDirectory, "node_modules", "npm", "bin", "npm-cli.js")
            : Path.Combine(nodeDirectory, "npm");
        try
        {
            if (!File.Exists(cli)) return null;
            cli = File.ResolveLinkTarget(cli, returnFinalTarget: true)?.FullName ?? cli;
            return ReadVersion(cli) is not null ? cli : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static Version? ReadVersion(string cli)
    {
        if (!string.Equals(Path.GetFileName(cli), "npm-cli.js", StringComparison.Ordinal) ||
            Path.GetDirectoryName(cli) is not { } bin || Path.GetFileName(bin) != "bin" ||
            Path.GetDirectoryName(bin) is not { } package || Path.GetFileName(package) != "npm")
            return null;

        var manifest = new FileInfo(Path.Combine(package, "package.json"));
        try
        {
            if (!manifest.Exists || manifest.Length > 64 * 1024) return null;
            using var input = manifest.OpenRead();
            using var document = JsonDocument.Parse(input);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
                name.GetString() == "npm" && root.TryGetProperty("version", out var version) &&
                version.ValueKind == JsonValueKind.String && Version.TryParse(version.GetString(), out var parsed)
                    ? parsed : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
    }
}
