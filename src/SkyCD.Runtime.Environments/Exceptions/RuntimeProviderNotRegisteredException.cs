using System;

namespace SkyCD.Runtime.Environments.Exceptions;

public sealed class RuntimeProviderNotRegisteredException(string providerTypeName)
    : InvalidOperationException($"The runtime provider {providerTypeName} is not registered.");
