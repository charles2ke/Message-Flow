namespace MessageFlow;

/// <summary>
/// Adds validation middleware to a <see cref="ChainBuilder{TRequest, TResponse}"/>.
/// </summary>
public static class ChainBuilderValidationExtensions
{
    /// <summary>
    /// Appends a middleware that rejects invalid requests with a
    /// <see cref="RequestValidationException"/> before they reach the remainder of the chain.
    /// </summary>
    /// <remarks>Every validator runs, in order, and their errors are aggregated.</remarks>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
    /// <param name="builder">The builder to append the middleware to.</param>
    /// <param name="validators">The validators to run.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ChainBuilder<TRequest, TResponse> UseValidation<TRequest, TResponse>(
        this ChainBuilder<TRequest, TResponse> builder,
        params IValidator<TRequest>[] validators)
        => builder.UseValidation(validators, (_, errors) => throw new RequestValidationException(errors));

    /// <summary>
    /// Appends a middleware that rejects invalid requests with a
    /// <see cref="RequestValidationException"/> before they reach the remainder of the chain.
    /// </summary>
    /// <param name="builder">The builder to append the middleware to.</param>
    /// <param name="validators">The validators to run.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ChainBuilder<TRequest, TResponse> UseValidation<TRequest, TResponse>(
        this ChainBuilder<TRequest, TResponse> builder,
        IEnumerable<IValidator<TRequest>> validators)
        => builder.UseValidation(validators, (_, errors) => throw new RequestValidationException(errors));

    /// <summary>
    /// Appends a middleware that answers invalid requests with the response created by
    /// <paramref name="onInvalid"/> instead of sending them to the remainder of the chain.
    /// </summary>
    /// <remarks>Every validator runs, in order, and their errors are aggregated.</remarks>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
    /// <param name="builder">The builder to append the middleware to.</param>
    /// <param name="validators">The validators to run.</param>
    /// <param name="onInvalid">Creates the response for an invalid request and its errors.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ChainBuilder<TRequest, TResponse> UseValidation<TRequest, TResponse>(
        this ChainBuilder<TRequest, TResponse> builder,
        IEnumerable<IValidator<TRequest>> validators,
        Func<TRequest, IReadOnlyList<ValidationError>, TResponse> onInvalid)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(validators);
        ArgumentNullException.ThrowIfNull(onInvalid);

        var snapshot = validators.ToArray();
        foreach (var validator in snapshot)
        {
            ArgumentNullException.ThrowIfNull(validator, nameof(validators));
        }

        return builder.AddMiddleware("validation", async (request, nextHandler, cancellationToken) =>
        {
            List<ValidationError>? errors = null;

            foreach (var validator in snapshot)
            {
                var reported = await validator.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
                if (reported.Count > 0)
                {
                    (errors ??= []).AddRange(reported);
                }
            }

            return errors is null
                ? await nextHandler(request, cancellationToken).ConfigureAwait(false)
                : onInvalid(request, errors);
        });
    }
}
