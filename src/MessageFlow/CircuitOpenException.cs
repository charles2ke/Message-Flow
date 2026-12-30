namespace MessageFlow;

/// <summary>
/// Thrown by the circuit breaker middleware when it rejects a request without executing it.
/// </summary>
public sealed class CircuitOpenException() : Exception("The circuit is open; the request was not executed.");
