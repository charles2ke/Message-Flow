namespace MessageFlow;

/// <summary>
/// The kind of a <see cref="ChainNode"/>.
/// </summary>
public enum ChainNodeKind
{
    /// <summary>A handler registered by the application.</summary>
    Handler,

    /// <summary>One of the middlewares built into the library.</summary>
    Middleware,

    /// <summary>A nested sub-chain guarded by a predicate.</summary>
    Branch,

    /// <summary>A chain, either the described one or one merged into it.</summary>
    Chain,

    /// <summary>A custom chain implementation, which is opaque and terminates the chain.</summary>
    External,
}
