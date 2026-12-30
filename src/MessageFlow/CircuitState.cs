namespace MessageFlow;

/// <summary>
/// The state of a <see cref="CircuitBreaker"/>.
/// </summary>
public enum CircuitState
{
    /// <summary>Requests are executed and consecutive failures are counted.</summary>
    Closed,

    /// <summary>Requests are rejected until the break duration elapses.</summary>
    Open,

    /// <summary>A single request is executed to find out whether the circuit can close.</summary>
    HalfOpen,
}
