using System;

namespace SkyCD.Runtime.Environments;

public sealed record RuntimeRequirement(RuntimeKind Kind, Version? Minimum);
