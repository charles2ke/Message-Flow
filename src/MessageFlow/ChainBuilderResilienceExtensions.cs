namespace MessageFlow;

/// <summary>
/// Adds timeout, retry and circuit breaker middleware to a <see cref="ChainBuilder{TRequest, TResponse}"/>.
/// </summary>
/// <remarks>
/// The middlewares wrap the remainder of the chain. Register the retry before the timeout to limit each
/// attempt, or after it to limit all the attempts together.
/// </remarks>
public static class ChainBuilderResilienceExtensions
{
    internal const double MaximumDelayMilliseconds = uint.MaxValue - 1d;

    /// <summary>
    /// Appends a middleware that fails with <see cref="ChainTimeoutException"/> when the remainder of the
    /// chain does not complete in time.
    /// </summary>
    /// <remarks>
    /// The token received by the remainder of the chain is cancelled when the timeout elapses. A handler
    /// that ignores the token is abandoned: it keeps running in the background and its result is
    /// discarded. A handler that blocks the calling thread cannot be timed out. Durations may not exceed
    /// 4294967294 milliseconds, the runtime timer limit.
    /// </remarks>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
    /// <param name="builder">The builder to append the middleware to.</param>
    /// <param name="timeout">The time the remainder of the chain has to complete.</param>
    /// <param name="timeProvider">The clock; defaults to <see cref="TimeProvider.System"/>.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is not positive.</exception>
    public static ChainBuilder<TRequest, TResponse> UseTimeout<TRequest, TResponse>(
        this ChainBuilder<TRequest, TResponse> builder,
        TimeSpan timeout,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        if (timeout.TotalMilliseconds > MaximumDelayMilliseconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout),
                timeout,
                $"Timeout must not exceed {MaximumDelayMilliseconds} milliseconds.");
        }

        var clock = timeProvider ?? TimeProvider.System;

        return builder.AddMiddleware("timeout", async (request, nextHandler, cancellationToken) =>
        {
            var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var delay = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            var execution = InvokeAsync(nextHandler, request, source.Token);
            var completed = await Task.WhenAny(execution, Task.Delay(timeout, clock, delay.Token)).ConfigureAwait(false);

            if (completed == execution)
            {
                await delay.CancelAsync().ConfigureAwait(false);
                source.Dispose();
                return await execution.ConfigureAwait(false);
            }

            // CancelAsync callbacks and abandoned execution can both outlive the timeout. Do not let either
            // block the timeout response or cause disposal while callback/execution work is still using the
            // source. Observe both outcomes and dispose only after cancellation callbacks and execution finish.
            // CancelAsync starts cancellation immediately and returns before callback completion, so it
            // preserves the timeout contract without waiting on blocked callbacks.
            var cancellation = source.CancelAsync();
            _ = DisposeAfterAbandonedWorkAsync(source, cancellation, execution);

            cancellationToken.ThrowIfCancellationRequested();
            throw new ChainTimeoutException(timeout);
        });
    }

    /// <summary>
    /// Appends a middleware that executes the remainder of the chain again when it fails, waiting
    /// between two attempts with exponential backoff and jitter.
    /// </summary>
    /// <remarks>
    /// The last failure is rethrown unchanged. Nothing is retried once the token is cancelled. The
    /// handlers after the middleware can run several times for one request, so they must be idempotent.
    /// </remarks>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
    /// <param name="builder">The builder to append the middleware to.</param>
    /// <param name="options">The options; defaults to three attempts.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An option is out of range.</exception>
    public static ChainBuilder<TRequest, TResponse> UseRetry<TRequest, TResponse>(
        this ChainBuilder<TRequest, TResponse> builder,
        RetryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var retry = options ?? new RetryOptions();
        retry.Validate();

        return builder.AddMiddleware("retry", async (request, nextHandler, cancellationToken) =>
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await nextHandler(request, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (attempt < retry.MaxAttempts
                    && !cancellationToken.IsCancellationRequested
                    && retry.ShouldRetry(exception))
                {
                    // Waits below, outside of the catch block, before the next attempt.
                }

                await Task.Delay(retry.GetDelay(attempt), retry.TimeProvider, cancellationToken).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// Appends a middleware that rejects requests with <see cref="CircuitOpenException"/> while
    /// <paramref name="circuitBreaker"/> is open.
    /// </summary>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
    /// <param name="builder">The builder to append the middleware to.</param>
    /// <param name="circuitBreaker">The breaker, shared by every chain calling the same dependency.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static ChainBuilder<TRequest, TResponse> UseCircuitBreaker<TRequest, TResponse>(
        this ChainBuilder<TRequest, TResponse> builder,
        CircuitBreaker circuitBreaker)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(circuitBreaker);

        return builder.AddMiddleware("circuitBreaker", async (request, nextHandler, cancellationToken) =>
        {
            var permit = circuitBreaker.Enter();

            try
            {
                var response = await nextHandler(request, cancellationToken).ConfigureAwait(false);
                circuitBreaker.Exit(permit, null);
                return response;
            }
            catch (Exception exception)
            {
                circuitBreaker.Exit(permit, exception);
                throw;
            }
        });
    }

    /// <summary>Turns a synchronous failure of the handler into a failed task.</summary>
    private static async Task<TResponse> InvokeAsync<TRequest, TResponse>(
        NextHandler<TRequest, TResponse> nextHandler,
        TRequest request,
        CancellationToken cancellationToken)
        => await nextHandler(request, cancellationToken).ConfigureAwait(false);

    private static async Task DisposeAfterAbandonedWorkAsync(
        CancellationTokenSource source,
        Task cancellation,
        Task execution)
    {
        try
        {
            await cancellation.ConfigureAwait(false);
        }
        catch
        {
            // A cancellation callback exception belongs to abandoned work and must not escape here.
        }

        try
        {
            await execution.ConfigureAwait(false);
        }
        catch
        {
            // Nobody awaits abandoned execution any more, so observe its exception.
        }
        finally
        {
            source.Dispose();
        }
    }
}
