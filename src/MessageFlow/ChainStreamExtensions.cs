using System.Runtime.CompilerServices;

namespace MessageFlow;

/// <summary>
/// Executes chains created by <see cref="Chain.CreateStream{TRequest, TItem}"/>.
/// </summary>
public static class ChainStreamExtensions
{
    /// <summary>
    /// Sends a request through the chain and streams the items of its response.
    /// </summary>
    /// <remarks>
    /// The chain runs when the enumeration starts, and once per enumeration. Middlewares wrap the
    /// production of the stream, not its enumeration: a retry, a timeout or a metric does not cover the
    /// items.
    /// </remarks>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TItem">The type of the streamed items.</typeparam>
    /// <param name="chain">The chain to execute.</param>
    /// <param name="request">The request to process.</param>
    /// <param name="cancellationToken">A token used to cancel the chain and the enumeration.</param>
    /// <returns>The streamed items.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="chain"/> is <see langword="null"/>.</exception>
    public static IAsyncEnumerable<TItem> StreamAsync<TRequest, TItem>(
        this IChain<TRequest, IAsyncEnumerable<TItem>> chain,
        TRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chain);

        return EnumerateAsync(chain, request, cancellationToken);
    }

    private static async IAsyncEnumerable<TItem> EnumerateAsync<TRequest, TItem>(
        IChain<TRequest, IAsyncEnumerable<TItem>> chain,
        TRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var items = await chain.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);

        await foreach (var item in items.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }
}
