namespace MessageFlow;

/// <summary>
/// Exposes the composition of a chain.
/// </summary>
public static class ChainIntrospectionExtensions
{
    /// <summary>
    /// Describes the handlers, branches and merged chains of <paramref name="chain"/>.
    /// </summary>
    /// <remarks>
    /// A custom <see cref="IChain{TRequest, TResponse}"/> implementation is opaque, so it is described
    /// as a single node of kind <see cref="ChainNodeKind.External"/>.
    /// </remarks>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
    /// <param name="chain">The chain to describe.</param>
    /// <returns>The composition of the chain.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="chain"/> is <see langword="null"/>.</exception>
    public static ChainNode Describe<TRequest, TResponse>(this IChain<TRequest, TResponse> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);

        return chain is Chain<TRequest, TResponse> composed
            ? composed.Description
            : new ChainNode(chain.GetType().Name, ChainNodeKind.External, false, []);
    }
}
