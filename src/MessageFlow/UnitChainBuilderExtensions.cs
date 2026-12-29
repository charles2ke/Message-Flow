namespace MessageFlow;

/// <summary>
/// Registers handlers that return no response on a chain created by <see cref="Chain.Create{TRequest}"/>.
/// </summary>
public static class UnitChainBuilderExtensions
{
    /// <summary>
    /// Appends a handler that only runs when <paramref name="predicate"/> matches the request;
    /// otherwise the request flows to the next handler.
    /// </summary>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <param name="builder">The builder to append the handler to.</param>
    /// <param name="predicate">Decides whether the handler is responsible for the request.</param>
    /// <param name="handler">Processes accepted requests.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ChainBuilder<TRequest, Unit> UseWhen<TRequest>(
        this ChainBuilder<TRequest, Unit> builder,
        Func<TRequest, bool> predicate,
        Func<TRequest, CancellationToken, ValueTask> handler)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(handler);

        return builder.UseWhen(predicate, ReturnUnit(handler));
    }

    /// <summary>
    /// Sets the terminal step invoked when no handler accepted the request.
    /// </summary>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <param name="builder">The builder to configure.</param>
    /// <param name="fallback">The terminal handler.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ChainBuilder<TRequest, Unit> WithFallback<TRequest>(
        this ChainBuilder<TRequest, Unit> builder,
        Func<TRequest, CancellationToken, ValueTask> fallback)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(fallback);

        return builder.WithFallback(ReturnUnit(fallback));
    }

    private static Func<TRequest, CancellationToken, ValueTask<Unit>> ReturnUnit<TRequest>(
        Func<TRequest, CancellationToken, ValueTask> handler)
        => async (request, cancellationToken) =>
        {
            await handler(request, cancellationToken).ConfigureAwait(false);
            return Unit.Value;
        };
}
