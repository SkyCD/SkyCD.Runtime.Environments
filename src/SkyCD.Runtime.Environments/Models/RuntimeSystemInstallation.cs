using System;

namespace SkyCD.Runtime.Environments.Models;

public sealed record RuntimeSystemInstallation(RuntimeInstallation Installation, Version? ManagerVersion);
