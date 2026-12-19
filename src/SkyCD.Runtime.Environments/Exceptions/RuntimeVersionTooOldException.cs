using System;
using SkyCD.Runtime.Environments.Models;

namespace SkyCD.Runtime.Environments.Exceptions;

public sealed class RuntimeVersionTooOldException(RuntimeKind kind, Version found, Version minimum)
    : InvalidOperationException($"The selected {kind} installation is version {found}. Version {minimum} or newer is required.");
