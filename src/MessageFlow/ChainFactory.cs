namespace MessageFlow;

/// <summary>
/// Entry point for creating chains of responsibility.
/// </summary>
public static class Chain
{
    /// <summary>
    /// Creates a builder for a chain that turns a <typeparamref name="TRequest"/> into a
    /// <typeparamref name="TResponse"/>.
    /// </summary>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
    /// <returns>A new, empty builder.</returns>
    public static ChainBuilder<TRequest, TResponse> Create<TRequest, TResponse>() => new();

    /// <summary>
    /// Creates a builder for a chain whose requests produce no response.
    /// </summary>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <returns>A new, empty builder.</returns>
    public static ChainBuilder<TRequest, Unit> Create<TRequest>() => new();

    /// <summary>
    /// Creates a builder for a chain that responds with a stream of items. Execute the built chain
    /// with <see cref="ChainStreamExtensions.StreamAsync{TRequest, TItem}"/>.
    /// </summary>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TItem">The type of the streamed items.</typeparam>
    /// <returns>A new, empty builder.</returns>
    public static ChainBuilder<TRequest, IAsyncEnumerable<TItem>> CreateStream<TRequest, TItem>() => new();
}
