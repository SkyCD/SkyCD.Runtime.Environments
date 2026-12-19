using System;

namespace SkyCD.Runtime.Environments.Models;

public sealed record RuntimeRequirement(RuntimeKind Kind, Version? Minimum);
