namespace SkyCD.Runtime.Environments;

/// <summary>An execution environment managed by the library.</summary>
public enum RuntimeKind
{
    /// <summary>Node.js with npm.</summary>
    NodeJs,

    /// <summary>Python with uv.</summary>
    Python
}
