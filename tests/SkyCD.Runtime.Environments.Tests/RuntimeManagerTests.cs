using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Attributes;
using SkyCD.Runtime.Environments.Discovery;
using SkyCD.Runtime.Environments.Management;
using SkyCD.Runtime.Environments.Models;
using SkyCD.Runtime.Environments.Providers.NodeJs;
using SkyCD.Runtime.Environments.Providers.Python;
using SkyCD.Runtime.Environments.Exceptions;
using SkyCD.Runtime.Environments.Tests.Fixtures;
using Xunit;

[assembly: RequiresRuntime(typeof(NodeJsRuntimeProvider), "91.0")]
[assembly: RequiresRuntime(typeof(PythonRuntimeProvider))]
[assembly: RequiresRuntime(typeof(StubRuntimeProvider), "4.0")]

namespace SkyCD.Runtime.Environments.Tests;

public sealed class RuntimeManagerTests
{
    [Fact]
    public async Task VerifiedNodeIsPublishedOnceAndCanBeRemoved()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var workspace = new TestWorkspace();
        using var feed = new NodeFeed(checksumMatches: true);
        using var http = new HttpClient(feed);
        var service = new RuntimeManager(workspace.Root, http, systemDirectories: () => []);
        var installations = await Task.WhenAll(
            service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider), new Version(91, 0)),
            service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider), new Version(91, 0)));

        var executable = Assert.IsType<string>(installations[0]);
        Assert.Equal(executable, installations[1]);
        var status = await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None);
        Assert.Equal(new Version(91, 0, 0), status.Local?.Version);
        Assert.Equal(executable, await service.ResolveManagerPathAsync(typeof(NodeJsRuntimeProvider), executable));
        var args = await service.ResolveManagerArgsAsync(typeof(NodeJsRuntimeProvider), executable);
        Assert.NotNull(args);
        Assert.True(File.Exists(Assert.Single(args)));
        await service.InstallOrUpdateAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None);
        Assert.Equal(1, feed.ArchiveRequests);

        await service.RemoveAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None);
        Assert.False(File.Exists(executable));
        Assert.Null((await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None)).Local);
    }

    [Fact]
    public async Task ResolvesAndRunsUvWithHostRuntimeDefaults()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var workspace = new TestWorkspace();
        using var http = new HttpClient(new NodeFeed(checksumMatches: true));
        var system = workspace.CreateDirectory("system");
        var python = Path.Combine(system, "python3");
        var uv = Path.Combine(system, "uv");
        WriteExecutable(python, "python:3.14.0");
        WriteExecutable(uv, "uv 0.13.0");
        File.AppendAllText(uv, """
            if [ "$1" != "--version" ]; then
              printf '%s\n' "$@" "$UV_PYTHON" "$UV_PYTHON_DOWNLOADS" "$UV_TOOL_DIR" > invocation.txt
              exit 7
            fi
            """);
        var service = new RuntimeManager(workspace.CreateDirectory("runtimes"), http,
            systemDirectories: () => [system], isNativeExecutable: _ => true);

        Assert.Equal(python, await service.ResolveRuntimePathAsync(typeof(PythonRuntimeProvider)));
        Assert.Equal(uv, await service.ResolveManagerPathAsync(typeof(PythonRuntimeProvider), python));
        var args = await service.ResolveManagerArgsAsync(typeof(PythonRuntimeProvider), python);
        Assert.NotNull(args);
        Assert.Equal("--no-config", Assert.Single(args));

        var launch = Assert.IsType<RuntimeLaunch>(
            await service.ResolveManagerLaunchAsync(typeof(PythonRuntimeProvider), python));
        Assert.Equal(uv, launch.ExecutablePath);
        Assert.Equal("--no-config", Assert.Single(launch.PrefixArguments));
        Assert.Equal(python, launch.Environment["UV_PYTHON"]);
        Assert.Null(launch.Environment["UV_MANAGED_PYTHON"]);

        var workingDirectory = workspace.CreateDirectory("working directory");
        var toolDirectory = Path.Combine(workingDirectory, "agent tools");
        var environment = new Dictionary<string, string?>
        {
            ["UV_TOOL_DIR"] = toolDirectory,
            ["UV_PYTHON_DOWNLOADS"] = "automatic"
        };
        var exitCode = await service.RunManagerAsync(typeof(PythonRuntimeProvider), python,
            ["tool", "install", "test agent"], workingDirectory, environment);
        Assert.Equal(7, exitCode);
        Assert.Equal(["--no-config", "tool", "install", "test agent", python, "never", toolDirectory],
            File.ReadAllLines(Path.Combine(workingDirectory, "invocation.txt")));
    }

    [Fact]
    public async Task RunsTheResolvedPythonDirectly()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var workspace = new TestWorkspace();
        using var http = new HttpClient(new NodeFeed(checksumMatches: true));
        var system = workspace.CreateDirectory("system");
        var python = Path.Combine(system, "python3");
        WriteExecutable(python, "python:3.14.0");
        File.AppendAllText(python, """
            if [ "$1" != "-I" ]; then
              printf '%s\n' "$@" "$ACP_TEST" "${PYTHONHOME-unset}" > runtime.txt
              exit 9
            fi
            """);
        WriteExecutable(Path.Combine(system, "uv"), "uv 0.13.0");
        var service = new RuntimeManager(workspace.CreateDirectory("runtimes"), http,
            systemDirectories: () => [system], isNativeExecutable: _ => true);
        var path = Assert.IsType<string>(await service.ResolveRuntimePathAsync(typeof(PythonRuntimeProvider)));
        var directory = workspace.CreateDirectory("working directory");
        var launch = Assert.IsType<RuntimeLaunch>(await service.ResolveRuntimeLaunchAsync(typeof(PythonRuntimeProvider), path));
        Assert.Equal(path, launch.ExecutablePath);
        Assert.Empty(launch.PrefixArguments);
        Assert.Null(launch.Environment["PYTHONHOME"]);

        var exitCode = await service.RunRuntimeAsync(typeof(PythonRuntimeProvider), path, ["script.py", "two words"], directory,
            new Dictionary<string, string?> { ["ACP_TEST"] = "passed", ["PYTHONHOME"] = "ignored" });

        Assert.Equal(9, exitCode);
        Assert.Equal(["script.py", "two words", "passed", "unset"], File.ReadAllLines(Path.Combine(directory, "runtime.txt")));
        Assert.Null(await service.RunRuntimeAsync(typeof(PythonRuntimeProvider), Path.Combine(system, "other"), [], directory));
    }

    [Fact]
    public async Task BadChecksumLeavesNoInstallationAndCanBeRetried()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var workspace = new TestWorkspace();
        using var feed = new NodeFeed(checksumMatches: false);
        using var http = new HttpClient(feed);
        var service = new RuntimeManager(workspace.Root, http, systemDirectories: () => []);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider), new Version(91, 0)));
        Assert.Empty(Directory.GetDirectories(Path.Combine(workspace.Root, "node")));

        feed.ChecksumMatches = true;
        var installed = await service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider), new Version(91, 0));
        Assert.True(File.Exists(installed));
    }

    [Fact]
    public void ReadsRuntimeDeclarationWithoutExecutingAssembly()
    {
        var types = new[] { typeof(NodeJsRuntimeProvider), typeof(PythonRuntimeProvider), typeof(StubRuntimeProvider) };
        var requirements = RuntimeRequirementReader.Read(typeof(RuntimeManagerTests).Assembly.Location, types);
        Assert.Equal(3, requirements.Count);
        Assert.Contains(new RuntimeRequirement(typeof(NodeJsRuntimeProvider), new Version(91, 0)), requirements);
        Assert.Contains(new RuntimeRequirement(typeof(PythonRuntimeProvider), null), requirements);
        Assert.Contains(new RuntimeRequirement(typeof(StubRuntimeProvider), new Version(4, 0)), requirements);
        Assert.Throws<RuntimeProviderNotRegisteredException>(() => RuntimeRequirementReader.Read(
            typeof(RuntimeManagerTests).Assembly.Location, [typeof(NodeJsRuntimeProvider), typeof(PythonRuntimeProvider)]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InstallingManagedRuntimePreservesSystemOnFailure(bool validChecksum)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var workspace = new TestWorkspace();
        var preference = new RuntimePreference();
        using var http = new HttpClient(new NodeFeed(validChecksum));
        var system = workspace.CreateDirectory("system");
        var node = Path.Combine(system, "node");
        WriteExecutable(node, "node:90.0.0");
        var npm = Path.Combine(system, "node_modules", "npm");
        Directory.CreateDirectory(Path.Combine(npm, "bin"));
        var cli = Path.Combine(npm, "bin", "npm-cli.js");
        File.WriteAllText(cli, "throw new Error('npm must not run during discovery');");
        File.CreateSymbolicLink(Path.Combine(system, "npm"), cli);
        File.WriteAllText(Path.Combine(npm, "package.json"), """{"name":"npm","version":"10.0.0"}""");
        var service = new RuntimeManager(workspace.CreateDirectory("runtimes"), http, _ => preference, () => [system], _ => true);

        Assert.Equal(node, await service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider)));
        Assert.Null((await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None)).Local);
        if (!validChecksum)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.InstallOrUpdateAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None));
            var failed = await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None);
            Assert.Null(failed.Local);
            Assert.False(failed.PreferLocal);
            Assert.Equal(node, await service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider)));
            return;
        }

        preference = new RuntimePreference(PreferLocal: true);
        var managed = await service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider));
        Assert.NotEqual(node, managed);
        var status = await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None);
        Assert.Equal(status.Local?.ExecutablePath, await service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider)));
        Assert.Equal(new Version(91, 0, 0), status.Local?.Version);
        Assert.Equal(new Version(10, 0, 0), Assert.Single(status.SystemInstallations).ManagerVersion);
        Assert.True(status.PreferLocal);
        preference = new RuntimePreference();
        Assert.Equal(node, await service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider)));
        Assert.NotNull((await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None)).Local);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsLookalikeSystemCommands(bool script)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var workspace = new TestWorkspace();
        using var http = new HttpClient(new NodeFeed(checksumMatches: true));
        var system = workspace.CreateDirectory("system");
        var node = Path.Combine(system, "node");
        var npm = Path.Combine(system, "node_modules", "npm");
        Directory.CreateDirectory(Path.Combine(npm, "bin"));
        var cli = Path.Combine(npm, "bin", "npm-cli.js");
        File.WriteAllText(cli, "");
        File.CreateSymbolicLink(Path.Combine(system, "npm"), cli);
        File.WriteAllText(Path.Combine(npm, "package.json"), """{"name":"npm","version":"10.0.0"}""");
        if (script)
        {
            WriteExecutable(node, "node:90.0.0");
            File.AppendAllText(node, "touch \"$(dirname \"$0\")/invoked\"\n");
        }
        else
        {
            File.CreateSymbolicLink(node, "/bin/false");
        }

        var service = new RuntimeManager(workspace.CreateDirectory("runtimes"), http,
            systemDirectories: () => [system]);
        var status = await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None);

        Assert.Empty(status.SystemInstallations);
        Assert.False(File.Exists(Path.Combine(system, "invoked")));
    }

    [Fact]
    public async Task UsesLatestSystemVersionByDefaultAndRejectsSelectedCopyBelowMinimum()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var workspace = new TestWorkspace();
        var preference = new RuntimePreference();
        using var http = new HttpClient(new NodeFeed(checksumMatches: true));
        var newer = workspace.CreateDirectory("newer");
        var older = workspace.CreateDirectory("older");
        var alias = workspace.CreateDirectory("alias");
        var newerNode = Path.Combine(newer, "node");
        var olderNode = Path.Combine(older, "node");
        WriteExecutable(newerNode, "node:24.0.0");
        WriteExecutable(olderNode, "node:22.0.0");
        File.CreateSymbolicLink(Path.Combine(alias, "node"), newerNode);

        foreach (var directory in new[] { newer, older, alias })
        {
            var npm = Path.Combine(directory, "node_modules", "npm");
            Directory.CreateDirectory(Path.Combine(npm, "bin"));
            var cli = Path.Combine(npm, "bin", "npm-cli.js");
            File.WriteAllText(cli, "");
            File.CreateSymbolicLink(Path.Combine(directory, "npm"), cli);
            File.WriteAllText(Path.Combine(npm, "package.json"), """{"name":"npm","version":"10.0.0"}""");
        }

        var root = workspace.CreateDirectory("runtimes");
        var service = new RuntimeManager(root, http, _ => preference, () => [older, newer, alias], _ => true);
        var status = await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None);
        Assert.Equal([olderNode, newerNode], status.SystemInstallations.Select(system => system.Installation.ExecutablePath));
        Assert.Equal(newerNode, status.ActiveSystemPath);

        preference = new RuntimePreference(PreferredSystemPath: olderNode);
        service = new RuntimeManager(root, http, _ => preference, () => [older, newer, alias], _ => true);
        Assert.Equal(olderNode, (await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None)).ActiveSystemPath);
        Assert.Equal(olderNode, await service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider)));
        Assert.Null(await service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider), new Version(24, 0)));
        var error = await Assert.ThrowsAsync<RuntimeVersionTooOldException>(() =>
            service.EnsureRuntimeAsync(typeof(NodeJsRuntimeProvider), new Version(24, 0)));
        Assert.Contains("22.0.0", error.Message);
        Assert.Contains("24.0", error.Message);

        File.Delete(olderNode);
        Assert.Equal(newerNode, await service.ResolveRuntimePathAsync(typeof(NodeJsRuntimeProvider)));
        Assert.Equal(newerNode, (await service.InspectAsync(typeof(NodeJsRuntimeProvider), CancellationToken.None)).ActiveSystemPath);
    }

    private static void WriteExecutable(string path, string version)
    {
        File.WriteAllText(path, $"#!/bin/sh\necho {version}\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private sealed class NodeFeed(bool checksumMatches) : HttpMessageHandler
    {
        private static readonly string Platform = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? "linux-arm64" : "linux-x64";
        private static readonly string Folder = $"node-v91.0.0-{Platform}";
        private static readonly byte[] Archive = CreateArchive();

        public bool ChecksumMatches { get; set; } = checksumMatches;
        public int ArchiveRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpContent content;
            switch (Path.GetFileName(request.RequestUri!.AbsolutePath))
            {
                case "index.json":
                    content = new StringContent($$"""[{"version":"v92.0.0-rc.1","files":["{{Platform}}"]},{"version":"v91.0.0","lts":false,"files":["{{Platform}}"]}]""");
                    break;
                case "SHASUMS256.txt":
                    var digest = ChecksumMatches ? Convert.ToHexString(SHA256.HashData(Archive)) : new string('0', 64);
                    content = new StringContent($"{digest}  {Folder}.tar.gz\n");
                    break;
                default:
                    ArchiveRequests++;
                    content = new ByteArrayContent(Archive);
                    break;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }

        private static byte[] CreateArchive()
        {
            using var output = new MemoryStream();
            using (var compression = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
            using (var tar = new TarWriter(compression))
            {
                using var node = new MemoryStream(Encoding.UTF8.GetBytes("#!/bin/sh\necho node:91.0.0\n"));
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{Folder}/bin/node")
                {
                    DataStream = node,
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                });
                using var npm = new MemoryStream([]);
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{Folder}/lib/node_modules/npm/bin/npm-cli.js")
                {
                    DataStream = npm
                });
            }

            return output.ToArray();
        }
    }
}
