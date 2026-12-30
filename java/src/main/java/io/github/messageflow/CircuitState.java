package io.github.messageflow;

/** The state of a {@link CircuitBreaker}. */
public enum CircuitState {

    /** Requests are executed and consecutive failures are counted. */
    CLOSED,

    /** Requests are rejected until the break duration elapses. */
    OPEN,

    /** A single request is executed to find out whether the circuit can close. */
    HALF_OPEN
}
