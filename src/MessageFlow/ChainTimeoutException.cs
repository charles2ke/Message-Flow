namespace MessageFlow;

/// <summary>
/// Thrown by the timeout middleware when the remainder of the chain takes too long.
/// </summary>
/// <param name="timeout">The timeout that elapsed.</param>
public sealed class ChainTimeoutException(TimeSpan timeout)
    : TimeoutException("The chain did not complete within the configured timeout.")
{
    /// <summary>Gets the timeout that elapsed.</summary>
    public TimeSpan Timeout { get; } = timeout;
}
