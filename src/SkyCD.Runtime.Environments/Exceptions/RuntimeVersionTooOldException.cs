using System;

namespace SkyCD.Runtime.Environments.Exceptions;

public sealed class RuntimeVersionTooOldException(string providerId, Version found, Version minimum)
    : InvalidOperationException($"The selected {providerId} installation is version {found}. Version {minimum} or newer is required.");
