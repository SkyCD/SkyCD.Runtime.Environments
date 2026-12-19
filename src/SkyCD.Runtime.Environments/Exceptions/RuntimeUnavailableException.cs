using System;

namespace SkyCD.Runtime.Environments.Exceptions;

public sealed class RuntimeUnavailableException(string providerId)
    : InvalidOperationException($"A compatible {providerId} installation could not be provisioned.");
