using System;

namespace SkyCD.Runtime.Environments;

public sealed record RuntimeSystemInstallation(RuntimeInstallation Installation, Version? ManagerVersion);
