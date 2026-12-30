namespace MessageFlow;

/// <summary>
/// Tells the failures of a dependency apart from the outcomes a resilience policy must not react to.
/// </summary>
internal static class ChainFailures
{
    /// <summary>
    /// Determines whether the exception is a failure: cancellations, unhandled requests, invalid
    /// requests and requests rejected by a circuit breaker are not.
    /// </summary>
    /// <param name="exception">The exception to classify.</param>
    /// <returns><see langword="true"/> when the exception is a failure.</returns>
    public static bool IsFailure(Exception exception) => exception is not (
        OperationCanceledException
        or UnhandledRequestException
        or RequestValidationException
        or CircuitOpenException);
}
