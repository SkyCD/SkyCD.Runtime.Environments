using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Management;
using SkyCD.Runtime.Environments.Exceptions;
using SkyCD.Runtime.Environments.Models;
using SkyCD.Runtime.Environments.Providers.NodeJs;
using SkyCD.Runtime.Environments.Providers.Python;
using SkyCD.Runtime.Environments.Tests.Fixtures;
using Xunit;

namespace SkyCD.Runtime.Environments.Tests;

public sealed class RuntimeProviderTests
{
    [Fact]
    public async Task ManagerUsesRegisteredProviderForDiscoveryInstallationAndLaunch()
    {
        using var workspace = new TestWorkspace();
        var systemPath = Path.Combine(workspace.Root, "system");
        File.WriteAllText(systemPath, "system");
        var provider = new StubRuntimeProvider(new RuntimeInstallation(systemPath, new Version(3, 0, 0)));
        var root = workspace.CreateDirectory("managed");
        var preference = new RuntimePreference();
        var manager = new RuntimeManager(root, preferences: candidate => candidate.Id == "Stub" ? preference : new RuntimePreference(), providers: [provider]);

        Assert.Equal(typeof(StubRuntimeProvider), Assert.Single(manager.SupportedProviderTypes));
        Assert.Equal("Stub", manager.GetProvider(typeof(StubRuntimeProvider)).Id);
        Assert.Equal(systemPath, await manager.ResolveRuntimePathAsync(typeof(StubRuntimeProvider)));
        Assert.Equal(systemPath, Assert.Single((await manager.InspectAsync(typeof(StubRuntimeProvider)))
            .SystemInstallations).Installation.ExecutablePath);

        var launch = Assert.IsType<RuntimeLaunch>(await manager.ResolveRuntimeLaunchAsync(typeof(StubRuntimeProvider), systemPath));
        Assert.Equal("--stub", Assert.Single(launch.PrefixArguments));
        Assert.Equal("1", launch.Environment["STUB"]);
        Assert.Null(await manager.ResolveManagerLaunchAsync(typeof(StubRuntimeProvider), systemPath));

        preference = new RuntimePreference(PreferLocal: true);
        var installation = await manager.EnsureRuntimeAsync(typeof(StubRuntimeProvider), new Version(4, 0));
        Assert.StartsWith(Path.Combine(root, "stub"), installation.ExecutablePath);
        Assert.Equal(1, provider.Installations);
        Assert.Null(installation.PackageManagerPath);
        Assert.Null(await manager.ResolveManagerLaunchAsync(typeof(StubRuntimeProvider), installation.ExecutablePath));
        Assert.Equal(installation, (await manager.InspectAsync(typeof(StubRuntimeProvider))).Local);
        Assert.Equal(installation, await manager.InstallOrUpdateAsync(typeof(StubRuntimeProvider)));
        Assert.Equal(installation, await manager.EnsureRuntimeAsync(typeof(StubRuntimeProvider)));
        await manager.RemoveAsync(typeof(StubRuntimeProvider));
        Assert.False(File.Exists(installation.ExecutablePath));

        await Assert.ThrowsAsync<RuntimeProviderNotRegisteredException>(() => manager.EnsureRuntimeAsync(typeof(PythonRuntimeProvider)));
    }

    [Fact]
    public async Task PythonProviderInstallsManagedRuntimeUsingUv()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var workspace = new TestWorkspace();
        using var http = new HttpClient(new PythonFeed());
        var manager = new RuntimeManager(workspace.Root, http, systemDirectories: () => []);

        var installed = await manager.EnsureRuntimeAsync(typeof(PythonRuntimeProvider), new Version(3, 12));
        Assert.Equal(new Version(3, 14, 0), installed.Version);
        Assert.True(File.Exists(installed.ExecutablePath));
        Assert.True(File.Exists(installed.PackageManagerPath));
        var status = await manager.InspectAsync(typeof(PythonRuntimeProvider));
        Assert.Equal(installed, status.Local);
        Assert.Equal(new Version(0, 13, 0), status.LocalManagerVersion);

        Assert.Equal(installed, await manager.InstallOrUpdateAsync(typeof(PythonRuntimeProvider)));
        await manager.RemoveAsync(typeof(PythonRuntimeProvider));
        Assert.False(File.Exists(installed.ExecutablePath));
    }

    [Fact]
    public async Task BuiltInProvidersUseExistingDatabaseKeysForPreferences()
    {
        using var workspace = new TestWorkspace();
        using var http = new HttpClient();
        var persisted = new Dictionary<string, RuntimePreference>(StringComparer.Ordinal)
        {
            ["NodeJs"] = new RuntimePreference(PreferLocal: false),
            ["Python"] = new RuntimePreference(PreferLocal: true)
        };
        var manager = new RuntimeManager(workspace.Root, http,
            preferences: provider => persisted[provider.Id], systemDirectories: () => []);

        Assert.False((await manager.InspectAsync(typeof(NodeJsRuntimeProvider))).PreferLocal);
        Assert.True((await manager.InspectAsync(typeof(PythonRuntimeProvider))).PreferLocal);
    }

    [Fact]
    public void DefaultManagerRegistersBothBuiltInProviders()
    {
        using var workspace = new TestWorkspace();
        var manager = new RuntimeManager(workspace.Root);
        Assert.Contains(typeof(NodeJsRuntimeProvider), manager.SupportedProviderTypes);
        Assert.Contains(typeof(PythonRuntimeProvider), manager.SupportedProviderTypes);
        Assert.Equal("NodeJs", manager.GetProvider(typeof(NodeJsRuntimeProvider)).Id);
        Assert.Equal("Python", manager.GetProvider(typeof(PythonRuntimeProvider)).Id);
    }
}
