namespace MessageFlow;

/// <summary>
/// Configures the retry middleware.
/// </summary>
public sealed class RetryOptions
{
    /// <summary>Gets the maximum number of attempts, including the first one.</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>Gets the delay before the first retry.</summary>
    /// <remarks>Values may not exceed 4294967294 milliseconds, the runtime timer limit.</remarks>
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Gets the upper bound of the delay between two attempts.</summary>
    /// <remarks>Values may not exceed 4294967294 milliseconds, the runtime timer limit.</remarks>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets the factor the delay is multiplied by after every attempt.</summary>
    public double BackoffFactor { get; init; } = 2;

    /// <summary>
    /// Gets the fraction of the delay that is randomised, between 0 (none) and 1 (the whole delay).
    /// </summary>
    public double Jitter { get; init; } = 0.5;

    /// <summary>
    /// Gets the predicate deciding whether a failure is retried. By default every exception is, except
    /// cancellations, unhandled requests, invalid requests and requests rejected by a circuit breaker.
    /// </summary>
    public Func<Exception, bool> ShouldRetry { get; init; } = ChainFailures.IsFailure;

    /// <summary>Gets the source of the jitter, returning a value between 0 and 1.</summary>
    public Func<double> Random { get; init; } = System.Random.Shared.NextDouble;

    /// <summary>Gets the clock used to wait between two attempts.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// Computes the delay that follows a failed attempt.
    /// </summary>
    /// <param name="attempt">The number of the failed attempt, starting at 1.</param>
    /// <returns>The delay before the next attempt.</returns>
    public TimeSpan GetDelay(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);

        if (BaseDelay == TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var milliseconds = Math.Min(
            BaseDelay.TotalMilliseconds * Math.Pow(BackoffFactor, attempt - 1),
            MaxDelay.TotalMilliseconds);

        return TimeSpan.FromMilliseconds(milliseconds * (1 - (Jitter * Random())));
    }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(BaseDelay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxDelay, TimeSpan.Zero);
        if (BaseDelay.TotalMilliseconds > ChainBuilderResilienceExtensions.MaximumDelayMilliseconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(BaseDelay),
                BaseDelay,
                $"BaseDelay must not exceed {ChainBuilderResilienceExtensions.MaximumDelayMilliseconds} milliseconds.");
        }
        if (MaxDelay.TotalMilliseconds > ChainBuilderResilienceExtensions.MaximumDelayMilliseconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxDelay),
                MaxDelay,
                $"MaxDelay must not exceed {ChainBuilderResilienceExtensions.MaximumDelayMilliseconds} milliseconds.");
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(BackoffFactor, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(Jitter, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Jitter, 1);
        ArgumentNullException.ThrowIfNull(ShouldRetry);
        ArgumentNullException.ThrowIfNull(Random);
        ArgumentNullException.ThrowIfNull(TimeProvider);
    }
}
