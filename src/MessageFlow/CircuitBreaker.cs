namespace MessageFlow;

/// <summary>
/// Stops sending requests to a failing dependency until it had time to recover.
/// </summary>
/// <remarks>
/// The breaker opens after a number of consecutive failures and rejects requests with
/// <see cref="CircuitOpenException"/>. Once the break duration elapsed it lets a single request
/// through: the circuit closes when it succeeds and opens again when it fails. Cancellations,
/// unhandled requests and invalid requests are not failures. The breaker is thread-safe and holds the
/// state of one dependency, so share the same instance between every chain calling that dependency.
/// </remarks>
public sealed class CircuitBreaker
{
    private readonly object _gate = new();
    private readonly int _failureThreshold;
    private readonly TimeSpan _breakDuration;
    private readonly TimeProvider _timeProvider;
    private CircuitState _state = CircuitState.Closed;
    private int _failures;
    private long _openedAt;
    private bool _probing;

    // Incremented on every transition, so that a request which started before a transition cannot
    // change the state the breaker moved to in the meantime.
    private int _generation;

    /// <summary>
    /// Initializes a new instance of the <see cref="CircuitBreaker"/> class.
    /// </summary>
    /// <param name="failureThreshold">The number of consecutive failures that opens the circuit.</param>
    /// <param name="breakDuration">How long the circuit stays open.</param>
    /// <param name="timeProvider">The clock; defaults to <see cref="TimeProvider.System"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="failureThreshold"/> is less than 1 or <paramref name="breakDuration"/> is not positive.
    /// </exception>
    public CircuitBreaker(int failureThreshold, TimeSpan breakDuration, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failureThreshold, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(breakDuration, TimeSpan.Zero);

        _failureThreshold = failureThreshold;
        _breakDuration = breakDuration;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Gets the current state of the circuit.</summary>
    public CircuitState State
    {
        get
        {
            lock (_gate)
            {
                HalfOpenWhenElapsed();
                return _state;
            }
        }
    }

    /// <summary>Asks to execute a request.</summary>
    /// <returns>The permit to report the outcome of the request with.</returns>
    /// <exception cref="CircuitOpenException">The request is rejected.</exception>
    internal int Enter()
    {
        lock (_gate)
        {
            HalfOpenWhenElapsed();

            if (_state == CircuitState.Open || _probing)
            {
                throw new CircuitOpenException();
            }

            _probing = _state == CircuitState.HalfOpen;
            return _generation;
        }
    }

    /// <summary>Reports the outcome of a request.</summary>
    /// <param name="permit">The permit returned by <see cref="Enter"/>.</param>
    /// <param name="exception">The exception that failed the request, if any.</param>
    internal void Exit(int permit, Exception? exception)
    {
        lock (_gate)
        {
            if (permit != _generation)
            {
                return;
            }

            _probing = false;

            if (exception is null)
            {
                _failures = 0;
                if (_state == CircuitState.HalfOpen)
                {
                    TransitionTo(CircuitState.Closed);
                }
            }
            else if (ChainFailures.IsFailure(exception)
                && (_state == CircuitState.HalfOpen || ++_failures >= _failureThreshold))
            {
                _openedAt = _timeProvider.GetTimestamp();
                TransitionTo(CircuitState.Open);
            }
        }
    }

    private void HalfOpenWhenElapsed()
    {
        if (_state == CircuitState.Open && _timeProvider.GetElapsedTime(_openedAt) >= _breakDuration)
        {
            TransitionTo(CircuitState.HalfOpen);
        }
    }

    private void TransitionTo(CircuitState state)
    {
        _state = state;
        _failures = 0;
        _generation++;
    }
}
