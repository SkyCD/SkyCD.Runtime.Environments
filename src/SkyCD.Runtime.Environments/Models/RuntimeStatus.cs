using System;
using System.Collections.Generic;

namespace SkyCD.Runtime.Environments.Models;

public sealed record RuntimeStatus(RuntimeInstallation? Local, IReadOnlyList<RuntimeSystemInstallation> SystemInstallations,
    string? ActiveSystemPath, bool PreferLocal, Version? LocalManagerVersion, string? PreferredSystemPath);
