using System;

namespace SkyCD.Runtime.Environments.Models;

public sealed record RuntimeRequirement(Type ProviderType, Version? Minimum);
