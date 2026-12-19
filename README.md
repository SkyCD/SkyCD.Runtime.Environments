# SkyCD.Runtime.Environments

A headless .NET 10 library for discovering, installing and executing external
execution environments. It supports Node.js with npm and Python with uv on
Windows, Linux and macOS (x64 and ARM64).

The library has no runtime NuGet dependencies. It provides its own public
contracts, runtime selection models and assembly requirement attribute.

## Usage

Create one manager for your application's runtime storage directory. Supply
a preference provider if your application persists runtime selections.

```csharp
using SkyCD.Runtime.Environments.Management;
using SkyCD.Runtime.Environments.Models;

var manager = new RuntimeManager(
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MyApp", "runtimes"),
    preferences: kind => new RuntimePreference(PreferLocal: kind == RuntimeKind.Python));

IRuntimeManager runtimes = manager;
var python = await runtimes.ResolveRuntimePathAsync(RuntimeKind.Python, new Version(3, 12));
if (python is not null)
{
    await runtimes.RunRuntimeAsync(RuntimeKind.Python, python,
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
`SupportedKinds` and supply a custom provider collection through the
`providers` constructor argument.

To add a new built-in environment, define its `RuntimeKind`, implement
`IRuntimeProvider` in a dedicated provider folder and register it in the
default provider collection. The provider can omit its package manager
when the environment has none.

## Assembly requirements

An assembly can declare which environments it requires:

```csharp
using SkyCD.Runtime.Environments.Attributes;
using SkyCD.Runtime.Environments.Models;

[assembly: RequiresRuntime(RuntimeKind.NodeJs, "22.0")]
[assembly: RequiresRuntime(RuntimeKind.Python, "3.12")]
```

A host can read these declarations before loading the assembly using
`RuntimeRequirementReader.Read(assemblyPath)`, resolve the requirements
with `EnsureRuntimeAsync` and inject its configured `IRuntimeManager`
into components. Hosts with isolated assembly load contexts should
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

The package is published to the SkyCD GitHub Packages feed when a
matching version tag is pushed.
