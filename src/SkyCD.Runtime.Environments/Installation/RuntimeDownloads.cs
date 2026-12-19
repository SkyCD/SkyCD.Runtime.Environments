using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SkyCD.Runtime.Environments.Installation;

internal sealed class RuntimeDownloads(HttpClient http)
{
    internal async Task ExtractAsync(string url, string? digest, string directory, bool zip,
        CancellationToken cancellationToken)
    {
        if (digest is not { Length: 64 } || !digest.All(Uri.IsHexDigit))
            throw new InvalidDataException("The runtime archive has no valid SHA-256 checksum.");

        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var archive = Path.Combine(directory, "download");
        await using var file = new FileStream(archive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            bufferSize: 64 * 1024, FileOptions.Asynchronous);
        await response.Content.CopyToAsync(file, cancellationToken);
        file.Position = 0;
        var checksum = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
        if (!string.Equals(checksum, digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The runtime archive checksum does not match.");
        file.Position = 0;

        if (zip)
            await ZipFile.ExtractToDirectoryAsync(file, directory, cancellationToken);
        else
        {
            await using var decompressed = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
            await TarFile.ExtractToDirectoryAsync(decompressed, directory, overwriteFiles: false, cancellationToken);
        }

        await file.DisposeAsync();
        File.Delete(archive);
    }
}
