# SkyCD.Runtime.Environments

A headless .NET 10 library for discovering, installing and executing external
execution environments. It supports Node.js with npm and Python with uv on
Windows, Linux and macOS (x64 and ARM64).

The library has no runtime NuGet dependencies. It provides its own public
contracts, runtime selection models and assembly requirement attribute.

## Installation

```sh
dotnet add package SkyCD.Runtime.Environments --version 0.1.0
```

[View the package on NuGet.org](https://www.nuget.org/packages/SkyCD.Runtime.Environments).

## Usage

Create one manager for your application's runtime storage directory. Supply
a preference provider if your application persists runtime selections.

```csharp
using SkyCD.Runtime.Environments.Management;
using SkyCD.Runtime.Environments.Models;
using SkyCD.Runtime.Environments.Providers.Python;

var savedPreferences = new Dictionary<string, RuntimePreference>
{
    ["Python"] = new(PreferLocal: true)
};

var manager = new RuntimeManager(
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MyApp", "runtimes"),
    preferences: provider => savedPreferences.GetValueOrDefault(provider.Id) ?? new RuntimePreference());

IRuntimeManager runtimes = manager;
var python = await runtimes.ResolveRuntimePathAsync(typeof(PythonRuntimeProvider), new Version(3, 12));
if (python is not null)
{
    await runtimes.RunRuntimeAsync(typeof(PythonRuntimeProvider), python,
        ["script.py"], Directory.GetCurrentDirectory());
}
```

By default, the manager selects the latest compatible system installation,
falling back to a managed copy or downloading one as needed. A preference
can select a specific system path or prefer a managed installation.
Preferences are evaluated when resolving or inspecting environments.

Use `InspectAsync`, `InstallOrUpdateAsync` and `RemoveAsync` to implement
application settings and maintenance. The application owns the selection
preferences and decides when a managed installation may be removed.
`EnsureRuntimeAsync` returns the installation or throws if the selected
version does not meet the minimum requirement.

Use `ResolveRuntimeLaunchAsync` and `ResolveManagerLaunchAsync` to retrieve
the executable, prefix arguments and environment for a caller-managed
process. `RunRuntimeAsync` and `RunManagerAsync` execute and await a
single command.

## Environment providers

`IRuntimeProvider` defines the environment-specific operations. The
default manager registers `NodeJsRuntimeProvider` and
`PythonRuntimeProvider`. Each provider performs system discovery, version
probing, managed installation and launch configuration.

The manager handles version selection, installation manifests, storage,
locking and command execution for all providers. Applications can enumerate
`SupportedProviderTypes` and supply a custom provider collection through
the `providers` constructor argument. APIs identify each provider by its
concrete .NET type.

To add an environment, implement `IRuntimeProvider` in a dedicated provider
folder and register an instance. A provider can omit its package manager
when the environment has none.

The read-only `Id` property is a stable key for application persistence.
The built-in IDs are exactly `NodeJs` and `Python`, matching the existing
SkyCD database keys. Preference providers receive an `IRuntimeProvider`
instance so an application can retrieve its persisted preferences by
`provider.Id`. Provider IDs must be unique within a manager.

## Assembly requirements

An assembly can declare which environments it requires:

```csharp
using SkyCD.Runtime.Environments.Attributes;
using SkyCD.Runtime.Environments.Providers.NodeJs;
using SkyCD.Runtime.Environments.Providers.Python;

[assembly: RequiresRuntime(typeof(NodeJsRuntimeProvider), "22.0")]
[assembly: RequiresRuntime(typeof(PythonRuntimeProvider), "3.12")]
```

A host can read these declarations before loading the assembly by matching
metadata against registered provider types, then resolve the requirements
using its configured manager.

```csharp
using SkyCD.Runtime.Environments.Discovery;

foreach (var requirement in RuntimeRequirementReader.Read(assemblyPath, manager.SupportedProviderTypes))
{
    await manager.EnsureRuntimeAsync(requirement.ProviderType, requirement.Minimum);
}
```

The host can inject its configured `IRuntimeManager` into components. Hosts with isolated assembly load contexts should
share this library's assembly so its public contract types retain
their identity.

The application owns the settings UI, persistence, plugin ownership
tracking and long-running process supervision.

## Build and package

```sh
dotnet restore SkyCD.Runtime.Environments.slnx --locked-mode
dotnet format SkyCD.Runtime.Environments.slnx --verify-no-changes --no-restore --verbosity minimal
dotnet test SkyCD.Runtime.Environments.slnx -c Release --no-restore
dotnet pack src/SkyCD.Runtime.Environments -c Release --no-build -o artifacts
```

The package is published to NuGet.org when a
matching version tag is pushed.
