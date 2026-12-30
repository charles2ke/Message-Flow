package io.github.messageflow;

/** The kind of a {@link ChainNode}. */
public enum ChainNodeKind {

    /** A handler registered by the application. */
    HANDLER,

    /** One of the middlewares built into the library. */
    MIDDLEWARE,

    /** A nested sub-chain guarded by a predicate. */
    BRANCH,

    /** The described chain, or a chain merged into it. */
    CHAIN,

    /** A custom {@link Chain} implementation, which is opaque and terminates the chain. */
    EXTERNAL
}
