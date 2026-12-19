using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Management;
using SkyCD.Runtime.Environments.Models;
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
        var manager = new RuntimeManager(root, preferences: _ => preference, providers: [provider]);

        Assert.Equal(RuntimeKind.NodeJs, Assert.Single(manager.SupportedKinds));
        Assert.Equal(systemPath, await manager.ResolveRuntimePathAsync(RuntimeKind.NodeJs));
        Assert.Equal(systemPath, Assert.Single((await manager.InspectAsync(RuntimeKind.NodeJs))
            .SystemInstallations).Installation.ExecutablePath);

        var launch = Assert.IsType<RuntimeLaunch>(await manager.ResolveRuntimeLaunchAsync(RuntimeKind.NodeJs, systemPath));
        Assert.Equal("--stub", Assert.Single(launch.PrefixArguments));
        Assert.Equal("1", launch.Environment["STUB"]);
        Assert.Null(await manager.ResolveManagerLaunchAsync(RuntimeKind.NodeJs, systemPath));

        preference = new RuntimePreference(PreferLocal: true);
        var installation = await manager.EnsureRuntimeAsync(RuntimeKind.NodeJs, new Version(4, 0));
        Assert.StartsWith(Path.Combine(root, "stub"), installation.ExecutablePath);
        Assert.Equal(1, provider.Installations);
        Assert.Null(installation.PackageManagerPath);
        Assert.Null(await manager.ResolveManagerLaunchAsync(RuntimeKind.NodeJs, installation.ExecutablePath));
        Assert.Equal(installation, (await manager.InspectAsync(RuntimeKind.NodeJs)).Local);
        Assert.Equal(installation, await manager.InstallOrUpdateAsync(RuntimeKind.NodeJs));
        Assert.Equal(installation, await manager.EnsureRuntimeAsync(RuntimeKind.NodeJs));
        await manager.RemoveAsync(RuntimeKind.NodeJs);
        Assert.False(File.Exists(installation.ExecutablePath));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => manager.EnsureRuntimeAsync(RuntimeKind.Python));
    }

    [Fact]
    public async Task PythonProviderInstallsManagedRuntimeUsingUv()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var workspace = new TestWorkspace();
        using var http = new HttpClient(new PythonFeed());
        var manager = new RuntimeManager(workspace.Root, http, systemDirectories: () => []);

        var installed = await manager.EnsureRuntimeAsync(RuntimeKind.Python, new Version(3, 12));
        Assert.Equal(new Version(3, 14, 0), installed.Version);
        Assert.True(File.Exists(installed.ExecutablePath));
        Assert.True(File.Exists(installed.PackageManagerPath));
        var status = await manager.InspectAsync(RuntimeKind.Python);
        Assert.Equal(installed, status.Local);
        Assert.Equal(new Version(0, 13, 0), status.LocalManagerVersion);

        Assert.Equal(installed, await manager.InstallOrUpdateAsync(RuntimeKind.Python));
        await manager.RemoveAsync(RuntimeKind.Python);
        Assert.False(File.Exists(installed.ExecutablePath));
    }

    [Fact]
    public void DefaultManagerRegistersBothBuiltInProviders()
    {
        using var workspace = new TestWorkspace();
        var manager = new RuntimeManager(workspace.Root);
        Assert.Contains(RuntimeKind.NodeJs, manager.SupportedKinds);
        Assert.Contains(RuntimeKind.Python, manager.SupportedKinds);
    }
}
