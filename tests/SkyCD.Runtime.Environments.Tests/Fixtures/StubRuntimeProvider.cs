using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Models;
using SkyCD.Runtime.Environments.Providers;

namespace SkyCD.Runtime.Environments.Tests.Fixtures;

internal sealed class StubRuntimeProvider(RuntimeInstallation systemInstallation) : IRuntimeProvider
{
    public RuntimeKind Kind => RuntimeKind.NodeJs;
    public string StorageDirectoryName => "stub";
    public Version? MinimumSupportedVersion => new Version(2, 0);

    public int Installations { get; private set; }

    public async IAsyncEnumerable<RuntimeInstallation> DiscoverSystemAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        yield return await Task.FromResult(systemInstallation);
    }

    public string GetSystemIdentity(string executablePath) => executablePath;

    public Task<Version?> ProbeRuntimeVersionAsync(string executablePath, CancellationToken cancellationToken) =>
        Task.FromResult<Version?>(new Version(4, 0));

    public Task<Version?> ProbeManagerVersionAsync(string managerPath, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The stub does not have a package manager.");

    public Task<RuntimeInstallPaths?> InstallAsync(string directory, Version? minimumVersion, Version? currentVersion,
        HttpClient http, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Installations++;
        File.WriteAllText(Path.Combine(directory, "stub"), "managed");
        return Task.FromResult<RuntimeInstallPaths?>(new RuntimeInstallPaths("stub"));
    }

    public RuntimeLaunch CreateRuntimeLaunch(RuntimeInstallation installation) =>
        new(installation.ExecutablePath, ["--stub"], new Dictionary<string, string?> { ["STUB"] = "1" });

    public RuntimeLaunch? CreateManagerLaunch(RuntimeInstallation installation, string storageDirectory) => null;
}
