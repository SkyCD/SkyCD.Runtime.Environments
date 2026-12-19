using System;

namespace SkyCD.Runtime.Environments;

public sealed record RuntimeInstallation(string ExecutablePath, Version Version, string PackageManagerPath);
