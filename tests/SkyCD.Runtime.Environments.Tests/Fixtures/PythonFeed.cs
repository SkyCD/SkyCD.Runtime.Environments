using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SkyCD.Runtime.Environments.Tests.Fixtures;

internal sealed class PythonFeed : HttpMessageHandler
{
    private static readonly string Target = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
        ? "aarch64-unknown-linux-musl" : "x86_64-unknown-linux-musl";
    private static readonly byte[] Archive = CreateArchive();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpContent content = request.RequestUri!.AbsolutePath.EndsWith("/latest", StringComparison.Ordinal)
            ? new StringContent($$"""{"tag_name":"0.13.0","assets":[{"name":"uv-{{Target}}.tar.gz","digest":"sha256:{{Convert.ToHexString(SHA256.HashData(Archive))}}"}]}""")
            : new ByteArrayContent(Archive);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    private static byte[] CreateArchive()
    {
        const string script = """
            #!/bin/sh
            if [ "$1" = "--version" ]; then
              echo 'uv 0.13.0'
              exit 0
            fi
            if [ "$1" != "--no-config" ] || [ "$2" != "python" ] || [ -z "$UV_PYTHON_INSTALL_DIR" ] || [ "$UV_PYTHON_DOWNLOADS" != "automatic" ]; then
              exit 1
            fi
            if [ "$3" = "install" ]; then
              mkdir -p "$UV_PYTHON_INSTALL_DIR/bin"
              printf '#!/bin/sh\necho python:3.14.0\n' > "$UV_PYTHON_INSTALL_DIR/bin/python"
              chmod +x "$UV_PYTHON_INSTALL_DIR/bin/python"
            elif [ "$3" = "find" ]; then
              echo "$UV_PYTHON_INSTALL_DIR/bin/python"
            else
              exit 1
            fi
            """;
        using var output = new MemoryStream();
        using (var compression = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
        using (var tar = new TarWriter(compression))
        using (var uv = new MemoryStream(Encoding.UTF8.GetBytes(script + "\n")))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"uv-{Target}/uv")
            {
                DataStream = uv,
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            });
        }
        return output.ToArray();
    }
}
