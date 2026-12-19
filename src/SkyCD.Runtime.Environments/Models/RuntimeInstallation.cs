using System;

namespace SkyCD.Runtime.Environments.Models;

public sealed record RuntimeInstallation(string ExecutablePath, Version Version, string? PackageManagerPath = null);
