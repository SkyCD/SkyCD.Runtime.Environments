using System;
using SkyCD.Runtime.Environments.Models;

namespace SkyCD.Runtime.Environments.Exceptions;

public sealed class RuntimeUnavailableException(RuntimeKind kind)
    : InvalidOperationException($"A compatible {kind} installation could not be provisioned.");
